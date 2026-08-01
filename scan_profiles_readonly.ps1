# Read-only audit scanner for DOLA manager browser profiles.
# It never writes, moves, or deletes production data.

$ErrorActionPreference = 'Stop'

$profileRoot = Join-Path $env:LOCALAPPDATA 'DaFangYue\WebView2\Accounts'
$settingsPath = Join-Path $env:LOCALAPPDATA 'DaFangYue\settings.json'

if (-not (Test-Path -LiteralPath $profileRoot -PathType Container)) {
    throw "Profile root not found: $profileRoot"
}
if (-not (Test-Path -LiteralPath $settingsPath -PathType Leaf)) {
    throw "Settings file not found: $settingsPath"
}

function Get-Leaf([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return '' }
    return Split-Path -Leaf ($value.TrimEnd('\', '/'))
}

function Get-AccountFolderKeys($account) {
    $keys = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($candidate in @((Get-Leaf "$($account.DataFolder)"), "$($account.ProfileKey)", "$($account.Id)")) {
        if (-not [string]::IsNullOrWhiteSpace($candidate)) { [void]$keys.Add($candidate.Trim()) }
    }
    return @($keys)
}

$settingsBytes = [IO.File]::ReadAllBytes($settingsPath)
$settingsSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($settingsBytes)).ToLowerInvariant()
$json = [Text.Encoding]::UTF8.GetString($settingsBytes) | ConvertFrom-Json
$accountsRaw = @($json.Accounts)

$accountByKey = @{}
$accountMap = foreach ($a in $accountsRaw) {
    $keys = @(Get-AccountFolderKeys $a)
    foreach ($key in $keys) {
        if (-not $accountByKey.ContainsKey($key)) { $accountByKey[$key] = @() }
        $accountByKey[$key] += $a
    }
    [pscustomobject]@{
        Id = "$($a.Id)"; ProfileKey = "$($a.ProfileKey)"; Email = "$($a.Email)"
        Name = "$($a.Name)"; LoginState = "$($a.LoginState)"
        LastCheckedAt = "$($a.LastCheckedAt)"; DataFolder = "$($a.DataFolder)"; FolderKeys = $keys
    }
}

# Backups/archives must never be treated as live account profiles.
$profileDirs = @(Get-ChildItem -LiteralPath $profileRoot -Directory | Where-Object {
    $_.Name -notmatch '^(orphan_backup_|\.archive$|archive$)'
})

$profiles = foreach ($dir in $profileDirs) {
    $size = 0L; $fileCount = 0
    foreach ($file in @(Get-ChildItem -LiteralPath $dir.FullName -Recurse -File -ErrorAction SilentlyContinue)) {
        $size += $file.Length; $fileCount++
    }
    $cookieOld = Join-Path $dir.FullName 'EBWebView\Default\Cookies'
    $cookieNetwork = Join-Path $dir.FullName 'EBWebView\Default\Network\Cookies'
    [pscustomobject]@{
        Folder = $dir.Name; FullName = $dir.FullName; LastWriteUtc = $dir.LastWriteTimeUtc.ToString('o')
        SizeBytes = $size; FileCount = $fileCount
        HasEBWebView = Test-Path (Join-Path $dir.FullName 'EBWebView')
        HasDefault = Test-Path (Join-Path $dir.FullName 'EBWebView\Default')
        HasCookies = (Test-Path $cookieOld) -or (Test-Path $cookieNetwork)
        CookiePath = if (Test-Path $cookieNetwork) { $cookieNetwork } elseif (Test-Path $cookieOld) { $cookieOld } else { '' }
        HasPrefs = Test-Path (Join-Path $dir.FullName 'EBWebView\Default\Preferences')
        HasLocalState = Test-Path (Join-Path $dir.FullName 'EBWebView\Local State')
    }
}

$mapped = @(); $orphans = @(); $ambiguous = @(); $matchedAccountIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($profile in $profiles) {
    $matches = @($accountByKey[$profile.Folder])
    if ($matches.Count -eq 1) {
        $account = $matches[0]
        [void]$matchedAccountIds.Add("$($account.Id)")
        $mapped += [pscustomobject]@{
            Folder = $profile.Folder; AccountId = "$($account.Id)"; ProfileKey = "$($account.ProfileKey)"
            Email = "$($account.Email)"; LoginState = "$($account.LoginState)"; LastChecked = "$($account.LastCheckedAt)"
            LastWrite = $profile.LastWriteUtc; HasCookies = $profile.HasCookies; CookiePath = $profile.CookiePath
        }
    } elseif ($matches.Count -gt 1) {
        $ambiguous += [pscustomobject]@{ Folder = $profile.Folder; AccountIds = @($matches | ForEach-Object { "$($_.Id)" }) }
    } else {
        $orphans += $profile.Folder
    }
}

$accountsWithoutProfile = @($accountMap | Where-Object { -not $matchedAccountIds.Contains($_.Id) } | ForEach-Object {
    [pscustomobject]@{ Id = $_.Id; ProfileKey = $_.ProfileKey; Email = $_.Email; FolderKeys = $_.FolderKeys }
})

[pscustomobject]@{
    AuditVersion = 2; GeneratedUtc = [DateTime]::UtcNow.ToString('o')
    ProfileRoot = $profileRoot; SettingsPath = $settingsPath; SettingsSha256 = $settingsSha256
    ProfileCount = $profiles.Count; AccountCount = $accountMap.Count; MappedCount = $mapped.Count
    OrphanCount = $orphans.Count; AmbiguousCount = $ambiguous.Count; AccountsWithoutProfileCount = $accountsWithoutProfile.Count
    OrphanFolders = $orphans; Ambiguous = $ambiguous; AccountsWithoutProfile = $accountsWithoutProfile; Mapped = $mapped
} | ConvertTo-Json -Depth 8 -Compress
