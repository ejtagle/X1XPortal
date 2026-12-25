// vmpnative ??? minimal native (no CLR) Widevine CDM host to test VMP / field 10.
//
//   load widevinecdm.dll -> VerifyCdmHost_0(host files) -> InitializeCdmModule_4
//   -> CreateCdmInstance(11) -> Initialize -> CreateSessionAndGenerateRequest
//   -> (challenge -> POST proxy.widevine.com -> UpdateSession) loop
//
// Prints each licence response; saves them to %TEMP%\vmpnative_round<N>.bin.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>
#include <wincrypt.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <string>
#include <vector>
#include <intrin.h>

#pragma comment(lib, "winhttp.lib")
#pragma comment(lib, "crypt32.lib")

struct HostFile { const wchar_t* file_path; HANDLE file; HANDLE sig_file; };

typedef void* (*GetCdmHostFn)(int, void*);
typedef void* (*CreateCdmInstanceFn)(int, const char*, uint32_t, GetCdmHostFn, void*);
typedef void (*InitModFn)();
typedef bool (*VerifyFn)(const HostFile*, uint32_t);
typedef const char* (*GetVersionFn)();

// ---------- cdm::Buffer ----------
struct Buffer { void** vtbl; uint8_t* data; uint32_t capacity; uint32_t size; };
static void BufDestroy(Buffer*) {}
static uint32_t BufCapacity(Buffer* b) { return b->capacity; }
static uint8_t* BufData(Buffer* b) { return b->data; }
static void BufSetSize(Buffer* b, uint32_t s) { b->size = s; }
static uint32_t BufSize(Buffer* b) { return b->size; }
static void* g_bufVtbl[5] = { (void*)BufDestroy, (void*)BufCapacity, (void*)BufData, (void*)BufSetSize, (void*)BufSize };
static Buffer* NewBuffer(uint32_t cap) {
    Buffer* b = new Buffer; b->vtbl = g_bufVtbl; b->data = (uint8_t*)malloc(cap ? cap : 1); b->capacity = cap; b->size = 0; return b;
}

// ---------- global CDM state ----------
static void* g_cdm = nullptr;
static void (*g_timerExpired)(void*, void*) = nullptr;
static void** g_cdmVtbl = nullptr;
typedef void (*TimerExpiredFn)(void*, void*);
typedef void (*QueryOutProtFn)(void*, uint32_t, uint32_t, uint32_t);
typedef void (*OnStorageIdFn)(void*, uint32_t, const uint8_t*, uint32_t);

static volatile long g_initialized = 0;
static volatile int g_initSuccess = 0;
static volatile long g_hasMessage = 0;
static std::vector<uint8_t> g_message;
static char g_session[128]; static uint32_t g_sessionLen = 0;
static volatile long g_resolvedPromise = 0;
static volatile long g_rejectedPromise = 0;
static volatile long g_rejectedCode = 0;

struct TimerEntry { void* ctx; uint64_t due; };
static TimerEntry g_timers[64]; static int g_ntimers = 0;
static uint64_t NowMs() { return GetTickCount64(); }
static void PumpTimers() {
    for (int i = 0; i < g_ntimers; i++)
        if (g_timers[i].ctx && NowMs() >= g_timers[i].due) {
            void* c = g_timers[i].ctx; g_timers[i].ctx = nullptr;
            if (g_timerExpired) g_timerExpired(g_cdm, c);
        }
}

// ---------- Host_11 vtable (19 slots, same order as ChromeWidevineCdm HostVtbl) ----------
struct Host { void** vtbl; };
static Host g_host;
static void** g_hostVtbl = nullptr;

static Buffer* H_Allocate(Host*, uint32_t capacity) { return NewBuffer(capacity); }
static void H_SetTimer(Host*, int64_t delay, void* ctx) {
    if (g_ntimers < 64) { g_timers[g_ntimers].ctx = ctx; g_timers[g_ntimers].due = NowMs() + (delay < 0 ? 0 : (uint64_t)delay); g_ntimers++; }
}
static double H_GetCurrentWallTime(Host*) { FILETIME ft; GetSystemTimeAsFileTime(&ft); ULARGE_INTEGER u; u.LowPart = ft.dwLowDateTime; u.HighPart = ft.dwHighDateTime; return (double)u.QuadPart / 10000000.0 - 11644473600.0; }
static void H_OnInitialized(Host*, bool success) { g_initSuccess = success ? 1 : 0; InterlockedExchange(&g_initialized, 1); printf("[host] OnInitialized %d\n", (int)success); }
static void H_OnResolveKeyStatusPromise(Host*, uint32_t, uint32_t) {}
static void H_OnResolveNewSessionPromise(Host*, uint32_t promiseId, const char* sid, uint32_t size) {
    printf("[host] OnResolveNewSessionPromise promise=%u len=%u\n", promiseId, size);
    if (size < sizeof(g_session)) { memcpy(g_session, sid, size); g_sessionLen = size; }
    InterlockedExchange(&g_resolvedPromise, (long)promiseId);
}
static void H_OnResolvePromise(Host*, uint32_t promiseId) { printf("[host] OnResolvePromise %u\n", promiseId); InterlockedExchange(&g_resolvedPromise, (long)promiseId); }
static void H_OnRejectPromise(Host*, uint32_t promiseId, uint32_t exception, uint32_t systemCode, const char* msg, uint32_t msgSize) {
    printf("[host] OnRejectPromise promise=%u exception=%u systemCode=%u\n", promiseId, exception, systemCode);
    g_rejectedCode = systemCode; InterlockedExchange(&g_rejectedPromise, (long)promiseId);
}
static void H_OnSessionMessage(Host*, const char* sid, uint32_t sidSize, uint32_t messageType, const uint8_t* msg, uint32_t msgSize) {
    printf("[host] OnSessionMessage type=%u len=%u\n", messageType, msgSize);
    g_message.assign(msg, msg + msgSize);
    InterlockedExchange(&g_hasMessage, 1);
}
static void H_OnSessionKeysChange(Host*, const char*, uint32_t, bool hasAdditional, const void* keysInfo, uint32_t keysInfoCount) {
    printf("[host] OnSessionKeysChange hasAdditional=%d count=%u\n", (int)hasAdditional, keysInfoCount);
}
static void H_OnExpirationChange(Host*, const char*, uint32_t, double) {}
static void H_OnSessionClosed(Host*, const char*, uint32_t) {}
static void H_SendPlatformChallenge(Host*, const char* serviceId, uint32_t serviceIdSize, const char* challenge, uint32_t challengeSize) {
    printf("[host] SendPlatformChallenge service=%.*s challengeLen=%u\n", (int)serviceIdSize, serviceId, challengeSize);
}
static void DoQueryOutputProtection() {
    if (g_cdmVtbl) ((QueryOutProtFn)g_cdmVtbl[17])(g_cdm, 0 /*kQuerySucceeded*/, 2 /*kLinkTypeInternal*/, 1 /*kProtectionHDCP*/);
}
static void H_EnableOutputProtection(Host*, uint32_t) { DoQueryOutputProtection(); }
static void H_QueryOutputProtectionStatus(Host*) { DoQueryOutputProtection(); }
static void H_OnDeferredInitializationDone(Host*, uint32_t, uint32_t) {}
static void* H_CreateFileIO(Host*, void*) { return nullptr; }
static void H_RequestStorageId(Host*, uint32_t version) { if (g_cdmVtbl) ((OnStorageIdFn)g_cdmVtbl[18])(g_cdm, version, nullptr, 0); }
static void H_ReportMetrics(Host*, uint32_t, uint64_t) {}

