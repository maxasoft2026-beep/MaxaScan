# Проверка на бързото сканиране (MFT) – иска администратор (Windows ще попита).
# Сравнява бързото с обикновеното сканиране на C: и записва резултата в %LOCALAPPDATA%\MaxaScan\proverka-mft.txt.
# Пускане:  powershell -ExecutionPolicy Bypass -File tools\proveri-mft.ps1
param([string]$Out = (Join-Path $env:LOCALAPPDATA "MaxaScan\proverka-mft.txt"))
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = $Out
New-Item -ItemType Directory -Force (Split-Path $out -Parent) | Out-Null
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Out `"$out`"" -Wait
    if (Test-Path $out) { Get-Content $out }
    return
}
try {
    "Начало: $(Get-Date)" | Out-File $out -Encoding utf8
    & dotnet run --project (Join-Path $root 'tools\MftCheck') -c Release -- C: *>&1 | Out-File $out -Append -Encoding utf8
} catch { "ГРЕШКА: $_" | Out-File $out -Append -Encoding utf8 }
