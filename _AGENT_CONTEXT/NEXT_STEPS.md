# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Verify and publish v8.8.154 through the Windows Release Gate after source integration. Verify hosted update and rollback and the installed Browse Mods flow separately.

Latest verified v8.8.153 Windows source: `aa07c53ba9b556c2fa4cfaedbff52a89007f8bf8`; run `47180956652` (0 failures).

Verified immutable GitHub release: [updater-main-691](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-691), exact source `aa07c53ba9b556c2fa4cfaedbff52a89007f8bf8`, ZIP SHA-256 `493740ba85991bf632d5924edeba5c19c86dd5e8419c4ecbfcc61d356c03d1b0` and manifest SHA-256 `852c04fcaa4c79b88da300e943504b774c2ebf24403a5c8e45eb3d189fc8c2c5`. Public release and tag ref independently match the built artifact.

[Hosted updater E2E](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47183404699/job/144528973479) confirmed build 691 from build 60 and restored build 60 after an injected failure. [Exact updater receipt](EVIDENCE/updater-installed-client-e2e-v8.8.153.log). Physical Heaven2 build 691 and workspace behavior still require verification.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks bounded endurance and remaining fault scenarios beyond the physical build 687 and hosted build 691 receipts.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
