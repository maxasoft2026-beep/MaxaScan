# Signs with the Certum Open Source certificate of MaxaSoft. Only for the publisher: needs SimplySign Desktop
# with a login and the script sign-certum.ps1, which is not part of this repository.
param([Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)][string[]]$Files)
$ErrorActionPreference = 'Stop'
$script = Join-Path $env:USERPROFILE '.claude\obsht\MaxaSoft-подпис\sign-certum.ps1'
if (-not (Test-Path $script)) { throw "sign-certum.ps1 not found: $script" }
& $script @Files
