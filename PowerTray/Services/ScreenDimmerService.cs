using System.Management;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PowerTray.Models;
using WinForms = System.Windows.Forms;

namespace PowerTray.Services;

public sealed class ScreenDimmerService : IDisposable
{
    private const double MaximumDimLevel = 90;
    private const double DimStep = 5;
    // Up to here the dimmer lowers the brightness of the screen, from 100 to 0%.
    public const double ScreenPart = 50;
    private const double OverlayPerLevel = MaximumDimLevel / (MaximumDimLevel - ScreenPart);
    private const double DarkLevel = 70;
    private const int BrightnessTolerance = 2;
    private const int SmallestStep = 8;
    private const double GlideShare = 0.25; // Of what is left, 66 times a second: about a third of a second in all.
    private static readonly TimeSpan BrightnessSettles = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan PowerChangeLasts = TimeSpan.FromSeconds(5);
    // Long enough to be chosen, not only passed while dragging.
    private static readonly TimeSpan LevelIsChosen = TimeSpan.FromSeconds(3);
    private const int BrightnessMinimumThreshold = 10;
    private const int WmInput = 0x00FF;
    private const int WmHotKey = 0x0312;
    private const int VkDown = 0x28;
    private const int VkUp = 0x26;
    private const int VkF7 = 0x76;
    private const int VkF8 = 0x77;
    private const int ModAlt = 0x0001;
    private const int ModControl = 0x0002;
    private const int HotKeyDimmerDown = 5103;
    private const int HotKeyDimmerUp = 5104;
    private const int HotKeyDimmerF7Down = 5105;
    private const int HotKeyDimmerF8Up = 5106;
    private const int RidInput = 0x10000003;
    private const int RidevInputSink = 0x00000100;
    private const ushort HidUsagePageConsumer = 0x000C;
    private const ushort HidUsageConsumerControl = 0x0001;
    private const ushort HidUsageBrightnessIncrement = 0x006F;
    private const ushort HidUsageBrightnessDecrement = 0x0070;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private static readonly nint HwndTopmost = new(-1);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private readonly SettingsService _settingsService;
    private readonly List<DimmerOverlayWindow> _overlays = [];
    private readonly DispatcherTimer _topmostTimer;
    private static readonly TimeSpan OverlayCheck = TimeSpan.FromMilliseconds(400), EffectCheck = TimeSpan.FromSeconds(2), AwayCheck = TimeSpan.FromSeconds(5), BackCheck = TimeSpan.FromMilliseconds(200);
    private DimmerColors _eveningColors;
    private HwndSource? _rawInputSource;
    private bool _rawInputRegistered;
    private readonly DispatcherTimer _scheduleTimer;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _followTimer = new();
    private readonly Func<double?>? _readBrightness;
    private readonly Func<int, bool>? _setBrightness;
    private readonly Func<bool> _readPluggedIn;
    private readonly Func<float[], bool>? _showPicture;
    private readonly Func<TimeSpan>? _readIdle;
    private readonly DispatcherTimer _glideTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly DispatcherTimer _awayTimer = new() { Interval = AwayCheck };
    // A field, so that the checks can choose the time.
    private Func<DateTime> _now = () => DateTime.Now;
    private float[] _shown = ScreenColorEffect.None, _wanted = ScreenColorEffect.None;
    private double _wantedOverlay;
    private bool _isRefused, _isAway, _colorsFade;
    private DateTime _fadedAt = DateTime.Now, _neededAt;
    private int _eveningLevel;
    private int _wantedBrightness;
    private bool _isWriting, _hasNoScreen, _hasFollowed;
    private volatile int _acceptedBrightness = -1;
    private bool? _pluggedIn;
    private DateTime _powerChangedAt, _levelSince;
    private bool _disposed;

