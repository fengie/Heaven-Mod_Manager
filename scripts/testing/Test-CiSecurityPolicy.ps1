param([string]$Root = '')
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

if([string]::IsNullOrWhiteSpace($Root)){
    $Root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}else{
    $Root=(Resolve-Path -LiteralPath $Root).Path
}

$errors=New-Object System.Collections.Generic.List[string]
$workflowRoot=Join-Path $Root '.github\workflows'

# Keep private MHW auto-update gate on its real repo-scoped worker, never an
# unrelated persistent Toolbox runner. Reject fork PRs before job allocation.
$autoUpdateContractPath=Join-Path $workflowRoot 'heaven-autoupdate-policy.yml'
if(-not (Test-Path -LiteralPath $autoUpdateContractPath -PathType Leaf)){
    $errors.Add('Heaven AutoUpdate Contract workflow is missing.')
}else{
    $autoUpdateContract=[IO.File]::ReadAllText($autoUpdateContractPath)
    $requiredAutoUpdateLines=@(
        '    if: github.event.repository.private == false || github.event_name != ''pull_request'' || github.event.pull_request.head.repo.full_name == github.repository',
        '    runs-on: ${{ github.event.repository.private && fromJSON(',
        '"self-hosted","Windows","X64","mhw-mods"',
        '        shell: powershell',
        '        shell: pwsh',
        '        if: github.event.repository.private == true',
        '        if: github.event.repository.private == false',
        '        run: .\scripts\ci\Verify-HeavenRepoPolicy.ps1',
        '        run: ./scripts/ci/Verify-HeavenRepoPolicy.ps1',
        '          persist-credentials: false'
    )
    foreach($requiredLine in $requiredAutoUpdateLines){
        if(-not $autoUpdateContract.Contains($requiredLine)){
            $errors.Add("Heaven AutoUpdate Contract lost runner, fork, credential or validation invariant: $requiredLine")
        }
    }
    $autoUpdateScriptPath=Join-Path $Root 'scripts\ci\Verify-HeavenRepoPolicy.ps1'
    if(-not (Test-Path -LiteralPath $autoUpdateScriptPath -PathType Leaf)){
        $errors.Add('Heaven AutoUpdate Contract external verifier script is missing.')
    }else{
        $autoUpdateScript=[IO.File]::ReadAllText($autoUpdateScriptPath)
        foreach($requiredScriptPart in @(
            'HEAVEN_AUTOUPDATE_POLICY_OK',
            'EXPECTED_REPOSITORY',
            "source_update.strategy",
            "Assert-RepoRelativeFile"
        )){
            if(-not $autoUpdateScript.Contains($requiredScriptPart)){
                $errors.Add("Heaven AutoUpdate Contract external verifier lost policy invariant: $requiredScriptPart")
            }
        }
    }
    if($autoUpdateContract -match 'fromJSON\([^\r\n]*heaven-toolbox'){
        $errors.Add('MHW AutoUpdate Contract must not route private validation to Toolbox-only runner labels.')
    }
}

function Get-UnsafeWorkflowTelemetryViolations {
    param(
        [Parameter(Mandatory=$true)][string]$Text,
        [Parameter(Mandatory=$true)][string]$DisplayName
    )

    $violations=New-Object System.Collections.Generic.List[string]
    if(
        [regex]::IsMatch($Text,'(?is)\bWin32_Process\b.{0,4000}\bCommandLine\b') -or
        [regex]::IsMatch($Text,'(?is)\bCommandLine\b.{0,4000}\bWin32_Process\b')
    ){
        $violations.Add("${DisplayName}: workflows must not inspect or serialize Win32_Process.CommandLine.")
    }
    if($Text -match '(?i)worker-local-heartbeat\.json'){
        $violations.Add("${DisplayName}: workflows must not read the unrestricted Heaven Bridge local heartbeat object.")
    }
    return @($violations)
}

function Get-UnsafeWorkflowCredentialRecoveryViolations {
    param(
        [Parameter(Mandatory=$true)][string]$Text,
        [Parameter(Mandatory=$true)][string]$DisplayName
    )

    $violations=New-Object System.Collections.Generic.List[string]
    if($Text -match '(?im)\bgh(?:\.exe)?\s+auth\s+token\b'){
        $violations.Add("${DisplayName}: workflows must not recover machine-local GitHub CLI credentials.")
    }
    if(
        $Text -match '(?im)\bgit(?:\.exe)?\s+credential\s+fill\b' -or
        $Text -match '(?im)\.Arguments\s*=\s*[''\"]credential\s+fill[''\"]'
    ){
        $violations.Add("${DisplayName}: workflows must not recover machine-local Git Credential Manager credentials.")
    }
    if(
        $Text -match '(?i)MHW_PUBLIC_RELEASE_TOKEN' -and
        $Text -match '(?i)/actions/runners(?:/|\?|[''\"])'
    ){
        $violations.Add("${DisplayName}: MHW_PUBLIC_RELEASE_TOKEN must not be reused for Actions runner administration.")
    }
    return @($violations)
}

