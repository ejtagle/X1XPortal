/* CDM host interface for the bare-metal Widevine CDM run.
   Vtable order matches ChromeWidevineCdm Host_11 (see native/x1xwvforge.cpp).
   Windows-ABI thunks (ids 10000.. / 10100.. / 10200..) land here via
   wv_dispatch() with the saved Windows arg registers in args[0..3]. */
#include <stdint.h>

extern void kputs(const char *);
extern void kputc(char);
extern void kputh(uint64_t v, int digits);
extern uint64_t win_call3(uint64_t, uint64_t, uint64_t, uint64_t);
extern uint64_t win_call4(uint64_t, uint64_t, uint64_t, uint64_t, uint64_t);

extern uint64_t wv_host_thunks[19];
extern uint64_t wv_buf_thunks[5];
extern uint64_t wv_fio_thunks[4];
extern char wv_gethost_thunk[];

static inline uint64_t sarg(uint64_t *args, int n) {
    return *(uint64_t *)(args[4] + 40 + 8 * (n - 5));
}

static uint64_t g_arena = 0x1F000000ULL;
static void zz(uint64_t a, uint64_t n) {
    asm volatile("rep stosb" : "+D"(a) : "a"(0), "c"(n) : "memory");
}
static uint64_t arena_alloc(uint64_t n) {
    uint64_t p = (g_arena + 15) & ~15ULL;
    g_arena = p + ((n + 15) & ~15ULL);
    zz(p, n);
    return p;
}
static void memcopy(void *d, const void *s, uint64_t n) {
    uint8_t *a = (uint8_t *)d; const uint8_t *b = (const uint8_t *)s;
    for (uint64_t i = 0; i < n; i++) a[i] = b[i];
}

static uint64_t g_host_obj[4] __attribute__((aligned(16)));
static uint64_t g_host_vtbl[19] __attribute__((aligned(16)));
static uint64_t g_buf_vtbl[5] __attribute__((aligned(16)));
static uint64_t g_fio_vtbl[4] __attribute__((aligned(16)));

static uint64_t g_cdm = 0;
static uint64_t *g_cdm_vtbl = 0;

static int g_init_called = 0;
static int g_init_success = 0;
static uint32_t g_reject_promise = 0, g_reject_exc = 0, g_reject_code = 0;
static int g_reject_count = 0;
static uint32_t g_resolve_promise = 0;
static uint64_t g_sess_ptr = 0; static uint32_t g_sess_len = 0;
static uint64_t g_msg_ptr = 0; static uint32_t g_msg_len = 0; static int g_msg_count = 0;
static uint64_t g_now_ms = 1000000;
static uint64_t g_wall_base = 1798515000ULL; /* ~2026-12-29 (current wall clock) */

struct Buf { uint64_t vtbl; uint64_t data; uint32_t cap; uint32_t size; };

/* --- timers (single-threaded; pumped explicitly by kernel) --- */
#define MAX_TIMERS 64
static struct { uint64_t ctx; uint64_t due; } g_timers[MAX_TIMERS];
static int g_ntimers = 0;

void host_init(void) {
    for (int i = 0; i < 19; i++) g_host_vtbl[i] = wv_host_thunks[i];
    for (int i = 0; i < 5; i++) g_buf_vtbl[i] = wv_buf_thunks[i];
    for (int i = 0; i < 4; i++) g_fio_vtbl[i] = wv_fio_thunks[i];
    g_host_obj[0] = (uint64_t)g_host_vtbl;
    g_host_obj[1] = 0;
}
void host_set_cdm(uint64_t cdm) {
    g_cdm = cdm;
    g_cdm_vtbl = *(uint64_t **)cdm;
    kputs("host_set_cdm cdm="); kputh(cdm, 16);
    kputs(" vtbl="); kputh((uint64_t)g_cdm_vtbl, 16); kputc('\n');
}
uint64_t host_get_cdm(void) { return g_cdm; }
int host_get_init(void) { return g_init_called ? (g_init_success ? 1 : -1) : 0; }
uint32_t host_get_msg_len(void) { return g_msg_len; }
uint64_t host_get_msg_ptr(void) { return g_msg_ptr; }
uint32_t host_get_session_len(void) { return g_sess_len; }
uint64_t host_get_session_ptr(void) { return g_sess_ptr; }
int host_get_msg_count(void) { return g_msg_count; }

