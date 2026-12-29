/* Freestanding 64-bit kernel. Runs in long mode; COM1 (0x3F8) diagnostics,
   every char also mirrored to port 0xE9 (Bochs log). */
#include <stdint.h>
#include "wvimports.h"

static void zero_range(uint64_t addr, uint64_t len);
static void memcpy_f(uint64_t d, uint64_t s, uint64_t n);

#define COM1 0x3F8
#define E9   0xE9

static inline void outb(uint16_t port, uint8_t val) {
    __asm__ volatile("outb %0, %1" :: "a"(val), "Nd"(port));
}
static inline uint8_t inb(uint16_t port) {
    uint8_t v;
    __asm__ volatile("inb %1, %0" : "=a"(v) : "Nd"(port));
    return v;
}
static inline void outw(uint16_t port, uint16_t val) {
    __asm__ volatile("outw %0, %1" :: "a"(val), "Nd"(port));
}
static inline uint16_t inw(uint16_t port) {
    uint16_t v;
    __asm__ volatile("inw %1, %0" : "=a"(v) : "Nd"(port));
    return v;
}

void serial_init(void) {
    outb(COM1 + 1, 0x00);   /* IER: disable interrupts */
    outb(COM1 + 3, 0x80);   /* LCR: DLAB on */
    outb(COM1 + 0, 0x01);   /* DLL = 1 -> 115200 baud */
    outb(COM1 + 1, 0x00);   /* DLH = 0 */
    outb(COM1 + 3, 0x03);   /* LCR: 8N1, DLAB off */
    outb(COM1 + 4, 0x0B);   /* MCR: DTR/RTS/OUT2 */
}
void kputc(char c) {
    while ((inb(COM1 + 5) & 0x20) == 0) { /* wait THR empty */ }
    outb(COM1, (uint8_t)c);
    outb(E9, (uint8_t)c);
}
void kputs(const char *s) {
    while (*s) { if (*s == '\n') kputc('\r'); kputc(*s++); }
}
void kputh(uint64_t v, int digits) {
    kputs("0x");
    for (int i = digits - 1; i >= 0; i--) kputc("0123456789abcdef"[(v >> (i * 4)) & 0xF]);
}

/* ---- minimal IDT so faults print instead of triple-faulting ---- */
struct idt_entry {
    uint16_t lo; uint16_t sel; uint8_t ist; uint8_t attr;
    uint16_t mid; uint32_t hi; uint32_t zero;
} __attribute__((packed));
static struct idt_entry g_idt[256];
extern uint64_t isr_table[256];

int exception_report(uint64_t vec, uint64_t *sp) {
    extern uint64_t ex_regs[16];
    kputs("\n!!! EXCEPTION vec="); kputh(vec, 2); kputc('\n');
    for (int i = 0; i < 8; i++) { kputh(sp[i], 16); kputc(' '); }
    kputc('\n');
    uint64_t cr2;
    __asm__ volatile("mov %%cr2, %0" : "=r"(cr2));
    kputs("CR2="); kputh(cr2, 16); kputc('\n');
    kputs("REGS:");
    for (int i = 0; i < 15; i++) { kputc(' '); kputh(ex_regs[i], 16); }
    kputc('\n');
    /* the CPU pushes an error code only for these vectors */
    int herr = (vec == 8 || vec == 10 || vec == 11 || vec == 12 || vec == 13 ||
                vec == 14 || vec == 17 || vec == 21 || vec == 29);
    uint64_t *fr = sp + 1 + (herr ? 1 : 0);   /* fr: RIP,CS,RFLAGS,RSP,SS */
    uint64_t *stk = (uint64_t *)fr[3];
    kputs("STACK:");
    for (int i = 0; i < 40; i++) { kputc(' '); kputh(stk[i], 16); }
    kputc('\n');
    kputs("STK-8:"); kputh(stk[-1], 16); kputc('\n');
    kputs("CODEREFS:");
    for (int i = 0; i < 512; i++) {
        uint64_t v = stk[i];
        if (v >= 0x180000000ULL && v < 0x181000000ULL) { kputc(' '); kputh(v, 16); }
    }
    kputc('\n');
    if (vec == 14) {
        extern int wv_fix_pf(uint64_t cr2);
        if (wv_fix_pf(cr2)) { kputs("PF-RECOVER\n"); return 1; }
    }
    for (;;) __asm__ volatile("hlt");
    return 0;
}

static void idt_install(void) {
    for (int i = 0; i < 256; i++) {
        uint64_t h = isr_table[i];
        g_idt[i].lo = (uint16_t)h; g_idt[i].sel = 0x18;
        g_idt[i].ist = 0; g_idt[i].attr = 0x8E;
        g_idt[i].mid = (uint16_t)(h >> 16); g_idt[i].hi = (uint32_t)(h >> 32);
        g_idt[i].zero = 0;
    }
    struct { uint16_t limit; uint64_t base; } __attribute__((packed)) idtr;
    idtr.limit = 256 * 16 - 1; idtr.base = (uint64_t)g_idt;
    __asm__ volatile("lidt %0" :: "m"(idtr));
}

