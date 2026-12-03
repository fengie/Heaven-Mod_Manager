using Xunit;

namespace MhwModManager.IntegrationTests;

public sealed class PortableListReopenEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RetainsDistinctFailuresBeforeTheFixtureUnwinds(bool pickerStillOpen)
    {
        using var output = new DisposableEvidenceDirectory();
        var expected = pickerStillOpen
            ? PortableListReopenEvidence.Outcome.PickerOpenAtDeadline
            : PortableListReopenEvidence.Outcome.PreviewCompletedStatusMissing;

        PortableListReopenEvidence.Record(output.Root, expected);

        Assert.Equal(expected, PortableListReopenEvidence.Read(output.Root));
        Assert.InRange(new FileInfo(output.ReceiptPath).Length, 1, 64);
        Assert.Throws<IOException>(() => PortableListReopenEvidence.Record(output.Root, expected));
        Assert.Equal(expected, PortableListReopenEvidence.Read(output.Root));
    }

    [Theory]
    [InlineData(true, true, true, nameof(PortableListReopenEvidence.Outcome.PickerOpenAtDeadline))]
    [InlineData(false, true, true, nameof(PortableListReopenEvidence.Outcome.PreviewCompletedStatusMissing))]
    [InlineData(false, true, false, nameof(PortableListReopenEvidence.Outcome.PickerClosedPreviewUnverified))]
    [InlineData(false, false, true, nameof(PortableListReopenEvidence.Outcome.PickerClosedPreviewUnverified))]
    [InlineData(null, true, true, nameof(PortableListReopenEvidence.Outcome.Unverified))]
    public void ClassifiesOnlyObservedPickerAndPreviewPhases(bool? pickerStillOpen, bool previewWaitStarted,
        bool newPreviewRowVisible, string expected)
    {
        using var output = new DisposableEvidenceDirectory();
        var outcome = PortableListReopenEvidence.AtDeadline(pickerStillOpen, previewWaitStarted, newPreviewRowVisible);
        Assert.Equal(expected, outcome.ToString());
        PortableListReopenEvidence.Record(output.Root, outcome);
        Assert.True(File.Exists(output.ReceiptPath));
        Assert.Equal(expected, PortableListReopenEvidence.Read(output.Root).ToString());
    }

    [Theory]
    [InlineData(false, nameof(PortableListReopenEvidence.Outcome.PreviewCompleted))]
    [InlineData(null, nameof(PortableListReopenEvidence.Outcome.PreviewCompleted))]
    [InlineData(true, nameof(PortableListReopenEvidence.Outcome.Unverified))]
    public void RequiresNoContradictoryPickerEvidenceAfterFreshStatusAndExpectedRow(
        bool? pickerStillOpen, string expected)
    {
        using var output = new DisposableEvidenceDirectory();
        var outcome = PortableListReopenEvidence.AfterVerifiedPreview(pickerStillOpen);
        PortableListReopenEvidence.Record(output.Root, outcome);
        Assert.Equal(expected, PortableListReopenEvidence.Read(output.Root).ToString());
    }

    [Fact]
    public void RoundTripsCompletedPreviewSeparatelyFromTimeouts()
    {
        using var output = new DisposableEvidenceDirectory();
        PortableListReopenEvidence.Record(output.Root, PortableListReopenEvidence.Outcome.PreviewCompleted);
        Assert.Equal(PortableListReopenEvidence.Outcome.PreviewCompleted,
            PortableListReopenEvidence.Read(output.Root));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("PICKER_OPEN_AT_DEADLINE")]
    [InlineData("PREVIEW_STARTED\n")]
    [InlineData("PICKER_OPEN_AT_DEADLINE\nPREVIEW_COMPLETED_STATUS_MISSING\n")]
    public void MissingIncompleteOrContradictoryEvidenceRemainsUnverified(string? incomplete)
    {
        using var output = new DisposableEvidenceDirectory();
        if (incomplete is not null)
            File.WriteAllText(output.ReceiptPath, incomplete);

        Assert.Equal(PortableListReopenEvidence.Outcome.Unverified,
            PortableListReopenEvidence.Read(output.Root));
    }

    private sealed class DisposableEvidenceDirectory : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("mhw-portable-reopen-").FullName;
        internal string ReceiptPath => Path.Combine(Root, PortableListReopenEvidence.FileName);

        public void Dispose()
        {
            File.Delete(ReceiptPath);
            Directory.Delete(Root);
        }
    }
}

internal static class PortableListReopenEvidence
{
    internal const string FileName = "portable-open-risk-of-rain-2.phases";

    internal enum Outcome
    {
        Unverified,
        PickerOpenAtDeadline,
        PickerClosedPreviewUnverified,
        PreviewCompletedStatusMissing,
        PreviewCompleted
    }

    internal static Outcome AtDeadline(bool? pickerStillOpen, bool previewWaitStarted, bool newPreviewRowVisible) =>
        pickerStillOpen switch
        {
            true => Outcome.PickerOpenAtDeadline,
            false when previewWaitStarted && newPreviewRowVisible => Outcome.PreviewCompletedStatusMissing,
            false => Outcome.PickerClosedPreviewUnverified,
            null => Outcome.Unverified
        };

    internal static Outcome AfterVerifiedPreview(bool? pickerStillOpen) => pickerStillOpen == true
        ? Outcome.Unverified
        : Outcome.PreviewCompleted;

    internal static void Record(string outputDirectory, Outcome outcome)
    {
        ReadOnlySpan<byte> record = outcome switch
        {
            Outcome.PickerOpenAtDeadline => "PICKER_OPEN_AT_DEADLINE\n"u8,
            Outcome.PickerClosedPreviewUnverified => "PICKER_CLOSED_PREVIEW_UNVERIFIED\n"u8,
            Outcome.PreviewCompletedStatusMissing => "PREVIEW_COMPLETED_STATUS_MISSING\n"u8,
            Outcome.PreviewCompleted => "PREVIEW_COMPLETED\n"u8,
            Outcome.Unverified => "UNVERIFIED\n"u8,
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };

        using var stream = new FileStream(Path.Combine(outputDirectory, FileName),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        stream.Write(record);
        stream.Flush(flushToDisk: true);
    }

    internal static Outcome Read(string outputDirectory)
    {
        Span<byte> buffer = stackalloc byte[64];
        int count;
        try
        {
            using var stream = new FileStream(Path.Combine(outputDirectory, FileName),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            count = stream.ReadAtLeast(buffer, buffer.Length, false);
        }
        catch (FileNotFoundException)
        {
            return Outcome.Unverified;
        }

        var record = buffer[..count];
        if (record.SequenceEqual("PICKER_OPEN_AT_DEADLINE\n"u8))
            return Outcome.PickerOpenAtDeadline;
        if (record.SequenceEqual("PICKER_CLOSED_PREVIEW_UNVERIFIED\n"u8))
            return Outcome.PickerClosedPreviewUnverified;
        if (record.SequenceEqual("PREVIEW_COMPLETED_STATUS_MISSING\n"u8))
            return Outcome.PreviewCompletedStatusMissing;
        if (record.SequenceEqual("PREVIEW_COMPLETED\n"u8))
            return Outcome.PreviewCompleted;
        return Outcome.Unverified;
    }
}
