#!/bin/bash
# Builds dist/ScreenRecorder.exe on a Mac or Linux PC. It only runs on Windows.
# Needs the .NET 10 SDK. Pass win-arm64 for Windows on ARM.
set -euo pipefail
cd "$(dirname "$0")"
dotnet publish ScreenRecorder -c Release -r "${1:-win-x64}" -o dist
echo "Built $PWD/dist/ScreenRecorder.exe"
