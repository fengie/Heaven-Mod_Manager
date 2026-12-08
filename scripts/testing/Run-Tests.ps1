[CmdletBinding()]
param(
    [switch]$KeepBuildOutputs,
    [ValidateSet('All','Core','Integration','Automation')][string]$Suite = 'All',
    [ValidateNotNullOrEmpty()][string]$FilterClass
)

$ErrorActionPreference='Stop'
$isWindowsHost = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
if ($FilterClass -and $Suite -eq 'All') {
    throw 'Select Core, Integration or Automation when filtering tests by class.'
}
if ($Suite -eq 'Integration' -and !$isWindowsHost) {
    throw 'Integration tests require Windows.'
}

$projects = [ordered]@{}
if ($Suite -in 'All','Core') {
    $projects.Core = 'tests/MhwModManager.Tests/MhwModManager.Tests.csproj'
}
if ($Suite -in 'All','Integration' -and $isWindowsHost) {
    $projects.Integration = 'tests/MhwModManager.IntegrationTests/MhwModManager.IntegrationTests.csproj'
}
if ($Suite -eq 'Automation') {
    $projects.Automation = 'tests/MhwModManager.AutomationTests/MhwModManager.AutomationTests.csproj'
}
$filterArguments = @()
if ($FilterClass) {
    $filterArguments = @('--filter-class', $FilterClass, '--minimum-expected-tests', '1')
}
$Root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
& (Join-Path $PSScriptRoot 'Clear-StaleTestScratch.ps1') -MinimumAgeHours 24 -IncludeStandaloneBuildScratch:(!$KeepBuildOutputs)
. (Join-Path $PSScriptRoot 'AcceptanceScratch.ps1')
. (Join-Path $PSScriptRoot '..\diagnostics\Master-Debug.ps1')
Start-MhwMasterDebugSession -Root $Root -Area 'RUN-TESTS' -Title 'Standalone test run'
Push-Location $Root
$ok=$false
$scratch=$null
$buildArguments=@()
try{
    if (!$KeepBuildOutputs) {
        # Some tests locate fixture sources by walking up from their assembly.
        $scratchRoot = Join-Path $Root 'artifacts'
        if (!(Test-Path -LiteralPath $scratchRoot)) {
            New-Item -ItemType Directory -Path $scratchRoot -Force | Out-Null
        }
        $scratch = New-MhwAcceptanceScratch -ScratchRoot $scratchRoot -StandaloneBuild
        $buildArguments = @('--artifacts-path', $scratch.Path)
    }
    foreach ($project in $projects.GetEnumerator()) {
        $name = $project.Key
        Write-MhwMasterDebug -Root $Root -Area 'RUN-TESTS' -Message "Starting $name tests."
        dotnet test --project $project.Value -c Release @filterArguments @buildArguments 2>&1 |
            ForEach-Object {
                $line = $_.ToString()
                Write-Host $line
                Write-MhwMasterDebug -Root $Root -Area 'DOTNET' -Message "[$name tests] $line"
            }
        if ($LASTEXITCODE) { throw "$name tests failed with exit code $LASTEXITCODE" }
    }
    $ok=$true
}catch{
    Write-MhwMasterDebug -Root $Root -Area 'RUN-TESTS-FATAL' -Message $_.Exception.ToString()
    throw
}finally{
    try {
        if ($null -ne $scratch) { Remove-MhwAcceptanceScratch $scratch -ScratchRoot $scratchRoot }
    } catch {
        if ($ok) {
            $ok = $false
            throw
        }
        Write-Warning ('Standalone test build cleanup failed: ' + $_.Exception.Message)
    } finally {
        Pop-Location
        Stop-MhwMasterDebugSession -Root $Root -Area 'RUN-TESTS' -Summary ($(if($ok){'PASS'}else{'FAIL'}))
    }
}
