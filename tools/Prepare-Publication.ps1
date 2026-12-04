<#
.SYNOPSIS
Plan, copy and verify the curated checkout without an interpreter.
No commit, push, deletion, build or release unless the corresponding mode is explicit.
#>
[CmdletBinding()]
param(
    [switch]$Apply,[switch]$Verify,[switch]$SyncEnvironment,[switch]$Build,
    [string]$Version,[string]$SigningRoot,
    [string]$Destination='C:\Dev-github\PyToneRIP',
    [string]$ScanRules,[string]$SourceRoot,[string]$PublicationPolicy
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if([string]::IsNullOrWhiteSpace($SourceRoot)) {$SourceRoot=Split-Path -Parent $PSScriptRoot}
$source=[IO.Path]::GetFullPath($SourceRoot).TrimEnd('\')
$destination=[IO.Path]::GetFullPath($Destination).TrimEnd('\')
if($source -eq $destination -or $source.StartsWith($destination+'\',[StringComparison]::OrdinalIgnoreCase) -or $destination.StartsWith($source+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Source and destination must be separate, non-nested directories.'}
if(-not (Test-Path -LiteralPath $source -PathType Container) -or -not (Test-Path -LiteralPath (Join-Path $destination '.git'))) {throw 'Source and an existing destination Git checkout are required.'}
foreach($root in @($source,$destination)) {for($part=Get-Item -LiteralPath $root;$null -ne $part;$part=$part.Parent) {if(($part.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {throw 'Linked roots are forbidden.'}}}
if($Apply -and $Verify) {throw 'Choose Apply or Verify.'}
if(($Build -or $SyncEnvironment) -and -not ($Apply -or $Verify)) {throw 'Environment/build mode requires Apply or Verify.'}
if($Build -and [string]::IsNullOrWhiteSpace($Version)) {throw 'Build requires an explicit four-part Version.'}
if($SigningRoot) {$SigningRoot=[IO.Path]::GetFullPath($SigningRoot);if($SigningRoot -eq $destination -or $SigningRoot.StartsWith($destination+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Private signing material must stay outside the publication checkout.'}}
if(-not $PublicationPolicy) {$PublicationPolicy=Join-Path $source 'tools\publication-files.json'}
if(-not $ScanRules) {$ScanRules=Join-Path $source '.tmp\publication-private-rules.json'}
$policy=Get-Content -LiteralPath $PublicationPolicy -Raw -Encoding UTF8 | ConvertFrom-Json
$patterns=@((Get-Content -LiteralPath $ScanRules -Raw -Encoding UTF8 | ConvertFrom-Json).patterns)
if($patterns.Count -eq 0) {throw 'Private scan rules cannot be empty.'}
$rules=@($patterns | ForEach-Object {[regex]::new($_,[Text.RegularExpressions.RegexOptions]::IgnoreCase)})
$approved=@($policy.files);$preserved=@($policy.preserve_destination)
$selected=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($relative in $approved+$preserved) {if(-not $selected.Add($relative)) {throw 'Duplicate/case-colliding policy paths.'}}
$documents=@($approved | Where-Object {$_ -like 'docs/*'})
if(($documents -join "`n") -cne (@($policy.approved_documents) -join "`n")) {throw 'Documentation requires explicit approved_documents entries.'}
$generated=@('.git','.venv','__pycache__','bin','obj','build','dist','apppackages','artifacts','signing-local','.build','import-drafts','capabilitymodels','pdcmodels','pdrmodels','.pytest_cache','.uv-cache')
$generatedNames=@('capabilities.generated.json','capabilities.common.json','capabilities.index.json','catalog-signing.cer','_cython_kernels.c')
$forbidden=@('.py','.pyx','.pxd','.pyc','.pyo','.pyd','.pdb','.exe','.dll','.msix','.msixbundle','.appx','.appxbundle','.pfx','.p12','.key','.pem','.log','.etl','.winmdobj','.user','.suo')
function Safe-Path([string]$root,[string]$relative) {
    if(-not $relative -or $relative.Contains('\') -or $relative.Contains(':') -or [IO.Path]::IsPathRooted($relative) -or @($relative.Split('/') | Where-Object {$_ -in @('.','..','')}).Count -ne 0) {throw "Invalid relative policy path: $relative"}
    $current=$root
    foreach($piece in $relative.Split('/')) {$current=Join-Path $current $piece;if(Test-Path -LiteralPath $current) {if(((Get-Item -LiteralPath $current).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {throw 'Links/reparse points are forbidden.'}}}
    $full=[IO.Path]::GetFullPath($current)
    if(-not $full.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Policy path escaped its root.'}
    return $full
}
function Exclusion([string]$relative) {
    $parts=$relative.ToLowerInvariant().Split('/');$name=$parts[-1]
    if(@($parts | Where-Object {$_ -in $generated}).Count -gt 0 -or $name -in $generatedNames) {return 'generated, cache, local signing or environment'}
    if([IO.Path]::GetExtension($name) -in $forbidden -or $name.StartsWith('.env')) {return 'binary output, obsolete interpreter, diagnostic or possible secret'}
    if($parts[0] -in @('reference','checkpoints','tmp','.tmp')) {return 'local research or scratch data'}
    return $null
}
function Digest([string]$path) {if(Test-Path -LiteralPath $path -PathType Leaf) {return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash};return $null}
function Inventory([string]$root) {$files=@(& git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard);if($LASTEXITCODE -ne 0) {throw 'Git inventory failed.'};return @($files | Sort-Object -Unique)}
function Scan([string]$path,[string]$relative) {
    $bytes=[IO.File]::ReadAllBytes($path);$texts=@($relative,[Text.Encoding]::UTF8.GetString($bytes))
    if($bytes -contains 0) {$texts+=@([Text.Encoding]::Unicode.GetString($bytes),[Text.Encoding]::BigEndianUnicode.GetString($bytes))}
    for($i=0;$i -lt $rules.Count;$i++) {foreach($text in $texts) {if($rules[$i].IsMatch($text)) {$report.errors.Add("${relative}: private scan rule #$($i+1)");break}}}
}
$reports=Join-Path $source '.tmp\publication-reports';[IO.Directory]::CreateDirectory($reports) | Out-Null
$stamp=[DateTime]::UtcNow.ToString('yyyyMMddTHHmmss.fffffffZ');$reportPath=Join-Path $reports ($stamp+'.json')
$report=[ordered]@{source=$source;destination=$destination;policy_sha256=(Digest $PublicationPolicy);scan_rules_sha256=(Digest $ScanRules);excluded_directory_names=$generated;excluded_generated_names=$generatedNames;excluded_suffixes=$forbidden;mode=$(if($Apply){'apply'}elseif($Verify){'verify'}else{'plan'});status='planning';included=[Collections.Generic.List[object]]::new();excluded=[Collections.Generic.List[object]]::new();preserved=[Collections.Generic.List[object]]::new();destination_extras=[Collections.Generic.List[object]]::new();errors=[Collections.Generic.List[string]]::new();build_verified=$false;release_published=$false}
function Save-Report {[IO.File]::WriteAllText($reportPath,($report | ConvertTo-Json -Depth 30),[Text.UTF8Encoding]::new($false))}
function Run-Logged([string]$program,[string[]]$arguments,[string]$log) {
    Push-Location -LiteralPath $destination
    try {& $program @arguments 2>&1 | Tee-Object -FilePath $log | ForEach-Object {Write-Host $_};if($LASTEXITCODE -ne 0) {throw "Command failed; see $log"}} finally {Pop-Location}
}
try {
    foreach($relative in $approved) {
        $reason=Exclusion $relative;if($reason) {throw "Forbidden policy file: ${relative}: $reason"}
        $src=Safe-Path $source $relative;$dst=Safe-Path $destination $relative
        if(-not (Test-Path -LiteralPath $src -PathType Leaf)) {throw "Approved source missing: $relative"}
        Scan $src $relative;$sha=Digest $src;$previous=Digest $dst
        $report.included.Add([ordered]@{path=$relative;source_sha256=$sha;destination_sha256_before=$previous;action=$(if($sha -eq $previous){'unchanged'}else{'copy'})})
        if($relative.EndsWith('.csproj')) {
            [xml]$project=Get-Content -LiteralPath $src -Raw -Encoding UTF8
            if($project.DocumentElement.HasAttribute('Sdk') -and $project.SelectSingleNode('//*[local-name()="EnableDefaultCompileItems" and text()="false"]') -eq $null) {
                foreach($file in Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($src)) -Recurse -File -Filter '*.cs') {
                    $dependency=$file.FullName.Substring($source.Length+1).Replace('\','/')
                    if(-not (Exclusion $dependency) -and -not $selected.Contains($dependency)) {$report.errors.Add("${relative}: implicit compile input not approved: $dependency")}
                }
            }
            foreach($item in $project.SelectNodes('//*')) {
                $include=$item.GetAttribute('Include');if($item.LocalName -eq 'Import') {$include=$item.GetAttribute('Project')}
                if($item.LocalName -notin @('Compile','Page','ApplicationDefinition','ProjectReference','Content','None','EmbeddedResource','Import') -or -not $include -or $include -match '\$') {continue}
                if($include -match '[*?]') {
                    if(Exclusion ($relative.Substring(0,$relative.LastIndexOf('/')+1)+$include.Replace('\','/'))) {continue}
                    foreach($file in Get-ChildItem -Path (Join-Path ([IO.Path]::GetDirectoryName($src)) $include) -File) {
                        $dependency=$file.FullName.Substring($source.Length+1).Replace('\','/')
                        if(-not (Exclusion $dependency) -and -not $selected.Contains($dependency)) {$report.errors.Add("${relative}: resource input not approved: $dependency")}
                    }
                    continue
                }
                $dependency=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetDirectoryName($src)) $include))
                if(-not $dependency.StartsWith($source+'\',[StringComparison]::OrdinalIgnoreCase)) {$report.errors.Add("${relative}: project input escapes source");continue}
                $dependency=$dependency.Substring($source.Length+1).Replace('\','/')
                if(-not (Exclusion $dependency) -and -not $selected.Contains($dependency)) {$report.errors.Add("${relative}: dependency not approved: $dependency")}
            }
        }
    }
    foreach($relative in $preserved) {$dst=Safe-Path $destination $relative;if(-not (Test-Path -LiteralPath $dst -PathType Leaf)) {throw "Required curated destination file missing: $relative"};Scan $dst $relative;$report.preserved.Add(@{path=$relative;sha256=(Digest $dst)})}
    foreach($relative in (Inventory $source)) {if($relative -notin $approved) {$reason=Exclusion $relative;if(-not $reason) {$reason=if($relative -in $preserved){'curated destination version'}else{'not approved in publication policy'}};$report.excluded.Add(@{path=$relative;reason=$reason})}}
    foreach($relative in (Inventory $destination)) {if(-not $selected.Contains($relative)) {$path=Safe-Path $destination $relative;if(Test-Path -LiteralPath $path) {$report.destination_extras.Add(@{path=$relative;reason='not approved; review separately'})}}}
    if($report.destination_extras.Count -ne 0) {$report.errors.Add('Unapproved destination files remain; no automatic deletion.')}
    Save-Report
    if($report.errors.Count -ne 0) {throw "Preflight failed: $($report.errors.Count) issue(s); see report."}
    if($Apply) {foreach($item in $report.included) {if($item.action -eq 'copy') {$src=Safe-Path $source $item.path;$dst=Safe-Path $destination $item.path;if((Digest $dst) -ne $item.destination_sha256_before) {throw 'Destination changed during transfer.'};if((Digest $src) -ne $item.source_sha256) {throw 'Source changed during transfer.'};[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dst)) | Out-Null;[IO.File]::Copy($src,$dst,$true)}}}
    if($Apply -or $Verify) {
        foreach($item in $report.included) {$src=Safe-Path $source $item.path;$dst=Safe-Path $destination $item.path;$after=Digest $dst;if((Digest $src) -ne $item.source_sha256 -or $after -ne $item.source_sha256) {throw "Content verification failed: $($item.path)"};$item.destination_sha256_after=$after}
        foreach($item in $report.preserved) {if((Digest (Safe-Path $destination $item.path)) -ne $item.sha256) {throw 'Curated destination file changed.'}}
        $report.status='files_verified_build_pending'
    } else {$report.status='plan_only'}
    if($SyncEnvironment -or $Build) {Run-Logged 'dotnet.exe' @('restore',(Join-Path $destination 'windows_psa\pyToneRIP.AssetCompiler\pyToneRIP.AssetCompiler.csproj')) (Join-Path $reports ($stamp+'-restore.log'))}
    if($Build) {
        $Version=& (Join-Path $destination 'windows_psa\Get-BuildVersion.ps1') -Version $Version
        if(-not [IO.File]::ReadAllText((Join-Path $destination 'README.md')).Contains($Version)) {throw 'Review the publication README for the requested version before building.'}
        $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File','.\windows_psa\Build-ModelPackageSet.ps1','-Version',$Version);if($SigningRoot) {$arguments+=@('-SigningRoot',$SigningRoot)}
        Run-Logged 'powershell.exe' $arguments (Join-Path $reports ($stamp+'-module-build.log'))
        Run-Logged 'powershell.exe' @('-NoProfile','-ExecutionPolicy','Bypass','-File','.\windows_psa\Build-InnoSetup.ps1','-Version',$Version) (Join-Path $reports ($stamp+'-installer-build.log'))
        $asset=Join-Path $destination "windows_psa\artifacts\pyToneRIP-Setup-$Version-x64-Beta-uwp-psa.exe";if(-not (Test-Path -LiteralPath $asset -PathType Leaf) -or (Get-Item -LiteralPath $asset).Length -eq 0) {throw 'Installer missing or empty after build.'}
        $report.build_verified=$true;$report.status='build_verified_release_pending';$report.version=$Version;$report.asset=@{path=$asset;size=(Get-Item -LiteralPath $asset).Length;sha256=(Digest $asset)}
    }
    Save-Report;Write-Host "$($report.status): $($approved.Count) approved files; report: $reportPath"
} catch {$report.status='failed';$report.errors.Add($_.Exception.Message);Save-Report;throw}
