using System.Diagnostics;
using System.Text;

namespace PawPar.Services;

public enum Par2Operation
{
    Create,
    Verify,
    Repair
}

public sealed class Par2RunRequest
{
    public Par2Operation Operation { get; init; }
    public string BackendPath { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
}

public sealed class Par2RunResult
{
    public int ExitCode { get; init; }
    public bool Canceled { get; init; }
    public string Log { get; init; } = "";
    public string? Error { get; init; }

    /// <summary>Set when a local preflight check rejected the request before starting par2.</summary>
    public string? PreflightKey { get; init; }
    public object?[] PreflightArgs { get; init; } = Array.Empty<object?>();
}

public sealed class Par2Runner
{
    public async Task<Par2RunResult> RunAsync(
        Par2RunRequest request,
        Action<string> onLine,
        Action<Par2Progress> onProgress,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new Par2RunResult { ExitCode = -1, Canceled = true };
        }

        var log = new StringBuilder();
        var utf8 = new UTF8Encoding(false);

        var startInfo = new ProcessStartInfo
        {
            FileName = request.BackendPath,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        var canceled = false;

        void HandleLine(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (log)
            {
                log.AppendLine(line);
            }

            onLine(line);
            var progress = Par2OutputParser.TryParse(line);
            if (progress is not null)
            {
                onProgress(progress);
            }
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data);

        try
        {
            if (!process.Start())
            {
                return new Par2RunResult { ExitCode = -1, Error = "无法启动 par2 进程。" };
            }
        }
        catch (Exception ex)
        {
            return new Par2RunResult { ExitCode = -1, Error = ex.Message };
        }

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    canceled = true;
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Process may have already exited.
            }
        });

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            // Ensure asynchronous output callbacks have completed.
            process.WaitForExit();
        }
        catch (Exception ex)
        {
            return new Par2RunResult
            {
                ExitCode = -1,
                Canceled = canceled,
                Log = GetLog(),
                Error = ex.Message
            };
        }

        return new Par2RunResult
        {
            ExitCode = process.ExitCode,
            Canceled = canceled,
            Log = GetLog()
        };

        string GetLog()
        {
            lock (log)
            {
                return log.ToString();
            }
        }
    }
}