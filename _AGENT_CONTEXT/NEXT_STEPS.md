# Heaven Mod Manager — ordered next actions

Canonical source and verification state: [CURRENT_REVISION.json](CURRENT_REVISION.json). Current work and ownership: [PROJECT_PLAN.md](PROJECT_PLAN.md). This is a compact successor queue, not a replacement for those sources.

## Current release acceptance

Current v8.8.168 exact-source release and installed-client verification remain pending. Last verified v8.8.167 Windows source: `2acdfd6f5e9dd0942a984009f619494213b332ae`; run `48005587580` (0 failures).

Verified immutable GitHub release: [updater-main-731](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-731), exact source `2acdfd6f5e9dd0942a984009f619494213b332ae`, ZIP SHA-256 `18c1b2792c7bedd22d382eb5b145339bbbe678dc581153406228b6189a427614` and manifest SHA-256 `564bd99050cca8ca193bd3a25bd811814fd78ee56799a50beeb8f4eabb0891c0`. Public release and tag ref independently match the built artifact.

Build 731 also passed hosted update/rollback ([receipt](EVIDENCE/updater-installed-client-e2e-v8.8.167.log), run 48007195265). These receipts do not establish physical installation on Heaven2. Continue real archive corpus, installed UI latency, recovery and independent publisher-trust work from _AGENT_CONTEXT/PROJECT_PLAN.md.

## Persistent product acceptance

1. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791): verify large real RAR/7z and mixed Sifu/Stellar Blade/MHW collections, unknown-game review, real Explorer drag/drop and bounded recovery.
2. [#735](https://github.com/fengie/Heaven-Mod_Manager/issues/735): measure installed-WPF p50/p95 with 100–10,000 mods and correctness/memory baselines before optimizing.
3. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669): prove safe bounded storage reclamation, crash/cancel endurance and test-owned cleanup.
4. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793) tracks physical adoption, bounded endurance and remaining fault scenarios. The [hosted updater receipt](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/47614012098) confirmed build 728 and rollback. The [H2 readback](https://github.com/fengie/heaven-toolbox/actions/runs/47615422074/job/145974342605) observed a closed build 727. Build 728 physical acceptance and the real library corpus remain open.
5. [#558](https://github.com/fengie/Heaven-Mod_Manager/issues/558) and the Browse UX queue: finish provider-compliant discovery and catalog-scale acceptance; preserve offline/partial-failure behavior.
6. RECOVERY-005 and RECOVERY-007 track remaining installed Windows UI and game-discovery acceptance.
7. [#786](https://github.com/fengie/Heaven-Mod_Manager/issues/786), [#350](https://github.com/fengie/Heaven-Mod_Manager/issues/350), [#354](https://github.com/fengie/Heaven-Mod_Manager/issues/354): renew provider compliance evidence and preserve external publisher/security prerequisites.
8. Preserve existing privacy/legal/accessibility controls. Accounts or hosted personal data, analytics or ads, payment, tracking/cookies, marketing, minors' personal data, telemetry uploads and new bundled assets trigger a renewed review before release.

Every successor must read and preserve _AGENT_CONTEXT/CONTINUITY_PROTOCOL.md and active _AGENT_CONTEXT/LEARNED_RULES.md, and require its own successor to do the same. Do not break the chain.
