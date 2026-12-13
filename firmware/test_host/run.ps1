# Configure, build and run the host unit tests with MSVC + ESP-IDF's cmake/ninja/Unity.
$ErrorActionPreference = 'Stop'
. C:\Espressif\tools\Microsoft.v5.5.4.PowerShell_profile.ps1 *> $null
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC build tools not found' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
cmd /c "`"$vcvars`" >nul 2>&1 && set" | ForEach-Object { if ($_ -match '^([^=]+)=(.*)$') { Set-Item "env:$($matches[1])" $matches[2] } }
$build = Join-Path $PSScriptRoot 'build'
cmake -S $PSScriptRoot -B $build -G Ninja -DCMAKE_C_COMPILER=cl -DCMAKE_BUILD_TYPE=Debug | Out-Null
if ($LASTEXITCODE) { exit $LASTEXITCODE }
cmake --build $build
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& (Join-Path $build 'pt_tests.exe')
exit $LASTEXITCODE
