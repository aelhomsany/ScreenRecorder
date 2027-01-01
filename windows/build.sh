#!/bin/bash
# Builds dist/ScreenRecorder.exe on a Mac or Linux PC, and a zip of it with install.bat. It only runs on Windows.
# Needs the .NET 10 SDK. Pass win-arm64 for Windows on ARM.
set -euo pipefail
cd "$(dirname "$0")"
dotnet publish ScreenRecorder -c Release -r "${1:-win-x64}" -o dist
cp install.bat dist/
rm -f dist/ScreenRecorder-Windows.zip
(cd dist && zip -qX ScreenRecorder-Windows.zip ScreenRecorder.exe install.bat)
echo "Built $PWD/dist/ScreenRecorder.exe and ScreenRecorder-Windows.zip"
