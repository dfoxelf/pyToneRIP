[CmdletBinding()]
param([string]$Compiler)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Compiler)) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Specify -Compiler with the Roslyn csc.exe path.' }
    $installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($installation)) { throw 'Visual Studio MSBuild was not found.' }
    $Compiler = Join-Path $installation 'MSBuild\Current\Bin\Roslyn\csc.exe'
}
if (-not (Test-Path -LiteralPath $Compiler -PathType Leaf)) { throw "C# compiler not found: $Compiler" }
$output = Join-Path $repository '.tmp\screen-editor-checks'
[IO.Directory]::CreateDirectory($output) | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $repository 'windows_psa\pyToneRIP.RipCore') -Filter '*.cs' -File | ForEach-Object FullName)
$sources += @(Get-ChildItem -LiteralPath (Join-Path $repository 'tests\managed-screen-editor') -Filter '*.cs' -File | ForEach-Object FullName)
$executable = Join-Path $output 'ScreenViewportChecks.exe'
$resources=@(Get-ChildItem -LiteralPath (Join-Path $repository 'windows_psa\pyToneRIP.RipCore\Data') -File | ForEach-Object { '/resource:'+ $_.FullName+',pyToneRIP.RipCore.Data.'+$_.Name })
& $Compiler /nologo /langversion:7.3 /r:System.Numerics.dll /warnaserror+ /optimize+ /target:exe ("/out:" + $executable) @resources @sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $executable
exit $LASTEXITCODE
