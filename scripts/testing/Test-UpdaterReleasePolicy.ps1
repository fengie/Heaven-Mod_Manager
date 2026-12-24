$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\release\UpdaterReleasePolicy.ps1')
. (Join-Path $PSScriptRoot '..\release\UpdaterReleasePublication.ps1')

function Assert-Equal {
  param($Expected,$Actual,[string]$Label)
  if($Expected -ne $Actual){throw "$Label expected '$Expected' but got '$Actual'."}
}

$outcomeFixture=Join-Path ([IO.Path]::GetTempPath()) ('mhw-updater-publication-outcome-'+[Guid]::NewGuid().ToString('N')+'.txt')
try{
  Write-UpdaterPublicationStepOutcome -Path $outcomeFixture -Published $false -Reason 'stale-main-release-input-change'
  $outcomeLines=@(Get-Content -LiteralPath $outcomeFixture)
  Assert-Equal 2 $outcomeLines.Count 'publication outcome line count'
  Assert-Equal 'published=false' $outcomeLines[0] 'publication outcome published flag'
  Assert-Equal 'reason=stale-main-release-input-change' $outcomeLines[1] 'publication outcome reason'

  Write-UpdaterPublicationStepOutcome -Path $outcomeFixture -Published $true -Reason 'published'
  $outcomeLines=@(Get-Content -LiteralPath $outcomeFixture)
  Assert-Equal 'published=true' $outcomeLines[2] 'publication success flag'
  Assert-Equal 'reason=published' $outcomeLines[3] 'publication success reason'

  $unsafeOutcomeRejected=$false
  $unsafeReason='unsafe'+[Environment]::NewLine+'reason'
  try{Write-UpdaterPublicationStepOutcome -Path $outcomeFixture -Published $false -Reason $unsafeReason}catch{$unsafeOutcomeRejected=$true}
  Assert-Equal $true $unsafeOutcomeRejected 'publication outcome rejects multiline reason'
}finally{
  Remove-Item -LiteralPath $outcomeFixture -Force -ErrorAction SilentlyContinue
}

Assert-Equal 42 (Get-UpdaterBuildFromTag 'updater-main-42') 'tag build'
Assert-Equal -1 (Get-UpdaterBuildFromTag 'v8.8.0') 'foreign tag'
Assert-Equal $true (Test-UpdaterReleaseRelevantPath 'src/MhwModManager.App/App.xaml.cs') 'src relevant'
Assert-Equal $true (Test-UpdaterReleaseRelevantPath 'tests/MhwModManager.IntegrationTests/UpdaterInstalledClientE2ETests.cs') 'tests relevant'
Assert-Equal $true (Test-UpdaterReleaseRelevantPath '.github/workflows/windows-release-gate.yml') 'workflow relevant'
Assert-Equal $false (Test-UpdaterReleaseRelevantPath '.github/workflows/heaven-bridge-gate.yml') 'unrelated workflow irrelevant'
Assert-Equal $false (Test-UpdaterReleaseRelevantPath '.github/workflows/agent-control-pr-gate.yml') 'agent workflow irrelevant'
Assert-Equal $true (Test-UpdaterReleaseRelevantPath 'scripts/build/Build-Release.ps1') 'scripts relevant'
Assert-Equal $true (Test-UpdaterReleaseRelevantPath 'VERSION.txt') 'version relevant'
Assert-Equal $false (Test-UpdaterReleaseRelevantPath '_AGENT_CONTEXT/EVIDENCE/x.log') 'evidence irrelevant'
Assert-Equal $false (Test-UpdaterReleaseRelevantPath '.verification/function-status.json') 'cache irrelevant'

$current='aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
$previous='bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'

$publishedE2E=Get-UpdaterInstalledClientE2EDecision -SourceSha $current -RemoteMainSha $previous -ExactReleaseFound $true -SameVersionReleaseFound $false -MainRelation 'ahead'
Assert-Equal $true $publishedE2E.RunE2E 'exact published source runs installed-client E2E'
Assert-Equal 'exact-release-published' $publishedE2E.Reason 'exact published source reason'

$sameVersionE2E=Get-UpdaterInstalledClientE2EDecision -SourceSha $current -RemoteMainSha $current -ExactReleaseFound $false -SameVersionReleaseFound $true -MainRelation 'identical'
Assert-Equal $false $sameVersionE2E.RunE2E 'same-version intentional nonpublication skips installed-client E2E'
Assert-Equal 'same-version-already-published' $sameVersionE2E.Reason 'same-version intentional nonpublication reason'

$releaseFixture=@(
  [pscustomobject]@{tag_name='updater-main-442';draft=$false;prerelease=$false;immutable=$true;assets=@([pscustomobject]@{name='MHW-Manual-Mod-Manager-v8.8.85-win-x64.zip'},[pscustomobject]@{name='update-manifest.json'})},
  [pscustomobject]@{tag_name='updater-main-443';draft=$false;prerelease=$false;immutable=$true;assets=@([pscustomobject]@{name='MHW-Manual-Mod-Manager-v8.8.86-win-x64.zip'},[pscustomobject]@{name='update-manifest.json'})}
)
$pageOne=@(
  1..100 | ForEach-Object {
    [pscustomobject]@{
      tag_name=("updater-main-{0}" -f $_)
      draft=$false
      prerelease=$false
      immutable=$true
      assets=@([pscustomobject]@{name='MHW-Manual-Mod-Manager-v8.8.85-win-x64.zip'})
    }
  }
)
$pageTwo=@(
  [pscustomobject]@{
    tag_name='updater-main-101'
    draft=$false
    prerelease=$false
    immutable=$true
    assets=@([pscustomobject]@{name='MHW-Manual-Mod-Manager-v8.8.86-win-x64.zip'})
  }
)
$paginationCalls=New-Object System.Collections.Generic.List[string]
$paginatedReleases=@(Get-UpdaterReleasePages -PageSize 100 -MaxPages 3 -FetchPage {
  param($page,$pageSize)
  $paginationCalls.Add("$page/$pageSize")
  if($page -eq 1){return $pageOne}
  if($page -eq 2){return $pageTwo}
  throw "Unexpected pagination request for page $page."
})
Assert-Equal 101 $paginatedReleases.Count 'release pagination includes page two'
Assert-Equal 2 $paginationCalls.Count 'release pagination stops on partial page'
Assert-Equal '1/100' $paginationCalls[0] 'release pagination first request'
Assert-Equal '2/100' $paginationCalls[1] 'release pagination second request'
$pageTwoIntent=Get-UpdaterReleaseIntentDecision -CurrentVersion '8.8.86' -ForcePublish $false -Releases $paginatedReleases
Assert-Equal $false $pageTwoIntent.Publish 'same semantic version beyond first API page does not republish'
Assert-Equal 'updater-main-101' $pageTwoIntent.ExistingTag 'page-two semantic version existing tag'

