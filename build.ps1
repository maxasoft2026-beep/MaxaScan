# Builds MaxaScan on Windows into .\dist (window + service) and the installer dist\MaxaScan-Setup-<version>.exe.
# Needs the .NET 10 SDK and Inno Setup (6 or 7).
#   .\build.ps1          tests, publish, installer (not signed)
#   .\build.ps1 -Sign    also signs the programs and the installer with Certum (only when the code is public!)
#   .\build.ps1 -Test    a trial version, signed with the own certificate of MaxaSoft
param([switch]$Sign, [switch]$Test)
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
$signArgs = @{ Own = [bool]$Test }
$signing = $Sign -or $Test
if ($signing) { & $signScript @signArgs -Files (Join-Path $dist 'MaxaScan.exe'), (Join-Path $dist 'MaxaScan.Service.exe'), (Join-Path $dist 'MaxaScan.dll'), (Join-Path $dist 'MaxaScan.Core.dll'), (Join-Path $dist 'MaxaScan.Service.dll') }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
          "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Write-Warning 'Inno Setup not found - no installer made.'; return }

# The languages of the installer from the texts of the program (Inno Setup has no Romanian, Greek and Indonesian of its own).
$i18n = Join-Path $root 'src\MaxaScan.App\i18n'
$inno = [ordered]@{ en = 'compiler:Default.isl'; de = 'German'; fr = 'French'; es = 'Spanish'; it = 'Italian'; pt = 'Portuguese'; pl = 'Polish'; nl = 'Dutch'; ro = ''; ru = 'Russian'
    tr = 'Turkish'; bg = 'Bulgarian'; el = ''; cs = 'Czech'; hu = 'Hungarian'; sv = 'Swedish'; 'pt-BR' = 'BrazilianPortuguese'; ja = 'Japanese'; ko = 'Korean'; 'zh-CN' = 'ChineseSimplified'; id = '' }
$head = @('[Languages]'); $texts = @('', '[CustomMessages]')
foreach ($l in $inno.Keys) {
    $id = $l.Replace('-', '_')
    $isl = if ($l -eq 'en') { $inno[$l] } elseif ($inno[$l]) { "compiler:Languages\$($inno[$l]).isl" } else { Join-Path $root "installer\lang\$l.isl" }
    $head += "Name: `"$id`"; MessagesFile: `"$isl`""
    $t = [IO.File]::ReadAllText((Join-Path $i18n "$l.json")) | ConvertFrom-Json
    foreach ($p in $t.PSObject.Properties | Where-Object { $_.Name -like 'Setup_*' }) { $texts += "$id.$($p.Name.Substring(6))=$($p.Value.Replace("`n", '%n'))" }
}
$langFile = Join-Path $root 'dist\languages.iss'
[IO.File]::WriteAllLines($langFile, $head + $texts, (New-Object Text.UTF8Encoding $true))
$signIscc = @()
if ($signing) { $signIscc = @('/DSign', "/Ssign=powershell.exe -NoProfile -ExecutionPolicy Bypass -File `$q$signScript`$q$(if ($Test) { ' -Own' }) -Files `$f") }
& $iscc /Q @signIscc "/DLangFile=$langFile" "/DAppVersion=$version" "/DDistDir=$dist" "/O$(Join-Path $root 'dist')" (Join-Path $root 'installer\MaxaScan.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = Join-Path $root "dist\MaxaScan-Setup-$version.exe"
# Inno Setup has signed it already; signing a signed installer once more can break it.
if ($signing -and (Get-AuthenticodeSignature $setup).Status -ne 'Valid') { throw "The installer is not signed properly" }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host "Installer: $setup"
Write-Host "SHA-256:   $hash   (for the versions file on maxasoft.app)"
Write-Host "Size:      $((Get-Item $setup).Length)"
