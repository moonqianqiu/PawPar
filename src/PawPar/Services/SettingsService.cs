using System.IO;
using System.Text.Json;

namespace PawPar.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    public string LastDirectory { get; set; } = "";
    public int Redundancy { get; set; } = 10;
    public int BlockSizeIndex { get; set; } = 0;
    public int RecoveryFileCount { get; set; } = 0;
}

public static class SettingsService
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PawPar");

    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath).TrimStart('\uFEFF');
                return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            }
        }
        catch
        {
            // Corrupt or unreadable settings: start with defaults.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // Saving settings is best-effort.
        }
    }
}