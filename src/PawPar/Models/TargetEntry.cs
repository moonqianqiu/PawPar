using System.IO;
using PawPar.Services;

namespace PawPar.Models;

public sealed class TargetEntry
{
    public string FullPath { get; init; } = "";
    public bool IsFolder { get; init; }
    public long SizeBytes { get; init; }

    public string Name
    {
        get
        {
            if (IsFolder)
            {
                var name = new DirectoryInfo(FullPath).Name;
                return string.IsNullOrEmpty(name) ? FullPath : name;
            }

            return Path.GetFileName(FullPath);
        }
    }

    public string Icon => IsFolder ? "\uE8B7" : "\uE8A5";

    public string TypeText => IsFolder ? Loc.T("L.TypeFolder") : Loc.T("L.TypeFile");

    public string SizeText
    {
        get
        {
            var size = FormatSize(SizeBytes);
            return IsFolder ? size : size;
        }
    }

    public string Location => Path.GetDirectoryName(FullPath) ?? "";

    public static string FormatSize(long bytes)
    {
        if (bytes < 0)
        {
            return "-";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }
}