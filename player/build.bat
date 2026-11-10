@echo off
rem Builds AsciiWallpaper.exe with the C# compiler included in Windows (.NET Framework 4.x). No installs needed.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /unsafe /target:winexe /platform:anycpu ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /win32manifest:app.manifest /out:AsciiWallpaper.exe AsciiWallpaper.cs
