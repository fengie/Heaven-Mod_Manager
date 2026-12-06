# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Current v8.8.161 Windows verification: source `37f6cb1665a3bd733e343ea7ebb8dfec224d31a7`; run `47580941954` (0 failures).

Verified immutable GitHub release: [updater-main-725](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-725), exact source `37f6cb1665a3bd733e343ea7ebb8dfec224d31a7`, ZIP SHA-256 `199ccaa4b6b1f9d8324fac0cabcedf1de7324e89e098b86c55e5443f56242517` and manifest SHA-256 `3751f68f12e4e6eff78e60d58edba9894989340d3f38951588987fc4cab9edb3`. The canonical release and tag ref independently match the built artifact.

The [hosted installed-client run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47582309951) confirmed build 725 and verified restoration of build 60 after an injected failure. See the [durable receipt](EVIDENCE/updater-installed-client-e2e-v8.8.161.log). Physical Heaven2 adoption and independent public publication remain open.

The v8.8.162 [packaged run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47592571775) passed all 74 lifecycle and repair receipts and the mixed-folder picker case. Its [canonical release gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47598447839) was running at this checkpoint.

Verify the v8.8.163 [authored-family candidate](https://github.com/fengie/Heaven-Mod_Manager/pull/1130) through the packaged folder picker. Confirm the game declaration stays outside captured mod files, the family remains linked, and unresolved input stays available for review.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 725.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
