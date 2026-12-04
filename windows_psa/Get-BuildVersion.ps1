[CmdletBinding()]
param([string]$Version)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$properties = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Version.props') -Raw -Encoding UTF8
    $Version = [string]$properties.Project.PropertyGroup.RipVersion
}
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$' -or ([version]$Version).Major -lt 2) {
    throw 'Version must contain four numeric components and start at 2.0.0.0.'
}
foreach ($part in $Version.Split('.')) {
    if ([int]$part -gt 65535) { throw 'A version component exceeds 65535.' }
}
return ([version]$Version).ToString(4)
