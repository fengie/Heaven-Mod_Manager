[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InventoryPath,
    [Parameter(Mandatory)][string]$Parts,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$SourceSha
)
$ErrorActionPreference = 'Stop'
if ($SourceSha -cnotmatch '^[0-9a-f]{40}$') { throw 'Invalid candidate identity.' }
$inventory = ConvertFrom-Json -InputObject (Get-Content -LiteralPath $InventoryPath -Raw -Encoding UTF8)
$expectedIds = @($inventory | ForEach-Object { $_.id } | Sort-Object)
New-Item -ItemType Directory -Path $Destination | Out-Null
$exeHash = $null
if (@(Get-ChildItem -LiteralPath $Parts -Directory).Count -ne 9) { throw 'Incomplete WPF job set.' }
foreach ($index in 0..8) {
    $part = Join-Path $Parts "wpf-part-$index"
    $result = Get-Content -LiteralPath (Join-Path $part 'result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $cases = if ($index -eq 0) { 14 } else { 2 }
    if ($result.sourceSha -cne $SourceSha -or $result.index -ne $index -or
        $result.succeeded -ne $cases -or $result.exeSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        ($exeHash -and $exeHash -cne $result.exeSha256)) { throw "Mismatched WPF part $index." }
    $exeHash = $result.exeSha256
    foreach ($file in Get-ChildItem -LiteralPath $part -File) {
        if ($file.Name -match '^(game|repair)-.*\.json$') {
            if ($index -eq 0) { throw 'Unexpected profile in general cases.' }
            # Never let a duplicate overwrite the first result.
            [IO.File]::Copy($file.FullName, (Join-Path $Destination $file.Name), $false)
        }
    }
}
$receiptSummary = & "$PSScriptRoot/Get-InstalledWpfReceiptSummary.ps1" -InventoryPath $InventoryPath -EvidenceDirectory $Destination
$receiptSummary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Destination 'matrix-summary.json') -Encoding UTF8
if (!$receiptSummary.complete) { throw 'Installed matrix contains incomplete or invalid receipts.' }
# Two profile methods run in eight pieces. Count each once after the full inventory passes.
[ordered]@{
    schemaVersion = 1
    sourceSha = $SourceSha
    hostedDisposable = $true
    exeSha256 = $exeHash
    verifiedGameProfiles = $expectedIds
    succeeded = 16
    failed = 0
    skipped = 0
}
