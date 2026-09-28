# Auto-updater publication input-scope support review

## Scope
- Base: `support/updater-publication-race-20260928` at `08054d9`.
- This checkpoint changes publication eligibility policy/tests only.
- No updater runtime, WPF, package contents, release assets, or verification caches are changed.

## Finding
The C11 policy treated `docs/`, `legacy-v7/`, `README.md`, `CHANGELOG.md`,
`VALIDATION.md`, and debug-launch batch files as updater release inputs.
Those files are manual/documentation surfaces and are intentionally excluded from the
minimal updater payload. The release-security audit also requires documentation-only
or evidence-only commits not to create duplicate stable releases by default.

As written, a documentation/manual-only commit after an existing updater release
could therefore pass the release-input-change gate and create a client-visible
no-op updater build.

## Repair
- Keep `src/`, `data/`, and `scripts/` as relevant prefixes.
- Keep solution/build/package/toolchain/version root inputs relevant.
- Remove documentation, legacy-v7, changelog/readme/validation, and debug-launch
  root files from updater publication eligibility.
- Add regressions proving those manual/documentation paths are irrelevant.

## Verification
- `scripts/Test-UpdaterReleasePolicy.ps1`: PASS.
- `scripts/Test-PowerShellSyntax.ps1`: PASS, 16 scripts.
- `scripts/Test-AgentHandoff.ps1`: PASS, 79 required files.
- `git diff --check`: PASS.

The successor must preserve the permanent continuity constitution and recursively
pass it to the agent after them.