/* ---- fake TEB/PEB + GS_BASE (for __chkstk gs:[0x10], TLS etc.) ---- */
int ata_read_sector(uint32_t lba, void *dst);
static void load_chrome_exe(void) {
    extern uint64_t wv_alloc_phys(uint64_t pages);
    extern void wv_map_fixed(uint64_t va, uint64_t pa, uint64_t size);
    const uint32_t szf = 4819096;
    uint8_t *tmp = (uint8_t *)0x1D000000ULL;
    for (uint32_t s = 0; s < (szf + 511) / 512; s++) ata_read_sector(65536 + s, tmp + s * 512);
    uint32_t e = *(uint32_t *)(tmp + 0x3c);
    uint16_t nsec = *(uint16_t *)(tmp + e + 6);
    uint16_t optsz = *(uint16_t *)(tmp + e + 20);
    uint32_t opt = e + 24;
    uint32_t sz = *(uint32_t *)(tmp + opt + 56);
    uint32_t hdrsz = *(uint32_t *)(tmp + opt + 60);
    uint64_t ib = 0x140000000ULL;
    uint64_t pa = wv_alloc_phys((sz + 0xfff) / 0x1000);
    wv_map_fixed(ib, pa, (sz + 0xfff) & ~0xfffULL);
    zero_range(pa, sz);
    memcpy_f(ib, (uint64_t)tmp, hdrsz);
    uint8_t *sh = tmp + e + 24 + optsz;
    for (int i = 0; i < nsec; i++) {
        uint32_t va = *(uint32_t *)(sh + 40 * i + 12);
        uint32_t rawsz = *(uint32_t *)(sh + 40 * i + 16);
        uint32_t rawptr = *(uint32_t *)(sh + 40 * i + 20);
        if (rawsz) memcpy_f(ib + va, (uint64_t)(tmp + rawptr), rawsz);
    }
    kputs("chrome.exe mapped at 0x140000000, SizeOfImage="); kputh(sz, 8); kputc('\n');
}

