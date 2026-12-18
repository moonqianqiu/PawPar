using PawPar.Models;
using PawPar.Services;

namespace PawPar.Tests;

[Collection("Localization")]
public class Par2OutputParserTests
{
    [Fact]
    public void ParseCreateStats_ParsesAllFields()
    {
        const string log = """
            Computing Reed Solomon matrix.
            Block size: 4096
            Source block count: 16
            Recovery block count: 4
            Recovery file count: 1
            Writing recovery packets
            """;

        var stats = Par2OutputParser.ParseCreateStats(log);

        Assert.NotNull(stats);
        Assert.Equal(4096, stats.BlockSize);
        Assert.Equal(16, stats.SourceBlockCount);
        Assert.Equal(4, stats.RecoveryBlockCount);
        Assert.Equal(1, stats.RecoveryFileCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Constructing: 50%\r\nDone")]
    public void ParseCreateStats_ReturnsNullWithoutStats(string? log)
    {
        Assert.Null(Par2OutputParser.ParseCreateStats(log));
    }

    [Fact]
    public void ParseReport_AllFilesCorrect()
    {
        const string log = """
            There are 1 recoverable files and 0 other files.
            The block size used was 4096 bytes.
            There are a total of 64 data blocks.
            Target: "data.bin" - found.
            All files are correct, repair is not required.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.Equal(1, report.TotalFiles);
        Assert.Equal(1, report.OkCount);
        Assert.Equal(0, report.DamagedCount);
        Assert.Equal(0, report.MissingCount);
        Assert.Equal(4096, report.BlockSize);
        Assert.Equal(64, report.TotalDataBlocks);
        Assert.Equal(64, report.AvailableDataBlocks);
        Assert.Null(report.RepairPossible);
        Assert.False(report.RepairCompleted);
        var file = Assert.Single(report.Files);
        Assert.Equal("data.bin", file.Name);
        Assert.Equal(VerifyFileStatus.Ok, file.Status);
    }

    [Fact]
    public void ParseReport_SortsFilesByName_WhenLogLinesFinishOutOfOrder()
    {
        const string log = """
            There are 4 recoverable files and 0 other files.
            The block size used was 4096 bytes.
            There are a total of 40 data blocks.
            Target: "file_10.txt" - found.
            Target: "beta.txt" - found.
            Target: "Alpha.txt" - found.
            Target: "file_02.txt" - found.
            All files are correct, repair is not required.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.Equal(
            new[] { "Alpha.txt", "beta.txt", "file_02.txt", "file_10.txt" },
            report.Files.Select(f => f.Name));
    }

    [Fact]
    public void ParseReport_KeepsFilesThatDifferOnlyByCase()
    {
        const string log = """
            There are 2 recoverable files and 0 other files.
            Target: "a.txt" - found.
            Target: "A.txt" - found.
            All files are correct, repair is not required.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.Equal(new[] { "A.txt", "a.txt" }, report.Files.Select(f => f.Name));
        Assert.Equal(2, report.OkCount);
        Assert.Equal(2, report.TotalFiles);
    }

    [Fact]
    public void ParseReport_DamagedRepairable()
    {
        const string log = """
            There are 2 recoverable files and 0 other files.
            The block size used was 4096 bytes.
            There are a total of 100 data blocks.
            Target: "a.bin" - found.
            Target: "b.bin" - damaged. Found 30 of 50 data blocks.
            You have 80 out of 100 data blocks available.
            You have 20 recovery blocks available.
            Repair is possible.
            1 file(s) are ok.
            1 file(s) exist but are damaged.
            0 file(s) are missing.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.Equal(1, report.OkCount);
        Assert.Equal(1, report.DamagedCount);
        Assert.Equal(0, report.MissingCount);
        Assert.True(report.RepairPossible);
        Assert.Equal(80, report.AvailableDataBlocks);
        Assert.Equal(100, report.TotalDataBlocks);
        Assert.Equal(20, report.RecoveryBlocksAvailable);
        Assert.Equal(0.8, report.AvailableRatio, 3);

        var damaged = report.Files.Single(f => f.Name == "b.bin");
        Assert.Equal(VerifyFileStatus.Damaged, damaged.Status);
        Assert.Equal(30, damaged.BlocksFound);
        Assert.Equal(50, damaged.BlocksTotal);
        Assert.Equal("L.DetailDamaged", damaged.DetailKey);
        Assert.Equal(new object?[] { 30L, 50L, 20L }, damaged.DetailArgs);
    }

    [Fact]
    public void ParseReport_MissingAndUnrepairable()
    {
        const string log = """
            Target: "c.bin" - missing.
            Repair is not possible.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.False(report.RepairPossible);
        Assert.Equal(0, report.OkCount);
        Assert.Equal(0, report.DamagedCount);
        Assert.Equal(1, report.MissingCount);
        Assert.Equal(1, report.TotalFiles);
        var file = Assert.Single(report.Files);
        Assert.Equal(VerifyFileStatus.Missing, file.Status);
        Assert.Equal(0, file.BlocksFound);
    }

    [Fact]
    public void ParseReport_RepairComplete_UsesFinalFileStates()
    {
        const string log = """
            There are 1 recoverable files and 0 other files.
            The block size used was 4096 bytes.
            There are a total of 10 data blocks.
            Target: "b.bin" - damaged. Found 4 of 10 data blocks.
            You have 6 out of 10 data blocks available.
            You have 4 recovery blocks available.
            Repair is possible.
            1 file(s) exist but are damaged.
            4 recovery blocks will be used to repair.
            Repair complete.
            Verifying repaired files:
            Target: "b.bin" - found.
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.True(report.RepairCompleted);
        Assert.Equal(4, report.RecoveryBlocksUsed);
        Assert.Equal(1, report.OkCount);
        Assert.Equal(0, report.DamagedCount);
        Assert.Equal(0, report.MissingCount);
        Assert.Equal(10, report.AvailableDataBlocks);
        Assert.Equal(1.0, report.AvailableRatio, 3);

        var file = Assert.Single(report.Files);
        Assert.Equal(VerifyFileStatus.Ok, file.Status);
        Assert.Equal(10, file.BlocksFound);
        Assert.Equal(10, file.BlocksTotal);
    }

    [Fact]
    public void ParseReport_RenamedFile()
    {
        const string log = """
            Target: "old.bin" - missing.
            File: "new.bin" - is a match for "old.bin".
            """;

        var report = Par2OutputParser.ParseReport(log);

        Assert.Contains(report.Files, f => f.Name == "old.bin" && f.Status == VerifyFileStatus.Missing);
        var renamed = report.Files.Single(f => f.Name == "new.bin");
        Assert.Equal(VerifyFileStatus.Renamed, renamed.Status);
        Assert.Equal(new object?[] { "old.bin" }, renamed.DetailArgs);
    }

    [Fact]
    public void ParseReport_EmptyLog_ReturnsEmptyReport()
    {
        var report = Par2OutputParser.ParseReport(null);

        Assert.Empty(report.Files);
        Assert.Equal(0, report.TotalFiles);
        Assert.Equal(0, report.AvailableRatio);
    }

    [Fact]
    public void TryParse_ProgressPercent()
    {
        var progress = Par2OutputParser.TryParse("Constructing: 50%");

        Assert.NotNull(progress);
        Assert.Equal(Loc.T("L.PhaseConstructing"), progress.Phase);
        Assert.Equal(50, progress.Percent);
    }

    [Fact]
    public void TryParse_DoneLineHasNoPercent()
    {
        var progress = Par2OutputParser.TryParse("Repairing: done.");

        Assert.NotNull(progress);
        Assert.StartsWith(Loc.T("L.PhaseRepairing"), progress.Phase);
        Assert.Null(progress.Percent);
    }

    [Fact]
    public void TryParse_KnownPhrasesAndUnknownLines()
    {
        Assert.Equal(Loc.T("L.PhaseMatrix"), Par2OutputParser.TryParse("Computing Reed Solomon matrix.")?.Phase);
        Assert.Equal(Loc.T("L.PhaseWriteRecovery"), Par2OutputParser.TryParse("Writing recovery packets")?.Phase);
        Assert.Equal(Loc.T("L.PhaseVerifyingRepaired"), Par2OutputParser.TryParse("Verifying repaired files")?.Phase);
        Assert.Null(Par2OutputParser.TryParse("Loading: abc%"));
        Assert.Null(Par2OutputParser.TryParse("some unrelated log line"));
    }
}