@echo off
setlocal
rem Run in an x64 Native Tools Command Prompt for Visual Studio.
set "scratch=%TEMP%\OccultAstro-%RANDOM%-%RANDOM%"
mkdir "%scratch%" || exit /b 1
pushd "%scratch%" || exit /b 1
cl /nologo /c /O2 /MT /MP /D_USE_MATH_DEFINES "%~dp0vendor\sep\*.c" "%~dp0vendor\erfa\*.c" || goto failed
cl /nologo /c /O2 /MT /EHsc /std:c++17 "%~dp0astro.cpp" "%~dp0plate.cpp" "%~dp0perturbations.cpp" || goto failed
link /nologo /dll /out:"%~dp0..\OccultAstro.dll" /implib:OccultAstro.lib *.obj || goto failed
copy /y "%~dp0..\OccultAstro.dll" "%~dp0..\..\OccultAstro.dll" >nul || goto failed
del /q *.obj OccultAstro.lib OccultAstro.exp
popd
rmdir "%scratch%"
exit /b 0
:failed
popd
exit /b 1
