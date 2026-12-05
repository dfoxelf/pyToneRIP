# pyToneRIP

[![License: GPL-3.0-only](https://img.shields.io/badge/license-GPL--3.0--only-blue?style=flat-square)](LICENSE)
[![Windows 11 x64](https://img.shields.io/badge/Windows%2011-x64-0078D4?style=flat-square)](#requirements)
[![Windows 11 ARM64](https://img.shields.io/badge/Windows%2011-ARM64-0078D4?style=flat-square)](#requirements)
[![UWP PSA MSIX builds](https://github.com/dfoxelf/pyToneRIP/actions/workflows/uwp-psa.yml/badge.svg?branch=uwp-psa&event=push)](https://github.com/dfoxelf/pyToneRIP/actions/workflows/uwp-psa.yml?query=branch%3Auwp-psa)
[![UWP PSA x64 installer downloads](https://img.shields.io/github/downloads/dfoxelf/pyToneRIP/v2.0.0.8-uwp_psa/pyToneRIP-Setup-2.0.0.8-x64-Beta-uwp-psa.exe?style=flat-square&label=x64%20downloads&displayAssetName=false&color=087F67&v=8)](https://github.com/dfoxelf/pyToneRIP/releases/tag/v2.0.0.8-uwp_psa)
[![UWP PSA ARM64 installer downloads](https://img.shields.io/github/downloads/dfoxelf/pyToneRIP/v2.0.0.8-uwp_psa/pyToneRIP-Setup-2.0.0.8-arm64-Beta-uwp-psa.exe?style=flat-square&label=ARM64%20downloads&displayAssetName=false&color=087F67&v=8)](https://github.com/dfoxelf/pyToneRIP/releases/tag/v2.0.0.8-uwp_psa)
[![Architecture](https://img.shields.io/badge/backend-C%23-512BD4?style=flat-square)](#architecture)
[![UWP PSA prerelease](https://img.shields.io/github/v/release/dfoxelf/pyToneRIP?include_prereleases&filter=%2A-uwp_psa&style=flat-square&label=uwp-psa%20prerelease&v=8)](https://github.com/dfoxelf/pyToneRIP/releases/tag/v2.0.0.8-uwp_psa)

Copyright © 2026 Alexander Eichhorn.

pyToneRIP is a monochrome Epson RIP with a Windows Print Support App, photo
preview and placement, QUAD curves, configurable physical ink routing, and
streamed native printer output. This `uwp-psa` branch moves the backend and its
build tools to C#. The new architecture starts at **2.0.0.0**. A development
version number does not mean an installer has been built or a release published.

## Download the preview

Version **2.0.0.8**, for Windows 11. Download the [x64 installer](https://github.com/dfoxelf/pyToneRIP/releases/download/v2.0.0.8-uwp_psa/pyToneRIP-Setup-2.0.0.8-x64-Beta-uwp-psa.exe) or the [ARM64 installer](https://github.com/dfoxelf/pyToneRIP/releases/download/v2.0.0.8-uwp_psa/pyToneRIP-Setup-2.0.0.8-arm64-Beta-uwp-psa.exe).

See the [release notes](https://github.com/dfoxelf/pyToneRIP/releases/tag/v2.0.0.8-uwp_psa) for what's new, installer sizes and SHA-256 checksums.

## Architecture

| Project | Responsibility |
| --- | --- |
| `pyToneRIP` / `pyToneRIP.Tasks` | UWP interface, PSA workflow, preferences, preview and job capture |
| `pyToneRIP.RipCore` | QUAD evaluation, tonal processing, resampling, dithering, weave and ESC/P2 |
| `pyToneRIP.RipWindows` | TIFF/WIC and high precision XPS adapters, USBPRINT and physical RAW queues |
| `pyToneRIP.QueueHelper` | Packaged desktop host; calls the backend libraries directly and handles system queue operations |
| `pyToneRIP.AssetCompiler` | Build-time capabilities, PDC/PDR and catalog generation |

The desktop host remains necessary for the existing USBPRINT, spooler and
desktop XPS APIs. It runs the managed backend in its own process, without a
second backend executable or an interpreter. UWP and desktop components retain
their existing job handoff and cancellation contracts.

The 8-bit and 16-bit paths keep separate sample calculations. The 16-bit path
uses the original 256 QUAD nodes to calculate 65536 input levels and retains
the high precision Windows XPS raster. It does not pass through an 8-bit raster.

Raster processing uses rows or bounded bands. Online delivery starts sending
native output as it is generated. Strict offline delivery renders and validates
the complete native stream before opening the printer connection. Copies are
rendered once and replayed in the requested collated or uncollated order.

## Requirements

- Windows 11 x64 or ARM64, build 26100 or later.
- Visual Studio 2022 with UWP/XAML build tools and MSBuild.
- .NET SDK for the SDK-style backend projects.
- .NET Framework 4.8.1 developer targeting pack.
- Windows SDK 10.0.26100.0, including SignTool.
- Inno Setup 6 for the bootstrap installer.

No Python environment, Cython compiler or interpreter packaging step is needed.
The canonical managed printer descriptions live in
`windows_psa/pyToneRIP.RipWindows/Catalog`. Threshold resources retain their
original bytes and license notices. Source PPDs and other model inputs remain
in `printer_catalog`; included Epson ESC/P-R PPDs retain their GPL 2.0-or-later
license in `licenses/Epson-escpr-GPL-2.0.txt`.

## Build the package and installer

Run from this checkout's root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\windows_psa\Build-ModelPackageSet.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\windows_psa\Build-InnoSetup.ps1
```

Both scripts read `windows_psa/Version.props`, initially `2.0.0.0`. An explicit
`-Version 2.0.0.1` overrides that value for the requested build. Each issued build
needs a new four-part version. The package factory builds the C# libraries and
asset compiler, generates model assets, builds and signs the Manager MSIX, and
audits its contents. Inno Setup accepts only the matching verified package set.
It writes `windows_psa/artifacts/pyToneRIP-Setup-<version>-<arch>-Beta-uwp-psa.exe`.

Existing complete artifact directories are protected against overwrite.
`-Resume` continues an incomplete package build; it does not overwrite a
completed release. Run the factory with access to its external build/signing
tools. The MSIX and installer build scripts must be run explicitly.

The development signing identity is stored in the ignored
`windows_psa/signing-local` directory. Keep its PFX and password private and
together. To reuse an existing identity outside the checkout, pass
`-SigningRoot 'C:\path\to\private-signing-dir'` to the package factory.

### GitHub Actions

The UWP PSA workflow builds independent x64 and ARM64 MSIX packages with the
Visual Studio UWP tools. Inno Setup wraps each package, dependencies and the
public test certificate in an EXE. Download the EXE for your Windows
architecture from Releases. Its MSIX uses a CI-generated test certificate.
The Inno bootstrap executable has no public Authenticode signature.

The local scripts default to x64. Pass -Architecture ARM64 to both
Build-ModelPackageSet.ps1 and Build-InnoSetup.ps1 to prepare an ARM64 installer.

Both architectures use the same MSIX version in each Actions run. Its first
three components come from Version.props and its fourth is the workflow run
number. A new run increments the number. Retrying a run preserves its version.
Local builds continue to read the full version from Version.props.

The Python edition keeps its existing release tags on main. UWP PSA releases
use the suffix -uwp_psa, for example v2.0.0.5-uwp_psa for MSIX version 2.0.0.5.
A release tag points to the commit of a successful workflow run, whose
verified artifacts are uploaded to GitHub Releases. Tagging does not start
another build.

The project is licensed under GPL 3.0 only unless a file states otherwise;
see [LICENSE](LICENSE).
