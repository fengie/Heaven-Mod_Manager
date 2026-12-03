param([string]$Root = (Join-Path $PSScriptRoot '..\..'))

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd([char[]]@('\', '/'))
$fixture = Join-Path $temp ('mhw-restore-lock-test-' + [Guid]::NewGuid().ToString('N'))
$fixture = (New-Item -ItemType Directory -Path $fixture).FullName

function Invoke-FixtureRestore([string]$Project, [string[]]$Additional = @()) {
    # The negative cases intentionally run a failing native command.
    $ErrorActionPreference = 'Continue'
    $output = & dotnet restore $Project --force --disable-parallel --verbosity quiet @Additional 2>&1
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = ($output -join [Environment]::NewLine) }
}

function Assert-FixtureRestore($Result, [string]$Description, [string]$FailureEvidence = '') {
    if ($FailureEvidence) {
        if ($Result.ExitCode -ne 0 -and $Result.Output.Contains($FailureEvidence)) { return }
    }
    elseif ($Result.ExitCode -eq 0) { return }
    throw "$Description failed (exit $($Result.ExitCode)). $($Result.Output)"
}

Push-Location $fixture
try {
    foreach ($path in @('global.json', 'Directory.Build.props', 'Directory.Build.targets')) {
        Copy-Item -LiteralPath (Join-Path $Root $path) -Destination $fixture
    }
    $library = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    Set-Content -LiteralPath 'Fixture.csproj' -Value $library
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj') 'Library restore'
    if (Test-Path -LiteralPath 'packages.lock.json') { throw 'Library restore created an executable lock.' }

    $executable = $library.Replace('<TargetFramework>', '<OutputType>Exe</OutputType><TargetFramework>')
    Set-Content -LiteralPath 'Fixture.csproj' -Value $executable
    $expectedRuntimeLock = Join-Path $fixture 'packages.win-x64.lock.json'
    foreach ($ridProperty in @('-p:RuntimeIdentifiers=win-x64', '-p:RuntimeIdentifier=win-x64')) {
        $selectedLock = & dotnet msbuild Fixture.csproj $ridProperty -getProperty:NuGetLockFilePath
        if ($LASTEXITCODE -ne 0 -or [IO.Path]::GetFullPath([string]$selectedLock) -ne $expectedRuntimeLock) {
            throw 'Restore and publish did not select the same runtime graph lock.'
        }
    }
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj') 'Missing executable lock refusal' 'Missing restore lock'
    if (Test-Path -LiteralPath 'packages.lock.json') { throw 'Locked restore generated missing evidence.' }

    $unlocked = @('-p:RestoreLockedMode=false', '--force-evaluate')
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj' $unlocked) 'Explicit graph update'
    $hash = (Get-FileHash -LiteralPath 'packages.lock.json' -Algorithm SHA256).Hash
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj') 'Unchanged locked restore'
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj' @('--force-evaluate')) 'Contradictory restore refusal' 'Cannot force reevaluation in locked restore'

    Set-Content -LiteralPath 'Fixture.csproj' -Value ($executable.Replace('net10.0', 'net10.0-windows'))
    Assert-FixtureRestore (Invoke-FixtureRestore 'Fixture.csproj') 'Changed graph refusal' 'NU1004'
    if ((Get-FileHash -LiteralPath 'packages.lock.json' -Algorithm SHA256).Hash -ne $hash) {
        throw 'Locked restore rewrote the original dependency evidence.'
    }

    Write-Host 'PASS: Library restore, missing executable lock refusal, explicit generation and changed graph refusal.'
}
finally {
    Pop-Location
    if ((Resolve-Path -LiteralPath $fixture).Path -ne $fixture -or
        [IO.Path]::GetDirectoryName($fixture) -ne $temp) {
        throw 'Restore policy fixture cleanup path changed.'
    }
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
