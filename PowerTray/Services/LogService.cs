using System.IO;

namespace PowerTray.Services;

public enum LogFeature
{
    BatteryWatts,
    CpuGpuUsage,
    BatteryUsage
}

public static class LogService
{
    private const string AppDataFolderName = "PowerTray";
    private const long MaxLogBytes = 5 * 1024 * 1024;
    private static readonly object FeatureSync = new();
    private static readonly object WriteSync = new();
    private static readonly Dictionary<string, (string Key, DateTimeOffset At)> LastStatusBySlot = [];
    private static readonly Dictionary<LogFeature, bool> FeatureLoggingEnabled = new()
    {
        [LogFeature.BatteryWatts] = true,
        [LogFeature.CpuGpuUsage] = true,
        [LogFeature.BatteryUsage] = true
    };

    // Settable so the checks can keep their files and log lines out of the user's real data.
    public static string AppDataRoot { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppDataFolderName);

    public static string LogPath => Path.Combine(AppDataRoot, "logs", "app.log");

    public static void ConfigureFeatureLogging(bool batteryWatts, bool cpuGpuUsage, bool batteryUsage)
    {
        lock (FeatureSync)
        {
            FeatureLoggingEnabled[LogFeature.BatteryWatts] = batteryWatts;
            FeatureLoggingEnabled[LogFeature.CpuGpuUsage] = cpuGpuUsage;
            FeatureLoggingEnabled[LogFeature.BatteryUsage] = batteryUsage;
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void FeatureInfo(LogFeature feature, string message)
    {
        if (IsFeatureLoggingEnabled(feature))
        {
            Info(message);
        }
    }

    public static void FeatureInfoAny(IReadOnlyCollection<LogFeature> features, string message)
    {
        if (IsAnyFeatureLoggingEnabled(features))
        {
            Info(message);
        }
    }

    // Repeating status (sensor diagnostics): log once, then only when it changes or an hour has passed.
    // Numbers are ignored when comparing, so changing readings do not count as a change.
    public static bool FeatureInfoOnChange(IReadOnlyCollection<LogFeature> features, string slot, string status, string message)
    {
        string key = System.Text.RegularExpressions.Regex.Replace(status, @"-?\d[\d.,]*", "#");
        DateTimeOffset now = DateTimeOffset.Now;
        lock (FeatureSync)
        {
            if (LastStatusBySlot.TryGetValue(slot, out (string Key, DateTimeOffset At) last) &&
                last.Key == key && now - last.At < TimeSpan.FromHours(1))
            {
                return false;
            }

            LastStatusBySlot[slot] = (key, now);
        }

        FeatureInfoAny(features, message);
        return true;
    }

    public static void Error(Exception exception, string message) =>
        Write("ERROR", $"{message}{Environment.NewLine}{exception}");

    public static void FeatureError(LogFeature feature, Exception exception, string message)
    {
        if (IsFeatureLoggingEnabled(feature))
        {
            Error(exception, message);
        }
    }

    public static void FeatureErrorAny(IReadOnlyCollection<LogFeature> features, Exception exception, string message)
    {
        if (IsAnyFeatureLoggingEnabled(features))
        {
            Error(exception, message);
        }
    }

    public static void Error(string message) => Write("ERROR", message);

    private static bool IsFeatureLoggingEnabled(LogFeature feature)
    {
        lock (FeatureSync)
        {
            return FeatureLoggingEnabled.GetValueOrDefault(feature, true);
        }
    }

    private static bool IsAnyFeatureLoggingEnabled(IReadOnlyCollection<LogFeature> features)
    {
        lock (FeatureSync)
        {
            return features.Any(feature => FeatureLoggingEnabled.GetValueOrDefault(feature, true));
        }
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (WriteSync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                // Keep at most two files: app.log and the previous app.log.1.
                if (new FileInfo(LogPath) is { Exists: true, Length: > MaxLogBytes })
                {
                    File.Move(LogPath, LogPath + ".1", overwrite: true);
                }

                File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never bring down the tray utility.
        }
    }

}