    // Without the two functions for the brightness the dimmer leaves the screen itself alone and only makes the picture darker.
    // showPicture does that with a color matrix; without it, or when it says no, a black window over everything does. That one cannot reach the mouse pointer and Alt+Tab, and has no colors.
    // readIdle tells how long nobody used the PC, zero while a program needs the screen. Without it the screen never gets dark for that.
    public ScreenDimmerService(SettingsService settingsService, Func<double?>? readBrightness = null, Func<int, bool>? setBrightness = null, Func<bool>? readPluggedIn = null, Func<float[], bool>? showPicture = null, Func<TimeSpan>? readIdle = null)
    {
        _settingsService = settingsService;
        (_readBrightness, _setBrightness) = (readBrightness, setBrightness);
        _readPluggedIn = readPluggedIn ?? (() => WinForms.SystemInformation.PowerStatus.PowerLineStatus == WinForms.PowerLineStatus.Online);
        _saveTimer.Tick += (_, _) => SaveNow();
        _followTimer.Tick += (_, _) => FollowNow();
        (_showPicture, _readIdle) = (showPicture, readIdle);
        _glideTimer.Tick += (_, _) => Glide();
        _awayTimer.Tick += (_, _) => CheckAway();
        _topmostTimer = new DispatcherTimer();
        _topmostTimer.Tick += TopmostTimer_Tick;
        _scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _scheduleTimer.Tick += (_, _) => FollowSchedule();
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
    }

    public event EventHandler? StateChanged;

    public bool IsFeatureEnabled => _settingsService.Current.EnableScreenDimmer;
    public bool ExtendBrightnessKeys => _settingsService.Current.ExtendBrightnessKeysWithDimmer;
    public double DimLevel => Math.Clamp(_settingsService.Current.ScreenDimmerLevel, 0, MaximumDimLevel);
    // The first part of the scale is the brightness of the screen.
    public bool LowersScreen => _settingsService.Current.IsDimmerScreenFirst;
    public double OverlayLevel => DarkerPicture(DimLevel);
    public DimmerColors Colors => _settingsService.Current.DimmerColors;
    // Nobody is there: darker than the level says, until somebody comes back.
    public bool IsAway => _isAway;
    // What the screen has again when somebody comes back.
    public double? BrightnessAfterAway => _isAway && LowersScreen ? BrightnessFor(DimLevel) : null;
    private double ShownLevel => _isAway ? Math.Max(DimLevel, DarkLevel) : DimLevel;
    private double DarkerPicture(double level) => LowersScreen ? Math.Max(0, level - ScreenPart) * OverlayPerLevel : level;
    public bool IsDimming => IsFeatureEnabled && OverlayLevel > 0.1;
    public string StatusText => !IsFeatureEnabled ? "Screen dimmer is disabled in Settings."
        : (IsDimming || Colors != DimmerColors.Normal) && PausedFor is { } app ? $"Off while {app} is in front."
        : $"{(IsDimming ? $"{(LowersScreen ? "Screen at its lowest, and the picture darker by" : "Screen dimmed by")} {OverlayLevel:N0}%." : LowersScreen ? $"Screen brightness {BrightnessFor(DimLevel)}%." : "Screen dimmer is ready.")}{ColorText}{(_settingsService.Current.EnableDimmerSchedule ? $" By itself from {TimeText(_settingsService.Current.DimmerEveningStart)} to {TimeText(_settingsService.Current.DimmerEveningEnd)}." : "")}";

    private string ColorText => Colors == DimmerColors.Normal ? string.Empty
        : _isRefused ? " No other colors now: the Magnifier, a color filter or another program uses them." : Colors == DimmerColors.Warm ? " Warm colors." : " Grey picture.";

    // The app in front that is not to be dimmed. The level stays as it is meanwhile.
    public string? PausedFor
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                UpdateDimming();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public static string TimeText(int minuteOfDay) => TimeOnly.MinValue.AddMinutes(minuteOfDay).ToString("HH:mm");

    // Over midnight as well.
    public static bool IsEvening(int minuteOfDay, int start, int end) => start <= end ? minuteOfDay >= start && minuteOfDay < end : minuteOfDay >= start || minuteOfDay < end;

