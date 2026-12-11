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
