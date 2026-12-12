using System.IO.Compression;
using System.Text.Json;
using MhwModManager.Diagnostics;
using MhwModManager.Storage;
using Serilog;
using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class SupportBundlePrivacyTests : IDisposable
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private readonly string root=Path.Combine(Path.GetTempPath(),"mhwmm-support-privacy-"+Guid.NewGuid().ToString("N"));

    public SupportBundlePrivacyTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try{Directory.Delete(root,true);}catch{}
    }

    [Fact]
    public async Task Support_bundle_sanitizes_exported_structured_logs_without_mutating_local_log()
    {
        var state=Path.Combine(root,"state");
        var output=Path.Combine(root,"out");
        Directory.CreateDirectory(output);
        var db=new ManagerDatabase(Path.Combine(state,"manager.db"));
        await db.InitializeAsync(TestToken);

        var logDir=Path.Combine(state,"Next","Logs");
        Directory.CreateDirectory(logDir);
        var logPath=Path.Combine(logDir,"manager-privacy-canary.jsonl");
        var logLine=JsonSerializer.Serialize(new Dictionary<string,object?>
        {
            ["Timestamp"]="2026-09-28T00:00:00Z",
            ["Level"]="Information",
            ["RenderedMessage"]=@"Path=C:\Users\Alice-Privacy-Canary\AppData\Local\MHWMM; download=https://cdn.example/file?token=URL_TOKEN_CANARY_123&mode=test",
            ["Properties"]=new Dictionary<string,object?>
            {
                ["Authorization"]="Bearer BEARER_CANARY_456",
                ["Nested"]=new Dictionary<string,object?> { ["apiKey"]="NEXUS_KEY_CANARY_789" },
                ["ManagedPath"]=@"nativePC\foo.tex"
            }
        });
        await File.WriteAllTextAsync(logPath,logLine+Environment.NewLine,TestToken);

        using var logger=new LoggerConfiguration().CreateLogger();
        var service=new SupportBundleService(db,state,new DiagnosticTelemetry(db,logger));
        var zip=await service.CreateAsync(output,TestToken);

        Assert.Contains("Alice-Privacy-Canary",await File.ReadAllTextAsync(logPath,TestToken));
        Assert.Contains("URL_TOKEN_CANARY_123",await File.ReadAllTextAsync(logPath,TestToken));
        Assert.Contains("BEARER_CANARY_456",await File.ReadAllTextAsync(logPath,TestToken));
        Assert.Contains("NEXUS_KEY_CANARY_789",await File.ReadAllTextAsync(logPath,TestToken));

        using var archive=ZipFile.OpenRead(zip);
        var environmentEntry=Assert.Single(archive.Entries,x=>x.Name=="environment.txt");
        using(var environmentReader=new StreamReader(environmentEntry.Open()))
        {
            var environmentText=await environmentReader.ReadToEndAsync(TestToken);
            var version=typeof(SupportBundleService).Assembly.GetName().Version;
            Assert.NotNull(version);
            Assert.Contains($"MHW Manual Mod Manager v{version.Major}.{version.Minor}.{version.Build} support bundle",environmentText);
            Assert.DoesNotContain("MHW Manual Mod Manager v8.3.0 support bundle",environmentText);
        }

        var logEntry=Assert.Single(archive.Entries,x=>x.Name=="manager-privacy-canary.jsonl");
        using var logReader=new StreamReader(logEntry.Open());
        var exportedLine=await logReader.ReadLineAsync(TestToken);
        Assert.NotNull(exportedLine);
        Assert.DoesNotContain("Alice-Privacy-Canary",exportedLine);
        Assert.DoesNotContain("URL_TOKEN_CANARY_123",exportedLine);
        Assert.DoesNotContain("BEARER_CANARY_456",exportedLine);
        Assert.DoesNotContain("NEXUS_KEY_CANARY_789",exportedLine);

        using var exported=JsonDocument.Parse(exportedLine);
        var rendered=exported.RootElement.GetProperty("RenderedMessage").GetString();
        Assert.NotNull(rendered);
        Assert.Contains("<absolute-path>",rendered);
        Assert.Contains("token=<redacted>",rendered);

        var properties=exported.RootElement.GetProperty("Properties");
        Assert.Equal("<redacted>",properties.GetProperty("Authorization").GetString());
        Assert.Equal("<redacted>",properties.GetProperty("Nested").GetProperty("apiKey").GetString());
        Assert.Equal(@"nativePC\foo.tex",properties.GetProperty("ManagedPath").GetString());

        var notice=Assert.Single(archive.Entries,x=>x.Name=="CONTENTS-AND-PRIVACY.txt");
        using var noticeReader=new StreamReader(notice.Open());
        var noticeText=await noticeReader.ReadToEndAsync(TestToken);
        Assert.Contains("sanitized during export",noticeText,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Review the archive before sharing",noticeText,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Support_bundle_reads_the_running_managers_log_while_the_writer_remains_open()
    {
        var db = new ManagerDatabase(Path.Combine(root, "manager.db"));
        await db.InitializeAsync(TestToken);
        var logger = AppLogging.Create(root);
        try
        {
            logger.Information("before support bundle");
            var service = new SupportBundleService(db, root, new DiagnosticTelemetry(db, logger));
            var zip = await service.CreateAsync(Path.Combine(root, "support"), TestToken);
            using var archive = ZipFile.OpenRead(zip);
            var entry = Assert.Single(archive.Entries, e => e.Name.StartsWith("manager-", StringComparison.Ordinal) && e.Name.EndsWith(".jsonl", StringComparison.Ordinal));
            using var reader = new StreamReader(entry.Open());
            Assert.Contains("before support bundle", await reader.ReadToEndAsync(TestToken));
            logger.Information("after support bundle");
        }
        finally { (logger as IDisposable)?.Dispose(); }
        Assert.Contains("after support bundle", await File.ReadAllTextAsync(
            Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "Next", "Logs"), "*.jsonl")), TestToken));
    }

    [Fact]
    public async Task PersistedDiagnosticExportRedactsPrivateTextAndPreservesCorrelation()
    {
        var state = Path.Combine(root, "state");
        var db = new ManagerDatabase(Path.Combine(state, "manager.db"));
        await db.InitializeAsync(TestToken);
        using var logger = new LoggerConfiguration().CreateLogger();
        var telemetry = new DiagnosticTelemetry(db, logger);
        const string correlation = "fixture-preview-correlation";
        const string privatePath = @"C:\fixture-private-person\payload.bin";
        const string marker = "PRIVATE_EXPORT_CANARY";
        const string message = privatePath + "; token=" + marker +
            "\npassword=\"two words " + marker + "\"\nAuthorization: Basic " + marker +
            "\nCookie: session=abc; preference=" + marker +
            "\npassword=\"first line\r\n" + marker + "\"";
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["path"] = privatePath,
            ["nested"] = new Dictionary<string, object?> { ["apiKey"] = marker },
            ["api-key"] = marker,
            ["detail"] = "refresh_token='first line\n" + marker + "'",
            ["phase"] = "preview"
        });
        var stamp = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        await db.ExecuteAsync(
            """
            INSERT INTO diagnostics(time,operation_id,kind,data_json) VALUES($time,$id,'operation.failed',$data);
            INSERT INTO error_reports(id,time,operation_id,category,exception_type,message)
                VALUES('fixture-error',$time,$id,'DataIntegrityFailure','InvalidDataException',$message);
            INSERT INTO operations(id,state,description,started_at,error)
                VALUES($id,'Pending',$message,$time,$message);
            """,
            new Dictionary<string, object?>
            {
                ["$time"] = stamp, ["$id"] = correlation, ["$data"] = payload, ["$message"] = message
            }, TestToken);
        var service = new SupportBundleService(db, state, telemetry);
        var zip = await service.CreateAsync(Path.Combine(root, "export"), TestToken);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var name in new[] { "recent-diagnostics.json", "recent-errors.json",
                     "recent-operations.json", "incomplete-transactions.json" })
        {
            var entry = Assert.Single(archive.Entries, item => item.Name == name);
            using var reader = new StreamReader(entry.Open());
            var exported = await reader.ReadToEndAsync(TestToken);
            Assert.Contains(correlation, exported, StringComparison.Ordinal);
            Assert.DoesNotContain("fixture-private-person", exported, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(marker, exported, StringComparison.Ordinal);
            Assert.Contains("redacted", exported, StringComparison.Ordinal);
        }
        using (var reader = new StreamReader(Assert.Single(archive.Entries,
                   item => item.Name == "recent-diagnostics.json").Open()))
        using (var rows = JsonDocument.Parse(await reader.ReadToEndAsync(TestToken)))
        using (var data = JsonDocument.Parse(rows.RootElement[0].GetProperty("data_json").GetString()!))
        {
            Assert.Equal("preview", data.RootElement.GetProperty("phase").GetString());
            Assert.Equal("<redacted>", data.RootElement.GetProperty("nested").GetProperty("apiKey").GetString());
        }

        await using var connection = await db.OpenAsync(TestToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT data_json FROM diagnostics WHERE operation_id=$id";
        command.Parameters.AddWithValue("$id", correlation);
        Assert.Equal(payload, (string?)await command.ExecuteScalarAsync(TestToken));
    }

    [Fact]
    public async Task ConcurrentSupportExportsPublishDistinctCompleteArchives()
    {
        var state = Path.Combine(root, "state");
        var output = Path.Combine(root, "export");
        var db = new ManagerDatabase(Path.Combine(state, "manager.db"));
        await db.InitializeAsync(TestToken);
        using var logger = new LoggerConfiguration().CreateLogger();
        var service = new SupportBundleService(db, state, new DiagnosticTelemetry(db, logger));
        var exports = await Task.WhenAll(service.CreateAsync(output, TestToken),
            service.CreateAsync(output, TestToken));
        Assert.NotEqual(exports[0], exports[1]);
        foreach (var zip in exports)
        {
            using var archive = ZipFile.OpenRead(zip);
            Assert.Single(archive.Entries, entry => entry.Name == "environment.txt");
            Assert.Single(archive.Entries, entry => entry.Name == "recent-errors.json");
        }
        Assert.Equal(2, Directory.GetFiles(output).Length);
    }

    [Theory]
    [InlineData("{\"apiKey\":\"INVALID_DIAGNOSTIC_CANARY\"")]
    [InlineData("{\"apiKey\":\"INVALID_DIAGNOSTIC_CANARY\",\"apiKey\":\"duplicate\"}")]
    public async Task MalformedDiagnosticPayloadNeverFallsBackToRawExport(string payload)
    {
        var state = Path.Combine(root, "state");
        var db = new ManagerDatabase(Path.Combine(state, "manager.db"));
        await db.InitializeAsync(TestToken);
        await db.ExecuteAsync(
            "INSERT INTO diagnostics(time,operation_id,kind,data_json) VALUES($time,$id,'operation.failed',$data)",
            new Dictionary<string, object?>
            {
                ["$time"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["$id"] = "fixture-invalid-diagnostic",
                ["$data"] = payload
            }, TestToken);
        using var logger = new LoggerConfiguration().CreateLogger();
        var service = new SupportBundleService(db, state, new DiagnosticTelemetry(db, logger));
        var zip = await service.CreateAsync(Path.Combine(root, "export"), TestToken);
        using var archive = ZipFile.OpenRead(zip);
        using var reader = new StreamReader(Assert.Single(archive.Entries,
            entry => entry.Name == "recent-diagnostics.json").Open());
        using var rows = JsonDocument.Parse(await reader.ReadToEndAsync(TestToken));
        Assert.Equal("fixture-invalid-diagnostic", rows.RootElement[0].GetProperty("operation_id").GetString());
        Assert.Equal("<unavailable: malformed diagnostic JSON>", rows.RootElement[0].GetProperty("data_json").GetString());
    }

    [Fact]
    public async Task CancelledSupportExportPreservesExistingArchive()
    {
        var db = new ManagerDatabase(Path.Combine(root, "state", "manager.db"));
        await db.InitializeAsync(TestToken);
        var output = Path.Combine(root, "export");
        using var logger = new LoggerConfiguration().CreateLogger();
        var service = new SupportBundleService(db, Path.Combine(root, "state"), new DiagnosticTelemetry(db, logger));
        var original = await service.CreateAsync(output, TestToken);
        var bytes = await File.ReadAllBytesAsync(original, TestToken);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync(output, cancellation.Token));
        Assert.Equal(original, Assert.Single(Directory.GetFiles(output)));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, TestToken));
    }

    [Fact]
    public void Runtime_diagnostics_use_current_assembly_version_identity()
    {
        var state=Path.Combine(root,"versioned-logging");
        var logger=AppLogging.Create(state);
        try
        {
            logger.Information("version identity canary");
        }
        finally
        {
            if(logger is IDisposable disposable)disposable.Dispose();
        }

        var logFile=Assert.Single(Directory.EnumerateFiles(Path.Combine(state,"Next","Logs"),"manager-*.jsonl"));
        var line=File.ReadLines(logFile).Last(x=>x.Contains("version identity canary",StringComparison.Ordinal));
        using var document=JsonDocument.Parse(line);
        var version=typeof(AppLogging).Assembly.GetName().Version;
        Assert.NotNull(version);
        Assert.Equal($"UniversalModManager-v{version.Major}.{version.Minor}.{version.Build}",
            document.RootElement.GetProperty("Properties").GetProperty("app").GetString());

        var repoRoot=FindRepositoryRoot();
        var appSource=File.ReadAllText(Path.Combine(repoRoot,"src","MhwModManager.App","App.xaml.cs"));
        var loggingSource=File.ReadAllText(Path.Combine(repoRoot,"src","MhwModManager.Diagnostics","AppLogging.cs"));
        Assert.DoesNotContain("v8.8.6",appSource,StringComparison.Ordinal);
        Assert.DoesNotContain("UniversalModManager-v8.8.6",loggingSource,StringComparison.Ordinal);
        Assert.Contains("Assembly.GetName().Version",appSource,StringComparison.Ordinal);
        Assert.Contains("Assembly.GetName().Version",loggingSource,StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var current=new DirectoryInfo(AppContext.BaseDirectory);
        while(current is not null)
        {
            if(File.Exists(Path.Combine(current.FullName,"MhwModManager.sln")))return current.FullName;
            current=current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
