# v8.8.173 - recovery candidate acceptance pending

Canonical state: `fengie/Heaven-Mod_Manager@main`. Bootstrap `fengie/heaven-toolbox@main`. Prior verified [build 732](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-732) targets `6e82d118db79824193f941c2485eae3a9de9e496` (v8.8.168).

v8.8.173 preserves the previous conflict winner rule through interrupted deployment and committed Undo. Candidate and installed acceptance are separate. [#1178](https://github.com/fengie/Heaven-Mod_Manager/issues/1178)

v8.8.172 requires a matching process lease before publishing or cleaning import scratch. Exact release verification and physical acceptance remain open.

Version 8.8.171 integrated at `21ab11e9622c5776f85931bfea34d14af185e990`. [Windows Release Gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48732248236) owns its separate publication evidence.

Published [build 735](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-735) (v8.8.170) targets exact source `ae5339d386cb85c3f98ada3eff9d61086ebd286f` and passed hosted Windows update and rollback. The latest physical Heaven2 observation found build 733 installed with Manager closed.

Follow [Resuming release work](AGENTS.md#resuming-release-work), [current release acceptance](_AGENT_CONTEXT/NEXT_STEPS.md#current-release-acceptance) and the [verification boundary](#verification-boundary). Reconcile canonical release evidence before claiming publication or physical adoption.

**Mandatory recursive continuity:** Every successor must read and inherit the full `_AGENT_CONTEXT/CONTINUITY_PROTOCOL.md` and active `_AGENT_CONTEXT/LEARNED_RULES.md`. Every successor must propagate these Core Rules and Learned Rules to the next agent, who must require its own successor to do the same. Do not break the chain. Neither prior chat history nor an earlier read substitutes for fresh project state.

## Integrated source and exact evidence

- **v8.8.147** — Explicit Apply commits staged choices. Verify publication and update/rollback under #793, then canonical Heaven2 use and preservation of primary and unmanaged bytes under #946.

- **v8.8.146 source:** [#986](https://github.com/fengie/Heaven-Mod_Manager/pull/986) integrated at `5a97cb34242c5b5bf2d1f6791a06cf7bdb6f77bd`; exact-head Feature 45704981417, Startup Performance 45704981205, packaged WPF 45704981295, Product Security 45704981433 and AutoUpdate 45704981269 passed. [Main Windows Gate 45712238130](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/45712238130) passed verification/build; publication skipped for the unchanged version. The subsequent updater workflow classified no new publication and skipped real update/rollback.

- Earlier releases and detailed evidence: see [_AGENT_CONTEXT/CURRENT_STATE.md](_AGENT_CONTEXT/CURRENT_STATE.md), [_AGENT_CONTEXT/PROJECT_PLAN.md](_AGENT_CONTEXT/PROJECT_PLAN.md), and [CHANGELOG.md](CHANGELOG.md). Build 641 (v8.8.142) passed hosted update/rollback; build 639 (v8.8.141) shipped Crimson staging only, with no verified live PAZ/ASI/loader writes. Historical evidence remains in Git and the linked records.

- The **Installed files** tab lists read-only mod evidence from registered games, previous installations, Steam Workshop, and discoverable standalone game folders. Filter the list by game, location, or evidence.
- The inventory identifies backed Workshop records, known external loader footprints, and Unreal mod containers. Local file evidence does not establish that the game loads a mod. Verify uncertain entries before making changes.
- Independently selectable Unreal packages in existing library folders now appear as disabled catalog entries. Existing choices and original sources are preserved. Collections with unresolved variants or companion files still require review. [#926](https://github.com/fengie/Heaven-Mod_Manager/pull/926)
- The real-library source test found both active and older installs, removed 507 stock-file review entries, and retained the expected Workshop and loader evidence. [Inventory change](https://github.com/fengie/Heaven-Mod_Manager/pull/925)

- Empty local folders no longer create catalog entries. Existing rows keep their saved state and show an actionable error if their selected source folder is empty. [#919](https://github.com/fengie/Heaven-Mod_Manager/pull/919)
- Nested, project-qualified Unreal packages can be identified independently. Ordinary loose PAK groups use the game's mod subdirectory on supported profiles. Explicit mirrored destinations stay intact, and incomplete or ambiguous packages require review. [#920](https://github.com/fengie/Heaven-Mod_Manager/pull/920)
- To repair an older package index, filter the Mods list to the intended packages and use the scoped index rebuild. Check the matching game paths before choosing a reviewed package.

- Historical v8.8.118 updater proof and closure are retained in [PR #899](https://github.com/fengie/Heaven-Mod_Manager/pull/899).

## Verification boundary

Predecessor v8.8.168 Windows Gate `48043469677` passed for `6e82d118db79824193f941c2485eae3a9de9e496` with 0 failed checks. Evidence `_AGENT_CONTEXT/EVIDENCE/v8.8.168-heaven-windows-closure.log`.

Verified predecessor `updater-main-732`; [publication receipt](_AGENT_CONTEXT/CURRENT_REVISION.json). Hosted [update/rollback receipt](_AGENT_CONTEXT/EVIDENCE/updater-installed-client-e2e-v8.8.168.log) passed for build 732.

Verify changes to source, workflow, tests or release inputs again. Evidence-only commits retain the tested source identity.

## Unresolved risk and acceptance

- **Unresolved risk:** [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791) retains genuine hundreds-mod Sifu/Stellar Blade/MHW corpus, large solid RAR/7z, nested mixed-game, installed WPF Explorer drag/drop/progress/cancel and p50/p95 acceptance. Small genuine RAR4/RAR5/7z format regressions merged via #850 and passed [main Windows Release Gate 44047541323](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44047541323); they do not prove these larger workloads.
- [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks broader on-device endurance and fault cases beyond the verified build 687 installation.
- [#817](https://github.com/fengie/Heaven-Mod_Manager/issues/817) source-level release continuity repair [PR #852](https://github.com/fengie/Heaven-Mod_Manager/pull/852) is integrated at `main@687607cfa3466bd2f55f29f0a333cceaf4c4b4ec` after all five exact-head gates passed. Bounded source/receipt and next-step sync now reject stale candidate preambles; keep root README/CHANGELOG publication-neutrality for the next serialized version, and distinguish packaged release from physical installation.

Preserve security, privacy, publisher ownership, rollback and source-bound verification. Every successor must recursively propagate the continuity protocol and active Learned Rules to the next agent again. Do not break the chain.

For Iceborne armor recovery, see PR #913.