$paginationCapRejected=$false
try{
  [void]@(Get-UpdaterReleasePages -PageSize 1 -MaxPages 2 -FetchPage {
    param($page,$pageSize)
    return [pscustomobject]@{
      tag_name=("updater-main-{0}" -f $page)
      draft=$false
      prerelease=$false
      immutable=$true
      assets=@([pscustomobject]@{name='MHW-Manual-Mod-Manager-v8.8.85-win-x64.zip'})
    }
  })
}catch{$paginationCapRejected=$true}
Assert-Equal $true $paginationCapRejected 'release pagination safety cap fails closed'

$sameVersionIntent=Get-UpdaterReleaseIntentDecision -CurrentVersion '8.8.86' -ForcePublish $false -Releases $releaseFixture
Assert-Equal $false $sameVersionIntent.Publish 'same semantic version does not republish'
Assert-Equal 'same-version-already-published' $sameVersionIntent.Reason 'same semantic version reason'
Assert-Equal 'updater-main-443' $sameVersionIntent.ExistingTag 'same semantic version existing tag'
$newVersionIntent=Get-UpdaterReleaseIntentDecision -CurrentVersion '8.8.87' -ForcePublish $false -Releases $releaseFixture
Assert-Equal $true $newVersionIntent.Publish 'new semantic version publishes'
Assert-Equal 'new-product-version' $newVersionIntent.Reason 'new semantic version reason'
$forceIntent=Get-UpdaterReleaseIntentDecision -CurrentVersion '8.8.86' -ForcePublish $true -Releases $releaseFixture
Assert-Equal $true $forceIntent.Publish 'manual force permits same-version publication'
Assert-Equal 'manual-force-publish' $forceIntent.Reason 'manual force reason'


# A version collision is legitimate only when the accumulated immutable-release
# delta has no product inputs. The last PR alone is not a release baseline.
foreach($path in @('src/MhwModManager.Updater/UpdateInstaller.cs','data/Armor Database.csv','Directory.Packages.props','Directory.Build.targets','global.json','scripts/build/Build-Release.ps1','scripts/diagnostics/Master-Debug.ps1','legacy-v7/manager.ps1','Open Startup Logs.bat')){
  Assert-Equal $true (Test-UpdaterProductChangePath -Path $path) "product debt path $path"
}
foreach($path in @('tests/MhwModManager.IntegrationTests/UpdaterTests.cs','docs/testing/INSTALLED-WPF-ACCEPTANCE.md','README.md','CHANGELOG.md','AGENTS.md','_AGENT_CONTEXT/EVIDENCE/x.log','.verification/function-status.json','scripts/testing/Test-UpdaterReleasePolicy.ps1','scripts/ci/Verify-HeavenRepoPolicy.ps1','scripts/release/UpdaterReleasePolicy.ps1','.github/workflows/windows-release-gate.yml')){
  Assert-Equal $false (Test-UpdaterProductChangePath -Path $path) "nonproduct debt path $path"
}
$debt=Get-UpdaterReleaseDebtDecision -CurrentVersion '8.8.86' -ChangedPaths @('src/MhwModManager.Updater/UpdateInstaller.cs','tests/MhwModManager.IntegrationTests/UpdaterTests.cs','Directory.Packages.props')
Assert-Equal $true $debt.ReleaseRequired 'accumulated same-version product changes require serialized release'
Assert-Equal 'unpublished-product-changes' $debt.Reason 'release debt reason'
Assert-Equal '8.8.87' $debt.NextVersion 'next serialized patch'
Assert-Equal 2 $debt.ProductPaths.Count 'debt includes product paths only'
$nonProductDebt=Get-UpdaterReleaseDebtDecision -CurrentVersion '8.8.86' -ChangedPaths @('tests/MhwModManager.IntegrationTests/UpdaterTests.cs','docs/testing/INSTALLED-WPF-ACCEPTANCE.md','_AGENT_CONTEXT/EVIDENCE/x.log')
Assert-Equal $false $nonProductDebt.ReleaseRequired 'test/docs/evidence-only delta does not require a product patch'
Assert-Equal 'no-unpublished-product-changes' $nonProductDebt.Reason 'nonproduct skip reason'
$exactDebt=Get-UpdaterReleaseDebtDecision -CurrentVersion '8.8.86' -ChangedPaths @()
Assert-Equal $false $exactDebt.ReleaseRequired 'exact published source remains idempotent'
$renameDebt=Get-UpdaterReleaseDebtDecision -CurrentVersion '8.8.86' -ChangedPaths @('src/MhwModManager.App/Removed.cs','docs/archive/Removed.cs')
Assert-Equal $true $renameDebt.ReleaseRequired 'deleted or moved product path still requires release'
$invalidDebtRejected=$false
try{[void](Get-UpdaterReleaseDebtDecision -CurrentVersion 'invalid' -ChangedPaths @('src/x.cs'))}catch{$invalidDebtRejected=$true}
Assert-Equal $true $invalidDebtRejected 'malformed release version fails closed'

$annotation=Get-UpdaterReleaseDebtAnnotation -CandidateSha $current -PublishedSha $previous `
  -PublishedTag 'updater-main-443' -CurrentVersion '8.8.86' -NextVersion $debt.NextVersion
Assert-Equal "::error title=RELEASE_REQUIRED::updater-release-debt/v1 candidate=$current baseline=$previous tag=updater-main-443 current=8.8.86 next=8.8.87" $annotation 'release debt has a stable exact-source annotation'
$invalidAnnotationRejected=$false
try{
  [void](Get-UpdaterReleaseDebtAnnotation -CandidateSha $current -PublishedSha $previous `
    -PublishedTag 'updater-main-443%0A' -CurrentVersion '8.8.86' -NextVersion '8.8.87')
}catch{$invalidAnnotationRejected=$true}
Assert-Equal $true $invalidAnnotationRejected 'release debt annotation rejects malformed tag data'


$supersededE2E=Get-UpdaterInstalledClientE2EDecision -SourceSha $current -RemoteMainSha $previous -ExactReleaseFound $false -SameVersionReleaseFound $false -MainRelation 'ahead'
Assert-Equal $false $supersededE2E.RunE2E 'superseded non-publishing source skips installed-client E2E'
Assert-Equal 'superseded-before-publication' $supersededE2E.Reason 'superseded non-publishing source reason'

