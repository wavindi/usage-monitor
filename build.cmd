@echo off
rem Builds UsageWidget-Setup.exe with the compiler that ships with Windows. "build test" also builds build\Tests.exe.
cd /d "%~dp0"
if not exist build mkdir build
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set REFS=/r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:"%FW%\WPF\UIAutomationClient.dll" /r:"%FW%\WPF\UIAutomationTypes.dll"
set SRC=src\Core.cs src\Look.cs src\Taskbar.cs src\App.cs
set ICON=
if exist src\app.ico set ICON=/win32icon:src\app.ico
"%FW%\csc.exe" /nologo /optimize+ /warnaserror+ /target:winexe %ICON% /out:build\UsageWidget.exe %REFS% %SRC% || exit /b 1
"%FW%\csc.exe" /nologo /optimize+ /warnaserror+ /target:winexe %ICON% /main:UsageWidget.Setup /resource:build\UsageWidget.exe,UsageWidget.exe /out:UsageWidget-Setup.exe %REFS% %SRC% src\Setup.cs || exit /b 1
if "%1"=="test" "%FW%\csc.exe" /nologo /warnaserror+ /main:Tests /out:build\Tests.exe %REFS% %SRC% src\Tests.cs || exit /b 1
