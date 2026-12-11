# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Verify the exact signed v8.8.175 build on Heaven2 using existing-library refresh, nested imports, dashboard navigation, and Apply + Undo in a disposable game and library.

v8.8.174 [build 739](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-739) targets exact source `180cdf54fd3aa47af8b6fa34c1acf81dc685d695`. It passed the [Windows release gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48816284404) and [hosted updater acceptance](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48818613707). The installed binary was verified on Heaven2.

Version 8.8.171 integrated at `21ab11e9622c5776f85931bfea34d14af185e990`. [Windows Release Gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/48732248236) owns its separate publication evidence.

Published [build 735](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-735) (v8.8.170) targets exact source `ae5339d386cb85c3f98ada3eff9d61086ebd286f` and passed hosted Windows update and rollback. See the later build 739 receipt above.

Verified immutable GitHub release: [updater-main-732](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-732), exact source `6e82d118db79824193f941c2485eae3a9de9e496`, ZIP SHA-256 `fe96597d5fc11cd28b9f64c699517d30b5b7a750d0261a5068dae1511083de07` and manifest SHA-256 `78576a772edfecb5957077473583a3b8556dc845475503ce1c1bdea523c1cdc1`. Public release and tag ref independently match the built artifact.

Build 732 also passed hosted update/rollback ([receipt](EVIDENCE/updater-installed-client-e2e-v8.8.168.log), run 48045366360). These receipts do not establish physical installation on Heaven2. Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The [hosted updater receipt](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47614012098) confirmed build 728 and rollback. The [H2 readback](https://github.com/fengie/heaven-toolbox/actions/runs/47615422074/job/145974342605) observed a closed build 727. Build 728 physical acceptance and the real library corpus remain open.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
