# Inspect original mod sources (owner-local diagnostics)

Refs #1146, #1139, #1121 and #1144. This is a source-first read-only tool. It intentionally does not look at Manager State, SQLite, imported mod descriptions, selected options, a calculated deployment plan or CAS. It also does not implement new deployment semantics.

From an exact verified Manager checkout on the owning Windows host, with the existing pinned .NET SDK/dependencies, run the existing SelfTest tool in the explicit inspection mode. Choose only the authorized original mod source roots or downloaded archives, and an existing private report directory **outside** them. Do not run this command against private files in public CI, upload the reports to GitHub, or pass the raw contents to external services.

~~~powershell
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source list "<original-mod-folder-or-archive>" "<private-directory>\inventory.json"
dotnet run --project tests/MhwModManager.SelfTest --no-restore -- --inspect-mod-source read "<original-mod-folder-or-archive>" "<exact-relative-member>" "<private-directory>\member.json"
~~~

The report path must not already exist. The mode does not create Manager databases, run normal self-tests, execute scripts/DLLs, or deploy anything. A failed command is nonzero; do not consume a partial report as evidence.

- List recursively inventories actual directories/files with normalized relative paths and sizes, including nested ~mods, nativePC, UE4SS, CNS sidecars and archive members. A ZIP/RAR/7z is read with the existing bounded SharpCompress inspector. A nested archive is listed as a member, not automatically opened.
- Read selects a named original file or exact archive member and returns its byte length, actual bytes as base64, completeness and SHA-256 only when the whole selected file is read. Loose files return at most a 1 MiB prefix. Archive members above 1 MiB are rejected rather than truncating or pretending complete; solid extraction has a 64 MiB decoded-byte cap and existing whole-manifest path/entry/declared expansion checks. Unsupported or over-budget archives must remain explicit unknowns.
- This mode rejects drive roots, traversal/reserved paths, reparse points and suspicious archive manifests, preserves the source and extracts a selected archive member only into a newly owned scratch directory before cleanup. It does not provide a remote arbitrary-file-read capability. A future authenticated H1 query must enforce preapproved source root IDs, read-only capability admission, request/response limits and private evidence retention, rather than accepting arbitrary absolute paths.
- The JSON contains private relative names and raw mod bytes. For local analysis, decode the bytes using the actual format, inspect Engine.ini and author README/manifests, UE4SS scripts/registration and CNS metadata; never execute untrusted code. Compare these independent facts to the incumbent Manager output. For large packed/encrypted binaries or nested archives, extend bounded format-specific parsers instead of inferring compatibility from names.

Acceptance still requires the owner-local invocation against the actual three-game corpus, approved private query integration and real installed import/preview/apply/undo. Source tests alone do not prove any of these. Existing #1139 remains the separate Manager-state comparison and answer-key path.
