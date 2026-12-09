@echo off
setlocal
pushd "%~dp0.." || exit /b 1
if not exist "work\native-tests" mkdir "work\native-tests"
set "appDir=."
if not exist src\desktop\MainForm.cs set "appDir=outputs\OccultOUC"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /main:OccultOUC.PredictionConditionsRegression /out:work\native-tests\PredictionConditionsRegression.exe /resource:"%appDir%\src\desktop\FeedbackTemplate.xlsx",OccultOUC.FeedbackTemplate.xlsx /resource:"%appDir%\src\desktop\ObserverPinyin.txt",OccultOUC.ObserverPinyin.txt /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "%appDir%\src\desktop\*.cs" tests\PredictionConditionsRegression.cs || goto fail
"work\native-tests\PredictionConditionsRegression.exe" "work\native-tests\conditions-%RANDOM%-%RANDOM%" "%appDir%\OccultOUC.exe" %*
set "status=%errorlevel%"
popd
exit /b %status%
:fail
popd
exit /b 1
