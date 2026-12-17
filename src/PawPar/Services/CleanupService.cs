using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using PawPar.Models;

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

    /// <summary>Total size of the main .par2 file and its matching volumes, excluding unrelated look-alikes.</summary>
    public static long GetRecoverySetTotalBytes(string par2Path)
    {
        long total = 0;
        foreach (var file in FindRecoveryVolumes(par2Path))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch
            {
                // File may have disappeared or be inaccessible.
            }
        }

        return total;
    }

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

    public static string DeleteAndSummarize(IEnumerable<string> paths, bool useRecycleBin)
    {
        var distinct = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0)
        {
            return "";
        }

        var (deleted, failed) = DeleteFiles(distinct, useRecycleBin);
        if (deleted == 0 && failed == 0)
        {
            return "";
        }

        var key = (deleted > 0, failed > 0, useRecycleBin) switch
        {
            (_, true, true) => "L.CleanupDoneRecycledFailed",
            (_, true, false) => "L.CleanupDoneFailed",
            (_, false, true) => "L.CleanupDoneRecycled",
            _ => "L.CleanupDone"
        };

        return failed > 0
            ? Loc.T(key, deleted, failed)
            : Loc.T(key, deleted);
    }

    /// <summary>
    /// Finishes recovery-volume cleanup deferred to a post-repair verify task.
    /// Volumes are deleted only when verification passed; otherwise they are kept for further recovery.
    /// </summary>
    public static string CompletePendingVolumeCleanup(QueueTask task, bool verifyPassed)
    {
        var par2Path = task.PendingVolumeCleanupPar2Path;
        var useRecycleBin = task.PendingVolumeCleanupUseRecycleBin;
        task.PendingVolumeCleanupPar2Path = "";
        task.PendingVolumeCleanupUseRecycleBin = false;

        if (string.IsNullOrEmpty(par2Path))
        {
            return "";
        }

        if (!verifyPassed)
        {
            return Loc.T("L.CleanupKeptAfterVerify");
        }

        return DeleteAndSummarize(FindRecoveryVolumes(par2Path), useRecycleBin);
    }

    private static bool IsSameOrChild(string path, string root)
    {
        static string Normalize(string value) =>
            Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return Normalize(path).StartsWith(Normalize(root), StringComparison.OrdinalIgnoreCase);
    }
}