@echo off
setlocal
set "FX=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "TARGET=%LOCALAPPDATA%\ScreenReaderAssist\VoiceInput"
if not exist "%TARGET%" mkdir "%TARGET%"
set "SRC=%~dp0HoldDictation.cs"
if not exist "%SRC%" set "SRC=%~dp0..\..\src\ScreenReaderAssist\HoldDictation.cs"
set "VOICE_DIR=%~dp0"
powershell.exe -NoProfile -Command "$ErrorActionPreference='Stop'; $refs=@('System.Speech','UIAutomationClient','UIAutomationTypes','WindowsBase','System.Drawing','System.Windows.Forms') | ForEach-Object { $name=$_; Add-Type -AssemblyName $name; '/reference:' + ([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq $name } | Select-Object -First 1).Location }; & (Join-Path $env:FX 'csc.exe') /nologo /target:winexe ('/out:' + (Join-Path $env:TARGET 'VoiceInput.exe')) @refs $env:SRC (Join-Path $env:VOICE_DIR 'Launch.cs'); exit $LASTEXITCODE"
if errorlevel 1 (pause & exit /b 1)
start "" "%TARGET%\VoiceInput.exe"
