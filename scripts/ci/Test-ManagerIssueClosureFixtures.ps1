$ErrorActionPreference = 'Stop'
$guard = Join-Path $PSScriptRoot 'Test-ManagerIssueClosure.ps1'
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\', '/')
$fixture = Join-Path $tempRoot ('mhw-issue-closeout-' + [Guid]::NewGuid().ToString('N'))

function Invoke-FixtureGit {
  $result = & git @args
  if ($LASTEXITCODE -ne 0) { throw 'Fixture git command failed.' }
  $result
}

function Test-Event([string]$Title, [string]$Body, [string]$Head, [string]$Expected) {
  $event = @{
    pull_request = @{
      title = $Title
      body = $Body
      base = @{ ref = 'main'; sha = $base }
      head = @{ sha = $Head }
    }
  }
  $eventPath = Join-Path $fixture 'event.json'
  [IO.File]::WriteAllText($eventPath, ($event | ConvertTo-Json -Depth 5))
  $failure = $null
  $result = $null
  try { $result = & $guard -EventPath $eventPath } catch { $failure = $_.Exception.Message }
  if ($Expected) {
    if (-not $failure -or !$failure.StartsWith($Expected, [StringComparison]::Ordinal)) {
      throw "Expected '$Expected', observed '$failure'."
    }
  } elseif ($failure -or $result -cne 'MANAGER_ISSUE_CLOSURE_OK') {
    throw "Neutral reference should pass. Observed '$failure'."
  }
}

try {
  [void][IO.Directory]::CreateDirectory($fixture)
  Push-Location -LiteralPath $fixture
  try {
    Invoke-FixtureGit init --quiet
    Invoke-FixtureGit -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet --allow-empty -m 'Historical main commit closes #42'
    $base = Invoke-FixtureGit rev-parse HEAD
    Invoke-FixtureGit -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet --allow-empty -m 'Record hosted evidence (refs #793)'
    $cleanHead = Invoke-FixtureGit rev-parse HEAD

    Test-Event 'Preserve the v8.8.115 updater test receipt' 'Refs #793; device verification pending.' $cleanHead ''
    Test-Event 'Preserve successful hosted evidence' '' $cleanHead ''
    Test-Event 'Preserve successful hosted evidence' 'Fixes #793' $cleanHead 'MANAGER_AUTO_CLOSE_PR'
    Test-Event 'RESOLVES: #791' '' $cleanHead 'MANAGER_AUTO_CLOSE_PR'
    Test-Event 'Record evidence' 'CLOSES: fengie/Heaven-Mod_Manager#350' $cleanHead 'MANAGER_AUTO_CLOSE_PR'
    Test-Event 'Record evidence' 'Fixed https://github.com/fengie/Heaven-Mod_Manager/issues/558' $cleanHead 'MANAGER_AUTO_CLOSE_PR'
    Test-Event 'Record evidence' '' $base 'MANAGER_CLOSURE_SOURCE_UNVERIFIED'

    Invoke-FixtureGit -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet --allow-empty -m 'Record archive evidence' -m 'Fix #791'
    $badHead = Invoke-FixtureGit rev-parse HEAD
    Test-Event 'Record archive evidence' 'Refs #791' $badHead 'MANAGER_AUTO_CLOSE_COMMIT'

    Invoke-FixtureGit clone --quiet --no-local --depth=1 . shallow
    Push-Location -LiteralPath (Join-Path $fixture 'shallow')
    try {
      Test-Event 'Record evidence' '' $badHead 'MANAGER_CLOSURE_SOURCE_UNVERIFIED'
    } finally {
      Pop-Location
    }

    $base = '7777777777777777777777777777777777777777'
    Test-Event 'Record evidence' '' $badHead 'MANAGER_CLOSURE_SOURCE_UNVERIFIED'
    'MANAGER_ISSUE_CLOSURE_FIXTURES_OK'
  } finally {
    Pop-Location
  }
} finally {
  $owned = Get-Item -LiteralPath $fixture -Force -ErrorAction SilentlyContinue
  if ($owned -and $owned.Parent.FullName.TrimEnd('\', '/') -eq $tempRoot -and
      $owned.Name -match '^mhw-issue-closeout-[0-9a-f]{32}$' -and
      -not ($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $owned.FullName -Recurse -Force
  }
}

# CI wrappers propagate the last native command's code, including a verified negative fixture.
exit 0
