# Builds dist\ScreenRecorder.exe, one file that runs without installing anything else.
#   .\build.ps1            just build
#   .\build.ps1 -Run       build and open it
#   .\build.ps1 -Install   build, put it in your Programs folder and the Start menu, and open it
#   -Arm64                 for Windows on ARM
param([switch]$Run, [switch]$Install, [switch]$Arm64)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction Ignore)) {
    throw "This needs the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10"
}
$runtime = if ($Arm64) { "win-arm64" } else { "win-x64" }
dotnet publish ScreenRecorder -c Release -r $runtime -o dist
if ($LASTEXITCODE -ne 0) { throw "The build failed." }
$exe = Join-Path $PSScriptRoot "dist\ScreenRecorder.exe"

if ($Install) {
    $folder = Join-Path $env:LOCALAPPDATA "Programs\ScreenRecorder"
    $installed = Join-Path $folder "ScreenRecorder.exe"
    # A running copy can't be replaced.
    $running = Get-Process ScreenRecorder -ErrorAction Ignore | Where-Object Path -eq $installed
    if ($running) { throw "Screen Recorder is running. Quit it from its panel, then run this again." }
    New-Item $folder -ItemType Directory -Force | Out-Null
    Copy-Item $exe $installed -Force
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut(
        (Join-Path ([Environment]::GetFolderPath("Programs")) "Screen Recorder.lnk"))
    $shortcut.TargetPath = $installed
    $shortcut.Save()
    Write-Host "Installed in $folder"
    Start-Process $installed
} elseif ($Run) {
    Start-Process $exe
} else {
    Write-Host "Built $exe"
}