    // Changes the level and the colors only in the evening and in the morning, so what the user sets in between stays.
    private void FollowSchedule()
    {
        AppSettings settings = _settingsService.Current;
        bool isEvening = IsFeatureEnabled && settings.EnableDimmerSchedule && IsEvening((int)_now().TimeOfDay.TotalMinutes, settings.DimmerEveningStart, settings.DimmerEveningEnd);
        bool isOtherLevel = isEvening && _eveningLevel > 0 && _eveningLevel != settings.DimmerEveningLevel;
        bool isOtherColor = isEvening && _eveningLevel > 0 && _eveningColors != settings.DimmerEveningColors;
        (_eveningLevel, _eveningColors) = (isEvening ? settings.DimmerEveningLevel : 0, settings.DimmerEveningColors);
        if (isEvening == (settings.DimmerLevelBeforeEvening is not null))
        {
            if (isOtherLevel)
            {
                SetDimLevel(settings.DimmerEveningLevel);
            }

            if (isOtherColor)
            {
                SetColors(settings.DimmerEveningColors);
            }

            if (isEvening)
            {
                GetDarker();
            }

            return;
        }

        if (isEvening)
        {
            (settings.DimmerLevelBeforeEvening, settings.DimmerColorsBeforeEvening, settings.DimmerFadeLevel) = (DimLevel, Colors, DimLevel);
            if (settings.DimmerEveningColors != DimmerColors.Normal)
            {
                (settings.DimmerColors, _colorsFade) = (settings.DimmerEveningColors, true);
            }

            _fadedAt = _now();
            GetDarker();
        }
        else
        {
            settings.ScreenDimmerLevel = settings.DimmerLevelBeforeEvening!.Value;
            settings.DimmerColors = settings.DimmerColorsBeforeEvening ?? Colors;
            (settings.DimmerLevelBeforeEvening, settings.DimmerColorsBeforeEvening, settings.DimmerFadeLevel) = (null, null, null);
        }

        WriteBrightness();
        SaveAndApply();
    }

    // One step on the way to the level of the evening, by the time that is left.
    private void GetDarker()
    {
        AppSettings settings = _settingsService.Current;
        double since = SinceEvening, left = settings.DimmerEveningMinutes - since, passed = Math.Max(0, (_now() - _fadedAt).TotalMinutes);
        _fadedAt = _now();
        bool hadColors = _colorsFade;
        _colorsFade &= left > 0;
        if (settings.DimmerFadeLevel is { } reached && Math.Abs(reached - DimLevel) < 0.5)
        {
            double target = Math.Max(DimLevel, settings.DimmerEveningLevel);
            settings.ScreenDimmerLevel = left <= 0 ? target : DimLevel + (target - DimLevel) * passed / (passed + left);
            settings.DimmerFadeLevel = left <= 0 ? null : DimLevel;
            WriteBrightness();
            StateChanged?.Invoke(this, EventArgs.Empty);
            _saveTimer.Stop();
            _saveTimer.Start();
        }
        else
        {
            settings.DimmerFadeLevel = null; // The user has chosen.
            if (!hadColors)
            {
                return;
            }
        }

        UpdateDimming();
    }

    private double SinceEvening => (_now().TimeOfDay.TotalMinutes - _settingsService.Current.DimmerEveningStart + 24 * 60) % (24 * 60);

