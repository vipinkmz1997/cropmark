@echo off
rem Builds Cropmark.exe with the C# compiler that ships with Windows. Nothing to install.
rem "build.cmd test" builds and runs the checks in tests\ instead.
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set REFS=/r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\WPF\UIAutomationTypes.dll" /r:"%FW%\WPF\UIAutomationProvider.dll" /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll
set OPTS=/nologo /optimize+ /platform:x64 /codepage:65001 /win32manifest:src\app.manifest /resource:src\MainWindow.xaml,MainWindow.xaml
if "%1"=="test" (
  "%FW%\csc.exe" %OPTS% %REFS% /target:exe /main:Cropmark.Tests /out:tests\Tests.exe src\*.cs tests\*.cs || exit /b 1
  tests\Tests.exe %2
  exit /b
)
"%FW%\csc.exe" %OPTS% %REFS% /target:winexe /main:Cropmark.Program /win32icon:assets\app.ico /out:Cropmark.exe src\*.cs || exit /b 1
"%FW%\csc.exe" /nologo /optimize+ /platform:x64 /win32manifest:src\app.manifest /win32icon:assets\app.ico /target:winexe /resource:Cropmark.exe,Cropmark.exe /r:System.Drawing.dll /r:System.Windows.Forms.dll /out:installer\CropmarkSetup.exe installer\Setup.cs || exit /b 1
echo Built Cropmark.exe and installer\CropmarkSetup.exe
