#include <windows.h>
#include <intrin.h>

static void* g_orig_gfpn = nullptr;
static void* g_orig_qdd = nullptr;

static volatile LONG g_n = 0;
static void* g_rets[256];
static int g_tags[256];

static void logret(int tag, void* ret)
{
    LONG i = InterlockedIncrement(&g_n) - 1;
    if (i < 256) { g_rets[i] = ret; g_tags[i] = tag; }
}

extern "C" __declspec(dllexport) void __stdcall SetOrig(int which, void* p)
{
    if (which == 1) g_orig_gfpn = p;
    else if (which == 2) g_orig_qdd = p;
}

extern "C" __declspec(dllexport) int __stdcall GetN() { return (int)g_n; }
extern "C" __declspec(dllexport) void* __stdcall GetRet(int i) { return g_rets[i]; }
extern "C" __declspec(dllexport) int __stdcall GetTag(int i) { return g_tags[i]; }

typedef DWORD (__stdcall *GFPN)(HANDLE, LPWSTR, DWORD, DWORD);
extern "C" __declspec(dllexport) DWORD __stdcall hook_gfpn(HANDLE h, LPWSTR buf, DWORD cch, DWORD flags)
{
    logret(1, _ReturnAddress());
    return ((GFPN)g_orig_gfpn)(h, buf, cch, flags);
}

typedef DWORD (__stdcall *QDD)(LPCWSTR, LPWSTR, DWORD);
extern "C" __declspec(dllexport) DWORD __stdcall hook_qdd(LPCWSTR n, LPWSTR t, DWORD c)
{
    logret(2, _ReturnAddress());
    return ((QDD)g_orig_qdd)(n, t, c);
}

// ---- page guard probe (re-armed via trap flag) ----
static PVOID g_veh = nullptr;
static volatile LONG g_fault_n = 0;
static void* g_fault_addr[4096];
static void* g_fault_rip[4096];
static void* g_pages[3]; static int g_npages = 0;
static volatile LONG g_stepping = 0;

static LONG CALLBACK GuardVh(PEXCEPTION_POINTERS ep)
{
    EXCEPTION_RECORD* er = ep->ExceptionRecord;
    if (er->ExceptionCode == EXCEPTION_GUARD_PAGE)
    {
        LONG i = InterlockedIncrement(&g_fault_n) - 1;
        if (i < 4096) { g_fault_addr[i] = (void*)er->ExceptionInformation[1]; g_fault_rip[i] = er->ExceptionAddress; }
        void* pg = (void*)((ULONG_PTR)er->ExceptionInformation[1] & ~0xFFFULL);
        DWORD old; VirtualProtect(pg, 0x1000, PAGE_READWRITE, &old);
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    if (er->ExceptionCode == EXCEPTION_SINGLE_STEP && g_stepping)
    {
        for (int k = 0; k < g_npages; k++) { DWORD old; VirtualProtect(g_pages[k], 0x1000, PAGE_READWRITE | PAGE_GUARD, &old); }
        g_stepping = 0;
        ep->ContextRecord->EFlags &= ~0x100;
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    return EXCEPTION_CONTINUE_SEARCH;
}

extern "C" __declspec(dllexport) void __stdcall ArmGuard()
{
    if (!g_veh) g_veh = AddVectoredExceptionHandler(1, GuardVh);
    unsigned char* peb = (unsigned char*)__readgsqword(0x60);
    void* pages[3] = { (void*)peb, *(void**)(peb + 0x18), *(void**)(peb + 0x20) };
    for (int k = 1; k < 2; k++)
    {
        if (!pages[k]) continue;
        void* pg = (void*)((ULONG_PTR)pages[k] & ~0xFFFULL);
        g_pages[g_npages++] = pg;
        DWORD old;
        VirtualProtect(pg, 0x1000, PAGE_READWRITE | PAGE_GUARD, &old);
    }
}

extern "C" __declspec(dllexport) int __stdcall GetFaultN() { return (int)g_fault_n; }
extern "C" __declspec(dllexport) void* __stdcall GetFaultAddr(int i) { return g_fault_addr[i]; }
extern "C" __declspec(dllexport) void* __stdcall GetFaultRip(int i) { return g_fault_rip[i]; }