    public void SetColors(DimmerColors colors)
    {
        if (!IsFeatureEnabled || colors == Colors)
        {
            return;
        }

        _settingsService.Current.DimmerColors = colors;
        _colorsFade = false;
        UpdateDimming();
        StateChanged?.Invoke(this, EventArgs.Empty);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // The screen was off and is on again, also after sleep: whoever is there now has the whole time again.
    public void ComeBack()
    {
        _neededAt = DateTime.UtcNow;
        CheckAway();
    }

    // Dark on battery when nobody is there.
    private void CheckAway()
    {
        if (_disposed || _readIdle is not { } readIdle)
        {
            return;
        }

        TimeSpan idle = readIdle(), wait = TimeSpan.FromMinutes(_settingsService.Current.DimmerAwayMinutes);
        bool isOff = LowersScreen && _readBrightness?.Invoke() is null, mayBe = IsFeatureEnabled && wait > TimeSpan.Zero && !_readPluggedIn();
        if (idle == TimeSpan.Zero || isOff || !mayBe)
        {
            _neededAt = DateTime.UtcNow; // After a film or a screen that was off the time starts again.
        }

        if (!isOff) // Its brightness cannot be set now.
        {
            SetAway(mayBe && idle >= wait && DateTime.UtcNow - _neededAt >= wait);
        }

        _awayTimer.Interval = _isAway && !isOff ? BackCheck : AwayCheck;
    }

    private void SetAway(bool isAway)
    {
        if (_isAway == isAway)
        {
            return;
        }

        _isAway = isAway;
        _settingsService.Current.IsDimmerAway = isAway;
        SaveNow();
        WriteBrightness();
        UpdateDimming();
    }

    public static int BrightnessFor(double level) => (int)Math.Round(100 - Math.Clamp(level, 0, ScreenPart) * 100 / ScreenPart);

    // The saved levels in the other scale, so that the screen looks the same as before.
    public static void ChangeScale(AppSettings settings, bool screenFirst, double brightness)
    {
        if (settings.IsDimmerScreenFirst == screenFirst)
        {
            return;
        }

        settings.IsDimmerScreenFirst = screenFirst;
        settings.ScreenDimmerLevel = Convert(settings.ScreenDimmerLevel);
        settings.DimmerLevelBeforeEvening = settings.DimmerLevelBeforeEvening is { } before ? Convert(before) : null;
        settings.DimmerLevelOnBattery = settings.DimmerLevelOnBattery is { } battery ? Convert(battery) : null;
        settings.DimmerLevelOnCharger = settings.DimmerLevelOnCharger is { } charger ? Convert(charger) : null;
        settings.ScreenDimmerLastLevel = screenFirst ? ScreenPart + settings.ScreenDimmerLastLevel / OverlayPerLevel : Math.Max(0, settings.ScreenDimmerLastLevel - ScreenPart) * OverlayPerLevel;

        double Convert(double level)
        {
            if (!screenFirst)
            {
                return Math.Max(0, level - ScreenPart) * OverlayPerLevel;
            }

            double seen = brightness * (100 - level) / 100;
            return seen < 1 ? ScreenPart + level / OverlayPerLevel : (100 - seen) * ScreenPart / 100;
        }
    }

    // Call it when Windows reports another brightness: the keys, the settings of Windows or "Save battery" move the dimmer too.
    public void FollowScreen()
    {
        _hasNoScreen = false; // It is there again.
        FollowSoon();
    }

    private void FollowSoon()
    {
        if (!_disposed && !_isWriting && !_followTimer.IsEnabled)
        {
            _followTimer.Interval = TimeSpan.FromMilliseconds(250);
            _followTimer.Start();
        }
    }

    // PowerTray itself sets this brightness, so the dimmer goes along with it. On any thread.
    public void AcceptBrightness(int percent) => _acceptedBrightness = percent;

    private void FollowNow()
    {
        _followTimer.Stop();
        if (_disposed || !IsFeatureEnabled || _readBrightness?.Invoke() is not { } brightness)
        {
            return;
        }

        FollowPower(_readPluggedIn());
        UpdateScale(brightness);
        bool isAccepted = _acceptedBrightness >= 0 && Math.Abs(brightness - _acceptedBrightness) <= BrightnessTolerance;
        bool isStart = !_hasFollowed;
        _hasFollowed = true;
        if (_isWriting || !LowersScreen)
        {
            return;
        }

        if (isStart && _settingsService.Current.IsDimmerAway && !_isAway)
        {
            _settingsService.Current.IsDimmerAway = false; // PowerTray was ended while nobody was there.
            WriteBrightness();
            return;
        }

        if (Math.Abs(brightness - BrightnessFor(ShownLevel)) <= BrightnessTolerance)
        {
            _acceptedBrightness = -1;
            return;
        }

        // With the overlay on, the screen stays at its lowest. Windows has a brightness of its own for the charger, and the keys below the minimum also raise the screen.
        bool isOverlay = DimLevel > ScreenPart, isPowerChange = DateTime.UtcNow - _powerChangedAt < PowerChangeLasts;
        if (!isAccepted && (isOverlay && (isStart || isPowerChange || ExtendBrightnessKeys) || isPowerChange && HasLevelPerPower))
        {
            WriteBrightness();
            return;
        }

        if (_isAway && !isAccepted)
        {
            return;
        }

        _acceptedBrightness = -1;
        _settingsService.Current.ScreenDimmerLevel = (100 - brightness) * ScreenPart / 100;
        _levelSince = DateTime.UtcNow;
        if (_isAway)
        {
            WriteBrightness();
        }

        UpdateDimming();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateScale(double brightness)
    {
        bool screenFirst = _settingsService.Current.DimmerLowersScreenFirst && _setBrightness is not null && !_hasNoScreen;
        if (screenFirst != LowersScreen)
        {
            ChangeScale(_settingsService.Current, screenFirst, brightness);
            WriteBrightness();
            SaveAndApply();
        }
    }

    // In steps that get smaller, so that the eye does not see a jump. Only the last level counts while the slider moves: Windows needs a moment for each one.
    private async void WriteBrightness()
    {
        if (_setBrightness is not { } set || !IsFeatureEnabled || !LowersScreen)
        {
            return;
        }

        _wantedBrightness = BrightnessFor(ShownLevel);
        int? now = (int?)_readBrightness?.Invoke();
        if (_isWriting || !_followTimer.IsEnabled && now == _wantedBrightness)
        {
            return;
        }

        _isWriting = true;
        int written;
        bool isSet;
        do
        {
            int way = _wantedBrightness - (now ?? _wantedBrightness), step = Math.Max(SmallestStep, Math.Abs(way) / 3);
            now = written = _wantedBrightness - way + Math.Clamp(way, -step, step);
            isSet = await Task.Run(() => set(written));
        }
        while (isSet && written != _wantedBrightness && !_disposed);
        _isWriting = false;
        _hasNoScreen = !isSet; // The lid is closed: the other screens have only the overlay.
        if (!_disposed)
        {
            _followTimer.Stop();
            _followTimer.Interval = BrightnessSettles;
            _followTimer.Start();
        }
    }

    // Call it on every change of the charger.
    public void FollowPower(bool pluggedIn)
    {
        if (_pluggedIn == !pluggedIn)
        {
            _powerChangedAt = DateTime.UtcNow;
        }

        _pluggedIn = pluggedIn;
        if (SwitchPower(_settingsService.Current, pluggedIn))
        {
            WriteBrightness();
            SaveAndApply();
        }
    }

    // Keeps the level for the power source that was used until now and brings back the one of the other. True when something changed.
    public static bool SwitchPower(AppSettings settings, bool pluggedIn)
    {
        bool? before = settings.DimmerPluggedIn, now = settings is { EnableScreenDimmer: true, EnableDimmerPerPower: true } ? pluggedIn : null;
        if (before == now)
        {
            return false;
        }

        settings.DimmerPluggedIn = now;
        if (before is null || now is null)
        {
            return true;
        }

        // In the evening the schedule goes first: this is what comes back in the morning.
        double level = settings.DimmerLevelBeforeEvening ?? settings.ScreenDimmerLevel;
        double next = (pluggedIn ? settings.DimmerLevelOnCharger : settings.DimmerLevelOnBattery) ?? level;
        if (pluggedIn)
        {
            settings.DimmerLevelOnBattery = level;
        }
        else
        {
            settings.DimmerLevelOnCharger = level;
        }

        if (settings.DimmerLevelBeforeEvening is not null)
        {
            settings.DimmerLevelBeforeEvening = next;
        }
        else
        {
            settings.ScreenDimmerLevel = next;
        }

        return true;
    }

    public void ApplySettings()
    {
        _settingsService.Current.ScreenDimmerLevel = Math.Clamp(_settingsService.Current.ScreenDimmerLevel, 0, MaximumDimLevel);
        FollowSchedule();
        _scheduleTimer.IsEnabled = IsFeatureEnabled && _settingsService.Current.EnableDimmerSchedule;
        _awayTimer.IsEnabled = _readIdle is not null && IsFeatureEnabled && _settingsService.Current.DimmerAwayMinutes > 0;
        if (!_awayTimer.IsEnabled)
        {
            SetAway(false);
        }

        UpdateDimming();
        UpdateKeyboardHook();
        if (_readBrightness?.Invoke() is not null) // Asking for it also starts the reports of Windows.
        {
            FollowSoon();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetDimLevel(double level)
    {
        if (!IsFeatureEnabled)
        {
            return;
        }

        double next = Math.Clamp(Math.Round(level), 0, MaximumDimLevel);
        if (Math.Abs(_settingsService.Current.ScreenDimmerLevel - next) < 0.5)
        {
            return;
        }

        if (LowersScreen && DimLevel <= ScreenPart && DateTime.UtcNow - _levelSince > LevelIsChosen)
        {
            _settingsService.Current.DimmerLightLevel = DimLevel;
        }

        _levelSince = DateTime.UtcNow;
        _settingsService.Current.ScreenDimmerLevel = next;
        WriteBrightness();
        UpdateDimming();
        StateChanged?.Invoke(this, EventArgs.Empty);
        // Not on every step of the slider.
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void Toggle()
    {
        if (IsDimming)
        {
            _settingsService.Current.ScreenDimmerLastLevel = DimLevel;
            SetDimLevel(LowersScreen ? _settingsService.Current.DimmerLightLevel : 0);
        }
        else
        {
            double dark = _settingsService.Current.ScreenDimmerLastLevel;
            _levelSince = default; // The level now is the one to come back to.
            SetDimLevel(LowersScreen && dark <= ScreenPart ? DarkLevel : dark);
        }
    }

    public bool HasLevelPerPower => _settingsService.Current.EnableDimmerPerPower;

    public void SetLevelPerPower(bool value, bool pluggedIn)
    {
        _settingsService.Current.EnableDimmerPerPower = value;
        SwitchPower(_settingsService.Current, pluggedIn);
        SaveAndApply();
    }

    public void SetExtendBrightnessKeys(bool value)
    {
        if (_settingsService.Current.ExtendBrightnessKeysWithDimmer == value)
        {
            return;
        }

        _settingsService.Current.ExtendBrightnessKeysWithDimmer = value;
        SaveAndApply();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        _topmostTimer.Stop();
        _scheduleTimer.Stop();
        _followTimer.Stop();
        _glideTimer.Stop();
        _awayTimer.Stop();
        if (BrightnessAfterAway is { } brightness)
        {
            _setBrightness?.Invoke((int)brightness);
            _settingsService.Current.IsDimmerAway = false;
            _saveTimer.Start();
        }

        if (_saveTimer.IsEnabled)
        {
            SaveNow();
        }

        DisposeRawInputSource();
        CloseOverlays();
        _showPicture?.Invoke(ScreenColorEffect.None);
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        _settingsService.Save(_settingsService.Current);
    }

    private void SaveAndApply()
    {
        SaveNow();
        ApplySettings();
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e) =>
        System.Windows.Application.Current.Dispatcher.BeginInvoke(UpdateDimming);

    private void UpdateDimming()
    {
        if (_disposed)
        {
            return;
        }

        bool isPaused = !IsFeatureEnabled || PausedFor is not null && !_isAway;
        _wantedOverlay = isPaused ? 0 : DarkerPicture(ShownLevel);
        _wanted = isPaused ? ScreenColorEffect.None
            : ScreenColorEffect.Picture(1 - _wantedOverlay / 100, Colors, _colorsFade ? Math.Clamp(SinceEvening / Math.Max(1, _settingsService.Current.DimmerEveningMinutes), 0, 1) : 1);
        Glide();
    }

    // One step to the picture that is wanted. The overlay is only the way out, and jumps.
    private void Glide()
    {
        float[] next = ScreenColorEffect.Mix(_shown, _wanted, GlideShare);
        bool isThere = _isRefused || next.Zip(_wanted, (a, b) => Math.Abs(a - b)).Max() < 0.004;
        _shown = isThere ? _wanted : next;
        _glideTimer.IsEnabled = !isThere && _showPicture is not null;
        bool wasRefused = _isRefused;
        _isRefused = _showPicture is not { } show || !show(_shown);
        if (_isRefused)
        {
            _glideTimer.Stop();
        }

        if (_isRefused != wasRefused && Colors != DimmerColors.Normal)
        {
            StateChanged?.Invoke(this, EventArgs.Empty); // The text says why there are no colors.
        }

        if (_isRefused && _wantedOverlay > 0.1)
        {
            UpdateOverlay(_wantedOverlay);
            return;
        }

        CloseOverlays();
        if (ScreenColorEffect.IsSame(_wanted, ScreenColorEffect.None))
        {
            _topmostTimer.Stop();
        }
        else
        {
            StartTimer(EffectCheck);
        }
    }

    private void UpdateOverlay(double overlayLevel)
    {
        WinForms.Screen[] screens = WinForms.Screen.AllScreens;
        if (_overlays.Count == screens.Length)
        {
            for (int i = 0; i < _overlays.Count; i++)
            {
                _overlays[i].UpdateBounds(screens[i].Bounds);
                _overlays[i].UpdateDimLevel(overlayLevel / 100d);
            }

            StartDimmingMaintenanceTimer();
            return;
        }

        CloseOverlays();
        foreach (WinForms.Screen screen in screens)
        {
            var window = new DimmerOverlayWindow(screen, overlayLevel / 100d);
            _overlays.Add(window);
            window.Show();
        }

        StartDimmingMaintenanceTimer();
    }

    private void CloseOverlays()
    {
        foreach (DimmerOverlayWindow overlay in _overlays.ToArray())
        {
            overlay.Close();
        }

        _overlays.Clear();
    }

    private void StartDimmingMaintenanceTimer()
    {
        ReassertOverlayTopmost();
        StartTimer(OverlayCheck);
    }

    private void StartTimer(TimeSpan interval)
    {
        if (!_topmostTimer.IsEnabled || _topmostTimer.Interval != interval)
        {
            _topmostTimer.Interval = interval;
            _topmostTimer.Start();
        }
    }

    private void TopmostTimer_Tick(object? sender, EventArgs e)
    {
        if (_showPicture is null)
        {
            ReassertOverlayTopmost();
            return;
        }

        // Another program can take the effect or give it back at any time.
        UpdateDimming();
    }

    private void ReassertOverlayTopmost()
    {
        foreach (DimmerOverlayWindow overlay in _overlays)
        {
            overlay.ReassertTopmost();
        }
    }

    private void UpdateKeyboardHook()
    {
        if (IsFeatureEnabled && ExtendBrightnessKeys)
        {
            EnsureRawInputSource();
        }
        else
        {
            DisposeRawInputSource();
        }
    }

    private void EnsureRawInputSource()
    {
        if (_rawInputSource is not null)
        {
            return;
        }

        var parameters = new HwndSourceParameters("PowerTrayScreenDimmerRawInput")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000)
        };

        _rawInputSource = new HwndSource(parameters);
        _rawInputSource.AddHook(RawInputWindowProc);
        RegisterRawInput(_rawInputSource.Handle);
        RegisterBrightnessHotKeys(_rawInputSource.Handle);
    }

    private void DisposeRawInputSource()
    {
        if (_rawInputSource is null)
        {
            _rawInputRegistered = false;
            return;
        }

        _rawInputSource.RemoveHook(RawInputWindowProc);
        UnregisterBrightnessHotKeys(_rawInputSource.Handle);
        _rawInputSource.Dispose();
        _rawInputSource = null;
        _rawInputRegistered = false;
    }

    private void RegisterRawInput(nint handle)
    {
        var device = new RawInputDevice
        {
            UsagePage = HidUsagePageConsumer,
            Usage = HidUsageConsumerControl,
            Flags = RidevInputSink,
            Target = handle
        };

        if (RegisterRawInputDevices([device], 1, Marshal.SizeOf<RawInputDevice>()))
        {
            _rawInputRegistered = true;
            return;
        }

        _rawInputRegistered = false;
        LogService.Error(new InvalidOperationException($"RegisterRawInputDevices failed: {Marshal.GetLastWin32Error()}"), "Failed to register raw input for brightness keys.");
    }

    private static void RegisterBrightnessHotKeys(nint handle)
    {
        RegisterBrightnessHotKey(handle, HotKeyDimmerDown, ModAlt | ModControl, VkDown, "Ctrl+Alt+Down");
        RegisterBrightnessHotKey(handle, HotKeyDimmerUp, ModAlt | ModControl, VkUp, "Ctrl+Alt+Up");
        RegisterBrightnessHotKey(handle, HotKeyDimmerF7Down, ModControl, VkF7, "Ctrl+F7");
        RegisterBrightnessHotKey(handle, HotKeyDimmerF8Up, ModControl, VkF8, "Ctrl+F8");
    }

    private static void RegisterBrightnessHotKey(nint handle, int id, int modifiers, int key, string name)
    {
        if (!RegisterHotKey(handle, id, modifiers, key))
        {
            LogService.Error(new InvalidOperationException($"RegisterHotKey failed for {name}: {Marshal.GetLastWin32Error()}"), "Failed to register screen dimmer hotkey.");
        }
    }

    private static void UnregisterBrightnessHotKeys(nint handle)
    {
        UnregisterHotKey(handle, HotKeyDimmerDown);
        UnregisterHotKey(handle, HotKeyDimmerUp);
        UnregisterHotKey(handle, HotKeyDimmerF7Down);
        UnregisterHotKey(handle, HotKeyDimmerF8Up);
    }

    private nint RawInputWindowProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmInput && _rawInputRegistered)
        {
            ushort? usage = TryReadConsumerUsage(lParam);
            if (usage == HidUsageBrightnessDecrement && HandleBrightnessDown())
            {
                handled = true;
            }
            else if (usage == HidUsageBrightnessIncrement && HandleBrightnessUp())
            {
                handled = true;
            }
        }
        else if (msg == WmHotKey)
        {
            int hotKeyId = wParam.ToInt32();
            if ((hotKeyId is HotKeyDimmerDown or HotKeyDimmerF7Down) && DimDown())
            {
                handled = true;
            }
            else if ((hotKeyId is HotKeyDimmerUp or HotKeyDimmerF8Up) && DimUp())
            {
                handled = true;
            }
        }

        return 0;
    }

    private static ushort? TryReadConsumerUsage(nint rawInputHandle)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        GetRawInputData(rawInputHandle, RidInput, nint.Zero, ref size, headerSize);
        if (size == 0)
        {
            return null;
        }

        byte[] buffer = new byte[size];
        uint read = GetRawInputData(rawInputHandle, RidInput, buffer, ref size, headerSize);
        if (read == 0 || read == uint.MaxValue || buffer.Length <= Marshal.SizeOf<RawInputHeader>() + 8)
        {
            return null;
        }

        int offset = Marshal.SizeOf<RawInputHeader>() + 8;
        for (int i = offset; i < buffer.Length - 1; i++)
        {
            ushort value = BitConverter.ToUInt16(buffer, i);
            if (value is HidUsageBrightnessIncrement or HidUsageBrightnessDecrement)
            {
                return value;
            }
        }

        return null;
    }

