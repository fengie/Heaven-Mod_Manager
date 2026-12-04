# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Verify and publish v8.8.156 through the Windows Release Gate after source integration. Verify the exact updater asset digests, hosted update and rollback, and the applied-state and staging columns on an installed client.

Latest published Windows verification covers v8.8.155 source `602186d0b64f352bc9bc264caccb46fc4d6bb523` in run `47402824354` with zero failures.

Verified immutable GitHub release: [updater-main-699](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-699), exact source `602186d0b64f352bc9bc264caccb46fc4d6bb523`, ZIP SHA-256 `2f640ad93e0fc9a579a005910bcd83fdacc71dc9689ef6c71ed80192886bdd2f` and manifest SHA-256 `a148252215b249b7a4e67e95d2c948f05fc7e04586c35fff5e1b08e7771b0842`. Public release and tag ref independently match the built artifact.

[Hosted run 47404976938](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47404976938) confirmed the update from build 60 to 699 and restored build 60 after an injected failure. The [exact updater receipt](EVIDENCE/updater-installed-client-e2e-v8.8.155.log) records both outcomes. Physical Heaven2 adoption remains pending. Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The latest verified hosted receipt covers build 699.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
