@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tools" mkdir "work\native-tools"
set "guardSource=outputs\OccultOUC\src\desktop\NativeRuntime.cs"
if exist src\desktop\NativeRuntime.cs set "guardSource=src\desktop\NativeRuntime.cs"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /out:work\native-tools\PackRelease.exe /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll tools\PackRelease.cs "%guardSource%"
if errorlevel 1 goto failed
set "appDir=outputs\OccultOUC"
set "zipPath=outputs\OccultOUC-Windows-x64.zip"
if exist src\desktop\MainForm.cs (
  set "appDir=."
  set "zipPath=..\OccultOUC-Windows-x64.zip"
)
if not "%~1"=="" set "appDir=%~1"
work\native-tools\PackRelease.exe "%appDir%" "%zipPath%"
set "status=%errorlevel%"
popd
exit /b %status%
:failed
popd
exit /b 1
