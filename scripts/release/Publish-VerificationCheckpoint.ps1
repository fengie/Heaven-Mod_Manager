# The commit and its handoff travel in one ref update. A notice or the
# workflow exit code alone cannot tell a successor whether the push landed.
function New-VerificationCheckpoint {
    param(
        [ValidateSet('windows','installed-e2e')][string]$Kind,
        [string]$Version, [string]$Source, [string]$Parent
    )
    if ($env:GITHUB_REPOSITORY -cne 'fengie/Heaven-Mod_Manager' -or
        $Kind -cnotin @('windows','installed-e2e') -or
        $Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or
        $Source -cnotmatch '\A[a-f0-9]{40}\z' -or $Parent -cnotmatch '\A[a-f0-9]{40}\z' -or
        $env:GITHUB_RUN_ID -cnotmatch '\A[1-9][0-9]*\z' -or
        $env:GITHUB_RUN_ATTEMPT -cnotmatch '\A[1-9][0-9]*\z') {
        throw 'Malformed verification checkpoint.'
    }
    if ($Kind -eq 'windows' -and ($Parent -cne $Source -or $Source -cne $env:GITHUB_SHA)) {
        throw 'Windows evidence requires the exact tested source.'
    }
    if ($Kind -eq 'installed-e2e' -and $Source -cne $env:MHW_E2E_SOURCE_SHA) {
        throw 'Installed evidence requires the tested updater source.'
    }
    $branch = "verification/$Kind-v$Version-run-$env:GITHUB_RUN_ID"
    [pscustomobject]@{
        Branch = $branch
        Parent = $Parent
        Message = "Verification-Checkpoint: v1 owner=fengie destination=main next=review-evidence branch=$branch source=$Source parent=$Parent attempt=$env:GITHUB_RUN_ATTEMPT"
    }
}

function Publish-VerificationCheckpoint {
    param([Parameter(Mandatory)]$Checkpoint)
    $ErrorActionPreference = 'Stop'
    $branch = $Checkpoint.Branch
    if ($branch -cnotmatch '\Averification/(windows|installed-e2e)-v[0-9]+\.[0-9]+\.[0-9]+-run-[1-9][0-9]*\z') {
        throw 'Invalid evidence destination.'
    }
    $ref = "refs/heads/$branch"
    $head = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cnotmatch '\A[a-f0-9]{40}\z') { throw 'No evidence commit.' }
    $parent = git show -s --format=%P $head
    if ($LASTEXITCODE -ne 0 -or $parent -cne $Checkpoint.Parent) { throw 'Evidence parent changed.' }
    # format: preserves the body's own newline without adding another one.
    $body = @(git show -s --pretty=format:%b $head)
    if ($LASTEXITCODE -ne 0 -or $body.Count -ne 1 -or $body[0] -cne $Checkpoint.Message) {
        throw 'Evidence handoff changed.'
    }

    $expected = "$head`t$ref"
    $before = @(git ls-remote --refs origin $ref)
    if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $ref. Reconcile the remote before retry." }
    if ($before.Count -eq 1 -and $before[0] -ceq $expected) { return $head }
    if ($before.Count) { throw "Preserve existing $ref. Compare its evidence with $head before review." }

    # Empty expected value requires absence, including a racing ancestor.
    git push --no-follow-tags --recurse-submodules=no "--force-with-lease=${ref}:" origin "${head}:$ref" | Out-Host
    $pushStatus = $LASTEXITCODE
    $after = @(git ls-remote --refs origin $ref)
    if ($LASTEXITCODE -ne 0 -or $after.Count -ne 1 -or $after[0] -cne $expected) {
        throw "Unverified $ref at $head (push exit $pushStatus). Check the remote before retry."
    }
    return $head
}
