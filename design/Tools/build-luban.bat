@echo off
setlocal

set "SCRIPT_DIR=%~dp0"
for %%I in ("%SCRIPT_DIR%..\SourceCode\src\Luban\Luban.csproj") do set "LUBAN_PROJECT=%%~fI"
for %%I in ("%SCRIPT_DIR%..\SourceCode\src\Luban\bin\Release\net8.0") do set "LUBAN_OUTPUT=%%~fI"
for %%I in ("%SCRIPT_DIR%Luban") do set "LUBAN_DEPLOY_DIR=%%~fI"
if not defined DOTNET_CLI_HOME for %%I in ("%SCRIPT_DIR%..\..\.dotnet") do set "DOTNET_CLI_HOME=%%~fI"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
if not exist "%DOTNET_CLI_HOME%" md "%DOTNET_CLI_HOME%" >nul 2>&1

if exist "%LUBAN_DEPLOY_DIR%" rd /s /q "%LUBAN_DEPLOY_DIR%"

dotnet build "%LUBAN_PROJECT%" -c Release
if errorlevel 1 (
    pause
    exit /b %errorlevel%
)

xcopy "%LUBAN_OUTPUT%\*" "%LUBAN_DEPLOY_DIR%\" /e /i /y >nul
if errorlevel 1 (
    pause
    exit /b %errorlevel%
)

pause
exit /b 0
