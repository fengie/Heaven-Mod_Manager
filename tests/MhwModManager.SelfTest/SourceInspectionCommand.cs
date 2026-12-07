using System.Globalization;
using System.Text.Json;
using MhwModManager.Filesystem;

namespace MhwModManager.SelfTest;

/// <summary>Explicit owner-local diagnostics mode; never runs as a default self-test.</summary>
internal static class SourceInspectionCommand
{
    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static async Task<int> RunAsync(string[] args)
    {
        var command = args.Length >= 2 ? args[1] : "";
        if (!((command == "list" && args.Length == 4) ||
              (command == "census" && args.Length == 4) ||
              (command == "read" && args.Length == 5) ||
              (command == "read-range" && args.Length == 7) ||
              (command == "list-nested" && args.Length >= 5) ||
              (command == "read-nested-range" && args.Length >= 8)))
        {
            Console.Error.WriteLine("Usage: --inspect-mod-source list|census|read|read-range|list-nested|read-nested-range <source> [archive members...] [member] [offset count] <private-report.json>");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2]));
            var output = Path.GetFullPath(args[^1]);
            if (output.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                (Directory.Exists(source) && output.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The private report must be outside the original mod source.");

            // The report destination must already exist and may not traverse a
            // junction back into source data. Never overwrite a prior report.
            for (string? parent = Path.GetDirectoryName(output); parent is not null; parent = Path.GetDirectoryName(parent))
                SafeRecursiveTraversal.EnsureRootIsNotReparse(parent);

            var token = cancellation.Token;
            object report;
            if (command == "list")
                report = SourceModInspector.Inspect(source, token);
            else if (command == "census")
                report = await SourceModInspector.CensusAsync(source, token).ConfigureAwait(false);
            else if (command == "read")
                report = await SourceModInspector.ReadAsync(source, args[3], token).ConfigureAwait(false);
            else if (command == "list-nested")
                report = await SourceModInspector.InspectNestedAsync(source, args[3..^1], token).ConfigureAwait(false);
            else
            {
                if (!long.TryParse(args[^3], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ||
                    !int.TryParse(args[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    throw new InvalidDataException("Invalid source byte-range arguments.");
                report = command == "read-range"
                    ? await SourceModInspector.ReadRangeAsync(source, args[3], offset, count, token).ConfigureAwait(false)
                    : await SourceModInspector.ReadNestedRangeAsync(source, args[3..^4],
                        args[^4], offset, count, token).ConfigureAwait(false);
            }
            await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous);
            await JsonSerializer.SerializeAsync(stream, report, ReportOptions, cancellation.Token).ConfigureAwait(false);
            if (report is SourceCorpusInventory { InventoryComplete: false })
            {
                Console.WriteLine("SOURCE CENSUS: partial inventory; review explicit scope statuses in the private report.");
                return 3;
            }
            Console.WriteLine("SOURCE INSPECTION: completed private report.");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or OperationCanceledException)
        {
            // No raw mod names, paths or contents in shared console/job logs.
            Console.Error.WriteLine("SOURCE INSPECTION FAILED: " + ex.GetType().Name);
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}