static void** BuildHostVtbl() {
    static void** t = nullptr;
    if (t) return t;
    t = new void*[19];
    t[0] = (void*)H_Allocate; t[1] = (void*)H_SetTimer; t[2] = (void*)H_GetCurrentWallTime;
    t[3] = (void*)H_OnInitialized; t[4] = (void*)H_OnResolveKeyStatusPromise; t[5] = (void*)H_OnResolveNewSessionPromise;
    t[6] = (void*)H_OnResolvePromise; t[7] = (void*)H_OnRejectPromise; t[8] = (void*)H_OnSessionMessage;
    t[9] = (void*)H_OnSessionKeysChange; t[10] = (void*)H_OnExpirationChange; t[11] = (void*)H_OnSessionClosed;
    t[12] = (void*)H_SendPlatformChallenge; t[13] = (void*)H_EnableOutputProtection; t[14] = (void*)H_QueryOutputProtectionStatus;
    t[15] = (void*)H_OnDeferredInitializationDone; t[16] = (void*)H_CreateFileIO; t[17] = (void*)H_RequestStorageId; t[18] = (void*)H_ReportMetrics;
    return t;
}
static void* GetCdmHostCB(int version, void*) { printf("[host] GetCdmHost version=%d\n", version); return &g_host; }

// ---------- HTTP ----------
static bool HttpPost(const wchar_t* hostName, const wchar_t* path, const std::vector<uint8_t>& req, std::vector<uint8_t>& out) {
    out.clear();
    HINTERNET hSession = WinHttpOpen(L"vmpnative/1.0", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!hSession) return false;
    HINTERNET hConnect = WinHttpConnect(hSession, hostName, INTERNET_DEFAULT_HTTPS_PORT, 0);
    HINTERNET hRequest = hConnect ? WinHttpOpenRequest(hConnect, L"POST", path, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, WINHTTP_FLAG_SECURE) : NULL;
    bool ok = false;
    if (hRequest) {
        LPCWSTR hdrs = L"Content-Type: application/octet-stream\r\n";
        if (WinHttpSendRequest(hRequest, hdrs, (DWORD)-1L, (LPVOID)(req.empty() ? nullptr : req.data()), (DWORD)req.size(), (DWORD)req.size(), 0) &&
            WinHttpReceiveResponse(hRequest, NULL)) {
            DWORD status = 0, sz = sizeof(status);
            WinHttpQueryHeaders(hRequest, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, NULL, &status, &sz, NULL);
            printf("HTTP %u\n", status);
            while (true) {
                DWORD avail = 0;
                if (!WinHttpQueryDataAvailable(hRequest, &avail) || avail == 0) break;
                size_t old = out.size(); out.resize(old + avail);
                DWORD got = 0;
                if (!WinHttpReadData(hRequest, out.data() + old, avail, &got) || got == 0) { out.resize(old); break; }
                out.resize(old + got);
            }
            ok = (status == 200);
        }
    }
    if (hRequest) WinHttpCloseHandle(hRequest);
    if (hConnect) WinHttpCloseHandle(hConnect);
    WinHttpCloseHandle(hSession);
    return ok;
}

static bool WaitFlag(volatile long* flag, int timeoutMs) {
    uint64_t end = NowMs() + timeoutMs;
    while (NowMs() < end) { PumpTimers(); if (*flag) return true; Sleep(10); }
    return false;
}

static HWND g_dummy = nullptr;
static LRESULT CALLBACK DummyWndProc(HWND, UINT, WPARAM, LPARAM) { return 0; }

static std::string B64DecodeBytes(const char* b64) {
    DWORD n = 0;
    if (!CryptStringToBinaryA(b64, (DWORD)strlen(b64), CRYPT_STRING_BASE64, NULL, &n, NULL, NULL)) return "";
    std::string out; out.resize(n);
    if (!CryptStringToBinaryA(b64, (DWORD)strlen(b64), CRYPT_STRING_BASE64, (BYTE*)out.data(), &n, NULL, NULL)) return "";
    out.resize(n); return out;
}


// ==== HWTAG: hardware breakpoint (Dr0) via VEH, no debugger attached ====
static volatile LONG g_hwbp_hits = 0;
static void* g_hwbp_rip = nullptr;
static void* g_hwbp_log[1024];
static volatile LONG g_wd_stop = 0;
static DWORD g_mainTid = 0;

