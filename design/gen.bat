@echo off
setlocal

set "ROOT_DIR=%~dp0"
for %%I in ("%ROOT_DIR%Tools\Luban\Luban.dll") do set "LUBAN_DLL=%%~fI"
for %%I in ("%ROOT_DIR%luban.conf") do set "CONF_FILE=%%~fI"
for %%I in ("%ROOT_DIR%..\client\Assets\Scripts\Config\Base") do set "OUTPUT_CODE_DIR=%%~fI"
for %%I in ("%ROOT_DIR%..\client\Assets\Res\Config") do set "OUTPUT_DATA_DIR=%%~fI"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"

dotnet exec "%LUBAN_DLL%" ^
    -t client ^
    -c cs-bin ^
    -d bin ^
    --conf "%CONF_FILE%" ^
    -x outputCodeDir=%OUTPUT_CODE_DIR% ^
    -x outputDataDir=%OUTPUT_DATA_DIR% ^
    -x codeStyle=none ^
    -x l10n.file=Datas/l10n.xlsx ^
    -x l10n.sheet=l10n ^
    -x l10n.scanInputFile=Datas/.cache/L10nScanInput.json ^
    -x l10n.scanOutputFile=Datas/.cache/L10nScanOutput.json

if errorlevel 1 (
    pause
    exit /b %errorlevel%
)

pause
exit /b 0
