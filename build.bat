@echo off
rem ============================================================
rem  BizKeys build script (no Visual Studio needed)
rem  Uses csc.exe from the .NET Framework 4.x that ships with Windows.
rem  NOTE: keep this file ASCII-only so every Windows cmd.exe can run it.
rem ============================================================
setlocal
cd /d "%~dp0"

set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe from .NET Framework 4.x was not found.
  exit /b 1
)

if not exist "bin" mkdir "bin"
"%CSC%" /nologo /target:winexe /optimize+ /utf8output ^
  /out:"bin\BizKeys.exe" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll ^
  "BizKeys.cs"
if errorlevel 1 (
  echo [ERROR] build failed
  exit /b 1
)

if not exist "bin\BizKeys.ini" copy /y "BizKeys.ini" "bin\BizKeys.ini" >nul
echo.
echo Build OK: bin\BizKeys.exe
echo Double-click bin\BizKeys.exe to start it in the system tray.
endlocal