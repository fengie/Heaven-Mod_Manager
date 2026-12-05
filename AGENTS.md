# Agent Instructions — Heaven Mod Manager (MHW product)

This repository, `fengie/Heaven-Mod_Manager@main`, is the canonical working state for the MHW Manual Mod Manager product only. The mandatory global programming-agent bootstrap, reusable engineering doctrine, shared Git policy, personal plugins, Heaven Bridge, Agent Control, and reusable operator/developer tools are owned by `fengie/heaven-toolbox@main`.

## Authority and truth

Higher-priority platform/safety instructions and the user's current explicit request outrank repository guidance. For MHW work, fresh MHW repository/runtime evidence defines product truth. Heaven Toolbox defines reusable global defaults; MHW defines only MHW-specific source, tests, `_AGENT_CONTEXT/`, product workflows/scripts, bugs, plans, release state, evidence, and continuity.

Do not recreate independent global training, plugin, bridge, Agent Control, or shared-tool copies in this repository. Reusable changes land in Heaven Toolbox first. MHW may keep only product-specific adapters when a real product dependency requires one.

## Mandatory Toolbox-first bootstrap

Before any task-specific reasoning, answering, planning, dispatch, or action, every agent and recurring worker must complete this bootstrap:

1. Refresh exact `fengie/heaven-toolbox@main`.
2. Read Toolbox `AGENTS.md`, `_AGENT_TRAINING/README.md`, `_AGENT_TRAINING/AGENT_OPERATING_STANDARD.md`, and `GLOBAL_GIT_DIRECTIVE.md`.
3. Load only additional Toolbox trainer/tool documents that are task-relevant.
4. Refresh exact `fengie/Heaven-Mod_Manager@main`, current ownership/PR/branch state, and the assigned worktree/head.
5. Read this file and `_AGENT_CONTEXT/CURRENT_REVISION.json`.
6. Read `_AGENT_CONTEXT/CONTINUITY_PROTOCOL.md` in full at startup, then use the MHW context index/router to retrieve only task-relevant `LEARNED_RULES.md`, `BUG_PRECEDENTS.md`, architecture, verification, policy, and other project context.
7. Immediately before integration or destructive mutation, refresh MHW canonical state and ownership again and preserve unique concurrent work.

### Start ordinary GitHub issue work without a checkout

