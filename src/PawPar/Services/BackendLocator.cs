using System.Diagnostics;
using System.IO;

namespace PawPar.Services;

public static class BackendLocator
{
    public static string Par2Path => Path.Combine(AppContext.BaseDirectory, "backend", "par2.exe");

    public static bool Exists => File.Exists(Par2Path);

    public static async Task<string?> GetVersionAsync()
    {
        if (!Exists)
        {
            return null;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Par2Path,
                Arguments = "-V",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return output.Trim();
        }
        catch
        {
            return null;
        }
    }
}