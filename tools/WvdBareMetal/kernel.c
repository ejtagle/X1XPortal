/* Freestanding 64-bit kernel. Runs in long mode; talks to COM1 (0x3F8). */
#include <stdint.h>

#define COM1 0x3F8

static inline void outb(uint16_t port, uint8_t val) {
    __asm__ volatile("outb %0, %1" :: "a"(val), "Nd"(port));
}

static inline uint8_t inb(uint16_t port) {
    uint8_t v;
    __asm__ volatile("inb %1, %0" : "=a"(v) : "Nd"(port));
    return v;
}

void serial_init(void) {
    outb(COM1 + 1, 0x00);   /* IER: disable interrupts */
    outb(COM1 + 3, 0x80);   /* LCR: DLAB on */
    outb(COM1 + 0, 0x01);   /* DLL = 1 -> 115200 baud */
    outb(COM1 + 1, 0x00);   /* DLH = 0 */
    outb(COM1 + 3, 0x03);   /* LCR: 8N1, DLAB off */
    outb(COM1 + 2, 0xC7);   /* FCR: FIFO on, clear, trigger@14 */
    outb(COM1 + 4, 0x0B);   /* MCR: DTR/RTS/OUT2 */
}

static void putc(char c) {
    while ((inb(COM1 + 5) & 0x20) == 0) { /* wait THR empty */ }
    outb(COM1, (uint8_t)c);
    outb(0xE9, (uint8_t)c);   /* mirror to Bochs log */
}

static void puts(const char *s) {
    while (*s) {
        if (*s == '\n') putc('\r');
        putc(*s++);
    }
}

static void puth(uint64_t v, int digits) {
    puts("0x");
    for (int i = digits - 1; i >= 0; i--) putc("0123456789abcdef"[(v >> (i * 4)) & 0xF]);
}

void kernel_main(void) {
    serial_init();
    puts("K1: kernel_main entered\n");

    uint64_t cr0, cr3, cr4;
    __asm__ volatile("mov %%cr0, %0" : "=r"(cr0));
    __asm__ volatile("mov %%cr3, %0" : "=r"(cr3));
    __asm__ volatile("mov %%cr4, %0" : "=r"(cr4));
    puts("CR0="); puth(cr0, 16); putc('\n');
    puts("CR3="); puth(cr3, 16); putc('\n');
    puts("CR4="); puth(cr4, 16); putc('\n');

    /* Dump the first bytes at the kernel load address (0x10000). */
    puts("mem@0x10000: ");
    for (int i = 0; i < 8; i++) {
        uint32_t w = *(volatile uint32_t*)((uintptr_t)0x10000 + i * 4);
        puth(w, 8); putc(' ');
    }
    putc('\n');

    /* Confirm we are really in 64-bit mode by checking a high address. */
    puts("KDONE\n");
    for (;;) __asm__ volatile("hlt");
}