$missingCanonicalReleaseRejected=$false
try{
  [void](Get-UpdaterInstalledClientE2EDecision -SourceSha $current -RemoteMainSha $current -ExactReleaseFound $false -SameVersionReleaseFound $false -MainRelation 'identical')
}catch{$missingCanonicalReleaseRejected=$true}
Assert-Equal $true $missingCanonicalReleaseRejected 'canonical source missing exact release fails closed'

$divergedMissingReleaseRejected=$false
try{
  [void](Get-UpdaterInstalledClientE2EDecision -SourceSha $current -RemoteMainSha $previous -ExactReleaseFound $false -SameVersionReleaseFound $false -MainRelation 'diverged')
}catch{$divergedMissingReleaseRejected=$true}
Assert-Equal $true $divergedMissingReleaseRejected 'diverged source missing exact release fails closed'


$durableSentinels=[pscustomobject]@{
  'Mods/e2e-user.mod'=('A' * 64)
  'Mods by Game/nier-automata/Downloads/e2e-user.zip'=('D' * 64)
  'State/e2e-state.json'=('B' * 64)
  'e2e-unknown-user-file.txt'=('C' * 64)
}
$durableRawFixture=[ordered]@{
  schemaVersion=1
  oldTag='updater-main-60'
  oldBuild=60
  oldSource=$previous
  targetBuild=425
  targetSource=$current
  startedUtc='CANARY_STARTED'
  scenarioA=[ordered]@{
    status='PASS'
    installRoot='C:\Users\CANARY_USER\AppData\Local\Temp\CANARY_INSTALL'
    requestPath='\\CANARY_SERVER\transactions\apply-request.json'
    targetBuild=425
    targetSource=$current
    oldClientExitCode=0
    healthProcessId=424242
    healthAttemptId='CANARY_ATTEMPT'
    healthBuild=425
    healthSource=$current
    selectorDisplayText='Updater E2E Fake Game'
    gameSelectorEnabled=$true
    settingsButtonEnabled=$true
    journalPhase='Confirmed'
    sentinelSha256=$durableSentinels
    unexpectedNested='CANARY_NESTED'
  }
  scenarioB=[ordered]@{
    status='PASS'
    installRoot='C:\Users\CANARY_USER\AppData\Local\Temp\CANARY_ROLLBACK'
    journalPhase='RolledBack'
    restoredBuild=60
    restoredSource=$previous
    oldOwnedFileCount=689
    targetOnlyFileCount=133
    targetOnlyPaths=@('CANARY_TARGET_ONLY_PATH')
    sentinelSha256=$durableSentinels
    unexpectedNested='CANARY_ROLLBACK_NESTED'
  }
  productLog=@('CANARY_PRODUCT_LOG')
  completedUtc='CANARY_COMPLETED'
  unexpectedField='CANARY_UNKNOWN_FIELD'
}
$durableRawJson=$durableRawFixture | ConvertTo-Json -Depth 8
$durableEvidenceJson=ConvertTo-UpdaterInstalledClientDurableEvidenceJson -Json $durableRawJson -ExpectedTargetSourceSha $current
$legacySelectorJson=$durableRawJson.Replace('gameSelectorEnabled','switchButtonEnabled')
$legacyEvidence=ConvertTo-UpdaterInstalledClientDurableEvidenceJson -Json $legacySelectorJson -ExpectedTargetSourceSha $current
Assert-Equal $durableEvidenceJson $legacyEvidence 'the old Switch control and direct game picker receipts normalize identically'
$durableEvidence=ConvertFrom-Json -InputObject $durableEvidenceJson
Assert-Equal 'mhw-mod-manager/updater-installed-client-e2e-durable/v1' $durableEvidence.schema 'durable updater E2E schema'
Assert-Equal 425 $durableEvidence.target.build 'durable updater E2E target build'
Assert-Equal $current $durableEvidence.target.source 'durable updater E2E target source'
Assert-Equal 'Confirmed' $durableEvidence.update.journalPhase 'durable updater E2E confirmed phase'
Assert-Equal 'RolledBack' $durableEvidence.rollback.journalPhase 'durable updater E2E rollback phase'
Assert-Equal 133 $durableEvidence.rollback.targetOnlyFileCount 'durable updater E2E target-only count'
Assert-Equal ('A' * 64) $durableEvidence.update.sentinelSha256.mod 'durable updater E2E mod sentinel'
Assert-Equal ('D' * 64) $durableEvidence.update.sentinelSha256.downloads 'durable updater E2E game-scoped downloads sentinel'
Assert-Equal ('D' * 64) $durableEvidence.rollback.sentinelSha256.downloads 'durable updater E2E rollback downloads sentinel'
foreach($forbidden in @(
  'CANARY_USER',
  'CANARY_SERVER',
  'CANARY_INSTALL',
  'CANARY_ATTEMPT',
  'CANARY_NESTED',
  'CANARY_TARGET_ONLY_PATH',
  'CANARY_PRODUCT_LOG',
  'CANARY_UNKNOWN_FIELD',
  'CANARY_STARTED',
  'CANARY_COMPLETED',
  'installRoot',
  'requestPath',
  'healthProcessId',
  'healthAttemptId',
  'targetOnlyPaths',
  'productLog'
)){
  Assert-Equal $false ($durableEvidenceJson.Contains($forbidden)) "durable updater E2E excludes $forbidden"
}

$unsafeDurableFixture=ConvertFrom-Json -InputObject $durableRawJson
$unsafeDurableFixture.scenarioA.selectorDisplayText='CANARY_SELECTOR_SECRET'
$unsafeDurableRejected=$false
try{
  [void](ConvertTo-UpdaterInstalledClientDurableEvidenceJson -Json ($unsafeDurableFixture | ConvertTo-Json -Depth 8) -ExpectedTargetSourceSha $current)
}catch{$unsafeDurableRejected=$true}
Assert-Equal $true $unsafeDurableRejected 'durable updater E2E rejects unexpected allowlisted-field value'

$unsafeTagFixture=ConvertFrom-Json -InputObject $durableRawJson
$unsafeTagFixture.oldTag='CANARY_OLD_TAG'
$unsafeTagRejected=$false
try{
  [void](ConvertTo-UpdaterInstalledClientDurableEvidenceJson -Json ($unsafeTagFixture | ConvertTo-Json -Depth 8) -ExpectedTargetSourceSha $current)
}catch{$unsafeTagRejected=$true}
Assert-Equal $true $unsafeTagRejected 'durable updater E2E rejects arbitrary old release tag'

$wrongExpectedSourceRejected=$false
try{
  [void](ConvertTo-UpdaterInstalledClientDurableEvidenceJson -Json $durableRawJson -ExpectedTargetSourceSha $previous)
}catch{$wrongExpectedSourceRejected=$true}
Assert-Equal $true $wrongExpectedSourceRejected 'durable updater E2E binds target source to exact tested source'