static LONG CALLBACK HwVh(PEXCEPTION_POINTERS ep) {
    if (ep->ExceptionRecord->ExceptionCode == EXCEPTION_SINGLE_STEP) {
        LONG n = InterlockedIncrement(&g_hwbp_hits) - 1;
        g_hwbp_rip = ep->ExceptionRecord->ExceptionAddress;
        if (n < 1024) g_hwbp_log[n] = ep->ExceptionRecord->ExceptionAddress;
        ep->ContextRecord->Dr7 &= ~0xF0001ULL;
        ep->ContextRecord->Dr6 = 0;
        ep->ContextRecord->EFlags |= 0x10000; // RF
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

static DWORD WINAPI Watchdog(LPVOID) {
    HANDLE th = OpenThread(THREAD_GET_CONTEXT | THREAD_SUSPEND_RESUME | THREAD_QUERY_INFORMATION, FALSE, g_mainTid);
    while (!g_wd_stop) {
        Sleep(1000);
        CONTEXT c; memset(&c, 0, sizeof(c)); c.ContextFlags = CONTEXT_CONTROL | CONTEXT_DEBUG_REGISTERS;
        if (th) { SuspendThread(th); GetThreadContext(th, &c); ResumeThread(th); }
        printf("[wd] hits=%ld last=%p mainRip=%p rax=%p rcx=%p rdx=%p r8=%p r9=%p rsp=%p dr0=%p dr7=%llx dr6=%llx\n", (long)g_hwbp_hits, g_hwbp_rip,
               (void*)c.Rip, (void*)c.Rax, (void*)c.Rcx, (void*)c.Rdx, (void*)c.R8, (void*)c.R9, (void*)c.Rsp,
               (void*)c.Dr0, (unsigned long long)c.Dr7, (unsigned long long)c.Dr6);
    }
    return 0;
}

static void InstallHwBreak(DWORD64 addr) {
    static bool vhInstalled = false;
    if (!vhInstalled) { AddVectoredExceptionHandler(1, HwVh); vhInstalled = true; }
    CONTEXT c; memset(&c, 0, sizeof(c)); c.ContextFlags = CONTEXT_DEBUG_REGISTERS;
    GetThreadContext(GetCurrentThread(), &c);
    c.Dr0 = addr; c.Dr7 = (c.Dr7 & ~0xF0000ULL) | 1ULL;
    BOOL ok = SetThreadContext(GetCurrentThread(), &c);
    CONTEXT rb; memset(&rb, 0, sizeof(rb)); rb.ContextFlags = CONTEXT_DEBUG_REGISTERS;
    GetThreadContext(GetCurrentThread(), &rb);
    printf("[hwbp] armed at %p ok=%d readback dr0=%p dr7=%llx err=%lu\n", (void*)addr, (int)ok,
           (void*)rb.Dr0, (unsigned long long)rb.Dr7, GetLastError());
}

__declspec(noinline) static int HwbpSelfTest(int x) { return x * 3 + 1; }

static LONG WINAPI UnhFilter(EXCEPTION_POINTERS* ep) {
    printf("[unhandled] code=%08lx addr=%p\n", ep->ExceptionRecord->ExceptionCode, ep->ExceptionRecord->ExceptionAddress);
    return EXCEPTION_EXECUTE_HANDLER;
}
static HANDLE OpenRead(const wchar_t* p) {
    return CreateFileW(p, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, NULL);
}

// ---------- stack-trace mechanism instrumentation (VMPN_STACKHOOK) ----------
static uintptr_t g_cdmBase = 0;
static USHORT (NTAPI *g_origCSBT)(DWORD, DWORD, PVOID*, PDWORD) = nullptr;
static PVOID (NTAPI *g_origP2FH)(PVOID, PVOID*) = nullptr;
static int g_csbtCalls = 0, g_p2fhCalls = 0;

static uintptr_t g_chromeModBase = 0, g_chromeModSize = 0;

static USHORT NTAPI HookCSBT(DWORD skip, DWORD cap, PVOID* bt, PDWORD hash) {
    void* ra = _ReturnAddress();
    USHORT n = g_origCSBT(skip, cap, bt, hash);
    { char tb[8];
      if (GetEnvironmentVariableA("VMPN_TRUNCCHROME", tb, 8) && g_chromeModBase) {
          for (USHORT i = 0; i < n; i++) {
              uintptr_t a = (uintptr_t)bt[i];
              if (a >= g_chromeModBase && a < g_chromeModBase + g_chromeModSize) {
                  printf("[stk] TRUNC after chrome.exe frame %u (addr %llx), n %u -> %u\n", i, (unsigned long long)a, n, (unsigned)i + 1);
                  n = (USHORT)(i + 1);
                  if (i + 1 < 250) bt[i + 1] = nullptr;
                  break;
              }
          }
      }
    }
    int idx = g_csbtCalls++;
    if (idx < 300) {
        printf("[stk] CSBT#%d retcdm=0x%llx skip=%lu cap=%lu n=%u\n", idx,
               (unsigned long long)((uintptr_t)ra - g_cdmBase), skip, cap, n);
        for (USHORT i = 0; i < n && i < 40; i++)
            printf("[stk]   [%u] %llx\n", i, (unsigned long long)(uintptr_t)bt[i]);
    }
    return n;
}

static PVOID NTAPI HookP2FH(PVOID pc, PVOID* base) {
    PVOID r = g_origP2FH(pc, base);
    int idx = g_p2fhCalls++;
    if (idx < 300) printf("[stk] P2FH pc=0x%llx -> %p (cdm base=0x%llx)\n",
        (unsigned long long)(uintptr_t)pc, r, (unsigned long long)g_cdmBase);
    return r;
}

static FARPROC (WINAPI *g_origGPA)(HMODULE, LPCSTR) = nullptr;
static int g_gpaCalls = 0;
// Fake Chromium-style ScopedHandleVerifier (virtual object) so the CDM's
// GetHandleVerifier calls don't crash when we make GetModuleHandleW(NULL)
// pretend to be chrome.exe.
static void* g_fakeVtbl[8];
static void* g_fakeHVObj[16];
static bool FakeHV_CloseHandle(void* self, void* h) { return true; }
static void FakeHV_StartTracking(void* self, void* h, void* owner, void* pc1, void* pc2) {}
static void FakeHV_StopTracking(void* self, void* h, void* owner, void* pc1, void* pc2) {}
static void FakeHV_Disable(void* self) {}
static void FakeHV_OnHandleBeingClosed(void* self, void* h, void* op) {}
static void* FakeHV_GetModule(void* self) { return (void*)g_chromeModBase; }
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
static void* FakeHandleVerifier(void) { static char buf[0x400]; if (g_fakeVtbl[0]) return g_fakeHVObj; return buf; }

static FARPROC WINAPI HookGPA(HMODULE h, LPCSTR n) {
    void* ra = _ReturnAddress();
    FARPROC r = g_origGPA(h, n);
    if (g_gpaCalls++ < 200) printf("[stk] GPA h=%p '%s' -> %p ra=cdm+0x%llx\n", h, n ? n : "(ordinal?)", r,
        (unsigned long long)((uintptr_t)ra - g_cdmBase));
    { char fb[8]; if (n && strcmp(n, "GetHandleVerifier") == 0 && GetEnvironmentVariableA("VMPN_FAKEHV", fb, 8)) {
        printf("[stk] GPA GetHandleVerifier FORCED -> FakeHandleVerifier %p\n", (void*)FakeHandleVerifier);
        return (FARPROC)FakeHandleVerifier; } }
    return r;
}

static DWORD (WINAPI *g_origGMFNW)(HMODULE, LPWSTR, DWORD) = nullptr;
static HMODULE (WINAPI *g_origGMHW)(LPCWSTR) = nullptr;
static int g_gmfnCalls = 0, g_gmhCalls = 0;

static DWORD WINAPI HookGMFNW(HMODULE m, LPWSTR buf, DWORD n) {
    void* ra = _ReturnAddress();
    DWORD r = g_origGMFNW(m, buf, n);
    if (g_gmfnCalls++ < 100) printf("[stk] GMFN m=%p -> %lu '%ls' ra=cdm+0x%llx\n", m, r, buf ? buf : L"",
        (unsigned long long)((uintptr_t)ra - g_cdmBase));
    return r;
}
static HMODULE WINAPI HookGMHW(LPCWSTR name) {
    void* ra = _ReturnAddress();
    HMODULE r = g_origGMHW(name);
    if (g_gmhCalls++ < 100) printf("[stk] GMH '%ls' -> %p ra=cdm+0x%llx\n", name ? name : L"(NULL)", r,
        (unsigned long long)((uintptr_t)ra - g_cdmBase));
    { char fb[8]; if (!name && g_chromeModBase && GetEnvironmentVariableA("VMPN_FAKEMAIN", fb, 8)) {
        printf("[stk] GMH(NULL) FORGED -> %p (loaded chrome.exe)\n", (void*)g_chromeModBase);
        return (HMODULE)g_chromeModBase; } }
    return r;
}

static PVOID (NTAPI *g_origRVU)(ULONG, ULONG64, ULONG64, PRUNTIME_FUNCTION, PCONTEXT, PVOID*, PULONG64, PKNONVOLATILE_CONTEXT_POINTERS) = nullptr;
static int g_rvuCalls = 0;
static PVOID NTAPI HookRVU(ULONG handler, ULONG64 imageBase, ULONG64 controlPc, PRUNTIME_FUNCTION fe,
                           PCONTEXT ctx, PVOID* handlerData, PULONG64 estabFrame, PKNONVOLATILE_CONTEXT_POINTERS cp) {
    void* ra = _ReturnAddress();
    PVOID ret = g_origRVU(handler, imageBase, controlPc, fe, ctx, handlerData, estabFrame, cp);
    if (g_rvuCalls++ < 100)
        printf("[stk] RVU controlPc=0x%llx fe=%p ra=cdm+0x%llx\n", (unsigned long long)controlPc, fe,
               (unsigned long long)((uintptr_t)ra - g_cdmBase));
    return ret;
}

static VOID (NTAPI *g_origRCC)(PCONTEXT) = nullptr;
static int g_rccCalls = 0;
static VOID NTAPI HookRCC(PCONTEXT ctx) {
    void* ra = _ReturnAddress();
    g_origRCC(ctx);
    if (g_rccCalls++ < 100)
        printf("[stk] RCC ret=cdm+0x%llx rip=0x%llx rsp=0x%llx rbp=0x%llx\n",
               (unsigned long long)((uintptr_t)ra - g_cdmBase), (unsigned long long)ctx->Rip,
               (unsigned long long)ctx->Rsp, (unsigned long long)ctx->Rbp);
}

static BOOL (WINAPI *g_origGmheW)(DWORD, LPCWSTR, HMODULE*) = nullptr;
static SIZE_T (WINAPI *g_origVQ)(LPCVOID, PMEMORY_BASIC_INFORMATION, SIZE_T) = nullptr;
static PRUNTIME_FUNCTION (NTAPI *g_origLFE)(DWORD64, PDWORD64, PUNWIND_HISTORY_TABLE) = nullptr;
static int g_gmheCalls = 0, g_vqCalls = 0, g_lfeCalls = 0;

static BOOL WINAPI HookGmheW(DWORD flags, LPCWSTR name, HMODULE* out) {
    void* ra = _ReturnAddress();
    BOOL r = g_origGmheW(flags, name, out);
    if (g_gmheCalls++ < 200)
        printf("[stk] GMHE flags=0x%lx -> %d handle=%p ra=cdm+0x%llx\n", flags, (int)r, out ? (void*)*out : nullptr,
               (unsigned long long)((uintptr_t)ra - g_cdmBase));
    return r;
}

static SIZE_T WINAPI HookVQ(LPCVOID addr, PMEMORY_BASIC_INFORMATION mbi, SIZE_T len) {
    SIZE_T r = g_origVQ(addr, mbi, len);
    if (g_vqCalls++ < 200)
        printf("[stk] VQ addr=0x%llx -> %zu base=%p size=%llx protect=0x%lx\n", (unsigned long long)(uintptr_t)addr,
               (size_t)r, r ? mbi->BaseAddress : nullptr, r ? (unsigned long long)mbi->RegionSize : 0ULL,
               r ? mbi->Protect : 0UL);
    return r;
}

static PRUNTIME_FUNCTION NTAPI HookLFE(DWORD64 controlPc, PDWORD64 imageBase, PUNWIND_HISTORY_TABLE hist) {
    PRUNTIME_FUNCTION r = g_origLFE(controlPc, imageBase, hist);
    if (g_lfeCalls++ < 200)
        printf("[stk] LFE pc=0x%llx -> %p\n", (unsigned long long)controlPc, r);
    return r;
}

static void HookCdmImport(HMODULE mod, const char* funcName, void** origOut, void* replacement) {
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)mod;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((char*)mod + dos->e_lfanew);
    IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return;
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
                printf("[stk] hooked import %s: %p -> %p\n", funcName, *origOut, replacement);
                return;
            }
        }
    }
    printf("[stk] import %s NOT FOUND\n", funcName);
}

