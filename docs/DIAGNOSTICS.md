# Diagnostics and Hang Investigation

## Normal observability

Every substantial operation is wrapped by `DiagnosticTelemetry` and gets a correlation ID. Normal logs are structured JSONL and rotate by size/day. The SQLite `diagnostics` and `error_reports` tables contain operation timings, runtime counters, exception category/type, and native codes where available.

Set this before launch for more verbose diagnostic logging:

```powershell
$env:MHWMM_DIAGNOSTIC='1'
```

The WPF Dispatcher watchdog posts one lightweight heartbeat at a time. A delay above the threshold records `dispatcher.stall` with active operations and ThreadPool/runtime context; it does not restart or kill the process.

## Capture evidence during a freeze

Run:

```powershell
.\scripts\diagnostics\Capture-Diagnostics.ps1
```

or pass the process ID:

```powershell
.\scripts\diagnostics\Capture-Diagnostics.ps1 -ProcessId 12345 -DurationSeconds 20
```

The script uses whatever current .NET diagnostic tools are installed:

- `dotnet-stack`: managed stack snapshot
- `dotnet-counters`: short runtime counter capture
- `dotnet-trace`: EventPipe trace
- `dotnet-gcdump`: managed heap graph

It intentionally does **not** collect a full process dump by default because memory dumps can contain private data and mod metadata. If a full dump is required, collect it deliberately and review it before sharing.

Useful tools to install globally when needed:

```powershell
dotnet tool install --global dotnet-counters
dotnet tool install --global dotnet-trace
dotnet tool install --global dotnet-stack
dotnet tool install --global dotnet-gcdump
```

## What to look for

- Dispatcher delay + low CPU: blocking wait, deadlock, synchronous I/O, SQLite lock.
- Dispatcher delay + high CPU: expensive planner/layout/binding work on UI thread.
- ThreadPool queue growth/workers rising: starvation or unbounded fan-out.
- GC/heap continuously rising after repeated workflows: retained view models/events/caches/streams.
- SQLite BUSY/LOCKED: long transactions, connection misuse, checkpoint starvation, or writer contention.
- high hashing counts with high cache hit expectation: invalidation/cache bug.

## Support bundle

The in-app support bundle exports bounded troubleshooting metadata: environment/schema/migration status, recent structured diagnostics/errors, operations, manifest metadata, conflict/profile information, DB integrity status, and recent logs. Recent JSONL logs are sanitized at export for secret-like fields/assignments and absolute Windows paths while the full-fidelity local logs remain unchanged. The bundle never automatically includes mod assets or CAS blobs. Other entries can still describe installed mods, profiles, conflict rules, managed paths, hashes, and operation state, so review the archive before sharing it.

## Owner-local staged planner replay

The existing real-library verifier in [installed WPF acceptance](testing/INSTALLED-WPF-ACCEPTANCE.md)
can now distinguish persisted catalog activation from the exact unsaved stage being investigated.
On the owning host, supply the existing private `MHW_REAL_LIBRARY_STATE` and, when available,
set `MHW_REAL_LIBRARY_STAGES` to a private local directory with one JSON file per registered
game ID. Example **synthetic** record, `wuchang-fallen-feathers.json`:

```json
{"gameId":"wuchang-fallen-feathers","entries":[{"modId":"fixture-mod","enabled":true,"priority":12}]}
```

Use actual captured internal package IDs, enabled flags and priorities, not display names or
guessed choices. The file describes the observed stage, not the independent expected outcome.
An empty entries array retains persisted activation; entries omitted from the stage retain their
catalog state. Missing files, wrong game IDs, missing fields, duplicate JSON properties,
unknown or duplicate catalog identities and oversized input are rejected. Keep this data on the
owning host; do not commit stage files or private answer keys.

Run the same opt-in `RealLibraryPlannerTests` command. The verifier copies the SQLite database
read-only, then uses the ordinary staged planner repository on the disposable copy. It retains
the full catalog for collection and family comparisons. Aggregate receipts distinguish input
selection mode, enabled packages without indexed files, indexed enabled targets, targets without
decisions, blocking decision counts and machine reason codes. They do not print package IDs,
paths, payload hashes or free-form explanations. Inspect the original local diagnostics for the
precise affected records.

This is a replay receiver, not an automatic capture of the running application's unsaved state.
An actual installed Preview/Apply source-capture or configuration-composition failure may occur
outside the indexed snapshot planner; the receipt does not prove those operations or actual
game deployment. Keep #1144 and #1121 open until the normal installed workflows, original corpus
and independent answer keys are exercised. Do not publish private source material.

