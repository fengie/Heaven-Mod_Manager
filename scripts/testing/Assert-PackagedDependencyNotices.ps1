[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-f]{40}$')]
    [string]$ExpectedSourceSha,
    [Parameter(Mandatory)]
    [string]$ResultsDirectory
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$inputs = @('Directory.Packages.props', 'THIRD_PARTY_NOTICES.md')
function Assert-CandidateSource {
    $actual = (& git -C $repo rev-parse HEAD) -join ''
    if ($LASTEXITCODE -ne 0 -or $actual -cne $ExpectedSourceSha) { throw 'DEPENDENCY_NOTICE_SOURCE_MISMATCH' }
    & git -C $repo diff --quiet HEAD -- @inputs
    if ($LASTEXITCODE -ne 0) { throw 'DEPENDENCY_NOTICE_INPUTS_CHANGED' }
}

Assert-CandidateSource
$runner = Join-Path $repo 'tests\MhwModManager.IntegrationTests\bin\Release\net10.0-windows10.0.19041.0\MhwModManager.IntegrationTests.exe'
if (-not (Test-Path -LiteralPath $runner -PathType Leaf)) { throw 'DEPENDENCY_NOTICE_RUNNER_MISSING' }
$results = (Resolve-Path -LiteralPath $ResultsDirectory).Path
$filename = 'dependency-notice-' + [guid]::NewGuid().ToString('N') + '.json'
$receipt = Join-Path $results $filename
if (Test-Path -LiteralPath $receipt) { throw 'DEPENDENCY_NOTICE_RECEIPT_ALREADY_EXISTS' }
$method = 'MhwModManager.IntegrationTests.ComplianceSurfaceTests.ThirdPartyNoticeTracksEveryCentralPackageVersion'
# The integration assertion resolves the working directory before the test binary's directory.
Push-Location -LiteralPath $repo
try {
    & $runner --filter-method $method --minimum-expected-tests 1 --progress off `
        --report-xunit-ctrf --report-xunit-ctrf-filename $filename --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw 'DEPENDENCY_NOTICE_TEST_FAILED' }

    $report = Get-Content -LiteralPath $receipt -Raw -Encoding UTF8 | ConvertFrom-Json
    $summary = $report.results.summary
    $rows = @($report.results.tests)
    if ($report.reportFormat -isnot [string] -or $report.reportFormat -cne 'CTRF' -or $rows.Count -ne 1 -or
        $rows[0].name -isnot [string] -or $rows[0].name -cne $method -or
        $rows[0].status -isnot [string] -or $rows[0].status -cne 'passed') {
        throw 'DEPENDENCY_NOTICE_RECEIPT_UNVERIFIED'
    }
    foreach ($name in @('tests', 'passed', 'failed', 'pending', 'skipped', 'other')) {
        $count = $summary.$name
        $expected = if ($name -in @('tests', 'passed')) { 1 } else { 0 }
        if (($count -isnot [int] -and $count -isnot [long]) -or $count -ne $expected) {
            throw 'DEPENDENCY_NOTICE_RECEIPT_UNVERIFIED'
        }
    }
    Assert-CandidateSource
    Write-Output "DEPENDENCY_NOTICE_VERIFIED source=$ExpectedSourceSha test=$method"
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $receipt -PathType Leaf) { Remove-Item -LiteralPath $receipt }
}
