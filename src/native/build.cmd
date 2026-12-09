@echo off
setlocal
rem Run in an x64 Native Tools Command Prompt for Visual Studio.
set "objdir=%TEMP%\OccultNative-%RANDOM%-%RANDOM%"
mkdir "%objdir%" || exit /b 1
pushd "%objdir%" || exit /b 1
cl /nologo /std:c++17 /O2 /MT /EHsc /LD "%~dp0aperture.cpp" "%~dp0pixels.cpp" "%~dp0ser.cpp" "%~dp0header.cpp" "%~dp0guides.cpp" "%~dp0orbits.cpp" "%~dp0contacts.cpp" "%~dp0mutual.cpp" /link /OUT:"%~dp0..\OccultPhotometry.dll" /IMPLIB:OccultPhotometry.lib
set "build_status=%errorlevel%"
if "%build_status%"=="0" (
    copy /y "%~dp0..\OccultPhotometry.dll" "%~dp0..\..\OccultPhotometry.dll" >nul || set "build_status=1"
)
del /q aperture.obj pixels.obj ser.obj header.obj guides.obj orbits.obj contacts.obj mutual.obj OccultPhotometry.lib OccultPhotometry.exp 2>nul
popd
rmdir "%objdir%"
exit /b %build_status%