# Regression for issue #591. These synthetic values deliberately exercise secret
# spellings that blacklist-style redaction routinely misses. The policy blocks
# the source telemetry channel itself; the safe projection must contain no canary.
$telemetryCanaries=@(
    'MHW591_TOKEN_SPACE_C7C8A1',
    'MHW591_TOKEN_EQUALS_F908D2',
    'MHW591_QUOTED_PASSWORD_41EA33',
    'MHW591_BEARER_74321B',
    'MHW591_URL_CREDENTIAL_A02D11',
    'MHW591_FUTURE_SECRET_ARG_6B1E57',
    'MHW591_HEARTBEAT_SECRET_0C9D44'
)
$unsafeProcessFixture=@"
Get-CimInstance Win32_Process |
  Select-Object ProcessId,Name,CommandLine
# synthetic argv only; values are never emitted:
--token $($telemetryCanaries[0])
--token=$($telemetryCanaries[1])
--password "$($telemetryCanaries[2])"
Authorization: Bearer $($telemetryCanaries[3])
https://user:$($telemetryCanaries[4])@example.invalid/
--future-secret-option $($telemetryCanaries[5])
"@
if(@(Get-UnsafeWorkflowTelemetryViolations -Text $unsafeProcessFixture -DisplayName 'synthetic-process-fixture').Count -eq 0){
    $errors.Add('CI telemetry regression: Win32_Process.CommandLine fixture was not rejected.')
}

$unsafeHeartbeatFixture=@"
`$localHeartbeatPath = Join-Path `$env:USERPROFILE 'HeavenBridge\worker-local-heartbeat.json'
`$local = Get-Content -LiteralPath `$localHeartbeatPath -Raw | ConvertFrom-Json
`$local | Add-Member -NotePropertyName FutureSecret -NotePropertyValue '$($telemetryCanaries[6])'
Write-Host ("LOCAL_HEARTBEAT=" + (`$local | ConvertTo-Json -Compress -Depth 5))
"@
if(@(Get-UnsafeWorkflowTelemetryViolations -Text $unsafeHeartbeatFixture -DisplayName 'synthetic-heartbeat-fixture').Count -eq 0){
    $errors.Add('CI telemetry regression: unrestricted local heartbeat fixture was not rejected.')
}

$safeTelemetry=[ordered]@{
    executable='python.exe'
    classification='heaven-bridge-worker'
    running=$true
} | ConvertTo-Json -Compress
foreach($canary in $telemetryCanaries){
    if($safeTelemetry.Contains($canary)){
        $errors.Add('CI telemetry regression: allowlisted telemetry exposed a synthetic canary.')
        break
    }
}

# Regression for issue #627. Persistent self-hosted workflows must never
# scrape machine-local GitHub credentials or repurpose release credentials for
# cross-repository runner administration.
$unsafeGhCredentialFixture='gh auth token'
if(@(Get-UnsafeWorkflowCredentialRecoveryViolations -Text $unsafeGhCredentialFixture -DisplayName 'synthetic-gh-credential-fixture').Count -eq 0){
    $errors.Add('CI credential regression: gh auth token fixture was not rejected.')
}
$unsafeGitCredentialFixture=@'
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.Arguments = 'credential fill'
'@
if(@(Get-UnsafeWorkflowCredentialRecoveryViolations -Text $unsafeGitCredentialFixture -DisplayName 'synthetic-git-credential-fixture').Count -eq 0){
    $errors.Add('CI credential regression: Git credential fill fixture was not rejected.')
}
$unsafeReleaseTokenReuseFixture=@'
MHW_PUBLIC_RELEASE_TOKEN: ${{ secrets.MHW_PUBLIC_RELEASE_TOKEN }}
Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/example/target/actions/runners/registration-token"
'@
if(@(Get-UnsafeWorkflowCredentialRecoveryViolations -Text $unsafeReleaseTokenReuseFixture -DisplayName 'synthetic-release-token-reuse-fixture').Count -eq 0){
    $errors.Add('CI credential regression: release-token runner-admin fixture was not rejected.')
}

foreach($workflow in @(Get-ChildItem -LiteralPath $workflowRoot -File | Where-Object { $_.Extension -in @('.yml','.yaml') })){
    $workflowText=Get-Content -LiteralPath $workflow.FullName -Raw
    foreach($violation in @(Get-UnsafeWorkflowTelemetryViolations -Text $workflowText -DisplayName $workflow.Name)){
        $errors.Add($violation)
    }
    foreach($violation in @(Get-UnsafeWorkflowCredentialRecoveryViolations -Text $workflowText -DisplayName $workflow.Name)){
        $errors.Add($violation)
    }
}

