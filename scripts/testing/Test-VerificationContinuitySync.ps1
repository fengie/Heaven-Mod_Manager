param([string]$Root)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if([string]::IsNullOrWhiteSpace($Root)){$Root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path}else{$Root=(Resolve-Path -LiteralPath $Root).Path}

$fixture=Join-Path ([IO.Path]::GetTempPath()) ('mhw-verification-continuity-'+[Guid]::NewGuid().ToString('N'))
$source='0123456789abcdef0123456789abcdef01234567'
$run='47034908194'
try{
    New-Item -ItemType Directory -Force -Path (Join-Path $fixture '_AGENT_CONTEXT\EVIDENCE') | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $fixture 'scripts\release') | Out-Null
    Copy-Item -LiteralPath (Join-Path $Root 'scripts\release\Sync-VerificationContinuity.ps1') -Destination (Join-Path $fixture 'scripts\release\Sync-VerificationContinuity.ps1')

    Set-Content -LiteralPath (Join-Path $fixture 'VERSION.txt') -Value '9.9.9' -Encoding utf8
    @'
{
  "formatVersion": 1,
  "currentVersion": "9.9.9",
  "status": "v9.9.9-source-merged-release-publication-pending",
  "verificationAppliesToCommit": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "lastClosedVerificationCommit": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "lastClosedVerificationRun": "predecessor",
  "lastClosedVerification": {
    "sourceSha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "updaterBuild": 899,
    "installedClientE2ERun": 47034908193
  },
  "verificationScopeNote": "predecessor",
  "nextMilestone": "predecessor",
  "nextRequiredAction": "predecessor"
}
'@ | Set-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_REVISION.json') -Encoding utf8
    @'
# v9.9.9 test — canonical state

Canonical state belongs to `fengie/Heaven-Mod_Manager@main`. The latest verified publication is v9.9.8.

Final union review, hosted gates and release remain open. Preserve the original ownership hold.

## Verification boundary

Predecessor evidence only.

## Remaining independent work

- test
'@ | Set-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_STATE.md') -Encoding utf8
    @'
# v9.9.9 test — canonical handoff

Canonical source: stale release source 8888.
Canonical pre-release source: v9.9.9 not yet published.

The latest verified publication is v9.9.8 [updater-main-998](https://example.invalid/998).

The latest verified release is [updater-main-998](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-998) from source `aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa`.

Verify and publish v9.9.9 through the normal updater. Then verify hosted confirmation and rollback and check the packaged changes on Heaven2.

Last released product source: v9.9.8. Do not describe v9.9.9 as released. Keep the exact held-copy acceptance open.

**Mandatory recursive continuity:** The successor must preserve and propagate the protocol to the next agent.

## Verification boundary

Predecessor evidence only.

## Unresolved risks and next work

- Historical release v9.9.8 remains available for rollback.
- The latest verified release is [updater-main-998](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-998) in this historical record.
'@ | Set-Content -LiteralPath (Join-Path $fixture 'NEXT-AGENT-START-HERE.md') -Encoding utf8
    @'
# Current engineering next steps

## Current delivery candidate: v9.9.9

1. Finish review and publish through the normal path.
2. Preserve independently unverified H2 receiving, the held-copy criterion and original ownership hold.

## Current release acceptance

- Stale v9.9.8 published status; must be replaced.

## Persistent product acceptance

- Preserve unrelated testing, installed-user data, and next-agent continuity.
'@ | Set-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\NEXT_STEPS.md') -Encoding utf8

    $evidenceRelative='_AGENT_CONTEXT/EVIDENCE/v9.9.9-heaven-windows-closure.log'
    @"
MHW Manual Mod Manager v9.9.9 Heaven Windows closure
source_sha=$source
run_id=$run
runner_os=Windows
release_artifact_sha256=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa

