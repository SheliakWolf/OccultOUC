@echo off
setlocal
pushd "%~dp0" || exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /target:winexe /platform:x64 /optimize+ /out:"..\..\OccultOUC.exe" /resource:FeedbackTemplate.xlsx,OccultOUC.FeedbackTemplate.xlsx /resource:ObserverPinyin.txt,OccultOUC.ObserverPinyin.txt /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll *.cs
set "build_result=%errorlevel%"
if "%build_result%"=="0" copy /y "..\..\OccultOUC.exe" "..\..\OccultDesktop.exe" >nul || set "build_result=1"
popd
exit /b %build_result%
