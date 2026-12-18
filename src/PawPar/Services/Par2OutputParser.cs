using System.Globalization;
using System.Text.RegularExpressions;
using PawPar.Models;

namespace PawPar.Services;

public sealed record Par2Progress(string Phase, double? Percent);

public sealed class Par2CreateStats
{
    public long BlockSize { get; set; }
    public int SourceBlockCount { get; set; }
    public int RecoveryBlockCount { get; set; }
    public int RecoveryFileCount { get; set; }
}

public static class Par2OutputParser
{
    private static readonly Regex CreateBlockSizeRegex = new(
        @"^Block size:\s*(?<size>\d+)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex CreateSourceBlocksRegex = new(
        @"^Source block count:\s*(?<count>\d+)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex CreateRecoveryBlocksRegex = new(
        @"^Recovery block count:\s*(?<count>\d+)\s*$",
        RegexOptions.Compiled);

    private static readonly Regex CreateRecoveryFilesRegex = new(
        @"^Recovery file count:\s*(?<count>\d+)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex ProgressRegex = new(
        @"^(?<phase>[A-Za-z][A-Za-z ]*?):\s*(?<pct>\d+(?:\.\d+)?)%\s*$",
        RegexOptions.Compiled);

    private static readonly Regex DoneRegex = new(
        @"^(?<phase>[A-Za-z][A-Za-z ]*?):\s*done\.?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> PhaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Loading"] = "L.PhaseLoading",
        ["Processing"] = "L.PhaseProcessing",
        ["Scanning"] = "L.PhaseScanning",
        ["Constructing"] = "L.PhaseConstructing",
        ["Solving"] = "L.PhaseSolving",
        ["Repairing"] = "L.PhaseRepairing",
        ["Writing"] = "L.PhaseWriting",
        ["Hashing"] = "L.PhaseHashing",
        ["Creating"] = "L.PhaseCreating"
    };

    private static readonly (string Prefix, string Key)[] PhrasePhases =
    [
        ("Computing Reed Solomon matrix", "L.PhaseMatrix"),
        ("Writing recovery packets", "L.PhaseWriteRecovery"),
        ("Writing verification packets", "L.PhaseWriteVerification"),
        ("Writing recovered data", "L.PhaseWriteRecovered"),
        ("Verifying source files", "L.PhaseVerifyingSource"),
        ("Verifying repaired files", "L.PhaseVerifyingRepaired"),
        ("Scanning extra files", "L.PhaseScanningExtra"),
        ("Opening:", "L.PhaseOpening")
    ];

    public static Par2Progress? TryParse(string line)
    {
        var match = ProgressRegex.Match(line);
        if (match.Success && double.TryParse(
                match.Groups["pct"].Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var percent))
        {
            var phase = match.Groups["phase"].Value.Trim();
            return new Par2Progress(MapPhase(phase), Math.Clamp(percent, 0, 100));
        }

        var done = DoneRegex.Match(line);
        if (done.Success)
        {
            var phase = done.Groups["phase"].Value.Trim();
            return new Par2Progress(MapPhase(phase) + Loc.T("L.PhaseDoneSuffix"), null);
        }

        var trimmed = line.Trim();
        foreach (var (prefix, key) in PhrasePhases)
        {
            if (StartsWith(trimmed, prefix))
            {
                return new Par2Progress(Loc.T(key), null);
            }
        }

        return null;
    }

    private static bool StartsWith(string text, string prefix) =>
        text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static string MapPhase(string phase) =>
        PhaseNames.TryGetValue(phase.Trim(), out var key) ? Loc.T(key) : phase;

    public static Par2CreateStats? ParseCreateStats(string? log)
    {
        if (string.IsNullOrEmpty(log))
        {
            return null;
        }

        var stats = new Par2CreateStats();
        var found = false;
        foreach (var rawLine in log.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match match;
            if ((match = CreateBlockSizeRegex.Match(line)).Success &&
                long.TryParse(match.Groups["size"].Value, out var blockSize))
            {
                stats.BlockSize = blockSize;
                found = true;
            }
            else if ((match = CreateSourceBlocksRegex.Match(line)).Success &&
                     int.TryParse(match.Groups["count"].Value, out var sourceBlocks))
            {
                stats.SourceBlockCount = sourceBlocks;
                found = true;
            }
            else if ((match = CreateRecoveryBlocksRegex.Match(line)).Success &&
                     int.TryParse(match.Groups["count"].Value, out var recoveryBlocks))
            {
                stats.RecoveryBlockCount = recoveryBlocks;
                found = true;
            }
            else if ((match = CreateRecoveryFilesRegex.Match(line)).Success &&
                     int.TryParse(match.Groups["count"].Value, out var recoveryFiles))
            {
                stats.RecoveryFileCount = recoveryFiles;
                found = true;
            }
        }

        return found ? stats : null;
    }

    // ---------- Verify / repair report parsing ----------

    private static readonly Regex TargetFoundRegex = new(
        @"^Target:\s*""(?<name>.+)""\s*-\s*found\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex TargetDamagedRegex = new(
        @"^Target:\s*""(?<name>.+)""\s*-\s*damaged\.\s*Found\s+(?<found>\d+)\s+of\s+(?<total>\d+)\s+data\s+blocks\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex TargetMissingRegex = new(
        @"^Target:\s*""(?<name>.+)""\s*-\s*missing\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex RenamedRegex = new(
        @"^File:\s*""(?<name>.+)""\s*-\s*is a match for\s*""(?<other>.+)""\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex FileCountsRegex = new(
        @"^There are (?<recoverable>\d+) recoverable files and (?<other>\d+) other files\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex BlockSizeRegex = new(
        @"^The block size used was (?<size>\d+) bytes\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex TotalBlocksRegex = new(
        @"^There are a total of (?<total>\d+) data blocks\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex AvailableBlocksRegex = new(
        @"^You have (?<available>\d+) out of (?<total>\d+) data blocks available\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex RecoveryBlocksRegex = new(
        @"^You have (?<count>\d+) recovery blocks available\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex RecoveryUsedRegex = new(
        @"^(?<count>\d+) recovery blocks will be used to repair\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex OkCountRegex = new(
        @"^(?<count>\d+) file\(s\) are ok\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex MissingCountRegex = new(
        @"^(?<count>\d+) file\(s\) are missing\.\s*$",
        RegexOptions.Compiled);

    private static readonly Regex DamagedCountRegex = new(
        @"^(?<count>\d+) file\(s\) exist but are damaged\.\s*$",
        RegexOptions.Compiled);

    public static VerifyReport ParseReport(string? log)
    {
        var report = new VerifyReport();
        if (string.IsNullOrEmpty(log))
        {
            return report;
        }

        // PAR2 identifies files by their exact stored name, so names that differ only by case
        // (possible in case-sensitive directories) are distinct files.
        var byName = new Dictionary<string, VerifyFileEntry>(StringComparer.Ordinal);

        VerifyFileEntry GetOrAdd(string name)
        {
            if (!byName.TryGetValue(name, out var entry))
            {
                entry = new VerifyFileEntry { Name = name };
                byName[name] = entry;
                report.Files.Add(entry);
            }

            return entry;
        }

        foreach (var rawLine in log.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var match = TargetFoundRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                entry.Status = VerifyFileStatus.Ok;
                entry.DetailKey = "L.DetailOk";
                entry.DetailArgs = [];
                if (entry.BlocksTotal > 0)
                {
                    entry.BlocksFound = entry.BlocksTotal;
                }

                continue;
            }

            match = TargetDamagedRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                if (long.TryParse(match.Groups["found"].Value, out var found) &&
                    long.TryParse(match.Groups["total"].Value, out var total))
                {
                    entry.Status = VerifyFileStatus.Damaged;
                    entry.BlocksFound = found;
                    entry.BlocksTotal = total;
                    entry.DetailKey = "L.DetailDamaged";
                    entry.DetailArgs = [found, total, total - found];
                }

                continue;
            }

            match = TargetMissingRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                entry.Status = VerifyFileStatus.Missing;
                entry.BlocksFound = 0;
                entry.DetailKey = "L.DetailMissing";
                entry.DetailArgs = [];
                continue;
            }

            match = RenamedRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                if (entry.Status == VerifyFileStatus.Unknown)
                {
                    entry.Status = VerifyFileStatus.Renamed;
                    entry.DetailKey = "L.DetailRenamed";
                    entry.DetailArgs = [match.Groups["other"].Value];
                }

                continue;
            }

            match = FileCountsRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups["recoverable"].Value, out var recoverable))
            {
                report.TotalFiles = recoverable;
                continue;
            }

            match = BlockSizeRegex.Match(line);
            if (match.Success && long.TryParse(match.Groups["size"].Value, out var blockSize))
            {
                report.BlockSize = blockSize;
                continue;
            }

            match = TotalBlocksRegex.Match(line);
            if (match.Success && long.TryParse(match.Groups["total"].Value, out var totalBlocks))
            {
                report.TotalDataBlocks = totalBlocks;
                continue;
            }

            match = AvailableBlocksRegex.Match(line);
            if (match.Success &&
                long.TryParse(match.Groups["available"].Value, out var available) &&
                long.TryParse(match.Groups["total"].Value, out var blockTotal))
            {
                report.AvailableDataBlocks = available;
                report.TotalDataBlocks = blockTotal;
                continue;
            }

            match = RecoveryBlocksRegex.Match(line);
            if (match.Success && long.TryParse(match.Groups["count"].Value, out var recoveryBlocks))
            {
                report.RecoveryBlocksAvailable = recoveryBlocks;
                continue;
            }

            match = RecoveryUsedRegex.Match(line);
            if (match.Success && long.TryParse(match.Groups["count"].Value, out var used))
            {
                report.RecoveryBlocksUsed = used;
                continue;
            }

            match = OkCountRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups["count"].Value, out var ok))
            {
                report.OkCount = ok;
                continue;
            }

            match = MissingCountRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups["count"].Value, out var missing))
            {
                report.MissingCount = missing;
                continue;
            }

            match = DamagedCountRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups["count"].Value, out var damaged))
            {
                report.DamagedCount = damaged;
                continue;
            }

            if (line.StartsWith("Repair is possible.", StringComparison.OrdinalIgnoreCase))
            {
                report.RepairPossible = true;
                continue;
            }

            if (line.StartsWith("Repair is not possible.", StringComparison.OrdinalIgnoreCase))
            {
                report.RepairPossible = false;
                continue;
            }

            if (line.StartsWith("Repair complete.", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("All files are correct", StringComparison.OrdinalIgnoreCase))
            {
                report.RepairCompleted = line.StartsWith("Repair complete.", StringComparison.OrdinalIgnoreCase);
                continue;
            }
        }

        // par2 verifies in parallel, so "Target:" lines finish in an arbitrary order.
        // Sort by name to keep the file list identical between runs; names that match
        // case-insensitively fall back to ordinal order so the result stays deterministic.
        report.Files.Sort(static (left, right) =>
        {
            var result = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            return result != 0 ? result : string.CompareOrdinal(left.Name, right.Name);
        });

        // Fall back to per-file statuses when summary lines were not present.
        if (report.OkCount == 0 && report.DamagedCount == 0 && report.MissingCount == 0)
        {
            report.OkCount = report.Files.Count(f => f.Status == VerifyFileStatus.Ok);
            report.DamagedCount = report.Files.Count(f => f.Status == VerifyFileStatus.Damaged);
            report.MissingCount = report.Files.Count(f => f.Status == VerifyFileStatus.Missing);
        }

        if (report.TotalFiles == 0)
        {
            report.TotalFiles = report.Files.Count;
        }

        if (report.TotalDataBlocks == 0)
        {
            report.TotalDataBlocks = report.Files.Sum(f => f.BlocksTotal);
        }

        if (report.AvailableDataBlocks == 0 && report.TotalDataBlocks > 0)
        {
            if (report.DamagedCount == 0 && report.MissingCount == 0 &&
                report.Files.Count > 0 && report.Files.All(f => f.Status == VerifyFileStatus.Ok))
            {
                // "All files are correct" output omits the availability summary line.
                report.AvailableDataBlocks = report.TotalDataBlocks;
            }
            else
            {
                report.AvailableDataBlocks = report.Files.Sum(f =>
                    f.Status == VerifyFileStatus.Ok ? f.BlocksTotal : f.BlocksFound);
            }
        }

        // After a successful repair, par2 re-verifies the repaired files.
        // Use the final per-file states so the summary cards don't keep pre-repair failures.
        if (report.RepairCompleted && report.Files.Any(f => f.Status == VerifyFileStatus.Ok))
        {
            report.OkCount = report.Files.Count(f => f.Status == VerifyFileStatus.Ok);
            report.DamagedCount = report.Files.Count(f => f.Status == VerifyFileStatus.Damaged);
            report.MissingCount = report.Files.Count(f => f.Status == VerifyFileStatus.Missing);
            if (report.TotalDataBlocks > 0 && report.DamagedCount == 0 && report.MissingCount == 0)
            {
                report.AvailableDataBlocks = report.TotalDataBlocks;
            }
        }

        return report;
    }
}