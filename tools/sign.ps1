# Signs with a certificate of MaxaSoft. Only for the publisher: the scripts are not part of this repository.
#   without -Own: Certum Open Source (public releases; needs SimplySign Desktop with a login)
#   -Own:         the own certificate CN=MaxaSoft (trial versions)
param([Parameter(Mandatory = $true)][string[]]$Files, [switch]$Own)
$ErrorActionPreference = 'Stop'
$name = if ($Own) { 'sign-maxasoft.ps1' } else { 'sign-certum.ps1' }
# The folder is a link; the own certificate lies next to its real place.
$shared = Get-Item (Join-Path $env:USERPROFILE '.claude\obsht')
if ($shared.Target) { $shared = Get-Item @($shared.Target)[0] }
$script = Join-Path $shared.FullName "MaxaSoft-подпис\$name"
if (-not (Test-Path $script)) { throw "$name not found: $script" }
foreach ($f in $Files) { & $script $f }
