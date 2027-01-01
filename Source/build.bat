@echo off
rem Builds the program with the C# compiler that is part of Windows. Nothing has to be installed.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" -nologo -target:winexe -platform:x64 -optimize+ -win32icon:icon.ico -resource:icon.ico -win32manifest:app.manifest -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll -r:System.Web.Extensions.dll -out:"..\1.2 Armor and Weapon Crash Fixer.exe" *.cs
if errorlevel 1 (echo The program was not built.) else echo Built "1.2 Armor and Weapon Crash Fixer.exe" in the folder above this one.
if not "%1"=="quiet" pause
