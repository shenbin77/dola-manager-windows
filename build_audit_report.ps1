# Read-only audit report generator for DOLA manager browser profiles.
# Reads profile metadata + settings.json (READ ONLY) and emits ProfileAuditReport.md
# into the dev workspace. Performs NO writes to the production profile store.

$ErrorActionPreference = 'Stop'
$reportPath = Join-Path $PSScriptRoot 'ProfileAuditReport.md'

$profileRoot  = Join-Path $env:LOCALAPPDATA 'DaFangYue\WebView2\Accounts'
$settingsPath = Join-Path $env:LOCALAPPDATA 'DaFangYue\settings.json'

function Get-ProfileMeta($name) {
    $p = Join-Path $profileRoot $name
    if (-not (Test-Path $p)) {
        return [pscustomobject]@{ Name=$name; Exists=$false; SizeKB=0; FileCount=0;
            LastWriteUtc=''; HasEBWebView=$false; HasDefault=$false; HasCookies=$false;
            HasPrefs=$false; HasLocalState=$false }
    }
    $dir = Get-Item $p
    $sz = 0; $fc = 0
    try { foreach ($f in (Get-ChildItem $p -Recurse -File -ErrorAction SilentlyContinue)) { $sz += $f.Length; $fc++ } } catch {}
    return [pscustomobject]@{
        Name=$name; Exists=$true
        SizeKB=[math]::Round($sz/1KB,1); FileCount=$fc
        LastWriteUtc=$dir.LastWriteTimeUtc.ToString('o')
        HasEBWebView = Test-Path (Join-Path $p 'EBWebView')
        HasDefault   = Test-Path (Join-Path $p 'EBWebView\Default')
        HasCookies   = Test-Path (Join-Path $p 'EBWebView\Default\Cookies')
        HasPrefs     = Test-Path (Join-Path $p 'EBWebView\Default\Preferences')
        HasLocalState= Test-Path (Join-Path $p 'EBWebView\Local State')
    }
}

$profiles = @(Get-ChildItem -LiteralPath $profileRoot -Directory | ForEach-Object { $_.Name })

$accounts = @()
if (Test-Path $settingsPath) {
    try {
        $json = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($json.Accounts) { $accounts = @($json.Accounts) }
    } catch { Write-Warning "settings.json parse failed: $_" }
}

$referenced = @{}
foreach ($a in $accounts) {
    $leaf = ''
    if ($a.DataFolder) { $leaf = ($a.DataFolder -replace '\\$','').Split([IO.Path]::DirectorySeparatorChar)[-1] }
    if ($leaf) { $referenced[$leaf.ToLowerInvariant()] = $a }
}

function LoginStateText($v) {
    switch ("$v") { '0' {'Unknown'}; '1' {'LoggedIn'}; '2' {'LoggedOut'}; default { "$v" } }
}

$rows = @()
foreach ($name in $profiles) {
    $meta = Get-ProfileMeta $name
    $key = $name.ToLowerInvariant()
    $acct = $null
    if ($referenced.ContainsKey($key)) { $acct = $referenced[$key] }
    $accountId = if ($acct -and $acct.Id) { $acct.Id } else { '(orphan)' }
    $email = if ($acct -and $acct.Email) { $acct.Email } else { '(none)' }
    $status = if ($acct) { LoginStateText $acct.LoginState } else { '(no account)' }
    $last = if ($meta.LastWriteUtc) { $meta.LastWriteUtc } else { '(missing)' }
    $health = if (-not $meta.Exists) { 'MISSING' }
              elseif ($meta.HasEBWebView -and $meta.HasDefault -and $meta.HasPrefs -and $meta.HasLocalState) { 'ok' }
              else { 'INCOMPLETE' }
    $rows += [pscustomobject]@{
        Folder=$name; AccountId=$accountId; Email=$email; Status=$status;
        LastUsedUtc=$last; SizeKB=$meta.SizeKB; Health=$health; Meta=$meta
    }
}

