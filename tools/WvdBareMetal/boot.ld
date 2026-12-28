/* Link the 512-byte boot sector at its physical load address 0x7c00 so that
   all labels (GDT, GDTR, far-jump targets) are absolute physical addresses. */
OUTPUT_FORMAT(binary)
ENTRY(_start)
SECTIONS
{
    . = 0x7c00;
    .text : { *(.text*) *(.rodata*) *(.data*) }
    /DISCARD/ : { *(.note*) *(.eh_frame*) *(.comment*) }
}
