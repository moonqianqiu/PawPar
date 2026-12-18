using System.IO;
using PawPar.Models;
using PawPar.Services;

namespace PawPar.Tests;

public class SourceFileCollectorTests
{
    [Fact]
    public void Expand_SkipsZeroByteFilesAndExcludesOutputSet()
    {
        using var temp = new TempDirectory();
        var good = temp.File("folder\\good.bin", "abc");
        var nested = temp.File("folder\\sub\\nested.bin", "def");
        temp.File("folder\\empty.bin", "");
        var output = System.IO.Path.Combine(temp.Path, "folder", "data.par2");
        var existingOutput = temp.File("folder\\data.par2", "old");
        var existingVolume = temp.File("folder\\data.vol00+01.par2", "oldvol");
        var similar = temp.File("folder\\data.volcano.par2", "keep");

        var entries = new[]
        {
            new TargetEntry { FullPath = System.IO.Path.Combine(temp.Path, "folder"), IsFolder = true, SizeBytes = 6 }
        };

        var files = SourceFileCollector.Expand(entries, output);

        Assert.Contains(good, files);
        Assert.Contains(nested, files);
        Assert.Contains(similar, files);
        Assert.DoesNotContain(existingOutput, files);
        Assert.DoesNotContain(existingVolume, files);
        Assert.DoesNotContain(files, f => f.EndsWith("empty.bin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ScanEntries_DeduplicatesExplicitFileAndFolderEntries()
    {
        using var temp = new TempDirectory();
        var file = temp.File("a.bin", "abc");
        var entries = new[]
        {
            new TargetEntry { FullPath = file, SizeBytes = 3 },
            new TargetEntry { FullPath = temp.Path, IsFolder = true, SizeBytes = 3 }
        };

        var items = SourceFileCollector.ScanEntries(entries);

        var only = Assert.Single(items);
        Assert.Equal(file, only.FullPath);
        Assert.Equal(3, only.Length);
    }

    [Fact]
    public void ScanEntries_SkipsDirectoryJunctionsInsteadOfDuplicatingFiles()
    {
        using var temp = new TempDirectory();
        var realDir = System.IO.Path.Combine(temp.Path, "real");
        var file = temp.File("real\\a.bin", "abc");
        var link = JunctionHelper.Create(System.IO.Path.Combine(temp.Path, "link"), realDir);
        try
        {
            var entries = new[]
            {
                new TargetEntry { FullPath = temp.Path, IsFolder = true, SizeBytes = 3 }
            };

            var items = SourceFileCollector.ScanEntries(entries);

            var only = Assert.Single(items);
            Assert.Equal(file, only.FullPath);
        }
        finally
        {
            JunctionHelper.Remove(link);
        }
    }

    [Fact]
    public void ScanEntries_IgnoresCyclicDirectoryJunction()
    {
        using var temp = new TempDirectory();
        var root = System.IO.Path.Combine(temp.Path, "keep");
        var file = temp.File("keep\\a.bin", "abc");
        var link = JunctionHelper.Create(System.IO.Path.Combine(root, "loop"), root);
        try
        {
            var entries = new[]
            {
                new TargetEntry { FullPath = root, IsFolder = true, SizeBytes = 3 }
            };

            var items = SourceFileCollector.ScanEntries(entries);

            var only = Assert.Single(items);
            Assert.Equal(file, only.FullPath);
        }
        finally
        {
            JunctionHelper.Remove(link);
        }
    }

    [Fact]
    public void GetFolderSize_SkipsDirectoryJunctionsInsteadOfDoubleCounting()
    {
        using var temp = new TempDirectory();
        var realDir = System.IO.Path.Combine(temp.Path, "real");
        temp.File("real\\a.bin", "12345");
        temp.File("top.bin", "123");
        var link = JunctionHelper.Create(System.IO.Path.Combine(temp.Path, "link"), realDir);
        try
        {
            Assert.Equal(8, SourceFileCollector.GetFolderSize(temp.Path));
        }
        finally
        {
            JunctionHelper.Remove(link);
        }
    }

    [Fact]
    public void FormatRelativeArgument_EscapesLeadingAtSign()
    {
        Assert.Equal("." + System.IO.Path.DirectorySeparatorChar + "@data.bin", SourceFileCollector.FormatRelativeArgument("@data.bin"));
        Assert.Equal("sub\\@data.bin", SourceFileCollector.FormatRelativeArgument("sub\\@data.bin"));
        Assert.Equal("normal.bin", SourceFileCollector.FormatRelativeArgument("normal.bin"));
    }

    [Fact]
    public void BuildTargetArguments_EscapesAtPrefixedTargetName()
    {
        Assert.Equal(
            ["verify", "--", "." + System.IO.Path.DirectorySeparatorChar + "@at.par2"],
            SourceFileCollector.BuildTargetArguments("verify", System.IO.Path.Combine("C:\\data", "@at.par2")));
        Assert.Equal(
            ["repair", "--", "data.par2"],
            SourceFileCollector.BuildTargetArguments("repair", System.IO.Path.Combine("C:\\data", "data.par2")));
    }

    [Fact]
    public void IsSameOrChild_RequiresDirectoryBoundary()
    {
        using var temp = new TempDirectory();
        var dirA = System.IO.Path.Combine(temp.Path, "a");
        var dirAB = System.IO.Path.Combine(temp.Path, "ab");
        var fileInA = temp.File("a\\file.txt", "x");
        var fileInAB = temp.File("ab\\file.txt", "x");

        Assert.True(SourceFileCollector.IsSameOrChild(fileInA, dirA));
        Assert.True(SourceFileCollector.IsSameOrChild(dirA, dirA));
        Assert.False(SourceFileCollector.IsSameOrChild(fileInAB, dirA));
        Assert.False(SourceFileCollector.IsSameOrChild(dirAB, dirA));
    }

    [Fact]
    public void FindCommonRoot_ReturnsSharedDirectoryOrNullWhenEmpty()
    {
        using var temp = new TempDirectory();
        var one = temp.File("root\\a\\one.bin", "x");
        var two = temp.File("root\\b\\two.bin", "x");

        Assert.Equal(System.IO.Path.Combine(temp.Path, "root"), SourceFileCollector.FindCommonRoot([one, two]));
        Assert.Null(SourceFileCollector.FindCommonRoot([]));
    }

    [Fact]
    public void GetDefaultOutputPath_KeepsFileExtensionSoSameStemFilesDoNotCollide()
    {
        using var temp = new TempDirectory();
        var jpg = temp.File("photo.jpg", "jpg");
        var png = temp.File("photo.png", "png");
        var plain = temp.File("notes", "txt");

        Assert.Equal(
            System.IO.Path.Combine(temp.Path, "photo.jpg.par2"),
            SourceFileCollector.GetDefaultOutputPath(new TargetEntry { FullPath = jpg }));
        Assert.Equal(
            System.IO.Path.Combine(temp.Path, "photo.png.par2"),
            SourceFileCollector.GetDefaultOutputPath(new TargetEntry { FullPath = png }));
        Assert.Equal(
            System.IO.Path.Combine(temp.Path, "notes.par2"),
            SourceFileCollector.GetDefaultOutputPath(new TargetEntry { FullPath = plain }));
    }

    [Fact]
    public void GetDefaultOutputPath_FolderUsesFolderName()
    {
        using var temp = new TempDirectory();
        var folder = System.IO.Path.Combine(temp.Path, "backup");
        Directory.CreateDirectory(folder);

        Assert.Equal(
            System.IO.Path.Combine(temp.Path, "backup.par2"),
            SourceFileCollector.GetDefaultOutputPath(new TargetEntry { FullPath = folder, IsFolder = true }));
    }
}