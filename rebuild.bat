@echo off
setlocal
cd /d "%~dp0"

set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found: %CSC%
    exit /b 1
)

if exist "PersonalHub.exe" (
    echo [INFO] Removing old PersonalHub.exe ...
    del /f /q "PersonalHub.exe"
    if exist "PersonalHub.exe" (
        echo [ERROR] Cannot delete PersonalHub.exe. Please exit the running PersonalHub first.
        exit /b 1
    )
)

if not exist "assets\app.ico" (
    echo [INFO] Generating assets\app.ico ...
    powershell -NoProfile -ExecutionPolicy Bypass -File "assets\make_icon.ps1" -OutIco "assets\app.ico"
    if errorlevel 1 exit /b 1
)

echo [INFO] Compiling PersonalHub.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
    /win32icon:"assets\app.ico" ^
    /out:"PersonalHub.exe" ^
    /r:System.dll ^
    /r:System.Core.dll ^
    /r:System.Drawing.dll ^
    /r:System.Windows.Forms.dll ^
    /r:System.Xml.dll ^
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.WindowsRuntime.dll" ^
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll" ^
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Threading.Tasks.dll" ^
    /r:"C:\Windows\System32\WinMetadata\Windows.Foundation.winmd" ^
    /r:"C:\Windows\System32\WinMetadata\Windows.Globalization.winmd" ^
    /r:"C:\Windows\System32\WinMetadata\Windows.Graphics.winmd" ^
    /r:"C:\Windows\System32\WinMetadata\Windows.Media.winmd" ^
    /r:"C:\Windows\System32\WinMetadata\Windows.Storage.winmd" ^
    /recurse:"src\*.cs"

if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)

echo [OK] Built %~dp0PersonalHub.exe
exit /b 0