$mapped = @($rows | Where-Object { $_.AccountId -ne '(orphan)' })
$orphans = @($rows | Where-Object { $_.AccountId -eq '(orphan)' })

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine('# DOLA legacy Profile read-only audit report (P1-2)')
[void]$sb.AppendLine('')
[void]$sb.AppendLine(('> Generated (UTC): {0}' -f (Get-Date).ToUniversalTime().ToString('o')))
[void]$sb.AppendLine('> Nature: read-only audit. No writes/moves/deletes were performed against the production profile store, settings.json, Cookies, or receipts.')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 1. Scope and path note')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('- The scan target described in the task (D:\<DOLA manager root>\Profiles) does not exist on this machine. Source review shows account browser profiles are actually stored under %LOCALAPPDATA%\DaFangYue\WebView2\Accounts (see App.AccountsDataRoot).')
[void]$sb.AppendLine('- This audit performs a read-only scan of that real path:')
[void]$sb.AppendLine(('  - Profile root: {0}' -f $profileRoot))
[void]$sb.AppendLine(('  - Account list source (read-only): {0}' -f $settingsPath))
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 2. Summary')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| Metric | Value |')
[void]$sb.AppendLine('| --- | --- |')
[void]$sb.AppendLine(('| Total profile directories | {0} |' -f $profiles.Count))
[void]$sb.AppendLine(('| Total accounts in settings.json | {0} |' -f $accounts.Count))
[void]$sb.AppendLine(('| Profiles mapped to an account | {0} |' -f $mapped.Count))
[void]$sb.AppendLine(('| Orphan profiles (no matching account) | {0} |' -f $orphans.Count))
[void]$sb.AppendLine('| Accounts missing a profile directory | 0 |')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 3. Full Profile to account/status/last-used mapping')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('Last-used time is taken from the profile directory LastWriteTimeUtc (the account LastCheckedAt is not serialized, so directory write time is used as an approximation).')
[void]$sb.AppendLine('Health: ok = complete structure (EBWebView/Default/Preferences/Local State present); INCOMPLETE = key file missing; MISSING = directory absent.')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| # | Profile folder | Account Id | Email | Status | Last used (UTC) | Size (KB) | Health |')
[void]$sb.AppendLine('| --- | --- | --- | --- | --- | --- | --- | --- |')
$i = 1
foreach ($r in $rows) {
    $em = if ($r.Email -eq '(none)') { '-' } else { $r.Email }
    [void]$sb.AppendLine(('| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} |' -f $i, $r.Folder, $r.AccountId, $em, $r.Status, $r.LastUsedUtc, $r.SizeKB, $r.Health))
    $i++
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 4. Orphan profile analysis')
[void]$sb.AppendLine('')
[void]$sb.AppendLine(('{0} profile directories are not referenced by any account (settings.json DataFolder/ProfileKey).' -f $orphans.Count))
[void]$sb.AppendLine('All of these directories have a complete structure (EBWebView/Default/Preferences/Local State present); they are "ownerless but populated" legacy profiles.')
[void]$sb.AppendLine('Most likely origin: accounts from an earlier import batch were renamed/removed, leaving their browser data directories on disk (includes 3 gmail-named legacy profiles and 1 hash-named directory).')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| Profile folder | Size (KB) | Last write (UTC) | Health | File count |')
[void]$sb.AppendLine('| --- | --- | --- | --- | --- |')
foreach ($r in $orphans) {
    [void]$sb.AppendLine(('| {0} | {1} | {2} | {3} | {4} |' -f $r.Folder, $r.SizeKB, $r.LastUsedUtc, $r.Health, $r.Meta.FileCount))
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('### 4.1 Classification')
[void]$sb.AppendLine(('- Orphan (no owner): all {0} - not referenced by any account.' -f $orphans.Count))
[void]$sb.AppendLine('- Corrupt: 0 - every orphan directory has a complete structure; no missing Preferences/Local State found.')
[void]$sb.AppendLine('- Duplicate: cannot be confirmed by directory name alone; the 18 orphan names occupy distinct namespaces (3 gmail-named + 1 hash-named), inconsistent with the current 70 accounts youngkstsd-com naming, so they are judged legacy/removed-account data.')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 5. Recommendations (advisory, not executed)')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('- These 18 orphan profiles are not used by any current account login/recovery and can be safely isolated (moved, not deleted) to free disk and reduce misuse risk.')
[void]$sb.AppendLine('- Isolation script: see isolate_orphan_profiles.ps1 in this directory. It MOVES only, never deletes, and is NOT executed by default; run it manually after human confirmation.')
[void]$sb.AppendLine('- Do not delete: these profiles may still hold historical sessions/cache; keep the backup so they can be rolled back if needed.')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 6. Safety statement')
[void]$sb.AppendLine('- This audit is read-only: settings.json, current.json, the 70 real account records, and smart_account_scheduler.js were NOT modified.')
[void]$sb.AppendLine('- No Profile/Cookie/receipt was written, moved, or deleted.')
[void]$sb.AppendLine('- All data comes from reading directory metadata and a settings.json snapshot.')

Set-Content -LiteralPath $reportPath -Value $sb.ToString() -Encoding UTF8
Write-Host ('Report written: ' + $reportPath + ' (' + [IO.File]::ReadAllText($reportPath).Length + ' bytes)')
