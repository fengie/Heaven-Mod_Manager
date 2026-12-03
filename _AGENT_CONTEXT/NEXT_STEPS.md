# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

For v8.8.153, verify source integration and the normal Windows Release Gate before verifying immutable publication. Then verify hosted confirmation and rollback, install through the normal updater, and check workspace behavior on Heaven2.

Immutable [v8.8.152 updater-main-687](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-687) is verified at source `1595c046df236a671bb2c18ad01c24ffdf268aad`. [Windows Gate 47105395901](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47105395901) passed. The [publication receipt](CURRENT_REVISION.json) records both asset digests.

[Hosted updater attempt 2](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47107562217/attempts/2) upgraded build 60 to 687 and restored build 60 after an injected failure. [Heaven2 acceptance](https://github.com/fengie/Heaven-Mod_Manager/issues/793#issuecomment-7378727827) separately verified build 687 and the original Apply outcome, with all three mods enabled and zero pending changes.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks bounded endurance and remaining fault scenarios beyond the installed build 687 and hosted rollback receipts.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