$persistentWriteAllowlist=@('windows-release-gate.yml','updater-installed-client-e2e.yml')

$updaterInstalledE2EPath=Join-Path $workflowRoot 'updater-installed-client-e2e.yml'
if(!(Test-Path -LiteralPath $updaterInstalledE2EPath -PathType Leaf)){
    $errors.Add('updater-installed-client-e2e.yml is missing.')
}else{
    $updaterInstalledE2E=Get-Content -LiteralPath $updaterInstalledE2EPath -Raw
    if($updaterInstalledE2E -match '(?i)\[skip ci\]'){
        $errors.Add('updater-installed-client-e2e.yml: evidence persistence must never bypass CI with a skip-ci commit marker.')
    }
    foreach($required in @(
        '$canonicalClosurePath = $closurePath.Replace',
        'updater-installed-client-e2e-v\d+\.\d+\.\d+\.log\z',
        'git diff --cached --name-only',
        'git diff --cached --name-status',
        '$expectedStatuses = @(',
        'git diff --cached --check',
        'Persist updater installed-client E2E evidence [evidence-only]',
        '$commitParent = (git rev-parse HEAD^).Trim()',
        '$commitParent -ne $persistenceBaseSha',
        'git diff-tree --no-commit-id --name-only -r HEAD',
        '$commitPaths.Count -ne 1'
    )){
        if(-not $updaterInstalledE2E.Contains($required)){
            $errors.Add("updater-installed-client-e2e.yml: evidence-only mutation boundary missing: $required")
        }
    }
}
foreach($workflowFile in @(Get-ChildItem -LiteralPath $workflowRoot -File -Filter '*.yml')){
    $workflow=Get-Content -LiteralPath $workflowFile.FullName -Raw
    if($workflow -notmatch '(?im)^\s*runs-on:\s*\[[^\]]*self-hosted[^\]]*\]'){continue}

    if($workflow -match '(?im)^\s*runs-on:\s*\[[^\]]*Windows[^\]]*mhw-mods[^\]]*\]' -and $workflow -match '(?im)^\s*shell:\s*pwsh\s*$'){
        $errors.Add("$($workflowFile.Name): Heaven Windows self-hosted jobs must use the supported Windows PowerShell shell unless pwsh is explicitly provisioned.")
    }

    $checkoutCount=[regex]::Matches($workflow,'(?im)^\s*uses:\s*actions/checkout@').Count
    $noPersistCount=[regex]::Matches($workflow,'(?im)^\s*persist-credentials:\s*false\s*$').Count
    if($checkoutCount -ne $noPersistCount){
        $errors.Add("$($workflowFile.Name): every checkout on a persistent self-hosted runner must set persist-credentials: false.")
    }

    $hasPullRequestTrigger=[regex]::IsMatch($workflow,'(?m)^\s{0,2}pull_request\s*:')
    $hasSameRepoGuard=$workflow -match 'github\.event\.pull_request\.head\.repo\.full_name\s*==\s*github\.repository'
    if($hasPullRequestTrigger -and -not $hasSameRepoGuard){
        $errors.Add("$($workflowFile.Name): self-hosted pull-request execution must reject fork PR code with an exact head.repo.full_name == github.repository guard.")
    }

    $jobsMatch=[regex]::Match($workflow,'(?m)^jobs:\s*$')
    $header=if($jobsMatch.Success){$workflow.Substring(0,$jobsMatch.Index)}else{$workflow}
    if($header -notmatch '(?m)^permissions:\s*$'){
        $errors.Add("$($workflowFile.Name): persistent self-hosted workflows must declare explicit top-level permissions.")
    }
    $topLevelWrites=[regex]::Matches($header,'(?m)^\s{2,}[A-Za-z0-9_-]+:\s*write\s*$')
    if($topLevelWrites.Count -gt 0 -and $persistentWriteAllowlist -notcontains $workflowFile.Name){
        $errors.Add("$($workflowFile.Name): persistent self-hosted workflow has top-level write permission but is not an approved mutation/release workflow.")
    }

    foreach($match in [regex]::Matches($workflow,'(?im)^\s*uses:\s*([^\.\s][^@\s]+)@([^\s#]+)')){
        $action=[string]$match.Groups[1].Value
        $revision=[string]$match.Groups[2].Value
        if($revision -notmatch '^[0-9a-fA-F]{40}$'){
            $errors.Add("$($workflowFile.Name): external action $action must be pinned to a full 40-character commit SHA; found '$revision'.")
        }
    }
}

