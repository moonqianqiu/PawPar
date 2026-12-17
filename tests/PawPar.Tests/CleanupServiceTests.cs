using System.IO;
using PawPar.Models;
using PawPar.Services;

namespace PawPar.Tests;

public sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pawpar-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string File(string relativeName, string content = "x")
    {
        var full = System.IO.Path.Combine(Path, relativeName);
        var parent = System.IO.Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}

public class CleanupServiceTests
{
    [Fact]
    public void FindRecoveryVolumes_ReturnsMainAndMatchingVolumes()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2");
        var vol1 = temp.File("data.vol00+01.par2");
        var vol2 = temp.File("data.vol01+02.par2");
        temp.File("other.par2");
        temp.File("other.vol00+01.par2");
        temp.File("data.txt");

        var found = CleanupService.FindRecoveryVolumes(main);

        Assert.Equal(3, found.Count);
        Assert.Contains(main, found);
        Assert.Contains(vol1, found);
        Assert.Contains(vol2, found);
    }

    [Fact]
    public void FindRecoveryVolumes_AcceptsVolumePathAndMissingDirectory()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2");
        var vol = temp.File("data.vol00+01.par2");

        var found = CleanupService.FindRecoveryVolumes(vol);

        Assert.Equal(2, found.Count);
        Assert.Contains(main, found);
        Assert.Contains(vol, found);
        Assert.Empty(CleanupService.FindRecoveryVolumes(System.IO.Path.Combine(temp.Path, "missing", "x.par2")));
    }

    [Fact]
    public void FindNewBackups_OnlyReturnsNewlyCreatedNumericBackupsOfExistingTargets()
    {
        using var temp = new TempDirectory();
        temp.File("a.bin", "restored");
        var backup1 = temp.File("a.bin.1");
        var preExisting = temp.File("a.bin.2");
        temp.File("a.bin.bak");
        temp.File("b.bin.1");

        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { preExisting };
        var found = CleanupService.FindNewBackups(temp.Path, ["a.bin", "b.bin"], snapshot);

        var only = Assert.Single(found);
        Assert.Equal(backup1, only);
    }

    [Fact]
    public void FindNewBackups_RejectsTargetsOutsideDirectory()
    {
        using var temp = new TempDirectory();
        var outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pawpar-outside-" + Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            System.IO.File.WriteAllText(outside, "x");
            System.IO.File.WriteAllText(outside + ".1", "backup");

            var found = CleanupService.FindNewBackups(temp.Path, ["..\\" + System.IO.Path.GetFileName(outside)], []);

            Assert.Empty(found);
        }
        finally
        {
            System.IO.File.Delete(outside);
            System.IO.File.Delete(outside + ".1");
        }
    }

    [Fact]
    public void SnapshotBackupLikeFiles_FindsNumericSuffixesRecursively()
    {
        using var temp = new TempDirectory();
        var top = temp.File("movie.mkv.1");
        var nested = temp.File(System.IO.Path.Combine("sub", "doc.pdf.12"));
        temp.File("plain.txt");
        temp.File("volume.vol00+01.par2");

        var snapshot = CleanupService.SnapshotBackupLikeFiles(temp.Path);

        Assert.Equal(2, snapshot.Count);
        Assert.Contains(top, snapshot);
        Assert.Contains(nested, snapshot);
    }

    [Fact]
    public void SnapshotBackupLikeFiles_SkipsDirectoryJunctionsInsteadOfListingDuplicates()
    {
        using var temp = new TempDirectory();
        var realDir = System.IO.Path.Combine(temp.Path, "real");
        var backup = temp.File("real\\doc.pdf.1");
        var link = JunctionHelper.Create(System.IO.Path.Combine(temp.Path, "link"), realDir);
        try
        {
            var snapshot = CleanupService.SnapshotBackupLikeFiles(temp.Path);

            var only = Assert.Single(snapshot);
            Assert.Equal(System.IO.Path.GetFullPath(backup), only, ignoreCase: true);
        }
        finally
        {
            JunctionHelper.Remove(link);
        }
    }

    [Fact]
    public void FindNewRecoveryFiles_ReturnsOnlyFilesMissingFromSnapshot()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2");
        var vol = temp.File("data.vol00+01.par2");
        var other = temp.File("other.par2");
        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { main };

        var created = CleanupService.FindNewRecoveryFiles(main, snapshot);

        var only = Assert.Single(created);
        Assert.Equal(vol, only);
        Assert.NotEqual(other, only);
    }

    [Fact]
    public void DeleteFiles_DeletesExistingFilesAndCountsMissingAsSkipped()
    {
        using var temp = new TempDirectory();
        var one = temp.File("one.tmp");
        var two = temp.File("two.tmp");
        var missing = System.IO.Path.Combine(temp.Path, "missing.tmp");

        var (deleted, failed) = CleanupService.DeleteFiles([one, two, missing, one], useRecycleBin: false);

        Assert.Equal(2, deleted);
        Assert.Equal(0, failed);
        Assert.False(System.IO.File.Exists(one));
        Assert.False(System.IO.File.Exists(two));
    }

    [Fact]
    public void GetRecoverySetTotalBytes_IgnoresUnrelatedLookAlikeFiles()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2", "main");
        temp.File("data.vol00+01.par2", "vol12");
        temp.File("data.volcano.par2", new string('x', 100));
        temp.File("data.vol.par2", new string('x', 100));
        temp.File("data.par2.bak", new string('x', 100));

        var total = CleanupService.GetRecoverySetTotalBytes(main);

        Assert.Equal(9, total);
    }

    [Fact]
    public void CompletePendingVolumeCleanup_KeepsVolumesWhenVerifyFailed()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2");
        var vol = temp.File("data.vol00+01.par2");
        var task = new QueueTask
        {
            Kind = QueueTaskKind.Verify,
            Request = new Par2RunRequest(),
            Par2Path = main,
            PendingVolumeCleanupPar2Path = main,
            PendingVolumeCleanupUseRecycleBin = false
        };

        var summary = CleanupService.CompletePendingVolumeCleanup(task, verifyPassed: false);

        Assert.NotEqual("", summary);
        Assert.True(System.IO.File.Exists(main));
        Assert.True(System.IO.File.Exists(vol));
        Assert.Equal("", task.PendingVolumeCleanupPar2Path);
        Assert.False(task.PendingVolumeCleanupUseRecycleBin);
    }

    [Fact]
    public void CompletePendingVolumeCleanup_DeletesVolumesWhenVerifyPassed()
    {
        using var temp = new TempDirectory();
        var main = temp.File("data.par2");
        var vol = temp.File("data.vol00+01.par2");
        var task = new QueueTask
        {
            Kind = QueueTaskKind.Verify,
            Request = new Par2RunRequest(),
            Par2Path = main,
            PendingVolumeCleanupPar2Path = main,
            PendingVolumeCleanupUseRecycleBin = false
        };

        var summary = CleanupService.CompletePendingVolumeCleanup(task, verifyPassed: true);

        Assert.NotEqual("", summary);
        Assert.False(System.IO.File.Exists(main));
        Assert.False(System.IO.File.Exists(vol));
        Assert.Equal("", task.PendingVolumeCleanupPar2Path);
        Assert.False(task.PendingVolumeCleanupUseRecycleBin);
    }
}