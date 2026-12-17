$ErrorActionPreference = 'Stop'
$summaryScript = Join-Path $PSScriptRoot 'Get-InstalledWpfReceiptSummary.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ('mhw-wpf-receipts-test-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $root | Out-Null
    $inventory = Join-Path $root 'inventory.json'
    $receipts = Join-Path $root 'receipts'
    New-Item -ItemType Directory -Path $receipts | Out-Null
    ConvertTo-Json -InputObject @(@{id='alpha'}, @{id='beta'}) -Depth 4 | Set-Content -LiteralPath $inventory -Encoding UTF8
    function Write-FixtureReceipt([string]$Scenario,[string]$Id,[string]$ErrorText) {
        $message = if ($ErrorText) { $ErrorText } else { $null }
        @{Id=$Id; passed=@('startup','deployment'); error=$message} |
            ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $receipts "$Scenario-$Id.json") -Encoding UTF8
    }

    Write-FixtureReceipt 'game' 'alpha' ''
    Write-FixtureReceipt 'game' 'beta' 'focus timeout'
    Write-FixtureReceipt 'repair' 'alpha' ''
    $partial = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if ($partial.complete -or $partial.expectedCount -ne 4 -or $partial.passedCount -ne 2 -or
        $partial.failedCount -ne 1 -or $partial.notRunCount -ne 1 -or $partial.invalidCount -ne 0) {
        throw ('Partial matrix counts do not preserve failure versus missing evidence. Actual: ' + ($partial | ConvertTo-Json -Depth 6 -Compress))
    }
    $failed = @($partial.profiles | Where-Object { $_.scenario -eq 'game' -and $_.profileId -eq 'beta' })
    if ($failed.Count -ne 1 -or $failed[0].lastSuccess -ne 'deployment' -or $failed[0].error -ne 'focus timeout') {
        throw 'Failure diagnostics lost the precise profile and last successful operation.'
    }

    Write-FixtureReceipt 'game' 'beta' ''
    Write-FixtureReceipt 'repair' 'beta' ''
    $complete = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if (!$complete.complete -or $complete.passedCount -ne 4) { throw ('Complete, exact fixture evidence was not recognized. Actual: ' + ($complete | ConvertTo-Json -Depth 6 -Compress)) }

    # File names cannot stand in for missing or mismatched receipt identities.
    @{Id='alpha'; passed=@('startup'); error=$null} | ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath (Join-Path $receipts 'game-beta.json') -Encoding UTF8
    $wrong = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if ($wrong.complete -or $wrong.invalidCount -ne 1 -or $wrong.passedCount -ne 3) {
        throw ('Mismatched receipt identity was credited. Actual: ' + ($wrong | ConvertTo-Json -Depth 6 -Compress))
    }
    Write-FixtureReceipt 'game' 'beta' ''
    @{Id='beta'; passed=@('startup')} | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $receipts 'repair-beta.json') -Encoding UTF8
    $missingOutcome = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if ($missingOutcome.complete -or $missingOutcome.invalidCount -ne 1) { throw ('Missing explicit outcome was credited. Actual: ' + ($missingOutcome | ConvertTo-Json -Depth 6 -Compress)) }
    Write-FixtureReceipt 'repair' 'beta' ''
    '{broken json' | Set-Content -LiteralPath (Join-Path $receipts 'game-beta.json') -Encoding UTF8
    $malformed = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if ($malformed.complete -or $malformed.invalidCount -ne 1) { throw ('Malformed receipt was credited. Actual: ' + ($malformed | ConvertTo-Json -Depth 6 -Compress)) }
    Write-FixtureReceipt 'game' 'beta' ''
    Write-FixtureReceipt 'repair' 'unexpected' ''
    $unexpected = & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts
    if ($unexpected.complete -or $unexpected.unexpectedCount -ne 1 -or $unexpected.passedCount -ne 4) {
        throw ('Unexpected profile evidence was silently accepted. Actual: ' + ($unexpected | ConvertTo-Json -Depth 6 -Compress))
    }
    ConvertTo-Json -InputObject @(@{id='alpha'}, @{id='alpha'}) -Depth 4 | Set-Content -LiteralPath $inventory -Encoding UTF8
    $rejected = $false
    try { & $summaryScript -InventoryPath $inventory -EvidenceDirectory $receipts | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw 'Duplicate registry identity was accepted.' }

    $join = Join-Path $PSScriptRoot 'Join-InstalledWpfProfiles.ps1'
    $parts = New-Item -ItemType Directory -Path (Join-Path $root 'parts')
    $source = 'a' * 40
    $ids = @('alpha','beta','gamma','delta','epsilon','zeta','eta','theta')
    ConvertTo-Json -InputObject @(foreach ($id in $ids) { @{id=$id} }) | Set-Content $inventory -Encoding UTF8
    foreach ($i in 0..8) {
        $receipts = (New-Item -ItemType Directory -Path (Join-Path $parts.FullName "wpf-part-$i")).FullName
        $count = if ($i -eq 0) { 14 } else { 2 }
        @{ index=$i; succeeded=$count; sourceSha=$source; exeSha256=('b'*64) } |
            ConvertTo-Json | Set-Content (Join-Path $receipts 'result.json') -Encoding UTF8
        if ($i) {
            Write-FixtureReceipt 'game' $ids[$i-1] ''
            Write-FixtureReceipt 'repair' $ids[$i-1] ''
        }
    }
    function Join-Fixture {
        & $join -InventoryPath $inventory -Parts $parts.FullName -SourceSha $source -Destination (Join-Path $root ([guid]::NewGuid().ToString('N')))
    }
    function Assert-Rejected {
        try { Join-Fixture | Out-Null } catch { return }
        throw 'Accepted incomplete or inconsistent desktop evidence.'
    }
    $proof = Join-Fixture
    if ($proof.succeeded -ne 16 -or $proof.verifiedGameProfiles.Count -ne 8) { throw 'Incomplete full proof.' }
    Write-FixtureReceipt 'game' 'alpha' ''
    Assert-Rejected
    Remove-Item -LiteralPath (Join-Path $receipts 'game-alpha.json')
    Remove-Item -LiteralPath (Join-Path $receipts 'repair-theta.json')
    Assert-Rejected
    Write-FixtureReceipt 'repair' 'theta' ''
    $meta = Join-Path $receipts 'result.json'
    foreach ($wrong in @(@{index=3},@{succeeded=1},@{sourceSha=('f'*40)},@{exeSha256=('f'*64)})) {
        $record = @{index=8; succeeded=2; sourceSha=$source; exeSha256=('b'*64)}
        foreach ($key in $wrong.Keys) { $record[$key] = $wrong[$key] }
        $record | ConvertTo-Json | Set-Content $meta -Encoding UTF8
        Assert-Rejected
    }
    Write-Host 'PASS: Installed WPF matrix diagnostics distinguish passed, failed, invalid, not-run and unexpected receipts.'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
