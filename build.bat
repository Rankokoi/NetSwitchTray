@echo off
setlocal
cd /d "%~dp0"

echo ==================================================
echo  NetSwitchTray v1.32 - Zero-SDK Windows 11 Builder
echo ==================================================
echo.

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [ERROR] Built-in Windows C# compiler not found: %CSC%
    pause
    exit /b 1
)

if not exist "dist" mkdir "dist"

echo Compiling single-file NetSwitchTray.exe using built-in Windows .NET compiler...
echo Compiler: %CSC%
echo.

"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /utf8output /win32manifest:"src\NetSwitchTray\app.manifest" /out:"dist\NetSwitchTray.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Management.dll "src\NetSwitchTray\Models\AdapterState.cs" "src\NetSwitchTray\Models\AppSettings.cs" "src\NetSwitchTray\Models\NetworkSnapshot.cs" "src\NetSwitchTray\Models\SwitchModels.cs" "src\NetSwitchTray\Program.cs" "src\NetSwitchTray\Properties\AssemblyInfo.cs" "src\NetSwitchTray\Services\AppNetworkInspectorService.cs" "src\NetSwitchTray\Services\DailyScheduleService.cs" "src\NetSwitchTray\Services\FailoverGuardService.cs" "src\NetSwitchTray\Services\GlobalHotkeyManager.cs" "src\NetSwitchTray\Services\INetworkAdapterBackend.cs" "src\NetSwitchTray\Services\IpHelperNetworkMonitor.cs" "src\NetSwitchTray\Services\PublicIpProbeService.cs" "src\NetSwitchTray\Services\RollingFileLogger.cs" "src\NetSwitchTray\Services\StartupManager.cs" "src\NetSwitchTray\Services\SwitchCoordinator.cs" "src\NetSwitchTray\Services\WindowsNetworkBackend.cs" "src\NetSwitchTray\UI\AppConnectionsPage.cs" "src\NetSwitchTray\UI\DarkControls.cs" "src\NetSwitchTray\UI\DarkTheme.cs" "src\NetSwitchTray\UI\DashboardControls.cs" "src\NetSwitchTray\UI\LogViewerPage.cs" "src\NetSwitchTray\UI\MainForm.cs" "src\NetSwitchTray\UI\MainForm.Features.cs" "src\NetSwitchTray\UI\NativeMethods.cs" "src\NetSwitchTray\UI\SettingsPage.cs" "src\NetSwitchTray\UI\TrayController.cs" "src\NetSwitchTray\UI\TrayIconRenderer.cs"

if not "%errorlevel%"=="0" (
    echo.
    echo [ERROR] Build failed with exit code %errorlevel%.
    pause
    exit /b 1
)

if not exist "dist\NetSwitchTray.exe" (
    echo.
    echo [ERROR] Output file dist\NetSwitchTray.exe was not created.
    pause
    exit /b 1
)

echo.
echo ==================================================
echo  BUILD SUCCEEDED!
echo  Single-file EXE: %~dp0dist\NetSwitchTray.exe
echo ==================================================
echo.
pause
