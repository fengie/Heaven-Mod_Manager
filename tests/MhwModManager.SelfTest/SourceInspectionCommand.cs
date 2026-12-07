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
        if (!(args.Length == 4 && args[1] == "list") && !(args.Length == 5 && args[1] == "read"))
        {
            Console.Error.WriteLine("Usage: --inspect-mod-source list <source> <private-report.json> | read <source> <member> <private-report.json>");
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

            object report = args[1] == "list"
                ? SourceModInspector.Inspect(source, cancellation.Token)
                : await SourceModInspector.ReadAsync(source, args[3], cancellation.Token).ConfigureAwait(false);
            await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous);
            await JsonSerializer.SerializeAsync(stream, report, ReportOptions, cancellation.Token).ConfigureAwait(false);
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