# A real helper resolves its own profile and cannot inherit the in-process fixture.
$helperPath=Join-Path $workflowRoot 'updater-helper-resume.yml'
$helper=[IO.File]::ReadAllText($helperPath)
foreach($required in @('runs-on: windows-2025','persist-credentials: false','--explicit only --minimum-expected-tests 1 --filter-method MhwModManager.IntegrationTests.UpdateInstallerTests.Helper_process_resume_confirms_existing_launch_without_duplicate_target')){
    if(-not $helper.Contains($required)){ $errors.Add("Hosted helper check missing $required") }
}
foreach($gate in @('workflow-feature-pr-gate.yml','windows-release-gate.yml')){
    $caller=[IO.File]::ReadAllText((Join-Path $workflowRoot $gate))
    $dependency=if($gate -eq 'windows-release-gate.yml'){'needs: updater-helper'}else{'needs: [admission, updater-helper]'}
    if(-not $caller.Contains('uses: ./.github/workflows/updater-helper-resume.yml') -or -not $caller.Contains($dependency)){
        $errors.Add("$gate must require isolated helper resume.")
    }
}

$workflowFeatureGatePath=Join-Path $workflowRoot 'workflow-feature-pr-gate.yml'
if(!(Test-Path -LiteralPath $workflowFeatureGatePath -PathType Leaf)){
    $errors.Add('workflow-feature-pr-gate.yml is missing.')
}else{
    $workflowFeatureGate=Get-Content -LiteralPath $workflowFeatureGatePath -Raw
    foreach($requiredPath in @("      - 'src/**'","      - 'tests/**'")){
        if(-not $workflowFeatureGate.Contains($requiredPath)){
            $errors.Add("workflow-feature-pr-gate.yml must cover all product source and test paths; missing $requiredPath")
        }
    }

    foreach($required in @(
        'admission:',
        'runs-on: [self-hosted, Windows, X64, mhw-mods]',
        'pull-requests: read',
        'Invoke-RestMethod -Uri $uri -Headers $headers -Method Get',
        'PR is explicitly marked superseded',
        'GitHub reports the current PR head as non-mergeable',
        'mergeable_state',
        'needs: admission'
    )){
        if(-not $workflowFeatureGate.Contains($required)){
            $errors.Add("workflow-feature-pr-gate.yml: stale/superseded PR admission invariant missing: $required")
        }
    }

    $admissionStart=$workflowFeatureGate.IndexOf('  admission:')
    $verifyStart=$workflowFeatureGate.IndexOf('  verify:')
    if($admissionStart -lt 0 -or $verifyStart -le $admissionStart){
        $errors.Add('workflow-feature-pr-gate.yml: admission job must precede the self-hosted verify job.')
    }else{
        $admissionBlock=$workflowFeatureGate.Substring($admissionStart,$verifyStart-$admissionStart)
        if($admissionBlock.Contains('actions/checkout@')){
            $errors.Add('workflow-feature-pr-gate.yml: admission must inspect GitHub PR metadata without checking out candidate code.')
        }
        foreach($forbidden in @('Verify-Release.ps1','dotnet restore','dotnet build','dotnet test')){
            if($admissionBlock.Contains($forbidden)){
                $errors.Add("workflow-feature-pr-gate.yml: admission must stay metadata-only and must not run expensive verification: $forbidden")
            }
        }
        if(-not $admissionBlock.Contains("if: github.event_name != 'pull_request' || github.event.pull_request.head.repo.full_name == github.repository")){
            $errors.Add('workflow-feature-pr-gate.yml: self-hosted admission must reject fork pull requests before runner execution.')
        }
    }

    foreach($required in @(
        'id: repository_verify',
        'id: restore',
        'if: ${{ !cancelled() && steps.repository_verify.outcome == ''failure'' }}',
        'id: build',
        'if: ${{ !cancelled() && steps.restore.outcome == ''success'' }}',
        'if: ${{ !cancelled() && (steps.repository_verify.outcome == ''success'' || steps.build.outcome == ''success'') }}'
    )){
        if(-not $workflowFeatureGate.Contains($required)){
            $errors.Add("workflow-feature-pr-gate.yml: diagnostic-continuation invariant missing: $required")
        }
    }

    $focusedSteps=@(
        'Run focused UX and XAML regressions',
        'Run legacy migration regression',
        'Run deployment concurrency regressions',
        'Run catalog sync regressions',
        'Run focused workflow regressions'
    )
    foreach($stepName in $focusedSteps){
        $stepIndex=$workflowFeatureGate.IndexOf("      - name: $stepName")
        if($stepIndex -lt 0){
            $errors.Add("workflow-feature-pr-gate.yml: focused diagnostic step missing: $stepName")
            continue
        }
        $nextIndex=$workflowFeatureGate.IndexOf('      - name:',$stepIndex+1)
        $stepBlock=if($nextIndex -gt $stepIndex){$workflowFeatureGate.Substring($stepIndex,$nextIndex-$stepIndex)}else{$workflowFeatureGate.Substring($stepIndex)}
        if(-not $stepBlock.Contains('if: ${{ !cancelled() && (steps.repository_verify.outcome == ''success'' || steps.build.outcome == ''success'') }}')){
            $errors.Add("workflow-feature-pr-gate.yml: focused diagnostic '$stepName' must continue after unrelated earlier failures when build prerequisites succeeded.")
        }
    }
}