static void teb_install(void) {
    zero_range(0x02000000ULL, 0x4000);
    uint64_t teb = 0x02000000ULL;
    *(uint64_t *)(teb + 0x08) = 0x210000ULL;   /* StackBase */
    *(uint64_t *)(teb + 0x10) = 0x100000ULL;   /* StackLimit */
    *(uint64_t *)(teb + 0x30) = teb;           /* TEB self */
    *(uint64_t *)(teb + 0x40) = 0x1a2bULL;     /* UniqueProcess */
    *(uint64_t *)(teb + 0x48) = 1ULL;          /* UniqueThread */
    uint64_t peb = 0x02001000ULL;
    *(uint64_t *)(teb + 0x60) = peb;           /* ProcessEnvironmentBlock */
    *(uint64_t *)(peb + 0x10) = 0x180000000ULL; /* ImageBaseAddress */
    *(uint64_t *)(peb + 0x30) = 0x55550000ULL; /* ProcessHeap */

    /* PEB_LDR_DATA + module list (PEB->Ldr at 0x18) */
    static uint16_t nm_main[] = {'w','i','d','e','v','i','n','e','c','d','m','.','d','l','l',0};
    static uint16_t nm_k32[]  = {'K','E','R','N','E','L','3','2','.','D','L','L',0};
    static uint16_t nm_nt[]   = {'n','t','d','l','l','.','d','l','l',0};
    /* round 150: a chrome.exe module entry (not loaded code; only for module lookup) */
    static uint16_t nm_chr[]  = {'c','h','r','o','m','e','.','e','x','e',0};
    uint64_t ldr = 0x02003000ULL;
    uint64_t ents[4] = { 0x02004000ULL, 0x02004100ULL, 0x02004200ULL, 0x02004400ULL };
    uint16_t *nms[4] = { nm_main, nm_k32, nm_nt, nm_chr };
    uint64_t bases[4] = { 0x180000000ULL, 0x7ff800000000ULL, 0x7ff900000000ULL, 0x140000000ULL };
    uint64_t sizes[4] = { 0x50fa000ULL, 0x100000ULL, 0x100000ULL, 0x4c0000ULL };
    zero_range(0x02004000ULL, 0x1000);
    *(uint32_t *)(ldr + 0) = 0x58;
    *(uint8_t *)(ldr + 4) = 1;
    *(uint64_t *)(peb + 0x18) = ldr;
    for (int k = 0; k < 4; k++) {
        uint8_t *e = (uint8_t *)ents[k];
        for (int li = 0; li < 3; li++) {
            uint64_t off = (uint64_t)li * 0x10;
            uint64_t head = ldr + 0x10 + off;
            uint64_t fl = (k < 3) ? ents[k + 1] + off : head;
            uint64_t bl = (k > 0) ? ents[k - 1] + off : head;
            *(uint64_t *)(e + off) = fl;
            *(uint64_t *)(e + off + 8) = bl;
            if (k == 0) { *(uint64_t *)head = ents[0] + off; *(uint64_t *)(head + 8) = ents[3] + off; }
        }
        *(uint64_t *)(e + 0x30) = bases[k];
        *(uint64_t *)(e + 0x38) = 0;
        *(uint64_t *)(e + 0x40) = sizes[k];
        int len = 0; while (nms[k][len]) len++;
        *(uint16_t *)(e + 0x48) = (uint16_t)(len * 2);
        *(uint16_t *)(e + 0x4A) = (uint16_t)(len * 2 + 2);
        *(uint64_t *)(e + 0x50) = (uint64_t)nms[k];
        *(uint16_t *)(e + 0x58) = (uint16_t)(len * 2);
        *(uint16_t *)(e + 0x5A) = (uint16_t)(len * 2 + 2);
        *(uint64_t *)(e + 0x60) = (uint64_t)nms[k];
    }

    /* round 150: forge the process image as chrome.exe (native 9.9 trick) */
    *(uint64_t *)(peb + 0x10) = 0x140000000ULL;   /* ImageBaseAddress = mapped chrome.exe */
    {
        uint64_t pp = 0x02007000ULL;
        zero_range(pp, 0x400);
        *(uint64_t *)(peb + 0x20) = pp;              /* ProcessParameters */
        uint16_t *ip = (uint16_t *)0x02007800ULL;
        const char *ps = "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe";
        int pn = 0; while (ps[pn]) pn++;
        for (int i = 0; i < pn; i++) ip[i] = (uint16_t)(uint8_t)ps[i];
        ip[pn] = 0;
        *(uint16_t *)(pp + 0x60) = (uint16_t)(pn * 2);      /* ImagePathName.Length */
        *(uint16_t *)(pp + 0x62) = (uint16_t)(pn * 2 + 2);  /* MaximumLength */
        *(uint64_t *)(pp + 0x68) = (uint64_t)ip;            /* Buffer */
    }

    /* implicit TLS: index 0, array at 0x02000800, block at 0x02002000 */
    uint64_t tlsarray = 0x02000800ULL;
    *(uint64_t *)(teb + 0x58) = tlsarray;      /* ThreadLocalStoragePointer */
    uint64_t tlsblock = 0x02002000ULL;
    zero_range(tlsblock, 0x1000);
    *(uint64_t *)(tlsarray) = tlsblock;
    memcpy_f(tlsblock, 0x1850f1000ULL, 0x1f0ULL);
    *(uint32_t *)0x1815ce888ULL = 0;           /* _tls_index = 0 */

    uint32_t lo = (uint32_t)teb, hi = (uint32_t)(teb >> 32);
    __asm__ volatile("wrmsr" :: "c"(0xC0000101u), "a"(lo), "d"(hi));
}

/* ---------------- ATA PIO (primary master, LBA28) ---------------- */
#define ATA_BASE 0x1F0
static int ata_wait_ready(void) {
    for (int i = 0; i < 20000000; i++) {
        uint8_t st = inb(ATA_BASE + 7);
        if (!(st & 0x80)) return (int)st;
    }
    return -1;
}
int ata_read_sector(uint32_t lba, void *dst) {
    int st = ata_wait_ready();
    if (st < 0 || (st & 0x01)) return -1;
    outb(ATA_BASE + 6, (uint8_t)(0xE0 | ((lba >> 24) & 0x0F)));
    outb(ATA_BASE + 2, 1);
    outb(ATA_BASE + 3, (uint8_t)lba);
    outb(ATA_BASE + 4, (uint8_t)(lba >> 8));
    outb(ATA_BASE + 5, (uint8_t)(lba >> 16));
    outb(ATA_BASE + 7, 0x20);
    for (int i = 0; i < 20000000; i++) {
        uint8_t s = inb(ATA_BASE + 7);
        if (s & 0x80) continue;
        if (s & 0x01) return -2;
        if (s & 0x08) break;
    }
    for (int i = 0; i < 256; i++) ((uint16_t *)dst)[i] = inw(ATA_BASE);
    return 0;
}

/* ---------------- image mapping ---------------- */
#define IMAGE_BASE 0x180000000ULL
#define IMAGE_PHYS 0x04000000ULL
#define RAW_BUF    0x10000000ULL
#define DLL_LBA 2048UL
#define DLL_SIZE 22970008UL
#define DLL_SECTORS ((DLL_SIZE + 511UL) / 512UL)
#define IMG_PAGES 48