For ordinary source work that starts from a GitHub issue, verify the authenticated owner, Manager main, this file at that revision, and the original issue through GitHub. After the bootstrap reads above, follow the [shared projectless task lookup](https://github.com/fengie/heaven-toolbox/issues/1365#issuecomment-7254752651) before planning, using the original Manager issue as the only task input. The guide selects the shared launcher on verified Toolbox main when available and provides bounded authenticated GitHub reads when the launcher is absent.

Resolve current Toolbox main independently for research and keep the [declared capability pin](.heaven/toolbox-subscriptions.json) as inheritance lineage. Verify exact source and applicability before reuse. If identity, access, freshness, or scope cannot be verified, record the gap and hold the affected reuse. Keep private evidence in the authorized session. Continue to use the existing Manager layout, ownership, review and publication rules and any applicable managed admission.

### Research from a verified Toolbox checkout

Use the Toolbox commit verified in step 1 when looking up prior work. With `$Toolbox` set to that checkout, `$ToolboxSourceSha` to the full verified main commit, and `$Task` to the current question, run the existing reader during research:

```powershell
node (Join-Path $Toolbox 'tools/agent-control/research-preflight.mjs') --root $Toolbox --scope fengie/Heaven-Mod_Manager --source-sha $ToolboxSourceSha --task $Task
```

Check the returned `sourceSha`, then verify relevant candidates against their cited evidence and the current Manager implementation or test. If the reader reports a revision mismatch, reconcile the checkout with the verified revision before using a receipt. For older Manager work, search the local history at the Manager commit verified in step 4 (`$ManagerSourceSha`), for example `git grep -n -i -e 'first-chance' $ManagerSourceSha -- _AGENT_CONTEXT`. Use the resulting rule, precedent or evidence file to locate its implementation and regression test. The shared reader indexes committed Toolbox findings scoped or shared with Manager. Local evidence, earlier Git revisions and issue receipts have separate coverage. Compare reuse with the smallest change and record the outcome on the existing task.

When a MHW-specific rule and a generic Toolbox default differ, the more specific current MHW project rule applies unless it conflicts with higher-priority instructions or the user's current direction. A stale local cache of Toolbox is never authoritative over current Toolbox `main`.

## Resuming release work

Reconcile a handoff against the [published releases](https://github.com/fengie/Heaven-Mod_Manager/releases) before scheduling release or updater work. Open the intended immutable updater tag, verify its source commit and asset digests, then find the Windows Release Gate and Updater Installed Client E2E runs for that exact commit under [Actions](https://github.com/fengie/Heaven-Mod_Manager/actions). Check the relevant product issue for a physical installation receipt identifying the same build and source. Reuse completed checks and carry forward only the open acceptance. The handoff and CURRENT_REVISION capture evidence as of their recorded source. A newer main commit or an older pending instruction alone cannot establish what was released or installed.

Follow the [updater signing runbook](docs/release/updater-signing-design.md#operator-procedure) for release provenance, Authenticode and independent signing. Verify each separately and keep #350 and #354 open until their production evidence is verified.

## Execution contract

Default flow remains **inspect → understand → choose the smallest coherent task → implement → test → verify → integrate → document → hand off**.

Planning is not completion unless the user asked for analysis only. Reproduce defects before fixing them when practical, preserve separation of concerns, fail closed at destructive/security boundaries, and do not weaken tests or controls merely to get green.

Run the narrowest useful check first, then broaden according to risk and repository gates. Evidence attaches to exact source/artifacts; never claim a build, test, runtime check, merge, push, release, or fix that was not observed.

## MHW project invariants

MHW-specific safety, filesystem, transactional deployment, updater/release, process ownership, dependency resolution, UI lifetime, and machine-routing invariants live under `_AGENT_CONTEXT/` and product code/tests. The permanent continuity constitution is `_AGENT_CONTEXT/CONTINUITY_PROTOCOL.md`; Core Rules require explicit user authorization to change.

The canonical active/recovery ledger is `_AGENT_CONTEXT/PROJECT_PLAN.md`. Branch cleanup means integrate or extract useful unique work before deleting a ref; archive-only preservation is not completion.

## Git and visible progress

Follow the current `fengie/heaven-toolbox@main:GLOBAL_GIT_DIRECTIVE.md`. Finished owned work belongs on verified remote `main`; temporary branches and PRs are coordination mechanisms, not completion states. Never force-push shared/canonical history, and verify that intended tree semantics survived integration.

Every meaningful integrated MHW product change set updates root `README.md`, `CHANGELOG.md`, and `VERSION.txt` with synchronized version metadata. Coordinate version bumps against fresh `main`.

The README is a current-state surface, not the historical release ledger. Its release section must show **at most three patch summaries**: the current version and the two immediately preceding patches. When a new patch lands, add it at the top and remove the oldest README patch entry instead of appending indefinitely; preserve complete history in `CHANGELOG.md` / GitHub Releases. Documentation-only cleanup that merely repairs README/version drift or enforces this retention policy does not consume a new product patch number by itself.

## Collaboration and continuity

Use one primary owner per mutable boundary. Senior context is best spent on architecture, difficult reasoning, review, integration, and verification; bounded mechanical work may be delegated when that is actually cheaper to synthesize.

A completed task must leave durable successor context that works without private chat history: exact revision, what changed, checks actually run, integration state, unresolved risks/assumptions, and ordered next actions.

Each successor must inherit and preserve `_AGENT_CONTEXT/CONTINUITY_PROTOCOL.md`, active Learned Rules, and the current project plan, and must propagate the same continuity obligation to the agent after them. Do not break the chain.
