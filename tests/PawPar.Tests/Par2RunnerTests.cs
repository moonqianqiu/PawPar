using System.IO;
using PawPar.Services;

namespace PawPar.Tests;

public class Par2RunnerTests
{
    [Fact]
    public async Task RunAsync_CancelAfterProcessExit_DoesNotMarkResultCanceled()
    {
        using var temp = new TempDirectory();
        var runner = new Par2Runner();
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);

        var request = new Par2RunRequest
        {
            Operation = Par2Operation.Verify,
            BackendPath = "cmd.exe",
            WorkingDirectory = temp.Path,
            Arguments = ["/c", "echo", "done"]
        };

        var runTask = runner.RunAsync(
            request,
            line =>
            {
                if (line.Contains("done", StringComparison.OrdinalIgnoreCase))
                {
                    entered.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(10));
                }
            },
            _ => { },
            cts.Token);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(300);
        cts.Cancel();
        release.Set();

        var result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(result.Canceled);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("done", result.Log);
    }

    [Fact]
    public async Task RunAsync_PreCanceledToken_DoesNotStartProcess()
    {
        using var temp = new TempDirectory();
        var marker = Path.Combine(temp.Path, "marker.txt");
        var runner = new Par2Runner();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var request = new Par2RunRequest
        {
            Operation = Par2Operation.Create,
            BackendPath = "cmd.exe",
            WorkingDirectory = temp.Path,
            Arguments = ["/c", $"echo ran > \"{marker}\""]
        };

        var result = await runner.RunAsync(request, _ => { }, _ => { }, cts.Token);

        Assert.True(result.Canceled);
        Assert.False(File.Exists(marker));
        Assert.Equal("", result.Log);
    }
}