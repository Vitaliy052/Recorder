@echo off
setlocal
cd /d "%~dp0.."
if not exist ".tools" mkdir ".tools"
if not defined VSCMD_VER call "%ProgramFiles%\Microsoft Visual Studio\2022\Community\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64
if errorlevel 1 exit /b 1
cl /nologo /std:c++20 /utf-8 /EHsc /O2 /MT /LD /permissive- /DNTDDI_VERSION=0x0A00000C Native\Capture.cpp /Fo.tools\Capture.obj /Fe.tools\VatagaNative.dll /link windowsapp.lib d3d11.lib ole32.lib mmdevapi.lib user32.lib gdi32.lib
exit /b %errorlevel%
