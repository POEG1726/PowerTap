# Compile-check the alternative configuration (BL0942 over SPI, CF1 connected) in its own build dir.
$ErrorActionPreference = 'Stop'
. C:\Espressif\tools\Microsoft.v5.5.4.PowerShell_profile.ps1 *> $null
$fw = Split-Path $PSScriptRoot -Parent
Push-Location $fw
try {
    idf.py -B build_variant -DSDKCONFIG=build_variant/sdkconfig "-DSDKCONFIG_DEFAULTS=sdkconfig.defaults;test_host/variant_spi_cf1.defaults" build
    exit $LASTEXITCODE
} finally { Pop-Location }
