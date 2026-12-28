/* Extra (non-import-table) Windows APIs resolved via GetProcAddress.
   Each thunk sets its dispatcher index (>= 197) and goes to wv_stub_common. */
    .text
    .globl wv_extra_ProcessPrng
wv_extra_ProcessPrng:
    movl $197, wv_stub_index(%rip)
    jmp wv_stub_common

/* Entry for the fake system-DLL export stubs: they set eax = id first. */
    .globl wv_ext_common
wv_ext_common:
    movl %eax, wv_stub_index(%rip)
    jmp wv_stub_common
