using System.Globalization;
using System.Text.RegularExpressions;
using PawPar.Models;

namespace PawPar.Services;

public sealed record Par2Progress(string Phase, double? Percent);

public static class Par2OutputParser
{
    private static readonly Regex ProgressRegex = new(
        @"^(?<phase>[A-Za-z][A-Za-z ]*?):\s*(?<pct>\d+(?:\.\d+)?)%\s*$",
        RegexOptions.Compiled);

    private static readonly Regex DoneRegex = new(
        @"^(?<phase>[A-Za-z][A-Za-z ]*?):\s*done\.?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> PhaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Loading"] = "加载恢复数据",
        ["Processing"] = "计算校验块",
        ["Scanning"] = "扫描文件",
        ["Constructing"] = "构建恢复矩阵",
        ["Solving"] = "求解方程",
        ["Repairing"] = "修复数据",
        ["Writing"] = "写入数据",
        ["Hashing"] = "计算哈希",
        ["Creating"] = "创建恢复卷"
    };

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
            return new Par2Progress(MapPhase(phase) + "（完成）", null);
        }

        var trimmed = line.Trim();
        if (StartsWith(trimmed, "Computing Reed Solomon matrix"))
        {
            return new Par2Progress("计算 Reed-Solomon 矩阵", null);
        }

        if (StartsWith(trimmed, "Writing recovery packets"))
        {
            return new Par2Progress("写入恢复数据", null);
        }

        if (StartsWith(trimmed, "Writing verification packets"))
        {
            return new Par2Progress("写入校验数据", null);
        }

        if (StartsWith(trimmed, "Writing recovered data"))
        {
            return new Par2Progress("写入修复后的数据", null);
        }

        if (StartsWith(trimmed, "Verifying source files"))
        {
            return new Par2Progress("校验源文件", null);
        }

        if (StartsWith(trimmed, "Verifying repaired files"))
        {
            return new Par2Progress("校验修复后的文件", null);
        }

        if (StartsWith(trimmed, "Scanning extra files"))
        {
            return new Par2Progress("扫描额外文件", null);
        }

        if (StartsWith(trimmed, "Opening:"))
        {
            return new Par2Progress("读取文件", null);
        }

        return null;
    }

    private static bool StartsWith(string text, string prefix) =>
        text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static string MapPhase(string phase) =>
        PhaseNames.TryGetValue(phase.Trim(), out var name) ? name : phase;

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

        var byName = new Dictionary<string, VerifyFileEntry>(StringComparer.OrdinalIgnoreCase);
        var order = new List<VerifyFileEntry>();

        VerifyFileEntry GetOrAdd(string name)
        {
            if (!byName.TryGetValue(name, out var entry))
            {
                entry = new VerifyFileEntry { Name = name };
                byName[name] = entry;
                order.Add(entry);
                report.Files.Add(entry);
            }

            return entry;
        }

        foreach (var rawLine in log.Split('\n'))
        {
            var line = rawLine.Trim().TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            var match = TargetFoundRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                entry.Status = VerifyFileStatus.Ok;
                entry.Detail = "全部数据块正确";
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
                    entry.Detail = $"找到 {found} / {total} 个数据块（缺少 {total - found} 个）";
                }

                continue;
            }

            match = TargetMissingRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                entry.Status = VerifyFileStatus.Missing;
                entry.BlocksFound = 0;
                entry.Detail = "未找到文件";
                continue;
            }

            match = RenamedRegex.Match(line);
            if (match.Success)
            {
                var entry = GetOrAdd(match.Groups["name"].Value);
                if (entry.Status == VerifyFileStatus.Unknown)
                {
                    entry.Status = VerifyFileStatus.Renamed;
                    entry.Detail = "匹配到文件：" + match.Groups["other"].Value;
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