$staleUnknown=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $previous
Assert-Equal $false $staleUnknown.Publish 'unclassified stale main publish'
Assert-Equal 'stale-main-unclassified' $staleUnknown.Reason 'unclassified stale main reason'

$staleControlPlane=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $previous -RemoteMainChangedPaths @('_AGENT_CONTEXT/CURRENT_STATE.md','tools/agent-control/server.mjs')
Assert-Equal $true $staleControlPlane.Publish 'control-plane-only main drift publish'
Assert-Equal 'release-input-change' $staleControlPlane.Reason 'control-plane-only main drift reason'

$staleProduct=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $previous -RemoteMainChangedPaths @('_AGENT_CONTEXT/CURRENT_STATE.md','src/MhwModManager.App/App.xaml.cs')
Assert-Equal $false $staleProduct.Publish 'product main drift publish'
Assert-Equal 'stale-main-release-input-change' $staleProduct.Reason 'product main drift reason'

$evidence=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $current -PreviousBuild 19 -PreviousSourceSha $previous -ChangedPaths @('_AGENT_CONTEXT/EVIDENCE/x.log','.verification/function-status.json')
Assert-Equal $false $evidence.Publish 'evidence-only publish'
Assert-Equal 'no-release-input-change' $evidence.Reason 'evidence-only reason'

$product=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $current -PreviousBuild 19 -PreviousSourceSha $previous -ChangedPaths @('_AGENT_CONTEXT/CURRENT_STATE.md','src/MhwModManager.Updater/UpdateRuntime.cs')
Assert-Equal $true $product.Publish 'product publish'
Assert-Equal 'release-input-change' $product.Reason 'product reason'

$already=Get-UpdaterPublicationDecision -CurrentBuild 20 -CurrentSourceSha $current -RemoteMainSha $current -PreviousBuild 20 -PreviousSourceSha $current -ChangedPaths @('src/x.cs')
Assert-Equal $false $already.Publish 'same build publish'
Assert-Equal 'already-published-build' $already.Reason 'same build reason'

$threw=$false
try{
  [void](Get-UpdaterPublicationDecision -CurrentBuild 18 -CurrentSourceSha $current -RemoteMainSha $current -PreviousBuild 19 -PreviousSourceSha $previous -ChangedPaths @('src/x.cs'))
}catch{$threw=$true}
Assert-Equal $true $threw 'older build rejection'

$emptyList=ConvertFrom-UpdaterReleaseList -Json ''
Assert-Equal 0 $emptyList.Releases.Count 'empty release-list stdout'

$emptyJsonList=ConvertFrom-UpdaterReleaseList -Json '[]'
Assert-Equal 0 $emptyJsonList.Releases.Count 'empty JSON release list'

$singleRelease=ConvertFrom-UpdaterReleaseList -Json '[{"tagName":"updater-main-42","isDraft":false,"isImmutable":true}]'
Assert-Equal 1 $singleRelease.Releases.Count 'single release list'
Assert-Equal 'updater-main-42' $singleRelease.Releases[0].tagName 'release tag'

foreach($invalidJson in @('{}','null','not-json','[null]','[{"isDraft":false,"isImmutable":true}]')){
  $rejected=$false
  try{[void](ConvertFrom-UpdaterReleaseList -Json $invalidJson)}catch{$rejected=$true}
  Assert-Equal $true $rejected "invalid release-list rejection: $invalidJson"
}

$tagRefJson='{"ref":"refs/tags/updater-main-42","object":{"type":"commit","sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}'
Assert-Equal $current (Get-UpdaterTagCommitFromRefJson -Json $tagRefJson -ExpectedTag 'updater-main-42') 'published tag REST commit identity'

foreach($invalidTagRef in @(
  '',
  'null',
  'not-json',
  '{"ref":"refs/tags/updater-main-41","object":{"type":"commit","sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}',
  '{"ref":"refs/tags/updater-main-42"}',
  '{"ref":"refs/tags/updater-main-42","object":{"type":"tag","sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}',
  '{"ref":"refs/tags/updater-main-42","object":{"type":"commit","sha":"abc"}}'
)){
  $rejected=$false
  try{[void](Get-UpdaterTagCommitFromRefJson -Json $invalidTagRef -ExpectedTag 'updater-main-42')}catch{$rejected=$true}
  Assert-Equal $true $rejected "invalid published tag REST ref rejection: $invalidTagRef"
}

function Invoke-PublicationSequenceFixture {
  param(
    [Parameter(Mandatory=$true)][string]$ExpectedSha,
    [Parameter(Mandatory=$true)][string]$RemoteMainSha,
    [string]$FailStage=''
  )

  $script:UpdaterPublicationFixture=[ordered]@{
    Events=New-Object System.Collections.Generic.List[string]
    RemoteMainSha=$RemoteMainSha
    FailStage=$FailStage
  }
  $result=$null
  $errorMessage=''

  try {
    $result=Invoke-UpdaterDraftPublication -ExpectedSourceSha $ExpectedSha `
      -CreateDraft {
        $script:UpdaterPublicationFixture.Events.Add('create')
        if($script:UpdaterPublicationFixture.FailStage -eq 'create'){throw 'fixture-create'}
      } `
      -UploadAssets {
        $script:UpdaterPublicationFixture.Events.Add('upload')
        if($script:UpdaterPublicationFixture.FailStage -eq 'upload'){throw 'fixture-upload'}
      } `
      -VerifyDraft {
        $script:UpdaterPublicationFixture.Events.Add('verify')
        if($script:UpdaterPublicationFixture.FailStage -eq 'verify'){throw 'fixture-verify'}
      } `
      -RefreshMain {
        $script:UpdaterPublicationFixture.Events.Add('refresh')
        if($script:UpdaterPublicationFixture.FailStage -eq 'refresh'){throw 'fixture-refresh'}
        return [string]$script:UpdaterPublicationFixture.RemoteMainSha
      } `
      -DeleteDraft {
        $script:UpdaterPublicationFixture.Events.Add('delete')
        if($script:UpdaterPublicationFixture.FailStage -eq 'delete'){throw 'fixture-delete'}
      } `
      -PublishDraft {
        $script:UpdaterPublicationFixture.Events.Add('publish')
        if($script:UpdaterPublicationFixture.FailStage -eq 'publish'){throw 'fixture-publish'}
      }
  }
  catch {
    $errorMessage=$_.Exception.Message
  }

  return [pscustomobject]@{
    Result=$result
    Error=$errorMessage
    Events=(@($script:UpdaterPublicationFixture.Events) -join '|')
  }
}

