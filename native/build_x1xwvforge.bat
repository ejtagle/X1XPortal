@echo off
call "C:\Program Files\Microsoft Visual Studio\18\Enterprise\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
cd /d G:\workspace\X1XPortal\native
cl /LD /O2 /EHsc /std:c++17 x1xwvforge.cpp /Fe:x1xwvforge.dll
echo BUILD_EXIT=%ERRORLEVEL%
dir x1xwvforge.dll
