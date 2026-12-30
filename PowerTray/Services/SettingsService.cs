using System.IO;
using System.Text.Json;
using PowerTray.Models;

namespace PowerTray.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private bool _loadFailed;

    public SettingsService(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(LogService.AppDataRoot, "settings.json");
    }

    public string SettingsPath { get; }

    public AppSettings Current { get; private set; } = new();

    public AppSettings Load()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            if (File.Exists(SettingsPath))
            {
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, $"Failed to load settings from {SettingsPath}; using defaults.");
            Current = new AppSettings();
            _loadFailed = true;
        }

        if (string.IsNullOrWhiteSpace(Current.CctkPath))
        {
            Current.CctkPath = CctkService.FindDefaultCctkPath() ?? string.Empty;
        }

        Current.SensorSampleIntervalSeconds = Math.Clamp(Current.SensorSampleIntervalSeconds, 1, 60);
        Current.ScreenDimmerLevel = Math.Clamp(Current.ScreenDimmerLevel, 0, 90);
        Current.WindowsThemeWifiRules ??= [];
        ApplyFeatureLogging(Current);
        return Current;
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            settings.SensorSampleIntervalSeconds = Math.Clamp(settings.SensorSampleIntervalSeconds, 1, 60);
            settings.ScreenDimmerLevel = Math.Clamp(settings.ScreenDimmerLevel, 0, 90);
            settings.WindowsThemeWifiRules ??= [];
            Current = settings;
            ApplyFeatureLogging(Current);
            if (_loadFailed && File.Exists(SettingsPath))
            {
                // The defaults are about to replace a file that could not be read: keep it. If the copy fails, nothing is overwritten.
                File.Copy(SettingsPath, SettingsPath + ".bad", overwrite: true);
            }

            _loadFailed = false;
            WriteAllTextAtomic(SettingsPath, JsonSerializer.Serialize(Current, JsonOptions));
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to save settings.");
            throw;
        }
    }

    // Write a temp file, flush it to disk, then swap it in: a power cut never leaves a cut-off file.
    public static void WriteAllTextAtomic(string path, string contents)
    {
        string tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(contents);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        // A virus scanner or backup may look at the old file right now: it lets go soon.
        for (int triesLeft = 5; ; triesLeft--)
        {
            try
            {
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (triesLeft > 0 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(40);
            }
        }
    }

    private static void ApplyFeatureLogging(AppSettings settings)
    {
        LogService.ConfigureFeatureLogging(
            settings.ShowBatteryWattsTile,
            settings.ShowCpuGpuUsageTile,
            settings.ShowBatteryUsageSection);
    }
}
