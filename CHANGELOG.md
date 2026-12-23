# v8.8.211 — December 23, 2026

Latency reports now show how many operations finished and how many had usable timings. Missing or invalid durations no longer stop the export or hide completed work.

# v8.8.210 — December 23, 2026

Updater tests now stage simulated updates in temporary profiles. A separate Windows machine checks that resuming an update confirms the existing launch without opening a second copy.

# v8.8.209 — December 14, 2026

Drag the bottom grip to change height, the right grip to change width, or the corner to change both. Double-click a grip to reset that panel. In Needs attention, shrink Suspected problem mods and expand the conflicts table independently. Panel sizes last while the view is open.

# v8.8.208 — December 14, 2026

In Mods, open Components and add-ons to switch armor variants independently. Enabling a matched sub-mod stages its main and replaces competing options. Turning off the sub-mod restores the main in the plan. Review saved links separately when they include other outfits. Search manual collections by armor name. Mixed or uncertain captures stay labeled for review.

# v8.8.207 — December 14, 2026

Treat as Main Mod + Add-ons now opens an unchecked list of individual sources. Link only the add-ons you select and keep unrelated alternatives available for conflict review. To correct a previous manual grouping, select the group in Mods and use Separate add-on beside the affected component.

# v8.8.206 — December 14, 2026

Stage enable selected checks bulk selections immediately. For MHW, choose one provider per conflicting outfit, then review remaining file sets. Compare suggestions, go back or review your picks before saving each group. Identical outfit copies share a choice when no exact rule distinguishes them. Apply still controls game files.

# v8.8.205 — December 14, 2026

Stage All skips indexed copies of Manager. In deployment review, compare conflicting outfits by model, suggest choices by coverage and load order, and change any pick before saving. For other file conflicts, choose one complete source per set while keeping unrelated parts active. Saved preferences survive Discard and can be undone separately from Apply.

# v8.8.204 — December 14, 2026

- When Sifu or another Unreal game has conflicting PAK assets, review shows the asset count, a conflicting pair and both filenames. Stage off either package to recheck the remaining selection. Only Apply changes game files.

# v8.8.203 — December 14, 2026

- Manager now offers individual checkboxes for complete CNS outfits with trailing commas in their definitions. Apply creates valid JSON without modifying the originals. Review rows identify missing or multiple PAKs and invalid JSON lines.

# v8.8.202 — December 14, 2026

- When you select a mod, Manager can offer required local packages together. Review the names and include only sources you trust. Apply Mod Changes installs the selection together. WUCHANG Steam detects complete Mod Enabler packages by layout.

# v8.8.201 — December 14, 2026

- Updated Microsoft.Data.Sqlite and System.IO.Hashing to 11.0.1. No library migration is required.

# v8.8.200 — December 14, 2026

- If Manager cannot read your settings, it leaves the file alone and starts with temporary settings and automatic mod activation off.
- If a save fails, Manager keeps your changes in memory and shows an error with a diagnostic reference. Check file access before closing Manager.

# v8.8.199 — December 14, 2026

- In Outfits, press Ctrl+F to find armor, a model ID or an outfit. Enter selects the first match and Esc clears the search. Scroll Outfit options separately from the armor list.
- Choose a base outfit and layer compatible pieces over it. Identical sources share an option. Overlapping changes still require review.
- Select supported WUCHANG clothing and material patches individually. Select All explains which entries need review or a choice in Details.
- See separate totals for managed mods, files detected on disk and read-only references.

# v8.8.198 — December 13, 2026

- Select supported Custom Nanosuit System outfits individually, including choices with shared assets. Bundled and unresolved entries remain separate. Refresh keeps existing choices stable.
- Return to Manager after adding or removing files to refresh the current game. On disk identifies detected files and does not confirm loading in game.

# v8.8.197 — December 13, 2026

- Manager now distinguishes Windows access failures from HTTP 401 and 403 responses. The error alert and Settings show the same reference for the update attempt. Check the reported cause before retrying. Your current version stays active.

# v8.8.196 — December 13, 2026

- Use Older and Newer to review up to 20 errors in the current alert. Details follows the selected error and shows whether Manager saved its report.
- Dismiss clears this list. Switching games clears it too. Saved reports remain in local storage.

# v8.8.195 — December 13, 2026

- Select Details on an ERROR alert to see recovery steps and the matching reference. Select Summary to return.
- Manager checks the saved report against the failed operation. If storage silently drops it, the alert warns you and keeps the reference visible.

# v8.8.194 — December 13, 2026

- Switching games keeps read-only library references separate from managed choices. External and CNS entries show a read-only badge.
- Preview checks larger supported PAK files for conflicting assets, including Sifu character replacements with different filenames.
- Incomplete checks report how many packages could not be inspected. Review those packages before applying. Unchanged deployments are not rescanned automatically.

# v8.8.193 — December 13, 2026

- Recovery checks the saved directory identity before removing an empty scratch folder. A replacement at the same path stays untouched.
- If a crash interrupts identity recording, Manager leaves any unverified scratch folder in place and logs the skipped cleanup.

# v8.8.192 — December 13, 2026

- Press Enter in search to reveal a matching option in the selected collection.
- The selection toolbar counts pending packages, including swaps inside one row. Deselect All also clears collections and read-only references.
- Armor details distinguish a preferred provider, normal load order, mixed providers and partial coverage.
- Switching between identical outfit files now reports the provider change. Repeating a choice reports when nothing changed.
- If the saved choice cannot be confirmed, check History before retrying. Manager logs the failure.

# v8.8.191 — December 13, 2026

- Stellar Blade keeps named optional add-ons off during discovery. Choose components individually. Sifu groups authored options without toggling an unrelated extra.
- Search outfit references and incomplete packages. All clears filters. Resize or collapse bottom details without discarding staged changes.
- Inventory read failures show an ERROR reference. Reopen Installed files to retry.
- Known issue: Auto Select can propose unchosen add-ons and count a collection as one change. Review individual components before applying.

# v8.8.190 — December 13, 2026

- Outfits shows the providers supplying the equipped pieces. A manual copy gets a matching mod name only when one source matches all its model files.
- Scrolling past external references keeps staging checkboxes and review actions on managed mods.

# v8.8.189 — December 13, 2026

- A failed library operation shows an ERROR panel across tabs. Copy its reference to locate the matching local diagnostic report.
- Dismiss the panel when finished. Cancellation stays quiet. If the report cannot be saved, the panel says so.

# v8.8.188 — December 13, 2026

- Inspect Existing Mod Layouts includes family members and scans each installed folder once. Loose main files appear alongside nested options.
- Results use the workspace theme and leave room for the file list in small windows. Inspection does not import or enable mods.

# v8.8.187 — December 12, 2026

- The startup window, navigation and mod table use warm black surfaces, ivory text and gold selections.
- The red app mark stays distinct from actions. Keyboard focus and operation details follow the same palette.

# v8.8.186 — December 12, 2026

- Inspect Existing Mod Layouts keeps a loose CNS outfit definition with its three matching files, even inside a larger collection.
- Unreadable definitions stay together for review without a suggested destination. Inspection does not move files or activate mods.

# v8.8.185 — December 12, 2026

- Manager listens for new build numbers through ntfy.sh and checks GitHub independently at startup, on alerts and daily. The public relay sees your IP address. Turn off automatic program updates in Settings for manual checks only.
- Updates wait for staged mod selections, active games and busy operations before restarting. Failed checks retry automatically.

# v8.8.184 — December 12, 2026

- Restoring a compact layout keeps the Installed From and Planned Effect headings readable. Long effects leave space before Category.
- Opening Coverage and returning to Mods keeps your last operation result visible. Coverage guidance stays on its own page.

# v8.8.183 — December 12, 2026

- The footer uses the theme text color so you can read operation results. Timing reports preserve the recorded outcome.
- Support exports remove more sensitive details, including quoted credentials, and publish the ZIP only after writing it successfully. Review the contents before sharing.

# v8.8.182 — December 12, 2026

- A matching optional texture now appears with its armor when the source receipt and changed texture files identify one clear match. Ambiguous replacements stay separate.
- Switching on an armor keeps its original texture unless you select the replacement. Opening the list with only the replacement active leaves the armor off.

# v8.8.181 — December 12, 2026

- Shared Files shows how many files and mods belong to a group. Review choice opens the affected file, even when it appears later in the group. Changing the selection clears the previous explanation.
- Manager recognizes its own application files during mod intake and blocks deployment of a matching distribution. Existing disabled entries and their history stay intact.
- Updated Serilog to 4.4.2 and Serilog.Sinks.File to 8.0.0 with matching dependency locks and notices.

# v8.8.180 — December 12, 2026

- Moving a library between dated or versioned folders no longer changes package revisions or texture priority. Manager reads revision clues from the package itself.
- Restoring a small tools pane keeps search and filters visible. Profiles require a selection before use. Operation feedback stays separate from setup information, and other games no longer show an empty armor table.

# v8.8.179 — December 12, 2026

- Preserve saved game settings when discovery finds another installation with the same canonical identity. Keep same-root repairs and explicit relinking; never silently replace the selected root, label or save location.
- Receiving first demonstrated lost private profile settings after discovery. Behavioral regressions failed2/4 before repair and pass4/4 after;28 existing multi-game and one all-game explicit-relink check also pass. Published as build 745.

# v8.8.178 — December 12, 2026

- Keep Game Settings Save/Cancel reachable outside the scrolling form at compact viewports; bind the dialog to the existing window palette. No changes to save validation, locked game identity, picker or cancel semantics.
- Regression first reproduced4/4 failures; four layout/theme cases now cover37 discovered profiles at three font sizes, with five inventory and40 existing editor cases passing. Published immutable build743; hosted update and physical H2 viewport/theme/keyboard/feedback receiving passed their scopes. Durable Save exposed the separate discovery collision addressed by v179.

# v8.8.177 — December 11, 2026

