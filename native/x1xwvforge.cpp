// x1xwvforge.cpp â€” native Widevine CDM host with a FORGED VMP environment.
//
// Build (x64):  cl /LD /O2 /EHsc /std:c++17 x1xwvforge.cpp /Fe:x1xwvforge.dll
//
// Used by the managed ForgedWidevineCdm (IWidevineCdm).  Reproduces the
// "verified host" state without injecting into any Chrome process:
//   * LoadLibrary widevinecdm.dll, VerifyCdmHost_0(chrome.exe, chrome.dll, cdm)
//   * LoadLibraryEx chrome.exe (DONT_RESOLVE_DLL_REFERENCES), put call
//     trampolines in chrome.exe's 0xCC code padding (VerifyCdmHost_0 and
//     CreateCdmInstance) -> caller module = signed chrome.exe
//   * PEB.ImageBaseAddress / ProcessParameters.ImagePathName -> chrome.exe
//     (=> VmpData.current_process_file_index = 0)
//   * IAT hook GetProcAddress("GetHandleVerifier") -> fake ScopedHandleVerifier
// The CDM then emits VmpData with call_chain_file_indexes=[2,0] and
// current_process_file_index=0, and licence field 10 becomes 5
// (PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED).
//
// The API is C:
//   void* x1xwv_create(cdmPath, browserExe, browserDll, exeSig, dllSig)
//   int   x1xwv_challenge(h, pssh, psshLen, &out, &outLen)          // 0 ok
//   int   x1xwv_update(h, resp, respLen, &out, &outLen)             // 1 = next challenge, 0 = done, <0 error
//   int   x1xwv_decrypt(h, sample, .., subSamples, nSubs, &out,&outLen)
//   void  x1xwv_free(p)
//   void  x1xwv_destroy(h)
//   int   x1xwv_key_count(h)
//   const char* x1xwv_last_error()

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdarg.h>
#include <string.h>
#include <string>
#include <vector>

#define X1XWV_API extern "C" __declspec(dllexport)

// ---------- logging ----------
static FILE* g_log = nullptr;
static void LF(const char* fmt, ...) {
    if (!g_log) return;
    va_list ap; va_start(ap, fmt); vfprintf(g_log, fmt, ap); va_end(ap); fflush(g_log);
}

static char g_lastError[600];
static void SetErr(const char* fmt, ...) {
    va_list ap; va_start(ap, fmt); vsnprintf(g_lastError, sizeof(g_lastError), fmt, ap); va_end(ap);
    LF("[err] %s\n", g_lastError);
}

// ---------- cdm::HostFile ----------
struct HostFile { const wchar_t* file_path; HANDLE file; HANDLE sig_file; };

typedef void* (*GetCdmHostFn)(int, void*);
typedef void* (*CreateCdmInstanceFn)(int, const char*, uint32_t, GetCdmHostFn, void*);
typedef void (*InitModFn)();
typedef bool (*VerifyFn)(const HostFile*, uint32_t);
typedef const char* (*GetVersionFn)();

// ---------- cdm::Buffer ----------
struct Buffer { void** vtbl; uint8_t* data; uint32_t capacity; uint32_t size; };
static void BufDestroy(Buffer* b) { if (!b) return; free(b->data); delete b; }
static uint32_t BufCapacity(Buffer* b) { return b->capacity; }
static uint8_t* BufData(Buffer* b) { return b->data; }
static void BufSetSize(Buffer* b, uint32_t s) { b->size = s; }
static uint32_t BufSize(Buffer* b) { return b->size; }
static void* g_bufVtbl[5] = { (void*)BufDestroy, (void*)BufCapacity, (void*)BufData, (void*)BufSetSize, (void*)BufSize };
static Buffer* NewBuffer(uint32_t cap) {
    Buffer* b = new Buffer; b->vtbl = g_bufVtbl;
    b->data = (uint8_t*)malloc(cap ? cap : 1); b->capacity = cap; b->size = 0; return b;
}

// ---------- CDM session state (single instance at a time) ----------
static CRITICAL_SECTION g_lock;
static bool g_lockInit = false;
static void* g_cdm = nullptr;
static void** g_cdmVtbl = nullptr;
static void (*g_timerExpired)(void*, void*) = nullptr;
static volatile long g_initialized = 0;
static volatile int g_initSuccess = 0;
static volatile long g_hasMessage = 0;
static std::vector<uint8_t> g_message;
static char g_session[256]; static uint32_t g_sessionLen = 0;
static volatile long g_resolvedPromise = -1;
static volatile long g_rejectedPromise = -1;
static volatile long g_rejectedCode = 0;
static volatile long g_keyCount = 0;
static uint32_t g_promiseCounter = 0;

struct TimerEntry { void* ctx; uint64_t due; };
static TimerEntry g_timers[256]; static int g_ntimers = 0;
static uint64_t NowMs() { return GetTickCount64(); }
static void PumpTimers() {
    for (int i = 0; i < g_ntimers; i++)
        if (g_timers[i].ctx && NowMs() >= g_timers[i].due) {
            void* c = g_timers[i].ctx; g_timers[i].ctx = nullptr;
            if (g_timerExpired) g_timerExpired(g_cdm, c);
        }
}

// ---------- Host_11 (19 slots, same order as ChromeWidevineCdm HostVtbl) ----------
struct Host { void** vtbl; };
static Host g_host;

