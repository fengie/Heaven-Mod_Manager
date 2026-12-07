using MhwModManager.Core;
using MhwModManager.Filesystem;

namespace MhwModManager.SelfTest;

/// <summary>Explicit owner-local preview only. Never write an actual Engine.ini.</summary>
internal static class UnrealIniPreviewCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 4 || args.Length > UnrealIniComposer.MaxContributions + 4 ||
            args[1] is not ("standard" or "wuchang-blueprint"))
        {
            Console.Error.WriteLine("Usage: --compose-unreal-ini <standard|wuchang-blueprint> <baseline.ini> <new private *.preview.ini> [ordered mod INI files...]");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            var output = Path.GetFullPath(args[3]);
            if (!output.EndsWith(".preview.ini", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Output must be a new private .preview.ini file.");
            RefuseRedirectedPath(Path.GetDirectoryName(output)!, cancellation.Token);
            var baseline = await ReadAsync(args[2], cancellation.Token).ConfigureAwait(false);
            var contributions = new List<UnrealIniContribution>();
            long total = baseline.LongLength;
            for (var index = 4; index < args.Length; index++)
            {
                var bytes = await ReadAsync(args[index], cancellation.Token).ConfigureAwait(false);
                total += bytes.LongLength;
                if (total > UnrealIniComposer.MaxTotalBytes)
                    throw new InvalidDataException("INI input budget exceeded.");
                contributions.Add(new(index.ToString(System.Globalization.CultureInfo.InvariantCulture), index, bytes));
            }

            var profile = args[1] == "wuchang-blueprint"
                ? UnrealIniProfile.WuchangBlueprintLoader : UnrealIniProfile.Standard;
            var result = UnrealIniComposer.Compose(baseline, contributions, profile);
            if (result.Bytes is null)
            {
                foreach (var blocker in result.Blockers)
                    Console.Error.WriteLine("INI PREVIEW BLOCKED: " + blocker.Code);
                return 2;
            }

            // CreateNew prevents replacing either an original or another preview.
            // No source, game directory, or active configuration is mutated.
            await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous);
            await stream.WriteAsync(result.Bytes, cancellation.Token).ConfigureAwait(false);
            Console.WriteLine("INI PREVIEW: composed private output; no deployment performed.");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OperationCanceledException)
        {
            Console.Error.WriteLine("INI PREVIEW FAILED: " + ex.GetType().Name);
            return 2;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        var full = Path.GetFullPath(path);
        RefuseRedirectedPath(Path.GetDirectoryName(full)!, ct);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Redirected source file.");
        await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > UnrealIniComposer.MaxDocumentBytes)
            throw new InvalidDataException("INI source exceeds inspection budget.");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (stream.Length != length)
            throw new IOException("INI source changed during inspection.");
        return bytes;
    }

    private static void RefuseRedirectedPath(string directory, CancellationToken ct)
    {
        for (string? current = Path.GetFullPath(directory); current is not null;
            current = Path.GetDirectoryName(current))
        {
            ct.ThrowIfCancellationRequested();
            SafeRecursiveTraversal.EnsureRootIsNotReparse(current);
        }
    }
}
