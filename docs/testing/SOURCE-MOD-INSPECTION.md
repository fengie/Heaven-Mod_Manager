# Inspect original mod sources (owner-local diagnostics)

Refs #1146, #1139, #1121 and #1144. This is a source-first read-only tool. It intentionally does not look at Manager State, SQLite, imported mod descriptions, selected options, a calculated deployment plan or CAS. It also does not implement new deployment semantics.

From an exact verified Manager checkout on the owning Windows host, with the existing pinned .NET SDK/dependencies, run the existing SelfTest tool in the explicit inspection mode. Choose only the authorized original mod source roots or downloaded archives, and an existing private report directory **outside** them. Do not run this command against private files in public CI, upload the reports to GitHub, or pass the raw contents to external services.

~~~powershell
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source list "<original-mod-folder-or-archive>" "<private-directory>\inventory.json"
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source read "<original-mod-folder-or-archive>" "<exact-relative-member>" "<private-directory>\member.json"
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source read-range "<source>" "<member>" 1048576 64 "<private-directory>\tail.json"
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source list-nested "<source>" "inside.zip" "deeper.7z" "<private-directory>\nested.json"
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source read-nested-range "<source>" "inside.zip" "deeper.7z" "payload.utoc" 0 256 "<private-directory>\header.json"
~~~

The report path must not already exist. The mode does not create Manager databases, run normal self-tests, execute scripts/DLLs, or deploy anything. A failed command is nonzero; do not consume a partial report as evidence.

- List recursively inventories actual directories/files with normalized relative paths and sizes, including nested ~mods, nativePC, UE4SS, CNS sidecars and archive members. A ZIP/RAR/7z is read with the existing bounded SharpCompress inspector. Nested archives are explicitly addressed by their exact member chain (up to four archives), preserving the chain in the result rather than flattening identities.
- Read selects a named original file or exact archive member and returns its byte length, actual bytes as base64, completeness and SHA-256 only when the whole selected file is read. Reads return at most 1 MiB at a requested offset (default zero). Selected archive members may be larger than that response limit: extraction uses one cumulative 64 MiB decoded-byte budget across the complete chain, including solid decoding, and the existing whole-manifest path/entry/declared expansion checks. Partial reads contain their offset and do not assert a complete-file SHA-256. Separate requests are separate observations; they are not a certified immutable multi-request snapshot. Unsupported or over-budget archives remain explicit unknowns.
- This mode rejects drive roots, traversal/reserved paths, reparse points and suspicious archive manifests, preserves the source and extracts a selected archive member only into a newly owned scratch directory before cleanup. It does not provide a remote arbitrary-file-read capability. A future authenticated H1 query must enforce preapproved source root IDs, read-only capability admission, request/response limits and private evidence retention, rather than accepting arbitrary absolute paths.
- The JSON contains private relative names and raw mod bytes. For local analysis, decode the bytes using the actual format, inspect Engine.ini and author README/manifests, UE4SS scripts/registration and CNS metadata; never execute untrusted code. Compare these independent facts to the incumbent Manager output. For large packed/encrypted binaries or nested archives, extend bounded format-specific parsers instead of inferring compatibility from names.

Acceptance still requires the owner-local invocation against the actual three-game corpus, approved private query integration and real installed import/preview/apply/undo. Source tests alone do not prove any of these. Existing #1139 remains the separate Manager-state comparison and answer-key path.
