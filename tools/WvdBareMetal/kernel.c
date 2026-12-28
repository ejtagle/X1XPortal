/* Freestanding 64-bit kernel. Runs in long mode; COM1 (0x3F8) diagnostics,
   every putc also mirrored to port 0xE9 (Bochs log). */
#include <stdint.h>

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
static void putc(char c) {
    while ((inb(COM1 + 5) & 0x20) == 0) { /* wait THR empty */ }
    outb(COM1, (uint8_t)c);
    outb(E9, (uint8_t)c);
}
static void puts(const char *s) {
    while (*s) { if (*s == '\n') putc('\r'); putc(*s++); }
}
static void puth(uint64_t v, int digits) {
    puts("0x");
    for (int i = digits - 1; i >= 0; i--) putc("0123456789abcdef"[(v >> (i * 4)) & 0xF]);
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
static int ata_read_sector(uint32_t lba, void *dst) {
    int st = ata_wait_ready();
    if (st < 0 || (st & 0x01)) return -1;
    outb(ATA_BASE + 6, (uint8_t)(0xE0 | ((lba >> 24) & 0x0F)));
    outb(ATA_BASE + 2, 1);                 /* sector count */
    outb(ATA_BASE + 3, (uint8_t)lba);
    outb(ATA_BASE + 4, (uint8_t)(lba >> 8));
    outb(ATA_BASE + 5, (uint8_t)(lba >> 16));
    outb(ATA_BASE + 7, 0x20);              /* READ SECTORS */
    for (int i = 0; i < 20000000; i++) {
        uint8_t s = inb(ATA_BASE + 7);
        if (s & 0x80) continue;            /* still busy */
        if (s & 0x01) return -2;           /* error */
        if (s & 0x08) break;               /* DRQ: data ready */
    }
    for (int i = 0; i < 256; i++) ((uint16_t *)dst)[i] = inw(ATA_BASE);
    return 0;
}

/* ---------------- image mapping ----------------
   widevinecdm.dll prefers ImageBase 0x180000000 (PDPT index 6, PD index 0).
   We add PDPT[6] -> PD at 0x303000 and point its 2MiB pages at physical
   0x04000000 + j*2MiB, so the DLL appears at its preferred base. */
#define IMAGE_BASE 0x180000000ULL
#define IMAGE_PHYS 0x04000000ULL
#define DLL_LBA 2048UL
#define DLL_SIZE 22970008UL
#define DLL_SECTORS ((DLL_SIZE + 511UL) / 512UL)
#define IMG_PAGES 48

static void map_image(void) {
    volatile uint64_t *pdpt = (volatile uint64_t *)0x301000;
    pdpt[6] = 0x303007ULL;                 /* PDPT[6] -> PD |P|W */
    volatile uint64_t *pd = (volatile uint64_t *)0x303000;
    for (int j = 0; j < IMG_PAGES; j++)
        pd[j] = ((uint64_t)(IMAGE_PHYS + (uint64_t)j * 0x200000ULL)) | 0x83ULL;
}

static void zero_range(uint64_t addr, uint64_t len) {
    asm volatile("rep stosb" : "+D"(addr) : "a"(0), "c"(len) : "memory");
}

void kernel_main(void) {
    serial_init();
    puts("\nK1: kernel_main entered\n");

    uint64_t cr0, cr3, cr4;
    __asm__ volatile("mov %%cr0, %0" : "=r"(cr0));
    __asm__ volatile("mov %%cr3, %0" : "=r"(cr3));
    __asm__ volatile("mov %%cr4, %0" : "=r"(cr4));
    puts("CR0="); puth(cr0, 16); putc('\n');
    puts("CR3="); puth(cr3, 16); putc('\n');
    puts("CR4="); puth(cr4, 16); putc('\n');

    map_image();
    puts("image mapped at 0x180000000 -> phys 0x4000000\n");

    zero_range(IMAGE_PHYS, 0x50fa000ULL);   /* SizeOfImage */
    puts("image region zeroed\n");

    for (uint32_t s = 0; s < (uint32_t)DLL_SECTORS; s++) {
        int r = ata_read_sector((uint32_t)(DLL_LBA + s), (void *)(IMAGE_PHYS + (uint64_t)s * 512));
        if (r != 0) {
            puts("ATA ERROR at sector "); puth(s, 8); puts(" code "); puth((uint64_t)(r & 0xffffffff), 8); putc('\n');
            break;
        }
    }
    puts("dll read done, MZ check: ");
    uint8_t *img = (uint8_t *)IMAGE_BASE;
    puth(img[0], 2); putc(' '); puth(img[1], 2); putc('\n');
    uint32_t pe = *(uint32_t *)(img + 0x3c);
    puts("e_lfanew="); puth(pe, 8); putc(' ');
    puts("sig="); puth(*(uint32_t *)(img + pe), 8); putc('\n');
    uint16_t magic = *(uint16_t *)(img + pe + 24);
    uint64_t ib = *(uint64_t *)(img + pe + 24 + 24);
    uint32_t sizeimg = *(uint32_t *)(img + pe + 24 + 56);
    puts("PE magic="); puth(magic, 4); puts(" imagebase="); puth(ib, 16);
    puts(" sizeimage="); puth(sizeimg, 8); putc('\n');

    puts("KDONE\n");
    for (;;) __asm__ volatile("hlt");
}