$verifyReleasePath=Join-Path $Root 'scripts\release\Verify-Release.ps1'
$handoffGatePath=Join-Path $Root 'scripts\testing\Test-AgentHandoff.ps1'
if(!(Test-Path -LiteralPath $verifyReleasePath -PathType Leaf)){
    $errors.Add('Verify-Release.ps1 is missing.')
}else{
    $verifyRelease=Get-Content -LiteralPath $verifyReleasePath -Raw
    foreach($required in @(
        '[switch]$FeatureCandidate',
        '$handoffArgs=@{Root=$Root}',
        'if($FeatureCandidate){$handoffArgs.FeatureCandidate=$true}',
        '$negativeFixtureArgs=@{Root=$Root}',
        'if($FeatureCandidate){$negativeFixtureArgs.FeatureCandidate=$true}',
        'Test-AgentHandoff.ps1',
        'Test-AgentHandoff-NegativeFixtures.ps1'
    )){
        if(-not $verifyRelease.Contains($required)){
            $errors.Add("Verify-Release.ps1: feature-candidate verification routing invariant missing: $required")
        }
    }
}
$negativeFixtureGatePath=Join-Path $Root 'scripts\testing\Test-AgentHandoff-NegativeFixtures.ps1'
if(!(Test-Path -LiteralPath $negativeFixtureGatePath -PathType Leaf)){
    $errors.Add('Test-AgentHandoff-NegativeFixtures.ps1 is missing.')
}else{
    $negativeFixtureGate=Get-Content -LiteralPath $negativeFixtureGatePath -Raw
    foreach($required in @(
        '[switch]$FeatureCandidate',
        '$validationArgs=@{Root=$fixture}',
        'if($FeatureCandidate){$validationArgs.FeatureCandidate=$true}',
        'feature-candidate mode defers current-version handoff identity fixtures to canonical verification',
        'feature-candidate mode defers synthetic current-version closure projection fixtures to canonical verification'
    )){
        if(-not $negativeFixtureGate.Contains($required)){
            $errors.Add("Test-AgentHandoff-NegativeFixtures.ps1: feature-candidate propagation invariant missing: $required")
        }
    }
}

if(!(Test-Path -LiteralPath $handoffGatePath -PathType Leaf)){
    $errors.Add('Test-AgentHandoff.ps1 is missing.')
}else{
    $handoffGate=Get-Content -LiteralPath $handoffGatePath -Raw
    foreach($required in @(
        '[switch]$FeatureCandidate',
        'if(-not $FeatureCandidate){',
        'feature-candidate mode defers canonical release-version surface parity'
    )){
        if(-not $handoffGate.Contains($required)){
            $errors.Add("Test-AgentHandoff.ps1: feature-candidate/canonical separation invariant missing: $required")
        }
    }
}
if(Test-Path -LiteralPath $workflowFeatureGatePath -PathType Leaf){
    $workflowFeatureGate=Get-Content -LiteralPath $workflowFeatureGatePath -Raw
    if(-not $workflowFeatureGate.Contains('Verify-Release.ps1" -FeatureCandidate')){
        $errors.Add('workflow-feature-pr-gate.yml: feature PRs must invoke Verify-Release.ps1 with -FeatureCandidate.')
    }
}

$trackedSecretGate=Join-Path $Root 'scripts\testing\Test-TrackedSecretLeaks.ps1'
if(!(Test-Path -LiteralPath $trackedSecretGate -PathType Leaf)){
    $errors.Add('Test-TrackedSecretLeaks.ps1 is missing.')
}else{
    try{ & $trackedSecretGate -Root $Root }
    catch{ $errors.Add("Tracked secret/private-key gate failed: $($_.Exception.Message)") }
}
$propsPath=Join-Path $Root 'Directory.Build.props'
if(!(Test-Path -LiteralPath $propsPath)){
    $errors.Add('Directory.Build.props is missing.')
}else{
    $props=Get-Content -LiteralPath $propsPath -Raw
    foreach($required in @('<NuGetAudit>true</NuGetAudit>','<NuGetAuditMode>all</NuGetAuditMode>','<NuGetAuditLevel>low</NuGetAuditLevel>')){
        if(-not $props.Contains($required)){$errors.Add("Directory.Build.props: required vulnerability-audit invariant is missing: $required")}
    }
    if($props -match '(?i)<NuGetAudit>\s*false\s*</NuGetAudit>'){$errors.Add('Directory.Build.props: NuGet vulnerability auditing must not be disabled.')}
}

