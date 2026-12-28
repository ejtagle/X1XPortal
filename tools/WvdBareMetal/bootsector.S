# 512-byte floppy boot sector, linked at physical 0x7c00.
# Stage markers on COM1: 1=serial init, 2=kernel loaded, 3=in protected
# mode, 4=paging enabled, 5=in long mode, then kernel_main prints its own.
    .code16
    .org 0
    .globl _start
_start:
    cli
    xor %ax, %ax
    mov %ax, %ds
    mov %ax, %es
    mov %ax, %ss
    mov $0x7c00, %sp
    sti

    # entry marker to port 0xE9 (Bochs log)
    mov $0xe9, %dx
    mov $'S', %al
    outb %al, %dx

    # A20 via the fast gate (port 0x92)
    inb $0x92, %al
    orb $0x02, %al
    outb %al, $0x92

    # ---- COM1 115200 8N1 (no FIFO) ----
    mov $0x3fb, %dx
    mov $0x80, %al
    outb %al, %dx        # LCR DLAB=1
    mov $0x3f8, %dx
    mov $0x01, %al
    outb %al, %dx        # DLL=1
    mov $0x3f9, %dx
    xor %al, %al
    outb %al, %dx        # DLH=0
    mov $0x3fb, %dx
    mov $0x03, %al
    outb %al, %dx        # LCR 8N1 DLAB=0
    mov $0x3f8, %dx
    mov $'1', %al
    outb %al, %dx        # stage 1
    mov $0xe9, %dx
    outb %al, %dx

    # ---- read 16 sectors (2..17, stays within track 0) to 0x10000 ----
    mov $0x1000, %ax
    mov %ax, %es
    xor %bx, %bx
    mov $0x02, %ah
    mov $16, %al
    xor %ch, %ch
    mov $0x02, %cl
    xor %dh, %dh
    xor %dl, %dl
    int $0x13
    jc disk_error

    mov $0x3f8, %dx
    mov $'2', %al
    outb %al, %dx        # stage 2
    mov $0xe9, %dx
    outb %al, %dx

    lgdt gdtr_ptr
    mov $1, %eax
    mov %eax, %cr0
    ljmp $0x08, $copy_32

    .code32
copy_32:
    mov $0x10, %ax
    mov %ax, %ds
    mov %ax, %es
    mov %ax, %ss
    mov $0x200000, %esp
    mov $0x3f8, %dx
    mov $'3', %al
    outb %al, %dx        # stage 3
    mov $0xe9, %dx
    outb %al, %dx

    # zero 12 KiB: PML4(0x300000)+PDPT(0x301000)+PD(0x302000)
    mov $0x300000, %edi
    xor %eax, %eax
    mov $3072, %ecx
    rep stosl

    movl $0x301007, 0x300000    # PML4[0] -> PDPT |P|W
    movl $0x302007, 0x301000    # PDPT[0] -> PD   |P|W

    mov $0x302000, %edi
    xor %ecx, %ecx
1:  mov %ecx, %eax
    shl $21, %eax               # ecx * 2 MiB
    or $0x83, %eax              # |P|W|PS
    mov %eax, (%edi,%ecx,8)     # 8-byte PAE entries
    inc %ecx
    cmp $512, %ecx
    jb 1b

    movl 0x300000, %ebx
    call print_hex
    movl 0x301000, %ebx
    call print_hex
    movl 0x302000, %ebx
    call print_hex
    movl 0x302004, %ebx
    call print_hex
    mov %cr4, %eax
    or $0x20, %eax              # PAE
    mov %eax, %cr4
    mov $0xc0000080, %ecx
    rdmsr
    or $0x100, %eax             # EFER.LME
    wrmsr

    mov $0x300000, %eax
    mov %eax, %cr3

    mov %cr0, %eax
    or $0x80000000, %eax        # PG
    mov %eax, %cr0

    mov $0x3f8, %dx
    mov $'4', %al
    outb %al, %dx        # stage 4
    mov $0xe9, %dx
    outb %al, %dx

    ljmp $0x18, $long64

    .code64
long64:
    movq $0x210000, %rsp
    mov $0x10, %ax
    mov %ax, %ds
    mov %ax, %es
    mov %ax, %ss
    mov $0x3f8, %dx
    mov $'5', %al
    outb %al, %dx        # stage 5
    mov $0xe9, %dx
    outb %al, %dx

    movabsq $0x10000, %rax
    jmp *%rax

disk_error:
    mov $0x3f8, %dx
    mov $'E', %al
    outb %al, %dx
    mov $0xe9, %dx
    outb %al, %dx
1:  hlt
    jmp 1b


# print EBX as 8 hex digits to port 0xE9; clobbers eax, ecx, edx
print_hex:
    mov $8, %ecx
2:  rol $4, %ebx
    mov %bl, %al
    and $0xF, %al
    cmp $10, %al
    jb 3f
    add $87, %al
    jmp 4f
3:  add $48, %al
4:  mov $0xe9, %dx
    outb %al, %dx
    dec %ecx
    jnz 2b
    ret

    .align 8
gdt:
    .quad 0x0000000000000000    # 0x00 null
    .quad 0x00cf9a000000ffff    # 0x08 32-bit code (L=0,D=1)
    .quad 0x00cf92000000ffff    # 0x10 flat data
    .quad 0x00af9a000000ffff    # 0x18 64-bit code (L=1,D=0)
gdtr_ptr:
    .word gdtr_end - gdt - 1
    .long gdt
gdtr_end:

    .org 510
    .word 0xaa55
