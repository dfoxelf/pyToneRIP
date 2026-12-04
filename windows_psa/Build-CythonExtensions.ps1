[CmdletBinding()]
param([ValidateSet('x64','ARM64')][string]$Architecture = 'x64')

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$target = $Architecture.ToLowerInvariant()
$expectedMachine = if ($target -eq "arm64") { 0xAA64 } else { 0x8664 }

$projectRoot = Split-Path -Parent $PSScriptRoot
$python = Join-Path $projectRoot ".venv\Scripts\python.exe"
$setup = Join-Path $projectRoot "cython_setup.py"
$temporary = Join-Path $projectRoot "tmp\cython-build"

if (-not (Test-Path -LiteralPath $python)) {
    throw "Project Python environment was not found: $python"
}
if (-not (Test-Path -LiteralPath $setup)) {
    throw "Cython build recipe was not found: $setup"
}

Write-Host "Building AOT $Architecture Cython kernels (QTR + halftoning + Weave + PackBits)..."
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw "Visual Studio locator was not found: $vswhere"
}
$toolArch = if ($target -eq "arm64") { "arm64" } else { "amd64" }
$vcComponent = if ($target -eq "arm64") { "Microsoft.VisualStudio.Component.VC.Tools.ARM64" }
    else { "Microsoft.VisualStudio.Component.VC.Tools.x86.x64" }
$visualStudio = & $vswhere -latest -products * `
    -requires $vcComponent `
    -property installationPath
if ([string]::IsNullOrWhiteSpace($visualStudio)) {
    throw "Visual Studio $Architecture C++ Build Tools are required for Cython."
}
$pythonPlatform = & $python -c "import sysconfig; print(sysconfig.get_platform())"
$expectedPlatform = if ($target -eq "arm64") { "win-arm64" } else { "win-amd64" }
if ($LASTEXITCODE -ne 0 -or $pythonPlatform -ne $expectedPlatform) {
    throw "Expected $expectedPlatform Python in .venv, found $pythonPlatform."
}
$developerCommand = Join-Path $visualStudio "Common7\Tools\VsDevCmd.bat"
$windowsSdkBin = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName $target } |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ "rc.exe") } |
    Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($windowsSdkBin)) {
    throw "Windows SDK $Architecture resource compiler was not found."
}
$buildTemp = Join-Path $temporary "temp"
$buildLib = Join-Path $temporary "lib"
$command = 'set "PATH=' + $windowsSdkBin + ';%PATH%" && call "' +
    $developerCommand + '" -no_logo -arch=' + $toolArch + ' -host_arch=' + $toolArch + ' && ' +
    '"' + $python + '" "' + $setup + '" build_ext --inplace --build-temp "' +
    $buildTemp + '" --build-lib "' + $buildLib + '"'
Push-Location -LiteralPath $projectRoot
try {
    & $env:ComSpec /d /s /c $command
    if ($LASTEXITCODE -ne 0) {
        throw "Cython extension build failed with exit code $LASTEXITCODE."
    }
} finally {
    Pop-Location
}

$extensions = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot "src\xp750_rip") `
    -Filter "_cython_kernels*.pyd" -File)
if ($extensions.Count -ne 1) {
    throw "Expected exactly one compiled Cython extension, found $($extensions.Count)."
}

$bytes = [System.IO.File]::ReadAllBytes($extensions[0].FullName)
$peOffset = [BitConverter]::ToInt32($bytes, 0x3c)
$machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
if ($machine -ne $expectedMachine) {
    throw ("Cython extension is not $Architecture (PE machine 0x{0:X4})." -f $machine)
}
Write-Host "Cython $Architecture extension: $($extensions[0].FullName)"

$xpsExtensions = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot "src\xp750_rip") `
    -Filter "_windows_xps_native*.pyd" -File)
if ($xpsExtensions.Count -ne 1) {
    throw "Expected exactly one native Windows XPS adapter."
}
$xpsBytes = [System.IO.File]::ReadAllBytes($xpsExtensions[0].FullName)
$xpsPeOffset = [BitConverter]::ToInt32($xpsBytes, 0x3c)
if ([BitConverter]::ToUInt16($xpsBytes, $xpsPeOffset + 4) -ne $expectedMachine) {
    throw "Native Windows XPS adapter is not $Architecture."
}
Write-Host "Native XPS $Architecture extension: $($xpsExtensions[0].FullName)"
