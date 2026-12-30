using PowerTray.Models;
using PowerTray.Services;

namespace PowerTray.ViewModels;

// Dell charge and thermal control: readback, manual picks, and the automation rules
// (power source, power plan, Wi-Fi) that write the BIOS thermal profile.
public sealed partial class MainViewModel
{
    public string DellChargeSetting
    {
        get => _dellChargeSetting;
        private set
        {
            if (SetProperty(ref _dellChargeSetting, value))
            {
                OnPropertyChanged(nameof(FriendlyChargeMode));
                OnPropertyChanged(nameof(ModeChipText));
                NotifyTopCardsChanged();
            }
        }
    }

    public string DellThermalSetting
    {
        get => _dellThermalSetting;
        private set
        {
            if (SetProperty(ref _dellThermalSetting, value))
            {
                OnPropertyChanged(nameof(DellThermalProfileText));
                OnPropertyChanged(nameof(DellThermalButtonToolTip));
                OnPropertyChanged(nameof(OptimizedThermalProfileMenuText));
                OnPropertyChanged(nameof(CoolThermalProfileMenuText));
                OnPropertyChanged(nameof(QuietThermalProfileMenuText));
                OnPropertyChanged(nameof(UltraPerformanceThermalProfileMenuText));
            }
        }
    }

    public Task<CommandResult> RefreshDellChargeAsync() => RefreshDellChargeAsync(allowElevation: true);

    private async Task<CommandResult> RefreshDellChargeAsync(bool allowElevation)
    {
        if (!IsDellChargeModeAvailable)
        {
            DellChargeSetting = "Unavailable";
            return Report(false, "Dell Command | Configure is not configured.");
        }

        CommandResult result = await _cctkService.ShowCurrentAsync(allowElevation);
        DellChargeSetting = result.Success ? CleanCctkOutput(result.StandardOutput) : "Unavailable";
        if (result.Success)
        {
            return Report(true, $"Dell charge mode: {ChargeModeLabel(DellChargeSetting)}.");
        }

        return Report(false, IsAdministratorRequired(result) && !allowElevation
            ? "Dell charge readback requires administrator approval."
            : result.Message);
    }

    public Task RefreshDellThermalAsync() => RefreshDellThermalAsync(retryOnFailure: false, allowElevation: true, useCachedOnFailure: false);

    private async Task RefreshDellThermalAsync(bool retryOnFailure, bool allowElevation, bool useCachedOnFailure)
    {
        if (!IsDellChargeModeAvailable || _settingsService.Current.DellThermalControlMode == DellThermalControlMode.Off)
        {
            DellThermalSetting = "Unavailable";
            return;
        }

        CommandResult result = await _cctkService.ShowThermalManagementAsync(allowElevation);
        if (result.Success)
        {
            SetDellThermalSetting(CleanCctkOutput(result.StandardOutput), cache: true);
            StatusMessage = result.Message;
            return;
        }

        if (IsAdministratorRequired(result) && !allowElevation)
        {
            ApplyDellThermalReadFailure(result, allowElevation, useCachedOnFailure);
            StatusMessage = useCachedOnFailure && !string.IsNullOrWhiteSpace(_settingsService.Current.LastDellThermalSetting)
                ? "Dell thermal readback requires administrator approval. Showing last known value."
                : "Dell thermal readback requires administrator approval.";
            return;
        }

        if (!retryOnFailure)
        {
            ApplyDellThermalReadFailure(result, allowElevation, useCachedOnFailure);
            StatusMessage = result.Message;
            return;
        }

        StatusMessage = $"{result.Message} Retrying Dell thermal read...";
        LogService.Info($"Initial Dell thermal query failed after startup. Retrying. {result.Message}");

        for (int attempt = 1; attempt < DellThermalStartupRetryAttempts; attempt++)
        {
            await Task.Delay(DellThermalStartupRetryDelay);
            if (!IsDellChargeModeAvailable || _settingsService.Current.DellThermalControlMode == DellThermalControlMode.Off)
            {
                return;
            }

            result = await _cctkService.ShowThermalManagementAsync(allowElevation);
            if (result.Success)
            {
                SetDellThermalSetting(CleanCctkOutput(result.StandardOutput), cache: true);
                StatusMessage = result.Message;
                return;
            }

            StatusMessage = $"{result.Message} Retrying Dell thermal read...";
        }

        ApplyDellThermalReadFailure(result, allowElevation, useCachedOnFailure);
        StatusMessage = result.Message;
    }

