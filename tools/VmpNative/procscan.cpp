// procscan.cpp <pid> [needle] - scan another process's memory for a needle,
// dumping a window around every hit to %TEMP%\procscan_<pid>.bin.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <vector>

int wmain(int argc, wchar_t** argv) {
    setvbuf(stdout, NULL, _IONBF, 0);
    if (argc < 2) { printf("usage: procscan <pid> [needle]\n"); return 1; }
    DWORD pid = (DWORD)_wtoi(argv[1]);
    const char* needle = (argc > 2) ? "widevine_cdm_version" : "widevine_cdm_version";
    if (argc > 2) {
        static char nb[256]; wcstombs(nb, argv[2], sizeof(nb)); needle = nb;
    }
    size_t nl = strlen(needle);

    HANDLE h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, FALSE, pid);
    if (!h) { printf("OpenProcess(%lu) failed err=%lu\n", pid, GetLastError()); return 2; }

    wchar_t tmp[MAX_PATH]; GetTempPathW(MAX_PATH, tmp);
    wchar_t outPath[MAX_PATH]; swprintf(outPath, MAX_PATH, L"%sprocscan_%lu.bin", tmp, pid);
    FILE* out = _wfopen(outPath, L"wb");
    if (!out) { printf("cannot open out file\n"); return 3; }

    SYSTEM_INFO si; GetSystemInfo(&si);
    uintptr_t a = (uintptr_t)si.lpMinimumApplicationAddress;
    uintptr_t max = (uintptr_t)si.lpMaximumApplicationAddress;
    int hits = 0, regions = 0;
    std::vector<unsigned char> buf;
    while (a < max) {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQueryEx(h, (void*)a, &mbi, sizeof mbi)) break;
        uintptr_t next = (uintptr_t)mbi.BaseAddress + mbi.RegionSize;
        printf("region %p size %llx state %lx prot %lx\n", mbi.BaseAddress, (unsigned long long)mbi.RegionSize, mbi.State, mbi.Protect);
        if (mbi.State == MEM_COMMIT &&
            (mbi.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) &&
            !(mbi.Protect & PAGE_GUARD)) {
            size_t sz = (size_t)mbi.RegionSize;
            if (sz > 0 && sz < 0x40000000) {
                buf.resize(sz);
                SIZE_T got = 0;
                printf("  read %p sz %zx\n", mbi.BaseAddress, sz);
                BOOL rr = ReadProcessMemory(h, mbi.BaseAddress, buf.data(), sz, &got);
                printf("  -> %d got %zx err %lu\n", (int)rr, (size_t)got, GetLastError());
                if (rr && got >= nl) {
                    regions++;
                    for (size_t i = 0; i + nl <= got; i++) {
                        if (buf[i] == (unsigned char)needle[0] && memcmp(buf.data() + i, needle, nl) == 0) {
                            hits++;
                            uint64_t addr = (uint64_t)mbi.BaseAddress + i;
                            uint64_t start = addr > 0x1800 ? addr - 0x1800 : (uint64_t)mbi.BaseAddress;
                            if (start < (uint64_t)mbi.BaseAddress) start = (uint64_t)mbi.BaseAddress;
                            uint64_t end = addr + 0x1800;
                            uint64_t rend = (uint64_t)mbi.BaseAddress + got;
                            if (end > rend) end = rend;
                            uint32_t len = (uint32_t)(end - start);
                            fwrite(&addr, 8, 1, out); fwrite(&len, 4, 1, out);
                            fwrite(buf.data() + (start - (uint64_t)mbi.BaseAddress), 1, len, out);
                        }
                    }
                }
            }
        }
        if (next <= a) break;
        a = next;
    }
    fclose(out);
    CloseHandle(h);
    printf("pid=%lu regions=%d hits=%d out=%ls\n", pid, regions, hits, outPath);
    return 0;
}
