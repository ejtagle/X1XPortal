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
static uint64_t g_wall_base = 1700000000ULL;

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

uint64_t fio_dispatch(uint64_t i, uint64_t *args) {
    (void)args;
    kputs("[fio] method "); kputh(i, 4); kputc('\n');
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
        kputs("[host] CreateFileIO client="); kputh(args[1], 16); kputc('\n');
        return 0;                         /* not implemented yet */
    }
    if (i == 17) {                        /* RequestStorageId(host, version) */
        kputs("[host] RequestStorageId version="); kputh(args[1], 8); kputc('\n');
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
