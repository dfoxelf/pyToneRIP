[CmdletBinding()]
param([string]$Version, [switch]$Resume, [string]$SigningRoot)
# Keep test packaging on the same managed factory as release packaging.
# This wrapper must not revive the obsolete interpreter build path.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Build-ModelPackageSet.ps1') -Version $Version -Resume:$Resume -SigningRoot $SigningRoot
