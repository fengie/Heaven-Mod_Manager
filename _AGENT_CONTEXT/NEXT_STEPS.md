# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Verify the v8.8.164 packaged folder picker. Confirm a conflicting family inside a mixed archive stays in review and the independent package still imports.

Last closed v8.8.163 Windows verification: source `fc023a85c6d767e6b41df9277bea3afad6337886`; run `47603972859` (0 failures).

Verified immutable GitHub release: [updater-main-727](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-727), exact source `fc023a85c6d767e6b41df9277bea3afad6337886`, ZIP SHA-256 `b133e2324dcadcdd89f80464a1190e6c081d6bfdcf673b9e24ed9f15689f1417` and manifest SHA-256 `b6354dbcf903c2c7d4bff6aec65f62ba30fc1f24b93e0fc5cde8045652032916`. Public release and tag ref independently match the built artifact.

The [hosted installed-client run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47605259848) verified update to build 727 and restoration of build 60 after an injected failure. See the [durable receipt](EVIDENCE/updater-installed-client-e2e-v8.8.163.log). The [post-publication H2 readback](https://github.com/fengie/heaven-toolbox/actions/runs/47605738113/job/145943788795) observed a closed build 725 installation at 03:56 UTC on December 6. Physical build 727 adoption and independent public publication remain open.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 727.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