static void InstallStackHooks(HMODULE mod) {
    g_cdmBase = (uintptr_t)mod;
    HookCdmImport(mod, "RtlCaptureStackBackTrace", (void**)&g_origCSBT, (void*)HookCSBT);
    HookCdmImport(mod, "RtlPcToFileHeader", (void**)&g_origP2FH, (void*)HookP2FH);
    HookCdmImport(mod, "GetModuleHandleExW", (void**)&g_origGmheW, (void*)HookGmheW);
    HookCdmImport(mod, "VirtualQuery", (void**)&g_origVQ, (void*)HookVQ);
    HookCdmImport(mod, "RtlLookupFunctionEntry", (void**)&g_origLFE, (void*)HookLFE);
    HookCdmImport(mod, "RtlCaptureContext", (void**)&g_origRCC, (void*)HookRCC);
    HookCdmImport(mod, "RtlVirtualUnwind", (void**)&g_origRVU, (void*)HookRVU);
    HookCdmImport(mod, "GetModuleFileNameW", (void**)&g_origGMFNW, (void*)HookGMFNW);
    HookCdmImport(mod, "GetModuleHandleW", (void**)&g_origGMHW, (void*)HookGMHW);
    HookCdmImport(mod, "GetProcAddress", (void**)&g_origGPA, (void*)HookGPA);
    { uintptr_t v = *(uintptr_t*)((char*)mod + 0x15acfb8);
      printf("[stk] slot 0x15acfb8 = %p\n", (void*)v);
      HMODULE hb = nullptr; GetModuleHandleExW(0x4 /*FROM_ADDRESS*/, (LPCWSTR)v, &hb);
      printf("[stk] slot 0x15acfb8 belongs to module %p\n", hb); }
}