$updaterRoot=Join-Path $Root 'src\MhwModManager.Updater'
if(Test-Path -LiteralPath $updaterRoot){
    foreach($file in @(Get-ChildItem -LiteralPath $updaterRoot -Recurse -File -Filter '*.cs')){
        $text=Get-Content -LiteralPath $file.FullName -Raw
        $relative=$file.FullName.Substring($Root.Length).TrimStart([char[]]'\/').Replace('\','/')
        if($text -match '(?i)http://'){$errors.Add("PATH: possible plaintext HTTP updater endpoint: $relative")}
        if($text -match '\bZipFile\.ExtractToDirectory\s*\('){$errors.Add("PATH: updater must use bounded path-safe extraction: $relative")}
    }
}

$releasePath=Join-Path $workflowRoot 'windows-release-gate.yml'
if(!(Test-Path -LiteralPath $releasePath)){
    $errors.Add('windows-release-gate.yml is missing.')
}else{
    $release=Get-Content -LiteralPath $releasePath -Raw
    if($release.Contains('repos/cli/cli/releases/latest') -or $release.Contains('Get-Command gh')){
        $errors.Add('windows-release-gate.yml: privileged release tooling must not trust a moving latest release or arbitrary preinstalled gh.exe.')
    }
    if($release.Contains('-FeatureCandidate')){
        $errors.Add('windows-release-gate.yml: canonical main/release verification must never use feature-candidate metadata relaxation.')
    }
    foreach($required in @(
        '$version = ''2.101.0''',
        'bc6c814367b193cd8e713611d61e36013c0ef843b8f516458fe3eda039192794',
        'Get-FileHash',
        '$actualSha256 -ne $expectedSha256',
        'https://github.com/cli/cli/releases/download/v${version}/${assetName}'
    )){
        if(-not $release.Contains($required)){$errors.Add("windows-release-gate.yml: verified GitHub CLI bootstrap invariant missing: $required")}
    }
    foreach($required in @(
        '.\scripts\release\Sync-VerificationContinuity.ps1',
        '_AGENT_CONTEXT/CURRENT_REVISION.json',
        '_AGENT_CONTEXT/CURRENT_STATE.md',
        'NEXT-AGENT-START-HERE.md'
    )){
        if(-not $release.Contains($required)){$errors.Add("windows-release-gate.yml: verification evidence/continuity atomicity invariant missing: $required")}
    }
    $syncIndex=$release.IndexOf('.\scripts\release\Sync-VerificationContinuity.ps1')
    if($syncIndex -ge 0){
        $postSync=$release.Substring($syncIndex)
        $postSyncHandoff=$postSync.IndexOf('.\scripts\testing\Test-AgentHandoff.ps1')
        $postSyncStage=$postSync.IndexOf("git add -- '.verification/function-status.json'")
        if($postSyncHandoff -lt 0 -or $postSyncStage -lt 0 -or $postSyncHandoff -ge $postSyncStage){
            $errors.Add('windows-release-gate.yml: synchronized continuity must pass the handoff validator before verification/evidence state is staged.')
        }
    }
    $canonicalPublishIndex=$release.IndexOf('.\scripts\release\Publish-UpdaterRelease.ps1')
    $sourceCheck=$release.IndexOf('Confirm release source is still canonical main')
    $provenanceCheck=$release.IndexOf('Verify release artifact provenance')
    if($canonicalPublishIndex -lt 0 -or $sourceCheck -lt 0 -or $provenanceCheck -lt 0 -or
       $canonicalPublishIndex -le $provenanceCheck -or $provenanceCheck -le $sourceCheck){
        $errors.Add('windows-release-gate.yml: exact-main and artifact attestation checks must precede canonical release.')
    }
    foreach($legacy in @('Publish-PublicUpdaterRelease.ps1','Publish-PublicReleaseProvenance.ps1',
                         'MHW_PUBLIC_RELEASE_TOKEN','public_updater_release',
                         'Verify public and canonical updater release parity')){
        if($release.Contains($legacy)){$errors.Add("windows-release-gate.yml: stale redundant release mirror dependency $legacy")}
    }
    if(-not [regex]::IsMatch($release,'group:\s*windows-release-main\s+cancel-in-progress:\s*false')){
        $errors.Add('windows-release-gate.yml: canonical updater publication must not be cancelled in progress.')
    }
}

$canonicalPublisherPath=Join-Path $Root 'scripts\release\Publish-UpdaterRelease.ps1'
if(!(Test-Path -LiteralPath $canonicalPublisherPath)){
    $errors.Add('Canonical Publish-UpdaterRelease.ps1 is missing.')
}else{
    $text=Get-Content -LiteralPath $canonicalPublisherPath -Raw
    foreach($required in @('Invoke-UpdaterDraftPublication','Assert-UpdaterReleaseAssets',
                            'Get-UpdaterTagCommitFromRefJson','Get-UpdaterMainDriftDecision',
                            '-RefreshMain','-EvaluateRefreshedMain')){
        if(-not $text.Contains($required)){$errors.Add("Canonical updater publisher lost invariant: $required")}
    }
    if($text.Contains('Public updater client feed $tag must be published before canonical updater release publication.')){
        $errors.Add('The main GitHub Releases publisher must not depend on an obsolete public mirror.')
    }
}

$sdkHelperPath=Join-Path $Root 'scripts\ci\Assert-PinnedDotNetSdk.ps1'
if(!(Test-Path -LiteralPath $sdkHelperPath)){
    $errors.Add('Assert-PinnedDotNetSdk.ps1 is missing.')
}else{
    $sdkHelper=Get-Content -LiteralPath $sdkHelperPath -Raw
    foreach($required in @('global.json','sdk.version','dotnet --version','does not match repository pin')){
        if(-not $sdkHelper.Contains($required)){$errors.Add("Assert-PinnedDotNetSdk.ps1: SDK authority invariant missing: $required")}
    }
}

function Get-SharedDotNetInstallRootViolations {
    param(
        [Parameter(Mandatory=$true)][string]$Text,
        [Parameter(Mandatory=$true)][string]$DisplayName
    )

    $violations=New-Object System.Collections.Generic.List[string]
    if($Text.Contains('Join-Path $env:RUNNER_TEMP ''dotnet''')){
        $violations.Add("${DisplayName}: repository SDK install root must be unique per run/attempt/job instead of sharing RUNNER_TEMP\\dotnet.")
    }
    return @($violations)
}

# Regression for #718: the former shared mutable SDK root must remain rejected
# even when the rest of the bootstrap contract is present.
$unsafeSharedSdkRootFixture=@'
actions/setup-dotnet@26b0ec14cb23fa6904739307f278c14f94c95bf1 # v5
global-json-file: global.json
Assert-PinnedDotNetSdk.ps1
$env:GITHUB_RUN_ID
$env:GITHUB_RUN_ATTEMPT
$env:GITHUB_JOB
Remove-Item -LiteralPath $installRoot -Recurse -Force
$installRoot=Join-Path $env:RUNNER_TEMP 'dotnet'
DOTNET_INSTALL_DIR=$installRoot
'@
$sharedRootFixtureViolations=@(Get-SharedDotNetInstallRootViolations -Text $unsafeSharedSdkRootFixture -DisplayName 'synthetic-shared-sdk-root-fixture')
if($sharedRootFixtureViolations.Count -ne 1 -or $sharedRootFixtureViolations[0] -notmatch 'must be unique'){
    $errors.Add('CI SDK bootstrap regression: shared RUNNER_TEMP\\dotnet fixture was not specifically rejected.')
}

$setupDotnetPin='actions/setup-dotnet@26b0ec14cb23fa6904739307f278c14f94c95bf1 # v5'
foreach($workflowName in @('windows-release-gate.yml','updater-publication-pr-gate.yml','updater-installed-client-e2e.yml','workflow-feature-pr-gate.yml')){
    $workflowPath=Join-Path $workflowRoot $workflowName
    if(!(Test-Path -LiteralPath $workflowPath)){
        $errors.Add("$workflowName is missing.")
        continue
    }
    $workflowText=Get-Content -LiteralPath $workflowPath -Raw
    foreach($required in @($setupDotnetPin,'global-json-file: global.json','Assert-PinnedDotNetSdk.ps1','DOTNET_INSTALL_DIR=','$env:GITHUB_RUN_ID','$env:GITHUB_RUN_ATTEMPT','$env:GITHUB_JOB','Remove-Item -LiteralPath $installRoot -Recurse -Force')){
        if(-not $workflowText.Contains($required)){$errors.Add("${workflowName}: repository SDK bootstrap invariant missing: $required")}
    }
    foreach($violation in @(Get-SharedDotNetInstallRootViolations -Text $workflowText -DisplayName $workflowName)){
        $errors.Add($violation)
    }
    if($workflowText.Contains("-ne '10.0.401'")){
        $errors.Add("${workflowName}: duplicated literal SDK-version comparison must defer to global.json.")
    }
}

if(Test-Path -LiteralPath $releasePath){
    if(-not $release.Contains('force_publish:')){$errors.Add('windows-release-gate.yml: manual force-publish input is missing.')}
    if(-not $release.Contains('id: release_intent')){$errors.Add('windows-release-gate.yml: semantic release-intent step is missing.')}
    if(-not $release.Contains('Get-UpdaterReleaseIntentDecision')){$errors.Add('windows-release-gate.yml: semantic release intent must use the shared updater policy.')}
    $releaseIntentStep=[regex]::Match($release,'(?ms)^[ \t]+- name: Resolve updater release intent[ \t]*\r?\n.*?(?=^[ \t]+- name: |\\z)')
    if(-not $releaseIntentStep.Success){
        $errors.Add('windows-release-gate.yml: semantic release-intent workflow step could not be isolated for pagination wiring validation.')
    }else{
        if(-not $releaseIntentStep.Value.Contains('Get-UpdaterReleasePages')){
            $errors.Add('windows-release-gate.yml: release-intent discovery must use the shared paginated release enumerator instead of assuming one API page is exhaustive.')
        }
        if(-not $releaseIntentStep.Value.Contains('per_page=$pageSize&page=$page')){
            $errors.Add('windows-release-gate.yml: release-intent pagination must pass explicit page size and page number to the GitHub releases API.')
        }
        foreach($requiredDebtPart in @('Get-UpdaterTagCommitFromRefJson','git merge-base --is-ancestor','diff --name-only --no-renames','Get-UpdaterReleaseDebtDecision','RELEASE_REQUIRED:', 'Write-Output (Get-UpdaterReleaseDebtAnnotation', 'throw $message')){
            if(-not $releaseIntentStep.Value.Contains($requiredDebtPart)){
                $errors.Add("windows-release-gate.yml: release debt cannot silently skip publication; missing $requiredDebtPart")
            }
        }
        if(-not $releaseIntentStep.Value.Contains('Get-UpdaterReleaseIntentDecision')){
            $errors.Add('windows-release-gate.yml: release-intent pagination output must feed the shared updater release-intent decision.')
        }
    }
    $intentGuard="steps.release_intent.outputs.publish == 'true'"
    if(([regex]::Matches($release,[regex]::Escape($intentGuard))).Count -lt 2){
        $errors.Add('windows-release-gate.yml: provenance and canonical release publication require positive release intent.')
    }
}
# Regression for the v8.8.111 post-merge release-job parser failure:
# accidentally substituting PowerShell's literal regex "$'" as a string
# replacement template duplicated the workflow tail in the published source.
# Count independent, unique structural boundaries even when PowerShell source
# scripts parse and run correctly in PR-only validators.
function Get-ReleaseWorkflowBoundaryViolations([string]$WorkflowText){
    $failures=New-Object System.Collections.Generic.List[string]
    $uniqueMarkers=@(
        'name: Windows Release Gate',
        '# Evidence and successor state are one logical transition.',
        'Sync-VerificationContinuity.ps1 -Root (Get-Location).Path',
        'git config user.name',
        'Persist promoted verification state',
        'Publish immutable canonical updater release',
        'if($tag -notmatch ''^updater-main-[0-9]{1,18}$'')'
    )
    foreach($marker in $uniqueMarkers){
        $count=[regex]::Matches($WorkflowText,[regex]::Escape($marker)).Count
        if($count -ne 1){
            $failures.Add("windows-release-gate.yml: expected one occurrence of '$marker', got $count.")
        }
    }
    return @($failures)
}
if(Test-Path -LiteralPath $releasePath -PathType Leaf){
    foreach($violation in @(Get-ReleaseWorkflowBoundaryViolations -WorkflowText $release)){
        $errors.Add($violation)
    }
    $duplicateFixture=$release.Replace('git config user.name',"git config user.name`n          git config user.name")
    if(@(Get-ReleaseWorkflowBoundaryViolations -WorkflowText $duplicateFixture).Count -eq 0){
        $errors.Add('CI release regression: duplicated workflow persistence footer was accepted.')
    }
    $truncatedRegexFixture=$release.Replace('if($tag -notmatch ''^updater-main-[0-9]{1,18}$'')','if($tag -notmatch ''^updater-main-[0-9]{1,18}')
    if(@(Get-ReleaseWorkflowBoundaryViolations -WorkflowText $truncatedRegexFixture).Count -eq 0){
        $errors.Add('CI release regression: truncated updater tag-ref regex was accepted.')
    }
}

$updaterPrGatePath=Join-Path $workflowRoot 'updater-publication-pr-gate.yml'
if(Test-Path -LiteralPath $updaterPrGatePath){
    $gate=Get-Content -LiteralPath $updaterPrGatePath -Raw
    if(-not $gate.Contains("      - '.github/workflows/windows-release-gate.yml'")){
        $errors.Add('updater-publication-pr-gate.yml: release workflow ordering changes must trigger the updater publication PR gate.')
    }
}

if($errors.Count -gt 0){
    Write-Host "MHW product security policy failed with $($errors.Count) violation(s):" -ForegroundColor Red
    foreach($item in $errors){Write-Host " - $item" -ForegroundColor Red}
    throw 'MHW product security policy rejected the source tree.'
}
Write-Host 'PASS: MHW product/update/release security policy.' -ForegroundColor Green
