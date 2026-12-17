using System.IO;

namespace PawPar.Services;

public sealed record PreflightIssue(string DetailKey, object?[] Args);

/// <summary>
/// Local checks run right before a queued create / verify / repair task starts, so problems that
/// par2cmdline would silently tolerate (or report only in its log) fail with a clear detail message.
/// </summary>
public static class CreatePreflight
{
    public static PreflightIssue? Check(Par2RunRequest request)
    {
        if (string.IsNullOrEmpty(request.BackendPath) || !File.Exists(request.BackendPath))
        {
            return new PreflightIssue("L.ErrBackendMissing", Array.Empty<object?>());
        }

        return request.Operation == Par2Operation.Create
            ? CheckCreate(request)
            : CheckTarget(request);
    }

    private static PreflightIssue? CheckCreate(Par2RunRequest request)
    {
        var args = request.Arguments;
        var separator = -1;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--")
            {
                separator = i;
                break;
            }
        }

        if (separator < 0 || separator + 1 >= args.Count)
        {
            return null;
        }

        var outputFull = ResolvePath(request.WorkingDirectory, args[separator + 1]);
        if (File.Exists(outputFull) ||
            Directory.Exists(outputFull) ||
            CleanupService.FindRecoveryVolumes(outputFull).Count > 0)
        {
            return new PreflightIssue("L.QDetailOutputExists", new object?[] { Path.GetFileName(outputFull) });
        }

        for (var i = separator + 2; i < args.Count; i++)
        {
            var relative = args[i];
            var full = ResolvePath(request.WorkingDirectory, relative);
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists || info.Length <= 0)
                {
                    return new PreflightIssue("L.QDetailSourceMissing", new object?[] { DisplayArgument(relative) });
                }
            }
            catch
            {
                return new PreflightIssue("L.QDetailSourceMissing", new object?[] { DisplayArgument(relative) });
            }
        }

        return null;
    }

    private static PreflightIssue? CheckTarget(Par2RunRequest request)
    {
        var args = request.Arguments;
        if (args.Count == 0)
        {
            return null;
        }

        var targetFull = ResolvePath(request.WorkingDirectory, args[^1]);
        return File.Exists(targetFull)
            ? null
            : new PreflightIssue("L.ErrPar2NotFound", Array.Empty<object?>());
    }

    private static string ResolvePath(string workingDirectory, string path)
    {
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(workingDirectory, path));
        }
        catch
        {
            return path;
        }
    }

    private static string DisplayArgument(string argument) =>
        argument.StartsWith("." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? argument[2..] : argument;
}