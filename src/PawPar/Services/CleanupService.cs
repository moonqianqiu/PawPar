using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace PawPar.Services;

/// <summary>
/// Optional post-repair cleanup: newly created .1/.2 backup files and the .par2 recovery set.
/// Everything is opt-in from Settings; deletions can go to the Recycle Bin.
/// </summary>
public static class CleanupService
{
    private static readonly Regex BackupSuffixRegex = new(@"\.\d+$", RegexOptions.Compiled);
    private static readonly Regex VolumeSuffixRegex = new(@"\.vol\d+[+-]\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static HashSet<string> SnapshotBackupLikeFiles(string directory)
    {
        var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", System.IO.SearchOption.AllDirectories))
            {
                if (BackupSuffixRegex.IsMatch(Path.GetFileName(file)))
                {
                    snapshot.Add(Path.GetFullPath(file));
                }
            }
        }
        catch
        {
            // Snapshot is best-effort; cleanup only touches newly created files.
        }

        return snapshot;
    }

    /// <summary>
    /// Finds backup files created by the just-finished repair: files named "&lt;target&gt;.N"
    /// that did not exist before the repair and whose restored target file now exists.
    /// </summary>
    public static List<string> FindNewBackups(
        string par2Directory,
        IEnumerable<string> targetNames,
        HashSet<string> existingBackupLikeFiles)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in targetNames)
        {
            string targetFull;
            try
            {
                targetFull = Path.GetFullPath(Path.Combine(par2Directory, name));
            }
            catch
            {
                continue;
            }

            if (!IsSameOrChild(targetFull, par2Directory) || !File.Exists(targetFull))
            {
                continue;
            }

            var parent = Path.GetDirectoryName(targetFull);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            {
                continue;
            }

            var baseName = Path.GetFileName(targetFull);
            var prefix = baseName + ".";
            try
            {
                foreach (var candidate in Directory.EnumerateFiles(parent))
                {
                    var candidateName = Path.GetFileName(candidate);
                    if (!candidateName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var suffix = candidateName[prefix.Length..];
                    if (suffix.Length == 0 || !suffix.All(char.IsDigit))
                    {
                        continue;
                    }

                    var full = Path.GetFullPath(candidate);
                    if (!existingBackupLikeFiles.Contains(full) && File.Exists(full) && seen.Add(full))
                    {
                        result.Add(full);
                    }
                }
            }
            catch
            {
                // Skip folders that became inaccessible.
            }
        }

        return result;
    }

    /// <summary>
    /// Finds the main .par2 file and all matching .vol*.par2 volumes next to it.
    /// </summary>
    public static List<string> FindRecoveryVolumes(string par2Path)
    {
        var result = new List<string>();
        try
        {
            var full = Path.GetFullPath(par2Path);
            var directory = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return result;
            }

            var stem = Path.GetFileNameWithoutExtension(full);
            var baseName = VolumeSuffixRegex.Replace(stem, "");
            foreach (var file in Directory.EnumerateFiles(directory, "*.par2"))
            {
                var name = Path.GetFileName(file);
                if (!name.EndsWith(".par2", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileStem = Path.GetFileNameWithoutExtension(name);
                if (string.Equals(fileStem, baseName, StringComparison.OrdinalIgnoreCase) ||
                    (fileStem.StartsWith(baseName + ".vol", StringComparison.OrdinalIgnoreCase) &&
                     VolumeSuffixRegex.IsMatch(fileStem)))
                {
                    result.Add(Path.GetFullPath(file));
                }
            }
        }
        catch
        {
            // Enumeration is best-effort.
        }

        return result;
    }

    /// <summary>Returns recovery-set files that exist now but were not part of the snapshot.</summary>
    public static List<string> FindNewRecoveryFiles(string par2Path, IReadOnlySet<string> existingFiles) =>
        FindRecoveryVolumes(par2Path)
            .Where(file => !existingFiles.Contains(file))
            .ToList();

    public static (int Deleted, int Failed) DeleteFiles(IEnumerable<string> paths, bool useRecycleBin)
    {
        var deleted = 0;
        var failed = 0;

        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                if (useRecycleBin)
                {
                    FileSystem.DeleteFile(
                        path,
                        UIOption.OnlyErrorDialogs,
                        RecycleOption.SendToRecycleBin,
                        UICancelOption.DoNothing);
                }
                else
                {
                    File.Delete(path);
                }

                deleted++;
            }
            catch
            {
                failed++;
            }
        }

        return (deleted, failed);
    }

    private static bool IsSameOrChild(string path, string root)
    {
        static string Normalize(string value) =>
            Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return Normalize(path).StartsWith(Normalize(root), StringComparison.OrdinalIgnoreCase);
    }
}