uint64_t buf_dispatch(uint64_t i, uint64_t *args) {
    struct Buf *b = (struct Buf *)args[0];
    if (i == 0) return 0;                 /* Destroy */
    if (i == 1) return b->cap;            /* Capacity */
    if (i == 2) return b->data;           /* Data */
    if (i == 3) { b->size = (uint32_t)args[1]; return 0; }  /* SetSize */
    if (i == 4) return b->size;           /* Size */
    return 0;
}

struct Fio {
    uint64_t vtbl;      /* 0 */
    uint64_t client;    /* 8 */
    uint64_t name_ptr;  /* 16 */
    uint32_t name_len;  /* 24 */
    uint32_t opened;    /* 28 */
};
#define FIO_MAXFILES 16
static struct {
    uint64_t name_ptr; uint32_t name_len; uint32_t size; uint64_t data_ptr;
} g_files[FIO_MAXFILES];
static int g_nfiles = 0;

static int fio_find(uint64_t np, uint32_t nl) {
    for (int i = 0; i < g_nfiles; i++) {
        if (g_files[i].name_len == nl) {
            const uint8_t *a = (const uint8_t *)g_files[i].name_ptr;
            const uint8_t *b = (const uint8_t *)np;
            int eq = 1;
            for (uint32_t k = 0; k < nl; k++) if (a[k] != b[k]) { eq = 0; break; }
            if (eq) return i;
        }
    }
    return -1;
}
static void fio_pname(uint64_t np, uint32_t nl) {
    kputc('"');
    for (uint32_t i = 0; i < nl && i < 120; i++) {
        char c = ((const char *)np)[i];
        kputc((c >= 32 && c < 127) ? c : '?');
    }
    kputc('"');
}

uint64_t fio_dispatch(uint64_t i, uint64_t *args) {
    struct Fio *f = (struct Fio *)args[0];
    uint64_t *cv = f->client ? *(uint64_t **)f->client : 0;
    if (i == 0) {                                  /* Open(self, name, nameSize) */
        uint64_t np = args[1]; uint32_t nl = (uint32_t)args[2];
        kputs("[fio] Open "); fio_pname(np, nl);
        kputs(" len="); kputh(nl, 8); kputc('\n');
        if (f->opened) {
            kputs("[fio] Open -> inUse\n");
            if (cv) win_call3(cv[0], f->client, 1, 0);
            return 0;
        }
        f->name_ptr = np; f->name_len = nl; f->opened = 1;
        if (cv) win_call3(cv[0], f->client, 0, 0);
        return 0;
    }
    if (i == 1) {                                  /* Read(self) */
        int idx = f->name_len ? fio_find(f->name_ptr, f->name_len) : -1;
        uint64_t dp = 0; uint32_t ds = 0;
        if (idx >= 0) { dp = g_files[idx].data_ptr; ds = g_files[idx].size; }
        kputs("[fio] Read "); fio_pname(f->name_ptr, f->name_len);
        kputs(" -> "); kputh(ds, 8); kputc('\n');
        if (cv) win_call4(cv[1], f->client, 0, dp, ds);
        return 0;
    }
    if (i == 2) {                                  /* Write(self, data, size) */
        uint64_t dp = args[1]; uint32_t ds = (uint32_t)args[2];
        kputs("[fio] Write "); fio_pname(f->name_ptr, f->name_len);
        kputs(" size="); kputh(ds, 8); kputc('\n');
        int idx = fio_find(f->name_ptr, f->name_len);
        if (idx < 0 && g_nfiles < FIO_MAXFILES) {
            idx = g_nfiles++;
            g_files[idx].name_ptr = f->name_ptr;
            g_files[idx].name_len = f->name_len;
            g_files[idx].data_ptr = 0; g_files[idx].size = 0;
        }
        if (idx >= 0) {
            uint64_t nd = arena_alloc(ds ? ds : 1);
            memcopy((void *)nd, (const void *)dp, ds);
            g_files[idx].data_ptr = nd; g_files[idx].size = ds;
        }
        if (cv) win_call3(cv[2], f->client, 0, 0);
        return 0;
    }
    if (i == 3) {                                  /* Close(self) */
        kputs("[fio] Close\n");
        f->opened = 0;
        return 0;
    }
    return 0;
}

