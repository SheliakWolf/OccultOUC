@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tests" mkdir "work\native-tests"
set "appDir=outputs\OccultOUC"
if exist src\desktop\MainForm.cs set "appDir=."
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.CurveRegression /out:work\native-tests\CurveRegression.exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%appDir%\src\desktop\*.cs" tests\CurveRegression.cs tests\FrameInspectionRegression.cs || goto fail
"work\native-tests\CurveRegression.exe" "%appDir%" "work\native-tests\curve-%RANDOM%" %*
set "status=%errorlevel%"
popd
exit /b %status%
:fail
popd
exit /b 1
