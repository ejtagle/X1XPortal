/* Import dispatcher for widevinecdm.dll: every imported API lands here.
   (System V C; the thunk in wvimports.S already saved the Windows args.) */
#include <stdint.h>
#include "wvimports.h"

extern const char *wv_names[WV_IMPORT_COUNT];
extern uint64_t wv_args[5];
extern void kputs(const char *);
extern void kputc(char);
extern void kputh(uint64_t v, int digits);

static unsigned char wv_seen[WV_IMPORT_COUNT];
static uint32_t g_last_error = 0;
static uint64_t g_qpc = 0x12345678ULL;
static uint64_t g_tls[64];
static int g_tls_next = 1;
static uint64_t g_fls[64];
static int g_fls_next = 1;
static uint64_t g_heap = 0x12000000ULL;
static uint64_t g_valloc = 0x13000000ULL;

extern uint64_t wv_thunks[WV_IMPORT_COUNT];
extern char wv_extra_ProcessPrng[];

static void wputs(const uint16_t *s) {
    if (!s) { kputs("(null)"); return; }
    while (*s) { kputc((char)(*s < 128 ? *s : '?')); s++; }
}

static int strequal(const char *a, const char *b) {
    while (*a && *a == *b) { a++; b++; }
    return *a == *b;
}

static uint64_t heap_alloc(uint64_t sz) {
    uint64_t r = (g_heap + 15) & ~15ULL;
    *(uint64_t *)r = sz;
    g_heap = r + 16 + ((sz + 15) & ~15ULL);
    return r + 16;
}

/* ---- on-demand 4 KiB paging for VirtualAlloc(MEM_COMMIT) ---- */
static uint64_t g_pt_next = 0x1A000000ULL;
static uint64_t g_phys_next = 0x1C000000ULL;

static void zzero(uint64_t addr, uint64_t n) {
    asm volatile("rep stosb" : "+D"(addr) : "a"(0), "c"(n) : "memory");
}
static uint64_t alloc_pt_page(void) {
    uint64_t p = (g_pt_next + 0xfff) & ~0xfffULL;
    g_pt_next = p + 0x1000;
    zzero(p, 0x1000);
    return p;
}
static uint64_t alloc_data_page(void) {
    uint64_t p = (g_phys_next + 0xfff) & ~0xfffULL;
    g_phys_next = p + 0x1000;
    zzero(p, 0x1000);
    return p;
}
static void map_4k(uint64_t va) {
    uint64_t *l4 = (uint64_t *)0x300000;
    uint64_t i4 = (va >> 39) & 0x1FF;
    if (!(l4[i4] & 1)) l4[i4] = alloc_pt_page() | 7;
    uint64_t *l3 = (uint64_t *)(l4[i4] & ~0xfffULL);
    uint64_t i3 = (va >> 30) & 0x1FF;
    if (!(l3[i3] & 1)) l3[i3] = alloc_pt_page() | 7;
    uint64_t *l2 = (uint64_t *)(l3[i3] & ~0xfffULL);
    uint64_t i2 = (va >> 21) & 0x1FF;
    if (l2[i2] & 0x80) return;          /* already covered by a 2MiB page */
    if (!(l2[i2] & 1)) l2[i2] = alloc_pt_page() | 7;
    uint64_t *l1 = (uint64_t *)(l2[i2] & ~0xfffULL);
    uint64_t i1 = (va >> 12) & 0x1FF;
    if (!(l1[i1] & 1)) l1[i1] = alloc_data_page() | 3;
}

