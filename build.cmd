@echo off
rem Build GpuPowerGuard.exe from src\GpuPowerGuard.cs with the built-in .NET Framework compiler (C# 5).
rem After building, refresh autostart: GpuPowerGuard.exe --install (or menu item 3).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:anycpu /optimize+ /r:System.Management.dll /r:System.ServiceProcess.dll /out:GpuPowerGuard.exe src\GpuPowerGuard.cs
if errorlevel 1 (
  echo BUILD FAILED
  pause
  exit /b 1
)
echo Built: %~dp0GpuPowerGuard.exe
"%~dp0GpuPowerGuard.exe" --status
exit /b 0
