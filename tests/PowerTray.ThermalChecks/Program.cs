using PowerTray.Models;
using PowerTray.Services;

if (args is ["--live"])
{
    if (!CctkService.IsAdministrator()) throw new InvalidOperationException("Live verification requires administrator rights.");
    var settings = new SettingsService();
    settings.Load();
    var cctk = new CctkService(settings);
    CommandResult before = await cctk.ShowThermalManagementAsync();
    if (!before.Success) throw new InvalidOperationException("Cannot read original thermal profile: " + before.Message);
    string originalValue = before.StandardOutput[(before.StandardOutput.LastIndexOf('=') + 1)..].Trim();
    DellThermalProfile original = originalValue.ToLowerInvariant() switch
    {
        "optimized" => DellThermalProfile.Optimized,
        "cool" => DellThermalProfile.Cool,
        "quiet" => DellThermalProfile.Quiet,
        "performance" or "ultraperformance" => DellThermalProfile.UltraPerformance,
        _ => throw new InvalidOperationException("Cannot capture original thermal profile: " + before.Message)
    };
    Console.WriteLine("Before: " + before.Message);
    try
    {
        CommandResult apply = await cctk.ApplyThermalProfileAsync(DellThermalProfile.UltraPerformance);
        Console.WriteLine($"Apply performance: exit {apply.ExitCode}; {apply.Message}");
        CommandResult after = await cctk.ShowThermalManagementAsync();
        Console.WriteLine("Readback: " + after.Message);
        string actual = after.StandardOutput[(after.StandardOutput.LastIndexOf('=') + 1)..].Trim();
        return apply.Success && after.Success &&
            (actual.Equals("Performance", StringComparison.OrdinalIgnoreCase) || actual.Equals("UltraPerformance", StringComparison.OrdinalIgnoreCase)) ? 0 : 1;
    }
    finally
    {
        CommandResult restored = await cctk.ApplyThermalProfileAsync(original);
        Console.WriteLine($"Restore original: exit {restored.ExitCode}; {restored.Message}");
        CommandResult restoredReadback = await cctk.ShowThermalManagementAsync();
        if (!restored.Success || !restoredReadback.Success ||
            !restoredReadback.StandardOutput.Trim().Equals(before.StandardOutput.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Original thermal profile could not be verified after restoration.");
        Console.WriteLine("PASS original profile restored and verified");
    }
}

int failures = 0;
await Check("Performance-only Dell accepts the retry", "--thermalmanagement=ultraperformance", [147, 0],
    ["--thermalmanagement=ultraperformance", "--thermalmanagement=performance"], 0);
await Check("Older Dell keeps UltraPerformance", "--thermalmanagement=ultraperformance", [0],
    ["--thermalmanagement=ultraperformance"], 0);
await Check("Setup password is preserved", "--thermalmanagement=ultraperformance --ValSetupPwd=\"fixture password\"", [147, 0],
    ["--thermalmanagement=ultraperformance --ValSetupPwd=\"fixture password\"", "--thermalmanagement=performance --ValSetupPwd=\"fixture password\""], 0);
await Check("Password errors do not retry", "--thermalmanagement=ultraperformance", [65],
    ["--thermalmanagement=ultraperformance"], 65);
await Check("Other profiles do not retry", "--thermalmanagement=quiet", [147],
    ["--thermalmanagement=quiet"], 147);
await Check("Unsupported Performance stops after one retry", "--thermalmanagement=ultraperformance", [147, 147],
    ["--thermalmanagement=ultraperformance", "--thermalmanagement=performance"], 147);

foreach (string raw in new[] { "ThermalManagement=Performance", "ThermalManagement=UltraPerformance" })
{
    bool passed = DellThermalRules.FormatReadback(raw) == "Ultra Performance";
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")} profile readback: {raw}");
    if (!passed) failures++;
}

var rules = new AppSettings
{
    DellThermalControlMode = DellThermalControlMode.Manual,
    ManualPluggedInThermalProfile = DellThermalProfile.UltraPerformance,
    ManualBatteryThermalProfile = DellThermalProfile.Quiet,
    PowerEfficiencyThermalProfile = DellThermalProfile.Cool,
    PerformanceThermalProfile = DellThermalProfile.UltraPerformance
};
Expect("manual rule uses the plugged-in profile", DellThermalRules.ForPowerSource(rules, pluggedIn: true, null) == DellThermalProfile.UltraPerformance);
Expect("manual rule uses the battery profile", DellThermalRules.ForPowerSource(rules, pluggedIn: false, null) == DellThermalProfile.Quiet);
rules.DellThermalControlMode = DellThermalControlMode.SyncWithWindowsPowerPlan;
Expect("plan sync follows the power mode", DellThermalRules.ForPowerSource(rules, true, WindowsPowerMode.BestPowerEfficiency) == DellThermalProfile.Cool);
Expect("plan sync without a power mode changes nothing", DellThermalRules.ForPowerSource(rules, true, null) is null);
rules.DellThermalControlMode = DellThermalControlMode.Off;
Expect("off changes nothing", DellThermalRules.ForPowerSource(rules, true, WindowsPowerMode.Balanced) is null);
Expect("Wi-Fi sync follows the power mode", DellThermalRules.ForWifiAction(rules, WifiDellThermalAction.SyncWithPowerPlan, WindowsPowerMode.BestPerformance) == DellThermalProfile.UltraPerformance);
Expect("Wi-Fi fixed profile", DellThermalRules.ForWifiAction(rules, WifiDellThermalAction.Cool, null) == DellThermalProfile.Cool);
Expect("Wi-Fi do-not-change", DellThermalRules.ForWifiAction(rules, WifiDellThermalAction.DoNotChange, WindowsPowerMode.Balanced) is null);

// The helper runs cctk as SYSTEM: a password must stay one argument, whatever it contains.
foreach (string password in new[] { "plain", "with space", "a\\\" --SetupPwd=x", "ends\\", "two\\\\\"q", "\"" })
{
    string commandLine = CctkCommand.AppendSetupPassword("--thermalmanagement=quiet", password);
    string[] parsed = SplitCommandLine("cctk.exe " + commandLine);
    Expect($"password stays one argument: {password}",
        parsed.Length == 3 && parsed[1] == "--thermalmanagement=quiet" && parsed[2] == "--ValSetupPwd=" + password);
    Expect($"password is redacted: {password}", CctkCommand.RedactSetupPassword(commandLine) == "--thermalmanagement=quiet --ValSetupPwd=<redacted>");
}

Expect("helper maps known actions", CctkCommand.BuildHelperWriteArgument(WindowsBatteryUsageIpc.ThermalQuietWrite, 0, 0) == "--thermalmanagement=quiet");
Expect("helper accepts a valid custom range", CctkCommand.BuildHelperWriteArgument(WindowsBatteryUsageIpc.ChargeCustomWrite, 50, 80) == "--PrimaryBattChargeCfg=Custom:50-80");
foreach ((int start, int stop) in new[] { (49, 80), (96, 100), (50, 54), (50, 101), (80, 84) })
    Expect($"helper rejects custom range {start}-{stop}", CctkCommand.BuildHelperWriteArgument(WindowsBatteryUsageIpc.ChargeCustomWrite, start, stop) is null);
Expect("helper rejects unknown actions", CctkCommand.BuildHelperWriteArgument("--BootOrder=x", 0, 0) is null && CctkCommand.BuildHelperWriteArgument(null, 0, 0) is null);
Expect("helper rejects untrusted cctk paths", !CctkCommand.IsTrustedHelperPath(Environment.ProcessPath) && !CctkCommand.IsTrustedHelperPath(null));

LogService.ConfigureFeatureLogging(false, false, false); // nothing reaches the real log file
LogFeature[] sensorFeatures = [LogFeature.CpuGpuUsage];
Expect("repeating status logs the first time", LogService.FeatureInfoOnChange(sensorFeatures, "check", "CPU temp=41.5, fans=0", "x"));
Expect("same status with new numbers is not logged again", !LogService.FeatureInfoOnChange(sensorFeatures, "check", "CPU temp=-3.0, fans=2", "x"));
Expect("changed status is logged", LogService.FeatureInfoOnChange(sensorFeatures, "check", "CPU temp=none, fans=2", "x"));

// One-time full charge: what it switches back to, and when.
Expect("top-up restores a custom range", DellChargeRules.RestorableMode("PrimaryBattChargeCfg=Custom:50-80") == "Custom:50-80");
Expect("top-up restores Adaptive and Primarily AC", DellChargeRules.RestorableMode("PrimaryBattChargeCfg=Adaptive") == "Adaptive" && DellChargeRules.RestorableMode("PrimaryBattChargeCfg=PrimAcUse") == "PrimAcUse");
Expect("top-up refuses Standard, Express and bad ranges", DellChargeRules.RestorableMode("PrimaryBattChargeCfg=Standard") is null && DellChargeRules.RestorableMode("PrimaryBattChargeCfg=Express") is null && DellChargeRules.RestorableMode("PrimaryBattChargeCfg=Custom:20-30") is null);
Expect("top-up waits while charging below 100%", !DellChargeRules.IsTopUpDone(pluggedIn: true, percent: 99, chargerSeen: true, TimeSpan.Zero));
Expect("top-up is done at 100% on the charger", DellChargeRules.IsTopUpDone(pluggedIn: true, percent: 100, chargerSeen: true, TimeSpan.Zero));
Expect("top-up started on battery waits for the charger", !DellChargeRules.IsTopUpDone(pluggedIn: false, percent: 60, chargerSeen: false, TimeSpan.FromHours(1)));
Expect("top-up survives a short charger dropout", !DellChargeRules.IsTopUpDone(pluggedIn: false, percent: 85, chargerSeen: true, TimeSpan.FromSeconds(6)));
Expect("top-up ends when the charger stays unplugged", DellChargeRules.IsTopUpDone(pluggedIn: false, percent: 85, chargerSeen: true, TimeSpan.FromMinutes(1)));

// Drain alert: sustained high drain across the whole window only.
DateTimeOffset alertNow = DateTimeOffset.Now;
SensorSample[] DrainSamples(double watts, int seconds, int stepSeconds = 10, string? top = "busy.exe") =>
    Enumerable.Range(0, seconds / stepSeconds + 1)
        .Select(i => new SensorSample { Timestamp = alertNow.AddSeconds(-seconds + i * stepSeconds), BatteryPowerWatts = -watts, TopCpuProcessName = top })
        .ToArray();
TimeSpan alertWindow = TimeSpan.FromMinutes(5);
string? highDrain = BatteryDrainAlertRules.Check(DrainSamples(20, 330), alertNow, 15, alertWindow);
Expect("drain alert fires on sustained high drain and names the top process", highDrain is not null && highDrain.Contains("busy.exe"));
Expect("drain alert stays quiet below the threshold", BatteryDrainAlertRules.Check(DrainSamples(10, 330), alertNow, 15, alertWindow) is null);
Expect("drain alert needs the whole window", BatteryDrainAlertRules.Check(DrainSamples(20, 120), alertNow, 15, alertWindow) is null);
Expect("drain alert ignores a gap from sleep", BatteryDrainAlertRules.Check(DrainSamples(20, 330).Where(s => s.Timestamp < alertNow.AddMinutes(-4) || s.Timestamp > alertNow.AddMinutes(-1)).ToArray(), alertNow, 15, alertWindow) is null);
Expect("drain alert stays quiet while charging", BatteryDrainAlertRules.Check(DrainSamples(-20, 330), alertNow, 15, alertWindow) is null);

// Battery wear history: one reading per day, kept across restarts.
string healthPath = Path.Combine(Path.GetTempPath(), $"powertray-health-check-{Guid.NewGuid():N}.json");
try
{
    var history = new BatteryHealthHistoryService(healthPath);
    history.Record(new BatteryHealthInfo { DesignCapacityMilliWattHours = 70000, FullChargeCapacityMilliWattHours = 68600, CycleCount = 10 }, new DateTime(2026, 1, 5));
    history.Record(new BatteryHealthInfo { DesignCapacityMilliWattHours = 70000, FullChargeCapacityMilliWattHours = 60000, CycleCount = 11 }, new DateTime(2026, 1, 5, 18, 0, 0));
    history.Record(new BatteryHealthInfo { DesignCapacityMilliWattHours = 70000, FullChargeCapacityMilliWattHours = 66500, CycleCount = 90 }, new DateTime(2026, 3, 1));
    history.Record(new BatteryHealthInfo(), new DateTime(2026, 3, 2));
    string trend = new BatteryHealthHistoryService(healthPath).TrendText;
    Expect("health history keeps one reading per day and survives a restart", trend.Contains("2026-01") && trend.Contains("2026-03") && !trend.Contains("85.7"));
    Expect("health history shows the change since the first reading", trend.Contains("-3.0 pts") || trend.Contains("-3,0 pts"));

    var health = new BatteryHealthInfo { DesignCapacityMilliWattHours = 70000, FullChargeCapacityMilliWattHours = 65000 };
    history.Record(health, DateTime.Today.AddYears(4));
    history.Record(health, DateTime.Today);
    IReadOnlyList<BatteryHealthPoint> points = new BatteryHealthHistoryService(healthPath).Points;
    Expect("health history keeps recording after the clock was once ahead", points.Count == 3 && points[^1].Date == DateTime.Today);
}
finally
{
    File.Delete(healthPath);
}

// Settings that cannot be read are set aside before the defaults replace them.
string settingsFolder = Path.Combine(Path.GetTempPath(), $"powertray-settings-check-{Guid.NewGuid():N}");
string settingsFile = Path.Combine(settingsFolder, "settings.json");
Directory.CreateDirectory(settingsFolder);
try
{
    File.WriteAllText(settingsFile, "{ \"healthStart\": 55, broken");
    var unreadable = new SettingsService(settingsFile);
    unreadable.Load();
    unreadable.Save(unreadable.Current);
    Expect("unreadable settings are kept as .bad", File.ReadAllText(settingsFile + ".bad").Contains("broken") && File.ReadAllText(settingsFile).Contains("healthStop"));
}
finally
{
    Directory.Delete(settingsFolder, recursive: true);
}

// A hung cctk is stopped; ping stands in for it.
var hungWatch = System.Diagnostics.Stopwatch.StartNew();
CommandResult hung = await CctkCommand.RunAsync(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 20 127.0.0.1", TimeSpan.FromSeconds(1));
Expect("a hung Dell command is stopped", !hung.Success && hung.Message.Contains("did not finish") && hungWatch.Elapsed < TimeSpan.FromSeconds(10));

// A pipe made by a normal program must not receive the BIOS password.
string fakePipeName = $"powertray-check-{Guid.NewGuid():N}";
var fakeSecurity = new System.IO.Pipes.PipeSecurity();
var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
fakeSecurity.SetOwner(currentUser);
fakeSecurity.AddAccessRule(new(currentUser, System.IO.Pipes.PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
using (var fakeServer = System.IO.Pipes.NamedPipeServerStreamAcl.Create(fakePipeName, System.IO.Pipes.PipeDirection.InOut, 1,
    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous, 0, 0, fakeSecurity))
using (var fakeClient = new System.IO.Pipes.NamedPipeClientStream(".", fakePipeName, System.IO.Pipes.PipeDirection.InOut))
{
    fakeClient.Connect(2000);
    Expect("a pipe owned by a normal user is not trusted", !WindowsBatteryUsagePipeClient.IsTrustedServer(fakeClient));
}

return failures == 0 ? 0 : 1;

void Expect(string name, bool passed)
{
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
    if (!passed) failures++;
}

static string[] SplitCommandLine(string commandLine)
{
    IntPtr argv = CommandLineToArgvW(commandLine, out int count);
    try
    {
        return Enumerable.Range(0, count).Select(i => System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray();
    }
    finally
    {
        LocalFree(argv);
    }
}

[System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

[System.Runtime.InteropServices.DllImport("kernel32.dll")]
static extern IntPtr LocalFree(IntPtr memory);

async Task Check(string name, string argument, int[] exits, string[] expected, int expectedExit)
{
    var calls = new List<string>();
    CommandResult result = await DellThermalCompatibility.ExecuteAsync(argument, value =>
    {
        int index = calls.Count;
        calls.Add(value);
        int exit = index < exits.Length ? exits[index] : -999;
        return Task.FromResult(new CommandResult { Success = exit == 0, ExitCode = exit });
    });
    bool passed = calls.SequenceEqual(expected) && result.ExitCode == expectedExit && result.Success == (expectedExit == 0);
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
    if (!passed) failures++;
}
