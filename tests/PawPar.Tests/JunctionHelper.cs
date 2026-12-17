using System.Diagnostics;
using System.IO;

namespace PawPar.Tests;

internal static class JunctionHelper
{
    /// <summary>Creates a directory junction (no elevation required) and returns its path.</summary>
    public static string Create(string linkPath, string targetPath)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"mklink /J failed: {stdout} {stderr}");
        return linkPath;
    }

    /// <summary>Removes the junction itself without touching the target directory.</summary>
    public static void Remove(string linkPath)
    {
        try
        {
            Directory.Delete(linkPath, recursive: false);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}