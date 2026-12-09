@echo off
setlocal
rem application-root source-FITS new-work-dir x y radius skip take
if "%~8"=="" exit /b 2
set "app=%~f1"
set "benchdir=%~dp0..\work\native-tests"
if not exist "%benchdir%" mkdir "%benchdir%" || exit /b 1
set "src=%app%\src\desktop"
set "csc=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
"%csc%" /nologo /optimize+ /utf8output /codepage:65001 /platform:x64 /define:ARRIVAL_BENCHMARK /main:OccultOUC.ArrivalBenchmark /out:"%benchdir%\ArrivalBenchmark.exe" /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /resource:"%src%\FeedbackTemplate.xlsx",OccultOUC.FeedbackTemplate.xlsx /resource:"%src%\ObserverPinyin.txt",OccultOUC.ObserverPinyin.txt "%src%\*.cs" "%~dp0ArrivalBenchmark.cs" || exit /b 1
"%benchdir%\ArrivalBenchmark.exe" %*
exit /b %errorlevel%