    public bool IsBatteryPresetActive(BatteryPreset preset) =>
        !IsChargeTopUpActive && ChargeModeLabel(DellChargeSetting) == ChargeModeLabel(FormatPresetChargeSetting(preset));

    public async Task<CommandResult> ApplyBatteryPresetAsync(object? parameter)
    {
        if (!IsDellChargeModeAvailable)
        {
            DellChargeSetting = "Unavailable";
            return Report(false, "Dell Command | Configure is not configured.");
        }

        if (parameter is not BatteryPreset preset)
        {
            if (parameter is string value && Enum.TryParse(value, out BatteryPreset parsed))
            {
                preset = parsed;
            }
            else
            {
                return Report(false, "Unknown battery mode.");
            }
        }

        StatusMessage = "Applying Dell battery setting...";

        CommandResult result = await _cctkService.ApplyPresetAsync(preset);
        if (!result.Success)
        {
            return Report(false, result.Message);
        }

        // A mode picked by hand replaces a pending one-time full charge.
        CancelChargeTopUp();
        DellChargeSetting = FormatPresetChargeSetting(preset);
        CommandResult refresh = await _cctkService.ShowCurrentAsync(allowElevation: true);
        if (!refresh.Success)
        {
            return Report(true, $"{result.Message} Readback unavailable.");
        }

        DellChargeSetting = CleanCctkOutput(refresh.StandardOutput);
        return IsBatteryPresetActive(preset)
            ? Report(true, $"Dell charge mode is now {ChargeModeLabel(DellChargeSetting)}.")
            : Report(false, $"Dell accepted the change but still reports {ChargeModeLabel(DellChargeSetting)}.");
    }

    public bool IsDellThermalProfileActive(DellThermalProfile profile) =>
        DellThermalProfileText.Equals(DellThermalRules.DisplayName(profile), StringComparison.OrdinalIgnoreCase);

    public async Task<CommandResult> ApplyDellThermalProfileAsync(object? parameter, bool saveWifiRule = true)
    {
        if (!IsDellChargeModeAvailable)
        {
            DellThermalSetting = "Unavailable";
            return Report(false, "Dell Command | Configure is not configured.");
        }

        if (parameter is not DellThermalProfile profile)
        {
            if (parameter is string value && Enum.TryParse(value, out DellThermalProfile parsed))
            {
                profile = parsed;
            }
            else
            {
                return Report(false, "Unknown Dell thermal profile.");
            }
        }

        string profileName = DellThermalRules.DisplayName(profile);
        StatusMessage = $"Applying Dell thermal profile: {profileName}...";

        CommandResult result = await _cctkService.ApplyThermalProfileAsync(profile);
        if (!result.Success)
        {
            return Report(false, result.Message);
        }

        string message = $"Dell thermal profile set to {profileName}.";
        StatusMessage = message;
        SaveManualDellThermalProfileForCurrentPowerSource(profile);
        SetDellThermalSetting($"ThermalManagement={profileName}", cache: true);
        CommandResult refresh = await _cctkService.ShowThermalManagementAsync(allowElevation: true);
        if (refresh.Success)
        {
            SetDellThermalSetting(CleanCctkOutput(refresh.StandardOutput), cache: true);
            if (!IsDellThermalProfileActive(profile))
            {
                return Report(false, $"Dell accepted {profileName} but still reports {DellThermalProfileText}.");
            }
        }

        if (saveWifiRule &&
            _settingsService.Current.WindowsThemeAutomationMode == WindowsThemeAutomationMode.WifiNetwork &&
            await _windowsThemeAutomationService.SaveCurrentWifiDellThermalRuleAsync(profile, Battery.IsPluggedIn))
        {
            message = $"{message} Saved for {_windowsThemeAutomationService.CurrentWifiSsid} ({PowerModeTargetText}).";
        }

        return Report(true, message);
    }