- Scope an explicit outfit choice to an immutable, verified captured model component. Preserve the original package's global activation, other armor variants and unrelated NPC files.
- Reuse exact component identity/content, preserve visibility through explicit custody, and use ordinary capture/planner/metadata journaling for switching, normal order and Undo. Existing saved choices gain no new activation authority.
- Refresh existing outfit rows/options in place and expose actionable wrapped/selectable local feedback. Match nested tabs and selected cells to the existing palette.
- Preserve and reconcile #1168's expandable Apply/Launch results, scrollable catalog details and wrapped actions, including the later Export Mod List action.
- Rebuild visible indexes per package so a missing source does not abort healthy work; hide only verified deleted empty local shells, preserving raw identity and recovery history.
- Preserve original outfit dependencies during later Apply, exclude inactive cached copies from automatic selection and protect their originals from duplicate cleanup. Report committed changes separately from refresh errors.
- Keep STAGED ON and both LOAD ORDER headings readable with saved narrow widths and production-style regressions at three layout scales.
- H1 combined focused tests: 47 outfit/reindex/UI checks passed with 1 owner-local answer-key case not supplied; 101 duplicate/binding/workspace and 64 automation checks passed; H2 donor f593 independently passed that actual command case and recovery. Final native gates, immutable build742 publication, hosted update/rollback and [physical H2 receiving](https://github.com/fengie/Heaven-Mod_Manager/issues/1187#issuecomment-7647481237) passed their documented scopes. No live Apply/gameplay or nonempty personal-library outfit feedback is implied.

# v8.8.176 — December 11, 2026

- Show one library entry for held Unreal packages with identical payloads when the only difference is a recognized Manager review receipt for that game.
- Keep the layout review hold and both original packages. Avoid repeating the title in inline details.
- Keep selected mod details in a separate panel below the list or docked to the chosen side, with source context for similarly named entries.
- Preserve main/optional author instructions explicitly delegated to a package title, while keeping Unreal alternative instructions tied to the note body.
- Improve framework/category evidence, nested package intake and Unreal asset-conflict review.
- Show unavailable source files with restore or reconnect guidance while retaining safe disable operations.
- Avoid blocking a package on overlapping assets in its own PAK files while retaining conflicts between different mods.

# v8.8.175 — December 11, 2026

- Resolve byte-identical copies in managed Unreal loader folders during library refresh and keep unresolved packages in Library Review.
- Carry verified author instructions into nested archive and extracted folder import, including optional files and bundled armor effects.
- Remove empty game directories created by Manager when Undo or recovery restores the baseline.
- Group dashboard actions around adding mods, game settings and troubleshooting.
- Clear stale Apply prompts when saved choices already match deployed files, including after an automatic import.

# v8.8.174 — December 11, 2026

- Find independent mods in deeply nested folders and ZIPs, including collections with unrelated loose files.
- Preserve the detected game's deployment paths, including MHW armor effects and older Stellar Blade CNS files.
- Let reviewed mixed UE4SS packages stage their mod files while keeping shared settings in the original ZIP. [#791](https://github.com/fengie/Heaven-Mod_Manager/issues/791)

# v8.8.173 — December 11, 2026

- Keep the previous winner's rule when Undo restores its files or an interrupted Apply rolls back. Older journals can still recover without inventing missing rule history. [#1178](https://github.com/fengie/Heaven-Mod_Manager/issues/1178)

# v8.8.172 — December 11, 2026

- Require the current process's import workspace lease before publishing or removing a scratch directory.
- Preserve missing, malformed, or foreign lease workspaces for the existing maintenance and recovery path.
- Keep normal owned cleanup and import publication available. [#1174](https://github.com/fengie/Heaven-Mod_Manager/pull/1174)

# v8.8.171 — December 11, 2026

- Route a named loose UE4SS package through the selected game's installed loader while preserving its authored folder structure.
- Reject mixed payloads inside UE4SS source folders before Smart Inbox publishes the package or moves the original archive. Separately mirrored game content keeps its own destination.
- Preserve the original archive and unrelated loader registrations. Actual Heaven2 and real-library acceptance remain open. [#1172](https://github.com/fengie/Heaven-Mod_Manager/pull/1172)

# v8.8.170 — December 10, 2026

- Group recognized Unreal PAK and IoStore containers in the layout preview, including a root-level WUCHANG PAK.
- Recognize supported UE4SS entrypoints and preserve separate PAK, installer, and archive groups within mixed folders.
- Keep ambiguous and incomplete package layouts visible for review. Exact installed behavior with the Heaven2 library remains open.

# v8.8.169 — December 8, 2026

- Persist verified authored-main evidence after a main package or its generated rule is removed. Preview and Auto Populate hold missing or ambiguous prerequisites without guessing an unrelated base. Preserve independently selectable helpers. [#1160](https://github.com/fengie/Heaven-Mod_Manager/pull/1160)
- Reject malformed explicit requirement lists, preserve unrelated eligible mods, and scope native loader requirements to the correct game. [#1160](https://github.com/fengie/Heaven-Mod_Manager/pull/1160) [#1162](https://github.com/fengie/Heaven-Mod_Manager/pull/1162)
- Verify original archive member identity before promoting an extracted authored family; preserve independent siblings and review ambiguous source paths. [#1159](https://github.com/fengie/Heaven-Mod_Manager/pull/1159)
- Publish private source-inspection reports and INI previews atomically without replacing existing files. [#1161](https://github.com/fengie/Heaven-Mod_Manager/pull/1161)
- Physical Heaven2 and actual source-corpus acceptance remain separate.

# v8.8.168 — December 8, 2026

- Preserve exact reviewed archive members, INI key section ownership and nested CNS/UE4SS directory topology. [#1156](https://github.com/fengie/Heaven-Mod_Manager/pull/1156) [#1157](https://github.com/fengie/Heaven-Mod_Manager/pull/1157) [#1158](https://github.com/fengie/Heaven-Mod_Manager/pull/1158)
- Put selected mod relationships and component staging first in the library inspector, and keep artwork in its own disclosure. [#1122](https://github.com/fengie/Heaven-Mod_Manager/pull/1122)
- Improve independent storage cleanup, bounded verification continuity, disposable test cleanup, native acceptance diagnostics and planner timing evidence. [#1114](https://github.com/fengie/Heaven-Mod_Manager/pull/1114)
- Physical Heaven2, real corpus and measured installed acceptance remain separate.

# v8.8.167 — December 7, 2026

- Show the actual blocking planner decision and affected source packages in Preview and Apply without discarding staged choices. [#1145](https://github.com/fengie/Heaven-Mod_Manager/pull/1145)
- Inspect original and nested archive sources independently of Manager State; preserve project-qualified package boundaries and ambiguous cases for review. [#1135](https://github.com/fengie/Heaven-Mod_Manager/pull/1135)
- Add explicit UE4SS loader routing, CNS content/identity validation, and bounded INI and UE4SS registration composition. Live configuration enrollment and real-library acceptance remain separate.

# v8.8.166 — December 6, 2026

- Recognize explicit add-on requirements in author notes. Preview reports missing main packages, changed layouts, and exclusive choices in a stable order. [#1140](https://github.com/fengie/Heaven-Mod_Manager/pull/1140) [#1143](https://github.com/fengie/Heaven-Mod_Manager/pull/1143)

# v8.8.165 — December 6, 2026

- Limit “Needs your choice” to the mods involved, link Mods and Shared Files to the matching resolution, and make both review pages scroll. [#1138](https://github.com/fengie/Heaven-Mod_Manager/pull/1138)

# v8.8.164 — December 5, 2026

- Keep contradictory manifest fields and family instructions in review. A bad package inside an archive no longer blocks recognition of an independent sibling. [#1133](https://github.com/fengie/Heaven-Mod_Manager/pull/1133)

# v8.8.163 — December 5, 2026

- Keep authored main and optional components together when the package declares its game in `mod-intake.json`. Retain the declaration as package metadata and keep unrelated root files in review. Windows directory-name collisions inside authored archive components also stay in review. [#1130](https://github.com/fengie/Heaven-Mod_Manager/pull/1130)

# v8.8.162 — December 5, 2026

- Keep case-colliding components and packages with filename-only relationship evidence in review. Independently verified siblings still import, and original files are preserved. [#1126](https://github.com/fengie/Heaven-Mod_Manager/pull/1126)

# v8.8.161 — December 5, 2026

- Keep verified updater payloads after pending-state publication. Before publication, failed staging attempts use the existing safe cleanup and preserve recovery data when pending state cannot be verified. Diagnostic failures no longer interrupt cleanup or hide its byte counts. [#1119](https://github.com/fengie/Heaven-Mod_Manager/pull/1119)

# v8.8.160 — December 5, 2026

- Import unpacked mods alongside archives in mixed folders. Authored main and optional add-ons with verified instructions and matching payload paths stay grouped, and unidentified files remain in review. [#1123](https://github.com/fengie/Heaven-Mod_Manager/pull/1123)

# v8.8.159 — December 5, 2026

- Assign one reviewed mod from inside a ZIP, RAR5 or 7z collection to a registered game's Inbox. The app verifies the source archive, selected member and game registration before writing the chosen package. [#1117](https://github.com/fengie/Heaven-Mod_Manager/pull/1117)

# v8.8.158 — December 5, 2026

- Preserve updater recovery files when a directory or unreadable entry obstructs the transaction journal or owner lease. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669)

# v8.8.157 — December 4, 2026

- The dashboard separates the mods already applied to the game from pending changes. Check staged mod activations, shared-file rules, file coverage, and outstanding choices before applying. [#1100](https://github.com/fengie/Heaven-Mod_Manager/pull/1100)

# v8.8.156 — December 4, 2026

- The mod library shows applied state beside staged changes. The applied status still describes the last committed setup while you stage enablement, disablement, or order changes. [#1095](https://github.com/fengie/Heaven-Mod_Manager/pull/1095)

# v8.8.155 — December 4, 2026

- Sort the full cached Browse Mods result set before paging. Filter by provider and category, and reset both filters while preserving the search and sort. [#1088](https://github.com/fengie/Heaven-Mod_Manager/pull/1088) · [#1089](https://github.com/fengie/Heaven-Mod_Manager/pull/1089)
- Fit Browse Mods and exact-file details in the minimum-width window. Full filenames wrap, and installation still requires explicitly choosing one provider file. [#1091](https://github.com/fengie/Heaven-Mod_Manager/pull/1091)

# v8.8.154 — December 4, 2026

- Reject repeated Browse Mods page continuations across Load more requests. Commit valid rows, continuation history, and rate state together so a retry or late response leaves the newer saved view intact. [#1034](https://github.com/fengie/Heaven-Mod_Manager/issues/1034)

# v8.8.153 — December 3, 2026

- Save navigation order, pane dimensions, and library columns. Dock mod details on either side of the library and operate the resize handles with the keyboard. [#990](https://github.com/fengie/Heaven-Mod_Manager/issues/990)
- Include bytes from removed updater folders in the storage cleanup result. [#1077](https://github.com/fengie/Heaven-Mod_Manager/pull/1077)
- Stage the generated next steps with the Windows release evidence and discard obsolete release instructions and rollback pointers on a source change. [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793)

# v8.8.152 — December 3, 2026

- Recognize Stracker's Loader when the bootstrap sits beside nativePC and include it when Apply deploys native plugins. [#1069](https://github.com/fengie/Heaven-Mod_Manager/pull/1069)
- Move routed downloads into recoverable storage and sort Mods by date added and indexed size. [#1071](https://github.com/fengie/Heaven-Mod_Manager/pull/1071)
- Show the outcome of Launch Game and keep archive assignment results on the selected review row. [#1064](https://github.com/fengie/Heaven-Mod_Manager/pull/1064), [#1061](https://github.com/fengie/Heaven-Mod_Manager/pull/1061)

# v8.8.151 — December 3, 2026

- Apply Mod Changes shows why a batch was blocked or confirms the committed deployment. A missing native plugin loader keeps choices pending and explains how to retry. [#1055](https://github.com/fengie/Heaven-Mod_Manager/pull/1055)

# v8.8.150 — December 2, 2026

- Use one checkbox to stage each mod and select rows with Ctrl or Shift for bulk changes. Apply Mod Changes commits the pending setup. [#1051](https://github.com/fengie/Heaven-Mod_Manager/pull/1051)

# v8.8.149 — December 2, 2026

- Show progress while decoding solid archives and refuse obstructed intake receipts before staging. [#1024](https://github.com/fengie/Heaven-Mod_Manager/pull/1024), [#1045](https://github.com/fengie/Heaven-Mod_Manager/pull/1045)
- Report insufficient updater storage and protect active staging, newer pending update attempts, and bounded repeated confirmation storage. [#1025](https://github.com/fengie/Heaven-Mod_Manager/pull/1025), [#1031](https://github.com/fengie/Heaven-Mod_Manager/pull/1031), [#1043](https://github.com/fengie/Heaven-Mod_Manager/pull/1043), [#1047](https://github.com/fengie/Heaven-Mod_Manager/pull/1047)
- Update Serilog and SharpCompress together with notices; add regressions for launch recovery, archive cancellation, coverage and test scratch lifecycle. [#1029](https://github.com/fengie/Heaven-Mod_Manager/pull/1029), [#1042](https://github.com/fengie/Heaven-Mod_Manager/pull/1042), [#1044](https://github.com/fengie/Heaven-Mod_Manager/pull/1044), [#1046](https://github.com/fengie/Heaven-Mod_Manager/pull/1046)

# v8.8.148 — November 27, 2026

- Serialize save snapshots and validate archive limits, import leases, download paths and Windows filenames before writing files.
- Preserve staged mod choices when dependencies are invalid. Reject ambiguous Crimson manifests and protect legacy staged profiles.
- Preserve catalog retry positions and count unique instrumented source lines across test suites.

# v8.8.147 — November 27, 2026

- Stage mod choices, review pending changes and commit them with Apply Mod Changes. Bulk marking and Auto Select leave deployment under the user's control. [#989](https://github.com/fengie/Heaven-Mod_Manager/pull/989)
- Restore the exact mod and build state observed during a successful modded launch, using its recorded backup. [#993](https://github.com/fengie/Heaven-Mod_Manager/pull/993)
- Inspect the bounded Auto Modder recipe catalog and adapter readiness. [#1012](https://github.com/fengie/Heaven-Mod_Manager/pull/1012)
- Keep source files certified through content-store publication. [#1001](https://github.com/fengie/Heaven-Mod_Manager/pull/1001)
- [#989](https://github.com/fengie/Heaven-Mod_Manager/pull/989) and [#993](https://github.com/fengie/Heaven-Mod_Manager/pull/993) are on main at `3445d44189809cd5ff7a862b7c910753cb8e64f4`. The [Windows gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/46078148415) verified and built that source. Publication skipped because v8.8.146 already existed.

# v8.8.146 — November 25, 2026

- Review exact deployment changes before Apply, including before/after provider identity, hashes, rules, resolved overlaps and global blockers. Staged changes invalidate review; Apply rechecks it. [#986](https://github.com/fengie/Heaven-Mod_Manager/pull/986)
- Inspect staged versus applied state, profile transitions and unavailable saved package identities. Per-game import-disabled preference preserves the existing default; reviewed disabled imports cannot replay.
- Organize the library with named saved views, favorites, categories and explicit multi-row marking without activation.
- Exact-head Feature 45704981417, Startup Performance 45704981205, packaged WPF 45704981295, Product Security 45704981433 and AutoUpdate 45704981269 passed. Integrated source `5a97cb34` passed Windows Gate 45712238130; publication skipped for the unchanged version. Fresh versioned release, genuine updater/rollback, measured texture benchmarks and physical-game acceptance remain separate.

# v8.8.145 — November 25, 2026

- Validate the game executable and block launch when deployment or relationship changes remain unapplied. Launch never silently applies edits. [#985](https://github.com/fengie/Heaven-Mod_Manager/pull/985)
- Improve bounded large-texture overlap suggestions and reviewed override handling; retain explicit confirmation, pick-one exclusions, and exact committed-winner safety.
- Separate bulk marks from staged and applied activation. Explicit Enable Selected/Disable Selected actions batch changes; Enabled/Disabled filters reflect committed state and Pending remains independent.
- Exact-head Feature 45574800616, Startup Performance 45574800561, AutoUpdate 45574800545 and packaged WPF 45574800626 passed. Integrated source `f9107b26` passed Windows Release Gate 45603013115 without publishing an unchanged version. Immutable [v8.8.145 build 649](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-649) from `b611408e` passed Windows Gate 45612139146 and real hosted update/rollback 45614469145; texture benchmarks and physical game behavior remain separate.

# v8.8.144 — November 24, 2026

- Record a verified same-account portable installation locator after healthy startup, preserving the current receipt on cancellation and rejecting development, staging, noncanonical and unverifiable install paths. The locator is a discovery hint, not installed-health proof. [#980](https://github.com/fengie/Heaven-Mod_Manager/pull/980)
- Exact candidate Feature 45511979755, Startup Performance 45511979645, AutoUpdate 45511979680, Product Security 45511979698 and packaged WPF 45511979654 passed. Source integrated at `2417de36`; immutable versioned publication, genuine updater/rollback and physical H2 acceptance remain separate.

# v8.8.143 — November 24, 2026

- Preserve user cancellation when Browse Mods provider failure diagnostics or failure-state persistence are in progress. Reuse cancellation-aware provider health checks; stop cancelled refreshes instead of reporting ordinary provider errors. Non-cancelled provider-local timeouts remain isolated and other providers continue. [#978](https://github.com/fengie/Heaven-Mod_Manager/pull/978)
- Three native red-first regressions plus a non-cancelled timeout control passed; exact-head Feature 45399054167, Startup Performance 45399054195 and AutoUpdate 45399054241 passed (26/26 verification sections, 1,455 integration passes, 15 skips, 0 failures; 17/17 focused catalogue tests). Provider permissions and expired-review holds are unchanged. Immutable publication and installed-client acceptance remain separate.

# v8.8.142 — November 24, 2026

- Guard unknown-length catalog archive downloads with actual staging-volume free-space checks before each bounded write, retaining 256 MiB headroom and the existing 1 GiB archive limit. Coalesce short network reads into 128 KiB chunks without unbounded buffering. [#975](https://github.com/fengie/Heaven-Mod_Manager/pull/975)
- Cover initial and mid-stream low-space refusal, legitimate fragmented-stream acquisition, exact retained bytes, and owner-lease cleanup. Existing known-size preflight and user data protection remain unchanged. These are point-in-time capacity checks, not atomic volume reservations. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669)
- native Feature 45387115331, Startup Performance 45387115440, AutoUpdate 45387115373 passed; 26/26 repository verification checks, 1,451 integration passes, zero failures, 15 skips; zero trace gaps or uncovered call sites. Immutable publication, hosted packaged update/rollback and personal Heaven2 acceptance remain separate.

# v8.8.141 — November 23, 2026

- Add Crimson Desert game-specific staged bulk intake, DMM V3/V3.1 JSON/JSONC import classification and conservative virtual/table-field conflict inspection. Preserve source archives, safe game roots and locked version-specific live PAZ/PAMT/ASI deployment until actual loader/game proof. [#972](https://github.com/fengie/Heaven-Mod_Manager/issues/972) · [PR #973](https://github.com/fengie/Heaven-Mod_Manager/pull/973)
- Unify game direct-file admission across catalog, scanner and planner. Preserve 37 previously supported game profiles and existing configured mod roots; newly inferred unknown game installs do not automatically grant writable root access.
- Protect all previously manager-owned files against external modifications before beginning a different deployment, even if a changed file has the same size and timestamp; preserve existing journal/rollback and source custody.
- Harden hosted WPF Advanced Tools UIA tab rebind and targeted provider retry with complete failure receipts. Use immutable pinned SHA-256 real RAR/7z test fixture fingerprints and bounded acquisition retries without lowering archive-decoder test coverage.
- Verification and publication are source-bound; release gating, immutable updater ZIP/manifest and hosted update/rollback are required before this version is called shipped. Physical Heaven2/Crimson loader acceptance is not established.

# v8.8.140 — November 23, 2026

- Fail known-size catalog archive downloads early when the actual staging volume cannot fit the HTTP/provider-declared archive plus 256 MiB free-space headroom, before writing payload bytes. Preserve the 1 GiB streaming bound, lease cleanup and user Mods/State. [#969](https://github.com/fengie/Heaven-Mod_Manager/pull/969)
- Isolated low-disk acquisition regression, exact-head Windows Feature 45161454045, Startup Performance 45161454063 and AutoUpdate 45161454455 passed for merged source `b7a7cd51`. An immutable v8.8.140 release, real packaged updater/rollback and physical Heaven2 adoption are independent unverified requirements. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669) · [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793)

# v8.8.139 — November 22, 2026

- Reuse verified same-game downloaded archives by full SHA-256 and matching extension across source titles, with 16-way concurrency and forged-digest-name regressions. [#904](https://github.com/fengie/Heaven-Mod_Manager/pull/904)
- Reject symlink/junction ancestry at import publication and cleanup boundaries without touching installed Mods or State. [#962](https://github.com/fengie/Heaven-Mod_Manager/pull/962)
- Persist certified owner leases outside archive/FOMOD/Smart Inbox extraction workspace; release markers at durable publication/cancellation, and safely reclaim only exited-owner abandoned scratch under a one-hour grace and 512 MiB reclaimable-residue policy. Settings reports actual reclaimed and deferred bytes/entries. [#963](https://github.com/fengie/Heaven-Mod_Manager/pull/963)
- Unknown/legacy/unleased/reparse work, active owner sessions and all installed files remain protected. Native Windows source gates are distinct from immutable publication, real packaged update and rollback, personal Heaven2 and long-run endurance acceptance. [#669](https://github.com/fengie/Heaven-Mod_Manager/issues/669) · [#793](https://github.com/fengie/Heaven-Mod_Manager/issues/793)
- Keep staged Disable choices and newly discovered Inbox work pending when updater handoff or another foreground operation refuses an automatic Apply, then retry through the existing safe activation path. The full packaged-WPF test now verifies Bright Memory, family selection and all registered game profiles. [#967](https://github.com/fengie/Heaven-Mod_Manager/pull/967)

# v8.8.138 — November 21, 2026

- Browse Mods handles local cached searches consisting only of punctuation, symbols or emoji as zero matches, without accidentally listing the whole cache.
- Mixed text and punctuation remain searchable. FTS5 token filtering preserves supplementary Unicode letters, Unicode numbers and private-use identifiers, with bounded game-specific page queries. [Refs #558](https://github.com/fengie/Heaven-Mod_Manager/issues/558)

# v8.8.137 — November 21, 2026

- Manager applies eligible mod changes automatically. Packages that need a destination or an exclusive choice remain available for review. Undo uses the existing deployment history.
- In Monster Hunter: World, open Coverage and choose an outfit for an armor set. Manager resolves all affected pieces together, preserves unrelated pieces and records the change for Undo.
- Opening or returning to a page refreshes its information. Profiles and History pick up changes made while hidden, and Settings and Browse reuse recent measurements and provider results.

# v8.8.136 — November 21, 2026

- Large solid 7z mod packs now decode each compressed block once. A real 1,002-file archive extracted in 4.118 seconds and every output matched an independent extraction. [Archive verification](https://github.com/fengie/Heaven-Mod_Manager/issues/791#issuecomment-7064841093)
- A loose Unreal configuration file with no known destination stays disabled for layout review. Other packages in the same Inbox batch can finish indexing. [Mixed-game intake](https://github.com/fengie/Heaven-Mod_Manager/issues/791#issuecomment-7064853305)

# v8.8.135 — November 21, 2026

- The Mods list shows verified package components together. Choose one documented variant per option group, or enable a supported add-on with its base. Preview shows the resulting deployment before Apply. [Package family verification](https://github.com/fengie/Heaven-Mod_Manager/issues/954)

# v8.8.134 — November 21, 2026

- Import a mod folder or archive to list independent packages even when a loose file sits beside them. Manager preserves container companions, keeps documented alternatives together for review, and uses a registered game folder to route its packages. [Folder import verification](https://github.com/fengie/Heaven-Mod_Manager/issues/791)

# v8.8.133 — November 21, 2026

- Manager now shows one entry for identical package folders at startup and after intake. It keeps both originals, respects saved and staged choices, and shows a copy again when its contents change. Previously selected intake folders resume when reconnected. [Automatic duplicate handling](https://github.com/fengie/Heaven-Mod_Manager/issues/951)

# v8.8.132 — November 21, 2026

- Installed Files now identifies the Mods entry that accounts for a discovery. The active game's library automatically lists verified packages and loader components, keeps external files read-only and distinguishes previous installations. [Installed discovery](https://github.com/fengie/Heaven-Mod_Manager/issues/949)

# v8.8.131 — November 20, 2026

- Use **Add Game** beside **Find Installed Games** on the Dashboard to select a game executable and switch to its mod library. Choosing an already registered executable reuses its existing profile. [Game registration](https://github.com/fengie/Heaven-Mod_Manager/issues/946)

# v8.8.130 — November 20, 2026

- Repeated Apply preserves the previous Undo. Successive Undos walk deployment history, and a file created outside Manager survives a refused Undo. [Deployment ordering](https://github.com/fengie/Heaven-Mod_Manager/issues/944)
- When a verified discovery refresh exceeds cache capacity, removed items no longer return on reopening Manager. [Discovery refresh](https://github.com/fengie/Heaven-Mod_Manager/issues/945)

# v8.8.129 — November 20, 2026

- Launch Without Mods restores the files that were actually deployed when the game fails to start or exits. Enabled packages that were still pending stay unapplied. [Launch recovery](https://github.com/fengie/Heaven-Mod_Manager/issues/942)

# v8.8.128 — November 20, 2026

- Official catalog links now follow the active game’s provider mappings. Advanced Tools no longer shows main-window actions it cannot execute. Bringing in manual Unreal mods skips stock game containers. Relinking a moved game preserves its registered install layout. Review-only mods can coexist with Advanced Tools and visible reindexing. The installer keeps checkbox choices in sync and explains missing required choices. Pressing Enter in Mods selects a matching result. Restore Last Working Setup restores the saved mod toggles and deployed files together. Duplicate cleanup verifies both current source folders before archiving a copy, and Collect Diagnostics finds the installed collector. The Windows acceptance suite uses the discovered profile registry for game-specific checks. [Game coverage](https://github.com/fengie/Heaven-Mod_Manager/issues/939)

# v8.8.127 — November 20, 2026

- Auto Populate indexes existing packages before planning across game profiles. It keeps explicit choices, holds incomplete or misplaced files, and reports shared Unreal export IDs for supported IoStore tables. [Auto Populate acceptance](https://github.com/fengie/Heaven-Mod_Manager/issues/937)

# v8.8.126 — November 20, 2026

- The Mods list separates nested Unreal packages on startup and Inbox arrival. Exact copies of enabled packages share a visible entry, and unresolved options appear as named review entries. [Collection acceptance](https://github.com/fengie/Heaven-Mod_Manager/issues/935)

# v8.8.125 — November 20, 2026

- The Mods list restores previously discovered entries on open, reads verified Workshop titles from local package metadata, and automatically catalogs new active-game Inbox arrivals. You can search by title or Workshop ID. [Discovery report](https://github.com/fengie/Heaven-Mod_Manager/issues/933)

# v8.8.124 — November 20, 2026

- Bulk inbox processing and explicit archive import keep the registered game folder when unpacking mods. In a 120-package mixed collection, all 1,440 payloads indexed at their expected game paths. [Acceptance test](https://github.com/fengie/Heaven-Mod_Manager/issues/791#issuecomment-7034527877)

# v8.8.123 — November 20, 2026

- The Mods list now shows verified BepInEx plugins and ReShade installations in the registered game. Search by plugin name, ID or source path. Exact DLL copies already in a saved package appear once, including disabled packages that have never been indexed. Different DLLs can share a plugin ID and remain distinct. [#930](https://github.com/fengie/Heaven-Mod_Manager/pull/930)

# v8.8.122 — November 20, 2026

- The Mods list now includes Steam Workshop items with a matching local Steam install record and item directory for the registered game. Search by item ID or source path. Steam manages these items. Manager bulk enable, reindex and deployment continue to operate on Manager-owned packages. [#928](https://github.com/fengie/Heaven-Mod_Manager/pull/928)

# v8.8.121 — November 20, 2026

- The **Installed files** tab lists read-only mod evidence from registered games, previous installations, Steam Workshop, and discoverable standalone game folders. Filter the list by game, location, or evidence.
- The inventory identifies backed Workshop records, known external loader footprints, and Unreal mod containers. Local file evidence does not establish that the game loads a mod. Verify uncertain entries before making changes.
- Independently selectable Unreal packages in existing library folders now appear as disabled catalog entries. Existing choices and original sources are preserved. Collections with unresolved variants or companion files still require review. [#926](https://github.com/fengie/Heaven-Mod_Manager/pull/926)
- The real-library source test found both active and older installs, removed 507 stock-file review entries, and retained the expected Workshop and loader evidence. [Inventory change](https://github.com/fengie/Heaven-Mod_Manager/pull/925)

# v8.8.120 — November 19, 2026

- Empty local folders no longer create catalog entries. Existing rows keep their saved state and show an actionable error if their selected source folder is empty. [#919](https://github.com/fengie/Heaven-Mod_Manager/pull/919)
- Nested, project-qualified Unreal packages can be identified independently. Ordinary loose PAK groups use the game's mod subdirectory on supported profiles. Explicit mirrored destinations stay intact, and incomplete or ambiguous packages require review. [#920](https://github.com/fengie/Heaven-Mod_Manager/pull/920)
- For an older, already-enabled Unreal package, filter the library to the intended mod and use **Refresh visible mod** to reindex it. Review **Preview Mod Changes**, then use **Apply** when the staged changes and destination match your intent.
- v8.8.120 [build 603](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-603) was published from source `8ab5e050ef78bad07099fff470808c0a3af86c28`. Its [Windows Release Gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44672735615) and [hosted updater and rollback test](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44675183365) passed. The shipped updater also installed build 603 on Heaven2 and a separate startup exited cleanly.

# v8.8.119 — November 19, 2026

- Auto Populate skips known pre-Iceborne armor materials on Iceborne installations. Already-selected outfits get a recovery message before the stage changes. [#913](https://github.com/fengie/Heaven-Mod_Manager/pull/913)

- **Browse Mods recovery:** [PR #903](https://github.com/fengie/Heaven-Mod_Manager/pull/903) makes expired provider reviews and network failures visible, adds official Nexus/GameBanana site links when live cache is empty, preserves provider-failure state during local-only searches, and recognizes validated 2026 hyphenated Nexus archive naming as unverified provenance. Provider access remains fail-closed: Nexus public-app registration and current GameBanana terms have **not** been established (#786/#558).
- **Family/grouping and conflict correctness:** [PR #902](https://github.com/fengie/Heaven-Mod_Manager/pull/902) distinguishes genuine MHW armor-slot conflicts from independently namespaced resources. [PR #903](https://github.com/fengie/Heaven-Mod_Manager/pull/903) increases review-only sidecar suggestions while rejecting pick-one Alt/Choose variants. [PR #905](https://github.com/fengie/Heaven-Mod_Manager/pull/905) adds confirmed separation of falsely grouped sources and a strict canonical-shape guard preserving similarly worded user-authored explicit conflict rules. No live game files or existing source archives are changed by the separation action.
- **Indexed local discovery:** [PR #898](https://github.com/fengie/Heaven-Mod_Manager/pull/898) adds bounded local catalog continuation beyond 1,000 results, and [PR #900](https://github.com/fengie/Heaven-Mod_Manager/pull/900) makes pagination deterministic for ties. Scale/UI p95 on personal Heaven2 and real provider entitlement remain separately unverified.
- v8.8.119 [build 600](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-600) binds source `7144ab22389305fc90eb4efc3bd06055209c87da`. The [Windows Release Gate](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44646768083) and [hosted packaged update and rollback](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44650262798) passed for that source.

# v8.8.118 — November 19, 2026

- **Updater recovery safety:** [PR #895](https://github.com/fengie/Heaven-Mod_Manager/pull/895) prevents cleanup from deleting terminal updater recovery transactions or staging when pending state cannot be validated. The extended integration test guards both classes; all four exact-head feature/security/ownership checks passed. Merged source main `c3d32904`.
- **Verified immutable release:** v8.8.118 [updater-main-588](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-588), source `b6e1e151b43323218041b80204dee070002c297b`; [Windows Gate 44481505844](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44481505844) and [real packaged update/rollback 44483604969](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44483604969) **PASS** (build 60→588, injected rollback, four preserved sentinels). ZIP SHA-256 `82c39ba29bf93c1b6bad1f8cd8e10030cbb01dbaf102bf6a079357f7bdb60006`; manifest SHA-256 `6305a99aa5048be224ac8a0abb6e02cf69aff8037feeb9bf217569203df48942`. PR #899 merged source-bound evidence. Later main source #898/#900/#902/#903 requires a new release; physical Heaven2, #669/#793/#791/#735/#786/#350 and governance/security acceptance remain **OPEN**.

# v8.8.117 — November 19, 2026

- **Updater storage ownership:** [PR #893](https://github.com/fengie/Heaven-Mod_Manager/pull/893) protects terminal Confirmed/RolledBack transactions from age/generation reclamation while an owner lease is active or unverifiable; owner state is rechecked before generation-cap deletion. Both new Windows regressions failed on the prior source and passed after the fix, with full native feature and updater security checks green.
- **Verified immutable v8.8.117:** [updater-main-586](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-586), exact source `69a317ea4c7c18fed5ed5d18323a3d1af8925618`; Windows Gate 44475835455 PASS, real hosted packaged update/rollback 44477647687 PASS, source-bound evidence merged via PR #896. Personal Heaven2 and remaining acceptance independently unverified.

# v8.8.116 — November 19, 2026

- **Catalog storage safety:** [PR #889](https://github.com/fengie/Heaven-Mod_Manager/pull/889) bounds finalized catalog-download lease retention age by the certified CreatedUtc date even with older filesystem mtimes. Windows integration regression; existing byte quota and unknown/active owner safeguards remain intact.
- **Verified immutable release:** public [v8.8.116 updater-main-583](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-583), exact source `407ae3fb6ee39b62a1451b03f3439da283ca4cc3`, ZIP SHA-256 `d3981187f5ae2f428c3fe5aaf7a2e6017a67b4b74b3187c68a35ec7d44268c39`, manifest SHA-256 `2bb7c3efc23607ab203ed754be554530400e05a36e8a23f7eab0f279c83a2ee6`; Windows Gate [44468041048](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44468041048) PASS. Hosted real packaged update 60→583, WPF health, injected rollback and four sentinel hashes [44469075908](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44469075908) PASS; allowlisted source-bound E2E receipt merged via [PR #891](https://github.com/fengie/Heaven-Mod_Manager/pull/891). Personal Heaven2 and #669/#793/#791/#735/#786/#350 acceptance remain open.

# v8.8.115 — November 18, 2026

- **Family safety:** [#881](https://github.com/fengie/Heaven-Mod_Manager/pull/881) rejects Alt/Choose cross-source add-on suggestions; [#884](https://github.com/fengie/Heaven-Mod_Manager/pull/884) centralizes hyphen-safe alternative cues, preserving original package names after display renames, with regression tests.
- **Scaling:** [#882](https://github.com/fengie/Heaven-Mod_Manager/pull/882) removes redundant shared-root candidate Cartesian pair generation while preserving rare normalized path+digest anchors. Synthetic tests do not prove Heaven2 p95.
- **Verified immutable release:** v8.8.115 is published as [updater-main-579](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-579), exact source `caa8fd1f5801a0afb3f14bb5ea205faf119497d5`, ZIP SHA-256 `df725070c0b77711d6aebcd3455daa97e7e15e591c1bba316881c8495a24fe34`, manifest SHA-256 `697a42528f452f9f20891a95a62202fe150df2110b80a38def8085f20b3b205b`. Windows Release Gate [44455718899](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44455718899) passed. Hosted disposable Windows [real packaged update/rollback 44456946318](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44456946318) **PASSED** build 60→579 and injected rollback, with user-data sentinel hashes identical; personal Heaven2 installation remains unverified; #791/#735/#669/#793/#350 acceptance remains open.

# v8.8.114 — November 18, 2026

- **Safety:** [#876](https://github.com/fengie/Heaven-Mod_Manager/pull/876) rejects empty, short or nonhex digests as proof of identical content, protecting loader/bootstrap collision handling. [#879](https://github.com/fengie/Heaven-Mod_Manager/pull/879) prevents automatic inferred grouping of local pick-one variants, with three labels and six input permutations each under tests.
- **Verified historical release:** v8.8.114 is immutable [updater-main-575](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-575), source `6ac4e474c8769e04d456433dab43fe97b2ae5ace`; Windows Gate 44440884960 and hosted real updater/rollback E2E 44442306486 passed. Personal Heaven2 installation remains unverified.

# v8.8.113 — November 18, 2026

- Source importer recovery: [#850](https://github.com/fengie/Heaven-Mod_Manager/pull/850) adds genuine small RAR/7z progress/budget/cancellation tests; [#855](https://github.com/fengie/Heaven-Mod_Manager/pull/855) preserves case-distinct mod identities; [#856](https://github.com/fengie/Heaven-Mod_Manager/pull/856) and [#860](https://github.com/fengie/Heaven-Mod_Manager/pull/860) recover interrupted duplicate relocation/Inbox publication; [#859](https://github.com/fengie/Heaven-Mod_Manager/pull/859) bounds duplicate hashing memory.
- Content- and context-based semantics: [#857](https://github.com/fengie/Heaven-Mod_Manager/pull/857) cross-source family review; [#858](https://github.com/fengie/Heaven-Mod_Manager/pull/858) content anchors and safer game routing; [#862](https://github.com/fengie/Heaven-Mod_Manager/pull/862) wrong-game evidence; [#868](https://github.com/fengie/Heaven-Mod_Manager/pull/868) verified secondary loader roots; [#870](https://github.com/fengie/Heaven-Mod_Manager/pull/870) partial copied-anchor stability; [#874](https://github.com/fengie/Heaven-Mod_Manager/pull/874) documentation/screenshot paths excluded from game identity evidence.
- Conflict and safety: [#861](https://github.com/fengie/Heaven-Mod_Manager/pull/861) and [#863](https://github.com/fengie/Heaven-Mod_Manager/pull/863) admit full/subset byte-identical MHW structural payloads; [#867](https://github.com/fengie/Heaven-Mod_Manager/pull/867) avoids false mod-wide precedence for identical copies; [#864](https://github.com/fengie/Heaven-Mod_Manager/pull/864) refuses reparse traversal in category fallback. Byte-different overwrites remain reviewable or blocked.
- Responsiveness and observability: [#854](https://github.com/fengie/Heaven-Mod_Manager/pull/854) startup maintenance baseline/guard; [#865](https://github.com/fengie/Heaven-Mod_Manager/pull/865) measured UI phases; [#866](https://github.com/fengie/Heaven-Mod_Manager/pull/866) safe optional maintenance deferral; [#871](https://github.com/fengie/Heaven-Mod_Manager/pull/871) unknown resource metrics shown as unknown. [#872](https://github.com/fengie/Heaven-Mod_Manager/pull/872) discloses cached Browse Mods truncation beyond 1,000 results and [#873](https://github.com/fengie/Heaven-Mod_Manager/pull/873) shows catalog-invisible import workspace use without deleting it.
- **Verified historical release:** v8.8.113 is immutable [updater-main-572](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-572) at source `7c0cad829ec58af554d4976753642243fd77fa67`, ZIP SHA-256 `60f3b2a2461fe29933b019e2e9c5c27c9d3dde44d4130940b62a6e0f0dc6772d`. Windows Gate 44429973426 and hosted updater E2E 44432122940 passed. Later source fixes are excluded; personal Heaven2 installed-state proof is still outstanding.

# v8.8.112 — November 17, 2026

- [#844](https://github.com/fengie/Heaven-Mod_Manager/pull/844) implements Inbox phase/file/byte progress, diagnostics and an on-demand operation latency report. This improves observability, not proven throughput.
- [#846](https://github.com/fengie/Heaven-Mod_Manager/pull/846) implements Microsoft.Testing.Platform coverage collection (opt-in), a 19-feature inventory, service-chain tests and synthetic full-Inbox benchmarks. Real coverage and benchmark measurements require separate observed runs.
- [#847](https://github.com/fengie/Heaven-Mod_Manager/pull/847) implements disposable hosted Windows WPF UI Automation for import → list → preview → apply → undo → switch. [#848](https://github.com/fengie/Heaven-Mod_Manager/pull/848) fixes automatic completion of approved manual active-game bulk/folder/multi-mod imports using existing SmartInbox + safe duplicate cleanup + UI refresh. Conflicting/unknown/other-game packages remain review-only or queued. Original sources and live game files remain unchanged until explicit Apply. #848 first reproduced its bug as a failing hosted WPF case; the corrected candidate passed **4/4 hosted WPF tests** in [44037121012](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44037121012) and native Windows Feature [44037120853](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/44037120853) with Product Security/AutoUpdate checks passed.
- The earlier immutable v8.8.111 [updater-main-537](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-537) targets source `1e24b3519d56471bcb3995ab6b70ae9f6c09d00a`, before #844/#846/#847/#848. **Source notes alone never establish release status:** validate exact source/tag and ZIP/manifest SHA-256 using the source-bound receipt and [GitHub Releases](https://github.com/fengie/Heaven-Mod_Manager/releases). Personal installed-client proof, large real RAR/solid 7z, device p95 and full physical updater acceptance remain separate under #791/#735/#793.

# v8.8.111 — November 16, 2026

- [PR #839](https://github.com/fengie/Heaven-Mod_Manager/pull/839) integrated in canonical `main@fefc78110f69e5d3532d6fd424d0e11253adf09c`: family-inference early rejection avoids allocating reasons or intersecting shared directory roots for impossible strong-evidence pairs. It preserves `Score >= 75 && Strong`, original explicit user overrides, family ordering and no-guess conflict semantics; new negative same-file and normalized-name tests safeguard these boundaries.
- Exact PR candidate `176116f8e1928f6712fd2130888dd14bd61046fc` passed [Windows Feature 43989850199](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43989850199) and AutoUpdate 43989850215. Post-merge source passed [Windows Release Gate 43993837451](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43993837451) 26/26 and AutoUpdate 43993837449. Corrected same-Windows-runner BenchmarkDotNet ShortRun [43988335566](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43988335566): 500 shared-root unrelated mods 281.974 → 223.461 ms mean (20.8%) and 507.76 → 420.2 MB allocated (17.2%) versus [43984799429](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43984799429); only three measured iterations, not installed WPF p95 or real archive-import throughput. The unsuccessful first optimization experiment remains documented.
- v8.8.111 was subsequently published as immutable [updater-main-537](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-537) from source `1e24b3519d56471bcb3995ab6b70ae9f6c09d00a`, before the later progress, coverage and installed-WPF acceptance changes. Real large RAR/7z and installed-device verification remain separately open.

# v8.8.110 — November 16, 2026

- [#832](https://github.com/fengie/Heaven-Mod_Manager/pull/832), integrated at `main@550d74b62c9bbc3cef8922a4e019cf5239d90bde`, optimized dense shared-file planner pair IDs and per-plan overlay identity caches. It preserves explicit rule priority, mixed-case mod IDs, deterministic inference and the no-guess conflict policy. The synthetic A/B results and limits are recorded in `docs/research/PERFORMANCE-BASELINE-2026-11-16.md`.
- [#835](https://github.com/fengie/Heaven-Mod_Manager/pull/835), integrated at `main@b9acd9b2fca75ccf5eda7627f9b10b88cc93ec56`, upgraded Microsoft.Data.Sqlite to 11.0.0 and SharpCompress to 0.50.9, updated third-party notices and made NuGet/notice changes trigger full native Windows Feature PR verification. The exact candidate passed Windows Feature 43979469737, Security 43979469676, Updater Publication 43979469883 and AutoUpdate 43979469626.
- [#836](https://github.com/fengie/Heaven-Mod_Manager/pull/836), integrated at `main@8ed0a73ca4a320c49c579b8620a3b1869595d2b3`, added 10 bounded fault-path integration tests, 3 family topology/order-invariance unit tests, and opt-in bulk replay/family topology BenchmarkDotNet cases. Exact candidate `9cd082d94a9fcd9dc8f3993085d380ce7ad66b2c` passed Windows Feature [43982862135](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43982862135) and AutoUpdate 43982863098. Compile/test success is not measured benchmark latency, physical drag/drop or real RAR/7z corpus acceptance.
- [#838](https://github.com/fengie/Heaven-Mod_Manager/pull/838), integrated at `main@285ba72396ce942862842c89818cfce90ff64c56`, serializes durable mod-intake receipt commits across independent importer processes with an owned writer lease and re-read/merge under lock; preserves existing receipt hashes, input sources, path/reparse safety and safe duplicate semantics. Candidate `bbf8b17f3d6c4869016ad623df48cca3758083f5` passed [Windows Feature 43985886173](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43985886173) and AutoUpdate 43985886847. Installed multi-process/corpus acceptance remains separate.
- Immutable v8.8.110 [updater-main-535](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-535) targets earlier source `968d9e7d77a7d5872fb94a63eea0d9819586a0b8` and excludes the later #839 source. Installed WPF/large RAR/7z corpus and isolated updater rollback remain separate acceptance.

# v8.8.109 — November 16, 2026

- [PR #829](https://github.com/fengie/Heaven-Mod_Manager/pull/829) source merged at `main@9e3fc0be049cc43cbcaa506ff854502abc499773`: native Windows Explorer folder/archive drag-and-drop, ZIP/RAR/7z multiselect, game-scoped bulk archive sorting with per-candidate progress, cancellation and duplicate receipts; source archives and live game files remain unchanged.
- Reuse the original conservative archive format decoder, game-identity classifier, Inbox publisher and no-guess review path. Preserve cumulative byte safety on legacy single collection imports, while independently selected archive batches receive bounded individual copy budgets, avoiding a false all-or-nothing limit.
- Exact feature head `b1fb06ed803a355bf0b05e5bfd2afa4026fb76bd` passed [Windows Feature 43950868996](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43950868996) 26/26 with 555 integration tests and zero trace gaps; [AutoUpdate 43950868605](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43950868605) passed. The previous immutable v8.8.108 [updater-main-524](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-524) belongs to earlier source 93eb26a7. Immutable v8.8.109 [updater-main-530](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-530) was published from source a2910311; large real-user archive throughput and installed-client WPF/update/rollback remain separately unverified.

# v8.8.108 — November 15, 2026

- [PR #823](https://github.com/fengie/Heaven-Mod_Manager/pull/823) integrated at canonical `main@5c9b6f0a1b33e0520cb8d7f07db8a1b0684d07a7`: complete read-only existing mod layout inventory, managed-package inspection and WPF candidate review. This addresses the invisible refusal path of v8.8.107 without changing automatic splitting or stage/deploy semantics.
- Contextual Sifu PAK/SIG and Stellar Blade PAK/UTOC/UCAS filename companion groups, partial/unknown/manifest/FOMOD/shared-loader review groups, exact file conservation and 2,000-pattern synthetic regression coverage. No installed user files, original mod folders, game deployment or updater state modified by the preview. Tests are synthetic, not real user corpus proof.
- Exact-head [Windows Feature 43707926891](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43707926891) and [AutoUpdate 43707926895](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43707926895) passed on `20c7a71b9906c0d1c5cc0350fab124e32945fc63`; source integrated via #823. A distinct new immutable v8.8.108 ZIP/manifest is required before publication is claimed; installed-client source/health and #793 isolated updater rollback are separate. #791 remains open for genuine independently installable grouping and real Sifu/Stellar Blade hundreds-mod acceptance.

# v8.8.107 — November 15, 2026

- Source checkpoint [#819](https://github.com/fengie/Heaven-Mod_Manager/pull/819) merged on canonical `main@5b50e6581b4b1bef56ad09fe422621388f494c85`. Previously tracked single-package wrappers can now be explicitly reanalyzed from Dashboard → Separate Existing Mod Collections: recursively preview independently identifiable child packages, confirm, stage to their registered game Inboxes, and import through the established transactional path. Disabled unchanged source packages only; keep old source directories, mod IDs, activation, load order, and live game files untouched. New packages initially disabled.
- Native candidate `254f813f27be324cdf02f6a6b2dfcecb1bb53f0b` passed [Windows Feature PR Gate 43695906763](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43695906763) 26/26, including nested/replay/source-preservation/invalid-root integration regressions and 0 function-trace gaps; [AutoUpdate Contract 43695906697](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43695906697) passed. Other post-517 source on main includes [#815](https://github.com/fengie/Heaven-Mod_Manager/pull/815) folder-entry bounds and [#818](https://github.com/fengie/Heaven-Mod_Manager/pull/818) opt-in standalone review-only game assignment.
- Version metadata is a release candidate until exact-source Windows/README/Security/Ownership/AutoUpdate gates, protected publication, new immutable ZIP/manifest and matching public feed are independently observed. Check GitHub Releases for actual publication, not a version string. Keep immutable v8.8.106 [updater-main-517](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-517) unchanged. Physical installed-client/Heaven2 proof (#793), hundreds-mod user corpus, and unclassified/ambiguous real layouts (#791) remain independently unverified.

# v8.8.106 — November 15, 2026

- Serialized release candidate for robust individual-mod intake, combining merged [#803](https://github.com/fengie/Heaven-Mod_Manager/pull/803), [#805](https://github.com/fengie/Heaven-Mod_Manager/pull/805), [#807](https://github.com/fengie/Heaven-Mod_Manager/pull/807), [#808](https://github.com/fengie/Heaven-Mod_Manager/pull/808), [#809](https://github.com/fengie/Heaven-Mod_Manager/pull/809), [#810](https://github.com/fengie/Heaven-Mod_Manager/pull/810) and [#811](https://github.com/fengie/Heaven-Mod_Manager/pull/811) source. Deep directory wrappers, independent Stellar Blade PAK companions, full archive preflight, bounded full path classification, late/conflicting ZIP/folder manifest detection and safe ambiguous review are preserved.
- Source cutoff is now integrated: [#812](https://github.com/fengie/Heaven-Mod_Manager/pull/812) bounded third-party and oversized manifest scrutiny plus [#813](https://github.com/fengie/Heaven-Mod_Manager/pull/813) one cumulative physical-copy byte budget per selected collection are preserved in canonical `main@1e21c332995f2eba89a87f016b0f43360b73e268`, each with independent Windows Feature/AutoUpdate checks.
- Publish only after exact candidate CI and source reconciliation, protected version merge, exact-main Windows 26/26, and a **new immutable** v8.8.106 ZIP/manifest with verified source and SHA-256. Previous immutable v8.8.105 updater build 509 belongs to older source `e65a8990` and is not overwritten.
- Physical installed WPF acceptance, real hundreds-mod corpus, representative RAR/7z/solid/encrypted fixtures and positive isolated updater apply/rollback remain unverified (#791, #793). No customer Mods/State, game installations, or live updater namespace altered.

# v8.8.105 — November 14, 2026

- Merge [PR #802](https://github.com/fengie/Heaven-Mod_Manager/pull/802) at protected source `20b8fbb67f3ffe803026590cc77e5086d97b2db9`: read-only per-candidate WPF results for explicitly selected mixed folders and mod packs; show source/child path, registered game, route/duplicate/review outcome and evidence. Background auto-sort remains quiet; no live-game writes, guessing, source deletion, updater mutation or new dependency.
- Exact PR source head `a401f52c396faa9f952707d7a0e56a3848daa085` passed [Windows Feature Gate #43675134924](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43675134924), 26/26 stages with zero failures, including 454 integration tests and zero verifier trace gaps; [AutoUpdate Contract #43675134917](https://github.com/fengie/Heaven-Mod_Manager/actions/runs/43675134917) passed.
- The previous failed head revealed missing required constructor tracing; repaired the implementation and added a trace regression instead of weakening the function verifier. The previous v8.8.104 release [updater-main-504](https://github.com/fengie/Heaven-Mod_Manager/releases/tag/updater-main-504) is immutable and remains intact.
- Full real RAR/7z and solid archive test fixtures, explicit ambiguous-child manual assignment, installed interactive WPF UI/keyboard and #793 positive isolated updater update/rollback remain unverified and open. This serialized metadata is a **candidate** until exact-main 8.8.105 Windows release gate, immutable artifact and digest verification; no installed-client success is claimed.

# v8.8.104 — 2026-11-14

- Merge [PR #800](https://github.com/fengie/Heaven-Mod_Manager/pull/800) as `a4ad8123c2288f7b4c820d992e2f4a3e61a769dc`: opt-in read-only navigation to Heaven.gg through a bounded, strict public game-registry reader.
- Validate canonical `celtic-heroes`, `aion2`, and `monster-hunter-world` IDs; forbid unknown redirects, hostile domains, extra capabilities and automatic game/mod/deployment mutations. Launch the browser through the existing `ProcessDebug` audit wrapper.
- Windows Feature PR run 43668216512 passed all 26 verification stages (352 core, 112 automation, 453 integration); the full immutable release and installed-client/Heaven2 acceptance must be verified separately. The previous immutable v8.8.103 release 501 is preserved.
- Issue #793 remains open for a disposable owned Windows updater profile, real positive old-to-new client update and rollback, and independent installed health.

# v8.8.103 — 2026-11-14

- Merge PR #796 into protected main at `03219436e4f110dfa9b63a66452d94a2bb42553e`: conservative mod-boundary discovery separates independent mods from mixed folders and nested ZIP/RAR/7z packs; game-scoped Inbox routing is independent of active-game selection.
- Add Import Folder Once, repeat-safe child digests/receipts, bounded inspection/extraction and original-file preservation. Hold ambiguous loose payload, variant and FOMOD installer groups for review instead of guessing.
- Exact Windows candidate head `7896195b6e02581171b7395d487b33fbdc16c289` passed 26/26 verification stages, 342 core, 112 automation and 453 integration tests. This is source verification, not installed-client or immutable release proof.
- Issue #791 retains real RAR/7z fixtures, per-candidate manual assignment/preview, and installed WPF usability checks. Issue #793 retains independent safe updater E2E state isolation, update/rollback proof and physical Heaven2 evidence.

# v8.8.102 — 2026-11-08

- Integrate #789: designated-folder game mod classification and conservative per-game Inbox routing, original archive preservation, repeat-safe receipts, auto-populate Inbox intake, and wrapping visible controls.
- Integrate #790: one interactive manager per user/session, secure bounded same-user activation channel, same-window game switch, and rollback of current-game selection when candidate initialization or profile relinking fails.
- Preserve explicit invalid/ambiguous-game review rather than automatically assigning generic mod payloads, and keep activation/deployment separate from archive categorization.
- Keep exact-main H1 Windows build/release verification, positive installed-client E2E, updater rollback, and installed Heaven2 acceptance separate. Preserve issue #793's occupied-root fail-closed safeguard; archive pack decomposition remains tracked in #791.
- Add exact-main red-to-green acceptance coverage in #792 for duplicate launches, game switching, no horizontal scroll, and Auto Populate Inbox ingestion.

# v8.8.101 — 2026-11-08

- Repair confirmed GitHub GH013 protected-main evidence persistence (Windows Release Gate run 42448738104) without disabling the required pull-request or status checks.
- Stage exact-source, digest-bound Windows release verification evidence on a per-run branch for normal PR admission; do not grant new workflow permissions or force-push main.
- Replace public raw build/verification log embedding with a 0-failure summary and SHA-256 report/package digests, avoiding user-profile/runner path exposure.
- Stage installed-client E2E's already allowlisted one-file proof via the same PR-only path, preserving its source, ancestry, rollback and filesystem safeguards.
- Preserve v8.8.100 immutable updater build 493 (source 33c861dcd2af5554d4f225d8ea79a51ad72e1f91) as a prior release; v8.8.101 exact-main release and installed Heaven2 proof are still pending.

# v8.8.100 — 2026-11-07

- Stop empty-library startup from hashing unmanaged live game assets and remove automatic inference of vanilla Data folders as mod roots (#784).
- Organize future installed packages and verified archive downloads by canonical game ID under Mods by Game/<game-id>/{Installed,Downloads,Inbox,Archive}; read legacy libraries without moving user data (#785).
- Preserve uploaded and catalog-acquired archives with hash verification, keep updater manifests away from persistent user-owned downloads, and verify updater apply/rollback sentinels.
- Make catalog tests independent of expiring production compliance dates while retaining fail-closed provider checks; serialize updater integration tests across Windows CI processes.
- Fail closed instead of deleting a shared Windows user's LocalApplicationData updater root before installed-client E2E; add a regression proving unrelated pending state survives.
- Treat published update availability, installed-client E2E and physical NieR startup as separate acceptance boundaries; do not infer deployment from GitHub merging.

# v8.8.99 — 2026-10-05

- Make the concurrent SDK-isolation regression hermetic by testing sibling SDK-root/marker integrity directly instead of coupling the security invariant to repeated external `dotnet --version` startup latency.
- Preserve distinct run/attempt/job roots, path containment, destructive sibling cleanup, concurrent peer-content checks, bounded completion, and fail-closed cleanup.
- Keep exact SDK pinning and CI supply-chain enforcement unchanged while eliminating runner-load false timeouts that blocked PR verification.

# v8.8.98 — 2026-10-05

- Repair #558 exhaustive Browse Mods indexing so a first run with no saved provider cursor starts at page 1 instead of incorrectly reporting exhaustion.
- Centralize resumable provider exhaustion in CatalogSyncService, preserving saved-cursor resume and already-exhausted no-op behavior.
- Reject repeated continuation cursors and empty continuation pages to prevent unsafe/infinite provider loops.
- Add deterministic first-run three-page exhaustion and repeated-cursor regression coverage; keep Nexus full-catalog limitations explicit and keep #558 open for remaining breadth/scale acceptance.

# v8.8.97 — 2026-10-04

- Extend the shared paged-provider contract to CurseForge so Browse Mods can continue beyond its first page through the existing provider-neutral path.
- Persist a validated non-negative search index as the continuation, derive the next cursor from response pagination metadata, and stop at totalCount.
- Reject malformed or negative continuations before transport and add deterministic cursor, exhaustion, and invalid-cursor regressions.
- Keep issue #558 open for remaining provider breadth and end-to-end scale/performance acceptance.

# v8.8.96 — 2026-10-04

- Add an optional provider pagination contract and make GameBanana browse results resumable with opaque page/offset continuations so limit boundaries do not skip remaining provider IDs.
- Persist catalog continuation only after every item in the returned page is written; failed continuation preserves the prior cursor for deterministic retry instead of advancing past failed work.
- Add a Browse Mods **Load More** action serialized through the existing catalog sync gate, hidden during cached text search, with provider-failure isolation and clear remaining-page status.
- Add deterministic provider, sync-state, failure-retry, exhausted-no-op, and XAML binding regressions. Issue #558 remains open for broader multi-provider scale/performance acceptance.

# v8.8.95 — 2026-10-04

- Execute only the pure Auto Populate `BuildAsync` phase on a background thread so the measured planner workload no longer blocks WPF Dispatcher callbacks.
- Preserve preferred-selection capture, `RunBusy` foreground ownership, Dispatcher-owned row staging/`Changed`, timeline evidence, cancellation, final dependency validation, and Apply's authoritative current-state re-plan/mutation boundary.
- Add a behavioral STA/WPF regression proving Dispatcher callbacks continue while the build is blocked off-thread and a pre-cancellation regression proving cancelled work never enters the background build.
- Keep issue #735 open pending real installed enable/disable + Auto Populate UI/persistence timing and a durable latency/responsiveness budget.

# v8.8.94 — 2026-10-04

- Bound Auto Populate full-plan work for sparse libraries by accepting only provably isolated candidate closures without a per-candidate planner rebuild; exact-path, file/directory topology, explicit pair-rule, and MHW atomic structural-bundle interactions retain the existing full-planner fallback.
- Preserve safety with a mandatory final full deployment plan and dependency validation, while reusing that final plan rather than rebuilding it again solely for the invariant.
- Record Auto Populate planner-pass count, isolated fast-path count, and planner milliseconds in the result/timeline for observable performance evidence.
- Remove the duplicate full Mod Library analysis immediately before Apply; Apply remains the authoritative current-state planner/dependency preflight before mutation.
- Add deterministic 8/64/256-mod sparse-library regression cases proving one full planner pass independent of library size, plus explicit-incompatibility fallback coverage.

# v8.8.93 — 2026-10-04

- Bound updater transaction retention for already-proven Confirmed/RolledBack recovery generations to the two newest entries, reclaiming excess recent terminal history instead of waiting only on the age grace period.
- Preserve RollbackRequired/nonterminal recovery, prepared transactions, malformed or unknown state, reparse paths, Mods, State, and other ambiguous ownership fail-closed.
- Add deterministic integration coverage for four recent terminal generations plus active recovery and keep the new cleanup helper inside function-verifier trace coverage.

# v8.8.92 — 2026-10-03

- Expand the Settings storage reclaim action from updater-only cleanup to both updater-owned staging/recovery residue and manager-owned catalog-download scratch.
- Route catalog scratch cleanup through its existing lease/liveness, age, byte-quota, unknown-file, and reparse-point protections; do not broaden deletion to arbitrary cache or temp paths.
- Report aggregate and per-domain reclaimed bytes plus removed/deferred counts while preserving installed Mods, State, active/ambiguous ownership, and unknown files.
- Add UI/binding regression coverage for the unified disposable-storage command and both cleanup engines.

# v8.8.91 — 2026-10-03

- Add manager-owned lease records for catalog acquisition scratch downloads so crashed work can be reclaimed without guessing ownership.
- Reclaim only exited-owner catalog archives and temporary lease residue under age/byte-quota bounds; preserve active, ambiguous, unknown-shape, unleased, and reparse-point state.
- Require new prepared updater transaction leases to carry a certified process-start identity and safely classify legacy missing-start leases as exited only after their PID is gone.
- Add deterministic regressions for active/exited ownership, temporary-lease crashes, quota pressure, reparse containment, legacy updater leases, and real prepared-handoff process identity.
- Make the Mod Library visible bulk scope explicit and count-aware, disable visible bulk actions at zero rows, and make Refresh Visible target every member of every currently visible row rather than only staged/enabled descriptors.
- Include the residual catalog synchronization, migration/rules, and catalog regressions consolidated through #730 so the v8.8.91 notes describe the full source shipped since v8.8.90.

# v8.8.90 — 2026-10-03

- Re-certify authoritative SHA-256 file hashing with a second source read before accepting a result, rejecting equal-length mutations even when timestamps are restored.
- Re-certify source bytes before immutable CAS publication and database registration, preserving cleanup/no-publication semantics on mismatch.
- Preserve the single-pass non-authoritative XXH3 fast path and add deterministic regressions for mutation, stable hashing, cancellation, and failed capture cleanup.
- Isolate `actions/setup-dotnet` install roots per workflow run/attempt/job, clear only the job-owned directory, and enforce `global.json` plus `Assert-PinnedDotNetSdk.ps1` as the single SDK authority.
- Make function-verification confirmation byte-stable for unchanged source while refreshing changed fingerprints/source versions, with regressions for literal rejection of the former shared `RUNNER_TEMP\dotnet` root and verifier idempotence.

# v8.8.89 — 2026-10-03

- Add bundled privacy, terms-of-use, refund, cookie, local data-deletion, support/project-detail, and third-party notice documents and expose them from Settings.
- Keep the native-app compliance surface truthful: the current build has no first-party accounts, advertising, browser cookies, in-app payments, consumer-review system, or marketing email, while future introduction of those features is an explicit compliance-review trigger.
- Add self-service access to the manager data folder and deletion/reset guidance without treating durable Mods or archives as disposable state.
- Inventory centrally versioned third-party packages in the bundled notices and regression-check package/version drift.
- Complete UI Automation names for current preview/artwork images, keep explicit keyboard tab navigation/focus visibility, and regression-check the core palette against WCAG AA text-contrast thresholds.
- Document the complete 20-item engineering baseline in `docs/COMPLIANCE-BASELINE.md`; this is a product-control baseline rather than a claim of lawsuit immunity or jurisdiction-specific legal advice.

# v8.8.88 — 2026-10-03

- Generate deterministic public updater provenance records from exact artifact bytes, source SHA, version/build/tag/channel, and immutable release metadata.
- Reconcile the public `release-index.json` only after public/private immutable parity, using compare-and-swap plus bounded retry and rejecting conflicting source or release identities.
- Repair missing provenance on safe reruns without republishing immutable ZIP/manifest assets; same-version sources without an exact release remain a clean no-op.
- Verify local provenance inputs against immutable release digests and fall back to re-downloading/verifying published assets when rerun-local bytes differ.
- Normalize artifact and `Resolve-Path` results to arrays so Windows PowerShell 5.1 strict mode supports single-artifact provenance generation reliably, with a positive regression.

# v8.8.87 — 2026-10-03

- Keep literal Main/base packages staged on whenever a sibling component in the same logical mod is active, so optional overlays no longer accidentally replace their required base.
- Recognize same-Nexus `Ver3.1` / `Ver3.10` / `Ver4.2`-style package generations as a path-level revision stack: both sources remain enabled, newer revisions win only overlapping files, and older-only files remain deployed.
- Auto-stage the newest matching HPN 3.x compatibility generation when a Nexus 1965 HPN 4.x body is selected, while leaving stale same-major revisions and equal-version body alternatives off.
- Preserve sibling-choice safety: same-version variants and unrelated version-labelled packages are not silently ordered.
- Improve Mod Library component roles so inferred Main, Optional, and explicit Revision packages are visible instead of collapsing to generic Component labels.
- Add deterministic resolver regressions for Nexus-4678-style `Main → No Bats` composition and Nexus-1965-style mixed HPN generation precedence.
- Reclaim unindexed save-snapshot orphan directories during pruning, unlink orphan reparse points without traversing targets, and keep cleanup failures best-effort/retryable.

# v8.8.86 — 2026-10-03

- Add updater staging-capacity preflight before staging-directory creation or artifact download, using bounded artifact, extraction, and free-space headroom budgets with actionable low-disk diagnostics.
- Give unmanaged-adoption invocations intrinsically unique package roots, revalidate containment/reparse ancestry at copy time, certify copied SHA-256 against discovery identity, and keep failure cleanup scoped to the owned package.
- Add deterministic unmanaged-adoption regressions for concurrent package ownership, post-discovery ancestor-junction substitution, and post-discovery byte mutation.
- Reject descendant file/directory reparse points immediately before import publication and before recursive cleanup/rollback, with Windows junction regressions proving external targets are preserved.

# v8.8.85 — 2026-10-03

- Decouple exact-head feature PR verification from canonical release-version surface parity so concurrent product branches no longer race to own global release metadata.
- Keep repository identity, canonical-state shape, security policy, function verification, builds, analyzers, tests, fault injection, and self-test coverage unchanged in feature-candidate verification.
- Preserve the full strict canonical metadata/handoff checks in the main Windows release gate, with regression coverage preventing candidate-mode relaxation from reaching publication.

# v8.8.84 — 2026-10-03

- Serialize the updater integration-test classes that share the process-global updater root and canonical `pending-update.json` state.
- Leave unrelated integration tests parallel and preserve production updater validation semantics.
- Close #671 by preventing exact-head verification races that could corrupt another updater test's shared pending state.

# v8.8.83 — 2026-10-03

- Close #650 by making self-test and installed-client updater E2E temp roots self-clean on success and failure instead of silently accumulating under the Windows temp directory.
- Clear pooled SQLite handles before self-test teardown, stop updater-owned processes before deletion, and use bounded retry/backoff so transient Windows file locks do not become permanent disk leaks.
- Persist only the disposable updater harness summary/evidence outside its raw profile, then delete the marked disposable profile in `finally`.
- Add marker-validated stale scratch maintenance for abandoned MHW self-test/updater E2E roots while refusing unmarked, active, reparse-point, unrelated, user-data, repository, or WSL paths.

# v8.8.82 — 2026-10-03

- Bind updater helper handoff transaction identity to the target manifest plus canonical install, staging, and manager-home roots.
- Validate helper request topology before mutex acquisition or recovery-journal access, including exact backup, journal, health, pending, and staging path relationships.
- Reject cross-attempt/root substitution, noncanonical path spellings, malformed health/process identity, updater-owned health arguments, and reparse-point substitution.
- Require the helper request to agree with canonical pending update state, while retaining safe no-op handling for already-confirmed transactions after pending cleanup.
- Add adversarial updater handoff regressions covering mutable request paths, traversal aliases, canonical reread, and Windows junction rejection.
- Delete the downloaded updater ZIP after successful extraction and product-manifest verification so a staged update does not retain both compressed and extracted copies.
- Delete the entire staging attempt after successful installed-file confirmation, after the recovery journal is durable and pending state is retired.
- Add conservative startup garbage collection for old orphan staging attempts and terminal confirmed/rolled-back transactions while preserving current pending state and all nonterminal recovery state.
- Refuse cleanup through reparse points, preserve malformed/unknown updater state instead of guessing, and add deterministic retention/cleanup regressions.

# v8.8.81 — 2026-10-03

- Replace raw installed-client updater E2E JSON promotion with a versioned allowlisted durable evidence projection.
- Bind persisted target-source identity to the exact tested workflow SHA and validate release identity plus update, rollback, UI, and sentinel assertions before persistence.
- Exclude absolute runner paths/usernames, process and attempt IDs, target-only path inventories, product logs, timestamps, runner OS/architecture/SDK metadata, and unknown future properties from Git history.
- Preserve the compatible raw evidence SHA-256 provenance header and add adversarial canary regressions for machine-local data, unknown fields, invalid release identity, unexpected semantic values, and tested-source mismatch.

# v8.8.80 — 2026-10-02

- Restore complete canonical-main history before installed-client updater E2E evidence ancestry/drift checks so evidence-only main commits are recognized as descendants of the tested release source.
- Refresh the explicit `origin/main` remote-tracking ref before persistence classification instead of relying on shallow checkout state.
- Add release-policy regression coverage that requires unshallowing before `merge-base --is-ancestor`, closing the v8.8.79 durable-evidence gap exposed by run `37085941626`.
- Name uploaded installed-client E2E evidence artifacts with the exact tested release SHA rather than the later workflow/evidence commit SHA.

# v8.8.79 — 2026-10-02

- Keep save-snapshot pruning coherent for indexed reparse entries by unlinking only the immediate link and retaining the database row when unlink fails.
- Preserve external reparse targets and prohibit recursive traversal during pruning.
- Make last-known-good change detection symmetric across saved/current mod identities so removed mods are no longer silently omitted.
- Add Windows junction safety plus unchanged/mixed add-remove-change regressions.

# v8.8.78 — 2026-10-02

- Distinguish Browse Mods' initial empty catalog from a query with zero visible matches.
- Add in-place **Refresh Providers** and **Clear Search** recovery actions with accessible names, and hide the dead-end selection prompt while no row can be selected.
- Keep selected details synchronized to the visible provider/mod identity after result replacement so filtered-out selections cannot remain stale.
- Replace the misleading filtered-result `cached` badge with a truthful visible-result count.
- Add deterministic state/XAML regressions covering empty, zero-match, populated, recovery-action, and selection-state contracts.

# v8.8.77 — 2026-10-02

- Route the updater installed-client E2E publication classifier from unavailable GitHub-hosted `ubuntu-latest` capacity to the known-good self-hosted Heaven Windows runner.
- Preserve the classifier's read-only contents permission, exact immutable-release decision, canonical-main ancestry check, and fail-closed installed-client E2E gating.
- Replace the stale regression that required `ubuntu-latest` with a job-scoped assertion for the self-hosted runner labels.
- Make hosted-Windows evidence persistence advance `CURRENT_REVISION.json`, `CURRENT_STATE.md`, and `NEXT-AGENT-START-HERE.md` in the same exact-source evidence commit instead of leaving successor state one release behind.
- Add current-version closure/source/run consistency validation, adversarial stale-state fixtures, and a focused sync-helper regression so evidence-only commits cannot silently advertise obsolete integration work.

# v8.8.76 — 2026-10-02

- Add a credential-free, schema-bounded Vortex handoff contract for Monster Hunter: World without reading Vortex private state, credentials, cookies, deployment folders, or authenticated download state.
- Export only reviewed local package/profile identity, enable/priority intent, optional Nexus mod/file IDs, and optional managed-file SHA-256 values; generic source URLs are excluded and unknown fields fail closed.
- Validate the exact MHW game contract, normalized managed paths, hashes, duplicate identities/targets, manifest size, and mod count before any handoff can be saved as a profile.
- Re-read and re-match at import time so stale previews cannot authorize changed local content; missing, ambiguous, wrong-game, malformed, and hash-mismatched entries remain disabled.
- Save imports as isolated manager profiles only; Vortex-specific failures do not mutate live deployment or normal manual-mod-manager state.
- Write exported handoffs through same-directory temporary files and atomic replacement so an interrupted export cannot replace a previously valid handoff with partial JSON.
- Add deterministic credential-boundary, traversal/game-path validation, round-trip, ambiguity, atomic-export, and isolation regression coverage.
- Extend the continuity preflight so CURRENT_STATE must identify the exact current patch, preventing stale canonical-state handoffs from silently surviving later integrations.

# v8.8.75 — 2026-10-02

- Give the Mod Library whole-mod enable checkbox an accessible name bound to the current mod `DisplayName`.
- Give advanced component toggles accessible names bound to their current `Label` while retaining native WPF checkbox TogglePattern and keyboard behavior.
- Keep accessible identity data-bound so DataGrid/ItemsControl recycling cannot retain a previous item's name.
- Add deterministic XAML regression coverage for both toggle surfaces.

# v8.8.74 — 2026-10-02

- Add a lightweight `workflow_run` classifier ahead of the self-hosted updater installed-client E2E.
- Execute the expensive E2E only when the upstream source has an exact immutable updater release.
- Classify a missing exact release as an intentional supersession only when canonical `main` is proven to be a descendant of that source; canonical or divergent missing-release states remain hard failures.
- Share the decision logic through `UpdaterReleasePolicy.ps1` and add deterministic policy/workflow regressions covering published, superseded, canonical-missing, divergent, least-privilege, and heavy-job gating behavior.
- Keep exact-source release resolution inside the installed-client E2E as defense in depth.

# v8.8.73 — 2026-10-02

- Resolve the exact updater ZIP identity from `update-manifest.json`, recompute its SHA-256, and fail closed on any manifest/artifact mismatch before provenance or publication.
- Generate GitHub SLSA build provenance with SHA-pinned `actions/attest` and verify the attestation against `fengie/mhw-mods` before the first updater publication mutation.
- Grant the release workflow the required OIDC and attestation permissions while keeping the existing non-cancellable public/private publication transaction and stale-main guard intact.
- Make private-repository availability explicit: public repositories attest automatically; private repositories require GitHub Enterprise Cloud and `MHW_ENABLE_GITHUB_ATTESTATIONS=true`; unsupported private runs record an explicit skip instead of claiming provenance.
- Add updater publication policy regressions covering action pinning, permissions, provenance ordering, exact subject name/digest wiring, private-tier gating, digest recomputation, and pre-publication attestation verification.
- Close #583 as implementation-complete while retaining external GitHub plan entitlement as an explicit operational constraint.

# v8.8.72 — 2026-10-02

- Prevent torn live-save snapshots by requiring stable source metadata plus matching SHA-256 observations before atomically promoting a copied save into a successful snapshot.
- Retry bounded concurrent save mutation, remove incomplete snapshot payloads on pre-record failure/cancellation, and add deterministic mutation/cancellation regression coverage.
- Revalidate the exact workflow SHA against canonical `main` immediately before the first updater publication mutation; stale queued release runs skip both public and canonical publication.
- Enforce canonical-ready active continuity state in `Test-AgentHandoff.ps1`: `integrationState=canonical-main`, `workingBranch=main`, non-candidate status, and no retained candidate source commit.
- Add negative fixtures for stale integration state, stale feature working branches, candidate status, retained candidate source commits, and active PR/issue state.
- Add an intentional Browse Mods no-selection detail state and keep install disabled until an exact provider file is selected, while preserving stale-file clearing when mod selection changes.
- Close audit findings #575, #576, and #577 while leaving issue #578 and the remaining catalog/UX/recovery queues independent.

# v8.8.71 — 2026-10-02

- Add an optional installed-origin snapshot provider contract so exact update checks can reuse one authoritative mod/file hydration when a provider supports it.
- Implement the snapshot path for GameBanana, eliminating the duplicate `/Core/Item/Data` detail request previously made for each installed-origin update check.
- Preserve the existing two-call fallback for other providers plus cancellation, provider health/failure classification, exact mod/file identity validation, and the rule that replacement files are never guessed.
- Add a deterministic request-count regression proving one GameBanana installed-origin check performs exactly one detail request.
- Reconcile the change onto canonical v8.8.70 main; the two stale-profile edge cases found after PR #572 are tracked separately in issue #578.
# v8.8.70 — 2026-10-02

- Repair a persisted same-root game profile when its executable is missing instead of allowing that stale record to suppress automatic installed-game discovery indefinitely.
- Preserve the existing profile ID and active-game selection during repair, while filling missing store and Steam app metadata from the discovered candidate.
- Leave same-root profiles with a live executable untouched and avoid duplicate registration.
- Refuse automatic Monster Hunter: World repair through a non-`MonsterHunterWorld.exe` executable when MHW identity is known from the persisted profile or Steam app 582010 discovery metadata.
- Add deterministic regressions for inferred executable repair, live-profile no-op behavior, MHW adapter protection, and the stale-generic/MHW-discovery edge case.
- Preserve the integrated v8.8.69 provider-aware catalog search and 1000-row cache capacity boundary; #558 remains open for broader discovery/pagination scale work.

# v8.8.69 — 2026-10-02

- Make explicit Browse Mods searches contact only configured providers that advertise `CatalogProviderCapabilities.Search`, while keeping per-keystroke filtering cache-only.
- Persist provider search results through the existing source-aware `CatalogSyncService` cache boundary and isolate provider failures so cached matches remain usable.
- Preserve providers' declared capability contracts rather than probing unsupported full-catalog text-search modes.
- Raise `CatalogRepository`'s bounded search result ceiling from 500 to 1000 so the already-virtualized 1000-row Browse Mods capacity is actually reachable.
- Add regressions for capability gating, cache-only debounce behavior, and deterministic search results beyond the former 500-row ceiling.
- Preserve the completed v8.8.68 selector/updater acceptance boundary; #558 remains open for broader provider-aware pagination and scale work.

# v8.8.68 — 2026-10-02

- Expose the active game's selected `DisplayName` directly on the header ComboBox automation peer with `AutomationProperties.ItemStatus`, preserving the stable `Active game` accessibility name.
- Add `TextSearch.TextPath="DisplayName"` so the selector has a control-level human-readable text fallback in addition to the existing `DisplayName` data template.
- Change packaged selector acceptance to validate the visible/bounded ComboBox peer value because installed v8.8.67 E2E #290 proved the closed WPF ComboBox exposes zero raw UI Automation descendants.
- Preserve strict failure behavior for missing/raw `GameProfile { ... }` selected values plus enabled Switch/Settings checks, and retain the structural XAML guard for the visual selected-content template.
- Record updater-main-381 as a successful immutable v8.8.67 publication; #556 remains open because its second installed-client E2E attempt failed at selector acceptance after the first attempt hit a transient GitHub asset HTTP 500.

# v8.8.67 — 2026-10-02

- Give the active-game ComboBox its own stable Windows UI Automation ID and explicitly expose the rendered game-name TextBlock's accessible name.
- Make packaged selector acceptance traverse the WPF raw automation tree instead of relying on Control View descendants, while still rejecting any raw `GameProfile { ... }` rendering.
- Capture bounded raw-tree diagnostics in selector failures so headless/session-specific accessibility behavior can be debugged precisely.
- Print installed-client E2E logs and failure evidence directly into the Actions console before failing, so diagnostics remain available even when GitHub artifact storage is full.
- Keep issue #556 open until the exact v8.8.67 package passes update, rendered-selector UI acceptance, adjacent-action checks, and rollback.

# v8.8.66 — 2026-10-02

- Extend the real packaged updater E2E so it inspects the updated WPF application's UI Automation tree and verifies the closed header game selector renders the active profile's human-readable display name.
- Fail installed-client acceptance when the selected surface exposes raw `GameProfile { ... }` record text, the expected rendered text is missing, or the adjacent Switch/Settings actions are unavailable.
- Add a stable automation ID to the selector display template while retaining character ellipsis for long game names.
- Make the updater E2E evidence verifier require selector UI evidence, so future releases cannot claim installed-client success without carrying the rendered selector result.
- Keep issue #556 open until this exact v8.8.66 candidate is verified, published, and the packaged UI Automation acceptance passes.

# v8.8.65 — 2026-10-02

- Fix the app-owned WPF ComboBox closed-selection presenter to reuse the control's `ItemTemplate`, `ItemTemplateSelector`, and `ItemStringFormat` instead of the unreliable `SelectionBoxItemTemplate` path.
- Keep the header game selector's `DisplayName` item template for dropdown rows while now applying the same template to the selected game, preventing raw `GameProfile { ... }` record text.
- Strengthen XAML regression coverage so the custom dark ComboBox template cannot silently revert to `SelectionBoxItemTemplate`/raw-object rendering.
- Reopen issue #556 based on installed-client evidence; installed Windows/WPF visual confirmation remains required after the source fix.

# v8.8.64 — 2026-10-01

- Fix the main-window game selector so the custom dark ComboBox renders `GameProfile.DisplayName` rather than raw record/debug text.
- Replace the plain Browse Mods identity cell with artwork-backed rich rows showing summary, author, category, downloads, provider, version, update time, and cache state.
- Add selected-mod artwork plus version/update context while preserving exact-file loading, provider-page handoff, and safe acquisition.
- Accept only credential-free HTTPS thumbnail URIs at the UI projection boundary.
- Enable recycled DataGrid row virtualization, raise provider refresh requests from 60 to 100 items, and raise cached visible results from 250 to 1000.
- Add focused XAML/source regression coverage and keep deeper provider-aware expansion/search plus filter/sort/provider-health UX tracked in #558 and #559.

# v8.8.63 — 2026-10-01

- Harden permitted HTML crawler path authorization with segment-boundary matching and stricter manifest-prefix validation.
- Replace arbitrary `HttpClient` injection with a production crawler transport that disables automatic redirects.
- Resolve redirects manually with a five-hop bound and validate every target before request dispatch.
- Reject off-origin, HTTP, alternate-port, credentialed, out-of-prefix, missing-location, looping, excessive, and transport-rewritten redirect flows.
- Add deterministic tests proving disallowed redirect targets are never contacted while preserving content-type/size bounds, compliance reviews, kill switch behavior, and cancellation.

# v8.8.62 — 2026-10-01

- Add an integrated **Browse Mods** WPF surface over the provider-neutral SQLite/FTS catalog cache with local search, exact file inspection, provider-page handoff, and failure-isolated refresh.
- Add a bounded catalog acquisition bridge that accepts only exact provider/game/mod/file identities, requires credential-free HTTPS endpoints at the durable boundary, downloads direct artifacts into manager-owned temporary staging, hashes them, and routes them through the existing archive inspection/import pipeline.
- Persist exact installed provider mod/file origins after successful direct import and expose exact-origin update checks that fail closed when a source/file disappears or changes instead of guessing replacements.
- Recover the official CurseForge REST adapter, transport, compliance policy, deterministic fixtures/tests, and the generic permitted crawler framework with reviewed terms/robots, path/origin containment, response bounds, and kill switch.
- Keep CurseForge opt-in through `MOD_MANAGER_CURSEFORGE_API_KEY` plus `MOD_MANAGER_CURSEFORGE_GAME_ID`; secrets and expiring download URLs remain outside durable catalog records.
- Reconcile all catalog work onto current v8.8.61 main rather than reviving stale issue #281 branches.

# v8.8.61 — 2026-10-01

- Replace remaining system-light WPF scrollbars with application-owned dark ScrollBar and Thumb chrome while retaining vertical/horizontal paging behavior.
- Request immersive dark mode for the native Windows title bar through a constrained System32 DWM import without enabling unsafe blocks for the application.
- Repair the updater build-identity display string that shipped mojibake (`â€¢`) and use an ASCII-stable separator for version/build/SHA text.
- Add regressions for dark scrollbar ownership, title-bar dark-mode interop, clean build labels, and literal escaped-newline corruption in the interop source.
- Reconcile on top of integrated v8.8.60 so the Dashboard stretch/clipping repair and runtime/updater hardening remain intact.

# v8.8.60 — 2026-10-01

- Reconcile RECOVERY-004 from the archived audit/runtime hardening lanes onto current 8.8.59 Settings lineage without importing stale version or continuity metadata.
- Restore Dashboard stretch semantics by removing the direct viewport-width binding and using stretch alignment on the ScrollViewer/content wrapper.
- Make first-use metadata refresh retry-safe: completion is recorded only after successful refresh/reload/analysis, while failure or cancellation clears the in-flight state for a later retry.
- Serialize staged program-update identity through the final helper-launch boundary under `programUpdateGate`, invalidating prepared handoffs if a newer staged candidate replaces them while preserving automatic-update and manual-update intent.
- Redact updater health token/file/attempt values from startup diagnostics and add behavioral/structural regressions for all four recovered hardening fixes.
- Focused Windows evidence before versioning: Release build 0 warnings / 0 errors, IntegrationTests 268/268, FunctionVerifier 1469 functions with 0 trace gaps, 0 uncovered call sites, and 0 parse errors.

# v8.8.59 — 2026-10-01

- Add a dedicated Settings tab with persistent preferences for automatic program updates, UI animations, last-tab restore, Apply/discard confirmations, and periodic background metadata refresh.
- Allow automatic program updates to be switched off while preserving the existing explicit Check for updates path as manual install intent.
- Persist settings under the isolated Next state root using atomic same-directory replacement and fall back to safe defaults if the JSON file is malformed or unreadable.
- Apply motion and update preferences immediately, remember the selected tab when requested, and gate periodic metadata refresh without removing demand-loaded refresh.
- Add focused integration regressions for defaults, persistence, malformed settings, Settings bindings, and manual/automatic updater separation.

# v8.8.58 — 2026-09-30

- Replace the native Windows ComboBox surface with application-owned dark-theme ComboBox and ComboBoxItem templates.
- Preserve readable selected/dropdown text while styling popup, hover, focus, selected, arrow, and disabled states from the existing application palette.
- Replace the v8.8.49 matched-system-color regression with a dark-chrome regression that requires the custom template and rejects Windows control brush fallback.
- Recover only the still-useful RECOVERY-005 UI/test semantics from the archived branch; stale archive version/continuity metadata is not imported.
- Integrate the verified source/test tranche via PR #549; installed Windows/WPF visual/interaction acceptance remains an explicit runtime follow-up before RECOVERY-005 is marked DONE.

# v8.8.57 — 2026-09-30

- Cut global programming-agent bootstrap authority over from MHW to `fengie/heaven-toolbox@main`.
- Removed MHW's duplicated global trainer, Git doctrine, plugins, Heaven Bridge, Agent Control, and generic tooling roots after Toolbox parity/inventory completion.
- Relocated MHW-only FunctionVerifier and SelfTest executables under `tests/` and updated solution/build/release verification references.
- Replaced global-infrastructure CI copies with a MHW product-security gate plus a fail-closed ownership regression gate.
- Updated durable MHW handoff/routing metadata so product continuity stays local while reusable permissions, routing, training, and tools resolve through Heaven Toolbox.
- Repaired cutover regression coverage for the relocated FunctionVerifier path, fail-closed Core Rule authorization, and recursive handoff continuity wording.
- Removed global-tool work from MHW's active revision/recovery state and transferred remaining Agent Control/Heaven/plugin context follow-up to Heaven Toolbox issue #5.
- Scoped mixed historical ledgers so old Agent Control/Heaven/plugin entries remain provenance only; complete pre-cutover copies are preserved under Toolbox `history/mhw-global-tooling/`.

# v8.8.56 — 2026-09-30

- Run one automatic best-effort installed-game discovery pass on the first Games-page refresh while retaining the explicit manual rescan and executable-selection fallback.
- Isolate launcher discovery failures and serialize registry mutations so background discovery cannot race manual game-profile writes.
- Expand bounded discovery across Steam libraries, Epic, GOG, and Xbox Games installs; preserve launcher-proven roots and avoid whole-drive executable crawling.
- Replace shallow executable probing with bounded breadth-first lookup that skips reparse/support/redistributable trees and filters helper, installer, crash-handler, and anti-cheat executables without rejecting legitimate Crash-named games.
- Add regressions for mixed MHW + generic first-refresh discovery, one-time lifecycle behavior, Steam multi-library manifests, nested executable resolution, Xbox Content roots, and helper filtering.
- Recover the escaped-defect precedent as LR-063 and keep RECOVERY-007 active until exact-head and Windows/runtime evidence closes it.

# v8.8.55 — 2026-10-01

- Restore a canonical project/recovery ledger containing every still-unique work lane discovered after the branch-zero cleanup.
- Define branch cleanup as semantic work extraction: useful code/tests/research/evidence must be integrated or converted into an actionable canonical-plan item before a stale branch ref is deleted.
- Make archive-only preservation explicitly non-terminal; cleanup dispositions are INTEGRATED, EXTRACTED, SUPERSEDED, or REJECTED.
- Propagate the rule through the Git directive, agent bootstrap, generic operating standard, multi-agent coordination training, learned-rules ledger, and handoff verification.
- Record v8.8.54 Agent Control coordination as recovered/integrated while leaving the remaining archived lanes visible for completion.

# v8.8.54 — 2026-09-30

- Enforce case-insensitive mutable-boundary collision checks during workflow preflight so `Foo` and `foo` cannot become separate writers.
- Reject routing manifests that assign the same mutable boundary to multiple slots instead of trusting contradictory ownership state.
- Reject counted direct deployment when one explicit mutable boundary is supplied; callers must assign distinct boundaries explicitly rather than receiving synthetic `#1`/`#2` leases.
- Add focused routing/deploy/lease regressions and advance Agent Control runtime/private-plugin identity to 0.6.25.

# v8.8.53 — 2026-09-30

- Add the standalone `plugins/agent-work-reports` dashboard for glanceable overall task and agent progress.
- Ingest authoritative Agent Control snapshots/logs plus bounded explicit plan/progress/blocked/done checkpoints with an offline JSONL fallback.
- Keep the reporting app loopback-only and non-mutating, with a stable `agent-work-reports/view/v1` boundary for later Agent Manager integration.
- Wire the plugin into catalog/root verification and preserve deterministic unit, syntax, and HTTP-smoke coverage.

# v8.8.52 — 2026-09-30

- Compact Agent Manager's high-volume operational surfaces into collapsed summary cards with a responsive at-a-glance overview and bounded per-card scrolling.
- Preserve explicit Inspector behavior while auto-opening it for agent/notification inspection and surface critical/warning notification counts in collapsed summaries.
- Add restrained transform/opacity motion, reduced-motion/hidden-page safeguards, and opt-in generated Web Audio UI feedback without continuous animation or polling sounds.
- Advance Agent Control/plugin identity to 0.6.24 and retain regression coverage for the compact overview and motion/audio contract.

# v8.8.51 — 2026-09-30

- Fixed the corrupted Windows desktop shortcut icon by removing the malformed 48×48 PNG frame while preserving the valid 16×16, 24×24, and 32×32 application artwork.
- Added deterministic ICO/PNG integrity coverage for frame bounds, image dimensions, per-chunk CRCs, and exact IEND termination.
- Classified shell-visible binary assets as verified release inputs so a successful compile cannot silently ship structurally corrupt icon resources again.

# v8.8.50 — governance integration and enforcement repair
- Reconcile superseded PR #525 compact operating standard, role deltas and current-state consolidation onto v8.8.49 main while preserving its repaired ancestry.
- Preserve pre-response/global training and full constitution startup obligations; repair recursive successor validation and raw UTF-8 budget enforcement.
- v8.8.49 UI exact-head gates remain historical source proof; v8.8.50 requires fresh exact-head verification. v8.8.48 source/build357 release closure is retained separately.
- Scope Workflow Feature CI concurrency by PR/ref so superseded runs cancel only their own lane; unrelated PRs queue on Heaven instead of canceling exact-head verification for the integration candidate.

# v8.8.49 — 2026-09-30

- Fixed low-contrast selected text in native WPF ComboBoxes by pairing system control background and text brushes.
- Fixed the Mods empty-state overlay so collection-count changes notify InstalledCount and reveal populated mod content.
- Added focused XAML and UX regressions for both defects.

# v8.8.48 - Mods layout integration
- Reconcile original PR522/head e0b423e7 without discarding newer main or rewriting its externally created branch.
- Remove explicit ContentPresenter ActualWidth binding from direct Mods root; preserve automatic Stretch.
- Strengthen existing wide-layout guard with parsed direct-wrapper assertions, independent of attribute formatting or unrelated descendant grids.
- Persist exact v47 release/controller/browser/rollback closure and semantic branch inventory.
- Actual styled WPF probes at four widths preserve layout; loaded .NET10/populated-VM reproduction remains unverified. No new features or claim that probes prove the original reported cause.

# v8.8.47 — existing bug integration
- Recover exact federation inspector fix from branch8f78d21d without stale server/version history. Linked managed identity remains lineage.
- Add executable notification/direct-inspection regression with arbitrary IDs and retired records; existing card routes share the function.
- Repair v8.8.46 handoff version mismatch and over-budget manager bootstrap; preserve all P0 criteria in required indexed history rather than raising the budget.
- Persist v8.8.45 exact publication/rollback closure and branch/UI review limits.
- Agent Control/runtime/plugin version0.6.22; no new features.

# v8.8.46 — cross-repository agent training bootstrap
- Make `fengie/mhw-mods` the canonical global training/bootstrap source before any agent works on any repository.
- Require current MHW training first, then target-repository-specific instructions/state; stale copied training may not silently substitute for the live baseline.
- Propagate the rule through `AGENTS.md`, the generic trainer, shared swarm/manager contracts, and every standalone agent role template.
- Require managers, schedulers, successors, and sub-agents to inherit the same gate, with existing authorized fallback/TRAINING-BLOCKED behavior when the canonical training source cannot be established.
- Documentation/governance-only patch; no runtime or plugin behavior change.

# v8.8.45 — maintenance consolidation and junior handoff
- Prepare bounded existing-behavior, branch-classification, installed-updater and authenticated-control reliability assignments with acceptance/escalation criteria.
- Record preserved branch ancestry without treating rebased/squashed history as proof of unique behavior or deletion authority.
- Reconcile the navigation precedent with completed exact-source release evidence; retain candidate failure history.
- Freeze new features for this maintenance cycle and preserve current runtime/plugin versions.

# v8.8.44 — Windows-safe agent ownership state
- Accept one leading UTF-8 BOM in primary/backup/legacy controller state, preserving newer tasks/leases rather than recovering an older backup for a supported encoding.
- Reuse the strict decoder during pre-save backup validation; keep BOM-free atomic writes and corrupt-state read-only/paused behavior.
- Add real isolated server/HTTP regressions for newer-primary precedence, backup preservation/interruption recovery, legacy uncertain-agent identity, and malformed/duplicate/misplaced BOM rejection.
- Strengthen the prior Windows-encoding precedent with LR-059 and generic training; Agent Control/root+nested plugin version 0.6.21.

# v8.8.43 — bounded indexed-context navigation
- Enforce actual compact CLI output, escaping and newline within the 8 KiB envelope; preserve pagination continuation without dropped lines when serialization expands content.
- Add hash-checked literal `--search` and Markdown `--heading` modes to the canonical repository-context CLI.
- Keep navigation inside indexed repository documents and existing symlink/path/source-size protections; exact indexed SHA-256 remains mandatory.
- Bound queries to one 256-byte line, results to 50, output to 8 KiB, snippets to 512 bytes, and disclose result-set/snippet truncation.
- Return stable line numbers and heading levels so agents can navigate directly into existing bounded pagination without regex execution or persistent caches.
- Advertise search/heading commands and result limits in the live bootstrap packet; advance Agent Control/plugin identity to v0.6.20 and prompt-library identity to 2026.09.30.3.
- Add focused API/CLI regressions for matching, heading selection, stale hashes, malformed queries, conflicting flags and byte/result bounds.

# v8.8.42 — current CI evidence and fail-closed release gates
- Extend Heaven Workflows to v0.4.0 with exact repo/SHA/event/branch Actions evidence through an injected authorized reader, bounded pages/responses/output and explicit provider/partial errors.
- Retain the newest provable workflow result, reject ambiguous ordering/identities and changing counts, and expire snapshots after two minutes.
- Reject conflicting same-gate histories and authoritative running states; revalidate snapshot status/freshness at publication authorization while retaining exact source/artifact/plan/confirmation rules.
- Capture the connector main-run omission in the existing PG-005 owner/plan/contract; no duplicate credentials, transport, publication or cancellation implementation.
- Add behavioral regression/pagination/provider/scope/freshness tests, precedent, LR-056 and generic training propagation.

# v8.8.41 — bounded startup and scalable context retrieval
- Add read-only Agent Control bootstrap CLI/API with exact HEAD/main identities, two-minute expiry, hash manifests, current verification scope and bounded/truncation-marked ownership.
- Add whitelisted SHA-256-checked context pagination with UTF-8 byte/line bounds, linked-path refusal, stale-source rejection and clear recovery errors.
- Compact AGENTS/current revision while retaining the complete prior policy and revision snapshot in canonical indexed/reference history.
- Enforce a 64 KiB full-read core budget (including manager training) and 32 KiB packet budget; preserve task-relevant expansion, authorization, ownership and exact-source verification.
- Reuse the already-successful inventory fetch for worker base resolution instead of performing a duplicate remote refresh.
- Exercise real Git, CLI, HTTP, stale/expired/changed source, path safety, ownership scale, manager training and budget failures; advance Agent Control/plugin to v0.6.19.

# v8.8.40 — efficient agent bootstrap
- Replace the fixed full-corpus startup reread with a compact full-read core plus hash-verified indexed continuity/training context.
- Keep task-relevant precedent, learned-rule, source, test, architecture, ownership, and verification expansion mandatory without rereading giant historical ledgers by default.
- Require pagination/chunking for truncated tool output instead of false training-blocked states.
- Treat a missing preferred CLI, one failed network route, or no local checkout as recoverable routing conditions and require authorized GitHub connector/API, canonical worktree, Heaven Bridge/Agent Control, or CI fallbacks before BLOCKED.
- Optimize senior/premium agents for architecture, root cause, review, integration, and verification decisions; offload mechanical evidence collection when practical.
- Add Agent Control regressions pinning the core/index split, indexed large ledgers, fallback language, and blocker criteria; advance Agent Control/plugin identity to v0.6.18.
- Recover the product verification repairs already isolated on #507 onto current-main lineage without its stale release metadata: CA1822 closure, WPF/trace instrumentation, planner/conflict ambiguity and update semantics, Atom/GitLab normalization, and matching regression fixtures.

# v8.8.39 — Heaven Local Bridge primary reliability
- Make Heaven Local Bridge the explicit primary control path for heaven2/heaven and keep Remote Desktop Commander as an on-demand fallback.
- Add a machine-local `HeavenBridge/auth/allow-repo-acl-only` marker consumed by worker v8 and Agent Control v0.6.17, eliminating restart-sensitive environment-only authorization for the private GitHub relay compatibility mode.
- Add `Set-PrimaryControlMode.ps1` to persist the local ACL marker and convert the RDC scheduled task to triggerless/on-demand operation.
- Ignore Python `__pycache__` / bytecode so bridge STATUS and recovery are not poisoned by harmless runtime caches.
- Preserve HMAC as the secure default; repo-ACL-only execution still requires explicit local opt-in.
- Add worker/provider regressions; advance Heaven Local Bridge plugin to v0.8.3 and product version to v8.8.39.

# v8.8.38 — Retire superseded retry parents
- Stop treating `retry-dispatched` as an unconditional managed-agent retention state after a replacement has taken ownership.
- Allow terminal superseded retry parents to flow through the existing fail-closed retirement proof, branch/worktree safety checks, durable retirement archive, and registry removal.
- Keep unresolved `retry-pending`, retry-blocked, work-incomplete, work-unverified, active task, candidate, cleanup-required, dirty, divergent, and unproven ownership states visible.
- Add regression coverage for the exact failed + retry-dispatched + superseded tombstone leak; advance Agent Control to v0.6.16 and product version to v8.8.38.

# v8.8.37 — Agent registry lifecycle closure
- Generalize managed retirement beyond retry-exhausted rows while preserving unresolved recovery/attention/candidate/cleanup states.
- Fail closed on live unowned PIDs, incomplete branch provenance, committed divergence, or dirty worktrees; preserve the affected task as needs-attention rather than hiding work.
- Archive terminal and disconnected-timeout external federated presence out of the current registry.
- Tombstone every correlated provider/source identity so stale alternate-provider replay cannot recreate a retired logical session.
- Exclude historical records from the live-registry total while retaining explicit historical counts.
- Expose bounded durable retirement history through the Agent Manager snapshot and a read-only Registry history dashboard surface.
- Add focused policy/count/UI regressions; advance Agent Control/root/nested plugin identity to v0.6.15 and product version to v8.8.37.

# v8.8.36 — Agent Manager notification + stable inspector closure
- Render backend Agent Control notifications with severity, message, timestamp, and supported inspection actions.
- Route only `inspect-agent` and `inspect-federation` through shared stable-ID inspector helpers; unsupported backend action types remain informational.
- Add a persistent managed/federated Inspector surface with provider/machine, lifecycle/recovery, task/boundary/lease, branch/PR, heartbeat/action, error/message, lineage, and valid managed actions.
- Preserve the selected inspector across normal refresh; missing/retired targets degrade to an explicit persistent state, including async managed-log retirement races.
- Replace fake keyboard semantics on generic agent articles with explicit Inspect buttons while keeping body-click convenience and nested-control isolation.
- Remove dynamic agent-ID inline handlers from managed/federated action controls and add focused executable UI regressions.
- Preserve v8.8.35 runtime freshness and v8.8.34 durable stop proof; advance Agent Control/root/nested plugin identity to v0.6.14 and product version to v8.8.36.

# v8.8.35 — Agent Control canonical runtime freshness
- Add a checkout-independent runtime sync guard used before startup restore, watchdog restart, and manual launch.
- Fast-forward only clean local `main` to canonical `origin/main`; dirty, detached, non-main, ahead, and diverged checkouts fail closed without reset/clean.
- Publish exact runtime repo/source SHA and Agent Control version through health and controller-process identity.
- Replace stale listeners only after positive persisted PID, exact server-path, and Node-process ownership proof; unknown listeners remain untouched.
- Keep runtime Git probing on the forced-hidden process wrapper and add behavioral Windows fixtures for freshness/fail-closed cases.
- Preserve v8.8.34 durable stop-proof semantics and advance Agent Control/root/nested plugin identity to v0.6.13 and product version to v8.8.35.

# v8.8.34 — Agent Control durable stop proof
- Route operator Stop and provider-capacity auto-termination through the same canonical provider resolver and durable remote termination proof.
- Require Heaven-backed workers to carry a durable remote job id and reach an explicit processed-terminal Bridge state; ambiguous cancellation/status outcomes fail closed.
- Persist a remote-termination-pending marker before termination so a local wrapper exit can record evidence but cannot classify final status, close the task, or release the ownership lease early.
- Finalize only after authoritative remote proof plus local wrapper exit proof, while preserving non-Heaven local stop semantics.
- Add focused stop-safety regressions and advance Agent Control/root/nested plugin identity to v0.6.12 and root product version to v8.8.34.

# v8.8.33 — Agent Control lightweight health
- Make `GET /api/status` a local-state-only health path instead of calling heavyweight `buildSnapshot()`.
- Keep startup restore and the watchdog on their existing `/api/status` probe while removing repository scans and Heaven Bridge synchronization from controller liveness.
- Reuse one Heaven Bridge assessment per full dashboard snapshot across worker and federation views.
- Preserve dispatch-time bridge trust/authorization checks; only advisory snapshot/health work is deduplicated or skipped.
- Add focused health-contract regressions and advance Agent Control runtime/root/nested plugin identity to v0.6.11 and root product version to v8.8.33.

# v8.8.32 — Agent Control retirement identity fail-closed closure
- Resolve persisted worker ownership through the canonical executionProvider/runtimeProvider/provider fallback before remote retirement.
- Block and preserve Heaven-backed retry-exhausted rows whose durable remoteJobId is missing or blank instead of treating proof as unnecessary.
- Add a real-server regression proving missing-ID/provider-fallback retirement becomes retry-blocked before any registry deletion or tombstone creation.
- Add migration coverage that preserves existing retired-source tombstones and retiredAt monotonic comparison boundaries.
- Preserve v8.8.31 processed-terminal proof, running-race re-cancel, and raw-heartbeat reactivation semantics.
- Advance Agent Control runtime/root/nested plugin identity to v0.6.10.

# v8.8.31 — Agent Control durable retirement safety
- Require explicit processed-terminal Heaven Bridge job proof before retry-exhausted live-registry deletion.
- Fail closed for queued/unclaimed, `not_running`, `unknown`, cancellation/status authority failure, and unrecognized remote job states.
- Reassert cancellation when a remote job races into `running`, and accept only `completed`, `done`, `failed`, `error`, `timeout`, or `cancelled` as terminal proof.
- Require a retired federated source to present a raw explicit live heartbeat strictly newer than `retiredAt` before tombstone reactivation.
- Add focused regressions for remote-stop authority, race handling, terminal-state whitelisting, raw-heartbeat monotonicity, and pre-normalization ordering.
- Preserve v8.8.30 card accessibility and advance Agent Control/root/nested plugin identity to v0.6.9.

# v8.8.30 — Agent Control card accessibility closure
- Preserve mouse and Enter/Space card inspection while removing whole-card button semantics from managed/federated status articles.
- Keep nested action controls independent so their clicks/keys do not double-trigger card inspection.
- Add executable interaction regressions for managed/federated activation, keyboard behavior, nested controls, and federated detail expansion.
- Integrate the PR #484 accessibility follow-up as its own visible patch and advance Agent Control/root/nested plugin identity to v0.6.8.
- Preserve v8.8.29 handoff-validator hardening and all earlier Agent Control behavior.

# v8.8.29 — Handoff visible-progress validator hardening
- Scope AGENTS visible-progress validation to the named `### Mandatory visible-progress versioning` section instead of matching README/patch terms anywhere in the document.
- Require that section to reference the root README, patch advancement in `VERSION.txt`, `CHANGELOG.md`, and same-change-set coupling.
- Make the existing adversarial fixture fail closed when the entire visible-progress rule is removed.
- Preserve current v8.8.28 Agent Control relay behavior unchanged.

# v8.8.28 — Agent Control Heaven relay execution repair
- Route Heaven Bridge job submission and result waiting through the same documented relay resolver used by health/preflight.
- Allow normal execution to use `~/HeavenBridgeRepo` when no explicit `AGENT_CONTROL_HEAVEN_RELAY_DIR` is supplied, while preserving explicit relay paths as authoritative.
- Close the confirmed exit-code-1 dispatch failure observed in both main and manager workers when the env var was absent.
- Preserve v8.8.26 retry-exhausted process/worktree cleanup and v8.8.27 agent-card inspection unchanged.
- Advance Agent Control runtime/root plugin/nested Codex plugin identity to v0.6.7 and cover fallback, explicit override, and absent-fallback fail-closed resolution.
- Record the provider resolver-parity precedent/rule/training and exact live verification handoff.

# v8.8.27 — Agent Manager card inspection
- Make managed Agent Manager cards inspectable by clicking the card body or using Enter/Space; the interaction opens the worker log without requiring the small **View log** button.
- Make federated cards inspectable: linked controller workers focus/open their managed card, while external-only sessions expose their current provider/state/heartbeat/recovery/action details.
- Exclude nested buttons/links/form controls from card activation so **View log**, **Stop**, **Deploy reviewer**, and **Copy branch** execute exactly their own action instead of double-triggering inspection.
- Add keyboard focus semantics and a dashboard regression that parses the emitted inline script and pins the interaction handlers.
- Preserve the v8.8.26 retry-exhausted retirement/tombstone semantics unchanged; this patch fixes the separate “click did nothing” operator path.
- Advance Agent Control runtime/root plugin/nested Codex plugin identity to v0.6.6.

# v8.8.26 — Agent Control exhausted-agent registry retirement
- Retire terminal no-work agents when their bounded recovery budget reaches **RETRY EXHAUSTED** instead of leaving failed/dead cards in the live registry.
- Prove controller ownership before terminating any still-live process; refuse destructive cleanup when PID ownership, worktree cleanliness, or branch divergence is uncertain.
- Release clean retry-exhausted worktrees and leases, remove retired logical agents from managed/federated live state, and preserve durable task/event/tombstone history.
- Suppress replayed terminal observations from retired federated sources so dead sessions cannot immediately resurrect themselves; a real live heartbeat clears the tombstone.
- Keep successful/done integration candidates intact; retirement is scoped to retry-exhausted terminal recovery failures.
- Advance Agent Control runtime/root plugin/nested Codex plugin identity to v0.6.5 and add retirement/anti-resurrection/state-migration regression coverage.
- Record the defect precedent and portable rule that terminal lifecycle state must include registry retirement, not only a status-label transition.

# v8.8.25 — Agent Control operator-markup + plugin identity repair
- Fix **Copy branch** generated markup by encoding branch names before interpolation into the inline operator handler and decoding them only when invoked.
- Add a dashboard regression that requires the encoded handler and rejects the former raw JSON.stringify(...) interpolation pattern.
- Synchronize Agent Control runtime, root ChatGPT plugin, and nested Codex plugin identities at v0.6.4.
- Extend the release-identity regression to include the nested `.codex-plugin/plugin.json` manifest so package drift fails tests.
- Record the escaped defect class and promote the reusable whole-output/mirrored-manifest validation rule.

# v8.8.24 — Agent Manager operator actions
- Surface backend-ranked Agent Manager recommendations in the dashboard instead of leaving `suggestedActions` invisible.
- Add explicit dashboard actions for resume/clear-stop, review workflow launch, usual-swarm continuation, and worker inspection.
- Offer **Deploy reviewer** only for completed managed agents; terminal failure/capacity/recovery states no longer expose an invalid review action.
- Make Resume explicitly clear an active emergency stop only after operator confirmation, with state-aware button text.
- Advance Agent Control runtime/private-plugin identity to v0.6.3.
- Record the escaped operator/server contract mismatch in the bug-precedent ledger, add LR-047, and promote the reusable operator-control closure rule into generic verification training.
- Add regression assertions for recommendation visibility/action routing, reviewer affordances, and emergency-stop recovery semantics.\n- Repair the P0 verification regression to follow live repository/runtime version metadata and correct stale v0.6.2 documentation after Agent Control advanced to v0.6.3.

# v8.8.23 — Agent Manager runtime reliability
- Fix START SWARM so a paused perpetual run resumes and advances immediately instead of being reported as already running.
- Reject active non-perpetual autopilot runs with HTTP 409 rather than falsely labeling them as an existing perpetual swarm.
- Reject an empty perpetual objective before changing autonomy, pause, read-only, drain, or emergency-stop state.
- Make dashboard Stop eligibility match every server-active managed state: reserved, starting, running, waiting, blocked, stale, and stopping.
- Serialize normal dashboard polling and sequence concurrent refresh/sync responses so stale snapshots cannot overwrite newer operator-visible state or falsely mark Agent Manager offline.
- Preserve the selected worker-machine target across periodic worker-pool renders instead of resetting it to Auto.
- Advance Agent Control to v0.5.11; add lifecycle, polling, selection-persistence, resume/conflict, and JavaScript-parse regressions; record LR-045 plus the matching defect precedent/generic trainer rule.

- Make Agent Manager / Agent Control the explicit P0 engineering priority in canonical continuity and constrain autonomous implementation/expansion to that control plane while the marker is active.
- Align the Agent Control runtime package and private ChatGPT plugin at v0.6.2, with stable-session heartbeat guidance and dedicated P0 regression coverage.
- Keep the P0 marker active until exact-head Agent Control checks plus heaven2 controller and heaven1 worker-bridge smoke are proven.

# v8.8.22 — Strict analyzer repair
- Repair six warnings-as-errors in Core/catalog code: preserve the installed-origin checker instance API with a narrow CA1822 justification, use direct indexing for indexable Thunderstore categories, and keep concrete collection types where the implementation is concrete.
- Repair four strict analyzer failures in tests: use `Assert.Single` for collection cardinality, propagate xUnit cancellation, and remove repeated constant-array allocations.
- Record the analyzer cascade as a bug precedent and add LR-042 so downstream missing-assembly errors are treated as cascade symptoms until the earliest compile diagnostic is closed.
- Require exact-candidate analyzer closure across both `MhwModManager.Core` and `MhwModManager.Tests` (or the full repository verifier) before integration-ready claims.

# v8.8.21 — Override/dependency hardening and visible progression
- Make root `README.md` progress reporting and a patch-version increment mandatory for every completed meaningful change set.
- Enforce version agreement across `VERSION.txt`, `Directory.Build.props`, README, changelog, and continuity metadata; keep evidence-only attestation/publication commits on the same patch unless they introduce an independent change.

- Require valid enabled overlay edges: the winner must be one endpoint, cycles remain blocking, and malformed precedence rules never enter resolution.
- Remove the planner's emergency priority fallback; every non-blocking multi-provider decision must identify a real candidate winner.
- Stop auto-selecting ambiguous same-family/same-lineage textures from priority alone; only high-confidence revision/role/resource evidence can auto-compose them.
- Treat MHW structural model/material/physics siblings as atomic bundles, blocking unrelated providers even when they modify different filenames in the same bundle.
- Revalidate mod/package/file/texture/native-loader requirements before Preview, Apply, normal modded launch, and last-known-good restore.
- Add adversarial regression coverage for malformed overlay rules, disjoint structural siblings, proven main→optional composition, and randomized ambiguous texture graphs.

# v8.8.20 — One-click Auto Populate

- Add lightweight, accessibility-aware transform/opacity transitions for page navigation, blocking-operation presentation, and shared button/sidebar interaction feedback.
- Respect Windows client-area animation preferences and avoid layout-dimension animation so virtualized mod lists retain performance.
- Add an **Auto Populate** button to the Mods toolbar that computes and immediately applies a deterministic maximal conflict-free installed setup.
- Preserve currently enabled choices first, then fill remaining compatible packages without blindly enabling direct replacements.
- Recursively include explicit mod dependencies, inferred main/base family packages, required file and texture providers, tracked native plugin-loader packages, and pinned shared-resource providers.
- Run every candidate together with its complete requirement closure through the existing DeploymentPlanner/ConflictEngine; dependencies and texture providers must themselves remain non-conflicting.
- Extend dependency validation to prospective staged sets and support requirements sidecars with `mods`/`dependencies`/`requires`, `files`, and `textures` entries while preserving the existing file-requirement format.
- Fail closed on ambiguous required providers, missing packages, unsafe/invalid requirement paths, independent texture-replacer collisions, and non-converging dependency state.
- Add Automation regressions for dependency + required-texture closure, independent texture alternatives, and missing packages, plus a UX regression that pins the Auto Populate entry point.

# v8.8.19 — Auto Modder foundation

- Keep updater progress reporting observational: a loading-screen callback failure is logged but cannot turn a healthy update into rollback or otherwise change update safety semantics.
- Add a dedicated updater progress window with live prepare/install/restart/health-verification stages, an animated working state, safe rollback/error messaging, and automatic close after successful handoff.
- Add the normalized Auto Mod Recipe v1 domain model and strict parser/semantic validator.
- Add bounded whole-value input/catalog-property references; arbitrary expressions, scripts, reflection, process launch, network access, and unrestricted filesystem access remain unavailable to recipes.
- Add explicit adapter registration, dotted-version range negotiation, and per-operation capability checks.
- Add deterministic typed patch-plan lowering and generated provenance-manifest serialization with ordinal dictionary ordering.
- Add a manager-owned build sandbox that reuses PathRules, enforces output file/byte budgets, writes through owned temporary files, and fails closed on duplicate/escaping paths.
- Publish the JSON Schema, adapter/IR contract, generated-manifest contract, threat model, and synthetic recipe fixture; mark M0 locked while catalog discovery, real adapter execution, publication, and WPF UI remain in-progress M1+ work.
- Add focused unit coverage for parsing/validation, expression resolution, adapter capability/version checks, unsafe outputs, deterministic manifests, and sandbox containment.

# v8.8.18 — Maximum windowed Mods workspace

- Make the Mods library consume nearly all available client space in windowed mode by cutting the page's outer padding from 60 horizontal pixels to 16 and tightening vertical spacing.
- Collapse the title, status, help text, and maintenance actions into one compact header row.
- Keep Filters and Bulk Actions on a single compact horizontal strip; at narrower widths the strip scrolls horizontally instead of wrapping into extra rows that steal library height.
- Collapse the pending-change footer to one line and preserve the detailed plan as a tooltip.
- Add a structural regression that locks in the compact windowed layout and prevents the earlier oversized margins/wrapping behavior from returning.

# v8.8.17 — Reliable mod discovery after update restart

- Preserve the canonical manager-home path explicitly across updater handoff and application restart so the first launch after an update reads the real Mods and State directories instead of an install-local empty library.
- Recover the manager home from the known project release layout when no manager-home environment variable is present, matching diagnostic-root behavior.
- Export the resolved manager home for child processes and restore both manager-home environment variables during updated and rollback launches.
- Add regression coverage for release-layout root recovery and serialized updater handoff identity.

# v8.8.16 — Larger mod library workspace

- Give the Mods library more vertical room by compacting the controls around it instead of shrinking mod rows.
- Place Filters and Bulk Actions side-by-side on wide layouts while preserving natural wrapping on narrower windows.
- Keep pending-change summary and actions on one row when space allows, recovering another row of height for the library.
- Tighten the Mods page vertical margins and add a structural UX regression covering the larger-library layout.

# v8.8.15 — True visual overhaul

- Replace the two-row command strip with a single calmer app bar that keeps game context and primary actions visible without dominating the window.
- Rebuild the Dashboard around a current-setup hero, explicit next actions, a compact four-metric strip, and separate Setup Details / Quick Actions areas.
- Replace the old gold-heavy flat panel treatment with a cohesive deep-navy and teal visual system across shared WPF cards, navigation, buttons, focus states, and action tiles.
- Preserve the existing deployment, updater, conflict-resolution, filesystem, and diagnostics behavior by reusing the same commands and bindings.
- Add a structural UX regression so the application cannot silently return to the old four-card + “System status” / “Start here” dashboard while still passing copy-only tests.
- Derive support-bundle, startup-trace, and structured-log release identity from the executing assembly so diagnostic evidence cannot silently report obsolete v8.3.0/v8.8.6 versions.

# v8.8.14 — Fail-closed Smart Inbox rollback

- Make published-package rollback report failure instead of swallowing cleanup errors after source archival fails.
- Stop Smart Inbox processing when both source archival and published rollback fail, preserving both failures instead of recording a clean skipped item.
- Preserve cancellation semantics while surfacing rollback residue as part of the cancellation failure.
- Add a deterministic Windows regression that makes the published file undeletable and proves the run fails closed.

# v8.8.13 — Repeatable recipe family restore

- Make repeated explicit family restoration from the same portable recipe idempotent instead of misclassifying the manager-created local family as a conflict.
- Recognize only a complete `imported:` family whose membership and roles still exactly match the recipe; preserve fail-closed behavior for mixed, manual, partial, or changed local families.
- Add a regression requiring the second identical restore to return zero changes.

# v8.8.12 — Import publication isolation

- Stage manual archive, Smart Inbox, and FOMOD work in a manager-owned sibling workspace outside the catalog-visible `ModsRoot`.
- Publish completed imports only after validation/normalization through one final same-volume directory move.
- Keep failed, canceled, or crash-residue staging structurally invisible to `CatalogService.RefreshFoldersAsync`, preventing persistent ghost mod rows from partial imports.
- Preserve the source Inbox item until publication succeeds and keep cleanup failures secondary to the original operation outcome.
- Add deterministic regressions for mixed failed/successful Smart Inbox runs, failed manual archive publication, and pending FOMOD preparation visibility.

# v8.8.11 — First-time user UX overhaul

- Replace ambiguous/developer-centric primary labels with explicit actions such as **Install Mod**, **Apply Mod Changes**, **Launch Game**, and **Launch Without Mods**.
- Reduce dashboard cognitive load by keeping the everyday actions visible and moving recovery, cleanup, updates, shared-file inspection, batch inbox processing, and diagnostics under **More tools**.
- Rename core mod states and filters in ordinary language, keep the active filter visible, and clarify empty/filter states so users know how to recover hidden content.
- Rework conflict copy around the actual choice—pick the mod that should win or identify a main mod plus add-ons—and move raw evidence behind **Technical details**.
- Rename the overlap explorer to **Shared Files** and the advanced effective-provider view to **File Decisions** while preserving exact technical evidence for expert use.
- Humanize game settings, optional/FOMOD installer choices, profiles, history/support, crash clues, recovery operations, and live progress/status messages.
- Increase shared default font/control/table sizing modestly for readability and larger click targets on common laptop displays.
- Add/update UX regression tests so the primary shell cannot silently regress to legacy labels such as `JUST PLAY`, `SMART VIEWS`, or `Overlaps`.
- Add `docs/UX-FIRST-TIME-OVERHAUL.md` as the durable audit and acceptance checklist.

# v8.8.10 — Workflow feature closure

- Add a consolidated Loadouts, rules & diagnostics workspace for effective-file inspection, portable recipe import/export, inherited profile comparison, relationship graphs, rule editing, update migration, stability history, and adapter diagnostics.
- Add guarded FOMOD parsing with choice visibility, dependency flags, cardinality validation, deterministic file planning, interactive import, and Smart Inbox hold behavior when installer choices are required.
- Restore portable collection recipes with captured path/hash identity, Nexus-aware matching, wrong-version/hash/ambiguity diagnostics, profile import, and explicit family restoration without redistributing mod payloads.
- Add profile inheritance/delta storage, compiled game-adapter contracts with conservative generic fallback, and workflow analysis for effective filesystem/provider changes.
- Make update migration transactional across live files and selected rule/family/provider/supersession metadata so failure recovery and Undo keep filesystem and metadata on the same side of the commit.

# v8.8.9 — Updater manifest compatibility and installed-client closure

- Accept legacy UTF-8 BOM updater manifests already frozen in immutable releases while emitting all newly published update manifests as BOM-free UTF-8.
- Route Windows release publication and installed-client updater acceptance through the verified Heaven self-hosted Windows runner when hosted allocation is unavailable.
- Sequence the real build-60 installed-client update/rollback gate after a successful Windows Release Gate and resolve the exact newly published immutable target instead of hard-coding obsolete build 61.
- Preserve sentinel user/unknown data and require deterministic rollback evidence before updater closure is accepted.

# v8.8.8 — Atomic launch-observation persistence

- Persist each observed launch-history row and all enabled-mod trust deltas in one SQLite transaction so partial trust/history evidence cannot escape a failed write.
- Capture one immutable pre-launch mod/build snapshot for both persisted history and trust updates; exact launch-ID replay is idempotent and conflicting replay fails closed.
- Preserve authoritative persistence once the external startup outcome is known, even if the initiating user cancellation token is canceled afterward.
- Add deterministic SQLite fault regressions for first/later trust-write failure, replay, snapshot identity, and exact failed-launch diagnosis linkage.

# v8.8.7 — Cross-session updater ownership

- Move the installation-scoped updater semaphore from the Windows `Local\\` namespace to `Global\\`, preventing separate interactive sessions from concurrently mutating the same writable installation.
- Preserve fail-closed ownership establishment and the existing updater journal/rollback state machine; a crashed owner releases kernel ownership rather than leaving a permanent updater lock.
- Add Windows regressions for separate-process contention, crashed-owner recovery, independent installations, and named-object type collisions, and exercise them through the installed-client integration gate.

# v8.8.6 - Profile containment and responsive UI integration

- Reject noncanonical persisted/upserted game-profile IDs before registry trust and enforce lexical containment of generic-game workspace/state roots.
- Add hostile traversal, separator, casing, and escaped-workspace regressions for the profile boundary.
- Integrate the reviewed responsive WPF UI/UX overhaul while preserving current updater, backend, and safety behavior.
- Preserve Agent Control 0.5.0 and authenticated Heaven Local Bridge execution from v8.8.5.
# v8.8.5 — Agent Control federation and release recovery

- Integrated Agent Control 0.5.0 with federated agent identity, heartbeat freshness, ownership-aware planning, routing-manifest support, and governed autonomy permissions.
- Preserved the heaven2 control/credential authority and heaven heavy-worker topology in control-plane policy.
- Fixed a duplicate federation import introduced by concurrent Agent Control integration before promotion.
- Advanced the shipped application/release identity from 8.8.4 to 8.8.5 while preserving the v8.8.4 product safety fixes.

# v8.8.4 — Support recovery hardening

- Reconcile `save_snapshots` retention with the SQLite index while limiting recursive deletion to verified direct children of the manager-owned snapshot root.
- Remove malformed, outside-root, missing, and reparse payload rows without following those paths; for valid over-limit snapshots, delete the payload first and retire its row only after deletion succeeds.
- Harden untrusted remote-preview egress to HTTPS-only public destinations, disable automatic redirects/proxy routing for preview fetches, and isolate Nexus API traffic behind a no-redirect client.
- Preserve runtime evidence and reusable doctrine for legacy-migration CAS hardlink aliasing, live-writer recovery takeover, and updater cross-session ownership without importing stale support routing or verification caches.

# v8.8.3 ? Archive streaming failure-cleanup hardening

- Attempt owned current-output cleanup for every exceptional archive payload-copy exit after file creation, including ordinary streamed I/O failures.
- Preserve the primary cancellation, budget, or I/O exception when best-effort cleanup itself fails; log the cleanup failure as secondary diagnostics.
- Re-check Smart Inbox cancellation before treating I/O, access, or archive-data exceptions as recoverable item failures, preventing canceled runs from continuing to later items.
- Add deterministic fault-injection regressions for ordinary I/O cleanup, cleanup-failure exception dominance, and Smart Inbox cancellation dominance.
- Keep whole-import staging/publication residue under LR-008 as a separate future boundary.

# v8.8.2 — Integrated support safety hardening

- Require crash-bisector empty-control and full-suspect preflight before deterministic narrowing can report an isolated culprit.
- Compensate ordinary duplicate-cleanup database-delete failures by reconciling durable row state and restoring the archived source only when safe; abrupt process-death recovery remains separate.
- Sanitize recent structured JSONL logs at support-bundle export, recursively redacting secret-like fields/assignments and absolute Windows paths while leaving local logs unchanged.
- Add generated support-bundle privacy canaries, profile-save rollback fault injection, and stronger adversarial handoff-continuity fixtures.
- Preserve new audits for persisted game-profile ID path containment and launch-observation persistence atomicity as regression-first follow-up boundaries.

# v8.8.1 — Updater publication verification hardening

- Verify newly published updater tags through GitHub's REST git-ref API instead of depending on immediate Git transport propagation.
- Fail closed unless the published ref name is exact, its target is a direct commit, its SHA is a valid 40-hex identifier, and it matches the expected source commit.
- Add regression coverage for empty, malformed, wrong-tag, non-commit, and malformed-SHA ref responses while preserving the existing pre-publication local checks.

# v8.8.0 — Function verification cache and call-error hardening

## Repair audit — 2026-09-27

- Fix generic-mode `nativePC` file exclusion and recapture missing CAS blobs on rescan.
- Avoid entering/flushing the watcher trace when no events or overflow are pending.
- Require unconditional using scopes at method entry; reject conditional, delayed,
  discarded, and short-lived traces, including similarly named fake logger types.
- Preserve the previous function checklist on parse/duplicate-ID failures.
- Reject missing manifested trusted snapshots and duplicate trusted ZIP entries.
- Include source/UI/script runtime inputs in integration-stage cache fingerprints;
  include common build targets, editor configuration, and NuGet configuration.
- Preserve hidden verification files in source ZIPs; validate a staged archive before
  replacing a previous ZIP.
- Add 18 executable regression cases and a PowerShell cache regression gate.
- Validate with SDK 10.0.401: complete strict solution build, 158 passing tests,
  11 passing self-test checks, and zero function-scan gaps. Windows validation pending.

## Checked-pass persistence revision

- Added `.verification/stage-status.json` with exact project/dependency/toolchain fingerprints so independently passing strict builds/tests stay checked and can print `PASS-CACHED` on unchanged reruns.
- Seeded only checks proven by the user's first Windows run **and** whose exact fingerprints remain unchanged: Core, Storage, Mhw, UnitTests, Benchmarks, and 79/79 Core unit tests.
- Function scan now writes a complete per-function `verified: true/false` checklist every run; unchanged trusted/exact-cache functions are checked immediately even if unrelated later stages fail.
- Fixed the FunctionVerifier Roslyn indexer parameter-list type mismatch and `FormatVersion` initializer bug found by the first Windows run.
- Fixed WPF `Thickness` constructor usage and missing `System.IO` in the game-profile editor.
- Updated automation/self-test/integration call sites to the new `GameProfile`-aware service constructors.
- Fixed strict CA1859 diagnostics in private game discovery helpers.
- Preserved the user's first Windows verification log in `_AGENT_CONTEXT/EVIDENCE/` for future agents.
- Fixed source-handoff manifest self-hashing: `SOURCE_HANDOFF_MANIFEST.json` is now deliberately excluded from its own hash inventory, and handoff preflight validates both function/stage checklist schemas.


- Added `MhwModManager.FunctionVerifier`, an SDK-Roslyn source scanner that fingerprints every explicit production executable body in `src` (methods, constructors, operators, local functions, explicit accessors, and expression-bodied properties/indexers).
- Added a persistent boolean per-function verification cache at `.verification/function-status.json`. Exact unchanged fingerprints stay `verified=true` and do not need semantic re-verification.
- Bootstrapped v8.7.0 trust from both full-file SHA-256 values and a read-only v8.7.0 source snapshot, so unchanged functions remain known-good even when another function in the same file changes.
- Changed/new functions are required to start with `MasterDebugLog.BeginMethod()` unless they are part of the tracing implementation itself.
- `MasterDebugLog` now propagates first-chance exception observations through the active scope chain. Scopes emit clean/error-check metadata (`PASS-CHECK`, `ERROR-CHECK`, or `PASS-WITH-ERROR-CHECK`) without swallowing exceptions.
- `Verify-Release.ps1` and `Build-Release.ps1` now scan function fingerprints before compilation and promote the cache only after every required verification stage passes. Failed builds preserve the last known-good cache.
- Added source-level verification documentation and agent handoff context.

# v8.7.0 — Universal game support

- Promotes the existing game-profile scaffolding into a real generic multi-game architecture.
- Adds best-effort installed-game discovery for Steam, Epic Games Store, and GOG plus the existing manual executable picker.
- Adds layout presets for BepInEx, Unreal Paks, Data-folder and Mods-folder games, with a safe generic game-root fallback.
- Keeps every game in an isolated library/database/rollback workspace.
- Fixes generic relative-path validation and generic source-package mapping.
- Generalizes process guarding, game-build revalidation, save snapshots and unmanaged live-file adoption.
- Keeps MHW semantic armor/family/texture intelligence behind the enhanced MHW profile instead of applying it to unknown games.
- Nexus domain is profile-scoped instead of conceptually MHW-only.

# 8.6.27 — Visual Source Fallback

- Fixed libraries showing `No visual available` when Nexus archives contain no screenshots and no API key is configured.
- Imports Vortex-style `pictureUrl` / image URL fields from local sidecar metadata.
- Adds a throttled public Nexus page `og:image` fallback for known MHW Nexus mod IDs, so basic thumbnails do not require an API key.
- Visual sync now reports local, sidecar/Vortex, public Nexus, and authenticated API visual counts separately.
- Accepts local GIF previews and rejects unsupported remote media types instead of saving them with a misleading `.jpg` extension.

## 8.6.26 — App compile cleanup

- Fixed `CS0103` in `ViewModels/Rows.cs` where the new visual gallery code referenced `File.Exists` without `System.IO`.
- Removed the remaining CA1869 test warning by caching test JSON serializer options.
- No behavior changes to deployment, family inference, conflict resolution, visuals, updates, or issue fallback.

## 8.6.25 — UX, overlap explorer, dry-run planning and background hardening

- Added smart mod-library views: **All**, **Enabled**, **Staged**, **Updates**, **Issues**, **Revalidate**, and **Superseded**. Search composes with the active view.
- Added **Preview changes**: a true planner dry run that captures/indexes newly-enabled sources, builds the same deployment plan as Apply, reports add/replace/remove/restore counts, and redirects to **Needs attention** if a blocking choice remains. It never writes `nativePC`.
- Added **Discard staged** to return all staged state to the last applied state without touching deployed files.
- Added an **Overlaps** page: an informational, MO2-style view of assets supplied by multiple enabled mods. Resolved shared textures/family overlays are shown calmly; unresolved choices remain in **Needs attention**.
- Added keyboard shortcuts: **Ctrl+F** focus Mods search, **Ctrl+Enter** Apply, **Ctrl+Z** Undo, **F5** refresh analysis.
- Periodic Nexus metadata/artwork refresh is serialized and skipped while foreground/transactional work is active. Manual sync/import/adoption share the same gate.
- Remote thumbnails now download to bounded temporary files and are atomically renamed only after a complete successful transfer.
- Clicking through visual-heavy libraries reuses persisted gallery metadata before recursively rescanning large source folders.
- See `RESEARCH-UX-ROBUSTNESS.md` for the Vortex/MO2/Fluffy UX patterns used in this pass.

## 8.6.24 — Visual library, Nexus/Vortex artwork and automatic update checks

- Mod rows now show cached thumbnails; selecting a mod expands a visual gallery of Nexus artwork, FOMOD/Vortex installer images, and screenshots found inside the source package.
- Nexus v3 `thumbnail_url` / `picture_url` / `image_url` artwork is cached under `State\Next\PreviewCache\Nexus` and refreshed automatically during metadata sync.
- FOMOD `Info.xml`/`ModuleConfig.xml` `<Image>` references are recognized as author-supplied visual metadata.
- Outfit Coverage now shows a preview thumbnail and supplying mod names for each armor/model row.
- Conflict thumbnails use the same safe image decoder. Corrupt image files fail closed instead of crashing the UI.
- Nexus metadata/artwork refreshes automatically while the app is open; update chains are checked daily and logical mods get an `Update available` badge. Updates are detected automatically but never silently installed/deployed.
- Manual **Sync metadata + visuals** forces an immediate refresh.

## 8.6.23 — Mod issue fallback / suspect tracker

- Added persistent per-mod issue suspect records for startup crashes, general game crashes, GPU/graphics crashes, and crash-bisector isolation.
- Automatic startup failures compare the failing launch against the previous successful modded launch and mark likely changed/enabled mods.
- Added one-click **Report game crash** and **Report GPU/graphics crash** actions for failures that happen after the 15-second startup observation window.
- GPU reports weight texture-heavy packages more strongly; startup/game reports weight plugin, executable, game-data, and structural content more strongly. Prior successful launches reduce suspicion while prior failures increase it.
- Suspects appear in **Needs attention** and as warning badges in the Mods list. Marks are advisory and never change files or enabled state.
- Automatic crash-bisector results are persisted as 99% **ISOLATED** marks.
- Added dismiss/clear controls for false positives and master-log `[MOD-ISSUE]` diagnostics.
- Database schema bumped to v5 with `mod_issue_suspects`.


## 8.6.22 — Shared texture resources + texture safety gate
- Treat shared body/skin textures embedded inside broader armor/outfit packages as one shared resource provider instead of a whole-mod conflict.
- Keep dedicated independent texture/recolor packs blocking unless lineage or an explicit provider rule proves they are related.
- Add pre-launch/Health validation for enabled MHW `.tex` sources: missing/unreadable sources, post-index size changes, truncated files, and invalid TEX signatures are surfaced before launch.
- Invalid/truncated TEX sources are launch blockers and are written to `MHW-DEBUG-ALL.log` under `[TEXTURE-SAFETY]`.
- This gate catches obvious malformed mod textures; it does not claim every MHW ERR12/GPU-device crash is caused by a mod.

## v8.6.22 - Texture family regression fix

- Fixed unrelated texture replacers in the same `mod_*` resource namespace being mistaken for one lineage when they only shared generic words such as `recolor`.
- Proven same-family texture providers now resolve deterministically by family priority instead of becoming a blocking self-conflict.
- Manual family-chain precedence remains authoritative because explicit overlay rules are evaluated before this fallback.
- Cleans CA1859/CA1854/xUnit2009 warnings surfaced by the v8.6.20 verifier.

## v8.6.20 - Manual family chaining
- Added a conflict-screen action to make any conflicting logical mod the family main and chain all other conflict candidates beneath it as optional/component children.
- Manual chains persist an authoritative `manual:` family ID, explicit Main/Component/Optional roles, and an ordered explicit overlay chain across the selected logical groups.
- Optional groups are ordered by current mod priority and saved as a total precedence chain, preventing later optional layers from conflicting with earlier optional layers on shared base files.
- Manual chaining preserves current staged enable/disable state, rejects precedence cycles transactionally, and never moves or merges source folders.
- Added `[FAMILY-MANUAL]` master-log events and regression coverage proving a previously blocking structural collision becomes an explicit nonblocking optional overlay after chaining.

## v8.6.19 - Family conflict invariant

- Fixed the v8.6.18 automation regression test string literals that caused CS1010/CS1003 build failures.
- Added a hard conflict-engine boundary for proven logical families: base/optional/patch/component overlaps can no longer fall through to ordinary HARD_STRUCTURAL/HARD_GAME_DATA conflicts.
- High-confidence family overlays still auto-compose with the child/optional provider winning only shared paths.
- Generic same-family subset packages (>=75% overlap of the smaller package) auto-compose even when future authors use unfamiliar names.
- Ambiguous mutually-exclusive sibling variants remain safe: they surface as one MOD_FAMILY_OPTION internal choice instead of being silently mixed or reported as unrelated mods.
- Explicit incompatibility, exact-file winner, and resource-provider rules retain higher authority.
- Added FAMILY-CONFLICT master-log events for every internal family compose/choice decision.
- Added regression tests covering base+optional, unknown-name subset components, ambiguous sibling variants, and explicit same-family incompatibility.

# Changelog


## v8.6.18 - Generic family inference
- Replaced the HPN-centric family patch with generic evidence-based family inference.
- Family evidence now layers manual/manager metadata, shared Nexus/source identity, semantic names, file overlap/subsets, content roots, resource namespaces, and MHW asset/model identity.
- Reads Vortex/Nexus-style logicalFileName/familyId hints from local sidecars when available.
- Nexus file categories no longer decide family identity; shared source lineage is stronger evidence.
- Added conservative negative evidence so similar names or shared armor slots alone do not collapse unrelated replacements.
- Logs accepted generic family pairs with score and evidence in MHW-DEBUG-ALL.log.

## v8.6.17 - HPN / Nexus family inference

- Treats a shared game-scoped Nexus mod ID as strong logical-family evidence even when every Nexus file is author-labeled `Main`.
- Persists Nexus-family hints for all current packages on the same Nexus mod page while preserving non-Nexus/manual family assignments.
- Expands HPN component-name recognition for topless/braless/nude/panties/underwear/nipple, coatless/sleeveless and similar option packages.
- Adds explicit `[FAMILY] GROUP` / `[FAMILY] SPLIT` evidence to `MHW-DEBUG-ALL.log`.
- Adds regression tests for all-Main HPN Nexus packages, different Nexus IDs, and `Free the Nipples` suffix grouping.

## v8.6.16 - WPF trace listener nullability fix

- Fixed CS8765 in `WpfMasterTraceListener.TraceEvent` by matching the .NET 10 nullable `string? format` override contract.
- Null trace format strings are normalized to `string.Empty` before invariant formatting.
- Full-process tracing and all v8.6.15 trace-placement protections remain unchanged.

## v8.6.16 - Trace placement compiler fix
- Fixed the exhaustive tracer inserting method-scope statements into object/collection initializers.
- Removed 14 illegal trace statements while preserving all valid method/process/database/filesystem/WPF tracing.
- Added `Test-CSharpTracePlacement.ps1` to Build/Test/Verify launchers.
- Added an integration regression test preventing this instrumentation corruption from returning.

## v8.6.14 - Full-process master tracing

- Adds dependency-free `MasterDebugLog` tracing in Core so every project layer can write to the same top-level `MHW-DEBUG-ALL.log`.
- Instruments ~300 block-bodied methods across Core, Storage, Filesystem, MHW, Diagnostics, Automation, and App with nested operation IDs and timings.
- Captures every first-chance exception before it is caught, plus unhandled AppDomain/UI/task failures.
- Mirrors WPF `PresentationTraceSources` (bindings, dependency properties, markup, resources, routed events, shell) into the master log.
- Tracks every external process launch/exit used by the manager, including MHW, diagnostics PowerShell, and texture conversion.
- Adds file-by-file deployment mutation records, FileSystemWatcher events/errors, SQLite transaction boundaries, ViewModel property/collection changes, assembly loads, and process exit.
- Keeps build/verifier/startup/runtime logging in the same root handoff file.
- Logging remains best-effort: master-log I/O failures are swallowed so diagnostics cannot become a product failure.

## v8.6.13 - WPF read-only binding safety

- Fixed startup UI crash caused by inline `Run.Text` bindings attempting TwoWay/OneWayToSource updates into read-only/computed ViewModel properties.
- `ComposedCount`, `RevalidationCount`, `WinningFiles`, and `ShadowedFiles` inline bindings are now explicitly `Mode=OneWay`.
- Added an integration regression guard requiring every inline `Run.Text` binding in `MainWindow.xaml` to explicitly use `Mode=OneWay`.
- Retains unified root-level `MHW-DEBUG-ALL.log` and traced startup lifecycle.

## v8.6.12 - Startup lifecycle + root-log continuity

- Keeps WPF in `OnExplicitShutdown` mode until the real main window has initialized and been shown.
- Moves initial `MainWindowViewModel.InitializeAsync()` into the traced startup pipeline instead of an `async` `Loaded` event.
- Converts dispatcher-unhandled exceptions into an explicit logged error dialog + controlled shutdown.
- Adds very-early `APP-BOOTSTRAP` tracing before the splash workflow.
- When running a locally built app under `release\MHW-Manual-Mod-Manager-v*`, automatically writes runtime diagnostics back to the project-root `MHW-DEBUG-ALL.log`.
- Adds root-level `RUN BUILT APP.bat`, which sets `MHW_MANAGER_HOME` and `MHW_MASTER_DEBUG_ROOT` so the built app uses the project-root Mods/State and the same one-file debug log.
- Cleans diagnostic/test analyzer warnings (CA1068 / xUnit2031).

## v8.6.11 - Unified master debug log

- Adds `MHW-DEBUG-ALL.log` at the top level as the single file to share for debugging.
- Build, verification, per-stage dotnet output, startup tracing, runtime Serilog events, telemetry signals, and unhandled WPF/AppDomain/task exceptions append to the master log.
- Existing detailed `BuildLogs`, `StartupLogs`, JSON reports, and rolling runtime JSONL logs are retained.
- Adds `OPEN MASTER DEBUG LOG.bat` for one-click access.
- Build release copies the master log into the published release folder so subsequent app startup/runtime entries continue in the same obvious location.
- Logging remains best-effort: a log-write failure never becomes an application/build failure.

## v8.6.10 - Build harness exit-code fix

- Fixed `Build-Release.ps1` stage execution so `Tee-Object` console output cannot contaminate the function return value.
- `Invoke-DotNetStage` now returns exactly one scalar integer exit code while still streaming output to both the console and per-stage log.
- Added an explicit scalar-exit-code contract check before stage results are evaluated.
- Keeps the v8.6.9 CA2016 fix, RID compile gate, startup diagnostics, and ReadyToRun publish diagnostics.

## v8.6.9 - Publish analyzer fix

- Fixed the win-x64 publish-only CA2016 failure in `App.xaml.cs` by forwarding the startup diagnostic cancellation token into `ManagerDatabase.InitializeAsync`.
- Added an explicit `App win-x64 compile/analyzers` gate to `Build-Release.ps1` so RID-specific compiler/analyzer failures are caught before `dotnet publish`.
- Retains v8.6.8 build/publish diagnostics, ReadyToRun restore/fallback handling, and v8.6.7 startup diagnostics.

## v8.6.8 - Build/publish diagnostics and ReadyToRun recovery

- Adds per-stage BuildLogs for restore, compile, tests, self-test, RID restore, and publish.
- Explicitly restores win-x64 assets with PublishReadyToRun=true before the ReadyToRun publish.
- If the SDK/runtime-pack ReadyToRun phase fails, retries a self-contained non-R2R publish and records PUBLISH FALLBACK.txt instead of losing the entire release build.
- Build failures now print the first diagnostics and exact log path.
- Keeps the full v8.6.7 startup diagnostic tracing.

# 8.6.6 - Startup path classification fix

- Fixed startup failure when uncaptured mod folders contain root-level documentation such as `Troubleshootings.txt`.
- Auto-category classification now accepts safe source-relative paths without requiring the deployment-only `nativePC\` / `root\` prefixes.
- Unsafe rooted/traversal-style paths are ignored during classification rather than reaching deployment path normalization.
- Added regression coverage for documentation-only folders and startup categorization before capture.

# 8.6.5 - Final App compile/analyzer cleanup

- Fixed the logical-provider tuple to preserve the `identity` element name in both conditional branches.
- Removed the redundant always-true `ConflictRow.Blocking` property and made blocker count use the blocker-row collection count directly.
- Replaced LINQ `FirstOrDefault` calls on the indexable logical-member list with direct indexed lookup to satisfy CA1826 without changing winner selection.
- Marked `NexusMetadataService.TryFetchNexusAsync` static to satisfy CA1822.
- No planner, deployment, persistence, conflict-resolution, or test semantics were weakened.

# 8.6.4 - Final compile cleanup

- Fixed `CS1009` in the metadata-sync status message by escaping the Windows path `State\Next\nexus-api-key.txt` correctly in the C# string literal.
- Marked the two Nexus lookup helpers static to satisfy `CA1822`; behavior is unchanged because they only use static HTTP helpers/data.
- Replaced a repeated constant-array assertion in `AutoCompatibilityTests` to clear `CA1861` without weakening the test.
- No planner, deployment, storage, conflict-resolution, or migration behavior changed in this patch.

# 8.6.3 - Analyzer + regression repair

- Fixed strict-analyzer regressions in Core private helpers by using the concrete array types actually passed by the intelligence engine.
- Fixed invariant timestamp serialization in filesystem journaling/blob registration (`CA1305`).
- Tightened private deployment helper collection types to match their concrete call sites (`CA1859`) without changing public APIs.
- Tightened the private Nexus family-hint input and App analysis pipeline collection types for the same strict analyzer rule.
- Corrected the independent-texture regression test: an unresolved independent replacement is a blocking `TextureOverride`, not a resolved `SharedTexture`.
- Updated the verifier to print the first compiler/analyzer/test diagnostics directly after each failed stage while still continuing all gates.

## 8.6.2 - Harness continuation + test regression fixes

- Fixed the Windows PowerShell 5.1 verifier so failing native `dotnet` stages are recorded and the harness continues instead of being terminated by stderr/ErrorRecord conversion.
- Replaced the verifier's generic `List[object]` report accumulator with a plain PowerShell object array to eliminate the `Argument types do not match` JSON/report binder failure.
- Added a report-serialization preflight stage so the harness tests its own Markdown/JSON data path before the .NET matrix starts.
- Fixed AutomationTests and SelfTest compile regressions where a helper named `File(...)` shadowed `System.IO.File`; the helper is now `ModFile(...)`.
- Updated stale Core texture tests to the current policy: unrelated exact-path texture replacers require one compact human choice, while proven shared texture families remain deterministic/non-blocking.
- Preserved warnings-as-errors and the continue-through-all-stages verification policy.

## 8.6.1 - Verifier parser/encoding fix

- Fixed Windows PowerShell 5.1 parse failure in `Verify-Release.ps1` caused by a UTF-8 em dash being decoded as a curly quote under legacy code pages.
- Active build/test PowerShell scripts are now ASCII-safe so Windows PowerShell 5.1 cannot corrupt punctuation during parsing.
- Added a PowerShell parser sweep to the full verifier; every active script is syntax-checked and recorded as its own verification stage.
- Added root-launcher syntax preflight so a broken verifier is detected before execution with a direct parser error instead of a cascade of misleading failures.
- `Test Everything.bat`, `Verify.bat`, and `Build.bat` now preserve the real exit code.

# v8.5.0 — Compatibility intelligence / hands-off resolver

- Added Nexus-aware provenance and lineage. Local sidecars/folder metadata work offline; optional live Nexus v3 enrichment can identify Main, Optional, Update, archived/old versions, upload time, and version chains.
- Nexus evidence outranks filename heuristics for automatic main → optional → update precedence and supersession.
- Logical mods now expose an internal configuration drawer while preserving one-click family enable/disable. Physical source packages remain immutable.
- Added atomic MHW asset-bundle grouping for model/material/physics/game-data conflicts so direct-alternative choices select a coherent logical mod rather than mixing unrelated structural providers file-by-file.
- Replaced pairwise conflict spam with one-of-N choice cards grouped by atomic asset bundle. Selecting a logical winner stages competing logical alternatives OFF; no live files change until Apply safely.
- Added superseded-revision tracking. Conclusively older Nexus versions and safe local texture revisions are hidden from the normal library/conflict graph but retained as archived source members for provenance/rollback. Structural v1/v2 packages are not auto-archived from names alone.
- Added unmanaged `nativePC` adoption. Manual live files are copied into an immutable tracked source package without modifying/deleting the live tree; adopted path + SHA-256 state prevents repeated adoption and re-surfaces the file if it is later changed externally.
- Added confidence/evidence to automatic resolver decisions and persisted resolver audit records. Low-confidence unrelated replacements remain human choices rather than silent priority wins.
- Added best-effort texture-choice previews from package/adjacent images, with optional raw `.tex` conversion when `MHW_TEX_CONVERTER` and `TEXCONV_EXE` are configured.
- Added game-build fingerprinting. When `MonsterHunterWorld.exe` changes, plugin/executable/game-data mods are marked for revalidation while ordinary texture-only mods are not blanket-invalidated.
- Added effective-mod state projection: Effective, Composed, Superseded, Pick one, Revalidate, or Disabled, including winning/shadowed file counts.
- Startup now counts unadopted live files and surfaces the count on the Dashboard.
- Added intelligence regression coverage for Nexus optional/update precedence, version supersession, independent texture alternatives, HPN dedicated/newer texture providers, structural atomic bundles, and superseded-source exclusion.

# v8.4.0 — Logical mod families / direct-replacement-only choices

- Collapsed recognizable main + Top/Waist/Legs/No Cape/Open Top/optional/patch/fix/update packages into one logical library row while preserving every physical source folder.
- A logical-family toggle expands to all underlying source packages at planning/apply time; no source folder is rewritten or deleted.
- Existing profiles with partially enabled family members are preserved as a PARTIAL state until the user deliberately toggles the family.
- Dedicated texture revision families such as HPN skin v1/v2/Updated collapse into one logical entry; newest-provider inference still determines the actual winning texture bytes.
- Arbitrary versioned structural mods are deliberately not collapsed merely because they share a base name.
- Alternative/Alt/Variant packages remain separate pick-one logical mods rather than being misclassified as additive components.
- Needs Attention is projected onto logical mods instead of raw source folders. Blocking N-way collisions are decomposed into compact pairwise direct-replacement choices.
- Choosing Use A / Use B stages the chosen logical mod ON and the other logical mod OFF, avoiding accidental hybrid alternatives.
- Rare direct collisions between two components inside one logical family are surfaced as a component-level pick instead of inventing an unsafe binary merge/order.
- Added logical-family regression tests for HPN multipart groups, alternatives, HPN texture revisions, unrelated HPN armors, and structural version separation.

# v8.3.1 — Smart composition / provider precedence

- Added deterministic provider ordering for intentional MHW overwrite workflows: main/base → optional component → patch/fix/update.
- Dedicated texture/skin packs now beat stale incidental texture copies embedded in armor packages while every source mod remains enabled.
- Related texture revisions use Nexus-style upload timestamps, date/version labels, explicit Updated/Fix wording, and finally file revision time before falling back to configured priority.
- HPN/UHPN/HHPN `mod_hepsy` resources receive lineage-aware texture revision handling without applying timestamp ordering to structural files.
- Explicit exact-file winners, pinned resource providers, incompatible rules, and remembered human overlays remain authoritative over all automatic inference.
- Same-label structural packages (for example multiple `Fatalis Patch` archives) no longer auto-order merely because one is smaller/newer.
- `Alternative` / `Alt` / `Variant` naming alone is intentionally not enough to auto-order structural files.
- Added Nexus archive suffix metadata detection for newly discovered local mod folders.
- Added regression coverage for HPN optional components, dedicated texture providers, v1→v2 texture updates, explicit resource pins, ambiguous alternatives, and same-label patches.
- Source mods remain immutable. The manager still performs a virtual merge into one final deployment tree; format-aware binary splicing is not attempted.

# v8.3.0 — Automatic compatibility composition

- Added research-backed automatic base/option/patch inference. High-confidence families are composed without human conflict prompts.
- Overlay chains now resolve 3+ providers (`base -> option -> hotfix`) when every provider is ordered.
- Shared/different textures remain non-blocking: all mods stay enabled while one exact-path provider is selected for the composed tree.
- Pair-overlap indexing now works even when more than two mods share a path.
- Explicit user incompatibility/overlay rules always beat inferred rules; auto edges that would create cycles are skipped.
- Blocking conflict UI is compacted by provider pair + conflict kind instead of showing one row per path.
- Group-level exact winner actions now apply to every file in the compacted conflict.
- Added `docs/AUTO-COMPOSITION.md` documenting the safety model and MHW research basis.
- Source folders remain immutable; this release performs a virtual merge rather than unsafe binary splicing.

## 8.2.0 - Modern UI
- Rebuilt the WPF visual system around a restrained MHW-inspired charcoal/gold palette.
- Added a persistent left navigation rail with clearer selected/hover states.
- Reworked the command bar so high-frequency actions are visually prioritized.
- Rebuilt Dashboard with metric cards, system-status panel, quick actions, and conflict-policy guidance.
- Reworked Mods into a denser library view with integrated search, two-line mod identity, staged-state pill, and cleaner table hierarchy.
- Refined Needs Attention, Profiles, Outfits, and Activity screens with consistent page headers, cards, toolbars, and data tables.
- Added consistent rounded inputs/buttons/cards, improved typography and spacing, table hover/selection states, and a cleaner busy overlay.
- Redesigned the startup splash to match the main shell.
- Made release artifact naming derive from VERSION.txt to prevent stale versioned output paths.
- No deployment, migration, conflict-resolution, profile, or filesystem semantics were intentionally changed by this UI pass.

# 8.1.7 Recovery Diagnostic Fix

- Fixed the only failing integration/fault-injection test after the full solution compiled cleanly.
- Recovery already failed closed and preserved the externally edited file; the top-level exception was replacing the precise inner diagnostic with a generic summary.
- `RecoverIncompleteAsync` now preserves the exact recovery reason in the user-facing exception while retaining the original exception as `InnerException`.
- Strengthened the regression test to verify both the top-level actionable reason and the preserved inner diagnostic.
- No deployment/recovery safety rule was weakened.

# 8.1.6 App Compile Fix

- Fixed the full remaining App compile surface exposed by the all-project verifier.
- Added explicit `System.IO` imports for App startup/path discovery and MainWindowViewModel.
- `App` now implements `IDisposable` and centrally disposes DispatcherWatchdog, FileChangeHintService, and the logger during shutdown.
- `MainWindowViewModel` now implements `IDisposable`; busy/search cancellation sources are cancelled and disposed when the window closes.
- MainWindow now disposes its ViewModel on `Closed`.
- Changed the hot `BuildAnalysisAsync` stage parameter to the concrete `Dictionary` type requested by CA1859.
- Fixed the last xUnit1051 integration-test call by passing `TestContext.Current.CancellationToken` into synchronous archive extraction.
- Preserves the all-project compile/analyzer sweep and automatic BuildLogs introduced in 8.1.5.

# v8.1.5 — All-errors compile sweep + Diagnostics/Integration fixes

- `Verify-Release.ps1` now performs a relaxed whole-solution dependency build followed by a strict per-project compiler/analyzer sweep. Analyzer errors in one project no longer prevent the verifier from exposing analyzer errors in downstream projects.
- Every compile sweep writes a transcript, summary, relaxed binlog, final binlog, and one binlog per project under `BuildLogs\`.
- Fixed Diagnostics Serilog JSON file sink overload usage.
- Reused a static `JsonSerializerOptions` instance in support-bundle exports and made count conversion invariant-culture safe.
- Integration tests now propagate `TestContext.Current.CancellationToken` to cancellable APIs instead of triggering xUnit1051 across the fixture suite.
- Proactively made process launching disposable-safe and invariant-culture conflict-rule timestamps in the WPF app.
- Version bumped to 8.1.5.

# v8.1.4 — Compile Fix 4

- Fixed the two remaining `ArchiveInspector` CA1822 warnings while preserving it as an injectable service.
- `Verify-Release.ps1` now automatically writes timestamped text transcripts and MSBuild `.binlog` files to `BuildLogs\`.
- Version metadata updated to 8.1.4.

# v8.1.3 Compile Fix 3

- Updated SharpCompress 0.50.x usage to `ArchiveFactory.OpenArchive`.
- Fixed .NET 10 `XxHash3` usage (`XxHash3` is not `IDisposable`).
- Reordered public `CancellationToken` parameters to satisfy CA1068 and updated callers.
- Updated Restart Manager P/Invoke to use a character buffer and check `RmEndSession` results.
- Removed CA1859 hot-path interface abstractions in the scanner where concrete types are guaranteed.
- Hoisted armor CSV newline separators to a static readonly field.
- Preserved DI-friendly instance services with narrowly documented CA1822 suppressions.


## 8.1.3 - Analyzer/compile pass 2

- Fixed locale-sensitive `DateTimeOffset.Parse` in profile loading with `CultureInfo.InvariantCulture`.
- Fixed locale-sensitive migration backup timestamp formatting with `CultureInfo.InvariantCulture`.
- Moved BenchmarkDotNet entry/types into the `MhwModManager.Benchmarks` namespace.
- Scoped CA1707 off only in xUnit test projects so descriptive underscore test names remain readable; production analyzers stay strict.
- Replaced collection-membership `Assert.True(...Any(...))` with xUnit's `Assert.Contains` predicate assertion.
- Fixed invariant-culture formatting in stress-test hash generation.


## 8.1.1 - compile/analyzer fixes
- Fixed nullable-flow warning in `RuleGraph.FindCycle` by materializing validated winner/left/right IDs before graph insertion.
- Fixed `CS1628` in armor-component parsing by avoiding capture of the `out modelId` parameter in a lambda.
- Replaced single-character `StartsWith(string)` calls with `StartsWith(char)` to satisfy CA1865.
- Kept `ConflictEngine` as an injectable instance service and documented/suppressed CA1822 for the indexed overload.
# v8.1 Hardened

This release is a production-hardening pass over the C#/.NET 10 v8 rewrite. It does not intentionally weaken conflict or recovery guarantees for speed.

## Correctness / recovery
- Reworked deployment around explicit `Prepared -> Applying -> FilesWritten -> StateCommitting -> Committed` states.
- Added whole-plan live-file preflight before first mutation and a second per-file TOCTOU check immediately before each write.
- Committed manifest, original-file ownership, enabled/priority state, and the `Committed` marker in one SQLite transaction.
- Added deterministic startup rollback for incomplete transactions and `RecoveryRequired` fail-closed behavior when a file matches neither known transaction image.
- Preserved first-takeover capture of unmanaged/manual files and ownership release after restoration.
- Hardened existing-file replacement with flushed same-directory temp files and Windows `ReplaceFileW` semantics.

## Performance / responsiveness
- Removed SQLite shared-cache usage; retained WAL with pooled connection-per-operation and short transactions.
- Added indexed conflict-rule lookups and sparse incompatibility adjacency instead of repeated raw-rule scans.
- Removed a hidden O(paths²) planner lookup by indexing decisions by normalized path.
- Restricted planner snapshot file loading to staged-enabled mods.
- Added indexed `mod_file_armor` metadata so outfit coverage avoids wildcard path scans.
- Batched/versioned the 663-row armor catalog import instead of repeating hundreds of DB operations every startup.
- Added `ObservableRangeCollection.ReplaceAll` and kept WPF DataGrid virtualization/recycling enabled.
- Moved planner/conflict CPU work, archive work, source enumeration, health hashes, and startup migration work away from the Dispatcher.

## Cache / filesystem safety
- Metadata cache hits are verified with XXH3 so same-size/same-timestamp source edits cannot silently reuse stale SHA-256 blobs.
- FileSystemWatcher is hints-only and overflow is explicitly recorded; live hashes/manifests remain authoritative.
- Archive extraction rejects traversal, rooted/device/ADS paths, reparse-point escape, excessive file counts, and excessive expanded size.
- Added Restart Manager lock-owner diagnostics for Windows sharing/permission failures.

## Diagnostics
- Added correlation IDs, structured operation telemetry, runtime/ThreadPool/GC counters, classified error reports, and a Dispatcher heartbeat watchdog.
- Added one-click support-bundle enrichment and a `Capture diagnostics` UI action.
- Added `scripts/Capture-Diagnostics.ps1` for `dotnet-stack`, `dotnet-counters`, `dotnet-trace`, and `dotnet-gcdump` collection when installed.
- Added `docs/BUG-AUDIT.md` and `docs/DIAGNOSTICS.md`.

## Tests / gates
- Added crash-phase matrix tests across the durable commit boundary.
- Added stale whole-plan preflight regression test.
- Added same-size/same-timestamp scanner regression test.
- Added archive traversal/path normalization tests.
- Added randomized deterministic planner invariants and large shared-resource incompatibility coverage.
- Added `scripts/Verify-Release.ps1` and strengthened `Build-Release.ps1`.

# v8 Next

- Replaced the normal PowerShell runtime with a typed C#/.NET 10 architecture.
- Added SQLite/WAL indexed persistence and v7 schema migration.
- Added immutable content-addressed blob store, streaming hash/copy pipeline and cached XXH3 metadata.
- Ported typed conflict semantics to an indexed one-pass provider model.
- Added overlay precedence cycle detection.
- Added atomic/journaled deployment with live precondition verification and crash rollback.
- Added first-takeover protection for unmanaged/manual files.
- Added WPF/MVVM GUI with staged changes and virtualized grids.
- Added safe archive inspection, armor coverage, diagnostics/support bundles and manager-controlled Safe Mode.
- Added unit/integration/benchmark projects and documented failure invariants.

## 8.6.0 — Automation + reliability

- Added `MhwModManager.Automation` as a separately testable convenience/orchestration layer.
- Added Smart Inbox (`Inbox\` → automatic safe import → `Inbox\Processed\`).
- Added automatic content-derived categories and dependency checks.
- Added rolling pre-launch save/mod/deployment snapshots and Last Known Good tracking.
- Added `JUST PLAY`: auto-apply staged changes, adopt safe unmanaged `nativePC` files, snapshot, health gate, launch observation, trust history, and Last Known Good recording.
- Added one-click automatic startup crash bisection for newly enabled mods; surviving probes are closed and the original setup is restored afterward.
- Added update diff logging, game-update impact reports, timeline events, safe duplicate/superseded archive cleanup, collection recipe export, effective-file provenance, asset heatmap service, outfit preset inference, and per-mod launch trust history.
- Added schema v4 tables for automation timeline, save snapshots, launch history, and mod trust.
- Added `MhwModManager.AutomationTests` and a standalone `MhwModManager.SelfTest` executable.
- Reworked `Verify-Release.ps1` into a continue-on-failure whole-application test harness. One broken project/test no longer prevents later test groups from running.
- Verification now creates per-stage logs plus final Markdown/JSON reports with failure excerpts.
- Added `Test Everything.bat` as a one-click full test entry point.

8.6.7 — Startup diagnostic trace
- Added verifier-style startup text and JSON diagnostics under StartupLogs.
- Records path discovery, service composition, database init, migration, catalog/armor import, intelligence, recovery, automation maintenance, main-window construction, and watchdog startup.
- Startup maintenance attempts each safe substage independently and aggregates failures after collecting diagnostics.
- Startup failure dialogs now show exact startup log/report paths.
- Auto-category diagnostics identify the mod/source currently being classified.

## 8.8.0 handoff-hardening revision

- Added mandatory propagating `_AGENT_CONTEXT` continuity protocol and machine-readable handoff manifest.
- Added handoff preflight and clean source-handoff packaging with per-file hashes.
- Excluded generated `bin`/`obj` C# from function verification.
- Added trusted v8.7 snapshot hash/self-consistency validation.
- Prevented explicit-interface function-ID cache collisions.
- Added explicit call-site coverage counts/gate to function reports.
- Made full first-chance exception stack logging opt-in while preserving per-scope exception observation and aggregate counts.
- Documented the re-audited architecture debt and research-backed follow-up recommendations.

## 8.8.0 verification-closure revision

- Consumed the second authoritative Windows verifier run: 24 PASS / 1 FAIL.
- Confirmed relaxed and strict whole-solution builds at 0 warnings / 0 errors.
- Confirmed Automation tests 18/18, Integration + fault injection 43/43, and full automation self-test PASS.
- Fixed the sole remaining function-verifier failure by adding entry traces to `GameProfileEditorWindow.AddField`, `GameProfileRegistry.DiscoverSteam`, `DiscoverEpic`, and `DiscoverGog`.
- Preserved exact-input known-good stage checks and added the independently verified FunctionVerifier strict-build check; dependency-invalidated checks will rerun automatically.
- Added the second Windows debug log to durable agent evidence.
