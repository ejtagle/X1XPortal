/* Import dispatcher for widevinecdm.dll: every imported API lands here.
   (System V C; the thunk in wvimports.S already saved the Windows args.) */
#include <stdint.h>
#include "wvimports.h"

#define IMAGE_BASE_ADDR 0x180000000ULL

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
static uint64_t g_handles_next = 0x6000;
static int g_run_thread_sync = 0;   /* 1 = run worker threads synchronously (experimental; traps) */
int wv_run_deferred_threads = 0;    /* 1 = call wv_run_pending_thread() after InitializeCdmModule_4 */
static uint64_t g_thr_fn[8], g_thr_param[8];
static int g_nthr = 0, g_thr_ran = 0;
static int g_run_thread_with_teb = 1;  /* experiment: worker with own TEB+TLS copy */
static uint64_t wv_rdmsr(uint32_t msr) { uint32_t lo, hi; asm volatile("rdmsr":"=a"(lo),"=d"(hi):"c"(msr)); return ((uint64_t)hi << 32) | lo; }
static void wv_wrmsr(uint32_t msr, uint64_t v) { asm volatile("wrmsr"::"c"(msr),"a"((uint32_t)v),"d"((uint32_t)(v >> 32))); }
extern uint64_t wv_setjmp(uint64_t *buf);
extern void wv_longjmp(uint64_t *buf, uint64_t val);
static uint64_t g_tjbuf[8];
static uint64_t g_thr_oldgs = 0;
static int g_in_worker = 0;
static int g_worker_stop_on_opt = 1;
static int g_worker_stop_done = 0;     /* only the first worker stop uses the optional check */
static int g_timer_pump_enabled = 0;   /* experiment: pump timers from wv_dispatch */

extern uint64_t wv_thunks[WV_IMPORT_COUNT];
extern char wv_extra_ProcessPrng[];
extern uint64_t win_call3(uint64_t fn, uint64_t a, uint64_t b, uint64_t c);

static int wv_streq(const char *a, const char *b) {
    while (*a && *a == *b) { a++; b++; }
    return *a == *b;
}
static void wputs(const uint16_t *s) {
    if (!s) { kputs("(null)"); return; }
    while (*s) { kputc((char)(*s < 128 ? *s : '?')); s++; }
}

static int strequal(const char *a, const char *b) {
    while (*a && *a == *b) { a++; b++; }
    return *a == *b;
}

static uint64_t heap_alloc(uint64_t sz) {    uint64_t r = (g_heap + 15) & ~15ULL;
    *(uint64_t *)r = sz;
    g_heap = r + 16 + ((sz + 15) & ~15ULL);
    return r + 16;
}

/* Windows x64: args 5..n live at [entry rsp + 40 + 8*(n-5)].
   args[4] holds the entry rsp saved by the thunk. */
