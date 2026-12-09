@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tests" mkdir "work\native-tests"
set "appDir=outputs\OccultOUC"
if exist src\desktop\MainForm.cs set "appDir=."
if not "%~3"=="" set "appDir=%~3"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.MutualRegression /out:work\native-tests\MutualRegression.exe /resource:"%appDir%\src\desktop\FeedbackTemplate.xlsx",OccultOUC.FeedbackTemplate.xlsx /resource:"%appDir%\src\desktop\ObserverPinyin.txt",OccultOUC.ObserverPinyin.txt /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%appDir%\src\desktop\*.cs" tests\MutualRegression.cs
if errorlevel 1 goto fail
"work\native-tests\MutualRegression.exe" "%appDir%" "%~1" "%~2"
set "status=%errorlevel%"
popd
exit /b %status%
:fail
popd
exit /b 1
