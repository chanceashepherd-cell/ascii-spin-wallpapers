@echo off
rem Builds AsciiPlanets.exe (player + every world in ..\worlds, embedded) with the C# compiler
rem that ships with Windows (.NET Framework 4.x). No installs needed.
setlocal enabledelayedexpansion
cd /d "%~dp0"
set RES=
for %%f in (..\worlds\*.asciiloop) do set RES=!RES! "/resource:%%f,%%~nxf"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /unsafe /target:winexe /platform:anycpu ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /win32manifest:app.manifest /win32icon:app.ico ^
  /out:AsciiPlanets.exe !RES! Engine.cs App.cs
