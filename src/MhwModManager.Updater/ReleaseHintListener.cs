using System.Globalization;
using System.Text.Json;
using MhwModManager.Core;

namespace MhwModManager.Updater;

// This public topic is untrusted. It can wake the existing verifier, never select
// a repository, provide a download URL, change activation policy or start a helper.
public sealed class ReleaseHintListener
{
    private const string Topic = "heaven-mod-manager-release-v1";
    private static readonly Uri Endpoint = new($"https://ntfy.sh/{Topic}/json?since=1h");
    private static readonly HttpClient Relay = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxResponseHeadersLength = 16
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private readonly HttpClient http;
    private readonly long installed;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Queue<string> recentIds = new();
    private long? lastWake;

    public ReleaseHintListener(long installedBuild) : this(installedBuild, Relay, Task.Delay)
    {
        using var trace = MasterDebugLog.BeginMethod();
    }

    internal ReleaseHintListener(long installedBuild, HttpClient client, Func<TimeSpan, CancellationToken, Task> retry)
    {
        using var trace = MasterDebugLog.BeginMethod();
        installed = installedBuild;
        http = client;
        delay = retry;
    }

    public async Task WaitAsync(TimeSpan fallback, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(fallback);
        var token = deadline.Token;
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var started = Environment.TickCount64;
                try
                {
                    using var response = await http.GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead, token)
                        .ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    if (await ReadHintAsync(stream, token).ConfigureAwait(false))
                    {
                        // Coalesce bursts instead of losing a real release that
                        // follows an untrusted hint during the cooldown.
                        if (lastWake is long previous)
                        {
                            var remaining = 600_000 - (Environment.TickCount64 - previous);
                            if (remaining > 0)
                                await delay(TimeSpan.FromMilliseconds(remaining), token).ConfigureAwait(false);
                        }
                        lastWake = Environment.TickCount64;
                        return;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                }

                // EOF, proxies and offline machines reconnect without polling GitHub.
                if (Environment.TickCount64 - started > 300_000) failures = 0;
                var seconds = Math.Min(900, 10 << failures) + Random.Shared.Next(10);
                failures = Math.Min(7, failures + 1);
                await delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Daily fallback, even if the relay never connects or goes silent.
        }
        ct.ThrowIfCancellationRequested();
    }

    private async Task<bool> ReadHintAsync(Stream stream, CancellationToken ct)
    {
        using var trace = MasterDebugLog.BeginMethod();
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var bytes = new byte[8192];
        var used = 0;
        while (used < bytes.Length)
        {
            idle.CancelAfter(TimeSpan.FromMinutes(2));
            var count = await stream.ReadAsync(bytes.AsMemory(used), idle.Token).ConfigureAwait(false);
            if (count == 0) return false;
            used += count;
            var start = 0;
            while (Array.IndexOf(bytes, (byte)'\n', start, used - start) is var end && end >= 0)
            {
                try
                {
                    if (end > start && Accept(bytes.AsMemory(start, end - start))) return true;
                }
                catch (JsonException)
                {
                    // A malformed cached event must not block later notifications.
                }
                start = end + 1;
            }
            if (start == 0) continue;
            used -= start;
            Buffer.BlockCopy(bytes, start, bytes, 0, used);
        }
        return false;
    }

    internal bool Accept(ReadOnlyMemory<byte> line)
    {
        using var trace = MasterDebugLog.BeginMethod();
        using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 8 });
        var item = document.RootElement;
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("event", out var kind) || kind.ValueKind != JsonValueKind.String || !kind.ValueEquals("message") ||
            !item.TryGetProperty("topic", out var topic) || topic.ValueKind != JsonValueKind.String || !topic.ValueEquals(Topic) ||
            !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 64 } key ||
            !item.TryGetProperty("message", out var body) || body.ValueKind != JsonValueKind.String ||
            !long.TryParse(body.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var build) ||
            build <= installed || recentIds.Contains(key)) return false;

        // A claimed build number is never a trusted high-water mark.
        if (recentIds.Count == 32) recentIds.Dequeue();
        recentIds.Enqueue(key);
        return true;
    }
}
