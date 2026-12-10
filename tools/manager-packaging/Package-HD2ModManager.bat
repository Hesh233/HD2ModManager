@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Let Windows PowerShell use its own modules when invoked from pwsh.
set "PSModulePath="
chcp 65001 >nul
rem Packaging launcher for the local test manager at managerLocalTest (migrated from outputs\native-v34-b23-integrated-20261105\manager-1.0.7).
rem Examples: -CheckOnly, -Mode Startup, -OutputDirectory "D:\Package Output"
rem Installation root is this folder; packager is synced into 非运行文件\打包工具,
rem with the repository tool as fallback after the local move (..\tools\manager-packaging).
set "HD2_PACKAGE_INSTALLATION_ROOT=%~dp0."
set "packager=%~dp0非运行文件\打包工具\Package-Manager.ps1"
if not exist "%packager%" set "packager=%~dp0..\tools\manager-packaging\Package-Manager.ps1"
if not exist "%packager%" goto missing_tools
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%packager%" %*
set "rc=%errorlevel%"
goto done
:missing_tools
echo Packaging tools are missing: "%packager%"
echo Synchronize the packaging launcher and tools before retrying.
set "rc=2"
:done
echo.
if not "%rc%"=="0" echo Packaging failed. See the error above. Any .partial file is NOT a finished ZIP.
if not defined HD2_PACKAGE_NO_PAUSE pause
exit /b %rc%
