@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tests" mkdir "work\native-tests"
set "appDir=outputs\OccultOUC"
if exist src\desktop\MainForm.cs set "appDir=."
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.GaiaRegression /out:work\native-tests\GaiaRegression.exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%appDir%\src\desktop\*.cs" tests\GaiaRegression.cs || goto fail
"work\native-tests\GaiaRegression.exe" "%appDir%" "work\native-tests\gaia-%RANDOM%" %*
set "status=%errorlevel%"
popd
exit /b %status%
:fail
popd
exit /b 1