static void map_image(void) {
    volatile uint64_t *pdpt = (volatile uint64_t *)0x301000;
    pdpt[6] = 0x303007ULL;
    volatile uint64_t *pd = (volatile uint64_t *)0x303000;
    for (int j = 0; j < IMG_PAGES; j++)
        pd[j] = ((uint64_t)(IMAGE_PHYS + (uint64_t)j * 0x200000ULL)) | 0x83ULL;
}

static void zero_range(uint64_t addr, uint64_t len) {
    asm volatile("rep stosb" : "+D"(addr) : "a"(0), "c"(len) : "memory");
}
static void memcpy_f(uint64_t d, uint64_t s, uint64_t n) {
    asm volatile("rep movsb" : "+D"(d), "+S"(s) : "c"(n) : "memory");
}
static int kstrcmp(const char *a, const char *b) {
    while (*a && *a == *b) { a++; b++; }
    return (unsigned char)*a - (unsigned char)*b;
}

/* ---- fake system DLL images (export tables only) ---- */
#define FAKE_K32_VA     0x7ff800000000ULL
#define FAKE_NTDLL_VA   0x7ff900000000ULL
#define FAKE_K32_PHYS   0x1E000000ULL
#define FAKE_NTDLL_PHYS 0x1E800000ULL
#define FAKE_K32_LBA    48000UL
#define FAKE_NTDLL_LBA  49000UL

extern void wv_map_range(uint64_t va, uint64_t pa, uint64_t size);
extern void wv_ext_register(uint32_t id, const char *name);
extern char wv_ext_common[];

static uint32_t g_ext_id = 1000;

static void load_one_fake(uint32_t lba, uint64_t phys, uint64_t va, const char *tag) {
    uint8_t *hdr = (uint8_t *)phys;
    if (ata_read_sector(lba, hdr) != 0) { kputs("fake read err\n"); return; }
    uint32_t pe = *(uint32_t *)(hdr + 0x3c);
    uint32_t size = *(uint32_t *)(hdr + pe + 24 + 56);
    uint32_t nsec = (size + 511) / 512;
    for (uint32_t s = 1; s < nsec; s++)
        ata_read_sector(lba + s, (void *)(phys + (uint64_t)s * 512));
    wv_map_range(va, phys, size);
    uint8_t *opt = hdr + pe + 24;
    uint32_t er = *(uint32_t *)(opt + 112);
    uint8_t *exp = hdr + er;
    uint32_t nn = *(uint32_t *)(exp + 24);
    uint32_t aof = *(uint32_t *)(exp + 28);
    uint32_t aon = *(uint32_t *)(exp + 32);
    uint32_t aono = *(uint32_t *)(exp + 36);
    for (uint32_t i = 0; i < nn; i++) {
        uint32_t nm = *(uint32_t *)(hdr + aon + 4 * i);
        uint16_t ord = *(uint16_t *)(hdr + aono + 2 * i);
        uint32_t fn = *(uint32_t *)(hdr + aof + 4 * ord);
        uint8_t *stub = hdr + fn;
        *(uint32_t *)(stub + 1) = g_ext_id;
        *(uint64_t *)(stub + 7) = (uint64_t)wv_ext_common;
        wv_ext_register(g_ext_id, (const char *)(hdr + nm));
        g_ext_id++;
    }
    kputs("fake "); kputs(tag); kputs(" size="); kputh(size, 8);
    kputs(" names="); kputh(nn, 8); kputs(" nextid="); kputh(g_ext_id, 8); kputc('\n');
}

extern uint64_t wv_thunks[WV_IMPORT_COUNT];
extern const char *wv_names[WV_IMPORT_COUNT];
extern uint64_t win_call3(uint64_t fn, uint64_t a, uint64_t b, uint64_t c);
extern uint64_t win_call4(uint64_t fn, uint64_t a, uint64_t b, uint64_t c, uint64_t d);
extern uint64_t win_call6(uint64_t fn, uint64_t a, uint64_t b, uint64_t c, uint64_t d, uint64_t e, uint64_t f);
extern void host_init(void);
extern void host_set_cdm(uint64_t cdm);
extern int host_get_init(void);
extern int host_pump(void);
extern uint32_t host_get_msg_len(void);
extern uint64_t host_get_msg_ptr(void);
extern int host_get_msg_count(void);
extern uint32_t host_get_session_len(void);
extern uint64_t host_get_session_ptr(void);
extern char wv_gethost_thunk[];
extern char syscall_entry[];
extern uint64_t sys_saved_rsp;
extern uint64_t sys_saved_rcx;
extern uint64_t syscall_dispatch(uint64_t nr, uint64_t a1, uint64_t a2, uint64_t a3, uint64_t a4);

