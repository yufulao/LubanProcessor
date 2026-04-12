#!/bin/bash

cd "$(dirname "$0")" || exit 1

LUBAN_DLL="Tools/Luban/Luban.dll"
CONF_FILE="luban.conf"
OUTPUT_CODE_DIR="../client/Assets/Scripts/Config/Base"
OUTPUT_DATA_DIR="../client/Assets/Res/Config"

dotnet "$LUBAN_DLL" \
    -t client \
    -c cs-bin \
    -d bin \
    --conf "$CONF_FILE" \
    -x outputCodeDir="$OUTPUT_CODE_DIR" \
    -x outputDataDir="$OUTPUT_DATA_DIR" \
    -x codeStyle=none \
    -x l10n.file=Datas/l10n.xlsx \
    -x l10n.sheet=l10n \
    -x l10n.scanInputFile=Datas/.cache/L10nScanInput.json \
    -x l10n.scanOutputFile=Datas/.cache/L10nScanOutput.json
