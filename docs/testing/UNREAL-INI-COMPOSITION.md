# Original Unreal INI composition (private preview)

Refs #1146. Unreal configuration files cannot safely be treated as opaque
whole-file overrides when more than one mod contributes settings.

The bounded Core composer accepts immutable baseline bytes and explicitly
ordered original contributions. It preserves unrelated baseline text, comments,
line endings, encoding (strict UTF-8 and BOM-marked UTF-16), and byte identity
when no edit is necessary. Equal scalar assignments coalesce; incompatible
scalar values, case-colliding identities, ambiguous repeated bare keys and
unsupported syntax return blockers with no composed bytes. Explicit UE array
operators remain ordered, not reduced to one dictionary value. Competing
reset/remove/assignment operations on an array are held for review.

The optional WUCHANG Blueprint Loader profile treats only the documented
section and exact Mods key as a repeated additive registration list. Preserve
unmanaged baseline entries and coalesce exact duplicate names; reject ambiguous
case collisions and unsupported registration values. Do not register an
arbitrary PAK merely because a file exists. Loader presence, game version,
author-declared requirements and actual activation remain separate checks.

From an exact checkout, the existing SelfTest tool has an explicitly selected,
owner-local, read-only preview mode. Use original extracted source INI files
and a private, new output file; pass contributions in their intended order:

~~~powershell
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --compose-unreal-ini wuchang-blueprint "<original baseline Engine.ini>" "<private folder>\Engine.preview.ini" "<first mod Engine.ini>" "<second mod Engine.ini>"
~~~

Use standard instead of wuchang-blueprint for the generic supported subset.
The preview output cannot overwrite any file and must end in .preview.ini.
A failed command returns a nonzero status; do not consume a partial output.
No active Engine.ini, loader or game file is changed. Keep the baseline and
source bytes private; never upload the composed file or user settings to a
public CI artifact. The existing original-source inspection capability can
supply selected original archive-member bytes.

Recompute from the immutable original baseline whenever selection changes;
removing one contribution removes its effect without removing an unrelated
baseline entry or an identical contribution from another mod. Recomposition
from the current deployed file is not safe and is not this contract.

Primary format evidence:
- https://dev.epicgames.com/documentation/en-us/unreal-engine/configuration-files-in-unreal-engine
- https://www.nexusmods.com/wuchangfallenfeathers/mods/167?tab=description

Remaining product integration: resolve the actual owner-approved external
config root with store/version evidence; associate original fragments and
registrations with verified source packages; use the existing durable CAS,
planner, journal, baseline/drift detection, explicit Apply and rollback
contract for any live config writes. No generic filesystem access or
automatic activation permission is introduced by this pure composer.

## Explicit target transaction contract

The managed INI transaction service prepares composed CAS bytes, exact before-image/absence conditions, and a normal journal change alongside the ordinary asset plan. It binds only an explicitly approved absolute local Engine.ini path to the registered Unreal game identity. Its virtual key does not expose or grant arbitrary external paths. The executor rejects unbound or uncomposed configuration writes, retains the existing Apply/Undo/recovery journal, serializes the physical configuration directory alongside the game root and never prunes the external configuration directory. The ordinary planner refuses these keys unless the shared composition service is used. Initial baseline and selected inputs are verified before plan construction; subsequent changes recompose from the immutable baseline. The tests exercise both existing and absent baselines, independent disable, Undo, stale live edits and crash recovery in disposable profiles.

The scanner now accepts an explicit `ManagedIniSourceBindings` capability for a registered profile, exact mod/component identity, original source directory and relative Engine.ini member. It indexes that member under the approved virtual target using an authoritative CAS capture instead of a Paks copy, preserving ordinary assets and config-only packages. Missing, moved, differently spelled or wrong-profile bindings refuse capture without replacing the existing index. An approved target cannot be inside its original source directory. No archive name or manifest grants this capability.

This is an explicit capability for a future approved profile/adapter caller. It is not automatically enabled in the application, does not discover or grant a real external target, and does not claim normal UI approval, persistent binding registration or installed WUCHANG activation. The caller must preserve profile binding, source identities, composition decisions and all existing dependency/process gates. Whole-file provider metadata still represents a deterministic anchor, not complete multi-contributor UI attribution.