uint64_t wv_dispatch(uint64_t idx, uint64_t *args)
{
    if (idx < WV_IMPORT_COUNT && !wv_seen[idx]) {
        wv_seen[idx] = 1;
        kputs("[api] "); kputs(wv_names[idx]);
        kputs(" a0="); kputh(args[0], 16);
        kputs(" a1="); kputh(args[1], 16);
        kputs(" a2="); kputh(args[2], 16);
        kputc('\n');
    }

    if (idx == 197) {   /* extra: ProcessPrng(buf, len) from bcryptprimitives */
        uint8_t *p = (uint8_t *)args[0];
        uint64_t n = args[1];
        uint64_t s = 0x9e3779b97f4a7c15ULL;
        for (uint64_t i = 0; i < n; i++) {
            s = s * 6364136223846793005ULL + 1442695040888963407ULL;
            p[i] = (uint8_t)(s >> 33);
        }
        return 1;
    }

    if (idx == WI_GetCurrentThreadId) return 1;
    if (idx == WI_GetCurrentProcessId) return 0x1a2b;
    if (idx == WI_GetLastError) return g_last_error;
    if (idx == WI_SetLastError) { g_last_error = (uint32_t)args[0]; return 0; }
    if (idx == WI_QueryPerformanceCounter) { *(uint64_t *)args[0] = g_qpc += 1000; return 1; }
    if (idx == WI_QueryPerformanceFrequency) { *(uint64_t *)args[0] = 10000000ULL; return 1; }
    if (idx == WI_GetSystemTimeAsFileTime) { *(uint64_t *)args[0] = 0x01DC000000000000ULL; return 0; }
    if (idx == WI_InitializeCriticalSectionAndSpinCount) return 1;
    if (idx == WI_InitializeCriticalSection) return 0;
    if (idx == WI_InitializeCriticalSectionEx) return 1;
    if (idx == WI_DeleteCriticalSection) return 0;
    if (idx == WI_EnterCriticalSection || idx == WI_LeaveCriticalSection) return 0;
    if (idx == WI_LoadLibraryExW || idx == WI_LoadLibraryW || idx == WI_LoadLibraryExA) {
        kputs("  LoadLibrary name: "); wputs((const uint16_t *)args[0]); kputc('\n');
        return 0x7ff800000000ULL;   /* fake module handle */
    }
    if (idx == WI_GetProcAddress) {
        const char *nm = (const char *)args[1];
        kputs("  GetProcAddress: "); kputs(nm ? nm : "(null)");
        for (int k = 0; k < WV_IMPORT_COUNT; k++) {
            if (strequal(nm, wv_names[k])) {
                kputs(" -> known import\n");
                return wv_thunks[k];
            }
        }
        if (nm && strequal(nm, "ProcessPrng")) {
            kputs(" -> extra ProcessPrng\n");
            return (uint64_t)wv_extra_ProcessPrng;
        }
        kputs(" -> UNKNOWN (0)\n");
        return 0;
    }
    if (idx == WI_VirtualProtect) {
        if (args[3]) *(uint32_t *)args[3] = 0x40;
        return 1;
    }
    if (idx == WI_VirtualAlloc) {
        kputs("[VA] a0="); kputh(args[0], 16); kputs(" a1="); kputh(args[1], 16);
        kputs(" a2="); kputh(args[2], 16); kputs(" a3="); kputh(args[3], 16); kputc('\n');
        if (args[0]) {
            if (args[2] & 0x1000) {          /* MEM_COMMIT: map the range */
                uint64_t a = args[0] & ~0xfffULL;
                uint64_t end = args[0] + args[1];
                for (; a < end; a += 0x1000) map_4k(a);
            }
            return args[0];
        }
        uint64_t r = (g_valloc + 0xfffULL) & ~0xfffULL;
        g_valloc = r + ((args[1] + 0xfffULL) & ~0xfffULL);
        return r;
    }
    if (idx == WI_VirtualFree) return 1;
    if (idx == WI_GetProcessHeap) return 0x55550000ULL;
    if (idx == WI_HeapAlloc) {
        uint64_t r = heap_alloc(args[2]);
        if (args[1] & 8) { uint8_t *p = (uint8_t *)r; for (uint64_t i = 0; i < args[2]; i++) p[i] = 0; }
        return r;
    }
    if (idx == WI_HeapFree) return 1;
    if (idx == WI_HeapReAlloc) {
        uint64_t oldp = args[2], newsz = args[3];
        uint64_t oldsz = oldp ? *(uint64_t *)(oldp - 16) : 0;
        uint64_t np = heap_alloc(newsz);
        if (oldp) {
            uint64_t n = oldsz < newsz ? oldsz : newsz;
            uint8_t *a = (uint8_t *)np, *b = (uint8_t *)oldp;
            for (uint64_t i = 0; i < n; i++) a[i] = b[i];
        }
        return np;
    }
    if (idx == WI_HeapSize) {
        uint64_t p = args[2];
        return p ? *(uint64_t *)(p - 16) : (uint64_t)-1;
    }
    if (idx == WI_TlsAlloc) { return (uint64_t)g_tls_next++; }
    if (idx == WI_TlsSetValue) { if (args[0] < 64) g_tls[args[0]] = args[1]; return 1; }
    if (idx == WI_TlsGetValue) { return (args[0] < 64) ? g_tls[args[0]] : 0; }
    if (idx == WI_TlsFree) return 1;
    if (idx == WI_FlsAlloc) { int i = g_fls_next++; if (i < 64) { g_fls[i] = 0; return (uint64_t)i; } return 0xffffffffu; }
    if (idx == WI_FlsSetValue) { if (args[0] < 64) g_fls[args[0]] = args[1]; return 1; }
    if (idx == WI_FlsGetValue) { return (args[0] < 64) ? g_fls[args[0]] : 0; }
    if (idx == WI_FlsFree) return 1;
    return 0;
}
