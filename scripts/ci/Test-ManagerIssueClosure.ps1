param(
  [Parameter(Mandatory)]
  [string]$EventPath
)

$ErrorActionPreference = 'Stop'
$pull = (Get-Content -LiteralPath $EventPath -Raw -Encoding UTF8 | ConvertFrom-Json).pull_request
$base = [string]$pull.base.sha
$head = [string]$pull.head.sha
$shaPattern = '^[0-9a-f]{40}$'
if ($pull.base.ref -cne 'main' -or $base -cnotmatch $shaPattern -or $head -cnotmatch $shaPattern) {
  throw 'MANAGER_CLOSURE_SOURCE_UNVERIFIED Event does not identify exact base and head commits.'
}

$checkout = & git rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $checkout -cne $head) {
  throw 'MANAGER_CLOSURE_SOURCE_UNVERIFIED Checkout does not match the event head.'
}
$shallow = & git rev-parse --is-shallow-repository
if ($LASTEXITCODE -ne 0 -or $shallow -cne 'false') {
  throw 'MANAGER_CLOSURE_SOURCE_UNVERIFIED Complete incoming commit history is required.'
}
$baseCommit = & git rev-parse --verify --quiet "$base^{commit}"
if ($LASTEXITCODE -ne 0 -or $baseCommit -cne $base) {
  throw 'MANAGER_CLOSURE_SOURCE_UNVERIFIED Event base commit is unavailable.'
}
$messages = & git --no-pager log --no-color --format='%H%n%B' "$base..$head" --
if ($LASTEXITCODE -ne 0 -or !$messages) {
  throw 'MANAGER_CLOSURE_SOURCE_UNVERIFIED Incoming commit messages could not be read.'
}

# GitHub can close an issue from a commit independently of the pull request's links.
$keyword = '(?i)(?<![\w-])(?:close[sd]?|fix(?:es|ed)?|resolve[sd]?)(?:\s*:\s*|\s+)'
$reference = '(?:(?:[a-z0-9_.-]+/[a-z0-9_.-]+)?#[1-9][0-9]*\b|https://github\.com/[a-z0-9_.-]+/[a-z0-9_.-]+/(?:issues|pull)/[1-9][0-9]*\b)'
$instruction = 'Use Refs for the pull request or commit, then close the issue after its acceptance evidence is verified.'
if ([regex]::IsMatch(([string]$pull.title + [Environment]::NewLine + [string]$pull.body), $keyword + $reference)) {
  throw "MANAGER_AUTO_CLOSE_PR $instruction"
}
if ([regex]::IsMatch(($messages -join [Environment]::NewLine), $keyword + $reference)) {
  throw "MANAGER_AUTO_CLOSE_COMMIT $instruction"
}
'MANAGER_ISSUE_CLOSURE_OK'
