param(
    [string]$Root,
    [Parameter(Mandatory=$true)][string]$SourceSha,
    [Parameter(Mandatory=$true)][string]$RunId,
    [Parameter(Mandatory=$true)][string]$EvidencePath,
    [string]$ManifestPath,
    [string]$ReleaseJsonPath,
    [string]$TagRefJsonPath
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest

if([string]::IsNullOrWhiteSpace($Root)){
    $Root=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}else{
    $Root=(Resolve-Path -LiteralPath $Root).Path
}

function Read-Utf8([string]$Path){
    $bytes=[IO.File]::ReadAllBytes($Path)
    return (New-Object Text.UTF8Encoding($false,$true)).GetString($bytes).TrimStart([char]0xFEFF)
}
function Write-Utf8NoBom([string]$Path,[string]$Text){
    $tmp="$Path.tmp-$PID-$([Guid]::NewGuid().ToString('N'))"
    try{
        [IO.File]::WriteAllText($tmp,$Text,(New-Object Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $tmp -Destination $Path -Force
    }finally{
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    }
}
function Protect-PreparationNotes([string]$Text,[bool]$KeepContinuity=$false){
    $begin='<!-- BEGIN RELEASE PREPARATION NOTES -->'
    $end='<!-- END RELEASE PREPARATION NOTES -->'
    $pattern='(?ms)^'+[regex]::Escape($begin)+'\r?\n.*?^'+[regex]::Escape($end)+'[ \t]*(?:\r?\n)?'
    $archives=[regex]::Matches($Text,$pattern)
    if($archives.Count -gt 1 -or
       ([regex]::Matches($Text,'(?m)^'+[regex]::Escape($begin)+'\r?$')).Count -ne $archives.Count -or
       ([regex]::Matches($Text,'(?m)^'+[regex]::Escape($end)+'\r?$')).Count -ne $archives.Count){
        throw 'Malformed or duplicate release preparation archive.'
    }
    $archive=''
    if($archives.Count -eq 1){
        $archive=$archives[0].Value.Replace("`r`n","`n").TrimEnd()
        $Text=$Text.Remove($archives[0].Index,$archives[0].Length)
    }
    $continuity=''
    if($KeepContinuity){
        $continuityMatches=[regex]::Matches($Text,'(?ms)^\*\*Mandatory recursive continuity:\*\*.*?(?=\r?\n[ \t]*\r?\n|\z)')
        if($continuityMatches.Count -ne 1){throw 'Startup preamble must contain exactly one mandatory recursive continuity paragraph.'}
        $continuity=$continuityMatches[0].Value.TrimEnd()+"`n`n"
        $Text=$Text.Remove($continuityMatches[0].Index,$continuityMatches[0].Length)
    }
    $notes=$Text.Trim()
    $closing="</details>`n$end"
    if($archive -and (-not $archive.StartsWith($begin+"`n<details>`n<summary>") -or -not $archive.EndsWith($closing))){
        throw 'Malformed release preparation archive frame.'
    }
    if($notes){
        # Quote headings as well as prose: old phase sections must not remain
        # active sections or be rediscovered as current work on the next pass.
        $quoted=([regex]::Split($notes,'\r?\n') | ForEach-Object { '> '+$_ }) -join "`n"
        if($archive){
            $archive=$archive.Substring(0,$archive.Length-$closing.Length).TrimEnd()+"`n`n"+$quoted+"`n`n"+$closing
        }else{
            $archive=$begin+"`n<details>`n<summary>Earlier preparation notes: phase instructions superseded by the current verification boundary</summary>`n`n"+
                "Unresolved acceptance, risks and ownership constraints remain open until independently verified.`n`n"+$quoted+"`n`n"+$closing
        }
    }
    if($archive){$archive+="`n`n"}
    return $continuity+$archive
}
function Get-CurrentReleasePreambleText([string]$Relative,[string]$Text,[string]$Title,[string]$CanonicalLine){
    $firstSection=[regex]::Match($text,'(?m)^## ')
    if(-not $firstSection.Success){throw "$Relative is missing its first bounded section."}
    $preamble=$text.Substring(0,$firstSection.Index)
    $headline=[regex]::Match($preamble,"(?m)\A# v$([regex]::Escape($version))[^\r\n]*")
    if(-not $headline.Success){throw "$Relative is missing its current-version release heading."}

    # Replace predecessor summaries in the preamble. Historical links below it
    # remain available for rollback and evidence review.
    $tail=[regex]::Replace($preamble.Substring($headline.Length),
        '(?m)^(?:Canonical (?:pre-release )?(?:source|state):|Canonical state belongs to |The latest verified publication is v[0-9]+\.[0-9]+\.[0-9]+\b|The latest verified release is \[updater-main-[0-9]+\]\(|Verify and publish v[0-9]+\.[0-9]+\.[0-9]+ through the normal updater\.)[^\r\n]*(?:\r?\n)?','')
    $tail=Protect-PreparationNotes $tail ($Relative -ceq 'NEXT-AGENT-START-HERE.md')
    $updated=$Title+"`n`n"+$CanonicalLine+"`n`n"+$tail+$text.Substring($firstSection.Index)
    return $updated
}
function Get-CurrentReleaseNextStepsText([string]$Text,[string]$Section,[bool]$Published){
    # An existing archive is an independent boundary, even when it follows the
    # receipt. Otherwise the next promotion would consume preserved criteria.
    $receiptMatches=[regex]::Matches($Text,'(?ms)^## Current release acceptance[ \t]*\r?\n.*?(?=^## |^<!-- BEGIN RELEASE PREPARATION NOTES -->|\z)')
    if($receiptMatches.Count -ne 1){
        throw 'NEXT_STEPS.md must contain exactly one bounded Current release acceptance section.'
    }
    $receipt=$receiptMatches[0]
    $replacement=$Section.TrimEnd()+"`n`n"
    $Text=$Text.Substring(0,$receipt.Index)+$replacement+$Text.Substring($receipt.Index+$receipt.Length)
    if($Published){
        $preparation=[regex]::Matches($Text,'(?ms)^## Current (?:delivery candidate|physical receiving):[^\r\n]*\r?\n.*?(?=^## |\z)')
        if($preparation.Count -gt 1){throw 'NEXT_STEPS.md has multiple current preparation sections.'}
        if($preparation.Count -eq 1){
            $old=$preparation[0]
            $history=Protect-PreparationNotes $old.Value
            $Text=$Text.Substring(0,$old.Index)+$history+$Text.Substring($old.Index+$old.Length)
        }
    }
    return $Text
}
function Test-SourceBoundPublication {
    param([string]$ReleasePath,[string]$TagPath,[string]$ArtifactManifestPath,[string]$Version,[string]$Source,[string]$Closure)
    foreach($p in @($ReleasePath,$TagPath,$ArtifactManifestPath)){
        if(-not (Test-Path -LiteralPath $p -PathType Leaf)){throw 'Verified publication input is missing.'}
    }
    $release=(Read-Utf8 $ReleasePath) | ConvertFrom-Json
    $tagRef=(Read-Utf8 $TagPath) | ConvertFrom-Json
    $manifest=(Read-Utf8 $ArtifactManifestPath) | ConvertFrom-Json
    $build=0L
    if([string]$manifest.productVersion -ne $Version -or [string]$manifest.sourceSha -cne $Source -or
       -not [long]::TryParse([string]$manifest.buildNumber,[ref]$build) -or $build -le 0){
        throw 'Publication manifest version/build/source does not match exact verification.'
    }
    $name="MHW-Manual-Mod-Manager-v$Version-win-x64.zip"
    $digest=([string]$manifest.sha256).ToLowerInvariant()
    $artifactSize=0L
    if([string]$manifest.artifactName -cne $name -or $digest -notmatch '^[0-9a-f]{64}$' -or
       -not [long]::TryParse([string]$manifest.artifactSize,[ref]$artifactSize) -or $artifactSize -le 0){
        throw 'Publication manifest artifact identity is invalid.'
    }
    $recorded=[regex]::Match($Closure,'(?im)^release_artifact_sha256=([0-9a-f]{64})\s*$')
    if(-not $recorded.Success -or -not [string]::Equals($recorded.Groups[1].Value,$digest,[StringComparison]::OrdinalIgnoreCase)){
        throw 'Publication digest disagrees with exact Windows verification closure.'
    }
    $tag="updater-main-$build"
    if([bool]$release.draft -or [bool]$release.prerelease -or -not [bool]$release.immutable -or
       [string]$release.tag_name -cne $tag -or [string]$release.target_commitish -cne $Source){
        throw 'Release API identity is not a public immutable exact-source release.'
    }
    if([string]$tagRef.ref -cne "refs/tags/$tag" -or
       [string]$tagRef.object.type -cne 'commit' -or [string]$tagRef.object.sha -cne $Source){
        throw 'Public tag ref does not point to exact source.'
    }
    $assets=@($release.assets)
    if($assets.Count -ne 2){throw 'Public release must have exactly the ZIP and manifest.'}
    $zip=@($assets | Where-Object { [string]$_.name -ceq $name })
    $sidecar=@($assets | Where-Object { [string]$_.name -ceq 'update-manifest.json' })
    if($zip.Count -ne 1 -or $sidecar.Count -ne 1){throw 'Public release asset identity ambiguous.'}
    if([string]$zip[0].digest -cne "sha256:$digest" -or [long]$zip[0].size -ne $artifactSize){
        throw 'Published ZIP digest/size differs from verified manifest.'
    }
    $sideHash=(Get-FileHash -LiteralPath $ArtifactManifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $sideSize=(Get-Item -LiteralPath $ArtifactManifestPath).Length
    if([string]$sidecar[0].digest -cne "sha256:$sideHash" -or [long]$sidecar[0].size -ne $sideSize){
        throw 'Published manifest digest/size differs from built manifest bytes.'
    }
    return [pscustomobject][ordered]@{tag=$tag;version=$Version;sourceSha=$Source;buildNumber=$build;artifactName=$name;artifactSha256=$digest;manifestSha256=$sideHash}
}

function Get-RetainedPublication($Revision,[string]$Version){
    $property=$Revision.PSObject.Properties['publishedRelease']
    if($null -eq $property -or $null -eq $property.Value){return}
    $receipt=$property.Value
    foreach($name in @('version','sourceSha','buildNumber','tag','artifactName','artifactSha256','manifestSha256')){
        if($null -eq $receipt.PSObject.Properties[$name]){return}
    }
    $build=0L
    if($receipt.version -cne $Version -or $receipt.sourceSha -cnotmatch '^[0-9a-f]{40}$' -or
       -not [long]::TryParse([string]$receipt.buildNumber,[ref]$build) -or $build -le 0 -or
       $receipt.tag -cne "updater-main-$build" -or $receipt.artifactName -cne "MHW-Manual-Mod-Manager-v$Version-win-x64.zip" -or
       $receipt.artifactSha256 -cnotmatch '^[0-9a-f]{64}$' -or $receipt.manifestSha256 -cnotmatch '^[0-9a-f]{64}$'){
        return
    }
    return $receipt
}

function Get-VerificationSectionText([string]$Relative,[string]$Text,[string]$Section){
    $matches=[regex]::Matches($text,'(?ms)^## Verification boundary[ \t]*\r?\n.*?(?=^## |\z)')
    if($matches.Count -ne 1){throw "$Relative must contain exactly one bounded Verification boundary section."}
    $match=$matches[0]
    $replacement=$Section.TrimEnd()+"`r`n`r`n"
    return ($text.Substring(0,$match.Index)+$replacement+$text.Substring($match.Index+$match.Length))
}

function Assert-ProjectedHandoffBudget([string]$Text){
    # Match the existing 7,000-byte startup limit before writing any surface.
    # A later Windows checkout can expand LF even when the Git blob fits.
    $utf8=New-Object Text.UTF8Encoding($false,$true)
    $bytes=$utf8.GetByteCount($Text)
    $windowsBytes=$utf8.GetByteCount([regex]::Replace($Text,'\r\n|\r|\n',"`r`n"))
    if($bytes -gt 7000 -or $windowsBytes -gt 7000){
        throw "Projected startup handoff is $bytes UTF-8 bytes ($windowsBytes with Windows line endings); limit is 7000. Compact the preserved handoff before synchronization."
    }
}

$version=(Read-Utf8 (Join-Path $Root 'VERSION.txt')).Trim()
if($SourceSha -notmatch '^[0-9a-fA-F]{40}$'){throw 'SourceSha must be an exact 40-character Git SHA.'}
$SourceSha=$SourceSha.ToLowerInvariant()
$runNumber=0L
if(-not [long]::TryParse($RunId,[ref]$runNumber) -or $runNumber -le 0){throw 'RunId must be a positive integer.'}
$RunId=[string]$runNumber

$normalizedEvidence=$EvidencePath.Replace('\','/')
$expectedEvidence="_AGENT_CONTEXT/EVIDENCE/v$version-heaven-windows-closure.log"
if(-not [string]::Equals($normalizedEvidence,$expectedEvidence,[StringComparison]::Ordinal)){
    throw "EvidencePath must be the current-version closure '$expectedEvidence'."
}
$evidenceFull=Join-Path $Root ($normalizedEvidence.Replace([char]47,[char]92))
if(-not (Test-Path -LiteralPath $evidenceFull -PathType Leaf)){throw "Closure evidence is missing: $normalizedEvidence"}
$evidence=Read-Utf8 $evidenceFull
if($evidence -notmatch "(?m)^MHW Manual Mod Manager v$([regex]::Escape($version)) Heaven Windows closure\s*$"){
    throw "Closure evidence version does not match VERSION.txt ($version)."
}
$sourceMatch=[regex]::Match($evidence,'(?im)^source_sha=([0-9a-f]{40})\s*$')
$runMatch=[regex]::Match($evidence,'(?im)^run_id=([0-9]+)\s*$')
if(-not $sourceMatch.Success -or -not $runMatch.Success){throw 'Closure evidence is missing source_sha or run_id.'}
if(-not [string]::Equals($sourceMatch.Groups[1].Value,$SourceSha,[StringComparison]::OrdinalIgnoreCase)){
    throw "Closure source_sha does not match requested exact source $SourceSha."
}
if([string]$runMatch.Groups[1].Value -ne $RunId){throw "Closure run_id does not match requested run $RunId."}
if($evidence -notmatch '(?im)^Overall:\s+\*\*PASS\*\*.*\b0 failed\b'){
    throw 'Closure evidence does not contain a successful 0-failure verification report.'
}

$publication=$null
$receiptInputs=@(@($ManifestPath,$ReleaseJsonPath,$TagRefJsonPath) | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) })
if($receiptInputs.Count -ne 0 -and $receiptInputs.Count -ne 3){
    throw 'Publication receipt requires manifest, public release and tag ref together.'
}
if($receiptInputs.Count -eq 3){
    $expectedManifest=Join-Path $Root 'artifacts\update-manifest.json'
    $givenManifest=[IO.Path]::GetFullPath($ManifestPath)
    if(-not [string]::Equals($givenManifest,[IO.Path]::GetFullPath($expectedManifest),[StringComparison]::OrdinalIgnoreCase)){
        throw 'Publication manifest must be the current build-owned artifact.'
    }
    $publication=Test-SourceBoundPublication -ReleasePath $ReleaseJsonPath -TagPath $TagRefJsonPath -ArtifactManifestPath $givenManifest -Version $version -Source $SourceSha -Closure $evidence
}

# Read every output surface before rendering or changing any file.
$stateRelative='_AGENT_CONTEXT/CURRENT_STATE.md'
$handoffRelative='NEXT-AGENT-START-HERE.md'
$statePath=Join-Path $Root '_AGENT_CONTEXT\CURRENT_STATE.md'
$handoffPath=Join-Path $Root $handoffRelative
$nextStepsPath=Join-Path $Root '_AGENT_CONTEXT\NEXT_STEPS.md'
$stateText=Read-Utf8 $statePath
$handoffText=Read-Utf8 $handoffPath
$nextStepsText=Read-Utf8 $nextStepsPath
$revisionPath=Join-Path $Root '_AGENT_CONTEXT\CURRENT_REVISION.json'
$revision=(Read-Utf8 $revisionPath) | ConvertFrom-Json
if([string]$revision.currentVersion -ne $version){throw 'CURRENT_REVISION currentVersion must already match VERSION.txt before evidence synchronization.'}
$retainedPublication=if($null -eq $publication){Get-RetainedPublication $revision $version}
$shipped=if($null -ne $publication){$publication}else{$retainedPublication}
$revision.verificationAppliesToCommit=$SourceSha
$revision.lastClosedVerificationCommit=$SourceSha
$revision.lastClosedVerificationRun="v$version source ${SourceSha}: hosted Windows verification run $RunId PASS; exact evidence $normalizedEvidence. The later evidence-only commit is not the tested source."
$revision.verificationScopeNote="v$version exact source $SourceSha passed hosted Windows verification run $RunId. Evidence-only persistence commits do not change tested-source identity; any later source/workflow/test change requires fresh exact-input verification."
$rollback=$revision.PSObject.Properties['lastClosedVerification']
if($null -ne $rollback){
    # A rollback receipt belongs to the shipped build, even when a later source passed CI.
    $rollbackSource=if($null -ne $rollback.Value){$rollback.Value.PSObject.Properties['sourceSha']}
    $rollbackBuild=if($null -ne $rollback.Value){$rollback.Value.PSObject.Properties['updaterBuild']}
    $rollbackMatches=if($null -ne $shipped){
        $null -ne $rollbackSource -and $rollbackSource.Value -ieq $shipped.sourceSha -and
        $null -ne $rollbackBuild -and [string]$rollbackBuild.Value -ceq [string]$shipped.buildNumber
    }else{
        $null -ne $rollbackSource -and $rollbackSource.Value -ieq $SourceSha
    }
    if(-not $rollbackMatches){
        $revision.PSObject.Properties.Remove('lastClosedVerification')
    }
}
if($null -ne $publication){
    $revision.status="v$version-immutable-release-published"
    $revision.nextMilestone="Current v$version immutable $($publication.tag) is source-verified at $SourceSha (Windows Gate $RunId), with exact ZIP/manifest SHA-256. Do not republish."
    $revision.nextRequiredAction="Continue unresolved real-device, corpus and independent trust acceptance in _AGENT_CONTEXT/PROJECT_PLAN.md. Preserve immutable release and its exact-source receipt."
    if($null -eq $revision.PSObject.Properties['publishedRelease']){
        Add-Member -InputObject $revision -MemberType NoteProperty -Name publishedRelease -Value $publication
    }else{$revision.publishedRelease=$publication}
}else{
    $revision.status="v$version-source-verified-publication-unverified"
    $revision.nextMilestone="Source v$version at $SourceSha passed Windows Gate $RunId, but exact public immutable publication for this source is NOT VERIFIED."
    $revision.nextRequiredAction="Verify a source-bound immutable public GitHub release and tag before claiming shipment. Another source's same-version release is not sufficient."
    if($null -ne $retainedPublication){
        $revision.nextRequiredAction="Keep $($retainedPublication.tag) bound to its shipped source $($retainedPublication.sourceSha). Continue installed acceptance for that build. Verify publication separately if the newer source ships."
    }elseif($null -ne $revision.PSObject.Properties['publishedRelease']){
        $revision.PSObject.Properties.Remove('publishedRelease')
    }
}
$windows=[pscustomobject][ordered]@{sourceSha=$SourceSha;runId=$runNumber;evidence=$normalizedEvidence}
if($null -eq $revision.PSObject.Properties['lastClosedWindowsVerification']){
    Add-Member -InputObject $revision -MemberType NoteProperty -Name lastClosedWindowsVerification -Value $windows
}else{
    $revision.lastClosedWindowsVerification=$windows
}
$publicationNote=if($null -ne $publication){
    "Verified immutable GitHub release: [$($publication.tag)](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/$($publication.tag)), exact source ``$SourceSha``, ZIP SHA-256 ``$($publication.artifactSha256)`` and manifest SHA-256 ``$($publication.manifestSha256)``. Public release and tag ref independently match the built artifact."
}else{
    "Public release status: **NOT VERIFIED** for source ``$SourceSha``. Successful build or another source's same-version release is not proof of publication."
}
$retainedNote=if($null -ne $retainedPublication){
    " The stored receipt for ``$($retainedPublication.tag)`` remains bound to shipped source ``$($retainedPublication.sourceSha)``."
}else{''}
$headTitle=if($null -ne $publication){"# v$version - immutable release verified"}else{"# v$version - source verified, publication unverified"}
$intro=if($null -ne $publication){
    "Canonical source: ``fengie/Heaven-Mod_Manager@main`` at ``$SourceSha``. Public immutable [$($publication.tag)](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/$($publication.tag)) contains this exact source. Bootstrap ``fengie/heaven-toolbox@main`` before other work."
}else{
    "Canonical source: ``fengie/Heaven-Mod_Manager@main`` verified at ``$SourceSha`` (Windows Gate $RunId); exact immutable release not yet verified. Bootstrap ``fengie/heaven-toolbox@main`` before other work."
}
$stateIntro=$intro.Replace('Canonical source:','Canonical state:')
$projectedRevision=($revision | ConvertTo-Json -Depth 20)+"`n"

$section=@"
## Verification boundary

Current hosted-Windows closure: v$version source ``$SourceSha`` passed run ``$RunId`` with 0 failed checks. Exact evidence: ``$normalizedEvidence``.

$publicationNote$retainedNote

The tested source remains ``$SourceSha`` even though persistence creates a later evidence-only commit. Any source, workflow, test, or release-input change after that SHA requires fresh exact-input verification; an evidence-only commit must never be treated as the tested source.
"@
$projectedState=Get-VerificationSectionText $stateRelative $stateText $section
$startupPublication=if($null -ne $publication){
    "Verified release ``$($publication.tag)``. Artifact hashes are in the [publication receipt](_AGENT_CONTEXT/CURRENT_REVISION.json)."
}else{
    "Exact immutable release **NOT VERIFIED**."
}
$startupSection=@"
## Verification boundary

Windows Gate ``$RunId`` passed for ``$SourceSha``. Evidence ``$normalizedEvidence``.

$startupPublication$retainedNote

Verify changes to source, workflow, tests or release inputs again. Evidence-only commits retain the tested source identity.
"@
$projectedHandoff=Get-VerificationSectionText $handoffRelative $handoffText $startupSection
$nextStepsSection=@"
## Current release acceptance

Current v$version Windows verification: source ``$SourceSha``; run ``$RunId`` (0 failures).

$publicationNote$retainedNote

This receipt does not establish that the build is installed on Heaven2. Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

Unresolved receiving, recovery and ownership obligations in the preserved preparation notes remain current until independently verified. Review those criteria in this document; only prior source/publication phase instructions are superseded by this receipt.
"@
$projectedNextSteps=Get-CurrentReleaseNextStepsText $nextStepsText $nextStepsSection ($null -ne $publication)
$projectedState=Get-CurrentReleasePreambleText $stateRelative $projectedState $headTitle $stateIntro
$projectedHandoff=Get-CurrentReleasePreambleText $handoffRelative $projectedHandoff $headTitle $intro
Assert-ProjectedHandoffBudget $projectedHandoff

# All deterministic content validation has now succeeded. Retain the existing
# per-file atomic replacement; this is not a multi-file I/O transaction.
Write-Utf8NoBom $revisionPath $projectedRevision
Write-Utf8NoBom $statePath $projectedState
Write-Utf8NoBom $handoffPath $projectedHandoff
Write-Utf8NoBom $nextStepsPath $projectedNextSteps

Write-Host "PASS: synchronized v$version hosted-Windows source $SourceSha run $RunId into canonical continuity state." -ForegroundColor Green