static inline uint64_t sarg(uint64_t *args, int n) {
    return *(uint64_t *)(args[4] + 40 + 8 * (n - 5));
}
static inline uint64_t wv_rdtsc(void) {
    uint32_t lo, hi;
    asm volatile("rdtsc" : "=a"(lo), "=d"(hi));
    return ((uint64_t)hi << 32) | lo;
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
static void map_phys_4k(uint64_t va, uint64_t pa) {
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
    l1[i1] = (pa & ~0xfffULL) | 0x3;
}
static int pte_present_4k(uint64_t va) {
    uint64_t *l4 = (uint64_t *)0x300000;
    uint64_t i4 = (va >> 39) & 0x1FF;
    if (!(l4[i4] & 1)) return 0;
    uint64_t *l3 = (uint64_t *)(l4[i4] & ~0xfffULL);
    uint64_t i3 = (va >> 30) & 0x1FF;
    if (!(l3[i3] & 1)) return 0;
    uint64_t *l2 = (uint64_t *)(l3[i3] & ~0xfffULL);
    uint64_t i2 = (va >> 21) & 0x1FF;
    if (l2[i2] & 0x80) return 1;
    if (!(l2[i2] & 1)) return 0;
    uint64_t *l1 = (uint64_t *)(l2[i2] & ~0xfffULL);
    uint64_t i1 = (va >> 12) & 0x1FF;
    return (l1[i1] & 1) != 0;
}
static void unmap_4k(uint64_t va) {
    uint64_t *l4 = (uint64_t *)0x300000;
    uint64_t i4 = (va >> 39) & 0x1FF;
    if (!(l4[i4] & 1)) return;
    uint64_t *l3 = (uint64_t *)(l4[i4] & ~0xfffULL);
    uint64_t i3 = (va >> 30) & 0x1FF;
    if (!(l3[i3] & 1)) return;
    uint64_t *l2 = (uint64_t *)(l3[i3] & ~0xfffULL);
    uint64_t i2 = (va >> 21) & 0x1FF;
    if (l2[i2] & 0x80) return;          /* 2MiB page: leave as-is */
    if (!(l2[i2] & 1)) return;
    uint64_t *l1 = (uint64_t *)(l2[i2] & ~0xfffULL);
    uint64_t i1 = (va >> 12) & 0x1FF;
    l1[i1] = 0;
    asm volatile("invlpg (%0)" :: "r"(va) : "memory");   /* round 156: flush TLB */
}
static void map_4k(uint64_t va) {
    /* Windows: MEM_COMMIT on already-committed pages preserves contents. */
    if (!pte_present_4k(va)) map_phys_4k(va, alloc_data_page());
}
void wv_map_range(uint64_t va, uint64_t pa, uint64_t size) {
    for (uint64_t o = 0; o < size; o += 0x1000)
        map_phys_4k(va + o, pa + o);
}

/* ---- ext namespace: exported functions of the fake system DLLs (id >= 1000) ---- */
#define WV_EXT_BASE 1000
#define WV_EXT_MAX 8192
static const char *wv_ext_names[WV_EXT_MAX];
void wv_ext_register(uint32_t id, const char *name) {
    if (id >= WV_EXT_BASE && id < WV_EXT_BASE + WV_EXT_MAX)
        wv_ext_names[id - WV_EXT_BASE] = name;
}

extern uint64_t host_dispatch(uint64_t i, uint64_t *args);
extern uint64_t buf_dispatch(uint64_t i, uint64_t *args);
extern uint64_t fio_dispatch(uint64_t i, uint64_t *args);

uint64_t wv_dispatch(uint64_t idx, uint64_t *args)
{
    uint64_t acopy[5] = { args[0], args[1], args[2], args[3], args[4] };
    args = acopy;                        /* re-entrancy: nested calls clobber wv_args */
    if (g_in_worker && g_worker_stop_on_opt && !g_worker_stop_done && *(volatile uint8_t *)(0x1815cfda8ULL + 0xc) == 1) {
        g_worker_stop_done = 1;
        g_in_worker = 0;
        wv_longjmp(g_tjbuf, 1);
    }
    { extern void wv_timer_pump(void); if (g_timer_pump_enabled) wv_timer_pump(); }
    if (idx >= 10000 && idx < 10050) return host_dispatch(idx - 10000, args);
    if (idx == 10050) return host_dispatch(50, args);
    if (idx >= 10100 && idx < 10108) return buf_dispatch(idx - 10100, args);
    if (idx >= 10200 && idx < 10208) return fio_dispatch(idx - 10200, args);
    if (idx >= WV_EXT_BASE && idx < 10000) {
        int k = (int)(idx - WV_EXT_BASE);
        const char *nm = (k >= 0 && k < WV_EXT_MAX && wv_ext_names[k]) ? wv_ext_names[k] : "?";
        kputs("[ext] "); kputs(nm);
        kputs(" a0="); kputh(args[0], 16);
        kputs(" a1="); kputh(args[1], 16);
        kputs(" a2="); kputh(args[2], 16);
        kputc('\n');
        if (wv_streq(nm, "RtlCaptureStackBackTrace")) {
            uint32_t skip = (uint32_t)args[0];
            uint32_t cap = (uint32_t)args[1];
            uint64_t *bt = (uint64_t *)args[2];
            uint64_t rsp = args[4];
            uint32_t cnt = 0;
            for (uint32_t i = 0; i < 0x800 && cnt < cap && cnt < 8; i++) {
                uint64_t v = *(uint64_t *)(rsp + i * 8);
                if (v >= 0x180000000ULL && v < 0x181000000ULL) {
                    if (skip) { skip--; continue; }
                    bt[cnt++] = v;
                }
            }
            /* round 150: synthetic chrome.exe frame after the CDM frames -> chain [2,0] */
            if (cnt < cap) bt[cnt++] = 0x140001234ULL;
            kputs("BT n="); kputh(cnt, 4); kputc('\n');
            return cnt;
        }
        if (wv_streq(nm, "GetFinalPathNameByHandleW")) {
            uint16_t *buf = (uint16_t *)args[1];
            uint32_t cch = (uint32_t)args[2];
            const char *p = "";
            switch (args[0]) {
                case 0x7001: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe"; break;
                case 0x7002: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.exe.sig"; break;
                case 0x7003: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.dll"; break;
                case 0x7004: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.dll.sig"; break;
                case 0x7005: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\WidevineCdm\\_platform_specific\\win_x64\\widevinecdm.dll"; break;
                case 0x7006: p = "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\WidevineCdm\\_platform_specific\\win_x64\\widevinecdm.dll.sig"; break;
            }
            /* round 152: the CDM calls with flags=0xa = VOLUME_NAME_NT|FILE_NAME_OPENED and
               expects an NT device path ("\Device\HarddiskVolume2\...") to compare with the
               QueryDosDeviceW("C:") result. */
            if ((args[3] & 0x2) && p[0]) {
                static char ntbuf[400];
                const char *pre = "\\Device\\HarddiskVolume2";
                uint32_t a = 0;
                while (pre[a]) { ntbuf[a] = pre[a]; a++; }
                for (uint32_t q = 6; p[q]; q++) ntbuf[a++] = p[q];
                ntbuf[a] = 0;
                p = ntbuf;
            }
            uint32_t n = 0; while (p[n]) n++;
            uint32_t o = 0;
            while (o < n && o + 1 < cch) { buf[o] = (uint16_t)(uint8_t)p[o]; o++; }
            if (cch) buf[o] = 0;
            kputs("  -> "); kputs(p); kputc('\n');
            return (cch > n) ? n : n + 1;
        }
        return 0;
    }
    if (idx < WV_IMPORT_COUNT) {
        kputc('<'); kputs(wv_names[idx]); kputs(">\n");
    }
    if (idx < WV_IMPORT_COUNT && !wv_seen[idx]) {
        wv_seen[idx] = 1;
        kputs("[api] "); kputs(wv_names[idx]);
        kputs(" a0="); kputh(args[0], 16);
        kputs(" a1="); kputh(args[1], 16);
        kputs(" a2="); kputh(args[2], 16);
        kputs(" ret="); kputh(*(uint64_t *)args[4], 16);
        kputc('\n');
    }

    if (idx < WV_IMPORT_COUNT && wv_streq(wv_names[idx], "QueryDosDeviceW")) {
        uint16_t *out = (uint16_t *)args[1];
        uint32_t mx = (uint32_t)args[2];
        const uint16_t *dn = (const uint16_t *)args[0];
        if (!dn || (dn[0] | 0x20) != 'c' || dn[1] != ':') return 0;   /* only C: exists */
        const char *tgt = "\\Device\\HarddiskVolume2";
        uint32_t n = 0; while (tgt[n]) n++;
        uint32_t o = 0;
        while (o < n && o + 1 < mx) { out[o] = (uint16_t)(uint8_t)tgt[o]; o++; }
        if (mx) out[o] = 0;
        return o;   /* round 153: QueryDosDeviceW returns chars written, NOT including the null */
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
    if (idx == WI_VirtualFree) {
        kputs("[VF] a0="); kputh(args[0], 16); kputs(" a1="); kputh(args[1], 16);
        kputs(" a2="); kputh(args[2], 16); kputc('\n');
        if (args[2] & 0x4000) {          /* MEM_DECOMMIT */
            uint64_t a = args[0] & ~0xfffULL, end = args[0] + args[1];
            for (; a < end; a += 0x1000) unmap_4k(a);
        }
        return 1;
    }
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

    /* ---- CRT startup essentials ---- */
    if (idx == WI_GetStartupInfoW) {
        uint8_t *p = (uint8_t *)args[0];
        if (p) { zzero((uint64_t)p, 104); *(uint32_t *)p = 104; }
        return 0;
    }
    if (idx == WI_GetStdHandle) {
        uint32_t n = (uint32_t)args[0];
        if (n == 0xfffffff6u) return 0x10;   /* stdin */
        if (n == 0xfffffff5u) return 0x11;   /* stdout */
        if (n == 0xfffffff4u) return 0x12;   /* stderr */
        return 0;
    }
    if (idx == WI_GetCommandLineA) {
        static char cmda[] = "C:\\widevinecdm.exe";
        return (uint64_t)cmda;
    }
    if (idx == WI_GetCommandLineW) {
        static uint16_t cmdw[] = {'C',':','\\','w','i','d','e','v','i','n','e','c','d','m','.','e','x','e',0};
        return (uint64_t)cmdw;
    }
    if (idx == WI_GetACP) return 1252;
    if (idx == WI_GetOEMCP) return 437;
    if (idx == WI_IsValidCodePage) return 1;
    if (idx == WI_GetCPInfo) {
        uint8_t *p = (uint8_t *)args[1];
        if (p) {
            *(uint32_t *)p = 1;           /* MaxCharSize = 1 (SBCS) */
            p[4] = '?'; p[5] = 0;          /* DefaultChar */
            for (int i = 6; i < 20; i++) p[i] = 0;   /* LeadByte */
        }
        return 1;
    }
    if (idx == WI_InitializeSListHead) {
        if (args[0]) zzero(args[0], 16);
        return 0;
    }
    if (idx == WI_InterlockedFlushSList) return 0;
    if (idx == WI_GetEnvironmentStringsW) {
        static uint16_t env[] = {'A','=','1',0,0};
        return (uint64_t)env;
    }
    if (idx == WI_FreeEnvironmentStringsW) return 1;
    if (idx == WI_GetEnvironmentVariableW) return 0;
    if (idx == WI_GetModuleHandleW || idx == WI_GetModuleHandleA || idx == WI_GetModuleHandleExW)
        return IMAGE_BASE_ADDR;
    if (idx == WI_GetModuleFileNameW) {
        uint16_t *p = (uint16_t *)args[1];
        const char *s = (args[0] == 0)
            ? "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe"
            : "C:\\widevinecdm.dll";
        uint32_t n = 0;
        while (s[n]) { if (p) p[n] = (uint16_t)(uint8_t)s[n]; n++; }
        if (p) p[n] = 0;
        return n;
    }
    if (idx == WI_GetTempPathW || idx == WI_GetCurrentDirectoryW) {
        uint16_t *p = (uint16_t *)args[1];
        const uint16_t s[] = {'C',':','\\',0};
        if (p) for (int i = 0; i < 3; i++) p[i] = s[i];
        return 3;
    }
    if (idx == WI_GetSystemDirectoryW || idx == WI_GetWindowsDirectoryW) {
        uint16_t *p = (uint16_t *)args[0];
        const uint16_t s[] = {'C',':','\\',0};
        if (p) for (int i = 0; i < 3; i++) p[i] = s[i];
        return 3;
    }
    if (idx == WI_GetFileAttributesW) return 0xFFFFFFFFu;
    if (idx == WI_IsProcessorFeaturePresent) return args[0] == 0x17 ? 0 : 1;  /* PF_FASTFAIL_AVAILABLE */
    if (idx == WI_InitOnceExecuteOnce) {
        uint64_t once = args[0], fn = args[1], param = args[2], ctx = args[3];
        kputs("  InitOnce once="); kputh(once, 16); kputs(" fn="); kputh(fn, 16); kputc('\n');
        if (*(uint64_t *)once) return 1;   /* already initialized */
        uint64_t r = win_call3(fn, once, param, ctx);
        *(uint64_t *)once = 1;
        kputs("  InitOnce fn returned "); kputh(r, 16); kputc('\n');
        return 1;
    }
    if (idx == WI_TryAcquireSRWLockExclusive) return 1;
    if (idx == WI_CreateEventW || idx == WI_CreateSemaphoreW) {
        g_handles_next += 4;
        return g_handles_next;
    }
    if (idx == WI_CreateThread) {
        uint64_t start = args[2];                /* lpStartAddress */
        uint64_t param = args[3];                /* lpParameter */
        uint64_t tidp = sarg(args, 6);          /* lpThreadId */
        if (tidp) *(uint32_t *)tidp = 2;
        g_handles_next += 4;
        kputs("[thread] CreateThread start="); kputh(start, 16);
        kputs(" param="); kputh(param, 16); kputc('\n');
        if (start && g_nthr < 8) { g_thr_fn[g_nthr] = start; g_thr_param[g_nthr] = param; g_nthr++; }
        if (start && g_run_thread_sync) {
            /* run the worker synchronously (we have no real scheduler) */
            uint64_t rr = win_call3(start, param, 0, 0);
            kputs("[thread] start returned "); kputh(rr, 16); kputc('\n');
        }
        if (start && g_run_thread_with_teb) {
            /* give the worker its own TEB + TLS copy (GS_BASE switch) */
            uint64_t oldgs = wv_rdmsr(0xC0000101);
            uint64_t teb2 = alloc_data_page();
            uint8_t *s = (uint8_t *)0x2000000, *d = (uint8_t *)teb2;
            for (int i2 = 0; i2 < 0x1000; i2++) d[i2] = s[i2];
            uint64_t arr2 = alloc_data_page();
            uint64_t blk2 = alloc_data_page();
            uint64_t curarr = *(uint64_t *)(0x2000000ULL + 0x58);
            uint64_t curblk = curarr ? *(uint64_t *)curarr : 0;
            if (curblk) { uint8_t *b = (uint8_t *)curblk, *c = (uint8_t *)blk2;
                          for (int i2 = 0; i2 < 0x1000; i2++) c[i2] = b[i2]; }
            *(uint64_t *)arr2 = blk2;
            *(uint64_t *)(teb2 + 0x58) = arr2;
            *(uint64_t *)(teb2 + 0x30) = teb2;
            kputs("[thread] own TEB="); kputh(teb2, 16); kputs(" tls="); kputh(blk2, 16); kputc('\n');
            g_thr_oldgs = oldgs;
            if (wv_setjmp(g_tjbuf) == 0) {
                wv_wrmsr(0xC0000101, teb2);
                g_in_worker = 1;
                uint64_t rr2 = win_call3(start, param, 0, 0);
                g_in_worker = 0;
                wv_wrmsr(0xC0000101, oldgs);
                kputs("[thread] own-teb start returned "); kputh(rr2, 16); kputc('\n');
            } else {
                wv_wrmsr(0xC0000101, g_thr_oldgs);
                kputs("[thread] worker stopped after engaging optional\n");
                /* force optional#1/#2 engaged (used as booleans) */
                *(uint32_t *)(0x1815cfda8ULL + 0x8) = 0;
                *(uint32_t *)(0x1815cfda8ULL + 0x10) = 0;
                *(uint8_t *)(0x1815cfda8ULL + 0x14) = 1;
                kputs("[thread] forced optional1=0 optional2=0\n");
            }
        }
        return g_handles_next;                   /* fake thread handle */
    }
    /* ---- round 109: real contents for the 6 HostFile handles ----
       hd.img LBA map (see make_hd.py): 0x7001 chrome.exe, 0x7002 exe.sig,
       0x7003 chrome.dll, 0x7004 dll.sig, 0x7005 widevinecdm.dll, 0x7006 wvcdm.sig */
    if (idx == WI_ReadFile || idx == WI_GetFileSizeEx) {
        static const uint32_t hf_lba[6] = { 65536, 74949, 74952, 698529, 2048, 743396 };
        static const uint32_t hf_size[6] = { 4819096, 1427, 319271064, 1427, 22970008, 1427 };
        static uint32_t hf_pos[6];
        static uint8_t hf_sec[512];
        uint64_t h = args[0];
        if (h >= 0x7001 && h <= 0x7006) {
            int i = (int)(h - 0x7001);
            if (idx == WI_GetFileSizeEx) {
                if (args[1]) *(uint64_t *)args[1] = hf_size[i];
                return 1;
            } else {
                extern int ata_read_sector(uint32_t lba, void *dst);
                uint64_t rf_ts = wv_rdtsc();
                static uint64_t rf_t0, rf_sum; static uint32_t rf_n;
                if (!rf_t0) rf_t0 = rf_ts;
                uint8_t *out = (uint8_t *)args[1];
                uint32_t n = (uint32_t)args[2], got = 0;
                if ((uint64_t)sarg(args, 5)) {   /* lpOverlapped: explicit offset */
                    uint8_t *ov = (uint8_t *)sarg(args, 5);
                    hf_pos[i] = *(uint32_t *)(ov + 8);
                }
                while (got < n && hf_pos[i] < hf_size[i]) {
                    uint32_t off = hf_pos[i] & 511;
                    uint32_t take = 512 - off;
                    if (take > n - got) take = n - got;
                    if (take > hf_size[i] - hf_pos[i]) take = hf_size[i] - hf_pos[i];
                    if (ata_read_sector(hf_lba[i] + (hf_pos[i] >> 9), hf_sec) != 0) break;
                    for (uint32_t j = 0; j < take; j++) out[got + j] = hf_sec[off + j];
                    got += take; hf_pos[i] += take;
                }
                uint64_t lp = args[3];            /* lpNumberOfBytesRead (r9) */
                if (lp) *(uint32_t *)lp = got;
                uint64_t rf_te = wv_rdtsc();
                rf_sum += rf_te - rf_ts; rf_n++;
                if ((rf_n & 63) == 0) {
                    kputs("RFSTAT n="); kputh(rf_n, 8);
                    kputs(" inner="); kputh(rf_sum, 16);
                    kputs(" total="); kputh(rf_te - rf_t0, 16); kputc('\n');
                }
                return 1;
            }
        }
        return 0;
    }
    if (idx == WI_CloseHandle) return 1;
    if (idx == WI_SetEvent || idx == WI_ResetEvent) return 1;
    if (idx == WI_WaitForSingleObject || idx == WI_WaitForSingleObjectEx) return 0;
    if (idx == WI_ReleaseSemaphore) return 1;
    if (idx == WI_IsDebuggerPresent) return 0;
    if (idx == WI_GetCurrentProcess) return (uint64_t)-1;
    if (idx == WI_GetCurrentThread) return (uint64_t)-2;
    if (idx == WI_GetSystemInfo || idx == WI_GetNativeSystemInfo) {
        uint8_t *p = (uint8_t *)args[0];
        if (p) {
            zzero((uint64_t)p, 48);
            *(uint16_t *)(p + 0) = 9;              /* PROCESSOR_ARCHITECTURE_AMD64 */
            *(uint32_t *)(p + 4) = 4096;           /* dwPageSize */
            *(uint64_t *)(p + 8) = 0x10000;        /* lpMinimumApplicationAddress */
            *(uint64_t *)(p + 16) = 0x7FFFFFFEFFFFULL;
            *(uint64_t *)(p + 24) = 1;             /* dwActiveProcessorMask */
            *(uint32_t *)(p + 32) = 1;             /* dwNumberOfProcessors */
            *(uint32_t *)(p + 36) = 8664;          /* dwProcessorType */
            *(uint32_t *)(p + 40) = 0x10000;       /* dwAllocationGranularity */
            *(uint16_t *)(p + 44) = 6;             /* wProcessorLevel */
            *(uint16_t *)(p + 46) = 0x3C03;        /* wProcessorRevision */
        }
        return 0;
    }
    if (idx == WI_GetUserDefaultLCID) return 0x409;
    if (idx == WI_CharUpperW) {            /* round 111: single-char or in-place wide string */
        uint64_t a = args[0];
        if ((a >> 16) == 0) {
            uint32_t c = (uint32_t)a & 0xffff;
            if (c >= 'a' && c <= 'z') c -= 32;
            return c;
        }
        uint16_t *s = (uint16_t *)a;
        if (s) for (; *s; s++) if (*s >= 'a' && *s <= 'z') *s -= 32;
        return a;
    }
    if (idx == WI_GetStringTypeW) {
        const uint16_t *src = (const uint16_t *)args[1];
        int cch = (int)args[2];
        uint16_t *out = (uint16_t *)args[3];
        if (cch < 0) { cch = 0; while (src[cch]) cch++; cch++; }
        for (int i = 0; i < cch; i++) {
            uint16_t ch = src[i], t = 0;
            if (ch >= '0' && ch <= '9') t = 0x0004 | 0x0200;
            else if ((ch >= 'a' && ch <= 'z')) t = 0x0002 | 0x0100 | 0x0200;
            else if ((ch >= 'A' && ch <= 'Z')) t = 0x0001 | 0x0100 | 0x0200;
            else if (ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r') t = 0x0008 | 0x0040 | 0x0200;
            else if (ch >= 0x20) t = 0x0200 | 0x0010;
            if (out) out[i] = t;
        }
        return 1;
    }
    if (idx == WI_MultiByteToWideChar) {
        const char *src = (const char *)args[2];
        int srclen = (int)args[3];
        uint16_t *dst = (uint16_t *)sarg(args, 5);
        int dstlen = (int)sarg(args, 6);
        if (srclen < 0) { srclen = 0; while (src[srclen]) srclen++; srclen++; }
        if (!dst || dstlen == 0) return srclen;
        int n = srclen < dstlen ? srclen : dstlen;
        for (int i = 0; i < n; i++) dst[i] = (uint8_t)src[i];
        return n;
    }
    if (idx == WI_WideCharToMultiByte) {
        const uint16_t *src = (const uint16_t *)args[2];
        int srclen = (int)args[3];
        char *dst = (char *)sarg(args, 5);
        int dstlen = (int)sarg(args, 6);
        if (srclen < 0) { srclen = 0; while (src[srclen]) srclen++; srclen++; }
        if (!dst || dstlen == 0) return srclen;
        int n = srclen < dstlen ? srclen : dstlen;
        for (int i = 0; i < n; i++) dst[i] = src[i] < 128 ? (char)src[i] : '?';
        return n;
    }
    if (idx == WI_CompareStringW) return 2;      /* CSTR_EQUAL */
    if (idx == WI_LCMapStringW) {
        const uint16_t *src = (const uint16_t *)args[2];
        int cch = (int)args[3];
        uint16_t *dst = (uint16_t *)sarg(args, 5);
        int cchDst = (int)sarg(args, 6);
        kputs("[LCMW] flags="); kputh(args[1], 8); kputs(" cch="); kputh(args[3], 16);
        kputs(" dst="); kputh(sarg(args, 5), 16); kputs(" cchDst="); kputh(sarg(args, 6), 16); kputc('\n');
        if (cch < 0) { cch = 0; while (src[cch]) cch++; cch++; }
        if (!dst) return cch;
        if (cchDst < cch) return 0;
        for (int i = 0; i < cch; i++) dst[i] = src[i];
        return cch;
    }
    if (idx == WI_GetDateFormatW || idx == WI_GetTimeFormatW) return 0;
    if (idx == WI_GetLocaleInfoW) return 0;
    if (idx == WI_EnumSystemLocalesW) return 1;
    if (idx == WI_IsValidLocale) return 1;
    if (idx == WI_GlobalMemoryStatusEx) {
        uint8_t *p = (uint8_t *)args[0];
        if (p) {
            uint32_t sz = *(uint32_t *)p;
            zzero((uint64_t)p, sz ? sz : 64);
            *(uint32_t *)(p + 0) = 64;
            *(uint64_t *)(p + 8) = 0x20000000ULL;  /* total phys */
            *(uint64_t *)(p + 16) = 0x10000000ULL; /* avail phys */
            *(uint64_t *)(p + 24) = 0x40000000ULL;
            *(uint64_t *)(p + 32) = 0x20000000ULL;
            *(uint64_t *)(p + 40) = 0x7FFFFFFEFFFFULL;
            *(uint64_t *)(p + 48) = 0x40000000ULL;
        }
        return 1;
    }
    return 0;
}

/* Run queued worker threads (they were registered via CreateThread).
   Called from kernel_main after InitializeCdmModule_4 returns. */
uint64_t wv_run_pending_thread(void) {
    uint64_t r = 0;
    while (g_thr_ran < g_nthr) {
        uint64_t s = g_thr_fn[g_thr_ran], p = g_thr_param[g_thr_ran];
        g_thr_ran++;
        kputs("[thread] deferred run start="); kputh(s, 16);
        kputs(" param="); kputh(p, 16); kputc('\n');
        r = win_call3(s, p, 0, 0);
        kputs("[thread] deferred run returned "); kputh(r, 16); kputc('\n');
    }
    return r;
}

/* ---- round 109: guest-memory scan for plaintext ClientIdentification ---- */
extern void hex_dump(const uint8_t *p, uint32_t n);
void wv_scan_needle(const char *needle, uint64_t lo, uint64_t hi) {
    int nl = 0; while (needle[nl]) nl++;
    int hits = 0;
    for (uint64_t pg = lo; pg < hi; pg += 0x1000) {
        if (!pte_present_4k(pg)) continue;
        uint8_t *p = (uint8_t *)pg;
        for (int i = 0; i + nl <= 4096; i++) {
            int k = 0; while (k < nl && p[i + k] == (uint8_t)needle[k]) k++;
            if (k == nl) {
                kputs("SCANHIT "); kputh(pg + i, 16); kputc('\n');
                hits++;
                /* dump the page before (if present) and this page */
                if (pte_present_4k(pg - 0x1000)) hex_dump((const uint8_t *)(pg - 0x1000), 0x2000);
                else hex_dump((const uint8_t *)pg, 0x1000);
                kputc('\n');
                i += nl - 1;
            }
        }
    }
    kputs("SCANDONE "); kputh((uint64_t)hits, 8); kputc('\n');
}

/* round 110: scan for an arbitrary byte pattern and dump 256 bytes around each hit */
void wv_scan_blob(const uint8_t *pat, uint32_t plen, uint64_t lo, uint64_t hi) {
    int hits = 0;
    for (uint64_t pg = lo; pg < hi; pg += 0x1000) {
        if (!pte_present_4k(pg)) continue;
        uint8_t *p = (uint8_t *)pg;
        for (uint32_t i = 0; i + plen <= 4096; i++) {
            uint32_t k = 0; while (k < plen && p[i + k] == pat[k]) k++;
            if (k == plen) {
                kputs("BHIT "); kputh(pg + i, 16); kputc('\n');
                hits++;
                uint64_t hs = pg + i;
                if ((hs & 0xfff) >= 128) hex_dump((const uint8_t *)(hs - 128), 256);
                else hex_dump((const uint8_t *)pg, 256);
                kputc('\n');
            }
        }
    }
    kputs("BDONE "); kputh((uint64_t)hits, 8); kputc('\n');
}


/* round 150: helpers for mapping the forged chrome.exe image */
void wv_map_fixed(uint64_t va, uint64_t pa, uint64_t size) {
    for (uint64_t o = 0; o < size; o += 0x1000) map_phys_4k(va + o, pa + o);
}
uint64_t wv_alloc_phys(uint64_t pages) {
    uint64_t r = (g_phys_next + 0xfff) & ~0xfffULL;
    g_phys_next = r + pages * 0x1000;
    return r;
}


/* round 155: read-trap for the HostFile path page (#PF recovery) */
static uint64_t g_pf_va, g_pf_pa;
void wv_set_trap_page(uint64_t va, uint64_t pa) { g_pf_va = va; g_pf_pa = pa; }
void wv_unmap_4k_export(uint64_t va) { unmap_4k(va); }
void wv_map_4k_export(uint64_t va, uint64_t pa) { map_phys_4k(va, pa); }
int wv_fix_pf(uint64_t cr2) {
    if (g_pf_va && cr2 >= g_pf_va && cr2 < g_pf_va + 0x1000) { map_phys_4k(g_pf_va, g_pf_pa); return 1; }
    return 0;
}
