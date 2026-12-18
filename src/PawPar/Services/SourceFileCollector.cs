using System.IO;
using System.Text.RegularExpressions;
using PawPar.Models;

namespace PawPar.Services;

public sealed record SourceFileItem(string FullPath, long Length);

/// <summary>
/// Expands create-page entries into the concrete, non-empty source files passed to par2.
/// </summary>
public static class SourceFileCollector
{
    private static readonly Regex VolumeSuffixRegex = new(@"\.vol\d+[+-]\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    /// <summary>
    /// Recursively enumerates files without following directory reparse points (junctions/symlinks),
    /// preventing cycles and duplicate paths. Unreadable subdirectories are skipped instead of
    /// aborting the whole scan.
    /// </summary>
    public static List<string> EnumerateFilesSafely(string root)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();

            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory).ToList();
            }
            catch
            {
                files = new List<string>();
            }

            result.AddRange(files);

            List<string> subdirectories;
            try
            {
                subdirectories = Directory.EnumerateDirectories(directory).ToList();
            }
            catch
            {
                subdirectories = new List<string>();
            }

            foreach (var subdirectory in subdirectories)
            {
                try
                {
                    var attributes = File.GetAttributes(subdirectory);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    pending.Push(subdirectory);
                }
                catch
                {
                    // Skip folders that disappeared or became inaccessible.
                }
            }
        }

        return result;
    }

    public static long GetFolderSize(string folder)
    {
        long total = 0;
        foreach (var file in EnumerateFilesSafely(folder))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch
            {
                // Skip inaccessible files.
            }
        }

        return total;
    }

    public static List<SourceFileItem> ScanEntries(IEnumerable<TargetEntry> entries)
    {
        var result = new List<SourceFileItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string path)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            if (!seen.Add(full))
            {
                return;
            }

            long length;
            try
            {
                length = new FileInfo(full).Length;
            }
            catch
            {
                return;
            }

            // par2cmdline silently skips 0-byte files; excluding them keeps the UI counts and
            // validation aligned with what actually ends up in the recovery set.
            if (length <= 0)
            {
                return;
            }

            result.Add(new SourceFileItem(full, length));
        }

        foreach (var entry in entries)
        {
            if (entry.IsFolder)
            {
                foreach (var file in EnumerateFilesSafely(entry.FullPath))
                {
                    TryAdd(file);
                }
            }
            else if (File.Exists(entry.FullPath))
            {
                TryAdd(entry.FullPath);
            }
        }

        return result;
    }

    public static List<SourceFileItem> ExpandItems(IEnumerable<TargetEntry> entries, string outputFull) =>
        ScanEntries(entries)
            .Where(item => !IsExcludedByOutput(item.FullPath, outputFull))
            .ToList();

    public static List<string> Expand(IEnumerable<TargetEntry> entries, string outputFull) =>
        ExpandItems(entries, outputFull).Select(item => item.FullPath).ToList();

    /// <summary>True when a file is the output .par2 itself or one of its .vol*.par2 volumes.</summary>
    public static bool IsExcludedByOutput(string fullPath, string outputFull)
    {
        if (string.Equals(fullPath, outputFull, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var outputDir = Path.GetDirectoryName(outputFull) ?? "";
        var outputBase = Path.GetFileNameWithoutExtension(outputFull);
        var dir = Path.GetDirectoryName(fullPath) ?? "";
        if (!string.Equals(dir, outputDir, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = Path.GetFileName(fullPath);
        if (!name.EndsWith(".par2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.StartsWith(outputBase + ".vol", StringComparison.OrdinalIgnoreCase) &&
               IsVolumeStem(stem);
    }

    public static bool IsVolumeStem(string stem) => VolumeSuffixRegex.IsMatch(stem);

    public static string StripVolumeSuffix(string stem) => VolumeSuffixRegex.Replace(stem, "");

    public static string? FindCommonRoot(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            return null;
        }

        var common = Path.GetDirectoryName(files[0]);
        if (string.IsNullOrEmpty(common))
        {
            return null;
        }

        for (var i = 1; i < files.Count; i++)
        {
            var dir = Path.GetDirectoryName(files[i]);
            if (string.IsNullOrEmpty(dir))
            {
                return null;
            }

            while (!IsSameOrChild(dir, common))
            {
                var parent = Path.GetDirectoryName(common);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, common, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                common = parent;
            }
        }

        return common;
    }

    /// <summary>Default parity file path suggested for a target entry.</summary>
    /// <remarks>
    /// File targets keep their extension in the name so two files sharing a stem
    /// (photo.jpg and photo.png) do not both suggest photo.par2. Folders use the folder name.
    /// </remarks>
    public static string? GetDefaultOutputPath(TargetEntry entry)
    {
        string? directory;
        string? baseName;
        if (entry.IsFolder)
        {
            var normalized = Path.TrimEndingDirectorySeparator(entry.FullPath);
            directory = Path.GetDirectoryName(normalized);
            if (string.IsNullOrEmpty(directory))
            {
                // A drive root has no parent directory; place the recovery file inside it.
                directory = normalized;
            }

            baseName = Path.GetFileName(normalized);
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "recovery";
            }
        }
        else
        {
            directory = Path.GetDirectoryName(entry.FullPath) ?? "";
            baseName = Path.GetFileName(entry.FullPath);
        }

        return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, baseName + ".par2");
    }

    public static bool IsSameOrChild(string path, string root)
    {
        static string Normalize(string value) =>
            Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return Normalize(path).StartsWith(Normalize(root), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// par2 treats any positional argument starting with '@' as a response-file list even after "--",
    /// so relative source arguments that start with '@' are prefixed with the current directory.
    /// </summary>
    public static string FormatRelativeArgument(string relativePath) =>
        relativePath.StartsWith('@') ? "." + Path.DirectorySeparatorChar + relativePath : relativePath;

    /// <summary>Builds the par2 command line for a verify/repair target next to its working directory.</summary>
    public static List<string> BuildTargetArguments(string operation, string par2Path) =>
        [operation, "--", FormatRelativeArgument(Path.GetFileName(par2Path))];
}