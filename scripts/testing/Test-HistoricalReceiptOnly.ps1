param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$BaseSha,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$HeadSha,
    [string]$Root = (Join-Path $PSScriptRoot '..\..')
)
$ErrorActionPreference = 'Stop'

$actualHead = & git --no-replace-objects -C $Root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actualHead -cne $HeadSha) {
    throw 'The checked-out head does not match the pull request.'
}
$versionText = & git --no-replace-objects -C $Root show "${HeadSha}:VERSION.txt"
$versionPattern = '[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}'
if ($LASTEXITCODE -ne 0 -or $versionText -isnot [string] -or $versionText -notmatch "^$versionPattern$") {
    return $false
}
$currentVersion = [version]$versionText
$changes = @(& git --no-replace-objects -C $Root diff --raw --no-abbrev --no-renames "${BaseSha}...${HeadSha}" --)
if ($LASTEXITCODE -ne 0 -or $changes.Count -eq 0) {
    return $false
}

$receipt = "^:000000 100644 0{40} [a-f0-9]{40} A\t_AGENT_CONTEXT/EVIDENCE/(?:v(?<windows>$versionPattern)-heaven-windows-closure|updater-installed-client-e2e-v(?<updater>$versionPattern))\.log$"
foreach ($line in $changes) {
    $match = [regex]::Match($line, $receipt, [Text.RegularExpressions.RegexOptions]::CultureInvariant)
    if (!$match.Success) {
        return $false
    }
    $receiptVersion = $match.Groups['windows'].Value + $match.Groups['updater'].Value
    if ([version]$receiptVersion -ge $currentVersion) {
        return $false
    }
}
return $true
