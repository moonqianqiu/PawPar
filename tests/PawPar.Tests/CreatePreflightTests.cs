using System.IO;
using PawPar.Services;

namespace PawPar.Tests;

public class CreatePreflightTests
{
    private static Par2RunRequest CreateRequest(string workingDirectory, string backendPath, params string[] args) => new()
    {
        Operation = Par2Operation.Create,
        BackendPath = backendPath,
        WorkingDirectory = workingDirectory,
        Arguments = args
    };

    private static Par2RunRequest TargetRequest(Par2Operation operation, string workingDirectory, string backendPath, string target) => new()
    {
        Operation = operation,
        BackendPath = backendPath,
        WorkingDirectory = workingDirectory,
        Arguments = [operation == Par2Operation.Verify ? "verify" : "repair", "--", target]
    };

    [Fact]
    public void Check_CreatePassesWhenOutputAbsentAndSourcesPresent()
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("data.bin", "content");
        var output = System.IO.Path.Combine(temp.Path, "out.par2");

        var issue = CreatePreflight.Check(CreateRequest(temp.Path, backend, "create", "-r10", "-s4096", "--", output, "data.bin"));

        Assert.Null(issue);
    }

    [Fact]
    public void Check_CreateRejectsExistingOutputSet()
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("data.bin", "content");
        var output = temp.File("out.par2", "old");

        var issue = CreatePreflight.Check(CreateRequest(temp.Path, backend, "create", "--", output, "data.bin"));

        Assert.NotNull(issue);
        Assert.Equal("L.QDetailOutputExists", issue!.DetailKey);
        Assert.Equal("out.par2", issue.Args[0]);
    }

    [Fact]
    public void Check_CreateRejectsExistingRecoveryVolumesWhenMainIsMissing()
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("data.bin", "content");
        temp.File("out.vol00+01.par2", "stale");
        var output = System.IO.Path.Combine(temp.Path, "out.par2");

        var issue = CreatePreflight.Check(CreateRequest(temp.Path, backend, "create", "--", output, "data.bin"));

        Assert.NotNull(issue);
        Assert.Equal("L.QDetailOutputExists", issue!.DetailKey);
        Assert.Equal("out.par2", issue.Args[0]);
    }

    [Fact]
    public void Check_CreateRejectsMissingOrEmptySources()
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("empty.bin", "");
        var output = System.IO.Path.Combine(temp.Path, "out.par2");

        var missing = CreatePreflight.Check(CreateRequest(temp.Path, backend, "create", "--", output, "missing.bin"));
        var empty = CreatePreflight.Check(CreateRequest(temp.Path, backend, "create", "--", output, "empty.bin"));

        Assert.Equal("L.QDetailSourceMissing", missing?.DetailKey);
        Assert.Equal("missing.bin", missing?.Args[0]);
        Assert.Equal("L.QDetailSourceMissing", empty?.DetailKey);
        Assert.Equal("empty.bin", empty?.Args[0]);
    }

    [Fact]
    public void Check_CreateHandlesEscapedAtSignRelativeArgument()
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("@data.bin", "content");
        var output = System.IO.Path.Combine(temp.Path, "out.par2");

        var issue = CreatePreflight.Check(
            CreateRequest(temp.Path, backend, "create", "--", output, ".\\@data.bin"));

        Assert.Null(issue);
    }

    [Theory]
    [InlineData(Par2Operation.Verify)]
    [InlineData(Par2Operation.Repair)]
    public void Check_TargetVerifiesPar2Exists(Par2Operation operation)
    {
        using var temp = new TempDirectory();
        var backend = temp.File("par2.exe", "x");
        temp.File("data.par2", "x");

        Assert.Null(CreatePreflight.Check(TargetRequest(operation, temp.Path, backend, "data.par2")));
        var issue = CreatePreflight.Check(TargetRequest(operation, temp.Path, backend, "missing.par2"));
        Assert.Equal("L.ErrPar2NotFound", issue?.DetailKey);
    }

    [Fact]
    public void Check_ReportsMissingBackend()
    {
        using var temp = new TempDirectory();
        temp.File("data.bin", "content");
        var output = System.IO.Path.Combine(temp.Path, "out.par2");

        var issue = CreatePreflight.Check(
            CreateRequest(temp.Path, System.IO.Path.Combine(temp.Path, "missing.exe"), "create", "--", output, "data.bin"));

        Assert.Equal("L.ErrBackendMissing", issue?.DetailKey);
    }
}