# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Current v8.8.162 Windows verification: source `6b2b16248362a47cfec29f1d233c910d8b43f911`; run `47598447839` (0 failures).

Verified immutable GitHub release: [updater-main-726](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-726), exact source `6b2b16248362a47cfec29f1d233c910d8b43f911`, ZIP SHA-256 `edafcd66053946d7d834d9b881a35f38e27fd4a3e5bb10ed0ac7573e41b3b2ec` and manifest SHA-256 `57997bad3ec19b75f4d63857fc46e983581df48b38f702f96e6cd7274b8e131f`. Public release and tag ref independently match the built artifact.

The [hosted installed-client run](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47599675904) verified update to build 726 and restoration of build 60 after an injected failure. See the [durable receipt](EVIDENCE/updater-installed-client-e2e-v8.8.162.log). The [H2 host receipt](https://github.com/fengie/heaven-toolbox/actions/runs/47599812565/job/145925195741) recorded a closed build 725 installation at 2026-12-06 02:45 UTC. Physical build 726 adoption and independent public publication remain open.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 726.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