$sequenceSuccess=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current
Assert-Equal '' $sequenceSuccess.Error 'draft sequence success error'
Assert-Equal $true $sequenceSuccess.Result.Published 'draft sequence success publish'
Assert-Equal 'published' $sequenceSuccess.Result.Reason 'draft sequence success reason'
Assert-Equal 'create|upload|verify|refresh|publish' $sequenceSuccess.Events 'draft sequence success order'

$sequenceStale=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $previous
Assert-Equal '' $sequenceStale.Error 'post-upload stale main error'
Assert-Equal $false $sequenceStale.Result.Published 'post-upload stale main publish'
Assert-Equal 'stale-main-after-upload' $sequenceStale.Result.Reason 'post-upload stale main reason'
Assert-Equal 'create|upload|verify|refresh|delete' $sequenceStale.Events 'post-upload stale main cleanup order'

$script:UpdaterPublicationDriftEvents=New-Object System.Collections.Generic.List[string]
$sequenceIrrelevantDrift=Invoke-UpdaterDraftPublication -ExpectedSourceSha $current `
  -CreateDraft {$script:UpdaterPublicationDriftEvents.Add('create')} `
  -UploadAssets {$script:UpdaterPublicationDriftEvents.Add('upload')} `
  -VerifyDraft {$script:UpdaterPublicationDriftEvents.Add('verify')} `
  -RefreshMain {$script:UpdaterPublicationDriftEvents.Add('refresh'); $previous} `
  -DeleteDraft {$script:UpdaterPublicationDriftEvents.Add('delete')} `
  -PublishDraft {$script:UpdaterPublicationDriftEvents.Add('publish')} `
  -EvaluateRefreshedMain {param($remoteMain) [pscustomobject]@{Publish=$true;Reason='release-inputs-unchanged'}}
Assert-Equal $true $sequenceIrrelevantDrift.Published 'post-upload irrelevant drift publish'
Assert-Equal 'create|upload|verify|refresh|publish' (@($script:UpdaterPublicationDriftEvents) -join '|') 'post-upload irrelevant drift order'

$script:UpdaterPublicationRelevantDriftEvents=New-Object System.Collections.Generic.List[string]
$sequenceRelevantDrift=Invoke-UpdaterDraftPublication -ExpectedSourceSha $current `
  -CreateDraft {$script:UpdaterPublicationRelevantDriftEvents.Add('create')} `
  -UploadAssets {$script:UpdaterPublicationRelevantDriftEvents.Add('upload')} `
  -VerifyDraft {$script:UpdaterPublicationRelevantDriftEvents.Add('verify')} `
  -RefreshMain {$script:UpdaterPublicationRelevantDriftEvents.Add('refresh'); $previous} `
  -DeleteDraft {$script:UpdaterPublicationRelevantDriftEvents.Add('delete')} `
  -PublishDraft {$script:UpdaterPublicationRelevantDriftEvents.Add('publish')} `
  -EvaluateRefreshedMain {param($remoteMain) [pscustomobject]@{Publish=$false;Reason='stale-main-release-input-change'}}
Assert-Equal $false $sequenceRelevantDrift.Published 'post-upload relevant drift publish'
Assert-Equal 'stale-main-release-input-change' $sequenceRelevantDrift.Reason 'post-upload relevant drift reason'
Assert-Equal 'create|upload|verify|refresh|delete' (@($script:UpdaterPublicationRelevantDriftEvents) -join '|') 'post-upload relevant drift cleanup order'

$sequenceCreateFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current -FailStage 'create'
Assert-Equal 'fixture-create' $sequenceCreateFailure.Error 'draft creation failure propagated'
Assert-Equal 'create' $sequenceCreateFailure.Events 'draft creation ambiguity avoids unsafe cleanup or publish'

$sequenceUploadFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current -FailStage 'upload'
Assert-Equal 'fixture-upload' $sequenceUploadFailure.Error 'upload failure propagated'
Assert-Equal 'create|upload|delete' $sequenceUploadFailure.Events 'upload failure draft cleanup'

$sequenceVerifyFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current -FailStage 'verify'
Assert-Equal 'fixture-verify' $sequenceVerifyFailure.Error 'draft verification failure propagated'
Assert-Equal 'create|upload|verify|delete' $sequenceVerifyFailure.Events 'draft verification failure cleanup'

$sequenceRefreshFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current -FailStage 'refresh'
Assert-Equal 'fixture-refresh' $sequenceRefreshFailure.Error 'final main refresh failure propagated'
Assert-Equal 'create|upload|verify|refresh|delete' $sequenceRefreshFailure.Events 'final main refresh failure cleanup'

$sequenceDeleteFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $previous -FailStage 'delete'
Assert-Equal 'fixture-delete' $sequenceDeleteFailure.Error 'stale draft cleanup failure propagated'
Assert-Equal 'create|upload|verify|refresh|delete' $sequenceDeleteFailure.Events 'stale draft cleanup failure is not retried blindly'

$sequencePublishFailure=Invoke-PublicationSequenceFixture -ExpectedSha $current -RemoteMainSha $current -FailStage 'publish'
Assert-Equal 'fixture-publish' $sequencePublishFailure.Error 'publish failure propagated'
Assert-Equal 'create|upload|verify|refresh|publish' $sequencePublishFailure.Events 'publish failure avoids unsafe automatic deletion'

$noisySequence=Invoke-UpdaterDraftPublication -ExpectedSourceSha $current `
  -CreateDraft {'create-output'} `
  -UploadAssets {'upload-output'} `
  -VerifyDraft {'verify-output'} `
  -RefreshMain {$current} `
  -DeleteDraft {'delete-output'} `
  -PublishDraft {'publish-output'}
Assert-Equal 1 (@($noisySequence).Count) 'publication callback output suppression'
Assert-Equal $true $noisySequence.Published 'publication callback output suppression result'

$script:UpdaterRefreshCleanupCount=0
$multiRefreshError=''
try {
  [void](Invoke-UpdaterDraftPublication -ExpectedSourceSha $current `
    -CreateDraft {} `
    -UploadAssets {} `
    -VerifyDraft {} `
    -RefreshMain {@($current,$previous)} `
    -DeleteDraft {$script:UpdaterRefreshCleanupCount++} `
    -PublishDraft {})
}
catch {
  $multiRefreshError=$_.Exception.Message
}
Assert-Equal 1 $script:UpdaterRefreshCleanupCount 'ambiguous final main refresh cleanup'
Assert-Equal $true ($multiRefreshError -like 'Final updater publication main refresh returned *') 'ambiguous final main refresh rejection'

