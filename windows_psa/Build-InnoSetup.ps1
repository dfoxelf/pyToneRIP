[CmdletBinding()]
param(
    [string]$Version,
    [string]$ModuleSetRoot,
    [ValidateSet('x64','ARM64')]
    [string]$Architecture = 'x64',
    [string]$OutputDirectory,
    [string]$ISCCPath = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Version = & (Join-Path $PSScriptRoot 'Get-BuildVersion.ps1') -Version $Version
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$artifactRoot = Join-Path $scriptRoot 'artifacts'
$targetArch = $Architecture.ToLowerInvariant()
$suffix = if ($targetArch -eq 'x64') { '' } else { "-$targetArch" }
if ([string]::IsNullOrWhiteSpace($ModuleSetRoot)) {
    $ModuleSetRoot = Join-Path $artifactRoot "pyToneRIP-ModuleSet-$Version$suffix"
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = $artifactRoot
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$moduleRoot = (Resolve-Path -LiteralPath $ModuleSetRoot -ErrorAction Stop).ProviderPath
foreach ($cleanupFile in @('Uninstall-pyToneRIP.ps1', 'Clear-PyToneRipPrintState.ps1', 'Clear-PyToneRipRegistryState.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $scriptRoot $cleanupFile) -PathType Leaf)) {
        throw "The installer cleanup source is missing: $cleanupFile."
    }
}
$compiler = (Resolve-Path -LiteralPath $ISCCPath -ErrorAction Stop).ProviderPath
$readyPath = Join-Path $moduleRoot 'PACKAGE-READY.json'
$ready = Get-Content -LiteralPath $readyPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($ready.schema -ne 'pytone-rip.package-ready' -or $ready.version -ne $Version) {
    throw 'The requested version does not match PACKAGE-READY.json.'
}

# The audit reflection-loads package assemblies. Start a fresh process because
# the package factory may have already audited the same assemblies in this session.
$audit = Join-Path $scriptRoot 'Test-ModulePackageSet.ps1'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $audit -ModuleSetRoot $moduleRoot -ExpectedArchitecture $targetArch
if ($LASTEXITCODE -ne 0) {
    throw "Package audit failed with exit code $LASTEXITCODE."
}

$catalog = Get-Content -LiteralPath (Join-Path $moduleRoot 'catalog.json') `
    -Raw -Encoding UTF8 | ConvertFrom-Json
if ($catalog.core.package_identity -ne 'pyToneRIP.Manager' -or
    $catalog.package_version -ne $Version) {
    throw 'Unexpected package identity or catalog version.'
}

# The shortcut AUMID in pyToneRIP.iss is tied to this Publisher. Fail
# explicitly if signing identity changes rather than shipping a dead link.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$managerPath = Join-Path $moduleRoot ([string]$catalog.core.package_file)
$archive = [System.IO.Compression.ZipFile]::OpenRead($managerPath)
try {
    $entry = $archive.GetEntry('AppxManifest.xml')
    if ($null -eq $entry) { throw 'Manager MSIX has no AppxManifest.xml.' }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($manifest.Package.Identity.Name -ne 'pyToneRIP.Manager' -or
        $manifest.Package.Identity.Publisher -ne 'CN=pyToneRIP' -or
        @($manifest.Package.Applications.Application).Count -ne 1 -or
        $manifest.Package.Applications.Application.Id -ne 'App') {
        throw 'Manager identity changed; update the installer AUMID before compiling.'
    }
} finally { $archive.Dispose() }

$setupName = "pyToneRIP-Setup-$Version-$targetArch-Beta-uwp-psa"
$setupPath = Join-Path $OutputDirectory "$setupName.exe"
if (Test-Path -LiteralPath $setupPath) {
    throw "Setup EXE already exists; refusing to overwrite it: $setupPath"
}

# An ICO can contain PNG-compressed images. Generate it from the existing
# package logos so Setup and the optional desktop shortcut use the same art.
$buildDir = Join-Path $scriptRoot 'installer\.build'
New-Item -ItemType Directory -Path $buildDir -Force | Out-Null
$iconPath = Join-Path $buildDir 'pyToneRIP.ico'
$licenseSource = Join-Path (Split-Path -Parent $scriptRoot) 'LICENSE'
$licensePath = Join-Path $buildDir 'LICENSE.txt'
Copy-Item -LiteralPath $licenseSource -Destination $licensePath -Force
$iconSources = @(
    (Join-Path $scriptRoot 'pyToneRIP\Assets\Square44x44Logo.png'),
    (Join-Path $scriptRoot 'pyToneRIP\Assets\Square150x150Logo.png')
)
Add-Type -AssemblyName System.Drawing
$iconImages = @(
    foreach ($source in $iconSources) {
        $bitmap = [System.Drawing.Bitmap]::FromFile($source)
        try {
            if ($bitmap.Width -ne $bitmap.Height -or $bitmap.Width -gt 256) {
                throw "Invalid square application logo: $source"
            }
            [pscustomobject]@{
                Width = $bitmap.Width
                Bytes = [System.IO.File]::ReadAllBytes($source)
            }
        } finally { $bitmap.Dispose() }
    }
)
$stream = [System.IO.File]::Create($iconPath)
try {
    $writer = [System.IO.BinaryWriter]::new($stream)
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$iconImages.Count)
        $offset = 6 + 16 * $iconImages.Count
        foreach ($item in $iconImages) {
            $writer.Write([byte]($item.Width % 256))
            $writer.Write([byte]($item.Width % 256))
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$item.Bytes.Length)
            $writer.Write([uint32]$offset)
            $offset += $item.Bytes.Length
        }
        foreach ($item in $iconImages) { $writer.Write([byte[]]$item.Bytes) }
    } finally { $writer.Dispose() }
} finally { $stream.Dispose() }

# Use BMP inputs for compatibility with the supported Inno Setup 6 compiler.
# Keep PNG source art in the repository; wizard bitmaps are build outputs.
$wizardImagePath = Join-Path $buildDir 'WizardImage.bmp'
$wizardSmallImagePath = Join-Path $buildDir 'WizardSmallImage.bmp'
$wizardImages = @(
    @{
        Source = Join-Path $scriptRoot 'installer\Assets\WizardImage.png'
        Destination = $wizardImagePath
    },
    @{
        Source = Join-Path $scriptRoot 'pyToneRIP\Assets\Square150x150Logo.png'
        Destination = $wizardSmallImagePath
    }
)
foreach ($item in $wizardImages) {
    if (-not (Test-Path -LiteralPath $item.Source -PathType Leaf)) {
        throw "Installer wizard artwork is missing: $($item.Source)"
    }
    $bitmap = [System.Drawing.Bitmap]::FromFile($item.Source)
    try {
        $bitmap.Save($item.Destination, [System.Drawing.Imaging.ImageFormat]::Bmp)
    } finally { $bitmap.Dispose() }
}

$issPath = Join-Path $scriptRoot 'installer\pyToneRIP.iss'
$arguments = @(
    "/DPackageVersion=$Version",
    "/DPackageArchitecture=$targetArch",
    "/DModuleSetDir=$moduleRoot",
    "/DInstallerIcon=$iconPath",
    "/DInstallerLicense=$licensePath",
    "/DInstallerWizardImage=$wizardImagePath",
    "/DInstallerWizardSmallImage=$wizardSmallImagePath",
    "/O$OutputDirectory",
    "/F$setupName",
    $issPath
)
[void][IO.Directory]::CreateDirectory($OutputDirectory)
& $compiler @arguments
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setupPath -PathType Leaf)) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE."
}
$hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
Write-Host "Setup ready: $setupPath"
Write-Host "SHA-256: $hash"
if ((Get-AuthenticodeSignature -LiteralPath $setupPath).Status -ne 'Valid') {
    Write-Warning 'The bootstrap EXE has no trusted Authenticode signature. Sign it before public distribution.'
}
