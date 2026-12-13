#requires -Version 7
# Publishes the service and the App (Native AOT, win-x64) into host/artifacts/{Service,App}.
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'

# The AOT linker setup (vcvarsall.bat) calls vswhere.exe from PATH; the VS installer folder is not on PATH by default.
$vsInstaller = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if (Test-Path -LiteralPath (Join-Path $vsInstaller 'vswhere.exe') -PathType Leaf) {
    $env:Path = $vsInstaller + [System.IO.Path]::PathSeparator + $env:Path
}

$root = $PSScriptRoot
foreach ($project in 'Service', 'App') {
    $out = Join-Path $root "artifacts/$project"
    dotnet publish (Join-Path $root "src/PowerTap.$project/PowerTap.$project.csproj") -c $Configuration -r win-x64 -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publishing PowerTap.$project failed with exit code $LASTEXITCODE." }
}