# Regression for the retry-path propagation race: both the immediate
# post-publication verification and an already-immutable release retry must use
# the authoritative Git REST ref. The one remaining local current-build tag
# check is deliberately the pre-publication orphan-tag refusal.
$publishSource=Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\release\Publish-UpdaterRelease.ps1') -Raw
$restCurrentTagChecks=[regex]::Matches($publishSource,'gh api "repos/\$Repository/git/ref/tags/\$tag"').Count
Assert-Equal 2 $restCurrentTagChecks 'new and existing immutable release REST tag verification'
$localCurrentTagChecks=[regex]::Matches($publishSource,'git show-ref --verify --quiet "refs/tags/\$tag"').Count
Assert-Equal 1 $localCurrentTagChecks 'only orphan-tag refusal uses local current-build tag'
# Source is now PUBLIC: the same canonical repository is its authenticated publisher
# and anonymous updater feed. No second repository can gate publication.
Assert-Equal $false ($publishSource.Contains('Public updater client feed $tag must be published before canonical updater release publication.')) 'no mirror precondition can block standalone source release'
Assert-Equal $true ($publishSource.Contains('Assert-UpdaterReleaseAssets -Release $publishedRelease')) 'canonical publisher checks exact downloaded artifact names, size and SHA-256'
Assert-Equal $true ($publishSource.Contains('Invoke-UpdaterDraftPublication')) 'publication remains atomic and drift guarded'

$repoRoot=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$releaseWorkflowPath=Join-Path $repoRoot '.github\workflows\windows-release-gate.yml'
$releaseWorkflow=Get-Content -LiteralPath $releaseWorkflowPath -Raw
$releaseStep=$releaseWorkflow.IndexOf('.\scripts\release\Publish-UpdaterRelease.ps1')
$freshnessIndex=$releaseWorkflow.IndexOf('Confirm release source is still canonical main')
$intentIndex=$releaseWorkflow.IndexOf('Resolve updater release intent')
$bootstrapIndex=$releaseWorkflow.IndexOf('Install verified GitHub CLI for publication')
$provenanceIndex=$releaseWorkflow.IndexOf('Verify release artifact provenance')
if($releaseStep -lt 0){throw 'Canonical main updater publisher is missing.'}
if($freshnessIndex -lt 0 -or $freshnessIndex -ge $intentIndex -or $intentIndex -ge $bootstrapIndex -or $bootstrapIndex -ge $releaseStep){
  throw 'Exact main freshness, intent, verified CLI and release publication must run in order.'
}
if($provenanceIndex -le $bootstrapIndex -or $provenanceIndex -ge $releaseStep){
  throw 'GitHub provenance validation must precede release publication.'
}
foreach($forbidden in @('Publish-PublicUpdaterRelease.ps1','Publish-PublicReleaseProvenance.ps1','MHW_PUBLIC_RELEASE_TOKEN','public_updater_release','Verify public and canonical updater release parity','Reconcile public release provenance index')){
  Assert-Equal $false ($releaseWorkflow.Contains($forbidden)) "legacy mirror dependency removed: $forbidden"
}
Assert-Equal $true ($releaseWorkflow.Contains('id: release_freshness')) 'exact head freshness gate exists'
Assert-Equal $true ($releaseWorkflow.Contains('id: release_intent')) 'semantic version intent exists'
Assert-Equal $true ($releaseWorkflow.Contains('force_publish:')) 'explicit force publish remains supported'
Assert-Equal $true ($releaseWorkflow.Contains('Get-UpdaterReleaseIntentDecision')) 'semantic version gate still in force'
Assert-Equal $true ($releaseWorkflow.Contains('actions/setup-dotnet@26b0ec14cb23fa6904739307f278c14f94c95bf1 # v5')) 'trusted .NET SDK pin intact'
Assert-Equal $true ($releaseWorkflow.Contains('global-json-file: global.json')) 'exact SDK from global.json'
Assert-Equal $true ($releaseWorkflow.Contains('Assert-PinnedDotNetSdk.ps1')) 'SDK validator kept'
Assert-Equal $true ($releaseWorkflow.Contains('/git/ref/heads/main')) 'exact main read retained'
Assert-Equal $true ($releaseWorkflow.Contains('[string]::Equals($remoteMain,$env:GITHUB_SHA')) 'source freshness equality retained'
$freshnessGuards=[regex]::Matches($releaseWorkflow,"steps\.release_freshness\.outputs\.publish == 'true'").Count
Assert-Equal 3 $freshnessGuards 'intent, provenance-subject and canonical publish require same source'
Assert-Equal $true ([regex]::IsMatch($releaseWorkflow,'group:\s*windows-release-main\s+cancel-in-progress:\s*false')) 'release publication transaction is noncancellable'
$subjectIndex=$releaseWorkflow.IndexOf('Resolve release artifact provenance subject')
$attestIndex=$releaseWorkflow.IndexOf('Attest release artifact provenance')
$verifyAttestationIndex=$releaseWorkflow.IndexOf('Verify release artifact provenance')
if($subjectIndex -le $freshnessIndex -or $attestIndex -le $subjectIndex -or $verifyAttestationIndex -le $attestIndex){
  throw 'Build artifact provenance generation and verification ordering regressed.'
}
Assert-Equal $true ($releaseWorkflow.Contains('id-token: write')) 'release attestation OIDC permission'
Assert-Equal $true ($releaseWorkflow.Contains('attestations: write')) 'release attestation persistence permission'
Assert-Equal $true ($releaseWorkflow.Contains('actions/attest@1e69f48acb82d1966a394da916b4c1698aa569d6 # v4.2.2')) 'attestation action immutable pin'
Assert-Equal $true ($releaseWorkflow.Contains('subject-name: ${{ steps.release_artifact.outputs.artifact_name }}')) 'attestation ties exact artifact name'
Assert-Equal $true ($releaseWorkflow.Contains('subject-digest: ${{ steps.release_artifact.outputs.artifact_digest }}')) 'attestation ties exact artifact digest'
Assert-Equal $true ($releaseWorkflow.Contains('gh attestation verify $artifactPath --repo $env:GITHUB_REPOSITORY')) 'attestation independently verified'
Assert-Equal $true ($releaseWorkflow.Contains('Get-FileHash -LiteralPath $artifactPath -Algorithm SHA256')) 'compute real artifact digest'
Assert-Equal $true ($releaseWorkflow.Contains('Release provenance artifact digest mismatch')) 'digest mismatch fails release'

