# Build the firmware with the local ESP-IDF v5.5.4.
# Usage: pwsh firmware/build.ps1 [extra idf.py args, e.g. size]
$ErrorActionPreference = 'Stop'
. C:\Espressif\tools\Microsoft.v5.5.4.PowerShell_profile.ps1 *> $null
Push-Location $PSScriptRoot
try {
    if (-not (Test-Path sdkconfig)) { idf.py set-target esp32c3; if ($LASTEXITCODE) { exit $LASTEXITCODE } }
    if ($args.Count -eq 0) { idf.py build } else { idf.py @args }
    exit $LASTEXITCODE
} finally { Pop-Location }