extern volatile uint64_t sys_trace_on;
uint64_t syscall_dispatch(uint64_t nr, uint64_t a1, uint64_t a2, uint64_t a3, uint64_t a4) {
    kputs("[syscall] nr="); kputh(nr, 8);
    kputs(" a1="); kputh(a1, 16);
    kputs(" a2="); kputh(a2, 16);
    kputs(" a3="); kputh(a3, 16);
    kputs(" a4="); kputh(a4, 16);
    kputs(" a5="); kputh(*(uint64_t *)(sys_saved_rsp + 0x50), 16);
    kputs(" a5b="); kputh(*(uint64_t *)(sys_saved_rsp + 0x28), 16);
    kputs(" rip="); kputh(sys_saved_rcx, 16);
    kputs(" rsp="); kputh(sys_saved_rsp, 16);
    kputc('\n');
    if (nr == 0xb7 && a2 >= 0x200000 && a2 < 0x220000) {
        for (int i = 0; i < 0x100; i++) ((uint8_t *)a2)[i] = 0;
        kputs("  zeroed buffer at a2\n");
    }
    if (nr == 0x147 && a1 == 0x23) {   /* NtQuerySystemInformation(SystemKernelDebuggerInformation) */
        uint8_t *b = (uint8_t *)a2;
        b[0] = 0;   /* KernelDebuggerEnabled = FALSE */
        b[1] = 1;   /* KernelDebuggerNotPresent = TRUE */
        if (a4) *(uint32_t *)a4 = 2;
        kputs("  SystemKernelDebuggerInformation -> enabled=0 notpresent=1\n");
    }
    if (nr == 0x12a) {                 /* NtQueryInformationProcess(handle, class, buf, len, ...) */
        kputs("  NtQueryInformationProcess class="); kputh(a2, 4);
        kputs(" buf="); kputh(a3, 16); kputs(" len="); kputh(a4, 4); kputc('\n');
        uint64_t rl = *(uint64_t *)(sys_saved_rsp + 0x28);   /* ReturnLength* */
        if (rl) *(uint32_t *)rl = 8;                          /* (0x1e also needs this) */
        if (a2 == 7) {                      /* ProcessDebugPort = 0 */
            if (a3) *(uint64_t *)a3 = 0;
            kputs("  ProcessDebugPort=0 retlen=8\n");
            return 0;
        }
        if (a2 == 0x1e) {                   /* ProcessDebugObjectHandle: no debugger */
            if (a3) *(uint64_t *)a3 = 0;
            kputs("  ProcessDebugObjectHandle -> STATUS_PORT_NOT_SET\n");
            return 0xC0000353ULL;
        }
        if (a2 == 0x1f) {                   /* ProcessDebugFlags: NoDebugInherit=1 */
            if (a3) *(uint32_t *)a3 = 1;
            if (rl) *(uint32_t *)rl = 4;
            kputs("  ProcessDebugFlags -> 1 retlen=4\n");
            return 0;
        }
        /* NOTE: TF single-stepping is DETECTABLE anti-debug (RFLAGS.TF). Disabled;
           use the Bochs debugger instead. */
        sys_trace_on = 0;
    }
    if (nr == 0x19e) {                 /* NtSetInformationThread(-2, 0x11 ThreadHideFromDebugger, NULL, 0) */
        kputs("  NtSetInformationThread class="); kputh(a2, 4);
        kputs(" len="); kputh(a4, 4); kputc('\n');
        return 0;
    }
    if (nr == 0x12c) {                 /* NtQueryInformationThread */
        kputs("  NtQueryInformationThread class="); kputh(a2, 4);
        kputs(" buf="); kputh(a3, 16); kputs(" len="); kputh(a4, 4); kputc('\n');
        if (a2 == 0x11) {              /* ThreadHideFromDebugger: hidden=TRUE */
            if (a3) *(uint8_t *)a3 = 1;
            uint64_t rl = *(uint64_t *)(sys_saved_rsp + 0x28);
            if (rl) *(uint32_t *)rl = 1;
            kputs("  ThreadHideFromDebugger -> 1\n");
            return 0;
        }
        return 0;
    }
    return 0;
}

volatile uint64_t sys_trace_on = 0;
uint64_t g_db_count = 0;

void db_handler(uint64_t vec, uint64_t *frame) {
    (void)vec; (void)frame;
    /* TF single-step tracing removed (detectable anti-debug; not used). */
}

void hex_dump(const uint8_t *p, uint32_t n) {
    for (uint32_t i = 0; i < n; i++) {
        kputc("0123456789abcdef"[p[i] >> 4]);
        kputc("0123456789abcdef"[p[i] & 15]);
    }
}

