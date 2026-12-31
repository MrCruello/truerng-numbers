#!/usr/bin/env bash
# Builds the two self-contained Windows x64 programs into dist/. Works on Windows, Linux and macOS.
set -euo pipefail
cd "$(dirname "$0")"
rm -rf dist
for project in App Cli; do
  dotnet publish "src/TrueRng.$project" -c Release -r win-x64 --self-contained -o dist \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true -p:DebugType=none
done
rm -f dist/*.pdb   # native debug symbols from Skia and HarfBuzz
cp LICENSE README.md THIRD-PARTY-NOTICES.md dist/
cp -r licenses dist/