static bool EnvOn(const char* name) { char b[8]; return GetEnvironmentVariableA(name, b, sizeof(b)) > 0; }

// Replace every in-memory copy of our (tampered) VmpData blob with a
// Chrome-shaped blob of the same length.
static void PatchVmpData() {
    wchar_t tmp[MAX_PATH]; GetTempPathW(MAX_PATH, tmp);
    wchar_t op[MAX_PATH]; swprintf(op, MAX_PATH, L"%svmpdata_ours.bin", tmp);
    wchar_t np[MAX_PATH]; swprintf(np, MAX_PATH, L"%svmpdata_chrome_2261.bin", tmp);
    auto readFile = [](const wchar_t* p, std::vector<unsigned char>& v) -> bool {
        FILE* f = _wfopen(p, L"rb"); if (!f) return false;
        fseek(f, 0, SEEK_END); long n = ftell(f); fseek(f, 0, SEEK_SET);
        v.resize((size_t)n); size_t rd = fread(v.data(), 1, (size_t)n, f); fclose(f); v.resize(rd); return true;
    };
    std::vector<unsigned char> oldv, newv;
    if (!readFile(op, oldv) || !readFile(np, newv)) { printf("[patch] missing blobs\n"); return; }
    if (oldv.size() != newv.size()) { printf("[patch] size mismatch %zu %zu\n", oldv.size(), newv.size()); return; }
    size_t nl = oldv.size(); int hits = 0;
    { int fd = -1; for (size_t k = 0; k < nl; k++) if (oldv[k] != newv[k]) { fd = (int)k; break; }
      printf("[patch] oldsize=%zu newsize=%zu firstdiff=%d old2201=%02x new2201=%02x memcmp=%d\n", oldv.size(), newv.size(), fd, oldv.size() > 2201 ? oldv[2201] : 0, newv.size() > 2201 ? newv[2201] : 0, memcmp(oldv.data(), newv.data(), nl)); }
    SYSTEM_INFO si; GetSystemInfo(&si);
    unsigned char* a = (unsigned char*)si.lpMinimumApplicationAddress;
    unsigned char* max = (unsigned char*)si.lpMaximumApplicationAddress;
    while (a < max) {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQuery(a, &mbi, sizeof mbi)) break;
        if (mbi.State == MEM_COMMIT && (mbi.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) && !(mbi.Protect & PAGE_GUARD)) {
            unsigned char* base = (unsigned char*)mbi.BaseAddress; size_t sz = mbi.RegionSize;
            for (size_t i = 0; i + nl <= sz; i++) {
                if (base[i] == oldv[0] && memcmp(base + i, oldv.data(), nl) == 0) {
                    if (base + i >= oldv.data() && base + i < oldv.data() + nl) continue;
                    if (base + i >= newv.data() && base + i < newv.data() + nl) continue;
                    DWORD oldp = 0;
                    if (VirtualProtect(base + i, nl, PAGE_READWRITE, &oldp)) {
                        printf("[patch] hit at %p\n", base + i);
                        memcpy(base + i, newv.data(), nl);
                        printf("[patch] after copy: cmp-new=%d cmp-old=%d\n", memcmp(base + i, newv.data(), nl), memcmp(base + i, oldv.data(), nl));
                        VirtualProtect(base + i, nl, oldp, &oldp);
                        hits++;
                    }
                }
            }
        }
        a = (unsigned char*)mbi.BaseAddress + mbi.RegionSize;
    }
    printf("[patch] vmpdata hits=%d\n", hits);
    int left = 0, now = 0;
    a = (unsigned char*)si.lpMinimumApplicationAddress;
    while (a < max) {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQuery(a, &mbi, sizeof mbi)) break;
        if (mbi.State == MEM_COMMIT && (mbi.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) && !(mbi.Protect & PAGE_GUARD)) {
            unsigned char* base = (unsigned char*)mbi.BaseAddress; size_t sz = mbi.RegionSize;
            for (size_t i = 0; i + nl <= sz; i++) {
                if (base[i] == 0x0a) {
                    if (base + i >= oldv.data() && base + i < oldv.data() + nl) continue;
                    if (base + i >= newv.data() && base + i < newv.data() + nl) continue;
                    if (memcmp(base + i, oldv.data(), nl) == 0) { left++; printf("[patch] old remains at %p\n", base + i); }
                    if (memcmp(base + i, newv.data(), nl) == 0) { now++; printf("[patch] new at %p\n", base + i); }
                }
            }
        }
        a = (unsigned char*)mbi.BaseAddress + mbi.RegionSize;
    }
    printf("[patch] after: old copies=%d new copies=%d nl=%zu cmp(old,new)=%d\n", left, now, nl, memcmp(oldv.data(), newv.data(), nl));
}

// Scan our own address space for |needle| and dump windows around each hit.
static void MemScanDump(const char* needle, int tag) {
    wchar_t fn[MAX_PATH];
    wchar_t tmp[MAX_PATH]; GetTempPathW(MAX_PATH, tmp);
    swprintf(fn, MAX_PATH, L"%svmpnative_memscan%d.bin", tmp, tag);
    FILE* out = _wfopen(fn, L"wb"); if (!out) return;
    SYSTEM_INFO si; GetSystemInfo(&si);
    unsigned char* a = (unsigned char*)si.lpMinimumApplicationAddress;
    unsigned char* max = (unsigned char*)si.lpMaximumApplicationAddress;
    size_t nl = strlen(needle);
    int hits = 0;
    while (a < max) {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQuery(a, &mbi, sizeof mbi)) break;
        if (mbi.State == MEM_COMMIT && (mbi.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY)) && !(mbi.Protect & PAGE_GUARD)) {
            unsigned char* base = (unsigned char*)mbi.BaseAddress; size_t sz = mbi.RegionSize;
            __try {
            for (size_t i = 0; i + nl <= sz; i++) {
                if (base[i] == (unsigned char)needle[0] && memcmp(base + i, needle, nl) == 0) {
                    hits++;
                    uint64_t addr = (uint64_t)(base + i);
                    uint64_t start = addr > 0x1800 ? addr - 0x1800 : addr;
                    if (start < (uint64_t)base) start = (uint64_t)base;
                    uint64_t end = addr + 0x1800; uint64_t rend = (uint64_t)base + sz;
                    if (end > rend) end = rend;
                    uint32_t len = (uint32_t)(end - start);
                    fwrite(&addr, 8, 1, out); fwrite(&len, 4, 1, out); fwrite((void*)start, 1, len, out);
                }
            }
            } __except (EXCEPTION_EXECUTE_HANDLER) { }
        }
        a = (unsigned char*)mbi.BaseAddress + mbi.RegionSize;
    }
    fclose(out);
    printf("[memscan %d] hits=%d\n", tag, hits);
}