uint64_t host_dispatch(uint64_t i, uint64_t *args) {
    if (i == 50) {                        /* GetCdmHost(version, userData) */
        kputs("[host] GetCdmHost version="); kputh(args[0], 4); kputc('\n');
        return (uint64_t)g_host_obj;
    }
    if (i == 0) {                         /* Allocate(host, capacity) -> Buffer* */
        uint32_t cap = (uint32_t)args[1];
        struct Buf *b = (struct Buf *)arena_alloc(24);
        b->vtbl = (uint64_t)g_buf_vtbl;
        b->data = arena_alloc(cap ? cap : 1);
        b->cap = cap; b->size = 0;
        kputs("[host] Allocate cap="); kputh(cap, 8); kputs(" -> "); kputh((uint64_t)b, 16); kputc('\n');
        return (uint64_t)b;
    }
    if (i == 1) {                         /* SetTimer(host, delay, ctx) */
        int64_t delay = (int64_t)args[1];
        if (g_ntimers < MAX_TIMERS) {
            g_timers[g_ntimers].ctx = args[2];
            g_timers[g_ntimers].due = g_now_ms + (delay < 0 ? 0 : (uint64_t)delay);
            g_ntimers++;
        }
        kputs("[host] SetTimer delay="); kputh((uint64_t)delay, 8); kputs(" ctx="); kputh(args[2], 16); kputc('\n');
        return 0;
    }
    if (i == 2) {                         /* GetCurrentWallTime -> double in xmm0 */
        double d = (double)g_wall_base + (double)g_now_ms / 1000.0;
        asm volatile("movsd %0, %%xmm0" :: "x"(d));
        return 0;
    }
    if (i == 3) {                         /* OnInitialized(host, success) */
        g_init_called = 1; g_init_success = (int)(args[1] & 0xff);
        kputs("[host] OnInitialized "); kputh((uint64_t)g_init_success, 2); kputc('\n');
        return 0;
    }
    if (i == 4) {                         /* OnResolveKeyStatusPromise */
        kputs("[host] OnResolveKeyStatusPromise promise="); kputh(args[1], 8);
        kputs(" status="); kputh(args[2], 8); kputc('\n');
        return 0;
    }
    if (i == 5) {                         /* OnResolveNewSessionPromise(host, pid, sid, len) */
        uint32_t len = (uint32_t)args[3];
        kputs("[host] OnResolveNewSessionPromise promise="); kputh(args[1], 8);
        kputs(" len="); kputh(len, 8); kputc('\n');
        if (len && len < 65536 && args[2]) {
            g_sess_ptr = arena_alloc(len + 1);
            memcopy((void *)g_sess_ptr, (void *)args[2], len);
            *((uint8_t *)g_sess_ptr + len) = 0;
            g_sess_len = len;
        }
        g_resolve_promise = (uint32_t)args[1];
        return 0;
    }
    if (i == 6) {                         /* OnResolvePromise(host, pid) */
        kputs("[host] OnResolvePromise "); kputh(args[1], 8); kputc('\n');
        g_resolve_promise = (uint32_t)args[1];
        return 0;
    }
    if (i == 7) {                         /* OnRejectPromise(host, pid, exc, sys, msg, len) */
        g_reject_promise = (uint32_t)args[1];
        g_reject_exc = (uint32_t)args[2];
        g_reject_code = (uint32_t)args[3];
        g_reject_count++;
        kputs("[host] OnRejectPromise promise="); kputh(args[1], 8);
        kputs(" exc="); kputh(args[2], 8); kputs(" sys="); kputh(args[3], 8);
        kputs(" msglen="); kputh(sarg(args, 6), 8); kputc('\n');
        return 0;
    }
    if (i == 8) {                         /* OnSessionMessage(host, sid, sidlen, type, msg, len) */
        uint32_t mt = (uint32_t)args[3];
        uint64_t mp = sarg(args, 5);
        uint32_t ml = (uint32_t)sarg(args, 6);
        kputs("[host] OnSessionMessage type="); kputh(mt, 8);
        kputs(" len="); kputh(ml, 8); kputc('\n');
        if (ml && mp) {
            g_msg_ptr = arena_alloc(ml);
            memcopy((void *)g_msg_ptr, (void *)mp, ml);
            g_msg_len = ml;
            g_msg_count++;
        }
        return 0;
    }
    if (i == 9) {                         /* OnSessionKeysChange(host, sid..., add, info, count) */
        kputs("[host] OnSessionKeysChange hasAdditional="); kputh(args[3], 2);
        kputs(" count="); kputh(sarg(args, 6), 8); kputc('\n');
        return 0;
    }
    if (i == 10) {                        /* OnExpirationChange (double in xmm3, ignored) */
        kputs("[host] OnExpirationChange\n");
        return 0;
    }
    if (i == 11) { kputs("[host] OnSessionClosed\n"); return 0; }
    if (i == 12) { kputs("[host] SendPlatformChallenge\n"); return 0; }
    if (i == 13) {                        /* EnableOutputProtection */
        kputs("[host] EnableOutputProtection\n");
        if (g_cdm_vtbl) win_call4(g_cdm_vtbl[17], g_cdm, 0, 2, 1);
        return 0;
    }
    if (i == 14) {                        /* QueryOutputProtectionStatus */
        kputs("[host] QueryOutputProtectionStatus\n");
        if (g_cdm_vtbl) win_call4(g_cdm_vtbl[17], g_cdm, 0, 2, 1);
        return 0;
    }
    if (i == 15) { kputs("[host] OnDeferredInitializationDone\n"); return 0; }
    if (i == 16) {                        /* CreateFileIO(host, client) */
        struct Fio *f = (struct Fio *)arena_alloc(sizeof(struct Fio));
        f->vtbl = (uint64_t)g_fio_vtbl;
        f->client = args[1];
        f->name_ptr = 0; f->name_len = 0; f->opened = 0;
        kputs("[host] CreateFileIO client="); kputh(args[1], 16);
        kputs(" -> "); kputh((uint64_t)f, 16); kputc('\n');
        return (uint64_t)f;
    }
    if (i == 17) {                        /* RequestStorageId(host, version) */
        kputs("[host] RequestStorageId version="); kputh(args[1], 8); kputc('\n');
        static const uint8_t sid[16] = { 'x','1','x','w','v','-','s','t','o','r','a','g','e','-','1','!' };
        if (g_cdm_vtbl) win_call4(g_cdm_vtbl[18], g_cdm, args[1], (uint64_t)sid, 16);
        kputs("[host] SetStorageId called\n");
        return 0;
    }
    if (i == 18) {                        /* ReportMetrics(host, name, value) */
        kputs("[host] ReportMetrics "); kputh(args[1], 8); kputc('\n');
        return 0;
    }
    return 0;
}

/* fire expired timers: call cdm vtable[8] (TimerExpired(cdm, ctx)) */
int host_pump(void) {
    int fired = 0;
    g_now_ms += 500;
    for (int i = 0; i < g_ntimers; i++) {
        if (g_timers[i].ctx && g_timers[i].due <= g_now_ms) {
            uint64_t ctx = g_timers[i].ctx;
            g_timers[i].ctx = 0;
            if (g_cdm_vtbl) {
                win_call3(g_cdm_vtbl[8], g_cdm, ctx, 0);
                fired++;
            }
        }
    }
    return fired;
}

/* called at wv_dispatch top: let time pass + fire due timers (re-entrant) */
void wv_timer_pump(void) {
    static int pumping = 0;
    if (!g_ntimers || pumping) return;
    pumping = 1;
    host_pump();
    pumping = 0;
}
