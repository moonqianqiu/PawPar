using System.Globalization;
using System.Text.RegularExpressions;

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
}