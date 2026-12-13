# Installed WPF mod lifecycle acceptance

Positive Unreal automatic-install fixtures use indexed, inert PAKs and supported
IoStore tables through `UnrealPackageFixtures`. Tiny opaque files belong in
explicit incomplete-coverage or review tests, since different container names
do not prove compatible contents. Run `PackagedUnrealFixtureTests` before the
hosted workflow to verify complete, nonconflicting planner coverage for nested
collections and the 104/1,000-package libraries. These checks do not replace the
packaged UI or real-library receiving tests.

The same preflight also checks baseline and comparison packages for every
registered profile. `ProfilePackagePayload` is shared by ordinary Inbox seeds
and per-profile comparison imports, so an opaque second PAK cannot silently
turn a positive automatic-install scenario into an incomplete-coverage case.

InstalledWpfModLifecycleE2ETests is an xUnit v3 suite using real Windows UI Automation on a runnable WPF application published from an exact source revision. It does not call view-model commands as a substitute for UI testing.

## Exploratory audit on the owning host

After the deterministic checks pass, open the exact installed build with the real library and make a separate exploratory pass. Start with the current view and choose what to inspect from what the app shows. Follow surprising rows, unclear labels, unavailable controls, and apparent duplicates back to the package folders, archive members, or indexed targets. Change search, filters, game selection, and view width when these help explain what a user sees. Use disposable game and library copies for changes that write files or deploy mods.

Record the installed build, views and packages sampled, direct file evidence, and what remains unverified. An existing answer key can validate a discovered case after the exploration. Track newly found defects and add the smallest reproducible regression for each. Keep screenshots, source names and raw evidence on the owning host and publish sanitized findings. Keep the exploratory receipt alongside the deterministic results so a passing fixture cannot silently stand in for installed use.

## Running the discovered-profile checks

From the repository root on Windows, run `dotnet test --project tests/MhwModManager.IntegrationTests -c Release --filter-class MhwModManager.IntegrationTests.DiscoveredGameLifecycleTests`. The default input is the checked-in, sanitized H2 inventory. For a live census set `MHW_DISCOVERED_GAME_REGISTRY` to the Manager home's `State` directory containing `games.json`, then run the same command. Other tests may temporarily change the process's Manager home. A dropped or duplicate registry entry fails discovery. Each case remaps executable, save, storage and deployment locations to a temporary directory.