    private bool HandleBrightnessDown()
    {
        if (!IsFeatureEnabled || !ExtendBrightnessKeys)
        {
            return false;
        }

        if (LowersScreen ? DimLevel >= ScreenPart : DimLevel > 0.1 || TryGetHardwareBrightness(out int brightness) && brightness <= BrightnessMinimumThreshold)
        {
            return DimDown();
        }

        return false;
    }

    private bool HandleBrightnessUp()
    {
        if (!IsFeatureEnabled || !ExtendBrightnessKeys || !IsDimming) // The key itself raises the brightness of the screen.
        {
            return false;
        }

        return DimUp();
    }

    private bool DimDown()
    {
        if (!IsFeatureEnabled || !ExtendBrightnessKeys || DimLevel >= MaximumDimLevel - 0.1)
        {
            return false;
        }

        System.Windows.Application.Current.Dispatcher.Invoke(() => SetDimLevel(DimLevel + DimStep));
        return true;
    }

    private bool DimUp()
    {
        if (!IsFeatureEnabled || !ExtendBrightnessKeys || DimLevel <= 0.1)
        {
            return false;
        }

        System.Windows.Application.Current.Dispatcher.Invoke(() => SetDimLevel(DimLevel - DimStep));
        return true;
    }

    private static bool TryGetHardwareBrightness(out int brightness)
    {
        brightness = 100;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementObject item in searcher.Get().Cast<ManagementObject>())
            {
                brightness = Convert.ToInt32(item["CurrentBrightness"]);
                return true;
            }
        }
        catch (Exception ex)
        {
            LogService.Error(ex, "Failed to read hardware brightness for screen dimmer key extension.");
        }

        return false;
    }

    private sealed class DimmerOverlayWindow : Window
    {
        private System.Drawing.Rectangle _bounds;

        public DimmerOverlayWindow(WinForms.Screen screen, double opacity)
        {
            _bounds = screen.Bounds;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            Background = CreateBrush(opacity);
            // WPF geometry uses device-independent units. The monitor rectangle
            // belongs to Win32, so apply it to the HWND after Show creates it.
            Width = 1;
            Height = 1;
            SourceInitialized += OnSourceInitialized;
        }

        public void UpdateDimLevel(double opacity) => Background = CreateBrush(opacity);

        public void UpdateBounds(System.Drawing.Rectangle bounds) => _bounds = bounds;

        public void ReassertTopmost()
        {
            nint handle = new WindowInteropHelper(this).Handle;
            if (handle != 0)
            {
                // Reapply geometry as well as z-order: WPF/Windows may resize a
                // window after a DPI change even when no monitor was added/removed.
                SetWindowPos(handle, HwndTopmost, _bounds.Left, _bounds.Top,
                    _bounds.Width, _bounds.Height, SwpNoActivate | SwpShowWindow);
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            Topmost = true;
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            // Let WPF finish applying its suggested DPI size before restoring the
            // monitor rectangle. That size is suitable for app windows, not overlays.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (IsVisible)
                {
                    ReassertTopmost();
                }
            }));
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            nint handle = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(handle, GwlExStyle);
            SetWindowLong(handle, GwlExStyle, style | WsExTransparent | WsExToolWindow | WsExNoActivate);
            // Otherwise Windows takes it for a full-screen app and holds back every notification while the screen is dimmed.
            SetProp(handle, "NonRudeHWND", 1);
        }

        private static SolidColorBrush CreateBrush(double opacity) =>
            new(System.Windows.Media.Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 230), 0, 0, 0));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public int Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public int Type;
        public int Size;
        public nint Device;
        public nint WParam;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(nint hWnd, string name, nint value);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] pRawInputDevices, uint uiNumDevices, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, int fsModifiers, int vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, nint pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, byte[] pData, ref uint pcbSize, uint cbSizeHeader);

}
