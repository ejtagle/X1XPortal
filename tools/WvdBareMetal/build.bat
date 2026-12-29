@echo off
set CLANG=C:\Program Files\LLVM\bin\clang.exe
set LLD=C:\Program Files\LLVM\bin\ld.lld.exe
set OBJCOPY=C:\Program Files\LLVM\bin\llvm-objcopy.exe
cd /d G:\workspace\X1XPortal\tools\WvdBareMetal

rem --- boot sector: assemble then LINK at 0x7c00 (resolves ljmp/lgdt) ---
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c bootsector.S -o bootsector.o
if errorlevel 1 goto fail
"%LLD%" -T boot.ld -o bootsector.bin bootsector.o
if errorlevel 1 goto fail

rem --- kernel: linked at 0x10000, _start first ---
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -mno-red-zone -O2 -c kstart.S -o kstart.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -mno-red-zone -O2 -c kernel.c -o kernel.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -mno-red-zone -O2 -c wvapi.c -o wvapi.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c wvimports.S -o wvimports.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c wincall.S -o wincall.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c wvjmp.S -o wvjmp.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c isrstubs.S -o isrstubs.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c wvextra.S -o wvextra.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -mno-red-zone -O2 -c wvhost.c -o wvhost.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c wvhoststubs.S -o wvhoststubs.o
if errorlevel 1 goto fail
"%CLANG%" --target=x86_64-elf -ffreestanding -nostdlib -c syscall.S -o syscall.o
if errorlevel 1 goto fail
"%LLD%" -T linker.ld -o kernel.bin kstart.o kernel.o wvapi.o wvimports.o wincall.o wvjmp.o isrstubs.o wvextra.o wvhost.o wvhoststubs.o syscall.o
if errorlevel 1 goto fail

echo BUILD_OK
dir bootsector.bin kernel.bin
exit /b 0
:fail
echo BUILD_FAILED
exit /b 1
