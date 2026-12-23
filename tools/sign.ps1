# Signs with the Certum Open Source certificate of Maxa Soft (the only signature for MaxaScan, rule of 11.12.2026).
# ONLY when the code of MaxaScan is public in GitHub (otherwise Certum may take the certificate away).
# Needs SimplySign Desktop with a login (code from Ogi's phone). The script itself is kept in the shared
# Claude memory folder in Google Drive: MaxaSoft-подпис\sign-certum.ps1.
param([Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)][string[]]$Files)
$ErrorActionPreference = 'Stop'
$script = Join-Path $env:USERPROFILE '.claude\obsht\MaxaSoft-подпис\sign-certum.ps1'
if (-not (Test-Path $script)) { throw "sign-certum.ps1 not found: $script" }
& $script @Files
