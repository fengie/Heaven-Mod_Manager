$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('mhw-feature-lines-' + [Guid]::NewGuid().ToString('N'))
$reader = Join-Path $PSScriptRoot 'Get-FeatureLineCoverage.ps1'
try {
    foreach ($folder in @('src/A','src/B','reports')) { New-Item -ItemType Directory -Path (Join-Path $root $folder) -Force | Out-Null }
    foreach ($file in @('src/A/Engine.cs','src/B/Engine.cs','src/A/Layout.xaml')) {
        Set-Content -LiteralPath (Join-Path $root $file) -Value @('one','two','three','four') -Encoding UTF8
    }
    $matrix = Join-Path $root 'matrix.json'
    $features = @(
        @{id='alpha';risk='critical';productionPaths=@('src/A/Engine.cs','src/A/Layout.xaml')},
        @{id='beta';risk='important';productionPaths=@('src/A/Engine.cs','src/B/Engine.cs')}
    )
    ConvertTo-Json -InputObject @{schemaVersion=1;features=$features} -Depth 6 | Set-Content -LiteralPath $matrix -Encoding UTF8
    $a = Join-Path $root 'reports/unit.xml'
    $b = Join-Path $root 'reports/integration.xml'
    $escapedRoot = [Security.SecurityElement]::Escape($root)
    Set-Content -LiteralPath $a -Encoding UTF8 -Value @"
<coverage><sources><source>$escapedRoot</source></sources><packages><package><classes>
<class filename="src/A/Engine.cs"><lines><line number="1" hits="1"/><line number="2" hits="0"/></lines></class>
<class filename="src/A/Engine.cs"><lines><line number="1" hits="2"/></lines></class>
<class filename="src/B/Engine.cs"><lines><line number="1" hits="0"/></lines></class>
<class filename="Engine.cs"><lines><line number="1" hits="5"/></lines></class>
</classes></package></packages></coverage>
"@
    Set-Content -LiteralPath $b -Encoding UTF8 -Value @"
<coverage><sources><source>$escapedRoot/src/A</source></sources><packages><package><classes>
<class filename="Engine.cs"><lines><line number="2" hits="1"/><line number="3" hits="0"/></lines></class>
<class filename="/_/src/B/Engine.cs"><lines><line number="1" hits="1"/></lines></class>
<class filename="https://example.invalid/src/A/Engine.cs"><lines><line number="3" hits="99"/></lines></class>
</classes></package></packages></coverage>
"@
    $sha = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
    $result = & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($a,$b) -SourceSha $sha -Suite All
    if ($result.sourceSha -cne $sha -or $result.reportCount -ne 2 -or
        $result.mappedFiles -ne 2 -or $result.mappedLines -ne 4 -or $result.coveredMappedLines -ne 3 -or
        $result.unmappedClassCount -ne 2) {
        throw ('Incorrect union or provenance: ' + ($result | ConvertTo-Json -Depth 10 -Compress))
    }
    $alpha = @($result.features | Where-Object { $_.id -eq 'alpha' })[0]
    $beta = @($result.features | Where-Object { $_.id -eq 'beta' })[0]
    if ($alpha.lines -ne 3 -or $alpha.coveredLines -ne 2 -or $alpha.uninstrumentedPaths.Count -ne 1 -or
        $alpha.completePathMeasurement -or $beta.lines -ne 4 -or $beta.coveredLines -ne 3 -or
        !$beta.completePathMeasurement -or $result.sharedMappedPaths.Count -ne 1) {
        throw ('Feature mapping failed: ' + ($result | ConvertTo-Json -Depth 10 -Compress))
    }
    # A conflicting declared source root must not be resolved by basename.
    Set-Content -LiteralPath $b -Encoding UTF8 -Value @"
<coverage><sources><source>$escapedRoot/src/A</source><source>$escapedRoot/src/B</source></sources><packages><package><classes>
<class filename="Engine.cs"><lines><line number="1" hits="1"/></lines></class>
</classes></package></packages></coverage>
"@
    $ambiguous = & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($b) -SourceSha $sha -Suite Integration
    if ($ambiguous.ambiguousClassCount -ne 1 -or $ambiguous.mappedLines -ne 0 -or
        $null -ne $ambiguous.features[0].linePercent) {
        throw ('Ambiguous mapping was credited: ' + ($ambiguous | ConvertTo-Json -Depth 10 -Compress))
    }
    Set-Content -LiteralPath $b -Encoding UTF8 -Value '<coverage><packages><package><classes><class filename="src/A/Engine.cs"><lines><line number="0" hits="1"/></lines></class></classes></package></packages></coverage>'
    $rejected = $false
    try { & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($b) -SourceSha $sha -Suite Integration | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw 'Invalid line number was credited.' }

    $lastLine = '<coverage><packages><package><classes><class filename="src/A/Engine.cs"><lines><line number="4" hits="1"/></lines></class></classes></package></packages></coverage>'
    Set-Content -LiteralPath $b -Encoding UTF8 -Value $lastLine
    $boundary = & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($b) -SourceSha $sha -Suite Integration
    if ($boundary.mappedLines -ne 1 -or $boundary.coveredMappedLines -ne 1) {
        throw 'The last line of the exact source file was not credited.'
    }
    Set-Content -LiteralPath $b -Encoding UTF8 -Value $lastLine.Replace('number="4"', 'number="5"')
    $rejected = $false
    try { & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($b) -SourceSha $sha -Suite Integration | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw 'A line beyond the end of the exact source file was credited.' }

    $rejected = $false
    try { & $reader -RepositoryRoot $root -MatrixPath $matrix -ReportPaths @($a,$a) -SourceSha $sha -Suite All | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw 'Duplicate report identity was accepted.' }
    # Execute the ordinary GitHub feature summary against bounded data. Parse the
    # report sections without running the opt-in coverage collection.
    $measure = Join-Path $PSScriptRoot 'Measure-ProjectCoverage.ps1'
    $parseErrors = $null
    $reportAst = [System.Management.Automation.Language.Parser]::ParseFile($measure, [ref]$null, [ref]$parseErrors)
    if ($parseErrors.Count) { throw 'Coverage report script failed to parse.' }
    $formatter = $reportAst.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and
            $node.Name -eq 'Format-FeatureLinePercent'
    }, $true)
    if ($null -ne $formatter) { . ([scriptblock]::Create($formatter.Extent.Text)) }
    $summaryBlock = $reportAst.Find({
        param($node)
        $node -is [System.Management.Automation.Language.IfStatementAst] -and
            $node.Clauses[0].Item1.Extent.Text.Contains('$env:GITHUB_STEP_SUMMARY')
    }, $true)
    if ($null -eq $summaryBlock) { throw 'Production coverage summary was not found.' }

    $cases = @(
        @{ Id='nonzero'; Covered=1; Total=200001; Rounded=0; Missing=0; Expected='<0.001%' }
        @{ Id='noncertain'; Covered=200000; Total=200001; Rounded=100; Missing=0; Expected='>99.999%' }
        @{ Id='lower-bound'; Covered=1; Total=100000; Rounded=0; Missing=0; Expected='0.001%' }
        @{ Id='upper-bound'; Covered=99999; Total=100000; Rounded=100; Missing=0; Expected='99.999%' }
        @{ Id='rounded-zero'; Covered=1; Total=20001; Rounded=0; Missing=0; Expected='0.005%' }
        @{ Id='rounded-full'; Covered=20000; Total=20001; Rounded=100; Missing=0; Expected='99.995%' }
        @{ Id='true-zero'; Covered=0; Total=2; Rounded=0; Missing=0; Expected='0%' }
        @{ Id='true-full'; Covered=2; Total=2; Rounded=100; Missing=0; Expected='100%' }
        @{ Id='ordinary'; Covered=1; Total=2; Rounded=50; Missing=0; Expected='50%' }
        @{ Id='unmeasured'; Covered=0; Total=0; Rounded=$null; Missing=1; Expected='Not measured' }
    )
    $featureEvidence = $result
    $featureEvidence.features = @($cases | ForEach-Object {
        [pscustomobject]@{
            id=$_.Id; coveredLines=$_.Covered; lines=$_.Total; linePercent=$_.Rounded
            uninstrumentedPaths=@('src/A/Layout.xaml' | Select-Object -First $_.Missing)
        }
    })
    $beforeRender = ConvertTo-Json -InputObject $featureEvidence -Depth 10 -Compress
    $summary = @()
    $sourceSha = $sha
    $Suite = 'All'
    $oldSummary = $env:GITHUB_STEP_SUMMARY
    $summaryPath = Join-Path $root 'feature-summary.md'
    try {
        $env:GITHUB_STEP_SUMMARY = $summaryPath
        . ([scriptblock]::Create($summaryBlock.Extent.Text))
    }
    finally { $env:GITHUB_STEP_SUMMARY = $oldSummary }
    $rendered = Get-Content -LiteralPath $summaryPath
    foreach ($case in $cases) {
        $expected = "| $($case.Id) | $($case.Covered) | $($case.Total) | $($case.Expected) | $($case.Missing) |"
        if ($rendered -cnotcontains $expected) {
            throw "Coverage report omitted expected row: $expected"
        }
    }
    if ((ConvertTo-Json -InputObject $featureEvidence -Depth 10 -Compress) -cne $beforeRender) {
        throw 'Coverage report formatting changed the line-evidence data.'
    }
    Write-Host 'PASS: Feature coverage summary preserves exact endpoints, rounded interior values, counts and unmeasured evidence.'
    Write-Host 'PASS: Feature line evidence deduplicates source lines, separates missing paths and rejects ambiguous or invalid evidence.'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