$clientProtocol=Get-Content -LiteralPath (Join-Path $repoRoot 'src\MhwModManager.Updater\UpdateModels.cs') -Raw
Assert-Equal $true ($clientProtocol.Contains('public const string PublicReleaseRepository = "fengie/Heaven-Mod_Manager";')) 'clients use canonical public repo'
Assert-Equal $true ($clientProtocol.Contains('public const string ProductId = "fengie/mhw-mods:MHW-Manual-Mod-Manager";')) 'signed historical product identity remains'
Assert-Equal $true ($clientProtocol.Contains('public const string CredentialTarget = "MhwModManager/GitHubUpdater/fengie/mhw-mods";')) 'old installed credential target remains'

$publicationFreshnessGuards=[regex]::Matches($releaseWorkflow,"steps\.release_intent\.outputs\.publish == 'true'").Count
Assert-Equal 3 $publicationFreshnessGuards 'artifact identity, optional attestation and canonical publication require positive release intent'

$installedE2EWorkflowPath=Join-Path $repoRoot '.github\workflows\updater-installed-client-e2e.yml'
$installedE2EWorkflow=Get-Content -LiteralPath $installedE2EWorkflowPath -Raw
Assert-Equal $true ($installedE2EWorkflow.Contains('classify-workflow-run:')) 'installed-client E2E upstream classifier job'
Assert-Equal $true ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?runs-on: \[self-hosted, Windows, X64, mhw-mods\]')) 'installed-client E2E classifier uses known-good self-hosted Windows runner'
Assert-Equal $true ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?shell:\s*powershell')) 'installed-client E2E classifier uses runner-supported Windows PowerShell'
Assert-Equal $false ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?shell:\s*pwsh')) 'installed-client E2E classifier does not require unavailable pwsh'
Assert-Equal $true ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?shell:\s*powershell')) 'installed-client E2E classifier uses runner-supported Windows PowerShell'
Assert-Equal $false ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?shell:\s*pwsh')) 'installed-client E2E classifier does not require unavailable pwsh'
Assert-Equal $true ($installedE2EWorkflow.Contains('ref: main')) 'installed-client E2E classifier loads policy from canonical main rather than the possibly older upstream source'
Assert-Equal $true ([regex]::IsMatch($installedE2EWorkflow,'classify-workflow-run:[\s\S]*?permissions:\s*contents:\s*read')) 'installed-client E2E classifier is read-only'
Assert-Equal $true ($installedE2EWorkflow.Contains('Get-UpdaterInstalledClientE2EDecision')) 'installed-client E2E workflow calls shared classification policy'
Assert-Equal $true ($installedE2EWorkflow.Contains('Get-UpdaterReleaseIntentDecision')) 'installed-client E2E classifies same-version intentional nonpublication'
Assert-Equal $true ($installedE2EWorkflow.Contains('-SameVersionReleaseFound $sameVersionReleaseFound')) 'installed-client E2E passes same-version classification to shared policy'
Assert-Equal $true ($installedE2EWorkflow.Contains('actions/setup-dotnet@26b0ec14cb23fa6904739307f278c14f94c95bf1 # v5')) 'installed-client E2E SDK setup immutable pin'
Assert-Equal $true ($installedE2EWorkflow.Contains('global-json-file: global.json')) 'installed-client E2E SDK derives from global.json'
Assert-Equal $true ($installedE2EWorkflow.Contains('/git/ref/heads/main')) 'installed-client E2E classifier reads canonical main'
Assert-Equal $true ($installedE2EWorkflow.Contains('/compare/$env:SOURCE_SHA...$remoteMain')) 'installed-client E2E classifier verifies canonical ancestry'
Assert-Equal $true ($installedE2EWorkflow.Contains('needs: classify-workflow-run')) 'installed-client E2E heavy job depends on classifier'
Assert-Equal $true ($installedE2EWorkflow.Contains("needs.classify-workflow-run.outputs.run_e2e == 'true'")) 'installed-client E2E heavy job requires explicit eligibility'
Assert-Equal $true ($installedE2EWorkflow.Contains("needs.classify-workflow-run.result == 'success'")) 'installed-client E2E heavy job fails closed on classifier failure'
Assert-Equal $true ($installedE2EWorkflow.Contains('name: updater-installed-client-e2e-${{ env.MHW_E2E_SOURCE_SHA }}')) 'installed-client E2E artifact name binds to the tested source SHA'

Assert-Equal $true ($installedE2EWorkflow.Contains('ConvertTo-UpdaterInstalledClientDurableEvidenceJson')) 'installed-client E2E persistence projects raw runtime evidence through durable allowlist'
Assert-Equal $true ($installedE2EWorkflow.Contains('=== DURABLE_EVIDENCE.JSON ===')) 'installed-client E2E closure labels durable evidence'
Assert-Equal $false ($installedE2EWorkflow.Contains("'=== EVIDENCE.JSON ==='")) 'installed-client E2E closure never embeds raw evidence JSON'
Assert-Equal $true ($installedE2EWorkflow.Contains('evidence_sha256=')) 'installed-client E2E closure preserves compatible raw artifact hash header without raw artifact contents'
Assert-Equal $false ($installedE2EWorkflow.Contains('(''runner_os='' + $env:RUNNER_OS)')) 'installed-client E2E closure excludes runner OS environment metadata'
Assert-Equal $false ($installedE2EWorkflow.Contains('(''runner_arch='' + $env:RUNNER_ARCH)')) 'installed-client E2E closure excludes runner architecture environment metadata'
Assert-Equal $false ($installedE2EWorkflow.Contains('(''dotnet_sdk='' + (& dotnet --version))')) 'installed-client E2E closure excludes runner SDK environment metadata'
Assert-Equal $true ($installedE2EWorkflow.Contains('-ExpectedTargetSourceSha $env:MHW_E2E_SOURCE_SHA')) 'installed-client E2E durable projection binds to exact tested source SHA'

Assert-Equal $false ($installedE2EWorkflow.Contains('name: updater-installed-client-e2e-${{ github.sha }}')) 'installed-client E2E artifact name must not bind to the later workflow/evidence commit'
Assert-Equal $true ($installedE2EWorkflow.Contains('git rev-parse --is-shallow-repository')) 'installed-client E2E persistence detects shallow checkout history'
Assert-Equal $true ($installedE2EWorkflow.Contains('git fetch --no-tags --prune --unshallow origin $mainRefSpec')) 'installed-client E2E persistence unshallows canonical main history'
Assert-Equal $true ($installedE2EWorkflow.Contains("'+refs/heads/main:refs/remotes/origin/main'")) 'installed-client E2E persistence refreshes the canonical remote-tracking main ref explicitly'
$persistenceIndex=$installedE2EWorkflow.IndexOf('Persist successful installed-client E2E evidence')
$unshallowIndex=$installedE2EWorkflow.IndexOf('git fetch --no-tags --prune --unshallow origin $mainRefSpec',$persistenceIndex)
$ancestorIndex=$installedE2EWorkflow.IndexOf('git merge-base --is-ancestor $env:MHW_E2E_SOURCE_SHA $remoteMain',$persistenceIndex)
if($persistenceIndex -lt 0 -or $unshallowIndex -lt 0 -or $ancestorIndex -lt 0 -or $unshallowIndex -ge $ancestorIndex){
  throw 'Installed-client E2E persistence must restore complete canonical-main history before ancestry classification.'
}
$classifierIndex=$installedE2EWorkflow.IndexOf('classify-workflow-run:')
$restoreIndex=$installedE2EWorkflow.IndexOf('Restore integration test project')
if($classifierIndex -lt 0 -or $restoreIndex -lt 0 -or $classifierIndex -ge $restoreIndex){
  throw 'Installed-client E2E eligibility classification must precede expensive restore/build work.'
}


