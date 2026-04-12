#!/bin/bash

cd "$(dirname "$0")" || exit 1

[ -d Luban ] && rm -rf Luban

dotnet build ../SourceCode/src/Luban/Luban.csproj -c Release || exit $?

mkdir -p Luban || exit 1
cp -R ../SourceCode/src/Luban/bin/Release/net8.0/. Luban || exit $?