=== VERIFICATION REPORT ===
Overall: **PASS** - 26 passed / 0 failed
"@ | Set-Content -LiteralPath (Join-Path $fixture ($evidenceRelative.Replace([char]47,[char]92))) -Encoding utf8

    # Invalid projections must fail before touching ANY continuity surface.
    $projectionPaths=@('_AGENT_CONTEXT\CURRENT_REVISION.json','_AGENT_CONTEXT\CURRENT_STATE.md','NEXT-AGENT-START-HERE.md','_AGENT_CONTEXT\NEXT_STEPS.md')
    function Assert-RejectedProjection([string]$Relative,[string]$InvalidText,[string]$ExpectedMessage){
        $original=@{}
        foreach($p in $projectionPaths){$original[$p]=[IO.File]::ReadAllBytes((Join-Path $fixture $p))}
        try{
            [IO.File]::WriteAllText((Join-Path $fixture $Relative),$InvalidText,(New-Object Text.UTF8Encoding($false)))
            $before=@{}
            foreach($p in $projectionPaths){$before[$p]=[IO.File]::ReadAllBytes((Join-Path $fixture $p))}
            $rejection=$null
            try{& (Join-Path $fixture 'scripts\release\Sync-VerificationContinuity.ps1') -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative *> $null}
            catch{$rejection=$_.Exception.Message}
            if($null -eq $rejection -or -not $rejection.Contains($ExpectedMessage)){throw "Sync regression: expected projection refusal '$ExpectedMessage', observed '$rejection'."}
            foreach($p in $projectionPaths){
                if(-not [Linq.Enumerable]::SequenceEqual([byte[]]$before[$p],[byte[]][IO.File]::ReadAllBytes((Join-Path $fixture $p)))){
                    throw "Sync regression: rejected projection modified $p."
                }
            }
        }finally{
            foreach($p in $projectionPaths){[IO.File]::WriteAllBytes((Join-Path $fixture $p),[byte[]]$original[$p])}
        }
    }
    $fixtureHandoff=Get-Content -LiteralPath (Join-Path $fixture 'NEXT-AGENT-START-HERE.md') -Raw -Encoding UTF8
    $fixtureState=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_STATE.md') -Raw -Encoding UTF8
    $fixtureSteps=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\NEXT_STEPS.md') -Raw -Encoding UTF8
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' ($fixtureHandoff.Replace('## Verification boundary','## Missing verification')) 'exactly one bounded Verification boundary section'
    Assert-RejectedProjection '_AGENT_CONTEXT\CURRENT_STATE.md' ($fixtureState.Replace('# v9.9.9 test','# Wrong version')) 'missing its current-version release heading'
    Assert-RejectedProjection '_AGENT_CONTEXT\NEXT_STEPS.md' ($fixtureSteps+"`n## Current release acceptance`n`nDuplicate.`n") 'exactly one bounded Current release acceptance section'
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' ($fixtureHandoff+"`n"+([string][char]0x754c*2500)) 'Projected startup handoff'
    $unclosed=$fixtureHandoff.Replace('## Verification boundary',"<!-- BEGIN RELEASE PREPARATION NOTES -->`nUnclosed.`n`n## Verification boundary")
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' $unclosed 'Malformed or duplicate release preparation archive'
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' ($fixtureHandoff.Replace('**Mandatory recursive continuity:**','**Missing continuity marker:**')) 'exactly one mandatory recursive continuity paragraph'
    $extraContinuity=$fixtureHandoff.Replace('## Verification boundary',"**Mandatory recursive continuity:** Duplicate.`n`n## Verification boundary")
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' $extraContinuity 'exactly one mandatory recursive continuity paragraph'
    # The Git checkout may expand LF to CRLF. Exercise a sub-budget LF input
    # with enough preserved line breaks that its projected Windows bytes exceed 7000.
    $manyLines=([regex]::Replace($fixtureHandoff,'\r\n|\r|\n',"`n"))+"`n"+("x`n"*1500)
    $padding=6500-[Text.Encoding]::UTF8.GetByteCount($manyLines)
    if($padding -lt 1){throw 'Sync regression: unexpected fixture size for Windows byte-budget case.'}
    $lfOnly=$manyLines+('x'*$padding)+"`n"
    if([Text.Encoding]::UTF8.GetByteCount($lfOnly) -ge 7000){throw 'Sync regression: LF fixture must start below the cap.'}
    Assert-RejectedProjection 'NEXT-AGENT-START-HERE.md' $lfOnly 'Projected startup handoff'

    & (Join-Path $fixture 'scripts\release\Sync-VerificationContinuity.ps1') -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative

    $revision=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_REVISION.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if([string]$revision.verificationAppliesToCommit -ne $source){throw 'Sync regression: verificationAppliesToCommit was not advanced.'}
    if([string]$revision.lastClosedVerificationCommit -ne $source){throw 'Sync regression: lastClosedVerificationCommit was not advanced.'}
    if([long]$revision.lastClosedWindowsVerification.runId -ne [long]$run){throw 'Sync regression: run ID was not projected.'}
    foreach($relative in @('_AGENT_CONTEXT\CURRENT_STATE.md','NEXT-AGENT-START-HERE.md')){
        $text=Get-Content -LiteralPath (Join-Path $fixture $relative) -Raw -Encoding UTF8
        if(-not $text.Contains($source) -or -not $text.Contains($run)){throw "Sync regression: $relative does not carry exact source/run."}
        if($text -match '(?i)predecessor evidence only'){throw "Sync regression: $relative retained stale verification prose."}
        if($text -match '(?m)^(?:Canonical state belongs to|The latest verified publication is v9\.9\.8|The latest verified release is \[updater-main-998\])'){
            throw "Sync regression: $relative retained a legacy current-release claim."
        }
    }

    $handoffPrepub=Get-Content -LiteralPath (Join-Path $fixture 'NEXT-AGENT-START-HERE.md') -Raw -Encoding UTF8
    $stepsPrepub=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\NEXT_STEPS.md') -Raw -Encoding UTF8
    if(-not $handoffPrepub.Contains('Historical release v9.9.8 remains available for rollback.')){
        throw 'Sync regression: historical release text was removed from outside the preamble.'
    }
    if(-not $handoffPrepub.Contains('- The latest verified release is [updater-main-998]')){
        throw 'Sync regression: predecessor release link was removed from outside the preamble.'
    }
    if($handoffPrepub -match '(?m)^Verify and publish v9\.9\.9 through the normal updater\.'){
        throw 'Sync regression: stale preamble action competes with the canonical release acceptance section.'
    }
    if($null -ne $revision.PSObject.Properties['lastClosedVerification']){
        throw 'Sync regression: previous-source updater rollback pointer survived exact-source verification.'
    }
    if($handoffPrepub -match 'Canonical pre-release source:' -or $handoffPrepub -match 'not yet published'){
        throw 'Sync regression: obsolete release-candidate preamble survived source verification.'
    }
    if($stepsPrepub -notmatch 'NOT VERIFIED' -or $stepsPrepub -match 'Stale v9\.9\.8'){
        throw 'Sync regression: current NEXT_STEPS was not reset on source-only verification.'
    }
    if($stepsPrepub -notmatch '## Persistent product acceptance'){
        throw 'Sync regression: unrelated next actions were destroyed.'
    }

    $evidencePath=Join-Path $fixture ($evidenceRelative.Replace([char]47,[char]92))
    $bad=(Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8) -replace "source_sha=$source",'source_sha=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
    Set-Content -LiteralPath $evidencePath -Value $bad -Encoding utf8
    $rejected=$false
    try{& (Join-Path $fixture 'scripts\release\Sync-VerificationContinuity.ps1') -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative *> $null}catch{$rejected=$true}
    if(-not $rejected){throw 'Sync regression: mismatched evidence source was accepted.'}


    # The first pass supplied no trusted GitHub release. A green Windows build is
    # not sufficient evidence of a public, immutable, source-matching release.
    if([string]$revision.status -ne 'v9.9.9-source-verified-publication-unverified'){
        throw 'Sync regression: source verification falsely inherited a candidate/published status.'
    }

    # Restore the exact 0-failure input after the rejection fixture.
    Set-Content -LiteralPath $evidencePath -Value ($bad -replace 'source_sha=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb',("source_sha="+$source)) -Encoding utf8

    $artifacts=Join-Path $fixture 'artifacts'
    New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
    $zipHash='a'*64
    $productManifest=[ordered]@{
        productVersion='9.9.9'
        sourceSha=$source
        buildNumber=900
        artifactName='MHW-Manual-Mod-Manager-v9.9.9-win-x64.zip'
        artifactSize=8000
        sha256=$zipHash
    }
    $manifestPath=Join-Path $artifacts 'update-manifest.json'
    [IO.File]::WriteAllText($manifestPath,($productManifest | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
    $manifestHash=(Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestSize=(Get-Item -LiteralPath $manifestPath).Length

    $published=[ordered]@{
        tag_name='updater-main-900'
        target_commitish=$source
        immutable=$true
        draft=$false
        prerelease=$false
        assets=@(
            [ordered]@{name=$productManifest.artifactName;size=8000;digest=("sha256:"+$zipHash)}
            [ordered]@{name='update-manifest.json';size=$manifestSize;digest=("sha256:"+$manifestHash)}
        )
    }
    $tagRef=[ordered]@{
        ref='refs/tags/updater-main-900'
        object=[ordered]@{type='commit';sha=$source}
    }
    $releasePath=Join-Path $fixture 'published-release.json'
    $tagPath=Join-Path $fixture 'published-tag-ref.json'
    [IO.File]::WriteAllText($releasePath,($published | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))
    [IO.File]::WriteAllText($tagPath,($tagRef | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
    $sync=Join-Path $fixture 'scripts\release\Sync-VerificationContinuity.ps1'
    & $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath

    $verified=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_REVISION.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if([string]$verified.status -ne 'v9.9.9-immutable-release-published'){throw 'Sync regression: verified release was not marked as published.'}
    if([string]$verified.publishedRelease.tag -ne 'updater-main-900' -or
       [string]$verified.publishedRelease.sourceSha -ne $source -or
       [string]$verified.publishedRelease.artifactSha256 -ne $zipHash -or
       [string]$verified.publishedRelease.manifestSha256 -ne $manifestHash){
        throw 'Sync regression: current source-bound immutable publication receipt is incomplete.'
    }
    foreach($rel in @('_AGENT_CONTEXT\CURRENT_STATE.md','NEXT-AGENT-START-HERE.md')){
        $txt=Get-Content -LiteralPath (Join-Path $fixture $rel) -Raw -Encoding UTF8
        if($txt -notmatch 'updater-main-900' -or $txt -notmatch [regex]::Escape($source) -or $txt -match '(?im)^# v9\.9\.9 .*candidate'){
            throw "Sync regression: $rel kept stale candidate prose after publication."
        }
        if($txt -notmatch '## (?:Remaining independent work|Unresolved risks and next work)'){
            throw "Sync regression: $rel destroyed unrelated/historical work."
        }
    }

    $publishedSteps=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\NEXT_STEPS.md') -Raw -Encoding UTF8
    $publishedHandoff=Get-Content -LiteralPath (Join-Path $fixture 'NEXT-AGENT-START-HERE.md') -Raw -Encoding UTF8
    $publishedState=Get-Content -LiteralPath (Join-Path $fixture '_AGENT_CONTEXT\CURRENT_STATE.md') -Raw -Encoding UTF8
    function Get-ActiveProjectionText([string]$Text) {
        $inside=$false
        $active=[Collections.Generic.List[string]]::new()
        foreach($line in [regex]::Split($Text,'\r?\n')) {
            if($line -ceq '<!-- BEGIN RELEASE PREPARATION NOTES -->') {
                if($inside){throw 'Sync regression: nested preparation archive.'}
                $inside=$true
            } elseif($line -ceq '<!-- END RELEASE PREPARATION NOTES -->') {
                if(-not $inside){throw 'Sync regression: unmatched preparation archive close.'}
                $inside=$false
            } elseif(-not $inside){$active.Add($line)}
        }
        if($inside){throw 'Sync regression: unclosed preparation archive.'}
        return ($active -join "`n")
    }
    foreach($text in @($publishedState,$publishedHandoff,$publishedSteps)) {
        $active=Get-ActiveProjectionText $text
        if($active -match 'Final union review, hosted gates and release remain open|Last released product source: v9\.9\.8|Do not describe v9\.9\.9 as released|## Current delivery candidate:|Finish review and publish through the normal path') {
            throw 'Sync regression: inherited preparation instructions remain active after verified publication.'
        }
    }
    if(-not $publishedState.Contains('Preserve the original ownership hold.') -or
       -not $publishedHandoff.Contains('Keep the exact held-copy acceptance open.') -or
       -not $publishedSteps.Contains('Preserve independently unverified H2 receiving, the held-copy criterion and original ownership hold.') -or
       (Get-ActiveProjectionText $publishedHandoff) -notmatch 'The successor must preserve and propagate') {
        throw 'Sync regression: preparation context, unresolved obligations or active recursive continuity were lost.'
    }
    if(-not $publishedState.Contains($zipHash) -or -not $publishedState.Contains($manifestHash)){
        throw 'Sync regression: canonical state lost exact publication artifact hashes.'
    }
    if(-not $publishedHandoff.Contains('(_AGENT_CONTEXT/CURRENT_REVISION.json)') -or
       $publishedHandoff.Contains($zipHash) -or $publishedHandoff.Contains($manifestHash)){
        throw 'Sync regression: startup handoff must link to the receipt for artifact hashes.'
    }
    if($publishedHandoff -match 'Canonical pre-release source:' -or $publishedHandoff -match 'not yet published' -or
       ([regex]::Matches($publishedHandoff,'(?m)^Canonical (?:source|state):')).Count -ne 1 -or
       $publishedHandoff -notmatch 'The successor must preserve and propagate'){
        throw 'Sync regression: canonical handoff identity is duplicated/stale or successor propagation was lost.'
    }
    if($publishedSteps -notmatch 'updater-main-900' -or $publishedSteps -notmatch [regex]::Escape($source) -or
       $publishedSteps -notmatch '## Persistent product acceptance' -or $publishedSteps -match 'Stale v9\.9\.8'){
        throw 'Sync regression: bounded current-release next steps are stale or lost.'
    }

    # A receiving section may be below the replaceable acceptance section,
    # including at EOF. Neither promotion nor a repeat may absorb its archive.
    $nextStepsFile=Join-Path $fixture '_AGENT_CONTEXT\NEXT_STEPS.md'
    foreach($suffix in @("## Persistent product acceptance`n`nKeep unrelated work.`n",'')) {
        $variant="# Next actions`n`n## Current release acceptance`n`nReplace this receipt.`n`n## Current physical receiving: v9.9.9`n`nPublish through the normal path.`nH2_RECEIVING_HOLD: verify DPI, workarea, scrolling, footer, keyboard and disposable settings; preserve original owner hold.`n`n"+$suffix
        [IO.File]::WriteAllText($nextStepsFile,$variant,(New-Object Text.UTF8Encoding($false)))
        $firstProjection=$null
        foreach($pass in 1..2) {
            & $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath
            $receiving=Get-Content -LiteralPath $nextStepsFile -Raw -Encoding UTF8
            $active=Get-ActiveProjectionText $receiving
            if(-not $receiving.Contains('H2_RECEIVING_HOLD: verify DPI, workarea, scrolling, footer, keyboard and disposable settings; preserve original owner hold.') -or
               $active.Contains('Publish through the normal path.') -or
               -not $active.Contains('Unresolved receiving, recovery and ownership obligations')) {
                throw 'Sync regression: lower receiving criteria were lost or their current acceptance pointer is missing.'
            }
            if($pass -eq 1){$firstProjection=$receiving}
            elseif($receiving -cne $firstProjection){throw 'Sync regression: lower receiving archive changed on repeated publication.'}
        }
    }
    [IO.File]::WriteAllText($nextStepsFile,$publishedSteps,(New-Object Text.UTF8Encoding($false)))

    $revisionFile=Join-Path $fixture '_AGENT_CONTEXT\CURRENT_REVISION.json'
    $currentRollback=[pscustomobject]@{sourceSha=$source;updaterBuild=900;installedClientE2ERun=47034908195}
    Add-Member -InputObject $verified -MemberType NoteProperty -Name lastClosedVerification -Value $currentRollback
    [IO.File]::WriteAllText($revisionFile,($verified | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))

    # A tiny synthetic handoff cannot detect growth at the real startup budget.
    # Replay the actual tracked handoff with the fixture's version and a full
    # publication receipt, preserving its unrelated sections and recursive rules.
    $realHandoff=Get-Content -LiteralPath (Join-Path $Root 'NEXT-AGENT-START-HERE.md') -Raw -Encoding UTF8
    $realFixture=[regex]::Replace($realHandoff,'(?m)\A# v[^\r\n]*','# v9.9.9 real handoff budget fixture')
    if($realFixture -eq $realHandoff){throw 'Sync regression: real handoff title was not recognized.'}
    $realPath=Join-Path $fixture 'NEXT-AGENT-START-HERE.md'
    [IO.File]::WriteAllText($realPath,$realFixture,(New-Object Text.UTF8Encoding($false)))
    & $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath
    $replayedRevision=Get-Content -LiteralPath $revisionFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if($replayedRevision.lastClosedVerification.sourceSha -ne $source -or
       $replayedRevision.lastClosedVerification.installedClientE2ERun -ne $currentRollback.installedClientE2ERun){
        throw 'Sync regression: exact-source rollback evidence did not survive replay.'
    }
    $realBytes=(Get-Item -LiteralPath $realPath).Length
    if($realBytes -gt 7000){throw "Sync regression: generated real handoff is $realBytes UTF-8 bytes; limit is 7000."}
    $projected=Get-Content -LiteralPath $realPath -Raw -Encoding UTF8
    if($projected -notmatch [regex]::Escape($source) -or $projected -notmatch [regex]::Escape($run) -or $projected -notmatch 'updater-main-900' -or $projected -notmatch '## Unresolved risk' -or $projected -notmatch 'Mandatory recursive continuity'){
        throw 'Sync regression: compact real handoff lost exact evidence, risk or successor continuity.'
    }
    Write-Host "PASS: generated startup handoff is $realBytes UTF-8 bytes within the 7000-byte budget."

    # Git can expand every generated archive line to CRLF. Replay that ordinary
    # Windows checkout before asserting stable repeat-promotion bytes.
    $paths=@('_AGENT_CONTEXT\CURRENT_REVISION.json','_AGENT_CONTEXT\CURRENT_STATE.md','NEXT-AGENT-START-HERE.md','_AGENT_CONTEXT\NEXT_STEPS.md')
    foreach($rel in $paths){
        $path=Join-Path $fixture $rel
        $windows=[regex]::Replace([IO.File]::ReadAllText($path),'\r\n|\r|\n',"`r`n")
        [IO.File]::WriteAllText($path,$windows,(New-Object Text.UTF8Encoding($false)))
    }
    & $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath
    $beforeIdempotent=@{}
    foreach($rel in $paths){$beforeIdempotent[$rel]=[IO.File]::ReadAllBytes((Join-Path $fixture $rel))}
    & $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath
    foreach($rel in $paths){
        $current=[IO.File]::ReadAllBytes((Join-Path $fixture $rel))
        if(-not [Linq.Enumerable]::SequenceEqual([byte[]]$beforeIdempotent[$rel],[byte[]]$current)){
            throw "Sync regression: repeated verified publication changed $rel bytes."
        }
    }

    $negative=@(
        @{field='target_commitish';value=('b'*40)}
        @{field='immutable';value=$false}
        @{field='draft';value=$true}
        @{field='tag_name';value='updater-main-901'}
    )
    foreach($case in $negative){
        $tampered=$published | ConvertTo-Json -Depth 20 | ConvertFrom-Json
        $tampered.PSObject.Properties[$case.field].Value=$case.value
        [IO.File]::WriteAllText($releasePath,($tampered | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))
        $caught=$false
        try{& $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath *> $null}catch{$caught=$true}
        if(-not $caught){throw "Sync regression: tampered public release $($case.field) was accepted."}
        foreach($rel in $paths){
            $current=[IO.File]::ReadAllBytes((Join-Path $fixture $rel))
            if(-not [Linq.Enumerable]::SequenceEqual([byte[]]$beforeIdempotent[$rel],[byte[]]$current)){
                throw "Sync regression: rejected publication mutated $rel."
            }
        }
    }
    [IO.File]::WriteAllText($releasePath,($published | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))
    $wrongTag=$tagRef | ConvertTo-Json -Depth 10 | ConvertFrom-Json
    $wrongTag.object.sha='c'*40
    [IO.File]::WriteAllText($tagPath,($wrongTag | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
    $tagRejected=$false
    try{& $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath *> $null}catch{$tagRejected=$true}
    if(-not $tagRejected){throw 'Sync regression: mismatched public tag ref SHA was accepted.'}

    [IO.File]::WriteAllText($tagPath,($tagRef | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
    $wrongDigest=$published | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $wrongDigest.assets[0].digest='sha256:'+('f'*64)
    [IO.File]::WriteAllText($releasePath,($wrongDigest | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))
    $digestRejected=$false
    try{& $sync -Root $fixture -SourceSha $source -RunId $run -EvidencePath $evidenceRelative -ManifestPath $manifestPath -ReleaseJsonPath $releasePath -TagRefJsonPath $tagPath *> $null}catch{$digestRejected=$true}
    if(-not $digestRejected){throw 'Sync regression: wrong published ZIP digest was accepted.'}
    if(-not [Linq.Enumerable]::SequenceEqual([byte[]]$beforeIdempotent['_AGENT_CONTEXT\CURRENT_REVISION.json'],[byte[]][IO.File]::ReadAllBytes((Join-Path $fixture '_AGENT_CONTEXT\CURRENT_REVISION.json')))){
        throw 'Sync regression: invalid release digest modified continuity state.'
    }

    # A successful build of newer source at the same version must not erase
    # the immutable release and hosted rollback of the actual shipped build.
    $newSource='d'*40
    $newRun='47034908196'
    $newEvidence=(Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8).Replace("source_sha=$source","source_sha=$newSource").Replace("run_id=$run","run_id=$newRun")
    Set-Content -LiteralPath $evidencePath -Value $newEvidence -Encoding utf8
    & $sync -Root $fixture -SourceSha $newSource -RunId $newRun -EvidencePath $evidenceRelative
    $retained=Get-Content -LiteralPath $revisionFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if($retained.verificationAppliesToCommit -cne $newSource -or
       $retained.status -cne 'v9.9.9-source-verified-publication-unverified' -or
       $null -eq $retained.PSObject.Properties['publishedRelease'] -or
       $retained.publishedRelease.sourceSha -cne $source -or
       $retained.publishedRelease.buildNumber -ne 900 -or
       $null -eq $retained.PSObject.Properties['lastClosedVerification'] -or
       $retained.lastClosedVerification.installedClientE2ERun -ne $currentRollback.installedClientE2ERun){
        throw 'Sync regression: source-only verification erased or relabeled the distinct published build and its rollback.'
    }
    foreach($rel in @('_AGENT_CONTEXT\CURRENT_STATE.md','NEXT-AGENT-START-HERE.md','_AGENT_CONTEXT\NEXT_STEPS.md')){
        $text=Get-Content -LiteralPath (Join-Path $fixture $rel) -Raw -Encoding UTF8
        if(-not $text.Contains($newSource) -or -not $text.Contains($source) -or
           -not $text.Contains('updater-main-900') -or $text -notmatch 'NOT VERIFIED'){
            throw "Sync regression: $rel no longer distinguishes the tested source from the shipped release."
        }
    }
    if((Get-Item -LiteralPath $realPath).Length -gt 7000){throw 'Sync regression: the two-source handoff exceeds the startup byte budget.'}

    # A receipt from another semantic version cannot fill the current release slot.
    $retained.publishedRelease.version='9.9.8'
    [IO.File]::WriteAllText($revisionFile,($retained | ConvertTo-Json -Depth 20),(New-Object Text.UTF8Encoding($false)))
    & $sync -Root $fixture -SourceSha $newSource -RunId $newRun -EvidencePath $evidenceRelative
    $rejectedPredecessor=Get-Content -LiteralPath $revisionFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if($null -ne $rejectedPredecessor.PSObject.Properties['publishedRelease'] -or
       $null -ne $rejectedPredecessor.PSObject.Properties['lastClosedVerification']){
        throw 'Sync regression: unrelated predecessor release or rollback became current evidence.'
    }

    Write-Host 'PASS: verification continuity sync helper projects exact evidence and fails closed on mismatched source.' -ForegroundColor Green
}finally{
    if(Test-Path -LiteralPath $fixture){Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue}
}
