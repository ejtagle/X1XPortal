// inject.cpp - launch a fresh Chrome browser process (headless, temp profile)
// and inject vmpin.dll (the Widevine CDM host flow) into it.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string>
#include <vector>

static const wchar_t* kChrome = L"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe";
static const wchar_t* kDll = L"G:\\workspace\\X1XPortal\\tools\\VmpNative\\vmpin.dll";

int wmain() {
    setvbuf(stdout, NULL, _IONBF, 0);
    const wchar_t* envChrome = _wgetenv(L"VMPIN_CHROME");
    if (envChrome && *envChrome) kChrome = envChrome;
    const wchar_t* envDll = _wgetenv(L"VMPIN_DLL");
    if (envDll && *envDll) kDll = envDll;

    wchar_t temp[MAX_PATH];
    GetTempPathW(MAX_PATH, temp);
    wchar_t profile[MAX_PATH];
    swprintf(profile, MAX_PATH, L"%svmpin_profile_%lu", temp, GetCurrentProcessId());
    CreateDirectoryW(profile, NULL);

    wchar_t cmd[4096];
    swprintf(cmd, 4096,
        L"\"%s\" --headless=new --no-first-run --no-default-browser-check --disable-gpu "
        L"--user-data-dir=\"%s\" --remote-debugging-port=0 about:blank",
        kChrome, profile);

    STARTUPINFOW si; ZeroMemory(&si, sizeof(si)); si.cb = sizeof(si);
    PROCESS_INFORMATION pi; ZeroMemory(&pi, sizeof(pi));
    if (!CreateProcessW(kChrome, cmd, NULL, NULL, FALSE, 0, NULL, NULL, &si, &pi)) {
        printf("CreateProcess failed err=%lu\n", GetLastError());
        return 1;
    }
    printf("chrome pid=%lu\n", pi.dwProcessId);

    // put the browser (and its children) into a kill-on-close job
    HANDLE job = CreateJobObjectW(NULL, NULL);
    if (job) {
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION jeli; ZeroMemory(&jeli, sizeof(jeli));
        jeli.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        SetInformationJobObject(job, JobObjectExtendedLimitInformation, &jeli, sizeof(jeli));
        AssignProcessToJobObject(job, pi.hProcess);
    }

    Sleep(2500);

    const size_t pathBytes = (wcslen(kDll) + 1) * sizeof(wchar_t);
    HANDLE hp = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION |
                            PROCESS_VM_WRITE | PROCESS_VM_READ, FALSE, pi.dwProcessId);
    if (!hp) { printf("OpenProcess failed err=%lu\n", GetLastError()); return 2; }
    void* remote = VirtualAllocEx(hp, NULL, pathBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remote) { printf("VirtualAllocEx failed err=%lu\n", GetLastError()); return 2; }
    SIZE_T written = 0;
    if (!WriteProcessMemory(hp, remote, kDll, pathBytes, &written)) { printf("WriteProcessMemory err=%lu\n", GetLastError()); return 2; }
    HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
    LPTHREAD_START_ROUTINE loadLib = (LPTHREAD_START_ROUTINE)GetProcAddress(k32, "LoadLibraryW");
    HANDLE th = CreateRemoteThread(hp, NULL, 0, loadLib, remote, 0, NULL);
    if (!th) { printf("CreateRemoteThread failed err=%lu\n", GetLastError()); return 2; }
    WaitForSingleObject(th, 10000);
    DWORD thCode = 0; GetExitCodeThread(th, &thCode);
    printf("remote LoadLibrary -> 0x%lx (err=%lu)\n", thCode, GetLastError());

    wchar_t logPath[MAX_PATH];
    swprintf(logPath, MAX_PATH, L"%svmpin_log.txt", temp);

    // stream the log while the injected host runs
    std::string seen;
    ULONGLONG end = GetTickCount64() + 30000;
    while (GetTickCount64() < end) {
        Sleep(300);
        HANDLE hf = CreateFileW(logPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
        if (hf == INVALID_HANDLE_VALUE) continue;
        LARGE_INTEGER sz; if (GetFileSizeEx(hf, &sz) && sz.QuadPart > seen.size()) {
            std::string buf((size_t)(sz.QuadPart - seen.size()), 0);
            SetFilePointer(hf, (LONG)seen.size(), NULL, FILE_BEGIN);
            DWORD rd = 0; ReadFile(hf, &buf[0], (DWORD)buf.size(), &rd, NULL);
            buf.resize(rd);
            fwrite(buf.data(), 1, buf.size(), stdout);
            seen += buf;
            if (seen.find("done\n") != std::string::npos) { CloseHandle(hf); break; }
        }
        CloseHandle(hf);
    }

    printf("\n[kill chrome pid=%lu]\n", pi.dwProcessId);
    if (job) { CloseHandle(job); } // KILL_ON_JOB_CLOSE kills the tree
    TerminateProcess(pi.hProcess, 0);
    Sleep(500);
    return 0;
}
