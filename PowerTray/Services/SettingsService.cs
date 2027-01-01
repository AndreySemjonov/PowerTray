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

    // Nothing was ever saved here.
    public bool IsNew { get; private set; }

    public AppSettings Current { get; private set; } = new();

    public AppSettings Load()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            IsNew = !File.Exists(SettingsPath);
            if (!IsNew)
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

        Repair(Current);
        ApplyFeatureLogging(Current);
        return Current;
    }

    // Files can be changed by hand.
    private static void Repair(AppSettings settings)
    {
        settings.SensorSampleIntervalSeconds = Math.Clamp(settings.SensorSampleIntervalSeconds, 1, 60);
        settings.ScreenDimmerLevel = Math.Clamp(settings.ScreenDimmerLevel, 0, 90);
        settings.DimmerLightLevel = Math.Clamp(settings.DimmerLightLevel, 0, 50);
        settings.Modes = (settings.Modes ?? []).Where(mode => mode is { Name.Length: > 0, SlowApps: not null, Wifi: not null, Keys: not null }).DistinctBy(mode => mode.Name).ToList();
        settings.FullDrives ??= [];
        settings.Shortcuts = (settings.Shortcuts ?? []).Where(shortcut => shortcut is { Keys: not null }).ToList();
        settings.DimmerEveningLevel = Math.Clamp(settings.DimmerEveningLevel, 5, 90);
        settings.DimmerEveningStart = Math.Clamp(settings.DimmerEveningStart, 0, 24 * 60 - 1);
        settings.DimmerEveningEnd = Math.Clamp(settings.DimmerEveningEnd, 0, 24 * 60 - 1);
        settings.DimmerEveningMinutes = Math.Clamp(settings.DimmerEveningMinutes, 0, 240);
        settings.DimmerAwayMinutes = Math.Clamp(settings.DimmerAwayMinutes, 0, 60);
        settings.WindowsThemeWifiRules ??= [];
        settings.CardOrder ??= [];
        settings.EfficiencyModeAppsOnBattery ??= [];
        settings.AppRules ??= [];
        settings.AppTestResults ??= [];
        settings.HeldCpuBoost ??= [];
        settings.HeldScreenSaving ??= [];
        settings.PowerChoices = (settings.PowerChoices ?? []).Where(choice => choice is { Value: >= 0 } && Enum.IsDefined(choice.Control)).DistinctBy(choice => (choice.Control, choice.PluggedIn)).ToList();
        settings.HeldPower = (settings.HeldPower ?? []).Where(held => held.Value is not null).ToDictionary();
        settings.FeaturesOff = (settings.FeaturesOff ?? []).Where(Enum.IsDefined).Distinct().ToList();
        if (settings.SettingsVersion < 1)
        {
            // Hidden tiles went on working by themselves before. Shown again they still do; hidden they would stop without a word.
            settings.SettingsVersion = 1;
            settings.ShowDellControls |= settings.DellThermalControlMode != DellThermalControlMode.Off;
            settings.ShowModes |= settings.Modes.Exists(mode => mode.Wifi.Length > 0 || mode.Keys.Length > 0);
            settings.ShowSaveBattery |= settings.SaveBatteryBelowPercent > 0;
            settings.ShowCpuBoost |= settings.NoCpuBoostOnBattery || settings.NoCpuBoostOnCharger;
        }
    }

    // The settings for another PC, without what belongs only to this one.
    public void Export(string path)
    {
        AppSettings copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(Current, JsonOptions), JsonOptions)!;
        KeepOwn(copy, new AppSettings());
        WriteAllTextAtomic(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    // Reads such a file without saving it. What belongs to this PC stays as it is.
    public AppSettings Import(string path)
    {
        string text = File.ReadAllText(path);
        using (JsonDocument file = JsonDocument.Parse(text))
        {
            if (file.RootElement.ValueKind != JsonValueKind.Object || !file.RootElement.TryGetProperty("healthStart", out _))
            {
                throw new JsonException("It holds no settings of PowerTray.");
            }
        }

        AppSettings settings = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions)!;
        KeepOwn(settings, Current);
        Repair(settings);
        return settings;
    }

    // Secrets, paths, measurements, window places, and everything PowerTray only remembers to put it back later. The recovery script too: a file from elsewhere must not make PowerTray run something.
    private static void KeepOwn(AppSettings settings, AppSettings own)
    {
        settings.UseBiosSetupPassword = own.UseBiosSetupPassword;
        settings.EncryptedBiosSetupPassword = own.EncryptedBiosSetupPassword;
        settings.CctkPath = own.CctkPath;
        settings.EnableHwinfoPersonalRecoveryScript = own.EnableHwinfoPersonalRecoveryScript;
        settings.HwinfoPersonalRecoveryScriptPath = own.HwinfoPersonalRecoveryScriptPath;
        settings.AppTestResults = own.AppTestResults;
        settings.CpuTestText = own.CpuTestText;
        settings.DashboardPlace = own.DashboardPlace;
        settings.DashboardView = own.DashboardView;
        settings.SmallWindowPlace = own.SmallWindowPlace;
        settings.IsSmallWindowOpen = own.IsSmallWindowOpen;
        settings.LastDellThermalSetting = own.LastDellThermalSetting;
        settings.LastWeeklyReport = own.LastWeeklyReport;
        settings.LastBatteryChange = own.LastBatteryChange;
        settings.LastUpdateCheck = own.LastUpdateCheck;
        settings.LearnReminderShown = own.LearnReminderShown;
        settings.ScreenDimmerLevel = own.ScreenDimmerLevel;
        settings.ScreenDimmerLastLevel = own.ScreenDimmerLastLevel;
        settings.IsDimmerScreenFirst = own.IsDimmerScreenFirst;
        settings.DimmerLightLevel = own.DimmerLightLevel;
        settings.DimmerLevelBeforeEvening = own.DimmerLevelBeforeEvening;
        settings.BeforeAppPlan = own.BeforeAppPlan;
        settings.BeforeSavingBattery = own.BeforeSavingBattery;
        settings.BeforeMode = own.BeforeMode;
        settings.BrightnessBeforeLesson = own.BrightnessBeforeLesson;
        settings.BrightnessToPutBack = own.BrightnessToPutBack;
        settings.ChargeTopUpRestoreMode = own.ChargeTopUpRestoreMode;
        settings.FullChargeBy = own.FullChargeBy;
        settings.WakeTasksTurnedOff = own.WakeTasksTurnedOff;
        settings.DimmerLevelOnBattery = own.DimmerLevelOnBattery;
        settings.DimmerLevelOnCharger = own.DimmerLevelOnCharger;
        settings.DimmerPluggedIn = own.DimmerPluggedIn;
        settings.DimmerColors = own.DimmerColors;
        settings.DimmerColorsBeforeEvening = own.DimmerColorsBeforeEvening;
        settings.DimmerFadeLevel = own.DimmerFadeLevel;
        settings.IsDimmerAway = own.IsDimmerAway;
        settings.LastNightReport = own.LastNightReport;
        settings.DriveProblem = own.DriveProblem;
        settings.FullDrives = own.FullDrives;
        settings.HeldCpuBoost = own.HeldCpuBoost;
        settings.HeldScreenSaving = own.HeldScreenSaving;
        settings.HeldPower = own.HeldPower;
        settings.DevicesOff = own.DevicesOff;
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            Repair(settings);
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
