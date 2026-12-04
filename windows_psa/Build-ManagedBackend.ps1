[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputRoot,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$DotNetPath,
    [string]$GenerateAssetsRoot
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or ([version]$Version).Major -lt 2) {
    throw 'The managed backend requires a four-part version starting at 2.0.0.0.'
}
foreach ($part in $Version.Split('.')) {
    if ([int]$part -gt 65535) { throw 'A version component exceeds 65535.' }
}
if ([string]::IsNullOrWhiteSpace($DotNetPath)) {
    $DotNetPath = (Get-Command dotnet.exe -ErrorAction Stop).Source
}
$output = [IO.Path]::GetFullPath($OutputRoot)
$project = Join-Path $PSScriptRoot 'pyToneRIP.AssetCompiler\pyToneRIP.AssetCompiler.csproj'
# The compiler's project references build both runtime libraries. No MSIX,
# installer, interpreter, or physical printer is involved in this step.
& $DotNetPath build $project --configuration Release --output $output `
    "/p:Version=$Version" "/p:AssemblyVersion=$Version" "/p:FileVersion=$Version" `
    /p:ContinuousIntegrationBuild=true /nologo
if ($LASTEXITCODE -ne 0) { throw "Managed backend build failed: $LASTEXITCODE." }
foreach ($name in @('pyToneRIP.RipCore.dll', 'pyToneRIP.RipWindows.dll', 'pyToneRIP.AssetCompiler.exe')) {
    $path = Join-Path $output $name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing managed output: $name" }
    if ([Reflection.AssemblyName]::GetAssemblyName($path).Version -ne [version]$Version) {
        throw "Managed output version differs from ${Version}: $name"
    }
}
if (-not [string]::IsNullOrWhiteSpace($GenerateAssetsRoot)) {
    & (Join-Path $output 'pyToneRIP.AssetCompiler.exe') --output-dir ([IO.Path]::GetFullPath($GenerateAssetsRoot)) --version $Version
    if ($LASTEXITCODE -ne 0) { throw "Managed asset generation failed: $LASTEXITCODE." }
}
