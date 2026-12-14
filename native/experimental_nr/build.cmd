@echo off
setlocal
if defined VCToolsInstallDir goto ready
for /f "usebackq tokens=*" %%i in (`"C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find VC\Auxiliary\Build\vcvars64.bat`) do call "%%i" >nul
:ready
if not defined VCToolsInstallDir exit /b 1
if /i "%1"=="amd" (
  cl /nologo /O2 /std:c++17 /EHsc /MD /utf-8 /I"%~2\include" "%~dp0worker.cpp" /Fe:nr-worker.exe /link d3d12.lib dxgi.lib
  if errorlevel 1 exit /b 1
  cl /nologo /O2 /std:c++17 /EHsc /MD /utf-8 /LD /Zc:preprocessor /FI"%~dp0amd_msvc.h" ^
    /D_WIN32_WINNT=0x0A00 /DLMXXF_NR_RUNTIME_EXPORTS /I"%~2\include" /I"%~2\src" /I"%~2\Development\HIP" ^
    "%~2\src\LmxxfNrRuntime.cpp" /Fe:LmxxfNrRuntime.dll /link d3d12.lib dxgi.lib d3dcompiler.lib dxguid.lib user32.lib
  if errorlevel 1 exit /b 1
  exit /b 0
)
cmake "-DSOURCE=%~2\src\gpu\libxmx.c" -DPREFIX=xmx_ -DLIBRARY=libxmx -DOUTPUT=libxmx.def -P "%~2\tools\msvc_exports.cmake" || exit /b 1
lib /nologo /def:libxmx.def /machine:x64 /out:libxmx.lib || exit /b 1
for %%i in (nr_safetensors nr_weights_c nr_net_c nr_image_c) do (
  cl /nologo /O2 /MD /std:c11 /utf-8 /c "%~2\src\gpu\%%i.c" || exit /b 1
)
cl /nologo /O2 /std:c++17 /EHsc /MD /utf-8 /DNR_INTEL /I"%~2\src\gpu" "%~dp0worker.cpp" /Fe:nr-worker.exe /link nr_safetensors.obj nr_weights_c.obj nr_net_c.obj nr_image_c.obj libxmx.lib
exit /b %errorlevel%