static Buffer* H_Allocate(Host*, uint32_t capacity) { return NewBuffer(capacity); }
static void H_SetTimer(Host*, int64_t delay, void* ctx) {
    if (g_ntimers < 256) {
        g_timers[g_ntimers].ctx = ctx;
        g_timers[g_ntimers].due = NowMs() + (delay < 0 ? 0 : (uint64_t)delay);
        g_ntimers++;
    }
}
static double H_GetCurrentWallTime(Host*) {
    FILETIME ft; GetSystemTimeAsFileTime(&ft); ULARGE_INTEGER u;
    u.LowPart = ft.dwLowDateTime; u.HighPart = ft.dwHighDateTime;
    return (double)u.QuadPart / 10000000.0 - 11644473600.0;
}
static void H_OnInitialized(Host*, bool success) {
    g_initSuccess = success ? 1 : 0; InterlockedExchange(&g_initialized, 1);
    LF("[host] OnInitialized %d\n", (int)success);
}
static void H_OnResolveKeyStatusPromise(Host*, uint32_t, uint32_t) {}
static void H_OnResolveNewSessionPromise(Host*, uint32_t promiseId, const char* sid, uint32_t size) {
    LF("[host] OnResolveNewSessionPromise promise=%u len=%u\n", promiseId, size);
    if (sid && size < sizeof(g_session)) { memcpy(g_session, sid, size); g_sessionLen = size; }
    InterlockedExchange(&g_resolvedPromise, (long)promiseId);
}
static void H_OnResolvePromise(Host*, uint32_t promiseId) {
    LF("[host] OnResolvePromise %u\n", promiseId);
    InterlockedExchange(&g_resolvedPromise, (long)promiseId);
}
static void H_OnRejectPromise(Host*, uint32_t promiseId, uint32_t exception, uint32_t systemCode,
                              const char*, uint32_t) {
    LF("[host] OnRejectPromise promise=%u exception=%u systemCode=%u\n", promiseId, exception, systemCode);
    g_rejectedCode = systemCode; InterlockedExchange(&g_rejectedPromise, (long)promiseId);
}
static void H_OnSessionMessage(Host*, const char*, uint32_t, uint32_t messageType,
                               const uint8_t* msg, uint32_t msgSize) {
    LF("[host] OnSessionMessage type=%u len=%u\n", messageType, msgSize);
    if (msg && msgSize) g_message.assign(msg, msg + msgSize); else g_message.clear();
    InterlockedExchange(&g_hasMessage, 1);
}
static std::vector<std::vector<uint8_t>> g_usableKeys;
static void H_OnSessionKeysChange(Host*, const char*, uint32_t, bool hasAdditional,
                                  const void* keysInfo, uint32_t keysInfoCount) {
    LF("[host] OnSessionKeysChange hasAdditional=%d count=%u\n", (int)hasAdditional, keysInfoCount);
    g_keyCount = (long)keysInfoCount;
    struct KI { const uint8_t* keyId; uint32_t keyIdSize; uint32_t status; uint32_t systemCode; };
    const KI* arr = (const KI*)keysInfo;
    for (uint32_t i = 0; keysInfo && i < keysInfoCount; i++) {
        if (arr[i].status == 0 /*kUsable*/ && arr[i].keyId && arr[i].keyIdSize) {
            std::vector<uint8_t> kid(arr[i].keyId, arr[i].keyId + arr[i].keyIdSize);
            bool dup = false;
            for (auto& k : g_usableKeys) if (k == kid) dup = true;
            if (!dup) g_usableKeys.push_back(kid);
        }
    }
}
static void H_OnExpirationChange(Host*, const char*, uint32_t, double) {}
static void H_OnSessionClosed(Host*, const char*, uint32_t) {}
static void H_SendPlatformChallenge(Host*, const char*, uint32_t, const char*, uint32_t) {}
static void DoQueryOutputProtection() {
    if (g_cdmVtbl)
        ((void (*)(void*, uint32_t, uint32_t, uint32_t))g_cdmVtbl[17])(g_cdm, 0 /*kQuerySucceeded*/,
                                                                       2 /*kLinkTypeInternal*/, 1 /*HDCP*/);
}
static void H_EnableOutputProtection(Host*, uint32_t) { DoQueryOutputProtection(); }
static void H_QueryOutputProtectionStatus(Host*) { DoQueryOutputProtection(); }
static void H_OnDeferredInitializationDone(Host*, uint32_t, uint32_t) {}
// ---------- FileIO (file-backed, base dir = %TEMP%\wvd_storage\) ----------
// Object layout (64 bytes, same as the managed CdmFileIoImpl):
//   [0] vptr -> [Open, Read, Write, Close]
//   [8] FileIOClient*  [16] basePath (UTF-16)  [24] filePath (UTF-16)
//   [32] opened (int32)  [40] HANDLE  [48] data buffer  [56] data size
// FileIOClient vtable: [0] OnOpenComplete, [1] OnReadComplete, [2] OnWriteComplete.
// Statuses: kSuccess=0, kInUse=1, kError=2.
struct FileIoObj {
    void** vtbl;
    void* client;
    wchar_t* basePath;
    wchar_t* filePath;
    int32_t opened;
    HANDLE handle;
    uint8_t* data;
    int32_t dataSize;
};
static void FI_OnOpenComplete(void* client, uint32_t status) {
    auto fn = (void (*)(void*, uint32_t))(*(void***)client)[0];
    fn(client, status);
}
static void FI_OnReadComplete(void* client, uint32_t status, const uint8_t* data, uint32_t size) {
    auto fn = (void (*)(void*, uint32_t, const uint8_t*, uint32_t))(*(void***)client)[1];
    fn(client, status, data, size);
}
static void FI_OnWriteComplete(void* client, uint32_t status) {
    auto fn = (void (*)(void*, uint32_t))(*(void***)client)[2];
    fn(client, status);
}
static std::wstring FI_BasePath() {
    wchar_t lp[MAX_PATH]; GetTempPathW(MAX_PATH, lp);
    std::wstring dir = lp; if (dir.empty() || dir.back() != L'\\') dir += L'\\';
    dir += L"wvd_storage\\";
    CreateDirectoryW(dir.c_str(), nullptr);
    return dir;
}
static void FI_Open(FileIoObj* self, const char* name, uint32_t nameSize) {
    if (self->opened) { LF("[fileio] Open already-opened -> kInUse\n"); FI_OnOpenComplete(self->client, 1); return; }
    std::string n(name ? name : "", nameSize);
    std::wstring full = std::wstring(self->basePath) + std::wstring(n.begin(), n.end());
    self->filePath = _wcsdup(full.c_str());
    self->opened = 1;
    LF("[fileio] Open %ls\n", full.c_str());
    FI_OnOpenComplete(self->client, 0);
}
static void FI_Read(FileIoObj* self) {
    if (!self->filePath) { FI_OnReadComplete(self->client, 2, nullptr, 0); return; }
    HANDLE h = CreateFileW(self->filePath, GENERIC_READ, FILE_SHARE_READ, nullptr,
                          OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        LF("[fileio] Read %ls -> missing (kSuccess, empty)\n", self->filePath);
        FI_OnReadComplete(self->client, 0, nullptr, 0);
        return;
    }
    DWORD hi = 0; DWORD size = GetFileSize(h, &hi);
    if (hi != 0 || size == 0) { CloseHandle(h); FI_OnReadComplete(self->client, 0, nullptr, 0); return; }
    uint8_t* buf = (uint8_t*)malloc(size ? size : 1);
    DWORD read = 0;
    if (!ReadFile(h, buf, size, &read, nullptr) || read != size) {
        free(buf); CloseHandle(h); FI_OnReadComplete(self->client, 2, nullptr, 0); return;
    }
    self->handle = h; self->data = buf; self->dataSize = (int32_t)size;
    LF("[fileio] Read %ls -> %u bytes\n", self->filePath, size);
    FI_OnReadComplete(self->client, 0, buf, size);
}
static void FI_Write(FileIoObj* self, const uint8_t* data, uint32_t size) {
    if (!self->filePath) { FI_OnWriteComplete(self->client, 2); return; }
    wchar_t dirbuf[MAX_PATH];
    if (wcsrchr(self->filePath, L'\\') && (size_t)(wcsrchr(self->filePath, L'\\') - self->filePath) < MAX_PATH) {
        wcsncpy_s(dirbuf, sizeof(dirbuf) / sizeof(wchar_t), self->filePath,
                  (size_t)(wcsrchr(self->filePath, L'\\') - self->filePath));
        dirbuf[(size_t)(wcsrchr(self->filePath, L'\\') - self->filePath)] = 0;
        CreateDirectoryW(dirbuf, nullptr);
    }
    HANDLE h = CreateFileW(self->filePath, GENERIC_WRITE, FILE_SHARE_READ, nullptr,
                          CREATE_ALWAYS, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (h == INVALID_HANDLE_VALUE) { LF("[fileio] Write %ls -> kError (open)\n", self->filePath); FI_OnWriteComplete(self->client, 2); return; }
    DWORD written = 0;
    if (size > 0 && !WriteFile(h, data, size, &written, nullptr) || written != size) {
        CloseHandle(h); LF("[fileio] Write %ls -> kError (write)\n", self->filePath); FI_OnWriteComplete(self->client, 2); return;
    }
    CloseHandle(h);
    LF("[fileio] Write %ls -> %u bytes\n", self->filePath, size);
    FI_OnWriteComplete(self->client, 0);
}
static void FI_Close(FileIoObj* self) {
    if (self->handle && self->handle != INVALID_HANDLE_VALUE) { CloseHandle(self->handle); self->handle = nullptr; }
    if (self->data) { free(self->data); self->data = nullptr; self->dataSize = 0; }
    self->opened = 0;
    LF("[fileio] Close %ls\n", self->filePath ? self->filePath : L"(null)");
}
static void* H_CreateFileIO(Host*, void* client) {
    FileIoObj* obj = new FileIoObj();
    static void* vtbl[4] = { (void*)FI_Open, (void*)FI_Read, (void*)FI_Write, (void*)FI_Close };
    obj->vtbl = vtbl;
    obj->client = client;
    obj->basePath = _wcsdup(FI_BasePath().c_str());
    obj->filePath = nullptr;
    obj->opened = 0;
    obj->handle = nullptr;
    obj->data = nullptr;
    obj->dataSize = 0;
    LF("[host] CreateFileIO client=%p base=%ls -> %p\n", client, obj->basePath, (void*)obj);
    return obj;
}
static void H_RequestStorageId(Host*, uint32_t version) {
    // Fixed storage id (16 bytes) so the CDM can persist device state via FileIO.
    static const uint8_t sid[16] = { 'x','1','x','w','v','-','s','t','o','r','a','g','e','-','1','!' };
    LF("[host] RequestStorageId version=%u -> SetStorageId with fixed 16-byte id\n", version);
    if (g_cdmVtbl) ((void (*)(void*, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[18])(g_cdm, version, sid, 16);
}
static void H_ReportMetrics(Host*, uint32_t, uint64_t) {}

static void** BuildHostVtbl() {
    static void** t = nullptr;
    if (t) return t;
    t = new void*[19];
    t[0] = (void*)H_Allocate; t[1] = (void*)H_SetTimer; t[2] = (void*)H_GetCurrentWallTime;
    t[3] = (void*)H_OnInitialized; t[4] = (void*)H_OnResolveKeyStatusPromise;
    t[5] = (void*)H_OnResolveNewSessionPromise; t[6] = (void*)H_OnResolvePromise;
    t[7] = (void*)H_OnRejectPromise; t[8] = (void*)H_OnSessionMessage;
    t[9] = (void*)H_OnSessionKeysChange; t[10] = (void*)H_OnExpirationChange;
    t[11] = (void*)H_OnSessionClosed; t[12] = (void*)H_SendPlatformChallenge;
    t[13] = (void*)H_EnableOutputProtection; t[14] = (void*)H_QueryOutputProtectionStatus;
    t[15] = (void*)H_OnDeferredInitializationDone; t[16] = (void*)H_CreateFileIO;
    t[17] = (void*)H_RequestStorageId; t[18] = (void*)H_ReportMetrics;
    return t;
}
static void* GetCdmHostCB(int version, void*) { LF("[host] GetCdmHost version=%d\n", version); return &g_host; }

// ============================================================================
//  FORGED ENVIRONMENT
// ============================================================================

// --- fake Chromium ScopedHandleVerifier object (the CDM asks the host's
//     GetHandleVerifier for it once main-module = chrome.exe) ---------------
static void* g_fakeVtbl[8];
static void* g_fakeHVObj[16];
static bool FakeHV_CloseHandle(void*, void*) { return true; }
static void FakeHV_StartTracking(void*, void*, void*, void*, void*) {}
static void FakeHV_StopTracking(void*, void*, void*, void*, void*) {}
static void FakeHV_Disable(void*) {}
static void FakeHV_OnHandleBeingClosed(void*, void*, void*) {}
static void* FakeHV_GetModule(void*) { return nullptr; }
static void InitFakeHV() {
    g_fakeVtbl[0] = (void*)FakeHV_CloseHandle;
    g_fakeVtbl[1] = (void*)FakeHV_StartTracking;
    g_fakeVtbl[2] = (void*)FakeHV_StopTracking;
    g_fakeVtbl[3] = (void*)FakeHV_Disable;
    g_fakeVtbl[4] = (void*)FakeHV_OnHandleBeingClosed;
    g_fakeVtbl[5] = (void*)FakeHV_GetModule;
    memset(g_fakeHVObj, 0, sizeof(g_fakeHVObj));
    g_fakeHVObj[0] = g_fakeVtbl;
}
static void* FakeHandleVerifier() { return g_fakeHVObj; }

// --- IAT hook on the CDM's GetProcAddress --------------------------------
static FARPROC (WINAPI *g_origGPA)(HMODULE, LPCSTR) = nullptr;
static FARPROC WINAPI HookGPA(HMODULE h, LPCSTR n) {
    FARPROC r = g_origGPA(h, n);
    if (n && strcmp(n, "GetHandleVerifier") == 0) {
        LF("[forge] GetProcAddress(GetHandleVerifier) -> fake verifier object\n");
        return (FARPROC)FakeHandleVerifier;
    }
    return r;
}

static bool HookCdmImport(HMODULE mod, const char* funcName, void** origOut, void* replacement) {
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)mod;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((char*)mod + dos->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return false;
    IMAGE_IMPORT_DESCRIPTOR* imp = (IMAGE_IMPORT_DESCRIPTOR*)((char*)mod + dir.VirtualAddress);
    for (; imp->Name; imp++) {
        IMAGE_THUNK_DATA64* orig = (IMAGE_THUNK_DATA64*)((char*)mod + (imp->OriginalFirstThunk ? imp->OriginalFirstThunk : imp->FirstThunk));
        IMAGE_THUNK_DATA64* iat = (IMAGE_THUNK_DATA64*)((char*)mod + imp->FirstThunk);
        for (int i = 0; orig[i].u1.AddressOfData; i++) {
            if (orig[i].u1.Ordinal & IMAGE_ORDINAL_FLAG64) continue;
            IMAGE_IMPORT_BY_NAME* ibn = (IMAGE_IMPORT_BY_NAME*)((char*)mod + orig[i].u1.AddressOfData);
            if (strcmp((char*)ibn->Name, funcName) == 0) {
                *origOut = (void*)iat[i].u1.Function;
                DWORD oldp;
                VirtualProtect(&iat[i].u1.Function, sizeof(void*), PAGE_READWRITE, &oldp);
                iat[i].u1.Function = (ULONG_PTR)replacement;
                VirtualProtect(&iat[i].u1.Function, sizeof(void*), oldp, &oldp);
                return true;
            }
        }
    }
    return false;
}

// --- PEB state (saved for restore) ---------------------------------------
static unsigned char* g_peb = nullptr;
static void* g_oldImageBase = nullptr;
static struct { unsigned short len, max; wchar_t* buf; } g_oldImgPath;
static bool g_pebPatched = false;

static void PatchPeb(HMODULE chromeExe, const std::wstring& exePath) {
    g_peb = (unsigned char*)__readgsqword(0x60);
    void** pimg = (void**)(g_peb + 0x10);
    g_oldImageBase = *pimg;
    unsigned char* pp = *(unsigned char**)(g_peb + 0x20);
    struct US { unsigned short len, max; wchar_t* buf; };
    if (pp) {
        US* us = (US*)(pp + 0x60);
        g_oldImgPath.len = us->len; g_oldImgPath.max = us->max; g_oldImgPath.buf = us->buf;
        us->len = (unsigned short)(exePath.size() * 2);
        us->max = (unsigned short)(us->len + 2);
        us->buf = (wchar_t*)exePath.c_str();
    }
    *pimg = (void*)chromeExe;
    g_pebPatched = true;
    LF("[forge] PEB ImageBase %p -> %p; ImagePath -> chrome.exe\n", g_oldImageBase, (void*)chromeExe);
}
static void RestorePeb() {
    if (!g_pebPatched) return;
    *(void**)(g_peb + 0x10) = g_oldImageBase;
    unsigned char* pp = *(unsigned char**)(g_peb + 0x20);
    if (pp) {
        struct US { unsigned short len, max; wchar_t* buf; };
        US* us = (US*)(pp + 0x60);
        us->len = g_oldImgPath.len; us->max = g_oldImgPath.max; us->buf = g_oldImgPath.buf;
    }
    g_pebPatched = false;
    LF("[forge] PEB restored\n");
}

// --- code-cave trampolines in the mapped chrome.exe ----------------------
static HMODULE g_chromeImage = nullptr;

static std::vector<unsigned char*> FindCaves(HMODULE h, int maxCount) {
    std::vector<unsigned char*> cav;
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)h;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((char*)h + dos->e_lfanew);
    IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
    for (WORD i = 0; i < nt->FileHeader.NumberOfSections && (int)cav.size() < maxCount; i++) {
        if ((sec[i].Characteristics & IMAGE_SCN_MEM_EXECUTE) == 0) continue;
        unsigned char* p = (unsigned char*)h + sec[i].VirtualAddress;
        SIZE_T sz = sec[i].Misc.VirtualSize;
        for (SIZE_T j = 0; j + 16 < sz && (int)cav.size() < maxCount; j++) {
            if (p[j]==0xCC && p[j+1]==0xCC && p[j+2]==0xCC && p[j+3]==0xCC &&
                p[j+4]==0xCC && p[j+5]==0xCC && p[j+6]==0xCC && p[j+7]==0xCC) {
                int ok = 1;
                for (auto c : cav) if (p + j < c + 64) ok = 0;
                if (ok) { cav.push_back(p + j); j += 8; }
            }
        }
    }
    return cav;
}

static bool WriteVerifyStub(unsigned char* cave, void* target) {
    DWORD oldp = 0;
    if (!VirtualProtect(cave, 32, PAGE_EXECUTE_READWRITE, &oldp)) return false;
    unsigned char* b = cave;
    b[0]=0x48; b[1]=0x83; b[2]=0xEC; b[3]=0x08;                 // sub rsp,8
    b[4]=0x48; b[5]=0xB8; *(void**)(b+6)=target;                 // mov rax,target
    b[14]=0xFF; b[15]=0xD0;                                      // call rax
    b[16]=0x48; b[17]=0x83; b[18]=0xC4; b[19]=0x08;             // add rsp,8
    b[20]=0xC3;                                                  // ret
    FlushInstructionCache(GetCurrentProcess(), b, 32);
    VirtualProtect(b, 32, oldp, &oldp);
    return true;
}
static bool WriteCreateStub(unsigned char* cave, void* target) {
    DWORD oldp = 0;
    if (!VirtualProtect(cave, 40, PAGE_EXECUTE_READWRITE, &oldp)) return false;
    unsigned char* b = cave;
    b[0]=0x48; b[1]=0x83; b[2]=0xEC; b[3]=0x08;                 // sub rsp,8
    b[4]=0x48; b[5]=0xC7; b[6]=0x44; b[7]=0x24; b[8]=0x20;     // mov qword [rsp+0x20],0
    b[9]=0; b[10]=0; b[11]=0; b[12]=0;
    b[13]=0x48; b[14]=0xB8; *(void**)(b+15)=target;             // mov rax,target
    b[23]=0xFF; b[24]=0xD0;                                      // call rax
    b[25]=0x48; b[26]=0x83; b[27]=0xC4; b[28]=0x08;             // add rsp,8
    b[29]=0xC3;                                                  // ret
    FlushInstructionCache(GetCurrentProcess(), b, 40);
    VirtualProtect(b, 40, oldp, &oldp);
    return true;
}

// ============================================================================
//  API
// ============================================================================

static void ResetWaitState() {
    InterlockedExchange(&g_hasMessage, 0);
    g_message.clear();
    InterlockedExchange(&g_resolvedPromise, -1);
    InterlockedExchange(&g_rejectedPromise, -1);
    g_rejectedCode = 0;
}

static HANDLE OpenRead(const wchar_t* p) {
    return CreateFileW(p, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, NULL);
}

X1XWV_API const char* x1xwv_last_error() { return g_lastError; }

X1XWV_API void x1xwv_restore_peb() { RestorePeb(); }

X1XWV_API void x1xwv_free(void* p) { free(p); }

X1XWV_API int x1xwv_key_count(void* h) { return (int)g_keyCount; }

X1XWV_API int x1xwv_usable_key_count() { return (int)g_usableKeys.size(); }

X1XWV_API const uint8_t* x1xwv_usable_key(int i, uint32_t* len) {
    if (i < 0 || i >= (int)g_usableKeys.size()) { if (len) *len = 0; return nullptr; }
    if (len) *len = (uint32_t)g_usableKeys[i].size();
    return g_usableKeys[i].data();
}

static void* x1xwv_create_inner(const wchar_t* cdmPath, const wchar_t* browserExe, const wchar_t* browserDll,
                                const wchar_t* exeSig, const wchar_t* dllSig);

X1XWV_API void* x1xwv_create(const wchar_t* cdmPath, const wchar_t* browserExe, const wchar_t* browserDll,
                             const wchar_t* exeSig, const wchar_t* dllSig) {
    if (!g_lockInit) { InitializeCriticalSection(&g_lock); g_lockInit = true; }
    EnterCriticalSection(&g_lock);
    void* result = x1xwv_create_inner(cdmPath, browserExe, browserDll, exeSig, dllSig);
    LeaveCriticalSection(&g_lock);
    return result;
}

static void* x1xwv_create_inner(const wchar_t* cdmPath, const wchar_t* browserExe, const wchar_t* browserDll,
                                const wchar_t* exeSig, const wchar_t* dllSig) {
    { wchar_t lp[MAX_PATH]; GetTempPathW(MAX_PATH, lp);
      wchar_t f[MAX_PATH]; swprintf(f, MAX_PATH, L"%sx1xwvforge.log", lp);
      g_log = _wfopen(f, L"w"); }
    LF("x1xwvforge create %ls\n", cdmPath);

    g_lastError[0] = 0;
    g_cdm = nullptr; g_cdmVtbl = nullptr; g_timerExpired = nullptr;
    g_initialized = 0; g_initSuccess = 0; g_sessionLen = 0; g_keyCount = 0;
    g_ntimers = 0; g_promiseCounter = 0;
    g_usableKeys.clear();
    g_message.clear(); g_hasMessage = 0;

    HMODULE mod = LoadLibraryW(cdmPath);
    LF("LoadLibrary cdm -> %p err=%lu\n", mod, GetLastError());
    if (!mod) { SetErr("LoadLibrary widevinecdm.dll failed (%lu)", GetLastError()); return nullptr; }
    LoadLibraryA("dxva2.dll");
    auto fnInitMod = (InitModFn)GetProcAddress(mod, "InitializeCdmModule_4");
    auto fnVerify = (VerifyFn)GetProcAddress(mod, "VerifyCdmHost_0");
    auto fnCreate = (CreateCdmInstanceFn)GetProcAddress(mod, "CreateCdmInstance");
    auto fnVer = (GetVersionFn)GetProcAddress(mod, "GetCdmVersion");
    if (!fnInitMod || !fnVerify || !fnCreate) { SetErr("widevinecdm.dll missing expected exports"); return nullptr; }
    LF("cdm version %s\n", fnVer ? fnVer() : "?");

    InitFakeHV();
    if (!HookCdmImport(mod, "GetProcAddress", (void**)&g_origGPA, (void*)HookGPA)) {
        SetErr("GetProcAddress import not found in widevinecdm.dll"); return nullptr;
    }
    LF("hooked GetProcAddress import\n");

    // map the signed chrome.exe image into our process, use its code caves
    HMODULE hx = LoadLibraryExW(browserExe, NULL, 0x1 /*DONT_RESOLVE_DLL_REFERENCES*/);
    LF("LoadLibraryEx(chrome.exe) -> %p err=%lu\n", hx, GetLastError());
    if (!hx) { SetErr("LoadLibraryEx chrome.exe failed (%lu)", GetLastError()); return nullptr; }
    g_chromeImage = hx;
    {
        auto cav = FindCaves(hx, 64);
        LF("chrome.exe caves found: %zu\n", cav.size());
        if (cav.size() <= 5) { SetErr("chrome.exe: no code caves (%zu)", cav.size()); return nullptr; }
        LF("verify cave %p, create cave[5] %p\n", cav[0], cav[5]);
        if (!WriteVerifyStub(cav[0], (void*)fnVerify)) { SetErr("cannot write verify trampoline"); return nullptr; }
        fnVerify = (VerifyFn)cav[0];
        if (!WriteCreateStub(cav[5], (void*)fnCreate)) { SetErr("cannot write create trampoline"); return nullptr; }
        fnCreate = (CreateCdmInstanceFn)cav[5];
    }

    std::wstring exePathW(browserExe);
    PatchPeb(hx, exePathW);

    HostFile hf[3];
    hf[0] = { browserExe, OpenRead(browserExe), OpenRead(exeSig) };
    hf[1] = { browserDll, OpenRead(browserDll), OpenRead(dllSig) };
    std::wstring cdmSig = std::wstring(cdmPath) + L".sig";
    hf[2] = { cdmPath, OpenRead(cdmPath), OpenRead(cdmSig.c_str()) };
    if (!hf[0].file || !hf[0].sig_file || !hf[1].file || !hf[1].sig_file || !hf[2].file || !hf[2].sig_file) {
        SetErr("cannot open host files/signatures"); return nullptr;
    }

    bool verified = fnVerify(hf, 3);
    LF("VerifyCdmHost_0 -> %d\n", (int)verified);

    fnInitMod();
    LF("InitializeCdmModule_4 done\n");

    g_host.vtbl = BuildHostVtbl();
    void* cdm = nullptr;
    for (int ver : { 12, 11, 10 }) {
        cdm = fnCreate(ver, "com.widevine.alpha", 16, GetCdmHostCB, nullptr);
        LF("CreateCdmInstance(%d) -> %p\n", ver, cdm);
        if (cdm) break;
    }
    if (!cdm) { SetErr("CreateCdmInstance returned null"); return nullptr; }
    g_cdm = cdm; g_cdmVtbl = *(void***)cdm;
    g_timerExpired = (void(*)(void*, void*))g_cdmVtbl[8];

    LF("call Initialize\n");
    // Initialize(allowDistinctiveIdentifier, allowPersistentState, useHwSecureCodecs):
    // persistent state must be enabled or the CDM never calls RequestStorageId /
    // CreateFileIO, so its device key never reaches the file-backed store.
    ((void(*)(void*, bool, bool, bool))g_cdmVtbl[0])(cdm, true, true, false);
    uint64_t end = NowMs() + 15000;
    while (NowMs() < end) { PumpTimers(); if (g_initialized) break; Sleep(5); }
    if (!g_initialized) { SetErr("CDM initialization timed out"); return nullptr; }
    if (!g_initSuccess) { SetErr("CDM initialization failed"); return nullptr; }
    LF("initialized OK\n");

    // NOTE: the PEB patch is deliberately NOT restored.  The CDM re-reads the
    // process image when it builds the licence request (restoring it after
    // Initialize made the licence field 10 fall back to 1).  It stays forged
    // for the lifetime of the process, exactly as in the proven harness.
    // Use x1xwv_restore_peb() to undo it explicitly if ever needed.

    return (void*)cdm;
}

X1XWV_API int x1xwv_challenge(void* h, const uint8_t* pssh, uint32_t psshLen,
                              uint8_t** out, uint32_t* outLen) {
    if (out) *out = nullptr; if (outLen) *outLen = 0;
    if (!g_cdm) { SetErr("no cdm"); return -1; }
    EnterCriticalSection(&g_lock);
    ResetWaitState();
    uint32_t promise = ++g_promiseCounter;
    // X1XWV_SESSION_TYPE=1 forces a PersistentLicense session (may trigger
    // FileIO persistence of device state); default 0 = Temporary.
    uint32_t sessionType = 0;
    { const char* env = getenv("X1XWV_SESSION_TYPE"); if (env) sessionType = (uint32_t)atoi(env); }
    LF("Challenge: CreateSession promise=%u pssh=%u sessionType=%u\n", promise, psshLen, sessionType);
    ((void(*)(void*, uint32_t, uint32_t, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[3])(
        g_cdm, promise, sessionType, 0 /*Cenc*/, pssh, psshLen);
    uint64_t end = NowMs() + 20000;
    while (NowMs() < end) {
        PumpTimers();
        if (g_hasMessage) break;
        if (g_rejectedPromise == (long)promise) break;
        Sleep(5);
    }
    int rc = 0;
    if (g_rejectedPromise == (long)promise) { SetErr("CreateSession rejected (%ld)", (long)g_rejectedCode); rc = -2; }
    else if (!g_hasMessage) { SetErr("Challenge: timed out waiting for session message"); rc = -3; }
    else {
        *outLen = (uint32_t)g_message.size();
        *out = (uint8_t*)malloc(g_message.size() ? g_message.size() : 1);
        memcpy(*out, g_message.data(), g_message.size());
        LF("Challenge -> %u bytes (session len %u)\n", *outLen, g_sessionLen);
    }
    LeaveCriticalSection(&g_lock);
    return rc;
}

X1XWV_API int x1xwv_update(void* h, const uint8_t* resp, uint32_t respLen,
                           uint8_t** out, uint32_t* outLen) {
    if (out) *out = nullptr; if (outLen) *outLen = 0;
    if (!g_cdm || !g_sessionLen) { SetErr("no cdm session (call challenge first)"); return -1; }
    EnterCriticalSection(&g_lock);
    ResetWaitState();
    uint32_t promise = ++g_promiseCounter;
    LF("Update: UpdateSession promise=%u resp=%u\n", promise, respLen);
    ((void(*)(void*, uint32_t, const char*, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[5])(
        g_cdm, promise, g_session, g_sessionLen, resp, respLen);
    uint64_t end = NowMs() + 20000;
    bool resolved = false;
    while (NowMs() < end) {
        PumpTimers();
        if (g_hasMessage) break;
        if (g_rejectedPromise == (long)promise) break;
        if (g_resolvedPromise == (long)promise) { resolved = true; break; }
        Sleep(5);
    }
    int rc = 0;
    if (g_rejectedPromise == (long)promise) { SetErr("UpdateSession rejected (%ld)", (long)g_rejectedCode); rc = -2; }
    else if (g_hasMessage) {
        *outLen = (uint32_t)g_message.size();
        *out = (uint8_t*)malloc(g_message.size() ? g_message.size() : 1);
        memcpy(*out, g_message.data(), g_message.size());
        LF("Update -> next challenge %u bytes\n", *outLen);
        rc = 1;
    } else if (!resolved) { SetErr("UpdateSession: timeout"); rc = -3; }
    else {
        // wait a short grace period for a follow-up message after resolution
        uint64_t grace = NowMs() + 1500;
        while (NowMs() < grace) { PumpTimers(); if (g_hasMessage) break; Sleep(5); }
        if (g_hasMessage) {
            *outLen = (uint32_t)g_message.size();
            *out = (uint8_t*)malloc(g_message.size() ? g_message.size() : 1);
            memcpy(*out, g_message.data(), g_message.size());
            LF("Update -> next challenge %u bytes (after resolve)\n", *outLen);
            rc = 1;
        } else rc = 0;
        LF("Update resolved; keys=%ld\n", (long)g_keyCount);
    }
    LeaveCriticalSection(&g_lock);
    return rc;
}

// ---- cdm::InputBuffer_2 / DecryptedBlock (layouts as ChromeCdmAbi.cs) ----
struct XwvSubsample { uint32_t clear_bytes; uint32_t cipher_bytes; };
struct XwvInputBuffer2 {
    uint8_t* data; uint32_t data_size; uint32_t encryption_scheme;
    uint8_t* key_id; uint32_t key_id_size; uint32_t pad1;
    uint8_t* iv; uint32_t iv_size; uint32_t pad2;
    void* subsamples; uint32_t num_subsamples; uint32_t pad3;
    uint32_t crypt_byte_block; uint32_t skip_byte_block;
    int64_t timestamp;
};
struct XwvDecryptedBlock { void** vtbl; void* buffer; int64_t timestamp; };
static void DB_SetBuffer(void* self, void* b) { ((XwvDecryptedBlock*)self)->buffer = b; }
static void* DB_GetBuffer(void* self) { return ((XwvDecryptedBlock*)self)->buffer; }
static void DB_SetTS(void* self, int64_t t) { ((XwvDecryptedBlock*)self)->timestamp = t; }
static int64_t DB_GetTS(void* self) { return ((XwvDecryptedBlock*)self)->timestamp; }
static void* g_dbVtbl[4] = { (void*)DB_SetBuffer, (void*)DB_GetBuffer, (void*)DB_SetTS, (void*)DB_GetTS };

X1XWV_API int x1xwv_decrypt(void* h, const uint8_t* sample, uint32_t sampleLen,
                            const uint8_t* kid, uint32_t kidLen,
                            const uint8_t* iv, uint32_t ivLen,
                            const XwvSubsample* subs, uint32_t nsubs,
                            uint8_t** out, uint32_t* outLen) {
    if (out) *out = nullptr; if (outLen) *outLen = 0;
    if (!g_cdm) { SetErr("no cdm"); return -1; }
    EnterCriticalSection(&g_lock);
    int rc = 0;
    XwvInputBuffer2 ib; memset(&ib, 0, sizeof(ib));
    ib.data = (uint8_t*)sample; ib.data_size = sampleLen; ib.encryption_scheme = 1 /*cenc*/;
    ib.key_id = (uint8_t*)kid; ib.key_id_size = kidLen;
    ib.iv = (uint8_t*)iv; ib.iv_size = ivLen;
    ib.subsamples = (void*)subs; ib.num_subsamples = nsubs;
    XwvDecryptedBlock db; db.vtbl = g_dbVtbl; db.buffer = nullptr; db.timestamp = 0;

    int status = ((int(*)(void*, void*, void*))g_cdmVtbl[9])(g_cdm, &ib, &db);
    LF("Decrypt status=%d\n", status);
    if (status != 0) { SetErr("CDM Decrypt failed status=%d", status); rc = -4; }
    else if (!db.buffer) { SetErr("CDM Decrypt produced no buffer"); rc = -5; }
    else {
        void* buf = db.buffer;
        void** bv = *(void***)buf;
        uint32_t size = ((uint32_t(*)(void*))bv[4])(buf);
        uint8_t* data = ((uint8_t*(*)(void*))bv[2])(buf);
        *outLen = size;
        *out = (uint8_t*)malloc(size ? size : 1);
        if (data && size) memcpy(*out, data, size);
        ((void(*)(void*))bv[0])(buf);   // Destroy
    }
    LeaveCriticalSection(&g_lock);
    return rc;
}

X1XWV_API void x1xwv_destroy(void* h) {
    if (!g_cdm) return;
    EnterCriticalSection(&g_lock);
    if (g_cdm && g_cdmVtbl) {
        ((void(*)(void*))g_cdmVtbl[19])(g_cdm);
        g_cdm = nullptr; g_cdmVtbl = nullptr;
    }
    LeaveCriticalSection(&g_lock);
}
