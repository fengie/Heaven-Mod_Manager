[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath (Join-Path $PSScriptRoot '../..')
try {
    # Restrict unlocked evaluation to this explicit maintenance command.
    # Restore the solution last so subsequent local builds use portable assets.
    foreach ($phase in 'refresh', 'verify') {
        $flags = if ($phase -eq 'refresh') {
            @('-p:RestoreLockedMode=false', '--force-evaluate')
        } else {
            @('--locked-mode', '--force')
        }
        foreach ($target in 'MhwModManager.App', 'MhwModManager.Updater.Helper', 'MhwModManager.sln') {
            [string[]]$inputs = if ($target -eq 'MhwModManager.sln') {
                @($target)
            } else {
                @("src/$target/$target.csproj", '-r', 'win-x64', '-p:SelfContained=true')
            }
            & dotnet restore @inputs @flags
            if ($LASTEXITCODE -ne 0) {
                throw "Dependency lock $phase failed for $target. Review partial lock changes before retrying."
            }
        }
    }
} finally {
    Pop-Location
}
