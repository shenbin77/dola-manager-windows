<# Safe, dynamic orphan-profile isolation. Default is dry-run; it never deletes. #>
[CmdletBinding()]
param(
    [switch]$Force,
    [string]$ExpectedSettingsSha256 = '',
    [int]$ExpectedAccountCount = -1
)

$ErrorActionPreference = 'Stop'
$profileRoot = Join-Path $env:LOCALAPPDATA 'DaFangYue\WebView2\Accounts'
$settingsPath = Join-Path $env:LOCALAPPDATA 'DaFangYue\settings.json'
$scannerPath = Join-Path $PSScriptRoot 'scan_profiles_readonly.ps1'
$archiveParent = Join-Path $env:LOCALAPPDATA 'DaFangYue\WebView2\ProfileArchive'

function Get-Audit {
    $raw = & $scannerPath
    if ($LASTEXITCODE -ne 0) { throw 'Read-only profile audit failed.' }
    return ($raw | ConvertFrom-Json)
}

if ($Force) {
    if ([string]::IsNullOrWhiteSpace($ExpectedSettingsSha256) -or $ExpectedAccountCount -lt 0) {
        throw 'Force mode requires -ExpectedSettingsSha256 and -ExpectedAccountCount from a reviewed dry-run.'
    }
    $managerProcesses = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
        $_.Name -match '豆包多开管理器|DaFangYue' -or $_.CommandLine -match '豆包DOLA多开管理器|DaFangYue'
    })
    if ($managerProcesses.Count -gt 0) { throw 'DOLA manager is running. Exit it before profile isolation.' }
}

$audit = Get-Audit
if ($audit.AmbiguousCount -ne 0) { throw "Unsafe mapping: $($audit.AmbiguousCount) ambiguous profile folder(s)." }
if ($Force -and ($audit.SettingsSha256 -ne $ExpectedSettingsSha256.ToLowerInvariant() -or $audit.AccountCount -ne $ExpectedAccountCount)) {
    throw 'settings.json hash/account count changed since review; aborting without moves.'
}

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$archiveRoot = Join-Path $archiveParent ("orphan_profiles_$timestamp")
$profileRootResolved = [IO.Path]::GetFullPath($profileRoot).TrimEnd('\') + '\'
$archiveResolved = [IO.Path]::GetFullPath($archiveRoot).TrimEnd('\') + '\'
if ($archiveResolved.StartsWith($profileRootResolved, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Archive root must be outside the live Accounts directory.'
}

Write-Host (if ($Force) { 'APPLY mode: moving reviewed orphans; nothing is deleted.' } else { 'DRY-RUN mode: no folders will be moved.' })
Write-Host "Settings SHA256: $($audit.SettingsSha256)"
Write-Host "Account count: $($audit.AccountCount)"

$processed = 0
foreach ($name in @($audit.OrphanFolders)) {
    # Re-audit before every move. Any live metadata change stops the operation.
    $fresh = Get-Audit
    if ($fresh.SettingsSha256 -ne $audit.SettingsSha256 -or $fresh.AccountCount -ne $audit.AccountCount) {
        throw 'Live account metadata changed during isolation; stopped before the next move.'
    }
    if (@($fresh.OrphanFolders) -notcontains $name) { Write-Host "SKIP (no longer orphan): $name"; continue }
    $source = [IO.Path]::GetFullPath((Join-Path $profileRoot $name))
    if (-not ($source + '\').StartsWith($profileRootResolved, [StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe source path: $source" }
    if (-not (Test-Path -LiteralPath $source -PathType Container)) { Write-Host "SKIP (missing): $name"; continue }
    $destination = Join-Path $archiveRoot $name
    if ($Force) {
        New-Item -ItemType Directory -Path $archiveRoot -Force | Out-Null
        Move-Item -LiteralPath $source -Destination $destination
        Write-Host "MOVED: $name -> $destination"
    } else {
        Write-Host "WOULD MOVE: $name -> $destination"
    }
    $processed++
}

Write-Host "Candidates processed: $processed"
Write-Host "Archive location: $archiveRoot"
if (-not $Force) {
    Write-Host "To apply after review: .\isolate_orphan_profiles.ps1 -Force -ExpectedSettingsSha256 $($audit.SettingsSha256) -ExpectedAccountCount $($audit.AccountCount)"
}
