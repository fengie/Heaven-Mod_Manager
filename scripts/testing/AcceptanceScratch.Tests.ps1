$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-That([bool]$Value, [string]$Message) {
    if (!$Value) { throw $Message }
}

$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
if ($parent -ne [IO.Path]::GetPathRoot($parent)) { $parent = $parent.TrimEnd('\', '/') }
$testRoot = Join-Path $parent ('mhw-scratch-contract-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
try {
    $env:TEMP = $testRoot
    $env:TMP = $testRoot
    . (Join-Path $PSScriptRoot 'AcceptanceScratch.ps1')

    $volumeRoot = [IO.Path]::GetPathRoot($testRoot)
    $env:TEMP = $volumeRoot
    $env:TMP = $volumeRoot
    Assert-That ((Get-MhwAcceptanceTempRoot) -ceq $volumeRoot) 'Temp volume root lost its separator.'
    $env:TEMP = $testRoot
    $env:TMP = $testRoot

    $scratch = New-MhwAcceptanceScratch
    $package = Join-Path $scratch.Path 'package'
    New-Item -ItemType Directory -Path $package | Out-Null
    [IO.File]::WriteAllText((Join-Path $package 'file'), 'generated fixture')
    Assert-That ((Split-Path -Parent $scratch.Path) -eq $testRoot) 'Scratch escaped the selected temp root.'
    try {
        Remove-MhwAcceptanceScratch @{ Path = $scratch.Path; Token = 'invalid' }
        throw 'Wrong token was accepted.'
    } catch {
        if ($_.Exception.Message -notmatch 'marker identity mismatch') { throw }
    }
    Assert-That (Test-Path -LiteralPath $package) 'Wrong token removed scratch.'
    Remove-MhwAcceptanceScratch $scratch
    Assert-That (!(Test-Path -LiteralPath $scratch.Path)) 'Normal cleanup left the package behind.'
    Remove-MhwAcceptanceScratch $scratch

    $buildRoot = Join-Path $testRoot 'artifacts'
    New-Item -ItemType Directory -Path $buildRoot | Out-Null
    $retained = Join-Path $buildRoot 'ordinary-build.dll'
    [IO.File]::WriteAllText($retained, 'existing output')
    $build = New-MhwAcceptanceScratch -ScratchRoot $buildRoot
    [IO.File]::WriteAllText((Join-Path $build.Path 'test-build.dll'), 'disposable build output')
    try {
        Remove-MhwAcceptanceScratch $build
        throw 'Default cleanup accepted scratch under a different root.'
    } catch {
        if ($_.Exception.Message -notmatch 'Unexpected acceptance scratch path') { throw }
    }
    Remove-MhwAcceptanceScratch $build -ScratchRoot $buildRoot
    Assert-That (!(Test-Path -LiteralPath $build.Path)) 'Build cleanup left disposable output behind.'
    Assert-That (Test-Path -LiteralPath $retained) 'Build cleanup removed ordinary output.'

    # Exercise the standalone entry point without building a second product tree.
    $runnerRoot = Join-Path $testRoot 'runner-fixture'
    $runnerTesting = Join-Path $runnerRoot 'scripts/testing'
    $runnerDiagnostics = Join-Path $runnerRoot 'scripts/diagnostics'
    New-Item -ItemType Directory -Path $runnerTesting, $runnerDiagnostics -Force | Out-Null
    foreach ($file in 'Run-Tests.ps1', 'AcceptanceScratch.ps1', 'Clear-StaleTestScratch.ps1') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $runnerTesting
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../diagnostics/Master-Debug.ps1') -Destination $runnerDiagnostics

    & {
        $calls = [Collections.Generic.List[object]]::new()
        $previousExitCode = Get-Variable LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue
        $initialExitCode = if ($previousExitCode) { $previousExitCode.Value }
        function dotnet {
            $calls.Add(@($args))
            $artifactFlag = [array]::IndexOf($args, '--artifacts-path')
            Assert-That ($artifactFlag -ge 0) 'Focused test failed to use disposable outputs.'
            $selectedScratch = $args[$artifactFlag + 1]
            Assert-That (Test-Path -LiteralPath (Join-Path $selectedScratch '.mhw-test-scratch.json')) 'Focused build scratch was not marked.'
            [IO.File]::WriteAllText((Join-Path $selectedScratch 'generated.dll'), 'owned test output')
            $global:LASTEXITCODE = if ($args -contains 'Missing.Class') { 8 } else { 0 }
        }
        try {
            $runner = Join-Path $runnerTesting 'Run-Tests.ps1'
            & $runner -Suite Core -FilterClass 'Fixture.Core.Tests'
            Assert-That ($calls.Count -eq 1) 'Focused Core selected more than one project.'
            $arguments = $calls[0]
            Assert-That (($arguments[2] -eq 'tests/MhwModManager.Tests/MhwModManager.Tests.csproj') -and
                ($arguments[6] -eq 'Fixture.Core.Tests') -and
                (($arguments[7..8] -join ' ') -eq '--minimum-expected-tests 1')) 'Focused Core did not forward the expected filter.'
            & $runner -Suite Automation -FilterClass 'Fixture.Automation.Tests'
            Assert-That ($calls.Count -eq 2) 'Focused Automation selected more than one project.'
            $arguments = $calls[1]
            Assert-That (($arguments[2] -eq 'tests/MhwModManager.AutomationTests/MhwModManager.AutomationTests.csproj') -and
                ($arguments[6] -eq 'Fixture.Automation.Tests') -and
                (($arguments[7..8] -join ' ') -eq '--minimum-expected-tests 1')) 'Focused Automation did not forward the expected filter.'
            try {
                & $runner -Suite Automation -FilterClass 'Missing.Class'
                throw 'Focused runner accepted an unmatched class.'
            } catch {
                if ($_.Exception.Message -ne 'Automation tests failed with exit code 8') { throw }
            }
            foreach ($arguments in $calls) {
                $path = $arguments[[array]::IndexOf($arguments, '--artifacts-path') + 1]
                Assert-That (!(Test-Path -LiteralPath $path)) 'Focused runner retained disposable output.'
            }
        } finally {
            if ($previousExitCode) { $global:LASTEXITCODE = $initialExitCode }
            else { Remove-Variable LASTEXITCODE -Scope Global -ErrorAction SilentlyContinue }
        }
    }

    if ($env:OS -eq 'Windows_NT') {
        $bootTime = [DateTime]::UtcNow.AddHours(-72)
        $hardwareUuid = 'b640078b-c2f2-41ad-907d-16d6b954b13c'
        function Get-ItemPropertyValue {
            [CmdletBinding()]
            param($LiteralPath, $Name)
            Assert-That ($LiteralPath -eq 'HKLM:\SOFTWARE\Microsoft\Cryptography' -and $Name -eq 'MachineGuid') 'Unexpected installation ID lookup.'
            'fee909bf-26ea-45e1-a7f1-094a124b7af2'
        }
        $identityQueries = [Collections.Generic.List[string]]::new()
        function Get-CimInstance {
            [CmdletBinding()]
            param($ClassName, $Property)
            $identityQueries.Add($ClassName)
            if ($ClassName -eq 'Win32_ComputerSystemProduct' -and $Property -eq 'UUID') {
                return [pscustomobject]@{ UUID = $hardwareUuid }
            }
            Assert-That ($ClassName -eq 'Win32_OperatingSystem' -and $Property -eq 'LastBootUpTime') 'Unexpected boot lookup.'
            [pscustomobject]@{ LastBootUpTime = $bootTime }
        }
        $fixtureRepo = Join-Path $testRoot 'build-repo'
        $fixtureScripts = Join-Path $fixtureRepo 'scripts\testing'
        $fixtureArtifacts = Join-Path $fixtureRepo 'artifacts'
        New-Item -ItemType Directory -Force -Path $fixtureScripts, $fixtureArtifacts | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Clear-StaleTestScratch.ps1'), (Join-Path $PSScriptRoot 'AcceptanceScratch.ps1') -Destination $fixtureScripts
        $beforeEmptyPreview = $identityQueries.Count
        $emptyPreview = & (Join-Path $fixtureScripts 'Clear-StaleTestScratch.ps1') -IncludeStandaloneBuildScratch -Preview
        Assert-That ($emptyPreview.standaloneBuildRootScanned -and $emptyPreview.eligible -eq 0) 'Empty build root was not inspected.'
        Assert-That ($identityQueries.Count -eq $beforeEmptyPreview) 'Empty build root queried boot or hardware identity.'
        $prior = New-MhwAcceptanceScratch -ScratchRoot $fixtureArtifacts -StandaloneBuild
        $live = New-MhwAcceptanceScratch -ScratchRoot $fixtureArtifacts -StandaloneBuild
        $legacy = New-MhwAcceptanceScratch -ScratchRoot $fixtureArtifacts -StandaloneBuild
        $originalUuid = $hardwareUuid
        $hardwareUuid = 'dd637ec0-3e4f-4677-ba68-7f4a49ab8523'
        $foreignBuild = New-MhwAcceptanceScratch -ScratchRoot $fixtureArtifacts -StandaloneBuild
        $hardwareUuid = $originalUuid
        Assert-That (!(Get-MhwStandaloneBuildMachineId '\\example.invalid\share\artifacts')) 'Network scratch obtained local machine proof.'
        $existing = Join-Path $fixtureArtifacts 'existing-output.dll'
        [IO.File]::WriteAllText($existing, 'ordinary build')
        $unmarkedBuild = Join-Path $fixtureArtifacts ('mhw-acceptance-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $unmarkedBuild | Out-Null
        foreach ($entry in @($prior, $live, $foreignBuild, $legacy)) {
            $markerPath = Join-Path $entry.Path '.mhw-test-scratch.json'
            $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
            $recordedBoot = if ($entry.Path -eq $live.Path) { $bootTime } else { $bootTime.AddDays(-3) }
            $marker.standaloneBuildBootUtc = $recordedBoot.ToString('o')
            $marker.processStartUtc = $recordedBoot.AddHours(1).ToString('o')
            $marker.createdUtc = $recordedBoot.AddHours(2).ToString('o')
            # The old stamp would describe both machines identically.
            $marker | Add-Member -NotePropertyName standaloneBuildHost -NotePropertyValue ([Environment]::MachineName)
            if ($entry.Path -eq $legacy.Path) { $marker.PSObject.Properties.Remove('standaloneBuildMachineId') }
            $marker | ConvertTo-Json | Set-Content -LiteralPath $markerPath -Encoding UTF8
        }
        $heartbeat = Join-Path $live.Path 'worker-ready'
        $worker = Start-Job -ArgumentList $heartbeat -ScriptBlock {
            param($ReadyPath)
            [IO.File]::WriteAllText($ReadyPath, 'live')
            Start-Sleep -Seconds 30
        }
        try {
            $deadline = [DateTime]::UtcNow.AddSeconds(15)
            while (!(Test-Path -LiteralPath $heartbeat) -and [DateTime]::UtcNow -lt $deadline) {
                Start-Sleep -Milliseconds 100
            }
            Assert-That ((Test-Path -LiteralPath $heartbeat) -and $worker.State -eq 'Running') 'Build worker fixture did not start.'
            $collector = Join-Path $fixtureScripts 'Clear-StaleTestScratch.ps1'
            & $collector -MinimumAgeHours 24
            Assert-That (Test-Path -LiteralPath $prior.Path) 'Default collection crossed into the standalone build root.'
            $hardwareUuid = [Guid]::Empty.ToString()
            & $collector -MinimumAgeHours 24 -IncludeStandaloneBuildScratch
            Assert-That (Test-Path -LiteralPath $prior.Path) 'Missing machine identity allowed deletion.'
            $hardwareUuid = $originalUuid
            & $collector -MinimumAgeHours 24 -IncludeStandaloneBuildScratch
            Assert-That (!(Test-Path -LiteralPath $prior.Path)) 'Abandoned prior-boot build was retained.'
            foreach ($path in @($heartbeat, $foreignBuild.Path, $legacy.Path, $existing, $unmarkedBuild)) {
                Assert-That (Test-Path -LiteralPath $path) 'Live, same-name foreign, legacy, ordinary or unmarked build output was removed.'
            }
        } finally {
            Stop-Job -Job $worker
            Remove-Job -Job $worker
        }
    }

    $stale = New-MhwAcceptanceScratch -ReclaimAfterProducerExit
    $active = New-MhwAcceptanceScratch -ReclaimAfterProducerExit
    $foreign = New-MhwAcceptanceScratch -ReclaimAfterProducerExit
    $workerScope = New-MhwAcceptanceScratch
    $unmarked = Join-Path $testRoot ('mhw-acceptance-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $unmarked | Out-Null
    foreach ($item in @($stale, $active, $foreign, $workerScope)) {
        $markerPath = Join-Path $item.Path '.mhw-test-scratch.json'
        $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
        $marker.createdUtc = [DateTime]::UtcNow.AddHours(-48).ToString('o')
        if ($item.Path -ne $active.Path) { $marker.processStartUtc = [DateTime]::UtcNow.AddHours(-48).ToString('o') }
        if ($item.Path -eq $foreign.Path) { $marker.owner = 'OtherProducer' }
        $marker | ConvertTo-Json | Set-Content -LiteralPath $markerPath -Encoding UTF8
    }
    $linked = New-MhwAcceptanceScratch -ReclaimAfterProducerExit
    $markerPath = Join-Path $linked.Path '.mhw-test-scratch.json'
    $marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
    $marker.createdUtc = [DateTime]::UtcNow.AddHours(-48).ToString('o')
    $marker.processStartUtc = $marker.createdUtc
    $marker | ConvertTo-Json | Set-Content -LiteralPath $markerPath -Encoding UTF8
    $junction = Join-Path $linked.Path 'foreign'
    if ($env:OS -eq 'Windows_NT') { New-Item -ItemType Junction -Path $junction -Target $unmarked | Out-Null }
    else { New-Item -ItemType SymbolicLink -Path $junction -Target $unmarked | Out-Null }
    try {
        $stalePayload = Join-Path $stale.Path 'preview-fixture.dll'
        [IO.File]::WriteAllText($stalePayload, 'disposable fixture bytes')
        $staleBytes = (Get-Item -LiteralPath $stalePayload).Length +
            (Get-Item -LiteralPath (Join-Path $stale.Path '.mhw-test-scratch.json')).Length
        $preview = & (Join-Path $PSScriptRoot 'Clear-StaleTestScratch.ps1') -MinimumAgeHours 24 -Preview
        Assert-That ($preview.deleted -eq 0 -and $preview.eligible -eq 1 -and $preview.eligibleLogicalBytes -eq $staleBytes) 'Preview did not account for the eligible tree.'
        Assert-That ($preview.inspectionFailures -eq 1 -and $preview.skippedReasons.unmarked -eq 1 -and
            $preview.skippedReasons.unexpectedOwner -eq 1 -and $preview.skippedReasons.recentOrActiveProducer -eq 1 -and
            $preview.skippedReasons.workerOwnershipUnclear -eq 1) 'Preview did not distinguish the protected cases.'
        Assert-That (Test-Path -LiteralPath $stalePayload) 'Preview removed eligible scratch.'
        & (Join-Path $PSScriptRoot 'Clear-StaleTestScratch.ps1') -MinimumAgeHours 24
        Assert-That (!(Test-Path -LiteralPath $stale.Path)) 'Stale owned scratch was retained.'
        foreach($path in @($active.Path, $unmarked, $foreign.Path, $linked.Path, $workerScope.Path)) {
            Assert-That (Test-Path -LiteralPath $path) 'Active, foreign, unmarked, linked or potentially worker-owned scratch was removed.'
        }
    } finally {
        (Get-Item -LiteralPath $junction -Force).Delete()
    }
    Write-Host 'PASS: acceptance scratch ownership, cleanup, stale recovery and reparse containment.'
} finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    if ([IO.Path]::GetDirectoryName($testRoot) -eq $parent -and (Test-Path -LiteralPath $testRoot)) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
