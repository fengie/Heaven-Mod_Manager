# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Run the Windows Release Gate on the exact v8.8.158 source after the handoff metadata repair. Verify the published tag and asset digests, then verify an installed-client update and injected rollback using the new release. The first [v8.8.158 run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47502837699) stopped at the handoff-version check and published no release.

Last successful Windows verification was v8.8.157, source `50ef919a3e0dd3c72d8877e61a561ffbc1b63e08`, run `47471178971` (0 failures).

Verified immutable GitHub release: [updater-main-706](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-706), exact source `50ef919a3e0dd3c72d8877e61a561ffbc1b63e08`, ZIP SHA-256 `235d18b3cd990b7fe8feea91b24dc47aa1b2139e3d2f4507ddfb167924d70065` and manifest SHA-256 `8960928d65322d01547f8f5c17dd31962461a1906b1fa3452aebd0e12af974e7`. Public release and tag ref independently match the built artifact.

[Hosted run 47472512311](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47472512311) confirmed the update from build 60 to 706 and restored build 60 after an injected failure. All four synthetic user-file hashes matched. Physical Heaven2 adoption remains open under #793. See the [installed-client receipt](EVIDENCE/updater-installed-client-e2e-v8.8.157.log). Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 706.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