static uint64_t rdmsr64(uint32_t msr) {
    uint32_t lo, hi;
    __asm__ volatile("rdmsr" : "=a"(lo), "=d"(hi) : "c"(msr));
    return ((uint64_t)hi << 32) | lo;
}
static void wrmsr64(uint32_t msr, uint64_t v) {
    __asm__ volatile("wrmsr" :: "c"(msr), "a"((uint32_t)v), "d"((uint32_t)(v >> 32)));
}
static void syscall_init(void) {
    uint64_t efer = rdmsr64(0xC0000080);
    wrmsr64(0xC0000080, efer | 1);                /* EFER.SCE */
    wrmsr64(0xC0000081, (uint64_t)0x18 << 32);   /* STAR: SYSCALL CS=0x18 SS=0x20 */
    wrmsr64(0xC0000082, (uint64_t)syscall_entry);/* LSTAR */
    wrmsr64(0xC0000084, 0);                      /* SFMASK */
    kputs("SYSCALL enabled\n");
}

/* Bind the PE import table to our thunks. Returns number bound. */
static int bind_imports(uint8_t *img, uint8_t *opt) {
    uint32_t imp_rva = *(uint32_t *)(opt + 112 + 8 * 1);
    uint8_t *imp = img + imp_rva;
    int bound = 0, unresolved = 0;
    for (int i = 0; i < 64; i++) {
        uint32_t oft = *(uint32_t *)(imp + 20 * i + 0);
        uint32_t nr  = *(uint32_t *)(imp + 20 * i + 12);
        uint32_t ft  = *(uint32_t *)(imp + 20 * i + 16);
        if (nr == 0) break;
        uint64_t *ilt = (uint64_t *)(img + (oft ? oft : ft));
        uint64_t *iat = (uint64_t *)(img + ft);
        for (int j = 0; ; j++) {
            uint64_t v = ilt[j];
            if (v == 0) break;
            if (v >> 63) { unresolved++; continue; }   /* ordinal import - none expected */
            const char *nm = (const char *)(img + (v & 0x7FFFFFFF) + 2);
            int found = -1;
            for (int k = 0; k < WV_IMPORT_COUNT; k++) {
                if (kstrcmp(nm, wv_names[k]) == 0) { found = k; break; }
            }
            if (found < 0) {
                kputs("UNRESOLVED IMPORT: "); kputs(nm); kputc('\n');
                unresolved++;
            } else {
                iat[j] = wv_thunks[found];
                bound++;
            }
        }
    }
    kputs("imports bound="); kputh((uint64_t)bound, 8);
    kputs(" unresolved="); kputh((uint64_t)unresolved, 8); kputc('\n');
    return bound;
}

