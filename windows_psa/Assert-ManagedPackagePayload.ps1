[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]$Archive,
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][ValidateSet('x64','arm64')][string]$Architecture
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
foreach ($entry in $Archive.Entries) {
    if ($entry.FullName -match '(?i)(^Runtime/|(^|/)python[^/]*\.(dll|exe)$|\.(pyd|py|pyc|pyo)$)') {
        throw "A managed package contains an obsolete interpreter payload: $($entry.FullName)"
    }
}
foreach ($name in @('pyToneRIP.QueueHelper.exe', 'pyToneRIP.RipCore.dll', 'pyToneRIP.RipWindows.dll')) {
    $entry = $Archive.GetEntry($name)
    if ($null -eq $entry) { throw "The managed package is missing $name." }
    $data = [IO.MemoryStream]::new()
    $source = $entry.Open()
    try { $source.CopyTo($data) } finally { $source.Dispose() }
    try { $bytes = $data.ToArray() } finally { $data.Dispose() }
    $assembly = [Reflection.Assembly]::ReflectionOnlyLoad($bytes)
    if ($assembly.GetName().Version -ne [version]$Version) {
        throw "Packaged assembly version differs from ${Version}: $name"
    }
    if ($name -eq 'pyToneRIP.QueueHelper.exe') {
        $pe = [BitConverter]::ToInt32($bytes, 60)
        $machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
        $expectedMachine = if ($Architecture -eq 'arm64') { 0xAA64 } else { 0x8664 }
        if ($machine -ne $expectedMachine) {
            throw ('QueueHelper machine mismatch: expected {0}, found 0x{1:X4}.' -f $Architecture, $machine)
        }
        $references = @($assembly.GetReferencedAssemblies() | ForEach-Object Name)
        foreach ($required in @('pyToneRIP.RipCore', 'pyToneRIP.RipWindows')) {
            if ($references -notcontains $required) {
                throw "QueueHelper has not been connected to the managed backend: missing $required reference."
            }
        }
    }
}