    private void WindowsThemeAutomationService_WifiProfileApplied(object? sender, WifiProfileAppliedEventArgs e)
    {
        _ = ApplyWifiProfileAsync(e);
    }

    private async Task ApplyWifiProfileAsync(WifiProfileAppliedEventArgs e)
    {
        // A profile that arrives while another is being applied waits its turn; only the newest one matters.
        _pendingWifiProfile = e;
        if (_isApplyingWifiProfile)
        {
            return;
        }

        _isApplyingWifiProfile = true;
        while (_pendingWifiProfile is { } next)
        {
            _pendingWifiProfile = null;
            await ApplyWifiProfileCoreAsync(next);
        }

        _isApplyingWifiProfile = false;
    }

    private async Task ApplyWifiProfileCoreAsync(WifiProfileAppliedEventArgs e)
    {
        try
        {
            BatteryStatus battery = await Task.Run(() => _batteryService.GetStatus(cachedBatteryHealth: Battery.BatteryHealth));
            Battery = battery;
            BatteryPowerWatts = battery.ChargeRateWatts;

            bool pluggedIn = battery.IsPluggedIn;
            WindowsPowerMode? powerMode = ReadWindowsPowerMode(pluggedIn);
            CurrentWindowsPowerMode = powerMode;
            WindowsPowerMode? profilePowerMode = pluggedIn
                ? e.Rule.PluggedInPowerMode
                : IsSavingBattery ? null : e.Rule.BatteryPowerMode;
            if (profilePowerMode is { } mode && !_appPowerPlan.Waits(pluggedIn, mode))
            {
                await ApplyWindowsPowerModeAsync(mode, saveWifiRule: false);
                powerMode = mode;
            }

            WifiDellThermalAction dellThermalAction = pluggedIn
                ? e.Rule.PluggedInDellThermalAction
                : e.Rule.BatteryDellThermalAction;
            if (dellThermalAction != WifiDellThermalAction.DoNotChange)
            {
                await ApplyWifiDellThermalActionAsync(dellThermalAction, powerMode, e.Ssid);
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to apply Wi-Fi profile.");
            StatusMessage = $"Wi-Fi profile sync failed: {ex.Message}";
        }
    }

    private async Task ApplyWifiDellThermalActionAsync(WifiDellThermalAction action, WindowsPowerMode? powerMode, string ssid)
    {
        if (!IsDellChargeModeAvailable)
        {
            DellThermalSetting = "Unavailable";
            StatusMessage = $"Wi-Fi profile {ssid}: Dell Command | Configure is not configured.";
            return;
        }

        DellThermalProfile? profile = DellThermalRules.ForWifiAction(_settingsService.Current, action, powerMode);
        if (profile is not { } targetProfile)
        {
            StatusMessage = $"Wi-Fi profile {ssid}: Windows power mode is unavailable for Dell thermal sync.";
            return;
        }

        CommandResult result = await _cctkService.EnsureThermalProfileAsync(targetProfile, allowElevation: false);
        string profileName = DellThermalRules.DisplayName(targetProfile);
        if (result.Success)
        {
            SetDellThermalSetting($"ThermalManagement={profileName}", cache: true);
            StatusMessage = $"Wi-Fi profile {ssid}: Dell thermal {profileName}.";
        }
        else
        {
            StatusMessage = $"Wi-Fi profile {ssid}: Dell thermal sync failed: {result.Message}";
        }
    }

    // Null when the power plan does not control the thermal profile.
    private async Task<CommandResult?> SyncDellThermalProfileIfNeededAsync(WindowsPowerMode mode)
    {
        AppSettings settings = _settingsService.Current;
        if (settings.DellThermalControlMode != DellThermalControlMode.SyncWithWindowsPowerPlan || !IsDellChargeModeAvailable)
        {
            return null;
        }

        DellThermalProfile profile = DellThermalRules.ForWindowsPowerMode(settings, mode);

        CommandResult result = await _cctkService.EnsureThermalProfileAsync(profile, allowElevation: true);
        if (!result.Success)
        {
            return new CommandResult { Success = false, Message = $"Dell thermal sync failed: {result.Message}" };
        }

        SetDellThermalSetting($"ThermalManagement={DellThermalRules.DisplayName(profile)}", cache: true);
        return new CommandResult { Success = true, Message = $"Dell thermal: {DellThermalRules.DisplayName(profile)}." };
    }

    private void SyncDellThermalForPowerSourceChangeIfNeeded(bool pluggedIn, WindowsPowerMode? mode)
    {
        bool? previousPluggedIn = _lastObservedPowerSourcePluggedIn;
        _lastObservedPowerSourcePluggedIn = pluggedIn;
        bool shouldApplyInitialManualProfile = previousPluggedIn is null &&
            _settingsService.Current.DellThermalControlMode == DellThermalControlMode.Manual;

        if (!shouldApplyInitialManualProfile && (previousPluggedIn is null || previousPluggedIn == pluggedIn))
        {
            return;
        }

        if (previousPluggedIn is not null && previousPluggedIn != pluggedIn)
        {
            _windowsThemeAutomationService.ApplySettings();
        }

        _ = SyncDellThermalForPowerSourceChangeAsync(pluggedIn, mode);
    }

    private async Task SyncDellThermalForPowerSourceChangeAsync(bool pluggedIn, WindowsPowerMode? mode)
    {
        if (_isSyncingDellThermalForPowerSource)
        {
            return;
        }

        _isSyncingDellThermalForPowerSource = true;
        try
        {
            while (true)
            {
                string source = pluggedIn ? "plugged in" : "on battery";
                StatusMessage = $"Power source changed to {source}. Syncing Dell thermal profile...";
                await ApplyDellThermalProfileForPowerSourceAsync(pluggedIn, mode, allowElevation: false);

                // A sync takes seconds: catch up if the charger was plugged or unplugged meanwhile.
                if (_lastObservedPowerSourcePluggedIn is not { } latest || latest == pluggedIn)
                {
                    break;
                }

                pluggedIn = latest;
                mode = ReadWindowsPowerMode(pluggedIn);
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to sync Dell thermal profile after power source change.");
            StatusMessage = $"Dell thermal sync failed: {ex.Message}";
        }
        finally
        {
            _isSyncingDellThermalForPowerSource = false;
        }
    }

    private async Task ApplyDellThermalProfileForPowerSourceAsync(bool pluggedIn, WindowsPowerMode? mode, bool allowElevation)
    {
        AppSettings settings = _settingsService.Current;
        if (!IsDellChargeModeAvailable || settings.DellThermalControlMode == DellThermalControlMode.Off)
        {
            return;
        }

        DellThermalProfile? profile = DellThermalRules.ForPowerSource(settings, pluggedIn, mode);

        if (profile is not { } targetProfile)
        {
            return;
        }

        CommandResult result = await _cctkService.EnsureThermalProfileAsync(targetProfile, allowElevation);
        string profileName = DellThermalRules.DisplayName(targetProfile);
        if (result.Success)
        {
            SetDellThermalSetting($"ThermalManagement={profileName}", cache: true);
            StatusMessage = $"{StatusMessage} Dell thermal: {profileName}.";
        }
        else
        {
            StatusMessage = $"{StatusMessage} Dell thermal sync failed: {result.Message}";
        }
    }

    private void SaveManualDellThermalProfileForCurrentPowerSource(DellThermalProfile profile)
    {
        AppSettings settings = _settingsService.Current;
        if (settings.DellThermalControlMode != DellThermalControlMode.Manual)
        {
            return;
        }

        if (Battery.IsPluggedIn)
        {
            settings.ManualPluggedInThermalProfile = profile;
        }
        else
        {
            settings.ManualBatteryThermalProfile = profile;
        }

        _settingsService.Save(settings);
    }

    private static string CleanCctkOutput(string output)
    {
        string cleaned = output.Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "No output from cctk.exe" : cleaned;
    }

    private void SetDellThermalSetting(string value, bool cache)
    {
        DellThermalSetting = value;
        if (!cache || IsUnknownOrUnavailable(value) || value.Equals("Admin required", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settingsService.Current.LastDellThermalSetting = value;
        _settingsService.Save(_settingsService.Current);
    }

    private void ApplyDellThermalReadFailure(CommandResult result, bool allowElevation, bool useCachedOnFailure)
    {
        if (useCachedOnFailure && !string.IsNullOrWhiteSpace(_settingsService.Current.LastDellThermalSetting))
        {
            DellThermalSetting = _settingsService.Current.LastDellThermalSetting;
            return;
        }

        DellThermalSetting = IsAdministratorRequired(result) && !allowElevation
            ? "Admin required"
            : "Unavailable";
    }

    private static bool IsAdministratorRequired(CommandResult result) =>
        result.ExitCode == 95 ||
        result.Message.Contains("admin/root", StringComparison.OrdinalIgnoreCase) ||
        result.Message.Contains("administrator", StringComparison.OrdinalIgnoreCase);

    private void NotifyDellThermalSettingsChanged()
    {
        OnPropertyChanged(nameof(IsDellThermalControlVisible));
        OnPropertyChanged(nameof(IsDellThermalManualVisible));
        OnPropertyChanged(nameof(IsDellThermalSyncVisible));
        OnPropertyChanged(nameof(DellThermalProfileText));
        OnPropertyChanged(nameof(DellThermalButtonToolTip));
        OnPropertyChanged(nameof(OptimizedThermalProfileMenuText));
        OnPropertyChanged(nameof(CoolThermalProfileMenuText));
        OnPropertyChanged(nameof(QuietThermalProfileMenuText));
        OnPropertyChanged(nameof(UltraPerformanceThermalProfileMenuText));
    }

    private string FormatFriendlyChargeMode(string raw)
    {
        if (DellChargeRules.TryParseCustomRange(raw, out int start, out int stop))
        {
            string range = $"{start}-{stop}";
            if (start == _settingsService.Current.HealthStart && stop == _settingsService.Current.HealthStop)
            {
                return $"Mode: Battery Health ({range})";
            }

            if (start == _settingsService.Current.BalancedStart && stop == _settingsService.Current.BalancedStop)
            {
                return $"Mode: Balanced ({range})";
            }

            return $"Mode: Dell custom ({range})";
        }

        if (raw.Contains("Standard", StringComparison.OrdinalIgnoreCase))
        {
            string restoreMode = _settingsService.Current.ChargeTopUpRestoreMode;
            return string.IsNullOrEmpty(restoreMode)
                ? "Mode: Standard"
                : $"Mode: Full once, then {ChargeModeLabel(restoreMode)}";
        }

        if (raw.Contains("PrimAcUse", StringComparison.OrdinalIgnoreCase))
        {
            return "Mode: Primarily AC Use";
        }

        if (raw.Contains("Adaptive", StringComparison.OrdinalIgnoreCase))
        {
            return "Mode: Adaptive";
        }

        if (raw.Equals("Unavailable", StringComparison.OrdinalIgnoreCase) || raw.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return "Mode: Unavailable";
        }

        return "Mode: Dell custom";
    }

    private string ChargeModeLabel(string raw) => FormatFriendlyChargeMode(raw)["Mode: ".Length..];

    private string FormatPresetChargeSetting(BatteryPreset preset) => preset switch
    {
        BatteryPreset.Health => $"Custom:{_settingsService.Current.HealthStart}-{_settingsService.Current.HealthStop}",
        BatteryPreset.Balanced => $"Custom:{_settingsService.Current.BalancedStart}-{_settingsService.Current.BalancedStop}",
        BatteryPreset.Standard => "Standard",
        BatteryPreset.PrimarilyAcUse => "PrimAcUse",
        BatteryPreset.Adaptive => "Adaptive",
        _ => "Unknown"
    };

    private string FormatDellThermalProfileMenuText(DellThermalProfile profile)
    {
        string prefix = IsDellThermalProfileActive(profile) ? "✓ " : string.Empty;
        return prefix + DellThermalRules.DisplayName(profile);
    }
}
