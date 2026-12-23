# Builds MaxaScan on Windows into .\dist (window + service) and the installer dist\MaxaScan-Setup-<version>.exe.
# Needs the .NET 10 SDK and Inno Setup (6 or 7).
#   .\build.ps1          tests, publish, installer (not signed)
#   .\build.ps1 -Sign    also signs the programs and the installer with Certum (only when the code is public!)
param([switch]$Sign)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist\MaxaScan'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

dotnet test (Join-Path $root 'tests\MaxaScan.Core.Tests') -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
dotnet publish (Join-Path $root 'src\MaxaScan.Service') -c Release -r win-x64 --self-contained false -o $dist
if ($LASTEXITCODE -ne 0) { throw "Publish of the service failed" }
dotnet publish (Join-Path $root 'src\MaxaScan.App') -c Release -r win-x64 --self-contained false -o $dist
if ($LASTEXITCODE -ne 0) { throw "Publish of the window failed" }
Get-ChildItem $dist -Filter *.pdb | Remove-Item

$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Select-Object -First 1
$signScript = Join-Path $root 'tools\sign.ps1'
if ($Sign) { & $signScript (Join-Path $dist 'MaxaScan.exe'), (Join-Path $dist 'MaxaScan.Service.exe'), (Join-Path $dist 'MaxaScan.dll'), (Join-Path $dist 'MaxaScan.Core.dll'), (Join-Path $dist 'MaxaScan.Service.dll') }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
          "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Write-Warning 'Inno Setup not found - no installer made.'; return }
& $iscc /Q "/DAppVersion=$version" "/DDistDir=$dist" "/O$(Join-Path $root 'dist')" (Join-Path $root 'installer\MaxaScan.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = Join-Path $root "dist\MaxaScan-Setup-$version.exe"
if ($Sign) { & $signScript $setup }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host "Installer: $setup"
Write-Host "SHA-256:   $hash   (for the versions file on maxasoft.app)"
Write-Host "Size:      $((Get-Item $setup).Length)"
