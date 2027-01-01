@echo off
rem Double-click this to install or update Screen Recorder. It needs no admin rights.
rem It uses the ScreenRecorder.exe next to it, or else downloads the latest release.
setlocal
title Screen Recorder setup
set "FOLDER=%LOCALAPPDATA%\Programs\ScreenRecorder"
set "APP=%FOLDER%\ScreenRecorder.exe"
set "SOURCE=%~dp0ScreenRecorder.exe"
set "DOWNLOAD="

if exist "%SOURCE%" goto install
set "SOURCE=%TEMP%\ScreenRecorder-download.exe"
set "DOWNLOAD=1"
echo Downloading Screen Recorder...
"%SystemRoot%\System32\curl.exe" -fL --progress-bar -o "%SOURCE%" "https://github.com/aelhomsany/ScreenRecorder/releases/latest/download/ScreenRecorder.exe"
if errorlevel 1 (
    echo.
    echo The download didn't work. If this came in a zip file, right-click the zip,
    echo choose "Extract All", and open install.bat from the folder that makes.
    goto failed
)

:install
echo Installing Screen Recorder...
if not exist "%FOLDER%" mkdir "%FOLDER%"
copy /y "%SOURCE%" "%APP%" >nul 2>nul
if not errorlevel 1 goto shortcut
echo.
echo Screen Recorder seems to be open. Click its icon next to the clock, choose Quit,
echo then come back here.
pause
copy /y "%SOURCE%" "%APP%" >nul
if errorlevel 1 goto failed

:shortcut
if defined DOWNLOAD del "%SOURCE%"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$s = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Screen Recorder.lnk')); $s.TargetPath = $env:APP; $s.Save()"
if errorlevel 1 echo It couldn't be added to the Start menu, but it still works.

start "" "%APP%"
echo.
echo Done. Screen Recorder is next to the clock and in the Start menu.
"%SystemRoot%\System32\timeout.exe" /t 5 >nul 2>nul
exit /b 0

:failed
echo.
echo Screen Recorder wasn't installed.
pause
exit /b 1
