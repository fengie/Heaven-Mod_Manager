# UE4SS shared registration composition

Refs #1146 and #1152. UE4SS supports the documented `Mods/mods.txt` registration lines, with each mod's name followed by a binary state. The built-in Keybinds entry belongs at the end of the list. The alternate enabled.txt mechanism bypasses the registry's ordering; it is not equivalent to composing a load order.

Primary evidence:
- https://github.com/UE4SS-RE/RE-UE4SS/blob/main/assets/Mods/mods.txt
- https://docs.ue4ss.com/guides/installing-a-c%2B%2B-mod.html
- https://docs.ue4ss.com/installation-guide.html

The pure Core composer takes immutable original registry bytes, an exact selected mod-directory name per approved source contribution, its original registry bytes and unique explicit load order. It recognizes a deliberately limited BOM-free UTF-8 grammar, ASCII Windows-safe names, full-line semicolon comments and LF/CRLF. A source must contain its exact named registration. Extra rows in a shipped full registry are context only if they exactly match an existing baseline identity and state. A selected name already present in the baseline, case aliases, duplicate identities/order, malformed grammar, unsupported encoding, or missing/ambiguous final Keybinds anchor all block. No output is emitted on refusal.

Independent selected registrations are inserted in their explicit order before the original Keybinds comment/row; original bytes, existing entries, their order, comments and line endings are preserved. Both enabled and disabled authored states remain explicit; no state is invented from package filenames or mere selection. Removing a contribution recomposes from the unchanged original; removing all restores exact bytes. Inputs and output are bounded. The composer does not rearrange unmanaged registrations or adopt them implicitly.

This is a source-level composition capability only. #1152 still owns explicit UE4SS package root/capture routing. A later receiving adapter must verify the installed loader version, effective controlling registry path, all configured mod directories, duplicate mod identities, actual entrypoints, enabled.txt markers (including any unmanaged marker), author prerequisites, and owner-approved target/source bindings. It must integrate through the existing transactional CAS, drift validation and Apply/Undo/recovery contract, and preserve exact selected load order. Custom layouts, existing registry row adoption, unsupported grammars and runtime activation remain open until independently verified. Never overwrite mods.txt wholesale from an archive or treat a synthetic composer test as actual installed support.
