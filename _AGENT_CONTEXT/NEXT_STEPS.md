# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

After v8.8.155 source integration, verify the exact Windows Release Gate source and both updater asset digests. Then verify hosted update and rollback and actual Heaven2 adoption independently.

Previous v8.8.154 Windows verification: source `bfb3f4c2247aef030714d55a4cd7f39256063864`, run `47330291678` (0 failures).

Verified immutable GitHub release: [updater-main-694](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-694), exact source `bfb3f4c2247aef030714d55a4cd7f39256063864`, ZIP SHA-256 `e043e6708229a800647f4037da61b5843dd2ea15410a986b3cec33588f99688b` and manifest SHA-256 `b003f9601e6c8fa55893897c587599ad7befcfc6e5a2e3e5df793e791f2d6a78`. Public release and tag ref independently match the built artifact.

[Hosted attempt 2](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47333044685/attempts/2) confirmed the update from build 60 to 694 and restored build 60 after an injected failure. [Exact updater receipt](EVIDENCE/updater-installed-client-e2e-v8.8.154.log). Physical Heaven2 adoption is pending.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 694.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
