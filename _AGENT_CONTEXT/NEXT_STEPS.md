# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Complete the [v8.8.160 release gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47572714722) for merged source `27b914060a0542c7e12094176096d23fae2cc039`. [Packaged folder-picker and lifecycle acceptance](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47568299949) passed for the matching tree. Check the immutable build, hosted updater confirmation and rollback, and installed mixed-folder intake on Heaven2.

Verify the v8.8.161 updater cleanup candidate through its native gates. After integration, check the immutable release, hosted update and rollback, and physical Heaven2 adoption. Keep earlier verified release and rollback evidence.

The preceding v8.8.159 [immutable build 722](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-722) matches source `84a1622ca53c99ae9e15fedeefcf23ea2825670e`. Its [Windows release gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47558881904) and [hosted installed-client update and rollback](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47560216949) passed. Physical build 722 acceptance remains open.

Last closed Windows verification was v8.8.158 source `74e4c173818f72085b96c81d279b585070a4c4be`, run `47505443591` with zero failures.

Verified immutable GitHub release: [updater-main-711](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-711), exact source `74e4c173818f72085b96c81d279b585070a4c4be`, ZIP SHA-256 `a39b13f5c27cbdc05899da9a89b94e8513933df83e6bb4830c4de0ab89114e5e` and manifest SHA-256 `8e018ab216cd8d5056db6b432dc0e1a0f9e42a7e8c0fdcaa90429bd4a5340eae`. Public release and tag ref independently match the built artifact.

[Hosted installed-client run 47506687037](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47506687037) confirmed build 711, restored build 60 after an injected failure, and preserved all four user-file sentinels. See the [durable receipt](EVIDENCE/updater-installed-client-e2e-v8.8.158.log). Physical Heaven2 acceptance remains open. Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 722.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
