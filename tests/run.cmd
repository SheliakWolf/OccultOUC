@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tests" mkdir "work\native-tests"
set "csc=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "appDir=outputs\OccultOUC"
if exist src\desktop\MainForm.cs set "appDir=."
set "refs=/reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /resource:"%appDir%\src\desktop\FeedbackTemplate.xlsx",OccultOUC.FeedbackTemplate.xlsx /resource:"%appDir%\src\desktop\ObserverPinyin.txt",OccultOUC.ObserverPinyin.txt"
"%csc%" /nologo /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.NativeRegression /out:work\native-tests\Regression.exe %refs% "%appDir%\src\desktop\*.cs" tests\NativeRegression.cs || goto fail
"%csc%" /nologo /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.DesktopSmoke /out:work\native-tests\DesktopSmoke.exe %refs% "%appDir%\src\desktop\*.cs" tests\desktop_smoke.cs || goto fail
"work\native-tests\Regression.exe" "%appDir%" "work\native-tests\run-%RANDOM%-%RANDOM%" %*
set "status=%errorlevel%"
popd
exit /b %status%
:fail
popd
exit /b 1
