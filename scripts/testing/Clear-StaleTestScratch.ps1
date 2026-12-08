<#
.SYNOPSIS
Reclaims abandoned scratch from the Manager test producers.
.PARAMETER Preview
Reports the current eligibility and logical bytes of checked acceptance trees without deleting files.
#>
[CmdletBinding()]
param(
    [ValidateRange(1,720)]
    [int]$MinimumAgeHours=24,
    [switch]$IncludeStandaloneBuildScratch,
    [switch]$Preview
)

$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot 'AcceptanceScratch.ps1')
$markerName='.mhw-test-scratch.json'
$tempRoot=Get-MhwAcceptanceTempRoot
$patterns=@(
    @{ Root=$tempRoot; Pattern='MhwManagerSelfTest-*'; Owner='MhwManagerSelfTest'; StandaloneBuild=$false },
    @{ Root=$tempRoot; Pattern='mhw-updater-installed-e2e-*'; Owner='UpdaterInstalledClientE2ETests'; StandaloneBuild=$false }
    @{ Root=$tempRoot; Pattern='mhw-acceptance-*'; Owner='MhwAcceptanceScratch'; StandaloneBuild=$false }
)
$currentBoot = $null
$localMachine = $null
$buildIdentityRead = $false
$buildRootScanned = $false
if ($IncludeStandaloneBuildScratch -and [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
    $buildRoot = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path 'artifacts'
    if (Test-Path -LiteralPath $buildRoot) {
        $buildRoot = Get-MhwAcceptanceTempRoot -ScratchRoot $buildRoot
        $patterns += @{ Root=$buildRoot; Pattern='mhw-acceptance-*'; Owner='MhwAcceptanceScratch'; StandaloneBuild=$true }
        $buildRootScanned = $true
    }
}

$now=[DateTime]::UtcNow
$removed=0
$skipped=0
$failed=0
$eligible=0
$logicalBytes=[long]0
$unmeasured=0
$skippedReasons=[ordered]@{
    unmarked=0
    redirected=0
    unexpectedOwner=0
    recentOrActiveProducer=0
    unverifiedBuildHost=0
    unverifiedPriorBoot=0
    workerOwnershipUnclear=0
    invalidMarkerIdentity=0
}

function Convert-MarkerTime($Value) {
    if($Value -is [DateTime]) { return $Value.ToUniversalTime() }
    return [DateTimeOffset]::Parse([string]$Value, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
}

function Test-SameProcess($Marker) {
    $pidValue=0
    if(-not [int]::TryParse([string]$Marker.processId,[ref]$pidValue) -or $pidValue -le 0){ return $true }
    $process=Get-Process -Id $pidValue -ErrorAction SilentlyContinue
    if($null -eq $process){ return $false }
    try {
        $expected=Convert-MarkerTime $Marker.processStartUtc
        $actual=$process.StartTime.ToUniversalTime()
        return [Math]::Abs(($actual-$expected).TotalSeconds) -lt 2
    } catch {
        return $true
    } finally {
        $process.Dispose()
    }
}

function Remove-WithRetry([string]$Path) {
    $last=$null
    for($attempt=1;$attempt -le 8;$attempt++){
        if(-not (Test-Path -LiteralPath $Path)){ return }
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            return
        } catch {
            $last=$_.Exception
            if($attempt -lt 8){ Start-Sleep -Milliseconds (100*$attempt) }
        }
    }
    throw [IO.IOException]::new(('Failed to remove stale test scratch root after retries: '+$Path),$last)
}

foreach($spec in $patterns){
    $enumerationErrors=@()
    Get-ChildItem -LiteralPath $spec.Root -Directory -Filter $spec.Pattern -Force -ErrorAction SilentlyContinue -ErrorVariable enumerationErrors | ForEach-Object {
        $root=$_.FullName
        $markerPath=Join-Path $root $markerName
        if(($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){
            $script:skipped++
            $skippedReasons.redirected++
            return
        }
        if(-not (Test-Path -LiteralPath $markerPath -PathType Leaf)){
            $script:skipped++
            $skippedReasons.unmarked++
            return
        }

        try {
            if((Get-Item -LiteralPath $markerPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){
                $script:skipped++
                $skippedReasons.redirected++
                return
            }
            $marker=Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
            if($marker.schema -cne 'mhw-test-scratch/v1' -or $marker.owner -cne $spec.Owner){
                $script:skipped++
                $skippedReasons.unexpectedOwner++
                return
            }
            $created=Convert-MarkerTime $marker.createdUtc
            if(($now-$created).TotalHours -lt $MinimumAgeHours -or (Test-SameProcess $marker)){
                $script:skipped++
                $skippedReasons.recentOrActiveProducer++
                return
            }

            if($spec.Owner -ceq 'MhwAcceptanceScratch'){
                if ($spec.StandaloneBuild) {
                    # A later boot only rules out workers on the machine that created this build.
                    $machine = $marker.PSObject.Properties['standaloneBuildMachineId']
                    $boot = $marker.PSObject.Properties['standaloneBuildBootUtc']
                    if ($null -eq $machine -or $machine.Value -cnotmatch '^[0-9a-f]{64}$' -or $null -eq $boot) {
                        $script:skipped++
                        $skippedReasons.unverifiedBuildHost++
                        return
                    }
                    if (!$buildIdentityRead) {
                        $buildIdentityRead = $true
                        $currentBoot = Get-MhwWindowsBootTime
                        if ($null -ne $currentBoot) { $localMachine = Get-MhwStandaloneBuildMachineId $spec.Root }
                    }
                    if ($null -eq $currentBoot -or $machine.Value -cne $localMachine) {
                        $script:skipped++
                        $skippedReasons.unverifiedBuildHost++
                        return
                    }
                    $recordedBoot = Convert-MarkerTime $boot.Value
                    $producerStart = Convert-MarkerTime $marker.processStartUtc
                    if ($recordedBoot -gt $producerStart -or $producerStart -gt $created -or $created -ge $currentBoot) {
                        $script:skipped++
                        $skippedReasons.unverifiedPriorBoot++
                        return
                    }
                } else {
                    # A launcher PID cannot establish the liveness of detached workers.
                    $reclaim=$marker.PSObject.Properties['reclaimAfterProducerExit']
                    if($null -eq $reclaim -or $reclaim.Value -isnot [bool] -or !$reclaim.Value){
                        $script:skipped++
                        $skippedReasons.workerOwnershipUnclear++
                        return
                    }
                }
                if($marker.token -cnotmatch '^[a-f0-9]{32}$' -or $_.Name -cne ('mhw-acceptance-'+$marker.token) -or
                    [string]$marker.processId -notmatch '^[1-9][0-9]*$'){
                    $script:skipped++
                    $skippedReasons.invalidMarkerIdentity++
                    return
                }
                if ($Preview) {
                    $script:logicalBytes += Assert-MhwAcceptanceScratchTree $root -ScratchRoot $spec.Root -Measure
                } else {
                    Assert-MhwAcceptanceScratchTree $root -ScratchRoot $spec.Root
                }
            } elseif ($Preview) {
                # Legacy marker owners do not use the acceptance tree verifier.
                $script:unmeasured++
            }
            if ($Preview) {
                $script:eligible++
                return
            }
            Remove-WithRetry $root
            $script:removed++
            Write-Host ('Removed stale marked test scratch: '+$root)
        } catch {
            $script:failed++
            if (!$Preview) { Write-Warning ('Could not remove stale marked test scratch '+$root+': '+$_.Exception.Message) }
        }
    }
    if ($Preview) { $script:failed += $enumerationErrors.Count }
}

if ($Preview) {
    [pscustomobject]@{
        mode='Preview'
        deleted=0
        eligible=$eligible
        eligibleLogicalBytes=$logicalBytes
        eligibleUnmeasured=$unmeasured
        skipped=$skipped
        skippedReasons=[pscustomobject]$skippedReasons
        inspectionFailures=$failed
        standaloneBuildRootScanned=$buildRootScanned
    }
    return
}

Write-Host ("Test scratch maintenance: removed={0} skipped={1} failed={2}" -f $removed,$skipped,$failed)
