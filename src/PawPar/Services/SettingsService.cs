using System.IO;
using System.Text.Json;

namespace PawPar.Services;

public sealed class AppSettings
{
    public const int CurrentVersion = 4;
    public const int DefaultRecoveryFileCount = 0; // 0 = automatic

    public int SettingsVersion { get; set; }
    public string Theme { get; set; } = "System";
    public string LastDirectory { get; set; } = "";
    public int Redundancy { get; set; } = 10;
    public int BlockSizeIndex { get; set; } = 0;
    public int RecoveryFileCount { get; set; } = DefaultRecoveryFileCount;
    public string Language { get; set; } = "zh";
    public bool CleanupBackups { get; set; }
    public bool CleanupRecoveryVolumes { get; set; }
    public bool CleanupUseRecycleBin { get; set; }
    public bool VerifyAutoRepair { get; set; }
    public bool VerifyAfterRepair { get; set; }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string? _settingsDirectory;

    /// <summary>
    /// Portable mode: keep settings.json beside PawPar.exe.
    /// Falls back to %APPDATA%\PawPar only when the program directory is read-only.
    /// </summary>
    public static string SettingsDirectory => _settingsDirectory ??= ResolveDirectory();

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    private static string ResolveDirectory()
    {
        var exeDirectory = AppContext.BaseDirectory;
        var besideSettings = Path.Combine(exeDirectory, "settings.json");

        // If a settings file already lives beside the executable, always use it.
        if (File.Exists(besideSettings))
        {
            return exeDirectory;
        }

        try
        {
            var probe = Path.Combine(exeDirectory, ".pawpar-write-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                File.WriteAllText(probe, "");
                return exeDirectory;
            }
            finally
            {
                try
                {
                    File.Delete(probe);
                }
                catch
                {
                    // Best-effort probe cleanup.
                }
            }
        }
        catch
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PawPar");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsPath;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path).TrimStart('\uFEFF');
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                if (settings.SettingsVersion < AppSettings.CurrentVersion)
                {
                    // Version 2 defaulted to 4 recovery files. Version 3 uses 0 = automatic
                    // and migrates the previous default value to automatic mode.
                    if (settings.SettingsVersion < 3 && settings.RecoveryFileCount == 4)
                    {
                        settings.RecoveryFileCount = AppSettings.DefaultRecoveryFileCount;
                    }

                    settings.SettingsVersion = AppSettings.CurrentVersion;
                }

                if (settings.RecoveryFileCount is < 0 or > 31)
                {
                    settings.RecoveryFileCount = AppSettings.DefaultRecoveryFileCount;
                }

                return settings;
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
        string? tempPath = null;
        try
        {
            var directory = SettingsDirectory;
            Directory.CreateDirectory(directory);
            settings.SettingsVersion = AppSettings.CurrentVersion;
            var path = SettingsPath;
            tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, Options));
            File.Move(tempPath, path, overwrite: true);
            tempPath = null;
        }
        catch
        {
            // Saving settings is best-effort; keep the previous settings file intact.
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Ignore cleanup failures.
                }
            }
        }
    }
}