void kernel_main(void) {
    serial_init();
    kputs("\nK1: kernel_main entered\n");
    idt_install();
    kputs("IDT installed\n");

    map_image();

    zero_range(IMAGE_PHYS, 0x50fa000ULL);

    for (uint32_t s = 0; s < (uint32_t)DLL_SECTORS; s++) {
        int r = ata_read_sector((uint32_t)(DLL_LBA + s), (void *)(IMAGE_PHYS + (uint64_t)s * 512));
        if (r != 0) {
            kputs("ATA ERROR at sector "); kputh(s, 8); kputs(" code "); kputh((uint64_t)(r & 0xffffffff), 8); kputc('\n');
            break;
        }
    }

    /* keep a raw copy at 0x10000000, then build the loaded image from it */
    memcpy_f(RAW_BUF, IMAGE_PHYS, DLL_SIZE);
    uint8_t *raw = (uint8_t *)RAW_BUF;
    uint8_t *img = (uint8_t *)IMAGE_BASE;

    uint32_t pe = *(uint32_t *)(raw + 0x3c);
    uint16_t nsec = *(uint16_t *)(raw + pe + 6);
    uint16_t optsz = *(uint16_t *)(raw + pe + 20);
    uint8_t *opt = raw + pe + 24;
    uint32_t size_hdr = *(uint32_t *)(opt + 60);

    /* zero the image, then copy the headers and every section to its RVA */
    zero_range(IMAGE_PHYS, 0x50fa000ULL);
    memcpy_f(IMAGE_BASE, RAW_BUF, size_hdr);
    uint8_t *sh = raw + pe + 24 + optsz;
    for (int i = 0; i < nsec; i++) {
        uint8_t *s = sh + 40 * i;
        uint32_t vsz = *(uint32_t *)(s + 8);
        uint32_t va = *(uint32_t *)(s + 12);
        uint32_t rawsz = *(uint32_t *)(s + 16);
        uint32_t rawptr = *(uint32_t *)(s + 20);
        if (rawsz) memcpy_f(IMAGE_BASE + va, RAW_BUF + rawptr, rawsz);
    }

    /* the optional header copy inside the image is at img + (opt - raw) */
    uint8_t *iopt = img + (opt - raw);
    bind_imports(img, iopt);

    load_chrome_exe();
    teb_install();

    load_one_fake(FAKE_K32_LBA, FAKE_K32_PHYS, FAKE_K32_VA, "kernel32");
    load_one_fake(FAKE_NTDLL_LBA, FAKE_NTDLL_PHYS, FAKE_NTDLL_VA, "ntdll");

    uint32_t tls_rva = *(uint32_t *)(iopt + 112 + 8 * 9);
    if (tls_rva) {
        uint64_t cb = *(uint64_t *)(img + tls_rva + 24);
        if (cb) {
            uint64_t fn = *(uint64_t *)cb;
            uint64_t r = win_call3(fn, IMAGE_BASE, 1, 0);
        }
    }

    uint64_t rt = win_call3(wv_thunks[WI_GetSystemTimeAsFileTime], 0, 0, 0);

    uint32_t entry_rva = *(uint32_t *)(img + pe + 24 + 16);
    uint64_t entry = IMAGE_BASE + entry_rva;
    uint64_t r = win_call3(entry, IMAGE_BASE, 1, 0);
    kputs("DllMain returned "); kputh(r, 16); kputc('\n');

    syscall_init();
    kputs("calling VerifyCdmHost_0...\n");
    {
        uint8_t *hp = (uint8_t *)0x1F900000ULL;      /* HostFile[3] */
        uint64_t path_va = 0x300000000ULL;           /* round 155: separate 4K mapping for strings */
        {
            extern uint64_t wv_alloc_phys(uint64_t pages);
            extern void wv_map_4k_export(uint64_t va, uint64_t pa);
            extern void wv_set_trap_page(uint64_t va, uint64_t pa);
            extern void wv_unmap_4k_export(uint64_t va);
            uint64_t ppa = wv_alloc_phys(1);
            wv_map_4k_export(path_va, ppa);
            zero_range(path_va, 0x1000);
            wv_set_trap_page(path_va, ppa);
        }
        uint16_t *sp = (uint16_t *)0x300000000ULL;   /* wide strings (4K page) */
        const char *names[3] = {
            "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
            "C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\chrome.dll",
            "C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113\\WidevineCdm\\_platform_specific\\win_x64\\widevinecdm.dll" };
        for (int i = 0; i < 3; i++) {
            uint16_t *p0 = sp;
            for (const char *q = names[i]; *q; q++) { *sp++ = (uint16_t)(uint8_t)*q; }
            *sp++ = 0;
            uint64_t *e = (uint64_t *)(hp + i * 24);
            e[0] = (uint64_t)p0; e[1] = 0x7001 + i * 2; e[2] = 0x7002 + i * 2;
        }
        { extern void wv_unmap_4k_export(uint64_t va);
          wv_unmap_4k_export(path_va);
          { volatile uint16_t zz = *(volatile uint16_t *)path_va; (void)zz; }  /* self-test: expect #PF + PF-RECOVER */
          wv_unmap_4k_export(path_va); }   /* trap again for the CDM */
        uint64_t vr = win_call3(0x1801d5050ULL, (uint64_t)hp, 3, 0);
        kputs("VerifyCdmHost_0 returned "); kputh(vr, 16); kputc('\n');
    }
    kputs("calling InitializeCdmModule_4...\n");
    uint64_t rr = win_call3(IMAGE_BASE + 0x1d4cd0ULL, 0, 0, 0);
    kputs("InitializeCdmModule_4 returned "); kputh(rr, 16); kputc('\n');
    { extern uint64_t wv_run_pending_thread(void); extern int wv_run_deferred_threads;
      if (wv_run_deferred_threads) wv_run_pending_thread(); }
    kputs("calling GetCdmVersion...\n");
    uint64_t vv = win_call3(IMAGE_BASE + 0x1d5040ULL, 0, 0, 0);
    kputs("GetCdmVersion returned "); kputh(vv, 16); kputc('\n');

    host_init();
    kputs("calling CreateCdmInstance(11, com.widevine.alpha, 16, gethost, 0)...\n");
    uint64_t cdm = win_call6(IMAGE_BASE + 0x1d4d90ULL, 11,
                             (uint64_t)"com.widevine.alpha", 16,
                             (uint64_t)wv_gethost_thunk, 0, 0);
    kputs("CreateCdmInstance returned "); kputh(cdm, 16); kputc('\n');
    if (cdm) {
        host_set_cdm(cdm);
        uint64_t *vt = *(uint64_t **)cdm;
        kputs("cdm vtbl[0]="); kputh(vt[0], 16); kputc('\n');
        kputs("calling Initialize(1,1,0)...\n");
        uint64_t ir = win_call4(vt[0], cdm, 1, 1, 0);
        kputs("Initialize returned "); kputh(ir, 16); kputc('\n');
        kputs("host init state="); kputh((uint64_t)(int64_t)host_get_init(), 16); kputc('\n');
        for (int i = 0; i < 50 && host_get_init() == 0; i++) host_pump();
        kputs("host init state after pump="); kputh((uint64_t)(int64_t)host_get_init(), 16); kputc('\n');
        kputs("host msg len="); kputh(host_get_msg_len(), 8); kputc('\n');

        static const uint8_t tears_pssh[] = {
            0x00,0x00,0x00,0x44,0x70,0x73,0x73,0x68,0x00,0x00,0x00,0x00,0xed,0xef,0x8b,0xa9,
            0x79,0xd6,0x4a,0xce,0xa3,0xc8,0x27,0xdc,0xd5,0x1d,0x21,0xed,0x00,0x00,0x00,0x24,
            0x08,0x01,0x12,0x01,0x35,0x1a,0x0d,0x77,0x69,0x64,0x65,0x76,0x69,0x6e,0x65,0x5f,
            0x74,0x65,0x73,0x74,0x22,0x0a,0x32,0x30,0x31,0x35,0x5f,0x74,0x65,0x61,0x72,0x73,
            0x7a,0x02,0x53,0x44 };
        kputs("calling CreateSession(promise=1, Temporary, Cenc, tears PSSH 68)...\n");
        uint64_t csr = win_call6(vt[3], cdm, 1, 0, 0, (uint64_t)tears_pssh, 68);
        kputs("CreateSession returned "); kputh(csr, 16); kputc('\n');
        for (int i = 0; i < 400 && host_get_msg_count() == 0; i++) host_pump();
        kputs("msg count="); kputh(host_get_msg_count(), 8);
        kputs(" msg len="); kputh(host_get_msg_len(), 8); kputc('\n');
        if (host_get_msg_len()) {
            uint8_t *mb = (uint8_t *)0x1FC00000ULL;
            const char *mg = "WVMBOX01";
            uint32_t last_seq = 0;
            int prev_count = host_get_msg_count();
            for (int round = 0; round < 8; round++) {
                kputs("CHALLENGE_HEX:");
                hex_dump((const uint8_t *)host_get_msg_ptr(), host_get_msg_len());
                kputc('\n');
                { extern void wv_scan_needle(const char *needle, uint64_t lo, uint64_t hi);
                  wv_scan_needle("widevine_cdm_version", 0x315000000000ULL, 0x315000600000ULL); }
                { static const uint8_t eh[64] = {
                    0xcf,0x83,0xe1,0x35,0x7e,0xef,0xb8,0xbd,0xf1,0x54,0x28,0x50,0xd6,0x6d,0x80,0x07,
                    0xd6,0x20,0xe4,0x05,0x0b,0x57,0x15,0xdc,0x83,0xf4,0xa9,0x21,0xd3,0x6c,0xe9,0xce,
                    0x47,0xd0,0xd1,0x3c,0x5d,0x85,0xf2,0xb0,0xff,0x83,0x18,0xd2,0x87,0x7e,0xec,0x2f,
                    0x63,0xb9,0x31,0xbd,0x47,0x41,0x7a,0x81,0xa5,0x38,0x32,0x7a,0xf9,0x27,0xda,0x3e };
                  extern void wv_scan_blob(const uint8_t *pat, uint32_t plen, uint64_t lo, uint64_t hi);
                  wv_scan_blob(eh, 64, 0x315000000000ULL, 0x315000600000ULL); }
                kputs("waiting for license mailbox(lba 50000)...\n");
                uint32_t seq = 0;
                for (;;) {
                    ata_read_sector(50000, mb);
                    int ok = 1;
                    for (int q = 0; q < 8; q++) if (mb[q] != (uint8_t)mg[q]) { ok = 0; break; }
                    if (ok) { seq = *(uint32_t *)(mb + 12); if (seq != last_seq) break; }
                }
                last_seq = seq;
                uint32_t rlen = *(uint32_t *)(mb + 8);
                kputs("mailbox license len="); kputh(rlen, 8); kputc('\n');
                uint32_t tot = 16 + rlen;
                for (uint32_t s = 1; s * 512 < tot; s++) ata_read_sector(50000 + s, mb + s * 512);
                kputs("calling UpdateSession promise="); kputh(2 + round, 8); kputc('\n');
                uint64_t up = win_call6(vt[5], cdm, 2 + round, host_get_session_ptr(), (uint64_t)host_get_session_len(), (uint64_t)(mb + 16), rlen);
                kputs("UpdateSession returned "); kputh(up, 16); kputc('\n');
                for (int i = 0; i < 200; i++) host_pump();
                kputs("after update: msg count="); kputh(host_get_msg_count(), 8);
                kputs(" len="); kputh(host_get_msg_len(), 8); kputc('\n');
                if (host_get_msg_count() == prev_count) break;
                prev_count = host_get_msg_count();
            }
        }
    }

    kputs("KDONE\n");
    for (;;) __asm__ volatile("hlt");
}
