# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Current v8.8.160 Windows verification: source `27b914060a0542c7e12094176096d23fae2cc039`; run `47572714722` (0 failures).

Verified immutable GitHub release: [updater-main-724](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-724), exact source `27b914060a0542c7e12094176096d23fae2cc039`, ZIP SHA-256 `7b0b522120dd5dc4633af786588200e4065f69b957089dbf7f651304c6445e93` and manifest SHA-256 `40cc3d3f54d522375baa73b8c5158c1e579e2df9211447401d054f8d324fe357`. Public release and tag ref independently match the built artifact.

The [hosted installed-client run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47574088629) passed update and rollback for build 724. The [physical Heaven2 readback](https://github.com/fengie/heaven-toolbox/actions/runs/47575604267/job/145848081363) observed running build 711. Verify actual adoption separately.

Track [v8.8.161 release verification](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47580941954) on integrated source `37f6cb1665a3bd733e343ea7ebb8dfec224d31a7`. Verify immutable publication, hosted update and rollback, and physical Heaven2 adoption separately.

Verify the v8.8.162 [authored-family candidate](https://github.com/fengie/Heaven-Mod_Manager/pull/1126) through the packaged folder picker. Confirm both ambiguous sources stay in review, the valid family and standalone package are registered, and original files remain byte-for-byte unchanged.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 724.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
