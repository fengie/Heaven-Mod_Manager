# Stellar Blade library playtest (#1121)

Use this procedure alongside unit, performance and packaged UI tests. A clean planner result alone cannot prove the player chose an outfit.

## What the automated checks establish

The #946 audit found that the old helper tests could pass with two outfits collapsed into one row. One fixture even expected the combined title. The recycling test supplied ready-made rows and the inventory test called the scanner directly. Neither established what a user could select after discovery. Counts of profiles, controls and passing tests cannot establish that result.

Run the ordinary integration project, which the release verifier already runs. For a focused pass use:

```powershell
dotnet test --project tests/MhwModManager.IntegrationTests -c Release --filter-class MhwModManager.IntegrationTests.LibraryDiscoveryJourneyTests --minimum-expected-tests 5 --show-test-results all
```

The five cases exercise the production catalog, view model and the stage and effect columns taken from the product XAML in a disposable WPF session. They start with real directories and inert test files. They cover the following outcomes.

| Scenario | Independent expectation |
| --- | --- |
| Stellar Blade, external file already present | A two-record source exposes two distinct named checkboxes. The external record appears under Enabled with an On disk badge and the total agrees. |
| Stellar Blade, external file arrives during staging | Filtering and repeated searches preserve exactly the chosen record. Returning to Manager discovers the extra record. Removing it clears the result and total. Discard leaves the source and game unchanged. |
| Sifu and WUCHANG | Each registered mount sees an external PAK arrive, disappear and return. A same-name file outside the mount stays untouched. |
| Monster Hunter World | A nativePC override follows the same sequence without creating a managed package or granting write access. |

For exploration vary the search order and framework filter with a fresh integer in `MHW_PLAYTEST_SEED`. Record the seed with a failure, rerun it, then promote the shortest failing order to a fixed case. The default seed is 946. Keep the mandatory transitions even when varying the order. A seed changes only these visits. It does not simulate arbitrary mouse or keyboard input.

## How to look for the next gap

1. Start with the user's files or a sanitized reduction. Write down the expected names, independently selectable choices, shared files, unavailable items and untouched neighbors before querying Manager. A list derived from Manager cannot reveal items it omitted.
2. For each changed workflow, vary the starting state and the origin of change. Try an existing manual install, an outside change while staged, and the inverse operation. Include a missing or ambiguous input. Cross the boundary that changed, including focus, refresh or reopen. Keep one unrelated selection and one unrelated file as controls.
3. Compare the same identity across the visible list, filter, details, action availability, totals, saved choices and destination. Count source files, records, selectable mods, installed external groups and held references separately. Investigate both missing and extra rows. A valid result at one layer cannot substitute for another.
4. Demonstrate the witness fails on the faulty behavior. Keep the smallest reproducible case in the existing suite. Record the revision, fixture origin, expected and actual outcomes, uncovered transitions and any skips on the owning issue. Distinguish a missing check from a check that failed.
5. For delivery, repeat the risky transition in the packaged application. This fixture invokes the return handler and uses a checkbox binding. It cannot establish window activation wiring, full-window layout, actual game loading, or compatibility with every archive. Keep Apply, Undo and restart checks on disposable destinations with separate byte comparisons. Do not mark those outcomes passed from the five cases.

## Establish the expected result before opening Manager

- Work in an isolated profile with a disposable game destination. Use copies, no linked folders, no payload execution. Keep personal names, paths, game assets, saved profiles and raw evidence off GitHub.
- Count CNS definition files, strict records, distinct IDs, tolerant-only entries and unreadable definitions separately. Match each asset set to its definition where possible. A searchable reference is not a separately deployable package. Check what is actually in the destination independently.
- Include ordinary replacements, optional variants and incomplete sets. A container extension alone cannot establish which skin a package replaces. Shared exports require inspection and do not prove two options are mutually exclusive.
- Use the registered game's Installed root and real intake callbacks. A scratch folder can skip managed shelf inspection. Snapshot destination members, enabled IDs, pending choices, deployment manifest and source hashes.

## Play the workflow

1. Discover one option before its siblings, then repeat with a full collection. Start with an empty catalog and open again after refresh. No implicit choice, deployment or replay. Include an already enabled control in additional mixed-library runs.
2. Vary the order of framework filtering, child search, clearing filters, scrolling and row selection. Check a short viewport, keyboard navigation and recycling. Verify the matching option is visible, named and independently selectable. Compare totals for references, managed rows, source packages and actionable selections.
3. Stage and discard an option. Stage another, preview without writes, then Apply only to the disposable destination. Compare the actual files, history and effective state with the independent expectation. Save a profile, Undo, stage the profile and discard. Restart and check disk again.
4. Try Auto Select separately. Compare proposed IDs to explicit choices and check counts in the footer and confirmation. Discard surprises. Rebuild the index, inspect review results and compare retained source hashes. Never use a real game launch as a fixture check.
5. Record the first unexpected screen and the underlying file outcome separately. Turn each reproducible failure into a regression at the boundary that failed. Repeat with an official installed build before claiming delivery.

## Auto Select acceptance

The selector test passes explicit exclusions directly. Verify the button independently. In the disposable collection, compare the staged IDs against the initial per-package enabled flags and priorities.

| Starting selection | Expected optional IDs after Auto Select |
| --- | --- |
| None | None, including when only the first option has arrived |
| One explicitly chosen | Only that ID |
| One explicitly turned off | That ID stays off |
| One enabled and a different sibling staged on | Preserve both choices or explain the conflict before changing either |

Keep unrelated eligible packages selectable. Compare the exact changed ID count with the footer, preview, Apply confirmation and Discard confirmation. A swap changes two packages even when the enabled total is unchanged. Priority-only edits count once per changed package. Cancel or discard and verify the original manifest and priorities. Reopen to check that discovery does not replay the proposed choices.

## H2 development run, 2026-12-13

The live catalog had 164 raw rows, 156 uncategorized and two tagged CNS. The independent source inventory had 164 definition files, 605 strict records with 382 distinct IDs, 25 additional tolerant-only references and one unreadable definition. No CNS definition files were found in the checked live Paks tree. This does not establish whether another runtime location supplies them.

Two private inputs matched byte-for-byte across 248 files (164 definitions and 28 container trios, including 25 add-ons). The ordinary development window on the parent source automatically deployed one option, three files, on first open. The new discovery guard withheld named add-ons, including during partial discovery. Both fresh start and restart showed zero enabled, zero pending and no deployed files. The single-option and 25-option inert regressions previously activated 1 and 25 respectively. Both now require an explicit selection.

Manual checks covered search, framework filters, individual controls, preview, Apply, History, Shared Files, Coverage, Needs attention, profile save/restore, Undo, discard, settings cancellation, Auto Select, restart and index rebuild. One chosen option added three files. Undo returned to zero. Restoring the profile staged one choice without applying. Rebuild reported 26 indexed and one unavailable with one review row on the intentionally partial input. No games were launched.

### Open observations on this development build

- 411 displayed items comprised three managed rows and 408 references. CNS filtering showed 410 items and two rebuildable rows. Label units explicitly.
- All retained the search and framework constraints. Clear filters restored the collection. An option search found its family but left the matching control below the fold. The selected group showed zero managed rows selected and an uncategorized label.
- Explicit Auto Select proposed 25 of 27 packages and reported 24 sharing exports. Footer and discard counted one pending change because StagedCount counts rows. The set was discarded. Check package-level consent before treating this as safe.
- This run does not prove installed release behavior, all replacement mappings, online flows or in-game appearance. The discovery guard uses explicit optional/add-on naming and does not identify every possible variant.