static void ArmHwbpStage(HMODULE mod, const char* curStage) {
    if (!EnvOn("VMPN_HWBP")) return;
    char s[32] = "pre";
    GetEnvironmentVariableA("VMPN_HWBP_STAGE", s, sizeof(s));
    if (strcmp(s, curStage) != 0) return;
    char ab[32];
    DWORD64 addr = (DWORD64)((char*)mod + 0x58a790);
    if (GetEnvironmentVariableA("VMPN_HWBP_ADDR", ab, sizeof(ab)) > 0) {
        if (strcmp(ab, "self") == 0) addr = (DWORD64)(void*)HwbpSelfTest;
        else addr = _strtoui64(ab, nullptr, 16);
    }
    InstallHwBreak(addr);
}

static int RunHost();
static DWORD WINAPI HostThread(LPVOID) { return (DWORD)RunHost(); }
int main() {
    { char b[8]; if (GetEnvironmentVariableA("VMPN_RUNTHREAD", b, 8)) { HANDLE t = CreateThread(NULL, 0, HostThread, NULL, 0, NULL); WaitForSingleObject(t, INFINITE); return 0; } }
    return RunHost();
}
static int RunHost() {
    setvbuf(stdout, NULL, _IONBF, 0);
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    SetUnhandledExceptionFilter(UnhFilter);
    g_mainTid = GetCurrentThreadId();
    const wchar_t* CDM = L"C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\WidevineCdm\\_platform_specific\\win_x64\\widevinecdm.dll";
    const wchar_t* EXE = L"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe";
    const wchar_t* EXESIG = L"C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.exe.sig";
    const wchar_t* DLL = L"C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.dll";
    const wchar_t* DLLSIG = L"C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.dll.sig";

    HMODULE mod = LoadLibraryW(CDM);
    printf("LoadLibrary widevinecdm -> %p err=%lu\n", mod, GetLastError());
    if (!mod) return 1;
    LoadLibraryA("dxva2.dll");
    auto fnInitMod = (InitModFn)GetProcAddress(mod, "InitializeCdmModule_4");
    auto fnVerify = (VerifyFn)GetProcAddress(mod, "VerifyCdmHost_0");
    auto fnCreate = (CreateCdmInstanceFn)GetProcAddress(mod, "CreateCdmInstance");
    auto fnVer = (GetVersionFn)GetProcAddress(mod, "GetCdmVersion");
    printf("version=%s init=%p verify=%p create=%p\n", fnVer ? fnVer() : "?", fnInitMod, fnVerify, fnCreate);
    if (EnvOn("VMPN_STACKHOOK")) InstallStackHooks(mod);
    InitFakeHV();

    // stack-scan hypothesis probe: a local (on the stack) pointing into chrome.dll
    volatile uintptr_t fakeStackAddr = 0;
    if (EnvOn("VMPN_LOADCHROMEDLL")) {
        HMODULE hcd = LoadLibraryExW(DLL, NULL, 0x8 /*LOAD_WITH_ALTERED_SEARCH_PATH*/);
        printf("LOADCHROMEDLL chrome.dll -> %p err=%lu\n", hcd, GetLastError());
        if (hcd) fakeStackAddr = (uintptr_t)hcd + 0x1000;
    }

    // "forge without injection": map chrome.exe's signed image into OUR OWN
    // process (DONT_RESOLVE_DLL_REFERENCES, so its entry point is not run),
    // then call the CDM entry points through trampolines in its code padding.
    if (EnvOn("VMPN_LOADCHROME")) {
        HMODULE hx = LoadLibraryExW(EXE, NULL, 0x1 /*DONT_RESOLVE_DLL_REFERENCES*/);
        printf("LOADCHROME LoadLibraryEx(chrome.exe) -> %p err=%lu\n", hx, GetLastError());
        if (hx) {
            IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)hx;
            IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((char*)hx + dos->e_lfanew);
            g_chromeModBase = (uintptr_t)hx; g_chromeModSize = nt->OptionalHeader.SizeOfImage;
            IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
            unsigned char* cav[64]; int nc = 0;
            for (WORD i = 0; i < nt->FileHeader.NumberOfSections && nc < 64; i++) {
                if ((sec[i].Characteristics & IMAGE_SCN_MEM_EXECUTE) == 0) continue;
                unsigned char* p = (unsigned char*)hx + sec[i].VirtualAddress;
                SIZE_T sz = sec[i].Misc.VirtualSize;
                for (SIZE_T j = 0; j + 16 < sz && nc < 64; j++) {
                    if (p[j]==0xCC && p[j+1]==0xCC && p[j+2]==0xCC && p[j+3]==0xCC && p[j+4]==0xCC && p[j+5]==0xCC && p[j+6]==0xCC && p[j+7]==0xCC) {
                        int ok = 1;
                        for (int k=0;k<nc;k++) if (p+j < cav[k]+64) ok=0;
                        if (ok) { cav[nc++] = p+j; j+=8; }
                    }
                }
            }
            printf("LOADCHROME caves=%p,%p (nc=%d)\n", cav[0], nc > 1 ? cav[1] : nullptr, nc);
            int cidx = 1;
            { char cb[16]; if (GetEnvironmentVariableA("VMPN_CAVEIDX", cb, 16)) cidx = atoi(cb); }
            if (nc >= 1) {
                DWORD oldp=0;
                if (VirtualProtect(cav[0], 32, PAGE_EXECUTE_READWRITE, &oldp)) {
                    unsigned char* b=cav[0];
                    b[0]=0x48; b[1]=0x83; b[2]=0xEC; b[3]=0x08;
                    b[4]=0x48; b[5]=0xB8; *(void**)(b+6)=(void*)fnVerify;
                    b[14]=0xFF; b[15]=0xD0;
                    b[16]=0x48; b[17]=0x83; b[18]=0xC4; b[19]=0x08;
                    b[20]=0xC3;
                    FlushInstructionCache(GetCurrentProcess(), b, 32);
                    VirtualProtect(b,32,oldp,&oldp);
                    fnVerify = (VerifyFn)b;
                    printf("LOADCHROME verify trampoline %p\n", b);
                }
            }
            if (nc > cidx) {
                DWORD oldp=0;
                if (VirtualProtect(cav[cidx], 40, PAGE_EXECUTE_READWRITE, &oldp)) {
                    unsigned char* b=cav[cidx];
                    b[0]=0x48;b[1]=0x83;b[2]=0xEC;b[3]=0x08;
                    b[4]=0x48;b[5]=0xC7;b[6]=0x44;b[7]=0x24;b[8]=0x20;b[9]=0;b[10]=0;b[11]=0;b[12]=0;
                    b[13]=0x48;b[14]=0xB8; *(void**)(b+15)=(void*)fnCreate;
                    b[23]=0xFF;b[24]=0xD0;
                    b[25]=0x48;b[26]=0x83;b[27]=0xC4;b[28]=0x08;
                    b[29]=0xC3;
                    FlushInstructionCache(GetCurrentProcess(), b, 40);
                    VirtualProtect(b,40,oldp,&oldp);
                    fnCreate = (CreateCdmInstanceFn)b;
                    printf("LOADCHROME create trampoline %p\n", b);
                }
            }
        }
    }

    // chain: our code → trampoline in chrome.dll → trampoline in chrome.exe → CDM
    if (EnvOn("VMPN_CHAINCD")) {
        HMODULE hcd = LoadLibraryExW(DLL, NULL, 0x8);
        printf("CHAINCD chrome.dll -> %p err=%lu\n", hcd, GetLastError());
        if (hcd) {
            IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)hcd;
            IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)((char*)hcd + dos->e_lfanew);
            IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
            unsigned char* cave = nullptr;
            for (WORD i = 0; i < nt->FileHeader.NumberOfSections && !cave; i++) {
                if ((sec[i].Characteristics & IMAGE_SCN_MEM_EXECUTE) == 0) continue;
                unsigned char* p = (unsigned char*)hcd + sec[i].VirtualAddress;
                SIZE_T sz = sec[i].Misc.VirtualSize;
                for (SIZE_T j = 0; j + 16 < sz; j++) {
                    if (p[j]==0xCC && p[j+1]==0xCC && p[j+2]==0xCC && p[j+3]==0xCC && p[j+4]==0xCC && p[j+5]==0xCC && p[j+6]==0xCC && p[j+7]==0xCC) { cave = p + j; break; }
                }
            }
            printf("CHAINCD chrome.dll cave=%p\n", cave);
            if (cave) {
                DWORD oldp=0;
                if (VirtualProtect(cave, 32, PAGE_EXECUTE_READWRITE, &oldp)) {
                    unsigned char* b = cave;
                    b[0]=0x48; b[1]=0x83; b[2]=0xEC; b[3]=0x08;
                    b[4]=0x48; b[5]=0xB8; *(void**)(b+6)=(void*)fnCreate;
                    b[14]=0xFF; b[15]=0xD0;
                    b[16]=0x48; b[17]=0x83; b[18]=0xC4; b[19]=0x08;
                    b[20]=0xC3;
                    FlushInstructionCache(GetCurrentProcess(), b, 32);
                    VirtualProtect(b,32,oldp,&oldp);
                    fnCreate = (CreateCdmInstanceFn)b;
                    printf("CHAINCD fnCreate -> chrome.dll trampoline %p\n", b);
                }
            }
        }
    }

    if (EnvOn("VMPN_PEBIMAGE") && g_chromeModBase) {
        unsigned char* peb = (unsigned char*)__readgsqword(0x60);
        void** pimg = (void**)(peb + 0x10);
        printf("PEB ImageBaseAddress was %p -> set to %p\n", *pimg, (void*)g_chromeModBase);
        *pimg = (void*)g_chromeModBase;
        unsigned char* pp = *(unsigned char**)(peb + 0x20);
        if (pp) {
            struct US { unsigned short len, max; wchar_t* buf; };
            US* us = (US*)(pp + 0x60);
            static wchar_t fakePath[] = L"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe";
            printf("ImagePathName was len=%u '%ls' -> set to chrome.exe path\n", us->len, us->buf ? us->buf : L"");
            us->len = (unsigned short)(wcslen(fakePath) * 2);
            us->max = us->len + 2;
            us->buf = fakePath;
        }
    }

    HostFile hf[3];
    hf[0] = { EXE, OpenRead(EXE), OpenRead(EXESIG) };
    hf[1] = { DLL, OpenRead(DLL), OpenRead(DLLSIG) };
    std::wstring cdmSig = std::wstring(CDM) + L".sig";
    hf[2] = { CDM, OpenRead(CDM), OpenRead(cdmSig.c_str()) };
    printf("files: exe=%p/%p dll=%p/%p cdm=%p/%p\n", hf[0].file, hf[0].sig_file, hf[1].file, hf[1].sig_file, hf[2].file, hf[2].sig_file);

    if (EnvOn("VMPN_WD") || EnvOn("VMPN_HWBP")) CreateThread(NULL, 0, Watchdog, NULL, 0, NULL);
    if (EnvOn("VMPN_HWBP_SELF")) {
        int (*pf)(int) = HwbpSelfTest;
        InstallHwBreak((DWORD64)(void*)pf);
        printf("selftest=%d\n", pf(7));
        printf("[hwbp-self] hits=%ld last=%p\n", (long)g_hwbp_hits, g_hwbp_rip);
    }
    ArmHwbpStage(mod, "pre");
    bool verified = false;
    if (EnvOn("VMPN_SKIPVERIFY")) printf("VerifyCdmHost_0 SKIPPED\n");
    else verified = fnVerify(hf, 3);
    printf("[hwbp] hits=%ld last=%p\n", (long)g_hwbp_hits, g_hwbp_rip);
    printf("VerifyCdmHost_0 -> %d\n", (int)verified);
    { char eb[8]; if (GetEnvironmentVariableA("VMPN_PAUSE", eb, sizeof(eb)) > 0) { printf("VMPN_PAUSE pid=%lu sleep=20000ms\n", GetCurrentProcessId()); Sleep(20000); } }

    fnInitMod();
    printf("InitializeCdmModule_4 done\n");

    g_hostVtbl = BuildHostVtbl(); g_host.vtbl = g_hostVtbl;

    void* cdm = nullptr;
    for (int ver : { 12, 11, 10 }) {
        cdm = fnCreate(ver, "com.widevine.alpha", 16, GetCdmHostCB, nullptr);
        printf("CreateCdmInstance(%d) -> %p\n", ver, cdm);
        if (cdm) break;
    }
    if (!cdm) return 2;
    g_cdm = cdm; g_cdmVtbl = *(void***)cdm;
    g_timerExpired = (void(*)(void*, void*))g_cdmVtbl[8];

    int fADI = 0, fAPS = 0, fHW = 0;
    { char b[16]; if (GetEnvironmentVariableA("VMPN_ADI", b, 16)) fADI = atoi(b);
      if (GetEnvironmentVariableA("VMPN_APS", b, 16)) fAPS = atoi(b);
      if (GetEnvironmentVariableA("VMPN_HW", b, 16)) fHW = atoi(b); }
    printf("Initialize flags: allow_distinctive_identifier=%d allow_persistent_state=%d use_hw_secure_codecs=%d\n", fADI, fAPS, fHW);
    ((void(*)(void*, bool, bool, bool))g_cdmVtbl[0])(cdm, fADI != 0, fAPS != 0, fHW != 0);
    if (!WaitFlag(&g_initialized, 15000)) { printf("timeout waiting OnInitialized\n"); return 3; }
    printf("initialized success=%d\n", g_initSuccess);
    ArmHwbpStage(mod, "postinit");

    // PSSH for the official Widevine "tears" test content (Widevine proxy)
    std::string pssh = B64DecodeBytes("AAAARHBzc2gAAAAA7e+LqXnWSs6jyCfc1R0h7QAAACQIARIBNRoNd2lkZXZpbmVfdGVzdCIKMjAxNV90ZWFycyoCU0Q=");
    printf("pssh len=%zu\n", pssh.size());
    ((void(*)(void*, uint32_t, uint32_t, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[3])(cdm, 1, 0 /*Temporary*/, 0 /*Cenc*/, (const uint8_t*)pssh.data(), (uint32_t)pssh.size());

    if (!WaitFlag(&g_hasMessage, 15000)) { printf("timeout waiting first message\n"); return 4; }
    printf("first message len=%zu\n", g_message.size());
    if (EnvOn("VMPN_MEMSCAN")) MemScanDump("widevine_cdm_version", 1);

    std::vector<uint8_t> challenge = g_message;
    wchar_t tmp[MAX_PATH];
    GetTempPathW(MAX_PATH, tmp);

    for (int round = 1; round <= 8; round++) {
        { wchar_t cf[MAX_PATH]; swprintf(cf, MAX_PATH, L"%svmpnative_ch%d.bin", tmp, round);
          FILE* f = _wfopen(cf, L"wb"); if (f) { fwrite(challenge.data(), 1, challenge.size(), f); fclose(f); } }
        printf("=== round %d: POST challenge len=%zu ===\n", round, challenge.size());
        std::vector<uint8_t> resp;
        bool ok = HttpPost(L"proxy.widevine.com", L"/proxy", challenge, resp);
        printf("round %d http ok=%d resp len=%zu\n", round, (int)ok, resp.size());
        if (!ok) break;
        wchar_t fn[MAX_PATH]; swprintf(fn, MAX_PATH, L"%svmpnative_round%d.bin", tmp, round);
        FILE* f = _wfopen(fn, L"wb"); if (f) { fwrite(resp.data(), 1, resp.size(), f); fclose(f); }

        InterlockedExchange(&g_hasMessage, 0);
        uint32_t promise = (uint32_t)(round + 1);
        printf("calling UpdateSession promise=%u sessionLen=%u respLen=%zu\n", promise, g_sessionLen, resp.size());
        ((void(*)(void*, uint32_t, const char*, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[5])(cdm, promise, g_session, g_sessionLen, resp.data(), (uint32_t)resp.size());

        uint64_t end = NowMs() + 15000;
        while (NowMs() < end) {
            PumpTimers();
            if (g_hasMessage) break;
            if (g_rejectedPromise == (long)promise) break;
            Sleep(10);
        }
        if (g_rejectedPromise == (long)promise) { printf("promise %u REJECTED systemCode=%ld\n", promise, (long)g_rejectedCode); break; }
        if (!g_hasMessage) { printf("timeout waiting next message after round %d\n", round); break; }
        challenge = g_message;
        printf("next message len=%zu\n", challenge.size());
        if (EnvOn("VMPN_MEMSCAN")) MemScanDump("widevine_cdm_version", 10 + round);
    }

    if (EnvOn("VMPN_SCAN2")) MemScanDump("vmpnative.exe", 40);
    if (EnvOn("VMPN_PATCHVMP")) {
        PatchVmpData();
        if (EnvOn("VMPN_MEMSCAN")) MemScanDump("widevine_cdm_version", 20);
        InterlockedExchange(&g_hasMessage, 0);
        ((void(*)(void*, uint32_t, uint32_t, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[3])(cdm, 2, 0, 0, (const uint8_t*)pssh.data(), (uint32_t)pssh.size());
        if (WaitFlag(&g_hasMessage, 15000)) {
            std::vector<uint8_t> c2 = g_message;
            printf("session2 first message len=%zu\n", c2.size());
            for (int r = 0; r < 3 && !c2.empty(); r++) {
                std::vector<uint8_t> resp2;
                bool ok2 = HttpPost(L"proxy.widevine.com", L"/proxy", c2, resp2);
                printf("s2 round %d http=%d len=%zu\n", r, (int)ok2, resp2.size());
                if (!ok2) break;
                wchar_t fn[MAX_PATH]; swprintf(fn, MAX_PATH, L"%svmpnative_s2_round%d.bin", tmp, r + 1);
                FILE* f2 = _wfopen(fn, L"wb"); if (f2) { fwrite(resp2.data(), 1, resp2.size(), f2); fclose(f2); }
                InterlockedExchange(&g_hasMessage, 0);
                ((void(*)(void*, uint32_t, const char*, uint32_t, const uint8_t*, uint32_t))g_cdmVtbl[5])(cdm, 100 + r, g_session, g_sessionLen, resp2.data(), (uint32_t)resp2.size());
                uint64_t end2 = NowMs() + 15000;
                while (NowMs() < end2) { PumpTimers(); if (g_hasMessage) break; if (g_rejectedPromise == (long)(100 + r)) break; Sleep(10); }
                if (g_rejectedPromise == (long)(100 + r)) { printf("s2 rejected %ld\n", (long)g_rejectedCode); break; }
                if (!g_hasMessage) { printf("s2 no further message\n"); break; }
                c2 = g_message; printf("s2 next message len=%zu\n", c2.size());
                if (EnvOn("VMPN_MEMSCAN")) MemScanDump("widevine_cdm_version", 30 + r);
            }
        } else printf("session2 timeout\n");
    }

    printf("done\n");
    return 0;
}



