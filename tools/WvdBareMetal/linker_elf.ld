/* Link the kernel at 0x10000 (loaded there by the boot sector).
   .text.start (the _start trampoline) is placed first so it lands at 0x10000. */
OUTPUT_FORMAT("elf64-x86-64")
ENTRY(_start)
SECTIONS
{
    . = 0x10000;
    .text.start : { *(.text.start) }
    .text : { *(.text*) }
    .rodata : { *(.rodata*) }
    .data : { *(.data*) }
    .bss : { *(.bss*) }
    /DISCARD/ : { *(.note*) *(.eh_frame*) *(.comment*) }
}