# Keep the release receipts and text logs while limiting routine binary diagnostics.
$excludePassingBinlogs = "`${{ job.status == 'success' && github.event_name != 'workflow_dispatch' && '!BuildLogs/**/*.binlog' || '' }}"
foreach ($workflowName in 'windows-release-gate.yml', 'updater-publication-pr-gate.yml') {
  $workflowText = Get-Content -LiteralPath (Join-Path $repoRoot ".github/workflows/$workflowName") -Raw
  $uploadStep = [regex]::Match($workflowText, '(?ms)^      - name: Preserve [^\r\n]+evidence\r?\n.*?(?=^      - name:|\z)').Value
  Assert-Equal $true ($uploadStep.Contains($excludePassingBinlogs)) "$workflowName omits binary logs only on routine success"
  foreach ($preserved in 'if: always()', 'retention-days: 3', 'BuildLogs/**', 'artifacts/**/*.json',
      'release/**/*.json', '.verification/function-status.json', '.verification/stage-status.json', 'MHW-DEBUG-ALL.log') {
    Assert-Equal $true ($uploadStep.Contains($preserved)) "$workflowName retains $preserved"
  }
}

# Protected main requires PR-only evidence promotion. A green verification,
# signed release or E2E result is not authority to push directly to main.
Assert-Equal $false ($releaseWorkflow.Contains('git push origin HEAD:main')) 'Windows release evidence never directly pushes protected main'
Assert-Equal $true ($releaseWorkflow.Contains('Publish-VerificationCheckpoint -Checkpoint $checkpoint')) 'Windows release stages evidence under a bounded PR-only ref'
Assert-Equal $true ($releaseWorkflow.Contains('EVIDENCE_PENDING_PR')) 'Windows release reports source evidence awaiting enforced PR admission'
Assert-Equal $false ($releaseWorkflow.Contains('Persist hosted Windows verification evidence [skip ci]')) 'Evidence PR must not suppress its required checks'
Assert-Equal $true ($releaseWorkflow.Contains('(''verification_report_sha256='' + $verificationHash)')) 'Release closure retains only digest of runner verification report'
Assert-Equal $true ($releaseWorkflow.Contains('(''release_build_report_sha256='' + $buildHash)')) 'Release closure retains only digest of runner build report'
Assert-Equal $true ($releaseWorkflow.Contains('(''release_artifact_sha256='' + [string]$manifest.sha256)')) 'Release closure binds exact verified package digest'
Assert-Equal $true ($releaseWorkflow.Contains('if (-not $overall.Success)')) 'Release closure refuses nonpassing verification summaries'
Assert-Equal $false ($releaseWorkflow.Contains('(Get-Content -LiteralPath $verify.FullName -Raw)')) 'Release closure does not embed raw runner/user paths in public evidence'
Assert-Equal $false ($installedE2EWorkflow.Contains('git push origin HEAD:main')) 'Updater installed E2E never directly pushes protected main'
Assert-Equal $true ($installedE2EWorkflow.Contains('Publish-VerificationCheckpoint -Checkpoint $checkpoint')) 'Updater installed E2E stages durable evidence under a bounded PR ref'
Assert-Equal $true ($installedE2EWorkflow.Contains('EVIDENCE_PENDING_PR')) 'Updater installed E2E reports source evidence awaiting enforced PR admission'

foreach ($workflow in @($releaseWorkflow,$installedE2EWorkflow)) {
    Assert-Equal $true ($workflow.Contains('[evidence-only]'' -m $checkpoint.Message')) 'Durable recovery metadata is part of the evidence commit'
    Assert-Equal $false ($workflow -match '(?m)^\s*git push\b') 'Evidence uses only the guarded publisher'
}

# Keep provider faults deterministic and forbid network calls during policy tests.
& {
    . (Join-Path $repoRoot 'scripts/release/Publish-VerificationCheckpoint.ps1')
    $head = 'a'*40
    $parent = 'b'*40
    $branch = 'verification/windows-v8.8.119-run-44630530978'
    $ref = "refs/heads/$branch"
    $checkpoint = [pscustomobject]@{Branch=$branch; Parent=$parent; Message='fixture'}
    $fake = @{pushes=0; remote=$null; loseResponse=$true}
    function git {
        Set-Variable -Scope 1 -Name LASTEXITCODE -Value 0
        switch ($args[0]) {
            'rev-parse' { return 'a'*40 }
            'show' {
                if ($args[2] -eq '--format=%P') { return 'b'*40 }
                Assert-Equal '--pretty=format:%b' $args[2] 'No extra record terminator'
                return 'fixture'
            }
            'ls-remote' { if ($fake.remote) { return "$($fake.remote)`t$ref" } }
            'push' {
                Assert-Equal "push --no-follow-tags --recurse-submodules=no --force-with-lease=${ref}: origin ${head}:$ref" ($args -join ' ') 'Only an absent evidence ref may be created'
                $fake.pushes++
                if (!$fake.remote) { $fake.remote=$head }
                if ($fake.loseResponse) { Set-Variable -Scope 1 -Name LASTEXITCODE -Value 1 }
            }
            default { throw 'Unexpected provider call.' }
        }
    }
    Assert-Equal $head (Publish-VerificationCheckpoint $checkpoint) 'Lost response recovered from exact readback'
    Assert-Equal $head (Publish-VerificationCheckpoint $checkpoint) 'Same checkpoint reused'
    $fake.remote=$parent
    $held=$false
    try { Publish-VerificationCheckpoint $checkpoint } catch { $held=$_.Exception.Message.StartsWith('Preserve existing') }
    Assert-Equal $true $held 'Even an ancestor is preserved'
    Assert-Equal 1 $fake.pushes 'No repeat or overwrite'
}

Write-Host 'PASS: updater release publication policy' -ForegroundColor Green
