@echo off
rem Build DellGpuPowerFix.exe from src\DellGpuPowerFix.cs with the built-in .NET Framework compiler (C# 5).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /platform:anycpu /optimize+ /r:System.Management.dll /r:System.ServiceProcess.dll /out:DellGpuPowerFix.exe src\DellGpuPowerFix.cs
if errorlevel 1 (
  echo BUILD FAILED
  pause
  exit /b 1
)
echo Built: %~dp0DellGpuPowerFix.exe
"%~dp0DellGpuPowerFix.exe" --status
exit /b 0