The November 20 H2 snapshot contained 37 registrations. The read-only host census found 32 available executables, five missing executables, seven retained sibling roots, ten unmatched Steam folders, 945 registered Workshop entries, and 30 Workshop entries for an unregistered app. The tests exercise both available and missing installations and external ownership with disposable fixtures for every accepted profile. Online provider responses, account actions, and actual third-party game behavior need separate evidence. [Host inventory](https://github.com/fengie/Heaven-Mod_Manager/issues/939#issuecomment-7052456441)

## Planning with the actual registered library

On the host that owns the library, set `MHW_REAL_LIBRARY_STATE` to the installed Manager's `State` directory and run `dotnet test --project tests/MhwModManager.IntegrationTests -c Release --filter-class MhwModManager.IntegrationTests.RealLibraryPlannerTests --output Detailed`. The four opt-in cases require existing registered databases for WUCHANG, Sifu, Stellar Blade and Monster Hunter World. Each reads the database through SQLite read-only mode, snapshots it into disposable local storage, and compares both inventory orders using the application's planner and captured-content readers. When a check needs captured blobs, it reads them from that game's existing store. The receipt includes game IDs, aggregate counts, blocker codes, and incomplete-coverage codes. Verify expected winners and family membership against a labeled real corpus, and verify import, UI navigation, deployment, and restore with disposable copies on the owning host.

Set `MHW_REAL_LIBRARY_ANSWER_KEYS` to a private local directory to also check independently researched planner outcomes. Save one file per registered game ID. Each target includes the canonical Manager target path, every enabled provider's local mod ID and payload SHA-256, the independent evidence, and either a `winner` mod ID or a `blockingReason` planner code. Freeze the expected outcomes before reading the candidate result. A changed provider set or digest requires review of the source fixture. The receipt reports checked and unchecked target counts without printing the path, provider, digest or evidence. This check covers indexed planner targets. Use a separate labeled intake and family corpus for missing files and relationships.

Set `MHW_REAL_LIBRARY_ALL_PROFILES=1` to include every registered game in the saved-plan census. The four default profiles remain required. Other profiles without a database or indexed files emit a `[real-library-gap]` receipt and contribute no planner coverage. If answer-key verification is enabled, provide a key for each profile whose plan is evaluated.

An answer key may include a `families` array alongside or in place of `targets`. Each family contains `members` with the complete set of local mod IDs and `evidence` from independent sources. Use one-member groups to check packages that should stay separate. The test runs the same logical grouping used by the Mods tab. It rejects both split families and unintended extra members and reports the number of checked and unchecked active packages.

To verify folder boundaries, set `MHW_REAL_LIBRARY_HOME` to the installed Manager's tool root containing its managed libraries. Add a `collections` array to the same private game key. Each entry contains the `modId` of a tracked folder, independent `evidence`, a complete `inventory` of source-relative file names, and a `boundaries` array. Each boundary has a `relativePath` and a string `kind` of `Folder`, `Archive`, `Review`, or `FileSet`. Include `files` for explicit file sets, `sourcePrefix` when a wrapper is removed, and `requiresSelection` when the operator must choose. Use forward slashes and preserve case. The probe runs the Manager's existing read-only folder preview and reports aggregate coverage. It checks tracked directory boundaries. Archive contents, untracked intake, installation, and restore require separate tests.

### Replaying an independently verified IoStore overlap

Set `MHW_REAL_IOSTORE_REPLAY` to a private directory with `first` and `second` subdirectories. Each holds one complete Stellar Blade `.pak` / `.utoc` / `.ucas` triplet with the original container basename and files up to 2 MiB each. Choose differently named triplets that independently supply the same exact export chunk ID with different bytes. Keep the local files and answer key private. Confirm the intended game-relative targets from the installed manifest or release instructions before freezing the fixture.

Run `dotnet test --project tests/MhwModManager.IntegrationTests -c Release --filter-class MhwModManager.IntegrationTests.UnrealIoStoreCompatibilityTests --minimum-expected-tests 5`. The opt-in case drives Preview, Apply and Undo through the view model with a disposable Stellar Blade profile. It requires a separate Apply Reviewed Changes action, rejects a stale review, compares the destinations and all triplet bytes against the input, checks the unrelated baseline and verifies that Undo restores the original files and deployment manifest. Use installed UI Automation separately to verify the rendered controls and packaged build.

## Functional tests

### Independently sourced intake expectations

Build the intake answer key from the author’s file-specific instructions and the exact package contents available to the owning account. Record game registration, package identity and version, complete file membership, component roles, required parents, and explicit reasons for anything held or excluded. Review the answer before comparing it with Manager output. Keep ambiguous relationships in review. Reuse the same answer after permuting input order and restarting the intake service.

For WUCHANG, the author of Simple Crimson Wings Suit documents the main package and says each of its two listed add-ons should be used with the main files. This verifies those dependency edges for the listed versions. It leaves simultaneous use of both add-ons and exact archive membership open. `AuthoredFamilyCatalogTests` uses synthetic paths and payloads to check whether the documented wording preserves one main and one optional component through intake. It also checks that ambiguous and contradictory notes stay in review. [Author’s file descriptions](https://www.nexusmods.com/wuchangfallenfeathers/mods/174?tab=files) · [Nexus author guidance](https://help.nexusmods.com/article/136-best-practices-for-mod-authors)

### Packaged lifecycle

1. Create a GUID-named temporary manager home and two synthetic registered games with harmless executable placeholders (never launched), empty game Mods folders, and preserved sentinel bytes.
2. Import a one-mod ZIP through the app's native archive picker. Verify its entry appears disabled in the actual Mods list, source SHA-256 is unchanged and no live game files are written.
3. In a separate fixture, process the game Inbox using the normal Manager UI. Verify the extracted package and visible checkbox.
4. Toggle the imported mod, Preview Mod Changes and prove the preview is read-only, Apply Changes and prove exact fake-game target bytes, then Undo and prove baseline restoration.
5. Select two ZIPs with a native multi-file picker; verify that confidently routed packages for the active game automatically appear as two disabled library rows without a separate Inbox command, preserving source hashes and fake game sentinel bytes.
6. Switch between the two registered fake games through the real WPF selector without restarting the process or altering any sentinel bytes.

The hosted acceptance workflow requires all configured cases to pass with zero skips and separate ordinary lifecycle and moved-install results for each registered profile. The per-profile test launches a disposable probe from the registered executable path. Read the job results and the per-game evidence file together.

The ordinary gate runs four early cases (three package-picker/saved-choice cases and the automatic Inbox staging/Apply case), then the twelve remaining cases, including every registered game's lifecycle and move repair. Both groups require exact case totals, zero failures and zero skips. The expensive matrix starts only after the early group succeeds; its full inventory and proof requirements remain unchanged. The prior v8.8.168 candidate failed the Inbox lookup only after the long matrix had run ([run 48021521056](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48021521056)). The v8.8.169 baseline ([run 48050849648](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48050849648)) passed all 16 cases and 74 game/repair receipts; the old three-case group took 38.7 seconds and the remaining thirteen took 37m 34.4s. Early ordering is intended to reduce wasted execution on failures, not to claim a faster successful run. The next exact full acceptance must verify the new partition.

## Warm Auto Select benchmark

The benchmark-only run on source `efd93c21c623ed5ed09d3eb6269174cbf088642d`
measured 20 invocations per already-applied library size on the same four-core
Windows runner image. The planner percentiles below were recomputed from
the raw samples using nearest rank.

| Packages | Planner p50 | Planner p95 | App completion p95 | Observed UI readiness p95 |
| --- | --- | --- | --- | --- |
| 100 | 2.04 ms | 3.41 ms | 72.79 ms | 417.27 ms |
| 1,000 | 7.45 ms | 25.89 ms | 274.61 ms | 566.36 ms |

Both fixtures recorded two full planner passes per invocation and zero isolated
fast-path candidates. The readiness measurement includes the automation probe.
Use these runs as a warm packaged baseline for this fixture and source revision.
[Workflow run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47532653743)
· [Sample artifact](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47532653743/artifacts/15937847604)

## Isolation and evidence

The v8.8.161 candidate recorded 37 full game lifecycle cases taking 44m 32s in
total and 37 repair cases taking 2m 7s. The full lifecycle median was 69.5s per
profile. Use these durations as a baseline when comparing UI Automation
lookup changes on the disposable hosted runner. The installed test looks for a\ncheckbox by the complete package name inside the Mod library grid so a similarly\nnamed package or a bulk-selection control cannot satisfy the lookup. Compare the full receipt
counts and the exercised actions alongside elapsed time. [Baseline run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47576101206)

The workflow runs only on disposable GitHub-hosted windows-2025 VMs, not on a self-hosted personal machine. Both workflow and test enforce a hosted-Windows opt-in contract. Before publishing or launching, it checks the updater namespace is empty/owned. Each fixture and candidate is beneath RUNNER_TEMP; no production game directories, downloads, or existing installed app are used. Background metadata refresh and auto-updating are disabled in test-owned settings.

The harness stops only the process it launched and deletes only a marker-verified GUID-named scratch root. The workflow outputs source SHA, published candidate executable SHA-256 and test result counts. It never shares raw user game paths or credentials. If the hosted UI cannot expose a native dialog or controls, the test fails rather than silently converting to an in-process unit test.

## Local acceptance scratch

Use `scripts/testing/Run-Tests.ps1` for standalone source verification. Its
test assemblies and build intermediates are created under a run-owned
artifacts directory and removed when the command returns. Pass
`-KeepBuildOutputs` when you need the normal project `bin` and `obj` directories
for a subsequent command. On Windows, the next standalone run can reclaim an
interrupted run's marked build directory after 24 hours and a verified restart
of the creating Windows installation on the same hardware. The marker stores
a digest of the installation and hardware IDs. Network volumes and markers
without matching machine evidence are excluded from stale collection.
The collector reads boot and machine identity once per scan when it finds an
old standalone build with a compatible ownership marker.
For a focused check, select the suite and pass the fully qualified test class.
The runner uses the same disposable build directory and fails if no test matches.

~~~powershell
./scripts/testing/Run-Tests.ps1 -Suite Core -FilterClass MhwModManager.Tests.ConflictEngineTests
./scripts/testing/Run-Tests.ps1 -Suite Integration -FilterClass MhwModManager.IntegrationTests.UpdaterStorageMaintenanceTests
./scripts/testing/Run-Tests.ps1 -Suite Automation -FilterClass MhwModManager.AutomationTests.AutoCategorySafeTraversalTests
~~~

Direct `dotnet` commands use the SDK's ordinary output locations.

For manual probes, dot-source `scripts/testing/AcceptanceScratch.ps1` and call
`New-MhwAcceptanceScratch`. Put generated installs, builds, extracted packages and
copied fixture state under the returned `Path`. Store reviewed scripts and compact
receipts separately. After the probe and its children exit, pass the returned
object to `Remove-MhwAcceptanceScratch` from `finally`.

`Test-UpdaterPackage.ps1` opts into stale collection because ZIP extraction and
verification run in the creating process. Pass `-ReclaimAfterProducerExit` only
when the run has no workers that could outlive that process. The normal test
runner can reclaim eligible scratch after 24 hours once the producer has exited.
For probes that start installers or other workers, the default keeps abandoned
scratch for review. Keep original inputs and any evidence you need outside it.

## Manual bulk intake behavior

For manual multi-archive, folder and single multi-mod-pack inputs, approved packages routed
to the **active game** now flow through the existing SmartInbox safety, duplicate archiving,
indexing and visible list refresh within the same progress operation. Unidentified,
contradictory and installer-choice packages remain uninstalled for review. Packages
routed to a **different registered game** remain queued in that game's Inbox; no foreign
game database is opened by this active-session change. Background folder-watch scans
continue to stage packages only. The hosted WPF check includes a regression
requiring that two selected archives appear as disabled mods without a separate Inbox
action; it also verifies original archive hashes and fake live game sentinels.

## Single-profile diagnostics

For a failure isolated to one game, manually dispatch **Installed WPF Mod Lifecycle Acceptance** with `diagnostic_profile` set to the exact ID from `tests/fixtures/discovered-games/games.json`, for example `risk-of-rain-2`. The disposable Windows runner packages the requested revision and runs both the installed lifecycle and moved-executable repair for the selected fixture. The separate diagnostic artifact records both receipts and the test log, even if either scenario fails. Leave the warm-library benchmark input off.

Use the ordinary full matrix for PR and release acceptance. The single-profile job writes `diagnostic-profile.json` and has no path to produce `proof.json`. It measures one synthetic profile and supplies no evidence for other profiles or full package acceptance.

## Not yet established

The publish-from-source fixture is not signed/immutable release installation. Solid RAR/7z, real large Sifu/Stellar Blade mod sets, 500-mod performance, folder picker drag/drop, third-party game loading and injected crash/power-loss recovery remain distinct acceptance tasks (#791, #735, #793). No results may be claimed until exact-head hosted UIA job succeeds and all checks have terminal status.
