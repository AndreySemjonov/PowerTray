using PowerTray.Controls;
using PowerTray.Models;
using PowerTray.Services;
using PowerTray.ViewModels;

// The app that the restart check closes and starts again. Its window lies outside of every screen.
if (args is ["--window", ..])
{
    var window = new Thread(() => System.Windows.Forms.Application.Run(new System.Windows.Forms.Form { Text = "PowerTray restart check", StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new(-20000, -20000) }));
    window.SetApartmentState(ApartmentState.STA);
    window.Start();
    window.Join();
    return 0;
}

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

string checksRoot = Path.Combine(Path.GetTempPath(), "PowerTrayChecks-" + Guid.NewGuid().ToString("N"));
string realLog = LogService.LogPath;
LogService.AppDataRoot = checksRoot; // The checks cause errors on purpose: keep them out of the user's real log.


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

// Charger problems: whole window on the charger, clearly draining or barely charging.
SensorSample[] ChargerSamples(double watts, bool pluggedIn = true) =>
    Enumerable.Range(0, 61).Select(i => new SensorSample { Timestamp = alertNow.AddSeconds(-600 + i * 10), BatteryPowerWatts = watts, IsPluggedIn = pluggedIn }).ToArray();
Expect("charger alert: battery drains on the charger", ChargerAlertRules.CheckPower(ChargerSamples(-12), alertNow, 80)?.Contains("draining") == true);
Expect("charger alert: very slow charging", ChargerAlertRules.CheckPower(ChargerSamples(8.5), alertNow, 47)?.Contains("only") == true);
Expect("charger alert ignores slow charging near full", ChargerAlertRules.CheckPower(ChargerSamples(8.5), alertNow, 85) is null);
Expect("charger alert ignores a battery held at its limit", ChargerAlertRules.CheckPower(ChargerSamples(0), alertNow, 60) is null);
Expect("charger alert ignores normal charging", ChargerAlertRules.CheckPower(ChargerSamples(35), alertNow, 47) is null);
Expect("charger alert ignores battery use", ChargerAlertRules.CheckPower(ChargerSamples(-12, pluggedIn: false), alertNow, 60) is null);
Expect("charger alert needs the whole window on the charger", ChargerAlertRules.CheckPower([.. ChargerSamples(-12, pluggedIn: false)[..30], .. ChargerSamples(-12)[30..]], alertNow, 60) is null);

string? Dropouts(params (bool PluggedIn, int Second)[] changes)
{
    var counter = new ChargerDropoutCounter();
    return changes.Select(change => counter.Observe(change.PluggedIn, alertNow.AddSeconds(change.Second))).ToArray()[^1];
}
Expect("one short dropout is not reported", Dropouts((true, 0), (false, 60), (true, 66)) is null);
Expect("two short dropouts are reported", Dropouts((true, 0), (false, 60), (true, 66), (true, 70), (false, 900), (true, 903))?.Contains("2 times") == true);
Expect("dropouts far apart are not reported", Dropouts((true, 0), (false, 60), (true, 66), (false, 4000), (true, 4003)) is null);
Expect("normal unplugging is not a dropout", Dropouts((true, 0), (false, 60), (true, 160), (false, 300), (true, 400)) is null);
Expect("starting on battery is not a dropout", Dropouts((false, 0), (true, 5), (false, 60), (true, 66)) is null);

Expect("battery watts: charging, draining, held and unknown",
    BatteryService.SignedWatts(35, 0, charging: true) == 35 && BatteryService.SignedWatts(0, 12, charging: false) == -12 &&
    BatteryService.SignedWatts(0, 0, charging: false) == 0 && BatteryService.SignedWatts(null, null, charging: false) is null);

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

// CPU / battery use per app: names, sums, graph slots, drag selection and the saved history.
Expect("Python script: path only shown as file name", ScriptNames.Parse("python", "\"C:\\Program Files\\Python\\python.exe\" -u -X utf8 \"C:\\my jobs\\train.py\" --key secret") == "train.py");
Expect("Python script: module", ScriptNames.Parse("python", "python -m http.server 80") == "http.server");
Expect("Python script: inline code and plain interpreter have no name", ScriptNames.Parse("python", "python -c \"print(1)\"") is null && ScriptNames.Parse("python", "python.exe") is null);
Expect("script names: PowerShell file, command and encoded command", ScriptNames.Parse("powershell", "powershell.exe -NoProfile -File \"C:\\my jobs\\ocr.ps1\" -Key secret") == "ocr.ps1" &&
    ScriptNames.Parse("pwsh", "pwsh -Command \"& 'C:\\a b\\clean.ps1' -Password hunter2\"") == "clean.ps1" && ScriptNames.Parse("powershell", "powershell -Command \"Get-Item secret\"") is null);
Expect("script names: Node, Java, .NET, batch files", ScriptNames.Parse("node", "node --require ./hook.js C:\\app\\server.mjs --token abc") == "server.mjs" && ScriptNames.Parse("node", "node -e \"secret()\"") is null &&
    ScriptNames.Parse("java", "java -Xmx2g -cp a.jar;b.jar com.shop.Main x") == "Main" && ScriptNames.Parse("javaw", "javaw -jar \"C:\\x\\tool.jar\"") == "tool.jar" &&
    ScriptNames.Parse("dotnet", "dotnet exec --runtimeconfig x.json C:\\b\\MSBuild.dll /t:Build") == "MSBuild.dll" && ScriptNames.Parse("cmd", "cmd /d /c \"C:\\jobs\\nightly.bat\" secret") == "nightly.bat");
Expect("script names: shell commands are never shown", ScriptNames.Parse("bash", "bash -lc \"curl -u me:secret x\"") is null && ScriptNames.Parse("bash", "bash ./deploy.sh --key secret") == "deploy.sh" && ScriptNames.HostName("python3.12") == "Python" && ScriptNames.HostName("chrome") is null);

// The CPU time between the last reading and the end of a process still gets its name.
string statsFolder = Directory.CreateTempSubdirectory("powertray-stats-").FullName;
using (var worker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c \"set /p x= & for /L %i in (1,1,400000) do @rem\"") { RedirectStandardInput = true, CreateNoWindow = true })!)
{
    var stats = new ProcessStatsService(statsFolder);
    var statsBattery = new BatteryStatus { Percentage = 50, IsPluggedIn = true };
    var sinceFirst = System.Diagnostics.Stopwatch.StartNew();
    stats.Sample(statsBattery, null, default, new Dictionary<int, long> { [worker.Id] = 1_000_000 });
    DateTimeOffset firstReading = DateTimeOffset.Now;
    await Task.Delay(1100);
    stats.Sample(statsBattery, null, new SystemReadings(12, 3, 70, 1, 40), new Dictionary<int, long> { [worker.Id] = 11_000_000 });
    // A busy PC can take seconds between the two readings.
    double speed = stats.Usage.First(process => process.ProcessId == worker.Id).NetworkSpeed ?? 0;
    Expect($"network use: megabytes per second of each process, and no use is not the same as not known ({speed:N2} MB/s, {sinceFirst.Elapsed.TotalSeconds:N1} s)", speed < 10 && speed >= 9.5 / sinceFirst.Elapsed.TotalSeconds && stats.Usage.First(process => process.ProcessId == Environment.ProcessId).NetworkSpeed == 0);
    Expect("disk and network speed get into the history", stats.UsageHistory.GetSlices(firstReading).Last() is { DiskSpeed: 12, NetworkSpeed: 3 });
    Expect("so do the heat and the memory of everything and of large apps", stats.UsageHistory.GetSlices(firstReading).Last() is { Temperature: 70, SlowedSeconds: >= 1, MemoryPercent: 40, AppMemory: { Count: > 0 } large } last && large.Values.All(memory => memory >= AppUsageHistoryService.LeastMemory * last.Seconds * 0.999));
    AppProcess? running = stats.Processes.SelectMany(app => app).FirstOrDefault(process => process.Id == worker.Id);
    string workerName = stats.Processes.First(app => app.Any(process => process.Id == worker.Id)).Key;
    DateTimeOffset beforeWork = DateTimeOffset.Now;
    worker.StandardInput.WriteLine();
    worker.WaitForExit();
    await Task.Delay(500);
    stats.Sample(statsBattery, null);
    double credited = stats.UsageHistory.GetSlices(beforeWork.AddSeconds(-1)).Sum(slice => slice.AppCpuSeconds.GetValueOrDefault(workerName)) / 100 * Environment.ProcessorCount;
    Expect($"an ended process keeps its CPU time ({workerName}: {credited:N2} of {worker.TotalProcessorTime.TotalSeconds:N2} s)", workerName.StartsWith("Command Prompt") && running is { Origin.Length: > 0, MemoryBytes: > 0 } && credited > worker.TotalProcessorTime.TotalSeconds * 0.5);
    stats.Suspend();
}

Directory.Delete(statsFolder, recursive: true);
Expect("every process is readable without admin rights", new ProcessReader().ReadAll() is { Count: > 20 } all && all.Any(p => p.Id == 4 && p.CpuTicks > 0) && all.Any(p => p.Id == Environment.ProcessId && p.MemoryBytes > 1_000_000 && p.ImageName.Length > 0));

DateTimeOffset minute0 = new DateTimeOffset(DateTimeOffset.Now.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(-30);
UsageSlice Slice(double startSeconds, double seconds, bool battery, double a, double b, double other) => new(
    minute0.AddSeconds(startSeconds), seconds, battery, a + b + other, 5, battery ? 1 : 0,
    new() { ["A"] = a * seconds, ["B"] = b * seconds, [AppUsageHistoryService.OtherName] = other * seconds }, new() { ["A"] = 4 * seconds, ["B"] = 1 * seconds });
UsageSlice[] slices = [Slice(0, 60, false, 30, 10, 0), Slice(60, 60, true, 5, 30, 5)];
UsageSlice[] fast = [slices[0] with { DiskSpeed = 30 }, slices[1] with { DiskSpeed = 10, NetworkSpeed = 2 }];
Expect("disk and network: averages when minutes become hours, and old history without them stays empty", AppUsageHistoryService.Merge(fast[0], fast[1]) is { DiskSpeed: 20, NetworkSpeed: 2 } && AppUsageHistoryService.Merge(slices[0], slices[1]) is { DiskSpeed: null, NetworkSpeed: null }
    && AppUsageHistoryService.BuildSlots(fast, minute0, TimeSpan.FromMinutes(1), 3) is [{ DiskSpeed: 30, NetworkSpeed: null }, { DiskSpeed: 10, NetworkSpeed: 2 }, null]);
UsageSlice[] warm = [slices[0] with { Temperature = 60, MemoryPercent = 50 }, slices[1] with { Temperature = 90, SlowedSeconds = 20 }];
Expect("heat and memory: averages for hours, marks where the CPU slowed itself down", AppUsageHistoryService.Merge(warm[0], warm[1]) is { Temperature: 75, SlowedSeconds: 20, MemoryPercent: 50 }
    && AppUsageHistoryService.BuildSlots(warm, minute0, TimeSpan.FromMinutes(1), 2) is [{ CpuTemperatureCelsius: 60, IsCpuSlowedByHeat: false }, { CpuTemperatureCelsius: 90, IsCpuSlowedByHeat: true }]
    && AppUsageHistoryService.SlowedTime(warm, minute0, minute0.AddSeconds(90)) == TimeSpan.FromSeconds(10));
UsageSlice[] leaking = Enumerable.Range(0, 40).Select(i => Slice(i * 60, 60, false, 1, 1, 0) with { AppMemory = new() { ["Leak"] = (500 + i * 50) * 60, ["Steady"] = (3000 + i % 2 * 400) * 60 } }).ToArray();
AppUsageReport memoryTable = AppUsageHistoryService.BuildTable(leaking, minute0, minute0.AddMinutes(40), batteryOnly: false, DrainModel.Empty, AppColumn.Memory);
Expect("memory column: the largest first, and only the app that keeps growing is named", memoryTable.Rows.Where(row => row.Memory.Average > 0).Select(row => row.Name).SequenceEqual(["Steady", "Leak"]) && memoryTable.Rows[0].Memory.Growth == 0 && memoryTable.Rows[1].DetailText.Contains("keeps growing: +1") && AppUsageHistoryService.MemoryOf(leaking[..20], minute0, minute0.AddMinutes(40), false).Values.All(memory => memory.Growth == 0));
AppUsageReport whole = AppUsageHistoryService.BuildReport(slices, minute0, minute0.AddMinutes(2), batteryOnly: false, DrainModel.Empty);
Expect("app list adds up to the graph", Math.Abs(whole.Rows.Sum(r => r.AveragePercent) - 40) < 0.01 && Math.Abs(whole.Rows.Sum(r => r.SharePercent) - 100) < 0.01);
Expect("busiest app first, other last", whole.Rows[0].Name == "B" && whole.Rows[0].MaxPercent == 30 && whole.Rows[^1].Name == AppUsageHistoryService.OtherName);
AppUsageReport half = AppUsageHistoryService.BuildReport(slices, minute0, minute0.AddSeconds(90), batteryOnly: false, DrainModel.Empty);
Expect("a selection counts only its part of a minute", half.Rows[0].Name == "A" && Math.Abs(half.Rows[0].AveragePercent - (30 * 60 + 5 * 30) / 90d) < 0.01 && half.Duration == TimeSpan.FromSeconds(90));
AppUsageReport onBattery = AppUsageHistoryService.BuildReport(slices, minute0, minute0.AddMinutes(2), batteryOnly: true, DrainModel.Empty);
Expect("battery view splits the measured drain", onBattery.Rows[0].Name == "B" && Math.Abs(onBattery.Rows[0].WattHours - 0.6) < 0.001 && Math.Abs(onBattery.Rows.Sum(r => r.WattHours) - 1) < 0.001 && Math.Abs(onBattery.Rows[^1].WattHours - 0.2) < 0.001);
var slowRow = new AppUsageRow("Editor", 1, 1, TimeSpan.Zero, 1, 1, true);
Expect("slow button text follows the app", slowRow is { CanSlow: true, SlowText: "Slow down" } && (slowRow with { IsEfficient = true }).SlowText == "Slowed" &&
    (slowRow with { IsRemembered = true }).SlowText == "Slow on battery");
Expect("no slow button for Windows itself or for rows that are no app", !(slowRow with { Name = "Desktop Window Manager" }).CanSlow && !(slowRow with { IsApp = false }).CanSlow);
Expect("no battery time gives an empty list", AppUsageHistoryService.BuildReport(slices, minute0, minute0.AddMinutes(1), batteryOnly: true, DrainModel.Empty).Rows.Count == 0);
SensorSample?[] slots = AppUsageHistoryService.BuildSlots([slices[0], Slice(180, 60, true, 1, 1, 0)], minute0, TimeSpan.FromSeconds(30), 8);
Expect("graph slots: averages, names and empty gaps", slots.Select(s => s?.CpuUsagePercent).SequenceEqual(new double?[] { 40, 40, null, null, null, null, 2, 2 }) && slots[0]!.TopCpuProcessName == "A");
Expect("dragging backwards selects the same slots", PowerTray.Controls.UsageDetailGraphControl.SelectionBetween(400, 100, 549, 11) == new GraphSelection(2, 8) &&
    PowerTray.Controls.UsageDetailGraphControl.SelectionBetween(-50, 900, 549, 11) == new GraphSelection(0, 10));

Expect("one app's line follows its own CPU", AppUsageHistoryService.BuildAppSlots(slices, minute0, TimeSpan.FromSeconds(60), 3, "B").SequenceEqual(new double?[] { 10, 30, null }));
Expect("one app's line follows its other readings too, with a gap where nobody read them", AppUsageHistoryService.BuildAppSlots(slices, minute0, TimeSpan.FromSeconds(60), 3, "A", slice => slice.AppGpuSeconds).SequenceEqual(new double?[] { 4, 4, null })
    && AppUsageHistoryService.BuildAppSlots(slices, minute0, TimeSpan.FromSeconds(60), 3, "A", _ => null).All(value => value is null));
(DateTimeOffset, DateTimeOffset) firstTime = (minute0, minute0.AddMinutes(6)), secondTime = (minute0.AddMinutes(10), minute0.AddMinutes(22));
UsageSlice[] twoTimes = [Slice(0, 360, true, 10, 5, 0) with { DrainWattHours = 1 }, Slice(600, 720, true, 80, 5, 0) with { DrainWattHours = 4 }];
UsageComparison compared = UsageComparison.Build(twoTimes, firstTime, secondTime, DrainModel.Empty), comparedOnCharger = UsageComparison.Build(twoTimes.Select(slice => slice with { OnBattery = false, DrainWattHours = 0 }).ToArray(), firstTime, secondTime, DrainModel.Empty);
Expect("two times: averages, so a longer time does not count as more", compared is { FirstWatts: > 9.99 and < 10.01, SecondWatts: > 19.99 and < 20.01, IsEstimated: false } && compared.Rows[0] is { Name: "A", Direction: 1 } && compared.Rows.All(row => row.Name != "B" || row.Cpu < 0.01) && Math.Abs(compared.Rows.Sum(row => row.Watts) - 10) < 0.01);
Expect("two times: swapped it is less, on the charger only the CPU is known, and nothing recorded is no crash", UsageComparison.Build(twoTimes, secondTime, firstTime, DrainModel.Empty).Rows[0] is { Name: "A", Direction: -1 } && comparedOnCharger is { FirstWatts: null, SecondWatts: null } && comparedOnCharger.Rows[0].Name == "A" && UsageComparison.Build([], firstTime, secondTime, DrainModel.Empty).Rows.Count == 0);
AppUsageReport gpuTable = AppUsageHistoryService.BuildTable(slices, minute0, minute0.AddMinutes(2), batteryOnly: false, DrainModel.Empty, AppColumn.Gpu);
Expect("app table: ranked by the chosen column, for the chosen time", gpuTable.Rows.Where(row => row.IsApp).Select(r => r.Name).Take(2).SequenceEqual(["A", "B"]) && Math.Abs(gpuTable.Rows[0].GpuPercent - 4) < 0.001 && Math.Abs(gpuTable.Rows.Sum(r => r.AveragePercent) - 40) < 0.01);
AppUsageReport crowd = AppUsageHistoryService.BuildTable([Slice(0, 60, true, 0, 0, 0) with { AppCpuSeconds = Enumerable.Range(1, 30).ToDictionary(i => $"App {i}", i => i * 6d), AppGpuSeconds = null }], minute0, minute0.AddMinutes(1), false, DrainModel.Empty, AppColumn.Cpu);
Expect("app table: small apps share one row and nothing gets lost", crowd.Rows.Count(row => !row.IsApp && row.Name.EndsWith("smaller apps")) == 1 && crowd.Apps.Count == 30 && Math.Abs(crowd.Rows.Sum(row => row.AveragePercent) - 46.5) < 0.001);
Expect("history: the watts of a graph count only the time on battery, and the costliest hour is found", AppUsageHistoryService.BuildSlots([Slice(0, 60, false, 1, 1, 0), Slice(60, 60, true, 1, 1, 0) with { DrainWattHours = 0.2 }], minute0, TimeSpan.FromMinutes(2), 1)[0]!.BatteryPowerWatts is { } gaveWatts && Math.Abs(gaveWatts - 12) < 0.001
    && AppUsageHistoryService.Costliest([Slice(0, 60, true, 1, 1, 0) with { DrainWattHours = 1 }, Slice(7200, 60, true, 1, 1, 0) with { DrainWattHours = 3 }], minute0, minute0.AddHours(3), TimeSpan.FromHours(1)) is { WattHours: 3 } costliest && costliest.Start.Hour == minute0.AddHours(2).LocalDateTime.Hour);
BatteryUsageBucket Block(int i, int percent, BatteryUsageBucketKind kind = BatteryUsageBucketKind.Observed, bool plugged = false, bool hasData = true) => new() { Start = minute0.AddMinutes(15 * i), End = minute0.AddMinutes(15 * (i + 1)), BatteryPercent = percent, Kind = kind, IsPluggedIn = plugged, IsCharging = plugged, HasData = hasData, PowerMode = hasData ? WindowsPowerMode.Balanced : null };
BatteryUsageBucket[] blocks = [Block(0, 80), Block(1, 70), Block(2, 69, BatteryUsageBucketKind.Sleep, hasData: false), Block(3, 68, BatteryUsageBucketKind.Sleep, hasData: false), Block(4, 90, plugged: true), Block(5, 0, hasData: false)];
Expect("history: bands join blocks, and time to come has none", BatteryHistory.Bands(blocks) is [{ Kind: GraphBandKind.Sleep } slept, { Kind: GraphBandKind.Charging }, { Kind: GraphBandKind.Plan }, { Kind: GraphBandKind.Plan }] && slept.From == minute0.AddMinutes(30) && slept.To == minute0.AddMinutes(60)
    && BatteryHistory.Levels(blocks, minute0, TimeSpan.FromMinutes(30), 4).SequenceEqual(new double?[] { 70, 68, 90, null }));
Expect("history: a chosen part counts only what was used in it", BatteryHistory.Sum(blocks, minute0, minute0.AddHours(2)) is { UsedPercent: 12, SleepPercent: 2 } batteryUse && batteryUse.OnBattery == TimeSpan.FromMinutes(30) && batteryUse.Asleep == TimeSpan.FromMinutes(30) && batteryUse.Charging == TimeSpan.FromMinutes(15)
    && BatteryHistory.Sum(blocks, minute0.AddMinutes(30), minute0.AddMinutes(45)) is { UsedPercent: 1 });

DateTimeOffset forecastDay = new(2026, 5, 5, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 5, 5)));
// Three days: 1% per quarter hour, 3% from 12:00 to 13:00.
var usualDays = new List<BatteryUsageBucket>();
for (int i = 0, percent = 2000; i < 3 * 96; i++)
{
    percent -= i % 96 is >= 48 and < 52 ? 3 : 1;
    usualDays.Add(new() { Start = forecastDay.AddDays(-3).AddMinutes(15 * i), End = forecastDay.AddDays(-3).AddMinutes(15 * i + 15), BatteryPercent = percent, HasData = true, Kind = BatteryUsageBucketKind.Observed, PowerMode = WindowsPowerMode.Balanced });
}
double?[] ahead = BatteryHistory.Forecast(usualDays, forecastDay, TimeSpan.FromMinutes(15), 96, forecastDay.AddHours(11.5), 30);
Expect("forecast: starts at the level now, loses more at the hours that usually need more, ends at 0", ahead[45] is null && ahead[46] == 30 && ahead[47] == 29 && ahead[48] == 26 && ahead[51] == 17 && ahead[52] == 16 && ahead[68] == 0 && ahead[69] is null);
Expect("forecast: none without enough days, for another day or an empty battery", BatteryHistory.Forecast(usualDays.Take(5).ToArray(), forecastDay, TimeSpan.FromMinutes(15), 96, forecastDay.AddHours(1), 50).Length == 0 && BatteryHistory.Forecast(usualDays, forecastDay, TimeSpan.FromMinutes(15), 96, forecastDay.AddDays(1), 50).Length == 0 && BatteryHistory.Forecast(usualDays, forecastDay, TimeSpan.FromMinutes(15), 96, forecastDay, 0).Length == 0);

SensorSample[] Readings(double degrees, bool? isSlowed, double memory, int minutes = 5) => Enumerable.Range(0, minutes * 30).Select(i => new SensorSample { Timestamp = minute0.AddMinutes(5).AddSeconds(-2 * i), CpuTemperatureCelsius = degrees, IsCpuSlowedByHeat = isSlowed, MemoryPercent = memory }).Reverse().ToArray();
DateTimeOffset readingsEnd = minute0.AddMinutes(5);
Expect("heat alert: hot or slowed down for 3 minutes, with the app behind it", SystemAlertRules.DescribeHeat(Readings(98, true, 50), readingsEnd, slowRow with { SharePercent = 71 }) == "98 °C for 3 minutes, and the CPU slows itself down. Most of the work: Editor, 71%."
    && SystemAlertRules.DescribeHeat(Readings(96, null, 50), readingsEnd, null) == "96 °C for 3 minutes." && SystemAlertRules.DescribeHeat(Readings(88, true, 50), readingsEnd, null) is not null
    && SystemAlertRules.DescribeHeat(Readings(94, false, 50), readingsEnd, null) is null && SystemAlertRules.DescribeHeat(Readings(99, true, 50, minutes: 2), readingsEnd, null) is null
    && SystemAlertRules.DescribeHeat([.. Readings(99, true, 50).SkipLast(30), .. Readings(80, false, 50).TakeLast(30)], readingsEnd, null) is null);
Expect("heat alert: none when the PC slept or read nothing in between", SystemAlertRules.DescribeHeat([.. Readings(98, true, 50).Where(reading => (readingsEnd - reading.Timestamp).TotalSeconds is < 10 or > 150)], readingsEnd, null) is null);
var clockWatch = new ClockWatch();
Expect("clock: sleep, small corrections and the time zone are no change, a new time is", !clockWatch.WasSet(minute0, TimeSpan.FromHours(1)) && !clockWatch.WasSet(minute0.AddHours(8), TimeSpan.FromHours(9)) && !clockWatch.WasSet(minute0.AddHours(8).AddSeconds(30), TimeSpan.FromHours(9))
    && !clockWatch.WasSet(minute0.AddHours(9).ToOffset(TimeSpan.FromHours(5)), TimeSpan.FromHours(10)) && clockWatch.WasSet(minute0.AddYears(-6), TimeSpan.FromHours(10)) && !clockWatch.WasSet(minute0.AddYears(-6).AddHours(1), TimeSpan.FromHours(11)) && clockWatch.WasSet(minute0, TimeSpan.FromHours(11)));
Expect("memory alert: only when it stays above the limit, and 0 turns it off", SystemAlertRules.IsMemoryFull(Readings(50, false, 93), readingsEnd, 90) && !SystemAlertRules.IsMemoryFull(Readings(50, false, 93), readingsEnd, 95) && !SystemAlertRules.IsMemoryFull(Readings(50, false, 93), readingsEnd, 0) && !SystemAlertRules.IsMemoryFull([], readingsEnd, 90));
Expect("done message: time, CPU and battery, and only what is known", PowerTray.ViewModels.MainViewModel.DescribeDone(TimeSpan.FromMinutes(133), slowRow with { AveragePercent = 61, WattHours = 14.2 }, 71) == $"It ran 2h 13m with 61% CPU on average and used about {14.2:N1} Wh of the battery, 20% of a full one."
    && PowerTray.ViewModels.MainViewModel.DescribeDone(TimeSpan.FromSeconds(50), null, null) == "It ran 50s.");

Expect("fewer processors: the slow ones first", ProcessorLimits.MaskFor(3, [true, true, false, false, true, false], 6) == 0b101100 && ProcessorLimits.MaskFor(5, [true, true, false, false, true, false], 6) == 0b101111 && ProcessorLimits.MaskFor(2, [], 4) == 0b11);
using (var worker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c set /p x=") { RedirectStandardInput = true, CreateNoWindow = true })!)
{
    var limits = new ProcessorLimits();
    (int, long)[] own = [(worker.Id, worker.StartTime.ToFileTime())];
    long Processors() { worker.Refresh(); return worker.ProcessorAffinity; }
    long before = Processors();
    limits.Limit("Worker", 1, own);
    bool isLimited = System.Numerics.BitOperations.PopCount((ulong)Processors()) == 1 && limits.Apps.Contains("worker");
    limits.Limit("Worker", 2, own);
    bool isChanged = System.Numerics.BitOperations.PopCount((ulong)Processors()) == Math.Min(2, Environment.ProcessorCount);
    limits.Limit("Other", 1, [(worker.Id, 12345)]); // The number of a process that ended meanwhile.
    limits.RestoreAll();
    Expect("a limited app gets its processors back", isLimited && isChanged && Processors() == before && limits.Apps.Count == 0);
    worker.StandardInput.WriteLine();
    worker.WaitForExit();
}

string busyFolder = Directory.CreateTempSubdirectory("powertray-busy-").FullName, busyFile = Path.Combine(busyFolder, "busy.json");
File.WriteAllText(busyFile, "old");
Stream scanner = new FileStream(busyFile, FileMode.Open, FileAccess.Read, FileShare.Read);
Task letsGo = Task.Delay(60).ContinueWith(_ => scanner.Dispose());
SettingsService.WriteAllTextAtomic(busyFile, "new");
await letsGo;
Expect("saving waits for a program that looks at the file", File.ReadAllText(busyFile) == "new" && !File.Exists(busyFile + ".tmp"));
Directory.Delete(busyFolder, recursive: true);

// The power plan of an app. The plans here are only numbers in this test, Windows is never asked.
string planFolder = Directory.CreateTempSubdirectory("powertray-plan-").FullName;
{
    var planSettings = new SettingsService(Path.Combine(planFolder, "settings.json"));
    planSettings.Load();
    planSettings.Current.AppRules = [new AppRule("Solver", Plan: WindowsPowerMode.BestPerformance), new AppRule("Notes", Plan: WindowsPowerMode.BestPowerEfficiency), new AppRule("Few", Processors: 2)];
    var plans = new Dictionary<bool, WindowsPowerMode> { [true] = WindowsPowerMode.Balanced, [false] = WindowsPowerMode.BestPowerEfficiency };
    AppPowerPlan Start() => new(planSettings, pluggedIn => plans[pluggedIn], (pluggedIn, mode) => { plans[pluggedIn] = mode; return Task.CompletedTask; });
    AppPowerPlan plan = Start();
    HashSet<string> none = ["Few"], solver = ["Solver", "Notes", "Few"];
    await plan.UpdateAsync(none, true);
    bool isQuiet = plans[true] == WindowsPowerMode.Balanced && plan.Current is null;
    await plan.UpdateAsync(solver, true);
    bool isStronger = plans[true] == WindowsPowerMode.BestPerformance;
    await plan.UpdateAsync(none, true);
    Expect("an app's power plan comes with the app and goes with it, the strongest one of several", isQuiet && isStronger && plans[true] == WindowsPowerMode.Balanced && plan.Current is null);

    await plan.UpdateAsync(solver, true);
    await plan.UpdateAsync(solver, false);
    bool isBoth = plans[true] == WindowsPowerMode.Balanced && plans[false] == WindowsPowerMode.BestPerformance;
    await plan.UpdateAsync(solver, false, isAllowed: false);
    Expect("unplugged it moves to the plan for the battery, and Save battery ends it", isBoth && plans[false] == WindowsPowerMode.BestPowerEfficiency);

    await plan.UpdateAsync(solver, true);
    bool isWaiting = plan.Waits(true, WindowsPowerMode.BestPowerEfficiency) && !plan.Waits(false, WindowsPowerMode.Balanced) && plans[true] == WindowsPowerMode.BestPerformance;
    await Start().UpdateAsync(none, true); // As after a crash.
    Expect("a Wi-Fi profile waits until the app is done, also after a restart", isWaiting && plans[true] == WindowsPowerMode.BestPowerEfficiency);

    await plan.UpdateAsync(solver, true);
    plans[true] = WindowsPowerMode.Balanced;
    plan.UserChose();
    await plan.UpdateAsync(solver, true);
    bool isChosen = plans[true] == WindowsPowerMode.Balanced;
    await plan.UpdateAsync(none, true);
    await plan.UpdateAsync(solver, true);
    bool isBack = plans[true] == WindowsPowerMode.BestPerformance;
    plans[true] = WindowsPowerMode.BestPowerEfficiency; // In Windows' own settings.
    await plan.UpdateAsync(none, true);
    Expect("a plan the user clicks stays until the app is started again, one from Windows' settings too", isChosen && isBack && plans[true] == WindowsPowerMode.BestPowerEfficiency);
}

Directory.Delete(planFolder, recursive: true);

DrainModel drain = DrainModel.Empty;
var random = new Random(1);
for (int i = 0; i < 100; i++) AddDrain(i % 40);
Expect("too little time on battery: rule of thumb", drain.Learned() is null && drain.Shares(20, 80, 50, 20) == (0.4, 0, 0));
for (int i = 0; i < 200; i++) AddDrain(i % 40);
Expect("learns idle watts and watts per CPU percent", drain.Learned() is { } learned && Math.Abs(learned.IdleWatts - 8) < 0.5 && Math.Abs(learned.WattsPerCpuPercent - 0.5) < 0.03 && Math.Abs(drain.Shares(20, null, null, 18).Cpu - 10 / 18d) < 0.03);
DrainModel steady = Enumerable.Range(0, 300).Aggregate(DrainModel.Empty, (model, i) => model.Add(10 + i % 2, 12));
DrainModel backwards = Enumerable.Range(0, 300).Aggregate(DrainModel.Empty, (model, i) => model.Add(i % 40, 30 - 0.5 * (i % 40)));
Expect("steady or senseless readings are not learned from", steady.Learned() is null && backwards.Learned() is null);
DrainModel lit = DrainModel.Empty;
for (int i = 0; i < 300; i++) lit = lit.Add(i % 40, 6 + 0.5 * (i % 40) + 0.04 * (i % 7 * 15) + (random.NextDouble() - 0.5) * 2, i % 7 * 15);
Expect("learns the screen apart from the CPU", lit.Learned() is { } screen && Math.Abs(screen.IdleWatts - 6) < 0.5 && Math.Abs(screen.WattsPerCpuPercent - 0.5) < 0.03 && Math.Abs(screen.WattsPerBrightnessPercent - 0.04) < 0.006);
Expect("the parts never exceed the drain", lit.Shares(100, 100, 100, 5) is { Cpu: 0.85, Screen: > 0 and <= 0.1001 } most && most.Cpu + most.Screen + most.Gpu <= 0.9501);
DrainModel together = Enumerable.Range(0, 300).Aggregate(DrainModel.Empty, (model, i) => model.Add(i % 40, 6 + 0.6 * (i % 40), 2.5 * (i % 40)));
Expect("screen and CPU that always change together are not told apart", together.Learned() is { WattsPerBrightnessPercent: 0 });
Expect("the drain model is saved whole, and an older one is recognised", System.Text.Json.JsonSerializer.Deserialize<DrainModel>("{\"Minutes\":5,\"Cpu\":1,\"Watts\":2,\"CpuCpu\":3,\"CpuWatts\":4}") is { IsUsable: false } && System.Text.Json.JsonSerializer.Deserialize<DrainModel>(System.Text.Json.JsonSerializer.Serialize(lit)) is { IsUsable: true } copy && copy.Learned() == lit.Learned());
DrainModel gaming = Enumerable.Range(0, 400).Aggregate(DrainModel.Empty, (model, i) => model.Add(i % 40, 5 + 0.4 * (i % 40) + 0.03 * (i % 7 * 15) + 0.25 * (i % 11 * 8) + (random.NextDouble() - 0.5) * 2, i % 7 * 15, i % 11 * 8));
Expect("learns the GPU apart from the CPU and screen", gaming.Learned() is { } all3 && Math.Abs(all3.IdleWatts - 5) < 0.6 && Math.Abs(all3.WattsPerCpuPercent - 0.4) < 0.03 && Math.Abs(all3.WattsPerBrightnessPercent - 0.03) < 0.006 && Math.Abs(all3.WattsPerGpuPercent - 0.25) < 0.02);
AppUsageReport gameReport = AppUsageHistoryService.BuildReport([Slice(0, 3600, true, 5, 1, 0) with { DrainWattHours = 30, Brightness = 50, GpuPercent = 60, AppGpuSeconds = new() { ["Game"] = 55 * 3600, ["A"] = 5 * 3600 } }], minute0, minute0.AddHours(1), true, gaming);
Expect("an app that mostly uses the GPU gets its part of the drain", gameReport.Rows[0].Name == "Game" && Math.Abs(gameReport.Rows[0].WattHours - 60 * 0.25 * 55 / 60) < 1 && Math.Abs(gameReport.Rows.Sum(r => r.WattHours) - 30) < 0.001 && gameReport.Rows[^1].Note == "Wi-Fi, idle");
AppUsageReport litReport = AppUsageHistoryService.BuildReport([Slice(0, 3600, true, 20, 0, 0) with { DrainWattHours = 20, Brightness = 60 }], minute0, minute0.AddHours(1), true, lit);
Expect("the screen gets its own row and everything adds up", litReport.Rows.Select(r => r.Name).SequenceEqual(["A", "Screen", "Other hardware"]) && Math.Abs(litReport.Rows.Sum(r => r.SharePercent) - 100) < 0.001 && litReport.Rows[1].DetailText == "Avg brightness 60%");
void AddDrain(double cpu) => drain = drain.Add(cpu, 8 + 0.5 * cpu + (random.NextDouble() - 0.5) * 4);

UsageSlice[] busy = Enumerable.Range(0, 10).Select(i => Slice(i * 60, 60, true, 35, 2, 1)).ToArray();
DateTimeOffset busyEnd = minute0.AddMinutes(10);
Expect("alert names the app that keeps the CPU busy", AppDrainAlertRules.Check(busy, busyEnd, 20, DrainModel.Empty) is { Name: "A" } alert && AppDrainAlertRules.Describe(alert, TimeSpan.FromMinutes(45)) is { } alertText && alertText.StartsWith("A has averaged 35% CPU for 10 min on battery") && alertText.EndsWith("Without it: about 45 min more."));
Expect("no app alert below the limit, on the charger or after a short time",
    AppDrainAlertRules.Check(busy, busyEnd, 40, DrainModel.Empty) is null &&
    AppDrainAlertRules.Check([.. busy[..9], Slice(540, 60, false, 35, 2, 1)], busyEnd, 20, DrainModel.Empty) is null &&
    AppDrainAlertRules.Check(busy[..5], busyEnd, 20, DrainModel.Empty) is null);

Expect("busy apps nobody uses are found when the battery is low", Idle(busy).SequenceEqual(["A"]) && Idle(busy, "A").Length == 0 && Idle(busy[..3]).Length == 0);
string[] Idle(UsageSlice[] slices, params string[] inUse) => BatteryTimeRules.FindIdleDrainers(slices, busyEnd, BatteryTimeRules.BusyWindow, inUse.ToHashSet(), DrainModel.Empty).Select(row => row.Name).ToArray();
UsageSlice[] halfHour = Enumerable.Range(0, 30).Select(i => Slice(i * 60, 60, true, 12, i == 3 ? 100 : i == 4 ? 90 : 0.5, 1)).ToArray();
AppUsageRow? Forgotten(UsageSlice[] slices, params string[] inUse) => BatteryTimeRules.FindForgotten(slices, minute0.AddMinutes(30), TimeSpan.FromMinutes(30), inUse.ToHashSet(), DrainModel.Empty);
Expect("a forgotten job: busy all the time, not used and on battery", Forgotten(halfHour) is { Name: "A" } job && Forgotten(halfHour, "A") is null && Forgotten(halfHour[10..]) is null && Forgotten([.. halfHour[..20], .. halfHour[20..].Select(slice => slice with { OnBattery = false })]) is null &&
    BatteryTimeRules.DescribeForgotten(job, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(20)) is { } jobText && jobText.StartsWith("A has been busy for 30 min on battery while you were not using it: 12% CPU, about ") && jobText.EndsWith("Without it: about 20 min more."));
UsageSlice[] slowdown = [.. busy, .. Enumerable.Range(10, 6).Select(i => Slice(i * 60, 60, true, 5, 2, 1))];
Expect("before and after slowing an app down", BatteryTimeRules.CompareSlowdown(slowdown, "a", busyEnd, minute0.AddMinutes(16), gaming) is { } effect && Math.Abs(effect.BeforePercent - 35) < 0.01 && Math.Abs(effect.AfterPercent - 5) < 0.01 && Math.Abs(effect.WattsSaved!.Value - 12) < 1);
Expect("no comparison too early or for an app that did nothing", BatteryTimeRules.CompareSlowdown(slowdown, "A", busyEnd, busyEnd.AddMinutes(1), gaming) is null && BatteryTimeRules.CompareSlowdown(slowdown, "C", busyEnd, minute0.AddMinutes(16), gaming) is null);

IReadOnlyList<PowerRequest> awake = PowerRequests.Parse("""
    DISPLAY:
    [PROCESS] \Device\HarddiskVolume3\Users\someone\App\player.exe
    Video playback

    SYSTEM:
    [DRIVER] Realtek Audio (HDAUDIO\FUNC_01&VEN_10EC)
    An audio stream is currently in use.
    [PROCESS] \Device\HarddiskVolume3\Users\someone\App\player.exe
    [SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (wuauserv)

    AWAYMODE:
    None.

    PERFBOOST:
    [DRIVER] Legacy Kernel Caller

    """);
Expect("what keeps the PC awake: names and reasons, no paths", string.Join("; ", awake) == "player (Video playback); Realtek Audio (An audio stream is currently in use.); wuauserv service");
Expect("nothing keeps the PC awake", PowerRequests.Parse("DISPLAY:\r\nNone.\r\n\r\nSYSTEM:\r\nNone.\r\n").Count == 0);

SleepSession? standby = SleepReport.Parse(507, System.Xml.Linq.XElement.Parse("<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><EventData><Data Name='DripsResidencyInUs'>27614062288</Data><Data Name='DurationInUs'>27748073865</Data><Data Name='NonResiliencyTimeInUs'>18446743824086822126</Data></EventData></Event>"), "The system is exiting Modern Standby\nReason: Lid.");
Expect("sleep records: length, deep sleep and what ended it", standby is { WokenBy: "Lid" } && Math.Abs(standby.Length.TotalHours - 7.7) < 0.1 && SleepReport.Describe([standby]) == " 100% of it was deep sleep. Woken by: Lid.");
Expect("a restless night is described", SleepReport.Describe([new(TimeSpan.FromHours(1), TimeSpan.Zero, "Network"), new(TimeSpan.FromHours(1), TimeSpan.Zero, "Network"), standby! with { DeepSleep = TimeSpan.FromHours(1) }]) is { } restless && restless.Contains("Only 1") && restless.Contains("Interrupted 2 times (Network).") && SleepReport.Describe([]) == "");

SleepSession? night = SleepReport.Parse(507, System.Xml.Linq.XElement.Parse("<Event><System><TimeCreated SystemTime='2026-12-30T08:13:00.0000000Z' /></System><EventData><Data Name='DripsResidencyInUs'>10000000000</Data><Data Name='DurationInUs'>27748073865</Data><Data Name='ScreenOffEnergyCapacityAtStart'>53164</Data><Data Name='BatteryRemainingCapacityOnExit'>49164</Data><Data Name='BatteryFullChargeCapacityOnExit'>68607</Data></EventData></Event>"), "Reason: Lid.");
Expect("one sleep: end, loss and why", night is { LostWattHours: 4, IsBad: true } && Math.Abs(night.LostPercent!.Value - 5.83) < 0.01 && night.Woke.UtcDateTime == new DateTime(2026, 12, 30, 8, 13, 0) &&
    night.DetailText.Contains("something kept the PC busy") && night.DetailText.Contains($"{0.8:N1}% per hour") && night.LengthText.EndsWith(", woken by: Lid"));
Expect("a sleep without battery numbers or on the charger", standby is { ValueText: "Loss not recorded", IsBad: false } && (standby with { LostPercent = -3, LostWattHours = -2 }).ValueText == "Charged");
SleepSession Night(int daysAgo, double lost, double deep, double hours = 4) => new(TimeSpan.FromHours(hours), TimeSpan.FromHours(hours * deep), "Lid") { Woke = new DateTimeOffset(DateTime.Today.AddDays(-daysAgo).AddHours(8)), LostPercent = lost };
SleepSession[] badNights = [Night(9, 0, 1), Night(2, 4, 0.5), Night(2, 5, 0.5), Night(1, 9, 0.5), Night(0, 12, 0.5), Night(0, 0.1, 1, 0.1)];
Expect("tip after three bad nights in a row", SleepReport.Tip(badNights).StartsWith("The last 3 nights on battery cost 10% each. Something keeps the PC busy") && SleepReport.Tip(badNights.Select(bad => bad with { DeepSleep = bad.Length })).Contains("hibernate sooner"));
Expect("no tip when one of them was fine", SleepReport.Tip([.. badNights[..3], Night(1, 1, 1), badNights[4]]) == "" && SleepReport.Tip(badNights[3..]) == "");
string Reason(string number, string text) => SleepReport.Parse(507, System.Xml.Linq.XElement.Parse($"<Event><EventData><Data Name='DurationInUs'>27748073865</Data><Data Name='Reason'>{number}</Data></EventData></Event>"), $"Reason: {text}.")!.WokenBy;
Expect("wake reasons in plain words", Reason("55", "Austerity Battery Drain Budget Exceeded") == "Windows, to stop a high battery loss" && Reason("16777220", "16777220") == "" && Reason("15", "Lid") == "Lid");
DateTimeOffset nightDay = new(night!.Woke.LocalDateTime.Date);
Expect("the day's list leaves out moments and other days", SleepReport.LongerThanAMoment([night, night with { Length = TimeSpan.FromSeconds(48) }, night with { Woke = night.Woke.AddDays(2) }], nightDay, nightDay.AddDays(1)).Count == 1);

// 1 Wh per minute is 60 W, and A takes the rule of thumb's share of it.
IReadOnlyDictionary<string, AppCost> extra = BatteryTimeRules.Costs(busy, busyEnd, 60, DrainModel.Empty);
double appWatts = AppUsageHistoryService.BuildReport(busy, minute0, busyEnd, true, DrainModel.Empty).Rows[0].WattHours * 6;
Expect("minutes gained by closing an app", Math.Abs(extra["A"].Time.TotalHours - (60 / (60 - appWatts) - 1)) < 0.001 && Math.Abs(extra["A"].Watts - appWatts) < 0.001 && extra["A"].Time > extra["B"].Time);
IReadOnlyDictionary<string, AppCost> known = BatteryTimeRules.Costs(busy, busyEnd, 60, DrainModel.Empty, [new AppTestResult("a", DateTime.Today, "", appWatts * 1.2)]);
Expect("measured watts replace the estimate, unless the app does something very different now", known["A"].IsMeasured && Math.Abs(known["A"].Watts - appWatts * 1.2) < 0.001 && known["A"].Time > extra["A"].Time && !known["B"].IsMeasured &&
    BatteryTimeRules.Costs(busy, busyEnd, 60, DrainModel.Empty, [new AppTestResult("A", DateTime.Today, "", appWatts / 5)])["A"] == extra["A"]);
Expect("no minutes gained without battery readings", BatteryTimeRules.Costs([Slice(0, 600, false, 35, 2, 1)], busyEnd, 60, DrainModel.Empty).Count == 0);

UsageSlice[] session = [Slice(0, 60, true, 90, 1, 1), Slice(60, 600, false, 9, 9, 1), .. Enumerable.Range(11, 8).Select(i => Slice(i * 60, 60, true, 30, 10, 1)), Slice(1140, 60, false, 5, 5, 1), .. Enumerable.Range(20, 10).Select(i => Slice(i * 60, 60, true, 30, 10, 1)), Slice(1800, 5, false, 5, 5, 1)];
Expect("summary covers the last time on battery, over a short plug-in", BatteryTimeRules.SummarizeSession(session, minute0.AddSeconds(1805), DrainModel.Empty) is { DrainWattHours: > 0 } summary && Math.Abs(summary.BatteryDuration.TotalMinutes - 18) < 0.01 && BatteryTimeRules.TopApps(summary, 5).Select(app => app.Name).SequenceEqual(["A", "B"]) && BatteryTimeRules.TopApps(summary, 1).Count() == 1);
DateTimeOffset sessionEnd = minute0.AddSeconds(1805);
string since = BatteryTimeRules.DescribeSinceUnplugged(session[..^1], sessionEnd, DrainModel.Empty);
Expect("since unplugged: time and the two largest apps", since.StartsWith("18 min on battery, ") && since.EndsWith(", most by A and B") && BatteryTimeRules.DescribeSinceUnplugged([Slice(0, 60, true, 30, 10, 1)], sessionEnd, DrainModel.Empty) == "");
Expect("charging while asleep starts a new session", BatteryTimeRules.DescribeSinceUnplugged([Slice(0, 300, true, 30, 10, 1), Slice(1200, 5, false, 5, 5, 1), Slice(1205, 595, true, 30, 10, 1)], sessionEnd, DrainModel.Empty).StartsWith("9 min on battery"));
Expect("sleep before plugging in still ends the session with a summary", BatteryTimeRules.SummarizeSession([Slice(0, 900, true, 30, 10, 1), Slice(1700, 5, false, 5, 5, 1)], sessionEnd, DrainModel.Empty)?.BatteryDuration.TotalMinutes is 15);
Expect("no summary after a few minutes", BatteryTimeRules.SummarizeSession(session[^4..], minute0.AddSeconds(1805), DrainModel.Empty) is null);

DateTimeOffset weekEnd = minute0.AddDays(14);
UsageSlice Hour(double daysAgo, double a, double b) => Slice((14 - daysAgo) * 86400, 7200, true, a, b, 1);
UsageSlice[] weeks = [Hour(10, 20, 10), Hour(3, 20, 5)];
string[] weekly = WeeklyReport.Describe(weeks, weekEnd, DrainModel.Empty)!.Split(Environment.NewLine);
Expect("weekly report: total, order and change", weekly.Length == 3 && weekly[0].Contains("in 2h 0m on battery (week before: ") && weekly[1].StartsWith("A: ") && weekly[2].StartsWith("B: ") && weekly[2].EndsWith("% less"));
Expect("weekly report: the first week has nothing to compare", WeeklyReport.Describe(weeks[1..], weekEnd, DrainModel.Empty) is { } firstWeek && !firstWeek.Contains("before") && !firstWeek.Contains("new"));
Expect("weekly report: an app that is new, and too little time on battery", WeeklyReport.Describe([Hour(10, 20, 0), weeks[1]], weekEnd, DrainModel.Empty)!.EndsWith(", new") && WeeklyReport.Describe([Slice(13 * 86400, 1800, true, 20, 5, 1)], weekEnd, DrainModel.Empty) is null);
var monday = new DateTimeOffset(new DateTime(2026, 12, 28, 9, 0, 0));
Expect("weekly report comes once a week, from Monday on", WeeklyReport.IsDue(null, monday) && WeeklyReport.IsDue(monday.AddDays(-1), monday) && !WeeklyReport.IsDue(monday, monday.AddDays(6)) && WeeklyReport.IsDue(monday.AddDays(6), monday.AddDays(7)));

DateTimeOffset noon = new(DateTime.Today.AddHours(12.5));
UsageSlice At(DateTimeOffset time, bool battery, double a, double b) => Slice((time - minute0).TotalSeconds, 600, battery, a, b, 0);
AppHistory appHistory = AppHistory.Build([At(noon.AddDays(-20), true, 90, 0), At(noon.AddDays(-3), true, 30, 10), At(noon.AddDays(-1).AddHours(2), false, 40, 0), At(noon.AddDays(-1), true, 0, 10)], "A", noon.AddHours(3), DrainModel.Empty);
Expect("history of one app: battery use on the right days", appHistory.Days.Count == 14 && appHistory.Days.Count(day => day.Value > 0) == 1 && appHistory.Days[10].Value > 0 && appHistory.Days[12].ToolTip.Contains("0% of the battery use") && appHistory.Days[13].ToolTip.EndsWith("no time on battery recorded"));
Expect("history of one app: busy hours, also while plugged in", appHistory.Hours[14].Value == 40 && appHistory.Hours[12].Value == 15 && appHistory.Hours[3].ToolTip.EndsWith("nothing recorded") && appHistory.Summary.EndsWith("Busiest around 14:00."));
// Runs: short pauses join, a long one splits, tiny use is left out, and reading the minutes again after a restart adds nothing twice.
string runsFolder = Directory.CreateTempSubdirectory("powertray-runs-").FullName;
string runsPath = Path.Combine(runsFolder, "app-runs.jsonl");
UsageSlice[] work = [Slice(0, 60, true, 30, 1.5, 0), Slice(60, 60, true, 10, 0, 0), Slice(240, 60, true, 20, 0, 0), Slice(900, 60, false, 40, 0, 0), Slice(1500, 60, false, 0, 0, 5)];
var runLog = new AppRunLog(runsPath);
foreach (UsageSlice minute in work[..4]) runLog.Add(minute, DrainModel.Empty);
Expect("runs: pauses, averages and the one still going on", runLog.Of("a") is [{ Seconds: 60, MaxPercent: 40, WattHours: 0 }, { Seconds: 300, MaxPercent: 30, BatterySeconds: 180 } first] && Math.Abs(first.AveragePercent - 12) < 0.01 && first.WattHours > 0 && runLog.Of("B").Count == 0);
runLog.Add(work[4], DrainModel.Empty);
runLog.Save(DateTimeOffset.Now);
var reloaded = new AppRunLog(runsPath);
reloaded.Load(work, DrainModel.Empty, DateTimeOffset.Now);
reloaded.Save(DateTimeOffset.Now);
Expect("runs: kept over a restart, none twice", reloaded.Of("A").Count == 2 && File.ReadAllLines(runsPath).Length == 2);
Directory.Delete(runsFolder, recursive: true);

// Scripts count for the terminal they were started in, and stay readable by themselves.
UsageSlice[] scripts = [Slice(0, 60, true, 30, 10, 0) with { Starters = new() { ["A"] = "Terminal" }, AppDiskMegabytes = new() { ["A"] = 500, ["B"] = 1500 } }, Slice(60, 60, true, 5, 30, 5) with { AppDiskMegabytes = new() { ["B"] = 200, ["C"] = 0.01 } }];
IReadOnlyList<UsageSlice> groupedScripts = AppUsageHistoryService.GroupScripts(scripts);
Expect("script groups: the script counts for its terminal, and only while it was started there", groupedScripts[0].AppCpuSeconds["Terminal"] == 1800 && !groupedScripts[0].AppCpuSeconds.ContainsKey("A") && groupedScripts[0].AppGpuSeconds!["Terminal"] == 240 && groupedScripts[0].AppDiskMegabytes!["Terminal"] == 500 && groupedScripts[1].AppCpuSeconds["A"] == 300 && scripts[0].AppCpuSeconds.ContainsKey("A"));
var scriptRuns = new AppRunLog(Path.Combine(checksRoot, "script-runs.jsonl"));
scriptRuns.Add(scripts[0], DrainModel.Empty);
Expect("script groups: the terminal's page lists the runs of its scripts, with their names", scriptRuns.Of("Terminal").Count == 0 && scriptRuns.Of("Terminal", isGrouped: true) is [{ App: "A", Starter: "Terminal" }] && scriptRuns.Of("A").Count == 1);
Dictionary<string, double> diskUse = AppUsageHistoryService.SumDisk(scripts, minute0.AddSeconds(30), minute0.AddSeconds(120), batteryOnly: false);
IReadOnlyList<AppUsageRow> diskRows = AppUsageHistoryService.BuildTable(scripts, minute0.AddSeconds(30), minute0.AddSeconds(120), false, DrainModel.Empty, AppColumn.Disk).Rows;
Expect("disk use per app: only the chosen part, largest first", diskUse["B"] == 950 && diskUse["A"] == 250 && diskRows is [{ Name: "B", DiskMegabytes: 950 }, { Name: "A" }, ..] && diskRows.All(row => row.NetworkMegabytes is null));

// The battery lasts shorter: who is to blame.
DateTimeOffset changeNow = DateTime.Today.AddHours(12); // Some of it counts days: the hour it runs at may not matter.
UsageSlice DayHour(double daysAgo, double watts, double brightness, params (string App, double Cpu)[] apps) => new(changeNow.AddDays(-daysAgo), 3600, true, apps.Sum(app => app.Cpu), 0, watts, apps.ToDictionary(app => app.App, app => app.Cpu * 3600), Brightness: brightness);
UsageSlice[] usual = Enumerable.Range(4, 6).Select(day => DayHour(day, 8, 40, ("Browser", 4), ("Mail", 1))).ToArray();
string? Change(params UsageSlice[] recent) => BatteryChange.Describe([.. usual, .. recent], changeNow, DrainModel.Empty);
string? newApp = Change(DayHour(1, 16, 40, ("Browser", 4), ("Mail", 1), ("Miner", 25)), DayHour(2, 16, 40, ("Browser", 4), ("Mail", 1), ("Miner", 25)));
Expect($"battery change: names the new app ({newApp})", newApp is not null && newApp.Contains("Miner, which is new") && newApp.Contains("50% shorter") && !newApp.Contains("Mail"));
string? brighter = Change(DayHour(1, 14, 90, ("Browser", 4), ("Mail", 1)), DayHour(2, 14, 90, ("Browser", 4), ("Mail", 1)));
Expect($"battery change: a brighter screen ({brighter})", brighter?.Contains("90% bright instead of 40%") == true);
Expect("battery change: nothing to tell when it is the same, better, too short to know, or away", Change(DayHour(1, 8.5, 40, ("Browser", 4)), DayHour(2, 9, 40, ("Browser", 4))) is null && Change(DayHour(1, 4, 40, ("Browser", 4)), DayHour(2, 4, 40, ("Browser", 4))) is null &&
    Change(DayHour(1, 20, 40, ("Miner", 25)) with { Seconds = 1800 }) is null && Change(DayHour(1, 20, 40, ("Miner", 25)) with { Away = true }, DayHour(2, 20, 40, ("Miner", 25)) with { Away = true }) is null && BatteryChange.Describe([], changeNow, DrainModel.Empty) is null);

// An update that made an app busier.
AppVersion oldVersion = new("app.exe", "1.0.0.0", changeNow.AddDays(-9));
AppVersion newVersion = AppVersions.Next(oldVersion, [("APP.EXE", new Version(1, 0, 0, 0)), ("app.exe", new Version(2, 0, 0, 0)), ("helper.exe", new Version(9, 0))], changeNow.AddDays(-3))!;
Expect("app versions: an update is a higher number of the same file", newVersion is { Version: "2.0.0.0", Before: "1.0.0.0", IsTold: false } && newVersion.Since == changeNow.AddDays(-3) && AppVersions.Next(newVersion, [("app.exe", new Version(1, 0, 0, 0))], changeNow) == newVersion &&
    AppVersions.Next(newVersion, [("other.exe", new Version(5, 0))], changeNow) == newVersion && AppVersions.Next(null, [("x.exe", null), ("app.exe", new Version(1, 0, 0, 0))], changeNow.AddDays(-9)) == oldVersion && AppVersions.Next(null, [], changeNow) is null);
string? Updated(params double[] cpu) => AppVersions.Describe("Browser", newVersion, [.. usual, .. cpu.Select((percent, i) => DayHour(2.5 - i * 0.1, 8, 40, ("Browser", percent)))], null);
string? worse = Updated(9, 9, 9);
Expect($"app versions: a new version that works more ({worse})", worse is not null && worse.Contains("1.0.0.0 to 2.0.0.0") && worse.Contains($"{9.0:N1}% CPU") && worse.Contains($"{4.0:N1}%"));
Expect("app versions: not for one long job, a small change, too little use, or twice", Updated(4, 90, 4) is null && Updated(5, 5, 5) is null && Updated(9) is null && AppVersions.Describe("Browser", newVersion with { IsTold = true }, usual, null) is null && AppVersions.Describe("Browser", oldVersion, usual, null) is null);
string versionsPath = Path.Combine(checksRoot, "app-versions.json");
string ownFile = Environment.ProcessPath!;
new AppVersions(versionsPath).Update(new Dictionary<string, IReadOnlyList<string>> { ["Checks"] = [ownFile, ownFile], ["Gone"] = [Path.Combine(checksRoot, "none.exe")] }, changeNow);
var versionsAgain = new AppVersions(versionsPath);
IReadOnlyDictionary<string, AppVersion> readVersions = versionsAgain.Update(new Dictionary<string, IReadOnlyList<string>>(), changeNow);
Expect("app versions: kept over a restart, none for a file that is gone", readVersions.Count == 1 && readVersions["checks"].File.Equals(Path.GetFileName(ownFile), StringComparison.OrdinalIgnoreCase));

// What to do: the largest gains first, each app once.
UsageSlice[] tipWeek = [.. Enumerable.Range(1, 5).Select(day => DayHour(day, 10, 80, ("Browser", 20), ("Mail", 1), ("Work", 20))), .. Enumerable.Range(1, 5).Select(day => DayHour(day - 0.2, 5, 0, ("Chat", 20)) with { Away = true, Brightness = null })];
var advice = SavingTips.FromUse(tipWeek, changeNow, DrainModel.Empty, ["Browser"], new HashSet<string> { "Work" });
IReadOnlyList<SavingTip> best = SavingTips.Best([new(SavingTipKind.Sleep, "s", "s"), .. advice.Tips, null]);
Expect($"tips: {string.Join("; ", best.Select(tip => $"{tip.Title} {tip.GainText}"))}", advice.Days == 5 && advice.OnBattery == TimeSpan.FromHours(10) && best[0] is { Kind: SavingTipKind.CloseWhenAway, App: "Chat" } && best[0].GainText.StartsWith("saves ") &&
    best.Any(tip => tip is { Kind: SavingTipKind.Brightness, Value: 60 }) && best.All(tip => tip.App is not ("Browser" or "Work")));
Expect("tips: an app that is not slowed yet, and nothing with little time on battery", SavingTips.FromUse(tipWeek, changeNow, DrainModel.Empty, [], new HashSet<string>()).Tips.Count(tip => tip.Kind == SavingTipKind.SlowOnBattery) == 2 && SavingTips.FromUse(tipWeek[..1].Select(slice => slice with { Seconds = 1800 }).ToArray(), changeNow, DrainModel.Empty, [], new HashSet<string>()).Tips.Count == 0);
StartupApp Starter(string name, bool isOn = true, bool isForEveryone = false) => new(name, "", "Registry", isForEveryone, isOn, "Run", name);
Expect("tips: the heaviest startup app that can be turned off", SavingTips.FromStartup(new Dictionary<StartupApp, StartupCost> { [Starter("All", isForEveryone: true)] = new("", 90, 0), [Starter("Off", isOn: false)] = new("", 80, 0), [Starter("Heavy")] = new("", 45, 0), [Starter("Light")] = new("", 25, 0) })?.App == "Heavy" && SavingTips.FromStartup(new Dictionary<StartupApp, StartupCost> { [Starter("Light")] = new("", 5, 0) }) is null);

// Alerts: quiet apps, and what waited for the end of a film.
UsageSlice[] busyMinutes = Enumerable.Range(0, 11).Select(i => new UsageSlice(changeNow.AddMinutes(i - 11), 60, true, 80, 0, 0.1, new() { ["Calc"] = 50 * 60, ["Tool"] = 30 * 60 })).ToArray();
Expect("quiet app: the next one is named instead", AppDrainAlertRules.Check(busyMinutes, changeNow, 20, DrainModel.Empty)?.Name == "Calc" && AppDrainAlertRules.Check(busyMinutes, changeNow, 20, DrainModel.Empty, new HashSet<string> { "Calc" })?.Name == "Tool");
Alert Held(string title) => new(title, "text", TimeSpan.FromSeconds(1), []);
var showAll = new AlertButton("Show", "", () => { });
Alert one = Held("One"), both = Alert.Combine([(new DateTime(2026, 12, 31, 20, 5, 0), one), (new DateTime(2026, 12, 31, 21, 7, 0), Held("Two"))], showAll);
Expect("held alerts: one stays as it is, more become a list", Alert.Combine([(DateTime.Now, one)], showAll) == one && both.Message == $"20:05  One{Environment.NewLine}21:07  Two" && both.Buttons.Count == 1);

// Settings for another PC.
var oldPc = new SettingsService(Path.Combine(checksRoot, "here", "settings.json"));
oldPc.Load();
bool wasNew = oldPc.IsNew;
oldPc.Current.MemoryAlertPercent = 77;
oldPc.Current.EncryptedBiosSetupPassword = "secret-value";
oldPc.Current.UseBiosSetupPassword = true;
oldPc.Current.CctkPath = "C:\\own-path.exe";
oldPc.Current.EnableHwinfoPersonalRecoveryScript = true;
oldPc.Current.HwinfoPersonalRecoveryScriptPath = "C:\\own-script.ps1";
oldPc.Current.DashboardPlace = new WindowPlace(1, 2, 3, 4, false);
oldPc.Current.FullChargeBy = DateTimeOffset.Now;
oldPc.Current.AppRules = [new AppRule("App", IsQuiet: true, Budget: 10, SlowsOverBudget: true, HasNoDimmer: true)];
oldPc.Save(oldPc.Current);
string exportPath = Path.Combine(checksRoot, "export.json");
oldPc.Export(exportPath);
string exported = File.ReadAllText(exportPath);
var newPc = new SettingsService(Path.Combine(checksRoot, "there", "settings.json"));
newPc.Load();
newPc.Current.EncryptedBiosSetupPassword = "other-secret";
newPc.Current.DashboardPlace = new WindowPlace(9, 9, 9, 9, false);
AppSettings loaded = newPc.Import(exportPath);
Expect("settings file: takes the choices along", loaded.MemoryAlertPercent == 77 && loaded.AppRules is [{ App: "App", IsQuiet: true, Budget: 10, SlowsOverBudget: true, HasNoDimmer: true }]);
Expect("settings file: no password, paths, script or window places of the other PC", !exported.Contains("secret-value") && !exported.Contains("own-") && loaded is { EncryptedBiosSetupPassword: "other-secret", UseBiosSetupPassword: false, EnableHwinfoPersonalRecoveryScript: false, HwinfoPersonalRecoveryScriptPath: "", DashboardPlace.Left: 9 } && oldPc.Current.EncryptedBiosSetupPassword == "secret-value");
Expect("settings file: a waiting full charge stays on its PC", loaded.FullChargeBy is null && !exported.Contains("fullChargeBy\": \"2", StringComparison.OrdinalIgnoreCase));
// Also when somebody writes the script into the file.
File.WriteAllText(exportPath, exported.Replace("\"hwinfoPersonalRecoveryScriptPath\": \"\"", "\"hwinfoPersonalRecoveryScriptPath\": \"C:\\\\evil.ps1\"").Replace("\"enableHwinfoPersonalRecoveryScript\": false", "\"enableHwinfoPersonalRecoveryScript\": true"));
Expect("settings file: cannot bring a script to run", File.ReadAllText(exportPath).Contains("evil") && newPc.Import(exportPath) is { EnableHwinfoPersonalRecoveryScript: false, HwinfoPersonalRecoveryScriptPath: "" });
bool Refuses(string text)
{
    File.WriteAllText(exportPath, text);
    try { newPc.Import(exportPath); return false; }
    catch (System.Text.Json.JsonException) { return true; }
}

Expect("settings file: other files are refused", Refuses("{}") && Refuses("[1]") && Refuses("no json"));
Expect("settings: new only until they are saved", wasNew && new SettingsService(oldPc.SettingsPath) is { } hereAgain && hereAgain.Load().MemoryAlertPercent == 77 && !hereAgain.IsNew);

// Make it last until a time: 40 Wh of 60, of which 3 stay, so 37 can be used.
var planCosts = new Dictionary<string, AppCost> { ["Mail"] = new(1, TimeSpan.Zero), ["Browser"] = new(3, TimeSpan.Zero), ["Tiny"] = new(0.1, TimeSpan.Zero), ["System"] = new(9, TimeSpan.Zero) };
BatteryPlan? Plan(double hours, double watts, double? light = 80) => BatteryPlan.Create(minute0, minute0.AddHours(hours), 60, 40, watts, light, 0.05, planCosts);
Expect($"last until: enough ({Plan(3, 10)?.Text})", Plan(3, 10) is { IsEnough: true } enough && Math.Abs((enough.RunsOut - minute0).TotalHours - 3.7) < 0.001);
Expect($"last until: first the screen, only as far as needed ({Plan(4, 10)?.Text})", Plan(4, 10) is { IsEnough: false } dim && dim.Text.Contains("from 80% to 65% (") && !dim.Text.Contains("close") && dim.Text.Contains("Enough would be"));
Expect($"last until: then the largest apps, never Windows ({Plan(5, 10)?.Text})", Plan(5, 10) is { IsEnough: false } close && close.Text.Contains("to 40%") && close.Text.Contains("close Browser") && !close.Text.Contains("System") && !close.Text.Contains("close Mail"));
Expect($"last until: says so when nothing is enough ({Plan(20, 10)?.Text})", Plan(20, 10)!.Text.Contains("Even then only until") && BatteryPlan.Create(minute0, minute0.AddHours(9), 60, 40, 10, null, 0, new Dictionary<string, AppCost>())!.Text.Contains("Nothing large"));
Expect("last until: unknown watts or a past time give no answer", Plan(3, 0) is null && Plan(-1, 10) is null && Plan(1, 10, null) is { IsEnough: true });

// Heat, also from helper services of before 0.23.0 and 0.28.0.
Expect("heat: slowed down by heat, over the pipe and back", CpuTemperature.Parse(CpuTemperature.Format(99, true, CpuBrake.Power)) == (99, true, CpuBrake.Power) && CpuTemperature.Parse(CpuTemperature.Format(61, false, CpuBrake.None)) == (61, false, CpuBrake.None)
    && CpuTemperature.Parse("61 slowed") == (61, true, null) && CpuTemperature.Parse("61") == (61, null, null) && CpuTemperature.Parse("") is null && CpuTemperature.Parse("none") is null);
Expect("CPU limit: the live bits count, not the log bits", CpuTemperature.FindBrake(1 << 10, 0) == CpuBrake.Power && CpuTemperature.FindBrake(0, 1 << 11) == CpuBrake.Power && CpuTemperature.FindBrake(1 << 11 | 1 << 3 | 1 << 1, 0xFFFFUL << 16) == CpuBrake.None);
Expect("CPU limit: a signal from outside only without heat", CpuTemperature.FindBrake(1 << 2, 0) == CpuBrake.Signal && CpuTemperature.FindBrake(0, 1) == CpuBrake.Signal && CpuTemperature.FindBrake(1 << 2 | 1, 1) == CpuBrake.None);
string Limit(double? cpu, bool? heat = false, CpuBrake? brake = CpuBrake.None, double? limit = 100, bool plan = false, int full = 0) => CpuLimits.Describe(cpu, Enumerable.Range(0, 16).Select(i => i < full ? 100d : 5).ToArray(), heat, brake, 27.4, limit, plan);
Expect("CPU limit: the hardest one is told", Limit(100, heat: true, brake: CpuBrake.Power) == "Heat" && Limit(100, brake: CpuBrake.Power, plan: true) == "The power limit, at 27 W" && Limit(100, brake: CpuBrake.Signal).Contains("charger")
    && Limit(100, limit: 80, plan: true).Contains("80%") && Limit(100, plan: true).Contains("plan"));
Expect("CPU limit: boost that is off is told before what Windows allows", CpuLimits.Describe(100, [], false, CpuBrake.None, null, 40, true, isBoostOff: true) == "CPU boost is off" && CpuLimits.Describe(100, [], false, CpuBrake.Power, null, 40, true, isBoostOff: true).StartsWith("The power limit"));
Expect("CPU limit: with little to do nothing holds it back, and an old helper does not know", Limit(20, brake: CpuBrake.Power).StartsWith("Nothing") && Limit(20, full: 2).Contains("only 2 of 16") && Limit(100) == "Nothing" && Limit(100, brake: null) == "Unknown" && Limit(null) == "");

// Search everything.

// Wake-ups.
ProcessUsageInfo Waking(string name, int id, double cpu, double wakes) => new() { Name = name, ProcessId = id, CpuPercent = cpu, Wakes = wakes, Started = DateTime.Today };
IReadOnlyList<ProcessRow> byWakes = ProcessRows.Build([Waking("Quiet", 61, 0.1, 4), Waking("Chatty", 62, 0.1, 250), Waking("Chatty", 63, 0.1, 150), Waking("Working", 64, 9, 300)], (_, _) => 0, new Dictionary<string, TimeSpan>(), ProcessColumn.Wakes, false, "", new HashSet<string>(), 0);
Expect("wake-ups: added up per app, sorted, and only an app that does nothing else is told about", byWakes.Select(row => (row.Name, row.WakesText, row.IsRestless)).SequenceEqual([("Chatty", "400/s", true), ("Working", "300/s", false), ("Quiet", "4/s", false)]) && byWakes[0].Totals.Wakes == 704 && byWakes[0].ToolTipText.Contains("400 times a second"));
long OwnWakes() => new ProcessReader().ReadAll().Single(process => process.Id == Environment.ProcessId).Wakes;
long wakesBefore = OwnWakes();
for (int i = 0; i < 100; i++)
{
    Thread.Sleep(1);
}

long ownWakes = OwnWakes() - wakesBefore;
Expect($"wake-ups: Windows counts every sleep of a thread ({ownWakes})", ownWakes is >= 100 and < 5000);

// Where the watts go.
var learnedParts = new LearnedDrain(4, 0.2, 0.03, 0);
IReadOnlyList<LiveFact> wattParts = WattParts.Of(learnedParts, 10, 50, 5, 8, 3);
Expect("watts: the parts are all of it, and what is not known is left out", wattParts.Select(part => part.Name).SequenceEqual(["Screen", "CPU", "Everything else"]) && Math.Abs(wattParts.Sum(part => part.Share) - 1) < 1e-9 && wattParts[1].Text == $"{2.0:N1} W, 25%" && wattParts[2].Text == $"{4.5:N1} W, 56%");
Expect("watts: more than the battery gives is not possible", WattParts.Of(learnedParts, 100, 100, null, 6, null) is [_, _, { Share: 0 }] tight && Math.Abs(tight.Sum(part => part.Share) - 1) < 1e-9);
Expect("watts: on the charger what it would be, without a learned PC only the chip, otherwise nothing", WattParts.Of(learnedParts, 10, 50, 5, null, 3)[1].Text == $"about {2.0:N1} W, 27%" && WattParts.Of(null, 10, 50, 5, 8, 2).Select(part => part.Text).SequenceEqual([$"{2.0:N1} W, 25%", $"{6.0:N1} W, 75%"])
    && WattParts.Of(null, 10, 50, 5, null, 3).Count == 0 && WattParts.Of(null, 10, 50, 5, 8, null).Count == 0 && WattParts.Of(learnedParts, 0, 0, 0, 0, null).Count == 0);

// The battery check-up, with a report like the one of Windows.
string Entry(string severity, string name, string description, params (string Name, string Value)[] details) =>
    $"<LogEntry guid=\"{{0}}\"><Name>{name}</Name><Description>{description}</Description><Severity>{severity}</Severity><Details>{string.Concat(details.Select(detail => $"<Detail guid=\"{{1}}\"><Name>{detail.Name}</Name><Value>{detail.Value}</Value></Detail>"))}</Details></LogEntry>";
IReadOnlyList<EnergyFinding> findings = EnergyCheck.Parse(System.Xml.Linq.XDocument.Parse($"<?xml version=\"1.0\"?><EnergyReport xmlns=\"http://schemas.microsoft.com/energy/2007\"><Troubleshooter guid=\"{{2}}\"><Name>USB</Name><AnalysisLog>"
    + Entry("Warning", "Outstanding Timer Request", "A program asked. More.", ("Requested Period", "10000"), ("Requesting Process ID", "12"), ("Requesting Process Path", @"\Device\HarddiskVolume3\Users\somebody\player.exe"))
    + string.Concat(Enumerable.Range(1, 6).Select(i => Entry("Error", "USB Device not Entering Selective Suspend", "It did not.", ("Device Name", $"Camera {i}"), ("Host Controller ID", "PCI")))) + Entry("Error", "USB Device not Entering Selective Suspend", "It did not.", ("Device Name", "Camera 1"))
    + Entry("Informational", "Battery Information", "Fine.", ("Serial Number", "123")) + Entry("Warning", "Display timeout is long (Plugged In)", "Long.") + Entry("Warning", "Etwas anderes", "Das ist so. Und noch mehr.", ("Zeit", "15"), ("Gerät", "Maus"))
    + "</AnalysisLog></Troubleshooter></EnergyReport>"));
IReadOnlyList<EnergyAdvice> checkUp = EnergyCheck.Describe(EnergyCheck.Read(System.Text.Json.JsonSerializer.Serialize(findings)));
Expect("check-up: only problems on battery, the worst first, one line for the same kind", checkUp is [{ IsError: true, Title: "USB device that never sleeps" } usb, { IsError: false } clock, { Title: "Etwas anderes", Detail: "Maus. Das ist so." }] && usb.Detail.StartsWith("Camera 1, Camera 2, Camera 3, Camera 4 and 2 more. ") && clock.Detail.StartsWith("player. "));
Expect("check-up: a path never goes on", !findings.Any(finding => finding.Details.Any(detail => detail.Value.Contains("somebody"))) && EnergyCheck.Describe([]).Count == 0);

// Restart, and who uses a file.
Expect("restart: what stood behind the program", ProcessReader.ArgumentsOf("\"C:\\My Apps\\a.exe\" --x \"b c\"", @"C:\My Apps\a.exe") == "--x \"b c\"" && ProcessReader.ArgumentsOf(@"C:\My Apps\a.exe  /q", @"C:\My Apps\A.exe") == "/q" && ProcessReader.ArgumentsOf("a.exe -n 1", @"C:\a.exe") == "-n 1" && ProcessReader.ArgumentsOf("a.exe", @"C:\a.exe") == "" && ProcessReader.ArgumentsOf("", @"C:\a.exe") == "" && ProcessReader.ArgumentsOf("\"broken", @"C:\a.exe") == "");
StartCommand? StartOf(int id) => id == 9 ? null : new StartCommand($"{id}.exe", "secret", "");
Expect("restart: the first process of the app above its window, each once", AppRestart.FindStarts([(1, 100), (2, 1), (3, 2), (4, 1), (5, 200)], new HashSet<int> { 3, 4, 77 }, StartOf).Single().Path == "1.exe" && AppRestart.FindStarts([(6, 7), (7, 6), (9, 0)], new HashSet<int> { 6, 9 }, StartOf).Count == 1 && !StartOf(1)!.ToString().Contains("secret"));
await CheckRestartAsync();
Expect("file users: a path as Explorer copies it, not just any text", FileUsers.PathIn(" \"C:\\My Files\\a.txt\" ") == @"C:\My Files\a.txt" && FileUsers.PathIn("spooler") is null && FileUsers.PathIn(@"C:\") is null && FileUsers.PathIn(@"a\b.txt") is null && FileUsers.PathIn(@"\\server\share\x") is not null);
string usedFolder = Path.Combine(Path.GetTempPath(), $"powertray-used-{Guid.NewGuid():N}"), usedFile = Path.Combine(usedFolder, "inside", "used.txt");
Directory.CreateDirectory(Path.GetDirectoryName(usedFile)!);
using (new FileStream(usedFile, FileMode.Create))
{
    Expect("file users: the one that has it open, also for its folder", FileUsers.Find(usedFile)?.Single().ProcessId == Environment.ProcessId && FileUsers.Find(usedFolder)?.Single().ProcessId == Environment.ProcessId);
}

Expect("file users: nobody any more, and no such file", FileUsers.Find(usedFile) is { Count: 0 } && FileUsers.Find(usedFile + "x") is null);
Directory.Delete(usedFolder, recursive: true);

// Camera and microphone, in a registry key of its own.
string deviceKey = $@"Software\PowerTrayChecks-{Guid.NewGuid():N}";
using (Microsoft.Win32.RegistryKey device = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(deviceKey))
{
    DateTime midday = new(2026, 5, 4, 12, 0, 0);
    void Use(string key, DateTime? started, DateTime? ended)
    {
        using Microsoft.Win32.RegistryKey app = device.CreateSubKey(key);
        if (started is not null)
        {
            app.SetValue("LastUsedTimeStart", started.Value.ToFileTime(), Microsoft.Win32.RegistryValueKind.QWord);
            app.SetValue("LastUsedTimeStop", ended?.ToFileTime() ?? 0, Microsoft.Win32.RegistryValueKind.QWord);
        }
    }

    Use("Maker.PhotoBooth_abc", midday.AddDays(-3), midday.AddDays(-3));
    Use("Never.Used_abc", null, null);
    Use(@"NonPackaged\C:#Tools#meet.exe", midday.AddHours(-1), midday);
    string DescribeUse() => CameraAndMicrophone.Describe(CameraAndMicrophone.Read(device, file => file == "meet" ? "Meetings" : null), midday.AddHours(5));
    Expect("camera: who used it last", DescribeUse() == $"Not in use. Last by Meetings, today {midday:HH:mm}");
    Use("Maker.PhotoBooth_abc", midday.AddHours(4), null);
    Expect("camera: who uses it now", DescribeUse() == "In use now by Photo Booth" && CameraAndMicrophone.Describe([], midday) == "");
}

Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(deviceKey);

// Bluetooth batteries.
var toldDevices = new HashSet<string>();
int WarnAt(int percent, bool isConnected = true) => BluetoothBatteries.FindLow([new("Mouse", percent, isConnected)], toldDevices).Count;
Expect("Bluetooth batteries: one warning until it is charged, none while it is not connected", WarnAt(20, false) == 0 && WarnAt(20) == 1 && WarnAt(15) == 0 && WarnAt(25) == 0 && WarnAt(19) == 0 && WarnAt(90) == 0 && WarnAt(12) == 1);
Expect("Bluetooth batteries: Windows can be asked", BluetoothBatteries.Read().All(device => device is { Name.Length: > 0, Percent: >= 0 and <= 100 }));

SearchItem Found(string name, string kind, string detail = "") => new(name, kind, detail, () => { });
SearchItem[] searchItems = [Found("Print Spooler", "Service", "Running, Spooler"), Found("Fingerprint", "App"), Found("Print", "App"), Found("Printing", "Startup", "On"), Found("Memory column", "Setting", "What to show"), .. Enumerable.Range(0, 20).Select(i => Found($"Helper {i}", "Service", "print"))];
Expect("search: the best name first, a few of each kind", SearchItem.Find(searchItems, "print").Select(item => item.Name).Take(4).SequenceEqual(["Print", "Print Spooler", "Printing", "Fingerprint"]) && SearchItem.Find(searchItems, "print").Count(item => item.Kind == "Service") == 6);
Expect("search: all words, in any order, also in the details", SearchItem.Find(searchItems, " show  memory").Single().Name == "Memory column" && SearchItem.Find(searchItems, "print memory").Count == 0 && SearchItem.Find(searchItems, " ").Count == 0);

// The drivers behind the interrupts. Addresses of the kernel are negative as numbers with a sign.
const long kernelStart = unchecked((long)0xFFFFF80000000000);
(long, string)[] loadedDrivers = [(kernelStart + 0x9000, @"C:\d\net.sys"), (kernelStart, @"C:\d\kernel.exe"), (kernelStart + 0x5000, @"C:\d\disk.sys")];
IReadOnlyList<DriverUse> driverUse = DriverMeter.Summarize(new Dictionary<long, long> { [kernelStart + 0x9001] = 30, [kernelStart + 0x9FFF] = 10, [kernelStart + 0x8FFF] = 5, [42] = 1 }, loadedDrivers, 1000);
Expect("drivers: the time goes to the driver whose code was called", driverUse.Select(driver => (driver.File, Math.Round(driver.Percent, 3))).SequenceEqual([(@"C:\d\net.sys", 4d), (@"C:\d\disk.sys", 0.5), ("", 0.1)]));
Expect("drivers: over the pipe and back", DriverMeter.Parse(DriverMeter.Format(driverUse)).SequenceEqual(driverUse) && DriverMeter.Parse("rubbish\nx|y\n").Count == 0);
Expect("drivers: names", DriverMeter.Describe("") == "An unknown driver" && DriverMeter.Describe(@"C:\none\some.sys") == "some.sys" && DriverMeter.Describe(Path.Combine(Environment.SystemDirectory, "ntoskrnl.exe")) == "Windows itself"
    && DriverMeter.Describe(Path.Combine(Environment.SystemDirectory, @"drivers\ndis.sys")).EndsWith("(ndis.sys)"));
// Programs too short-lived for the lists. One event as Windows writes it: the start with the user before the file name, the end with its work.
var shortLived = new ProgramStarts(null, cyclesPerSecond: 1000);
void Starts(long number, int id, long starterNumber, int starterId, string file, double at)
{
    byte[] start = [.. new byte[48], 1, 2, .. new byte[14], .. System.Text.Encoding.Unicode.GetBytes(@"\Device\Disk\" + file + "\0"), .. new byte[8]];
    BitConverter.TryWriteBytes(start.AsSpan(0), id);
    BitConverter.TryWriteBytes(start.AsSpan(4), number);
    BitConverter.TryWriteBytes(start.AsSpan(12), minute0.AddSeconds(at).ToFileTime());
    BitConverter.TryWriteBytes(start.AsSpan(20), starterId);
    BitConverter.TryWriteBytes(start.AsSpan(24), starterNumber);
    shortLived.Add(1, 4, start);
}

void Ends(long number, double at, long cycles)
{
    var end = new byte[100];
    BitConverter.TryWriteBytes(end.AsSpan(4), number);
    BitConverter.TryWriteBytes(end.AsSpan(20), minute0.AddSeconds(at).ToFileTime());
    BitConverter.TryWriteBytes(end.AsSpan(56), cycles);
    shortLived.Add(2, 2, end);
}

Starts(1, 10, 99, 7, "script.exe", 0); // Lives long, so it is the one to name.
Starts(2, 20, 1, 10, "shell.exe", 1); // Only passes it on.
Starts(3, 30, 2, 20, "git.exe", 1);
Ends(3, 1.5, 200);
Starts(4, 30, 2, 20, "git.exe", 2); // Windows gave it the same process number again.
Ends(4, 3.5, 400);
Ends(2, 4, 50);
Starts(5, 40, 98, 8, "still.exe", 5);
Ends(77, 6, 5000); // Started before somebody listened.
shortLived.Add(1, 4, new byte[10]);
IReadOnlyList<ProgramStart> found77 = shortLived.Summarize();
Expect("short-lived programs: counted by who really starts them", found77.Count == 2 && found77[0] is { Name: "git.exe", StarterId: 10, StarterName: "script.exe", Count: 2 } git && Math.Abs(git.CpuSeconds - 0.6) < 1e-9 && Math.Abs(git.Seconds - 1) < 0.001 && found77[1] is { Name: "shell.exe", StarterId: 10, Count: 1 });
Ends(1, 100, 1);
Expect("short-lived programs: a starter that ended keeps its name when it lived long", shortLived.Summarize() is [{ StarterId: 10, StarterName: "script.exe" }, { StarterName: "script.exe" }, { Name: "script.exe", StarterId: 7, StarterName: "" }]);
Expect("short-lived programs: over the pipe and back", ProgramStarts.Parse(ProgramStarts.Format(TimeSpan.FromSeconds(90), found77)) is { Listening.TotalSeconds: 90 } sent && sent.Programs.Select(program => (program.Name, program.StarterId, program.Count)).SequenceEqual(found77.Select(program => (program.Name, program.StarterId, program.Count))) && ProgramStarts.Parse("rubbish\nx|y").Programs.Count == 0 && ProgramStarts.Parse("").Programs.Count == 0);
Expect("short-lived programs: how often", PowerTray.ViewModels.MainViewModel.ProgramRow(new ProgramStart("git.exe", 10, "", 900, 60, 0.05), TimeSpan.FromMinutes(10), "Script") is { Second: var times, Third: "50 ms", Status: "90/min", Fourth.Length: > 0 } && times == $"{900:N0}");
await CheckProgramStartsAsync();

// Why is it slow?
string[] Slow(SlowReadings now) => SlowCheck.Find(now).Select(reason => reason.Title).ToArray();
var idlePc = new SlowReadings { CpuPercent = 5, MemoryPercent = 40, Processors = 16 };
Expect("slow: nothing wrong is told too", Slow(idlePc) is ["Nothing holds this PC back right now"]);
Expect("slow: every reason, what does not answer first", Slow(idlePc with { CpuPercent = 95, CpuApp = "Solver, 90%", MemoryPercent = 95, DiskBusyPercent = 99, GpuPercent = 99, NotAnswering = ["Editor"], HeldBackBy = "The power limit" }) is ["Editor does not answer", "The memory is full: 95%", "The processor is busy: 95%", "The disk is busy: 99%", "The graphics are busy: 99%", "The processor could run faster"]);
Expect("slow: heat explains the speed by itself", Slow(idlePc with { CpuPercent = 75, IsSlowedByHeat = true, HeldBackBy = "Heat" }) is ["The processor is too hot, so it slows itself down"]);
Expect("slow: one app that fills one processor", Slow(idlePc with { CpuPercent = 7, FullProcessors = 1, CpuApp = "Script, 6%" }) is ["One app works as fast as it can: Script, 6%"] && Slow(idlePc with { Slowed = ["Music"] }) is ["Slowed down by PowerTray: Music"]);
Expect("slow: Windows can say which windows hang", AppWindows.ReadNotAnswering().All(id => id > 0));

// The NPU is the adapter that computes but cannot draw.
string Engine(string luid, string kind) => $"pid_4_luid_0x00000000_{luid}_phys_0_eng_1_engtype_{kind}";
Expect("NPU: told apart from the graphics", Npu.AdaptersIn([Engine("0x0A", "3D"), Engine("0x0A", "Neural"), Engine("0x0B", "Neural"), Engine("0x0C", "Copy"), "nonsense"]).SequenceEqual([Npu.AdapterOf(Engine("0x0B", "Copy"))]) && Npu.AdapterOf("nonsense") == "");

// The list of charges.
ChargeReading Charge(double minutes, int percent, double? watts, bool pluggedIn = true) => new(minute0.AddMinutes(minutes), percent, pluggedIn, watts);
IReadOnlyList<ChargeSession> charges = ChargeLog.Find(
[
    Charge(0, 50, -8, false), Charge(1, 50, 60), Charge(2, 51, 58), Charge(3, 53, 62), Charge(4, 53, 0), Charge(30, 53, 0), Charge(31, 53, -8, false), // Fast, then held at the limit.
    .. Enumerable.Range(0, 10).Select(i => Charge(60 + i * 5, 20 + i, 7)), Charge(110, 29, -8, false), // Slow.
    Charge(200, 28, -8, false), Charge(500, 80, 0), Charge(501, 80, -8, false), // Charged while it slept.
    Charge(600, 78, 0), Charge(601, 79, 0), Charge(620, 79, -8, false) // The reading only wobbles.
]);
Expect("charges: when, how much and how fast", charges.Count == 3 && charges[0] is { FromPercent: 50, ToPercent: 53, HighestWatts: 62, AverageWatts: 60, IsBad: false } && charges[0].To == minute0.AddMinutes(3));
Expect("charges: a slow one stands out, one nobody saw has no watts", charges[1] is { FromPercent: 20, ToPercent: 29, IsBad: true } && charges[2] is { FromPercent: 28, ToPercent: 80, AverageWatts: null, IsBad: false } && ChargeLog.Find([]).Count == 0);

// How long a full battery lasts, week by week.
var weekStart = new DateOnly(2026, 3, 2);
IReadOnlyList<(DateOnly Monday, TimeSpan Lasts)> lasted = BatteryHistory.FullBatteryPerWeek([new(weekStart, 0, 40, 200), new(weekStart.AddDays(6), 0, 10, 50), new(weekStart.AddDays(7), 0, 29, 300), new(weekStart.AddDays(14), 0, 50, 300)], 8);
Expect("full battery per week: from Monday to Sunday, weeks with little use left out", lasted.SequenceEqual([(weekStart.AddDays(14), TimeSpan.FromHours(10)), (weekStart, TimeSpan.FromMinutes(500))]) && BatteryHistory.FullBatteryPerWeek([], 8).Count == 0);
Expect("check-up: what every newer laptop has is no problem", EnergyCheck.Describe([new(true, "System firmware (BIOS) does not support S3.", "", []), new(true, "Analysis Error", "", [])]).Count == 0);

using (var kept = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { RedirectStandardOutput = true, CreateNoWindow = true })!)
{
    (int, long)[] target = [(kept.Id, kept.StartTime.ToFileTime())];
    var priorities = new AppPriorities();
    uint own = EfficiencyModeService.GetPriority(target[0]);
    const uint belowNormal = 0x4000, idle = 0x40;
    priorities.Set("Ping", belowNormal, target);
    Expect("a priority that stays: set once per process", EfficiencyModeService.GetPriority(target[0]) == belowNormal && priorities.Apps.SequenceEqual(["Ping"]));
    EfficiencyModeService.SetPriority(target[0], idle);
    priorities.Set("Ping", belowNormal, target);
    Expect("a priority that stays: what the user sets by hand afterwards wins", EfficiencyModeService.GetPriority(target[0]) == idle);
    priorities.RestoreAll();
    Expect("a priority that stays: PowerTray puts the old one back", EfficiencyModeService.GetPriority(target[0]) == own && priorities.Apps.Count == 0);
    kept.Kill();
}

CheckDrivers();
CheckEnergyReport();
CheckHotKeys();
CheckBrowserSites();
CheckAppPermissions();
CheckInternet();
CheckProblems();
CheckFolders();
CheckOtherStart();

CheckHeldSetting();

// A setting of Windows or a driver that PowerTray changes and puts back, with one that exists only here.
void CheckHeldSetting()
{
    var values = new Dictionary<bool, int> { [false] = 2, [true] = 2 };
    var kept = new List<HeldValue>();
    Guid[] plans = [Guid.NewGuid()];
    bool isRefused = false, wasSavedFirst = true;
    int saves = 0;
    HeldSetting Create() => new((pluggedIn, _) => values[pluggedIn], (pluggedIn, _, value) =>
    {
        wasSavedFirst &= value == 2 || kept.Exists(held => held.PluggedIn == pluggedIn);
        values[pluggedIn] = isRefused ? throw new InvalidOperationException("refused") : value;
    }, _ => plans, () => kept, () => saves++);
    HeldSetting setting = Create();
    void Update(int? onBattery, int? onCharger = null) => setting.UpdateAsync(pluggedIn => pluggedIn ? onCharger : onBattery).GetAwaiter().GetResult();

    Update(null);
    Expect("held setting: left alone nothing is even saved", saves == 0 && kept.Count == 0);
    Update(0);
    Expect("held setting: only for the battery, and the old value is saved first", values[false] == 0 && values[true] == 2 && wasSavedFirst && kept is [{ PluggedIn: false, Before: 2, Now: 0 }] && setting.Own(false) == 2 && setting.Own(true) == 2);
    setting = Create(); // After a crash: the real value is still known.
    Update(0);
    Update(null);
    Expect("held setting: comes back, also after a crash", values[false] == 2 && kept.Count == 0);
    Update(0);
    Update(1);
    Expect("held setting: another level keeps the user's own one", values[false] == 1 && kept is [{ Before: 2, Now: 1 }]);
    values[false] = 3;
    Update(1);
    Update(null);
    Expect("held setting: what the user chose elsewhere stays", values[false] == 3 && kept.Count == 0);
    values[false] = 2;
    isRefused = true;
    bool isTold = false;
    try { Update(0); } catch (InvalidOperationException) { isTold = true; }
    Expect("held setting: a refused change is told and not remembered", isTold && values[false] == 2 && kept.Count == 0);
    isRefused = false;
    Update(0, 0);
    plans = [Guid.NewGuid()];
    Update(0, 0);
    Expect("held setting: another power plan gets it too", kept.Count == 2 && kept.TrueForAll(held => held.Plan == plans[0] && held.Before == 2));
    plans = [plans[0], Guid.NewGuid()];
    Update(0, 0);
    Expect("held setting: a power mode with a value of its own gets it too", kept.Count == 2 && values[false] == 0);
    setting.Close();
    Update(0, 0);
    Expect("held setting: all back at the end, and nothing changes after it", values[false] == 2 && values[true] == 2 && kept.Count == 0);

    // Reading the real ones changes nothing. Not every PC has them.
    int? highest = ScreenPowerSaving.Highest(), now = ScreenPowerSaving.Read(pluggedIn: false);
    Expect($"screen power saving: the level of the driver ({now?.ToString() ?? "none"} of {highest?.ToString() ?? "none"})", (highest is null) == (now is null) && !(now > highest));
    Expect("screen power saving: levels have names", ScreenPowerSaving.NameOf(0, 3) == "Off" && ScreenPowerSaving.NameOf(2, 3) == "Medium" && ScreenPowerSaving.NameOf(5, 6) == "Level 5 of 6");
    foreach (PowerControlInfo info in PowerControlInfo.All)
    {
        int? inWindows = info.Setting(info.Settings[0]).Read(pluggedIn: false, PowerPlanSetting.ActivePlan());
        Console.WriteLine($"{info.Name}: {(inWindows is { } read ? info.NameOf(read) : "not on this PC")}, in {info.Setting(info.Settings[0]).Plans(pluggedIn: false).Count} plans");
    }

    (LaptopDevices there, LaptopDevices on) = LaptopSwitches.ReadAsync().GetAwaiter().GetResult();
    Expect($"devices: this PC has {there}, on: {on}", (on & ~there) == LaptopDevices.None);
    bool isRefusedDevice = false;
    try { DeviceSwitch.Set(LaptopDevices.Wifi, isOn: true); } catch (ArgumentOutOfRangeException) { isRefusedDevice = true; }
    Expect("devices: the helper service switches only touch screen and camera", isRefusedDevice);
    Expect("power controls: every value has a name of its own", PowerControlInfo.All.All(info => info.Values.Select(info.NameOf).Distinct().Count() == info.Values.Length));
    Expect("power controls: never, also as Windows writes it for hibernation", PowerControlInfo.Of(PowerControl.Hibernate) is var hibernate && hibernate.NameOf(0) == "Never" && hibernate.NameOf(int.MaxValue) == "Never" && hibernate.NameOf(5400) == "1.5 hours".Replace(".", System.Globalization.NumberFormatInfo.CurrentInfo.NumberDecimalSeparator));
}

// Which mode makes the battery last longest.
UsageSlice InMode(string? mode, double minutes, double watts, double screen = 50, bool isOnBattery = true, bool isAway = false) =>
    new(minute0, minutes * 60, isOnBattery, 10, 0, watts * minutes / 60, [], Brightness: screen, Away: isAway, Mode: mode);
IReadOnlyList<ModeUse> perMode = BatteryHistory.PerMode([InMode("Work", 60, 20, 80), InMode("Travel", 30, 5, 20), InMode("Travel", 30, 7, 40), InMode("Travel", 600, 2, isAway: true), InMode("Work", 600, 1, isOnBattery: false), InMode("Short", 29, 1), InMode(null, 90, 1)], 60);
Expect("per mode: the longest first, without the time away, on the charger or too short", perMode is [{ Name: "Travel", Watts: > 5.99 and < 6.01, Brightness: 30, BarPercent: 100 }, { Name: "Work", Watts: 20, BarPercent: > 29.9 and < 30.1 }] && perMode[0].Lasts == TimeSpan.FromHours(10) && perMode[0].Measured == TimeSpan.FromHours(1));
Expect("per mode: without the size of the battery the watts are still there", BatteryHistory.PerMode([InMode("Work", 60, 20)], null) is [{ Lasts: null, LastsText: "" }]);
Expect("per mode: a part with two modes belongs to none", AppUsageHistoryService.Merge(InMode("Work", 1, 5), InMode("Work", 1, 5)).Mode == "Work" && AppUsageHistoryService.Merge(InMode("Work", 1, 5), InMode("Travel", 1, 5)).Mode is null);

// Did it help? 10 W and 5% CPU; from the change on what the test says.
ChangeResult? HelpOf(Func<int, PcState> stateAt, Func<int, double> wattsAt, Func<int, double> cpuAt, out ChangeWatch watch, int seconds = 900)
{
    watch = new ChangeWatch();
    ChangeResult? result = null;
    var slices = new List<UsageSlice>();
    for (int at = 0; at < seconds; at += 5)
    {
        DateTimeOffset now = minute0.AddSeconds(at);
        slices.Add(new UsageSlice(now.AddSeconds(-5), 5, true, cpuAt(at), 0, wattsAt(at) * 5 / 3600, new Dictionary<string, double> { ["Work"] = cpuAt(at) * 5 }, Brightness: 50));
        result ??= watch.Observe(now, stateAt(at), from => slices.Where(slice => slice.Start >= from.AddSeconds(-5)).ToArray());
    }

    return result;
}

var nothingSlowed = new HashSet<string>();
var usualState = new PcState(WindowsPowerMode.Balanced, 80, 0, false, nothingSlowed);
PcState saverState = usualState with { Plan = WindowsPowerMode.BestPowerEfficiency };
ChangeResult? planChange = HelpOf(at => at < 300 ? usualState : saverState, at => at < 300 ? 10 : 7, _ => 5, out _);
Expect($"did it help: the watts before and after ({planChange?.Text})", planChange is { IsScreenOnly: false, Watts: > 2.9 and < 3.1 } && planChange.Name == "Power efficiency plan" && planChange.Text.Contains("W less"));
Expect("did it help: more watts count below zero", HelpOf(at => at < 300 ? usualState : usualState with { Brightness = 100 }, at => at < 300 ? 10 : 12, _ => 5, out _) is { IsScreenOnly: true, Watts: < -1.9, Name: "Screen brighter" });
Expect("did it help: no answer while the PC does other work", HelpOf(at => at < 300 ? usualState : saverState, at => at < 300 ? 10 : 7, at => at < 300 ? 5 : 12, out ChangeWatch busyWatch) is null && busyWatch.Describe(minute0.AddSeconds(900)).Contains("more to do"));
Expect("did it help: a change that is taken back is none", HelpOf(at => at is >= 300 and < 330 ? saverState : usualState, _ => 10, _ => 5, out ChangeWatch backWatch) is null && backWatch.Describe(minute0.AddSeconds(900)) == "");
Expect("did it help: it says how long it takes", HelpOf(at => at < 300 ? usualState : saverState, _ => 10, _ => 5, out ChangeWatch waitingWatch, seconds: 400) is null && waitingWatch.Describe(minute0.AddSeconds(400)).Contains("comparing"));
Expect("did it help: changes close together count as one", HelpOf(at => at < 300 ? usualState : at < 320 ? saverState : saverState with { Dimmer = 40 }, at => at < 300 ? 10 : 6, _ => 5, out _) is { Name: "Power efficiency plan and Dimmer stronger", Watts: > 3.9 });
Expect("did it help: Save battery stands for all it changes, and an app that ended is no change", ChangeWatch.Name(usualState, saverState with { IsSaving = true, Brightness = 50 }) == "Save battery on"
    && ChangeWatch.Name(usualState, usualState with { Slowed = new HashSet<string> { "Work" } }) == "Work slowed" && ChangeWatch.Name(usualState with { Slowed = new HashSet<string> { "Work" } }, usualState) == "");
Expect("did it help: CPU boost counts too", HelpOf(at => at < 300 ? usualState : usualState with { IsBoostOff = true }, at => at < 300 ? 10 : 8, _ => 5, out _) is { Name: "CPU boost off", IsScreenOnly: false, Watts: > 1.9 });
Expect("did it help: shown with its sign", new AppTestResult("x", DateTime.Today, "", -1.2) { IsChange = true } is { } changed && changed.WattsText == $"{1.2:N1} W more" && changed.WhenText.StartsWith("Changed"));

Expect("heat: bit 0 of the package status, not the log bit beside it", CpuTemperature.IsSlowedByHeat(0x88000003) && !CpuTemperature.IsSlowedByHeat(0x88000002));

// Past alerts: kept over a restart, newest first, not without end.
string alertsPath = Path.Combine(checksRoot, "alerts.jsonl");
var alertLog = new AlertLog(alertsPath);
Expect("past alerts: none yet", alertLog.NewestFirst.Count == 0);
for (int i = 0; i < 250; i++) alertLog.Add(new PastAlert(minute0.AddMinutes(i), "Title", $"alert {i}"));
IReadOnlyList<PastAlert> pastAlerts = new AlertLog(alertsPath).NewestFirst;
Expect("past alerts: the last 100 are there after a restart, newest first", pastAlerts.Count == 100 && pastAlerts[0].Text == "alert 249" && pastAlerts[^1].Text == "alert 150" && File.ReadAllLines(alertsPath).Length <= 250);

Expect("graph marks: their own list can be longer", LogWith(120, 110) == 110);
int LogWith(int added, int kept)
{
    string path = Path.Combine(checksRoot, "events.jsonl");
    var log = new AlertLog(path, kept);
    for (int i = 0; i < added; i++) log.Add(new PastAlert(minute0, "", $"event {i}"));
    return new AlertLog(path, kept).NewestFirst.Count;
}

IReadOnlyList<(double X, GraphEvent[] Events)> marks = PowerTray.Controls.UsageDetailGraphControl.GroupEvents(new[] { 50.0, 10, 15, 21, 24 }.Select(x => (x, new GraphEvent(minute0, $"at {x}"))));
Expect("graph marks: those that would cover each other are one, at the first of them", marks.Select(mark => (mark.X, mark.Events.Length)).SequenceEqual([(10, 2), (21, 2), (50, 1)]) && marks[0].Events[1].Text == "at 15");

// Parts of a browser: only the kind of process is read.
Expect("browser parts: Chrome, Edge and their relatives", new (string Line, string Part)[]
    {
        (@"""C:\x\chrome.exe"" --profile=type=renderer https://a.example/--type", BrowserParts.Itself), (@"chrome.exe --type=renderer --lang=en", BrowserParts.Pages), (@"chrome.exe --type=renderer --extension-process --lang=en", BrowserParts.Extensions),
        (@"chrome.exe --type=gpu-process", BrowserParts.Graphics), (@"chrome.exe --type=utility --utility-sub-type=network.mojom.NetworkService", BrowserParts.Network), (@"chrome.exe --type=utility --utility-sub-type=audio.mojom.AudioService", BrowserParts.Sound),
        (@"chrome.exe --type=utility --utility-sub-type=storage.mojom.StorageService", BrowserParts.Helpers), (@"chrome.exe --type=crashpad-handler", BrowserParts.Helpers)
    }.All(item => BrowserParts.Parse("chrome", item.Line) == item.Part) && BrowserParts.IsBrowser("msedgewebview2") && !BrowserParts.IsBrowser("notepad"));
Expect("browser parts: Firefox", BrowserParts.Parse("firefox", "firefox.exe") == BrowserParts.Itself && BrowserParts.Parse("Firefox", "firefox.exe -contentproc -isForBrowser 5 tab ") == BrowserParts.Pages &&
    BrowserParts.Parse("firefox", "firefox.exe -contentproc 7 gpu") == BrowserParts.Graphics && BrowserParts.Parse("firefox", "firefox.exe -contentproc 8 utility") == BrowserParts.Helpers);
UsageSlice Browsing(int minute, double pages, double extensions, double other) => new(minute0.AddMinutes(minute), 60, true, pages + extensions + other, 0, 0.2, new() { ["Browser"] = (pages + extensions) * 60, ["Tool"] = other * 60 },
    PartCpuSeconds: new() { [BrowserParts.KeyOf("Browser", BrowserParts.Pages)] = pages * 60, [BrowserParts.KeyOf("Browser", BrowserParts.Extensions)] = extensions * 60 });
UsageSlice browsed = AppUsageHistoryService.Merge(Browsing(0, 10, 0, 5), Browsing(1, 10, 20, 5));
Expect("browser parts: joined minutes add them up, and minutes from before have none", browsed.PartCpuSeconds![BrowserParts.KeyOf("Browser", BrowserParts.Extensions)] == 1200 && browsed.PartCpuSeconds[BrowserParts.KeyOf("Browser", BrowserParts.Pages)] == 1200 &&
    AppUsageHistoryService.Merge(browsed with { PartCpuSeconds = null }, browsed).PartCpuSeconds!.Count == 2);
IReadOnlyList<BrowserPart> browserUse = BrowserParts.Use([browsed], "browser", minute0, minute0.AddMinutes(2), steady);
AppUsageRow browserRow = AppUsageHistoryService.BuildTable([browsed], minute0, minute0.AddMinutes(2), batteryOnly: false, steady, AppColumn.Cpu).Apps.Single(app => app.Name == "Browser");
Expect("browser parts: their watts are those of the browser", browserUse.Count == 2 && browserUse.All(part => Math.Abs(part.CpuPercent - 10) < 0.01 && part.Watts > 0) && Math.Abs(browserUse.Sum(part => part.Watts) / 30 - browserRow.WattHours) < 0.001 && BrowserParts.Use([browsed], "Tool", minute0, minute0.AddMinutes(2), steady).Count == 0);
Expect("browser parts: tells when extensions take a large part", BrowserParts.Describe(browserUse).StartsWith("Extensions take") && !BrowserParts.Describe([new("Pages", 3, 10, 0), new("Extensions", 0.1, 0.3, 0)]).StartsWith("Extensions"));

// Full by a time.
BatteryUsageBucket Charged(int quarter, int percent, bool charging = true) => new() { Start = minute0.AddMinutes(quarter * 15), BatteryPercent = percent, IsPluggedIn = true, IsCharging = charging, HasData = true };
ChargeSpeed usualSpeed = ChargePlan.Learn([]), learnedSpeed = ChargePlan.Learn([Charged(0, 50), Charged(1, 60), Charged(2, 70), Charged(3, 79), Charged(4, 84), Charged(5, 87), Charged(6, 90), Charged(9, 90, false)]);
Expect($"full by: learns how fast it charges, slower above 80% ({learnedSpeed.Below:N0} and {learnedSpeed.Above:N0}% an hour)", usualSpeed == new ChargeSpeed(40, 20) && Math.Abs(learnedSpeed.Below - 34) < 0.1 && Math.Abs(learnedSpeed.Above - 12) < 0.1);
Expect("full by: a slow charger without a full charge so far is slow above 80% too", ChargePlan.Learn([Charged(0, 50), Charged(1, 53), Charged(2, 56)]) == new ChargeSpeed(12, 6));
Expect("full by: the start leaves time for the rest, with half an hour to spare", minute0 - ChargePlan.StartFor(minute0, 80, usualSpeed) == TimeSpan.FromMinutes(90) && minute0 - ChargePlan.StartFor(minute0, 60, usualSpeed) == TimeSpan.FromMinutes(120) && minute0 - ChargePlan.StartFor(minute0, 90, usualSpeed) == TimeSpan.FromMinutes(60) && minute0 - ChargePlan.StartFor(minute0, 100, usualSpeed) == TimeSpan.FromMinutes(30));
Expect("full by: tells to plug in the charger, and to leave the lid open", PowerTray.ViewModels.MainViewModel.DescribeFullBy(minute0, minute0.AddHours(-1), pluggedIn: false).Contains($"before {minute0:t}") && PowerTray.ViewModels.MainViewModel.DescribeFullBy(minute0, minute0, pluggedIn: false).Contains("now") && PowerTray.ViewModels.MainViewModel.DescribeFullBy(minute0, minute0.AddHours(-1), pluggedIn: true).Contains("lid open"));

// A run on the graph.
AppRun RunAt(double hoursAgo, double minutes) => new("A", changeNow.AddHours(-hoursAgo), minutes * 60, minutes * 6, 20, 0, 0);
var onGraph = PowerTray.ViewModels.MainViewModel.FindOnGraph(RunAt(3, 20), changeNow);
var longAgo = PowerTray.ViewModels.MainViewModel.FindOnGraph(RunAt(100, 90), changeNow);
Expect("run on the graph: the shortest period that holds it, whole points around it", onGraph.Period.Length > TimeSpan.FromHours(3) && onGraph.Period.Length < longAgo.Period.Length && longAgo.Period.Length >= TimeSpan.FromHours(100) &&
    new[] { (onGraph, RunAt(3, 20)), (longAgo, RunAt(100, 90)) }.All(item => item.Item1.Start <= item.Item2.Start && item.Item1.End >= item.Item2.End && item.Item1.Start.UtcTicks % item.Item1.Period.Slot.Ticks == 0 && item.Item1.End - item.Item2.End <= item.Item1.Period.Slot));

// Names in the network use of Windows.
Expect("network use: names of programs, Store apps and Windows itself", AppNetworkUse.NameOf(@"\device\harddiskvolume3\x\foo.exe", name => name == "foo" ? "Foo App" : null) == "Foo App" && AppNetworkUse.NameOf(@"\device\harddiskvolume3\x\gone.exe", _ => null) == "gone" &&
    AppNetworkUse.NameOf("Maker.Music_abc123", _ => null) == "Music" && AppNetworkUse.NameOf(@"System\IPv6 Control Message", _ => null) == "System" && AppNetworkUse.NameOf("", _ => null) == "Other");

// Pausing a program of our own: it stops, goes on, and also goes on when PowerTray forgets it.
if (PausedApps.IsSupported)
{
    using var busyProgram = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/d /c \"for /L %i in (1,1,200000000) do @rem\"") { CreateNoWindow = true, UseShellExecute = false })!;
    try
    {
        busyProgram.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; // It would take over a lower one of ours.
        (int, long) target = (busyProgram.Id, busyProgram.StartTime.ToFileTime());
        double Cpu()
        {
            busyProgram.Refresh();
            return busyProgram.TotalProcessorTime.TotalMilliseconds;
        }

        // Waits instead of measuring for a second: a busy PC gives it the CPU late.
        async Task<bool> Works()
        {
            double before = Cpu();
            for (int i = 0; i < 200 && Cpu() - before < 100; i++) await Task.Delay(100);
            return Cpu() - before >= 100;
        }

        bool free = await Works();
        using var paused = new PausedApps();
        bool wrongTime = paused.Add([(target.Item1, target.Item2 - 1)]) == 0;
        int count = paused.Add([target, (Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().StartTime.ToFileTime())]);
        await Task.Delay(200);
        double stoppedAt = Cpu();
        await Task.Delay(1500);
        double stopped = Cpu() - stoppedAt;
        bool isPaused = paused.IsPaused(target.Item1, target.Item2) && !busyProgram.HasExited;
        paused.Remove([target]);
        bool resumed = await Works();
        paused.Add([target]);
        paused.Dispose();
        bool afterClosing = await Works();
        Expect($"pause: stops, goes on, and goes on when PowerTray closes (works {free}, paused {count} {isPaused}, then {stopped:N0} ms of CPU, goes on {resumed}, after closing {afterClosing})", free && stopped < 20 && resumed && afterClosing && isPaused && wrongTime && count == 1);

        uint normal = EfficiencyModeService.GetPriority(target);
        bool isSet = EfficiencyModeService.SetPriority(target, 0x4000);
        uint lower = EfficiencyModeService.GetPriority(target);
        Expect($"priority: read and changed ({normal:X}, {isSet}, {lower:X})", normal == 0x20 && isSet && lower == 0x4000 && EfficiencyModeService.GetPriority((target.Item1, target.Item2 - 1)) == 0);
    }
    finally
    {
        busyProgram.Kill();
    }
}

// The lesson finds the watts of a made-up PC, also on a noisy one; a charger stops it.
var lessonNoise = new Random(5);
(DrainModel? Model, int Changes) RunLesson(double pluggedAfterSeconds, double wattsPerCpu)
{
    var lesson = new DrainLesson(minute0);
    var readings = new List<UsageSlice>();
    int changes = 0;
    for (double second = 5; second <= DrainLesson.Length.TotalSeconds + 60 && lesson.Current is { } step; second += 5)
    {
        double cpu = 4 + step.CpuLoad * 100 + lessonNoise.NextDouble() * 4;
        readings.Add(new UsageSlice(minute0.AddSeconds(second - 5), 5, true, cpu, 0, (5 + wattsPerCpu * cpu + 0.04 * step.Brightness + lessonNoise.NextDouble()) * 5 / 3600, new() { ["A"] = cpu * 5 }, null, step.Brightness));
        changes += lesson.Observe(minute0.AddSeconds(second), second > pluggedAfterSeconds, _ => readings) ? 1 : 0;
    }

    return (lesson.IsStopped ? null : lesson.Teach(DrainModel.Empty), changes);
}

// A PC on which saving helps down to 75, and more than that only makes it slower. It gets warmer all the time.
(CpuTest Test, CpuTestResult? Result, int Changes) RunCpuTest(Func<int?, double> wattsOf, double othersAtEnd = 3, double pluggedAfterSeconds = double.MaxValue, double noise = 0.2)
{
    var test = new CpuTest([0, 25, 50, 75, 100], minute0);
    var random = new Random(7);
    var readings = new List<UsageSlice>();
    int changes = 0;
    for (double second = 2; test.IsRunning; second += 2)
    {
        double watts = wattsOf(test.Value) + second * 0.0005 + (random.NextDouble() - 0.5) * noise;
        readings.Add(new UsageSlice(minute0.AddSeconds(second - 2), 2, true, 10, 0, watts * 2 / 3600, new() { ["Me"] = 8 * 2, ["B"] = (second > 800 ? othersAtEnd : 3) * 2 }, null, 60));
        changes += test.Observe(minute0.AddSeconds(second), second > pluggedAfterSeconds, "me", _ => readings, _ => 40 + (test.Value ?? 50) * 0.2) ? 1 : 0;
    }

    return (test, test.Judge(), changes);
}

double SavingWatts(int? value) => value switch { null => 7, 0 => 8, 25 => 7.5, 50 => 7, _ => 5.5 };
(CpuTest cpuTest, CpuTestResult? cpuResult, int cpuChanges) = RunCpuTest(SavingWatts);
Expect("CPU test: the fastest of those that save the most, although the PC gets warmer", cpuResult is { Best.Value: 75, Rows.Count: 6 } && cpuChanges == 12 && Math.Abs(cpuResult.Before.Watts - cpuResult.Best.Watts - 1.5) < 0.1 && cpuResult.Error < 0.5
    && cpuResult.Text.StartsWith("\"More saving (75)\" needs ") && cpuResult.Text.Contains("10% longer"));
Expect("CPU test: nothing to change when all need about the same", RunCpuTest(_ => 7).Result is { Best: null } same && same.Text.StartsWith("No choice saves clearly more"));
Expect("CPU test: no claim when the watts jump around", RunCpuTest(SavingWatts, noise: 60).Result is null or { Best: null } or { Error: > 1.5 });
Expect("CPU test: no claim when other apps got busy, and none with the charger", RunCpuTest(SavingWatts, othersAtEnd: 20) is { Result: null, Test.Problem: { } cpuBusy } && cpuBusy.Contains("other apps were busy")
    && RunCpuTest(SavingWatts, pluggedAfterSeconds: 200) is { Result: null, Test: { Value: null, Problem: { } cpuCharger } } && cpuCharger.Contains("on battery"));
using (var cpuWork = new CpuWork())
{
    cpuWork.Start();
    Thread.Sleep(1200);
    Expect("CPU work: real jobs of about 40 ms, and none from the future", cpuWork.MillisecondsSince(DateTimeOffset.Now.AddSeconds(-1)) is > 5 and < 300 && cpuWork.MillisecondsSince(DateTimeOffset.Now.AddMinutes(1)) is null);
}

double? topSpeed = CpuWork.ReadTopGigahertzAsync().Result;
Expect($"CPU speed at full work: sensible where Windows tells it ({topSpeed:0.0} GHz)", topSpeed is null or (> 0.3 and < 8));
Expect($"power in effect: what Windows uses is one of the values it has, for every setting ({PowerControlInfo.All.Sum(info => info.Settings.Count(id => info.Setting(id).InEffect() is not null))} told)", PowerControlInfo.All.All(info => info.Settings.All(id => info.Setting(id) is var setting
    && (setting.InEffect() is not { } used || PowerPlanSetting.ActivePlan() is var plan && setting.Plans(true).Concat(setting.Plans(false)).Append(plan).SelectMany(each => new[] { setting.Read(true, each), setting.Read(false, each) }).OfType<int>().Any(value => info.NameOf(value) == info.NameOf(used))))));
Expect("lesson: 15 minutes are enough to learn the watts", RunLesson(double.MaxValue, 0.5) is { Changes: 12, Model: { } taught } && taught.Learned() is { } lessonWatts && Math.Abs(lessonWatts.WattsPerCpuPercent - 0.5) < 0.05 && Math.Abs(lessonWatts.WattsPerBrightnessPercent - 0.04) < 0.01);
Expect("lesson: stopped by the charger, and nothing learned from nonsense", RunLesson(100, 0.5).Model is null && RunLesson(double.MaxValue, -0.1).Model is null);
Expect("lesson: the 12 steps do not change brightness and load together", DrainLesson.Steps.Count == 12 && DrainLesson.Steps.Zip(DrainLesson.Steps.Skip(1)).All(pair => pair.First != pair.Second));
Expect("CPU temperature: from the registers of a real Core Ultra, and none without a valid reading", CpuTemperature.FromRegisters(0x80640000, 0x88170E8A) == 77 && CpuTemperature.FromRegisters(0x80640000, 0x00170E8A) is null && CpuTemperature.FromRegisters(0, 0) is null);
Expect("one missed temperature: tried again after seconds, and rarer while nobody answers", BuiltInSensorProvider.RetryAfter(1) == TimeSpan.FromSeconds(5) && BuiltInSensorProvider.RetryAfter(3) == TimeSpan.FromSeconds(20) && BuiltInSensorProvider.RetryAfter(2000) == TimeSpan.FromMinutes(5));
System.Windows.Point[] line = [new(10, 50), new(20, 10), new(40, 10)];
Expect("the point on a graph follows the line between two readings, and shows nothing beside it", PowerTray.Controls.GraphCurve.HeightAt(line, 10) is < 50.01 and > 49.9 && Math.Abs(PowerTray.Controls.GraphCurve.HeightAt(line, 15)!.Value - 30) < 0.1
    && PowerTray.Controls.GraphCurve.HeightAt(line, 12) > PowerTray.Controls.GraphCurve.HeightAt(line, 13) && Math.Abs(PowerTray.Controls.GraphCurve.HeightAt(line, 33)!.Value - 10) < 0.01
    && PowerTray.Controls.GraphCurve.HeightAt(line, 9) is null && PowerTray.Controls.GraphCurve.HeightAt(line, 41) is null && PowerTray.Controls.GraphCurve.HeightAt([], 5) is null);
Expect("CPU watts: energy over time, and none after a reset", Math.Abs(BuiltInSensorProvider.Watts(10388300000, 1527)!.Value - 24.49) < 0.01 && BuiltInSensorProvider.Watts(-5, 1000) is null && BuiltInSensorProvider.Watts(5, 0) is null);
Expect("new version: only a higher one counts", UpdateCheck.ParseNewer("{\"tag_name\":\"v1.2.0\"}", new Version(1, 1, 9, 0))?.Version.ToString() == "1.2.0" && UpdateCheck.ParseNewer("{\"tag_name\":\"v1.2.0\"}", new Version(1, 2, 0, 0)) is null &&
    UpdateCheck.ParseNewer("{\"tag_name\":\"0.9.3\"}", new Version(0, 14, 0, 0)) is null && UpdateCheck.ParseNewer("{\"message\":\"Not Found\"}", new Version(1, 0)) is null);
Expect("history of an app without records", AppHistory.Build([], "A", noon, DrainModel.Empty) is { Summary: "No battery use recorded in the last 14 days." } empty && empty.Hours.All(hour => hour.Value == 0));

// The app costs 3 W. A reading every 5 seconds, the app is closed after 5 minutes.
(string Result, List<string> Told, AppTestResult? Measured) RunTest(double otherCpuAfter = 3, double wobble = 0.2, bool plugIn = false, bool screenOff = false, bool closeEarly = false, bool reopen = false, bool neverClose = false)
{
    var test = new AppTest("A", minute0);
    var readings = new List<UsageSlice>();
    var told = new List<string>();
    for (int i = 0; i < 600 && test.IsRunning; i++)
    {
        double at = i * 5;
        bool runs = neverClose || at < (closeEarly ? 60 : 300) || (reopen && at is >= 330 and < 360);
        double watts = (runs ? 12 : 9) + (i / (wobble > 1 ? 8 : 4) % 2 == 0 ? wobble : -wobble);
        readings.Add(new(minute0.AddSeconds(at), 5, true, 10, 5, watts * 5 / 3600, new() { ["A"] = runs ? 50 : 0, ["B"] = (runs ? 3 : otherCpuAfter) * 5 }, null, 60, Away: screenOff && at > 100));
        if (test.Observe(minute0.AddSeconds(at + 5), runs, plugIn && at > 100, 50, _ => readings) is { } message)
        {
            told.Add(message);
        }
    }

    return (test.Describe(minute0), told, test.Measured);
}

(string testResult, List<string> told, AppTestResult? measured) = RunTest();
Expect("app test: measures, asks to close the app, measures again", told.Count == 2 && told[0].StartsWith("Now close A") && testResult.StartsWith($"Without A: {3.0:N1} W less. {12.0:N1} W with it, {9.0:N1} W without (± ") && testResult.EndsWith("1h 23m more from now."));
Expect("app test: keeps the numbers, not the time left of that moment, and nothing after a failed test", measured is { ByItself: false } && Math.Abs(measured.Watts!.Value - 3) < 0.1 && testResult.StartsWith(measured.Text) && !measured.Text.Contains("more from now") && RunTest(plugIn: true).Measured is null);
Expect("app test: opening the app again waits for the user", RunTest(reopen: true) is { Told: { Count: 3 } } again && again.Told[1].StartsWith("A is running again") && again.Result.StartsWith("Without A: "));
Expect("app test: no claim when the watts jump around", RunTest(wobble: 8).Result.StartsWith("A makes no clear difference"));
Expect("app test: no claim when other apps got busy", RunTest(otherCpuAfter: 20).Result.StartsWith($"No reliable result: the other apps used 17% CPU more"));
Expect("app test: stops when it cannot work", RunTest(plugIn: true).Result.Contains("on battery") && RunTest(screenOff: true).Result.Contains("the screen went off") && RunTest(closeEarly: true).Result.Contains("closed before") && RunTest(neverClose: true).Result.Contains("still running"));
(bool, int)[] Levels(params (bool PluggedIn, int Percent)[] oldestFirst) => oldestFirst.Reverse().ToArray();
Expect("unplugged at: the level at that moment", BatteryTimeRules.FindUnpluggedAt(Levels((true, 80), (true, 80), (true, 79), (false, 79), (false, 78), (false, 60))) == 79);
Expect("unplugged at: a short charger dropout is not a new start", BatteryTimeRules.FindUnpluggedAt(Levels((true, 80), (true, 80), (true, 80), (false, 80), (false, 70), (true, 70), (false, 70), (false, 65))) == 80);
Expect("unplugged at: unknown when that moment was not recorded", BatteryTimeRules.FindUnpluggedAt(Levels((true, 80), (true, 80), (true, 80), (false, 60))) is null && BatteryTimeRules.FindUnpluggedAt(Levels((false, 40), (false, 90))) is null && BatteryTimeRules.FindUnpluggedAt([]) is null);
Expect("Save battery by itself: below the level, on battery, and not after the user turned it off",
    BatteryTimeRules.ShouldSaveBattery(false, 29, 30, false) && !BatteryTimeRules.ShouldSaveBattery(false, 30, 30, false) && !BatteryTimeRules.ShouldSaveBattery(true, 29, 30, false)
    && !BatteryTimeRules.ShouldSaveBattery(false, 29, 30, true) && !BatteryTimeRules.ShouldSaveBattery(false, 29, 0, false) && !BatteryTimeRules.ShouldSaveBattery(false, 0, 30, false));
Expect("charging in words", DellChargeRules.DescribeCharging(38, 60).StartsWith("Charging with 38") && DellChargeRules.DescribeCharging(0, 57) == "Plugged in, not charging" && DellChargeRules.DescribeCharging(0, 100) == "Plugged in, battery is full" && DellChargeRules.DescribeCharging(null, 57) == "Plugged in" && DellChargeRules.DescribeCharging(-5, 57).Contains("still gives 5"));
Expect("charge limits in words, and nothing when they are not known", DellChargeRules.DescribeLimits("PrimaryBattChargeCfg=Custom:50-80", "", false) == "Charging starts below 50% and stops at 80%" && DellChargeRules.DescribeLimits("PrimaryBattChargeCfg=Custom:50-80", "", true) == "Charging stops at 80%"
    && DellChargeRules.DescribeLimits("PrimaryBattChargeCfg=Adaptive", "Adaptive", false).EndsWith(": Adaptive") && DellChargeRules.DescribeLimits("Unavailable", "Unavailable", false).Length == 0 && DellChargeRules.DescribeLimits("PrimaryBattChargeCfg=Standard", "Standard", false).Length == 0);
ProcessUsageInfo Process(string name, int id, double cpu, double gpu = 0, long megabytes = 0, double disk = 0) => new() { DiskSpeed = disk, Name = name, ProcessId = id, CpuPercent = cpu, GpuPercent = gpu, MemoryBytes = megabytes << 20, Started = id == 0 ? default : DateTime.Today };
ProcessUsageInfo[] usage = [Process("Small", 10, 2, megabytes: 900), Process("Big", 20, 5, disk: 3), Process("Big", 21, 9, disk: 1.5), Process("Big", 0, 1), Process("Gone", 0, 3)];
var gains = new Dictionary<string, TimeSpan> { ["Small"] = TimeSpan.FromMinutes(40) };
IReadOnlyList<ProcessRow> Rows(ProcessColumn sort = ProcessColumn.Watts, bool isAscending = false, string filter = "", params string[] expanded) =>
    ProcessRows.Build(usage, CpuWatts.OfApp(null, 0.5, null), gains, sort, isAscending, filter, expanded.ToHashSet(), 20);
Expect("processes: one line per app, most watts first, and what ended meanwhile counts but is not a process", Rows().Select(row => row.Name).SequenceEqual(["Big", "Gone", "Small"])
    && Rows()[0] is { Count: 2, Cpu: 15, Watts: 7.5, CanExpand: true, CanEnd: true, TimeText: "" } && Rows()[1] is { Count: 0, CountText: "ended", CanEnd: false } && Rows()[2].TimeText == "+40 min");
Expect("processes: the disk column adds up an app, and sorts", Rows(ProcessColumn.Disk)[0] is { Name: "Big", Disk: 4.5 } writer && writer.DiskText == $"{4.5:N1} MB/s" && writer.Totals.Disk == 4.5 && Rows(ProcessColumn.Disk, expanded: "Big")[1].ProcessId == 20 && Rows(ProcessColumn.Disk, isAscending: true)[^1].Name == "Big");
Expect("processes: every column sorts, and turns around", Rows(ProcessColumn.Memory)[0].Name == "Small" && Rows(ProcessColumn.Time)[0].Name == "Small" && Rows(ProcessColumn.Cpu, isAscending: true)[0].Name == "Small" && Rows(ProcessColumn.Name, isAscending: true)[0].Name == "Big");
Expect("processes: an open app shows its own below it, by the same column", Rows(expanded: "Big").Select(row => row.ProcessId).SequenceEqual([0, 21, 20, 0, 0]) && Rows(expanded: "Small").Count == 3);
Expect("processes: the filter finds names and numbers", Rows(filter: " sma").Single().Name == "Small" && Rows(filter: "21").Select(row => (row.Name, row.ProcessId)).SequenceEqual([("Big", 0), ("Big", 21)]) && Rows(filter: "nothing").Count == 0);
IReadOnlyList<ProcessRow> InGroups(params string[] closed) => ProcessRows.Build([Process("Editor", 51, 2), Process("Editor", 52, 1), Process("Helper", 53, 9), Process("Mail", 54, 0.5)], (cpu, _) => cpu, gains, ProcessColumn.Cpu, false, "", closed.ToHashSet(), 20, withWindow: new HashSet<int> { 52, 54 }, trendOf: ids => [ids.Sum()]);
Expect("processes: apps with a window above, the rest below, each group with its own sum", InGroups() is [{ IsGroup: true, Name: "Apps", Count: 2, Cpu: 3.5, CanEnd: false }, { Name: "Editor" }, { Name: "Mail" }, { IsGroup: true, Cpu: 9, IsExpanded: true }, { Name: "Helper" }] && InGroups()[1].Trend.SequenceEqual([103f]) && !InGroups()[0].ToApp().CanSlow
    && InGroups(ProcessRows.AppsKey).Select(row => row.Name).SequenceEqual(["Apps", "Background processes", "Helper"]));
Expect("windows: reading them finds some, and never the desktop itself", AppWindows.ReadProcessIds().All(id => id > 0));
Expect("memory: its parts are not larger than all of it", MemoryCounters.ReadParts() is not { } memoryParts || memoryParts is { Windows: > 0, Free: >= 0 } && memoryParts.Windows + memoryParts.KeptFiles + memoryParts.Free <= ProcessStatsService.GetMemoryInfo().TotalBytes);
Expect("processes: apps that do next to nothing stay in place, a busy one does not", ProcessRows.Build([Process("Alpha", 41, 0.01), Process("Beta", 42, 0.09), Process("Busy", 43, 3)], (_, _) => 0, gains, ProcessColumn.Watts, false, "", new HashSet<string>(), 20).Select(row => row.Name).SequenceEqual(["Busy", "Alpha", "Beta"]));
ProcessUsageInfo[] online = [new() { Name = "Sync", ProcessId = 31, NetworkSpeed = 2.5, Started = DateTime.Today }, new() { Name = "Sync", ProcessId = 32, NetworkSpeed = 0.5, Started = DateTime.Today }, new() { Name = "Mail", ProcessId = 33, NetworkSpeed = 0.02, Started = DateTime.Today }, new() { Name = "Idle", ProcessId = 34, NetworkSpeed = 0, Started = DateTime.Today }];
IReadOnlyList<ProcessRow> byNetwork = ProcessRows.Build(online, CpuWatts.OfApp(null, 0.5, null), new Dictionary<string, TimeSpan>(), ProcessColumn.Network, false, "", new HashSet<string>(), 0);
Expect("processes: the network column adds up an app, and sorts", byNetwork.Select(row => row.NetworkText).SequenceEqual([$"{3.0:N1} MB/s", "20 KB/s", "0 KB/s"]) && byNetwork[0].Totals.Network is > 3.01 and < 3.03 && Rows()[0].Network is null && Rows()[0].NetworkText == "");
ProcessUsageInfo Script(string name, int id, double cpu, string starter) => new() { Name = name, ProcessId = id, CpuPercent = cpu, Starter = starter, Started = DateTime.Today };
ProcessUsageInfo[] launched = [Process("Terminal", 1, 1), Script("Python (a.py)", 2, 6, "Terminal"), Script("PowerShell", 3, 2, "terminal"), Script("Python (b.py)", 4, 3, "Closed"), Process("Editor", 5, 8)];
IReadOnlyList<ProcessRow> Grouped(bool isGrouped = true, string filter = "", params string[] expanded) => ProcessRows.Build(launched, CpuWatts.OfApp(null, 0.5, null), new Dictionary<string, TimeSpan> { ["Python (a.py)"] = TimeSpan.FromMinutes(9), ["Terminal"] = TimeSpan.FromMinutes(2) }, ProcessColumn.Watts, false, filter, expanded.ToHashSet(), 20, isGrouped);
Expect("processes: scripts count for the running app they were started in", Grouped().Select(row => row.Name).SequenceEqual(["Terminal", "Editor", "Python (b.py)"]) && Grouped()[0] is { Count: 3, ScriptCount: 2, Cpu: 9, Watts: 4.5, TimeText: "+11 min", Origin: "" } && Grouped()[1].ScriptCount == 0
    && Grouped(expanded: "Terminal").Select(row => row.Name).SequenceEqual(["Terminal", "Python (a.py)", "PowerShell", "Terminal", "Editor", "Python (b.py)"]) && Grouped(isGrouped: false).Count == 5);
Expect("processes: the filter shows a script below its app, and only that one", Grouped(filter: "a.py").Select(row => row.Name).SequenceEqual(["Terminal", "Python (a.py)"]) && Grouped(filter: "a.py")[0].Cpu == 9);
Expect("processes: Windows itself cannot be ended", !new ProcessRow("System", "System", 0, 0, 1, 0, default, 0, 0, 0, 0, new(0, 0, 0, 0, 0)).CanEnd);
var items = new System.Collections.ObjectModel.ObservableCollection<PowerTray.ViewModels.RowItem<ProcessRow>>();
PowerTray.ViewModels.MainViewModel.SyncItems(items, Rows(), row => row.Key);
PowerTray.ViewModels.RowItem<ProcessRow> small = items[2];
PowerTray.ViewModels.MainViewModel.SyncItems(items, Rows(ProcessColumn.Memory, expanded: "Big"), row => row.Key);
Expect("processes: a line keeps its item when it moves", items[0] == small && items.Select(item => item.Row.Key).SequenceEqual(Rows(ProcessColumn.Memory, expanded: "Big").Select(row => row.Key)));
var letters = new System.Collections.ObjectModel.ObservableCollection<PowerTray.ViewModels.RowItem<string>>();
int letterMoves = 0;
int MovesTo(string order)
{
    letterMoves = 0;
    PowerTray.ViewModels.MainViewModel.SyncItems(letters, order.Select(letter => letter.ToString()).ToArray(), row => row);
    return string.Concat(letters.Select(item => item.Row)) == order ? letterMoves : -1;
}

MovesTo("ABCDEFGH");
letters.CollectionChanged += (_, _) => letterMoves++;
var shuffle = new Random(1);
Expect("processes: one app that drops or climbs is one move, and any order comes out right", MovesTo("BCDEFGHA") == 1 && MovesTo("ABCDEFGH") == 1 && MovesTo("ACDEBFGH") == 1 && MovesTo("ACDEBFGH") == 0
    && Enumerable.Range(0, 500).All(_ => MovesTo(string.Concat("ABCDEFGHIJKL".OrderBy(_ => shuffle.Next()).Take(shuffle.Next(13)))) >= 0));
using (var victim = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!)
{
    long started = victim.StartTime.ToFileTime();
    Expect("ending a process: not another one that got its number", !ProcessReader.End(victim.Id, started + 1) && !victim.HasExited);
    Expect("ending a process: at once", ProcessReader.End(victim.Id, started) && victim.WaitForExit(5000));
}

// Own disk bytes, by the same Windows call as the list: the place of the number in it is not documented.
string diskFile = Path.Combine(Path.GetTempPath(), $"powertray-disk-{Guid.NewGuid():N}.bin");
long OwnDiskBytes() => new ProcessReader().ReadAll().Single(process => process.Id == Environment.ProcessId).DiskBytes;
long diskBefore = OwnDiskBytes();
using (var file = new FileStream(diskFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough | FileOptions.DeleteOnClose))
{
    file.Write(new byte[16 << 20]);
}

long diskWritten = OwnDiskBytes() - diskBefore;
Console.WriteLine($"     disk: wrote {16 << 20:N0} bytes, Windows counted {diskWritten:N0}");
// Windows Server, which runs these checks on GitHub, can have disk counting switched off.
bool isServer = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", null) is string installation && installation.StartsWith("Server");
Expect("disk: Windows counts what a process writes", isServer || diskWritten is >= 16 << 20 and < 48 << 20);
Dictionary<ulong, AdapterBytes> Adapters(params (ulong Id, long Received, long Sent)[] adapters) => adapters.ToDictionary(adapter => adapter.Id, adapter => new AdapterBytes($"A{adapter.Id}", adapter.Received, adapter.Sent));
Expect("network: all adapters together, named by the busiest one", DiskAndNetwork.Together(DiskAndNetwork.SpeedsOf(Adapters((1, 0, 0), (2, 5_000_000, 0)), Adapters((1, 1_000_000, 0), (2, 9_000_000, 2_000_000)), 2)) is { Down: 2.5, Up: 1, Total: 3.5, Adapter: "A2" });
Expect("network: a new adapter or one that starts counting again makes no jump, and the first reading says nothing", DiskAndNetwork.Together(DiskAndNetwork.SpeedsOf(Adapters((1, 9_000_000, 500)), Adapters((1, 100, 500), (2, 7_000_000, 0)), 1)) is { Total: 0, Adapter: "" } && DiskAndNetwork.Together(DiskAndNetwork.SpeedsOf(Adapters(), Adapters((1, 5, 5)), 1)) is null);
var interfaces = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().ToLookup(adapter => adapter.Name);
Expect("network: names and bytes are those .NET tells", DiskAndNetwork.ReadAdapters().Values.All(adapter => interfaces[adapter.Name].Any(same => Math.Abs(same.GetIPStatistics().BytesReceived - adapter.Received) < 50_000_000)));

var speeds = new DiskAndNetwork();
speeds.Read();
Thread.Sleep(300);
speeds.Read();
Expect("disk: every drive by itself, together as much as all of them", isServer || (speeds is { Disk: { } allDisks, Drives.Count: > 0 } && Math.Abs(speeds.Drives.Sum(drive => drive.Speed.Total) - allDisks.Total) < 0.01));

// Startup apps, in a registry key and a folder of their own.
string startupKey = $@"Software\PowerTrayChecks-{Guid.NewGuid():N}", startupFolder = Path.Combine(Path.GetTempPath(), $"powertray-startup-{Guid.NewGuid():N}");
const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run", approvedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
Directory.CreateDirectory(startupFolder);
using (Microsoft.Win32.RegistryKey root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(startupKey))
{
    try
    {
        using (Microsoft.Win32.RegistryKey run = root.CreateSubKey(runPath), approved = root.CreateSubKey(approvedPath + "Run"))
        {
            run.SetValue("Chat", @"""C:\Program Files\Chat\chat.exe"" --token secret");
            run.SetValue("Mail", @"C:\Program Files\Mail\mail.exe /background");
            run.SetValue("Old", "old.exe");
            approved.SetValue("Mail", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            approved.SetValue("Old", new byte[] { 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        }

        File.WriteAllText(Path.Combine(startupFolder, "Notes.lnk"), "");
        File.WriteAllText(Path.Combine(startupFolder, "desktop.ini"), "");
        StartupApp[] Read() => StartupApps.Read(root, startupFolder, isForEveryone: false).OrderBy(app => app.Name).ToArray();
        Expect("startup apps: from the registry and the folder, on unless switched off, and without what follows the program", Read().Select(app => (app.Name, Path.GetFileName(app.Path), app.IsOn)).SequenceEqual([("Chat", "chat.exe", true), ("Mail", "mail.exe", true), ("Notes", "Notes.lnk", true), ("Old", "old.exe", false)])
            && Read().All(app => app.CanSwitch && !app.Path.Contains("secret")));
        StartupApps.Switch(root, Read()[0], false);
        StartupApps.Switch(root, Read()[2], false);
        StartupApps.Switch(root, Read()[3], true);
        Expect("startup apps: switched like Task Manager does it, and only that one", Read().Select(app => app.IsOn).SequenceEqual([false, true, false, true]) && root.OpenSubKey(approvedPath + "Run")!.GetValue("Chat") is byte[] { Length: 12 } off && off[0] == 3 && BitConverter.ToInt64(off, 4) > 0);
        Expect("startup apps: those for everyone are left to Windows", StartupApps.Read(root, startupFolder, isForEveryone: true).All(app => !app.CanSwitch));
    }
    finally
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(startupKey);
        Directory.Delete(startupFolder, true);
    }
}

string TaskXml(string triggers, string user) => $"""<?xml version="1.0" encoding="UTF-16"?><Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Triggers>{triggers}</Triggers><Principals><Principal id="Author"><UserId>{user}</UserId></Principal></Principals><Actions Context="Author"><Exec><Command>"C:\Tools\sync.exe"</Command><Arguments>--password secret</Arguments></Exec></Actions></Task>""";
StartupApp? ParseTask(string triggers, string user = "S-1-5-21-1") => ScheduledTasks.Parse(@"\Folder\Sync", TaskXml(triggers, user), true, "S-1-5-21-1", @"PC\me");
Expect("scheduled tasks: those that start at sign-in or with Windows, without what follows the program", ParseTask("<LogonTrigger><Enabled>true</Enabled></LogonTrigger>") is { Name: "Sync", Path: @"C:\Tools\sync.exe", IsForEveryone: false, IsOn: true, CanSwitch: true, IsTask: true, ValueName: @"\Folder\Sync" } && ParseTask("<BootTrigger />", "S-1-5-18") is { IsForEveryone: true, CanSwitch: false });
Expect("scheduled tasks: not those with other times or a trigger that is off", ParseTask("<CalendarTrigger />") is null && ParseTask("<LogonTrigger><Enabled>false</Enabled></LogonTrigger>") is null && ParseTask("") is null && ParseTask("<LogonTrigger />", @"pc\ME") is { IsForEveryone: false });
ScheduledTasks.ReadAll();

StartedProcess Started(int id, int parent, long start, string path, double cpuSeconds, double megabytes = 0) => new(id, parent, start, path, (long)(cpuSeconds * TimeSpan.TicksPerSecond), (long)(megabytes * DiskAndNetwork.Megabyte));
IReadOnlyList<StartupCost> startCosts = StartupCosts.Sum([Started(1, 0, 10, @"C:\Windows\explorer.exe", 5), Started(2, 1, 20, @"C:\Apps\Chat\Update.exe", 1), Started(3, 2, 30, @"C:\Apps\Chat\app-1\chat.exe", 4, 100), Started(4, 3, 40, @"C:\Apps\Chat\app-1\chat.exe", 2), Started(5, 1, 25, @"C:\Apps\Sync\sync.exe", 3), Started(6, 5, 15, @"C:\Other\old.exe", 1)]);
Expect("startup costs: helpers count for the program that started them, not for the desktop, and a reused number is no parent", startCosts.Single(cost => cost.Path.EndsWith("Update.exe")) is { CpuSeconds: 7, DiskMegabytes: 100 } && startCosts.Single(cost => cost.Path.EndsWith("sync.exe")).CpuSeconds == 3 && startCosts.Single(cost => cost.Path.EndsWith("old.exe")).CpuSeconds == 1 && startCosts.Single(cost => cost.Path.EndsWith("explorer.exe")).CpuSeconds == 5);
StartupApp ByPath(string name, string path) => new(name, path, "Registry", false, true, "Run", name);
StartupApp chatApp = ByPath("Chat", @"C:\Apps\Chat\chat.exe"), syncApp = ByPath("Sync", "sync.exe"), windowsApp = ByPath("Tray", @"C:\Windows\System32\tray.exe"), storeApp = ByPath("Contoso.Notes_abc123 StartTask", "");
IReadOnlyDictionary<StartupApp, StartupCost> matchedCosts = StartupCosts.Match([chatApp, syncApp, windowsApp, storeApp], [.. startCosts, new(@"C:\Windows\System32\other.exe", 9, 0), new(@"C:\Program Files\WindowsApps\Contoso.Notes_1.2.0.0_x64__abc123\notes.exe", 6, 0)]);
Expect("startup costs: found by path, by folder, by file name and by Store app, but not by a Windows folder", matchedCosts.Count == 3 && matchedCosts[chatApp].CpuSeconds == 7 && matchedCosts[syncApp].CpuSeconds == 3 && matchedCosts[storeApp].CpuSeconds == 6);

string WakeXml(string settings) => $"""<?xml version="1.0" encoding="UTF-16"?><Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Settings>{settings}</Settings></Task>""";
Expect("wake: a task only with its own setting", ScheduledTasks.MayWake(WakeXml("<WakeToRun>true</WakeToRun>")) && !ScheduledTasks.MayWake(WakeXml("<WakeToRun>false</WakeToRun>")) && !ScheduledTasks.MayWake(WakeXml("")));
IReadOnlyList<WakeDevice> wakeDevices = WakeSources.Devices("Mouse\r\nBuilt-in thing\r\n\r\n", "Mouse\r\nKeyboard\r\n");
Expect("wake: devices that may and those that could, each once", wakeDevices.SequenceEqual([new("Mouse", true), new("Built-in thing", true), new("Keyboard", false)]) && WakeSources.Devices("NONE\r\n\r\n", "").Count == 0);
IReadOnlyList<WakeTimer> wakeTimers = WakeSources.ParseTimers("""
    Timer set by [SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (SystemEventsBroker) expires at 3:15:32 AM on 1/2/2027.
      Reason: Windows will execute 'NT TASK\Sync' scheduled task that requested waking the computer.

    Timer set by [PROCESS] \Device\HarddiskVolume3\Users\me\Alarm.exe expires at 07:00:00 on 02.01.2027.
    """);
Expect("wake: timers with who, when and why, without paths", wakeTimers.Count == 2 && wakeTimers[0] is { Name: "SystemEventsBroker service", When: "3:15:32 AM" } && wakeTimers[0].Reason.StartsWith("Windows will execute") && wakeTimers[1] == new WakeTimer("Alarm", "", "07:00:00") && WakeSources.ParseTimers("There are no active wake timers in the system.").Count == 0);
ScheduledTasks.ReadWaking([]);
WakeSources.ReadTimerSetting(pluggedIn: true);

byte[] driveLog = new byte[512];
driveLog[1] = 310 & 255; driveLog[2] = 310 >> 8; driveLog[3] = 100; driveLog[4] = 50; driveLog[5] = 7;
BitConverter.TryWriteBytes(driveLog.AsSpan(48), 20_000_000L);
BitConverter.TryWriteBytes(driveLog.AsSpan(128), 1323L);
DriveHealth? goodDrive = DriveHealth.Parse("Disk X", driveLog);
Expect("SSD: wear, temperature and data written", goodDrive is { LeftPercent: 93, Celsius: 37, WrittenTerabytes: > 10.23 and < 10.25, Hours: 1323, Problem: "" } && DriveHealth.Parse("Disk X", new byte[512]) is null);
Expect("SSD: warnings, but not for a hot moment", (goodDrive! with { Warnings = 2 }).Problem == "" && (goodDrive with { Warnings = 4 }).Problem.Length > 0 && (goodDrive with { Warnings = 8 }).Problem.Contains("read") && (goodDrive with { UsedPercent = 91 }).Problem.Contains("90%") && (goodDrive with { Spare = 40 }).Problem.Length > 0);
DriveHealth.ReadAll();

SleepSession Slept(int day, double from, double hours, double? lost, string by = "") => new(TimeSpan.FromHours(hours), TimeSpan.FromHours(hours * 0.9), by) { Woke = new DateTimeOffset(new DateTime(2026, 3, day).AddHours(from + hours)), LostPercent = lost, LostWattHours = lost * 0.7 };
SleepSession[] nights = [Slept(3, -1, 8, 2), Slept(3, 13, 0.5, 1), Slept(4, -2, 5, 4, "Mouse"), Slept(4, 4, 3, 2, "Lid"), Slept(4, 15, 4, 9)];
IReadOnlyList<SleepSession> lastNight = SleepReport.NightBefore(new DateTime(2026, 3, 4), nights), nightBefore = SleepReport.NightBefore(new DateTime(2026, 3, 3), nights);
string nightText = SleepReport.DescribeNight(lastNight, nightBefore, ("Mail", 1.5));
Expect("night: its parts together, without the afternoon", lastNight.Count == 2 && nightBefore.Count == 2 && SleepReport.NightBefore(new DateTime(2026, 3, 5), nights).Count == 0);
Expect("night: loss, who used the most and the night before", nightText.StartsWith("Asleep 8h 0m") && nightText.Contains("lost 6%") && nightText.Contains("Interrupted once (Mouse)") && nightText.Contains("Mail used the most") && nightText.EndsWith("The night before: lost 3%."));
Expect("night: charged, unknown, and an app that hardly counts", SleepReport.DescribeNight([Slept(4, 0, 6, -20)], [], null).Contains("charged meanwhile") && SleepReport.DescribeNight([Slept(4, 0, 6, null)], [], null).Contains("not recorded") && !SleepReport.DescribeNight(lastNight, [], ("Mail", 0.2)).Contains("Mail"));

var dimmerSettings = new AppSettings { EnableScreenDimmer = true, EnableDimmerPerPower = true, ScreenDimmerLevel = 60 };
ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: false);
bool firstKeeps = dimmerSettings.ScreenDimmerLevel == 60;
ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: true);
dimmerSettings.ScreenDimmerLevel = 20;
ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: false);
bool batteryLevel = dimmerSettings.ScreenDimmerLevel == 60;
ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: true);
Expect("dimmer: each power source gets its last level back", firstKeeps && batteryLevel && dimmerSettings.ScreenDimmerLevel == 20 && !ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: true));
(dimmerSettings.DimmerLevelBeforeEvening, dimmerSettings.ScreenDimmerLevel) = (20, 45);
ScreenDimmerService.SwitchPower(dimmerSettings, pluggedIn: false);
Expect("dimmer: in the evening the schedule goes first, and the morning gets the right level", dimmerSettings.ScreenDimmerLevel == 45 && dimmerSettings.DimmerLevelBeforeEvening == 60);
Expect("dimmer: without the setting nothing changes", !ScreenDimmerService.SwitchPower(new AppSettings { EnableScreenDimmer = true, ScreenDimmerLevel = 60 }, pluggedIn: false));

Expect("dimmer: first the brightness of the screen, down to nothing at the mark", ScreenDimmerService.BrightnessFor(0) == 100 && ScreenDimmerService.BrightnessFor(20) == 60 && ScreenDimmerService.BrightnessFor(50) == 0 && ScreenDimmerService.BrightnessFor(90) == 0);
var oneScale = new AppSettings { ScreenDimmerLevel = 50, DimmerLevelBeforeEvening = 0, ScreenDimmerLastLevel = 45 };
ScreenDimmerService.ChangeScale(oneScale, screenFirst: true, brightness: 80);
Expect("dimmer: the new scale looks the same as brightness and overlay before", oneScale is { ScreenDimmerLevel: 30, DimmerLevelBeforeEvening: 10, ScreenDimmerLastLevel: 70, DimmerLevelOnBattery: null, IsDimmerScreenFirst: true });
var alreadyDark = new AppSettings { ScreenDimmerLevel = 45 };
ScreenDimmerService.ChangeScale(alreadyDark, screenFirst: true, brightness: 0);
bool staysDark = alreadyDark.ScreenDimmerLevel == 70;
ScreenDimmerService.ChangeScale(alreadyDark, screenFirst: false, brightness: 0);
Expect("dimmer: an overlay on the lowest brightness stays, and goes back to the old scale", staysDark && Math.Abs(alreadyDark.ScreenDimmerLevel - 45) < 0.01 && !alreadyDark.IsDimmerScreenFirst);

DateTimeOffset growthNow = noon;
UsageSlice MemorySlice(int minutesAgo, double leaky, double steady) => new(growthNow.AddMinutes(-minutesAgo), 60, false, 0, null, 0, [], AppMemory: new() { ["Leaky"] = leaky * 60, ["Steady"] = steady * 60 });
UsageSlice[] growth = Enumerable.Range(1, 240).Reverse().Select(ago => MemorySlice(ago, 400 + (240 - ago) * 20, 3000 + ago % 7 * 300)).ToArray();
var growing = SystemAlertRules.FindGrowing(growth, growthNow, new HashSet<string>());
Expect("memory that keeps growing: only the app that never gives any back", growing is { Name: "Leaky" } && growing.Value.Text.Contains("381 MB") && SystemAlertRules.FindGrowing(growth, growthNow, new HashSet<string> { "Leaky" }) is null);
Expect("memory that keeps growing: not old news and not a big app that grew a little", SystemAlertRules.FindGrowing(growth, growthNow.AddHours(1), new HashSet<string>()) is null && SystemAlertRules.FindGrowing(growth.Select(slice => slice with { AppMemory = new() { ["Big"] = (8000 + slice.AppMemory!["Leaky"] / 60 / 4) * 60 } }).ToArray(), growthNow, new HashSet<string>()) is null);

string reportPage = HtmlReport.Build("Day <1>", noon.AddHours(-2), noon, [new("Used", "5%")], [new LiveCard("Cpu", "CPU", "12%", "Average", [new(noon.AddHours(-1.5), 50), new(noon.AddHours(-1), null), new(noon.AddMinutes(-30), 100)], 0, 100, "%", "N0")],
    [new AppUsageRow("<script>alert(1)</script>", 5, 10, TimeSpan.FromMinutes(3), 1, 50, true)], [new GraphEvent(noon.AddHours(-1), "A & B")]);
Expect("report: names of programs are only text", !reportPage.Contains("<script>alert") && reportPage.Contains("&lt;script&gt;alert(1)") && reportPage.Contains("Day &lt;1&gt;") && reportPage.Contains("A &amp; B"));
Expect("report: a gap stays a gap", reportPage.Contains("d=\"M250 70h.1M750 0h.1\""));

string updateFile = Path.Combine(Path.GetTempPath(), $"powertray-check-{Guid.NewGuid():N}.exe");
File.WriteAllText(updateFile, "setup");
string rightHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("setup"u8)).ToLowerInvariant();
using (UpdateCheck.OpenChecked(updateFile, rightHash))
{
    bool isLocked = false;
    try { File.WriteAllText(updateFile, "other"); } catch (IOException) { isLocked = true; }
    Expect("update: the checked file cannot be replaced before it runs", isLocked);
}

bool isRefused = false;
try { UpdateCheck.OpenChecked(updateFile, new string('0', 64)); } catch (InvalidDataException) { isRefused = true; }
Expect("update: another file is refused and deleted", isRefused && !File.Exists(updateFile));
string ReleaseJson(string url, string digest) => $$"""{"tag_name":"v2.0.0","assets":[{"name":"notes.txt"},{"name":"PowerTraySetup-2.0.0.exe","browser_download_url":"{{url}}","digest":{{digest}}}]}""";
Expect("update: installs only from the release page and only with a checksum", UpdateCheck.ParseNewer(ReleaseJson("https://github.com/AndreySemjonov/PowerTray/releases/download/v2.0.0/x.exe", "\"sha256:ab\""), new Version(1, 0)) is { Setup: not null, Sha256: "ab" }
    && UpdateCheck.ParseNewer(ReleaseJson("https://example.com/x.exe", "\"sha256:ab\""), new Version(1, 0)) is { Setup: null } && UpdateCheck.ParseNewer(ReleaseJson("https://github.com/AndreySemjonov/PowerTray/releases/download/v2.0.0/x.exe", "null"), new Version(1, 0)) is { Setup: null });

// A throwaway process that a "crash" leaves slow, with a low priority and one processor.
using (var left = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!)
{
    try
    {
        var leftKey = (left.Id, left.StartTime.ToFileTime());
        nint allProcessors = left.ProcessorAffinity;
        var slowed = new EfficiencyModeService();
        slowed.SlowDown("ping", [leftKey]);
        var limited = new ProcessorLimits();
        limited.Limit("ping", 1, [leftKey]);
        CrashRestart.Remember(slowed.Changes.Concat(limited.Changes));
        left.Refresh();
        bool wasChanged = left.PriorityClass == System.Diagnostics.ProcessPriorityClass.Idle && left.ProcessorAffinity != allProcessors;
        int putBack = CrashRestart.PutBack();
        left.Refresh();
        Expect("after a crash: other programs are as they were before", wasChanged && putBack == 2 && left.PriorityClass != System.Diagnostics.ProcessPriorityClass.Idle && left.ProcessorAffinity == allProcessors && CrashRestart.PutBack() == 0);
    }
    finally
    {
        left.Kill();
    }
}

IReadOnlyList<WindowsServiceInfo> services = WindowsServices.ReadAll();
Expect("services: all with their state, start and process", services.Count > 50 && services.Single(service => service.Id == "RpcSs") is { IsRunning: true, ProcessId: > 0, Start: "Automatic", CanStop: false, CanStart: false });
Expect("services: only running or stopped ones can be switched, never disabled ones", new WindowsServiceInfo("A", "A", 1, "When needed", 0, false) is { CanStart: true, CanStop: false } && !new WindowsServiceInfo("A", "A", 1, "Disabled", 0, false).CanStart && new WindowsServiceInfo("A", "A", 4, "Automatic", 5, true) is { CanStart: false, CanStop: true } && !new WindowsServiceInfo("A", "A", 3, "", 5, true).CanStop);
Expect("services: a name with spaces stays one word of the command", WindowsServices.BuildCommand("My Service & more", start: false).ArgumentList.SequenceEqual(["stop", "My Service & more"]));
using (var command = System.Diagnostics.Process.Start(WindowsServices.BuildCommand("PowerTrayNoSuchService", start: false))!)
{
    const int noSuchService = 1060;
    Expect("services: the command tells what went wrong", command.WaitForExit(10000) && command.ExitCode == noSuchService);
}

foreach (System.Net.IPAddress address in new[] { System.Net.IPAddress.Loopback, System.Net.IPAddress.IPv6Loopback })
{
    using var listener = new System.Net.Sockets.TcpListener(address, 0);
    listener.Start();
    var here = (System.Net.IPEndPoint)listener.LocalEndpoint;
    using var client = new System.Net.Sockets.TcpClient(address.AddressFamily);
    client.Connect(here);
    TcpConnection[] own = TcpConnections.ReadAll().Where(connection => connection.ProcessId == Environment.ProcessId).ToArray();
    Expect($"connections: both sides and the waiting one, {address.AddressFamily}", own.Any(connection => connection.IsWaiting && connection.Local.Equals(here)) && own.Any(connection => connection.IsConnected && connection.Remote.Equals(here) && connection.Local.Equals(client.Client.LocalEndPoint)));
}

Expect("network use: numbers survive the way through the helper, nonsense does not", NetworkMeter.Parse(NetworkMeter.Format(new Dictionary<int, long> { [4] = 5_000_000_000, [77] = 1 })) is { Count: 2 } sentBytes && sentBytes[4] == 5_000_000_000 && NetworkMeter.Parse("x 1: :2 3:-4 5:6:7").Count == 0);
await CheckNetworkMeterAsync();

string[] Places(params string[] addresses) => addresses.Select(address => TcpConnections.PlaceOf(System.Net.IPAddress.Parse(address))).ToArray();
Expect("connections: where the other side is", Places("127.0.0.1", "::1").All(place => place == "This PC") && Places("10.1.2.3", "172.16.0.1", "192.168.1.5", "169.254.1.1", "100.100.1.1", "fe80::1", "fd00::1").All(place => place == "Local network") && Places("8.8.8.8", "172.32.0.1", "100.128.0.1", "2606:4700::1").All(place => place == "Internet"));
SystemRow Line(string name, string first, string third) => new(name, name, "", first, "", third, "", false);
SystemRow[] lines = [Line("b", "10.0.0.2", ""), Line("a", "", $"{9.5:N1}%"), Line("c", "10.0.0.1", $"{10.2:N1}%")];
string Order(SystemColumn? column, bool isAscending = true, string filter = "") => string.Concat(SystemRows.Arrange(lines, filter, column, isAscending).Select(row => row.Name));
Expect("system lists: numbers sort as numbers, empty cells stay last, no column keeps the order", Order(null) == "bac" && Order(SystemColumn.Name) == "abc" && Order(SystemColumn.Name, false) == "cba" && Order(SystemColumn.Third) == "acb" && Order(SystemColumn.Third, false) == "cab" && Order(SystemColumn.First) == "cba" && Order(null, filter: " 10.0") == "bc");
lines = lines.Select((row, i) => row with { Fourth = $"{i} mWh", Amounts = new Dictionary<SystemColumn, double> { [SystemColumn.Fourth] = new[] { 900, 20, 1000 }[i] } }).ToArray();
Expect("system lists: a column with units sorts by its amounts", Order(SystemColumn.Fourth, false) == "cba" && Order(SystemColumn.Name) == "abc");
Expect("cards: a dragged one takes the place of the other", PowerTray.ViewModels.MainViewModel.Move(["a", "b", "c"], "a", "c").SequenceEqual(["b", "c", "a"]) && PowerTray.ViewModels.MainViewModel.Move(["a", "b", "c"], "c", "a").SequenceEqual(["c", "a", "b"]) && PowerTray.ViewModels.MainViewModel.Move(["a", "b"], "x", "a").SequenceEqual(["a", "b"]));
var usualCulture = System.Globalization.CultureInfo.CurrentCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
Expect("tables: numbers and separator as set in Windows, quotes where needed, and no formulas", CsvTable.Build([["App", "Wh"], ["a;\"b\"", 1.5], ["=1+1", -2d], [null, 3d]]) == "App;Wh\r\n\"a;\"\"b\"\"\";1,5\r\n'=1+1;-2\r\n;3\r\n");
System.Globalization.CultureInfo.CurrentCulture = usualCulture;
Expect("this PC: Windows 11 by its build, and no empty lines", ComputerInfo.WindowsName("Windows 10 Pro", 26100, "24H2", "1") == "Windows 11 Pro 24H2 (26100.1)" && ComputerInfo.WindowsName("Windows 10 Pro", 19045, "22H2", "") == "Windows 10 Pro 22H2 (19045)" && ComputerInfo.Date("10/05/2026") == new DateTime(2026, 10, 5).ToString("d")
    && ComputerInfo.Read(new SystemMemoryInfo()).Any(fact => fact.Name == "Processor"));

SensorSample[] Power(Func<int, double> cpu, Func<int, double?> watts) => Enumerable.Range(0, 40).Select(i => new SensorSample { CpuUsagePercent = cpu(i), CpuPackagePowerWatts = watts(i) }).ToArray();
Expect("CPU watts: learned from the power reading of the CPU", Math.Abs(CpuWatts.PerPercent(Power(i => i, i => 4 + 0.3 * i)) ?? 0) is > 0.299 and < 0.301);
Expect("CPU watts: nothing without a change in load, without power readings, or when they do not fit", CpuWatts.PerPercent(Power(_ => 5, i => i)) is null && CpuWatts.PerPercent(Power(i => i, _ => null)) is null && CpuWatts.PerPercent(Power(i => i, i => 40 - i)) is null);
Expect("CPU watts: what was learned on battery comes first, a rule of thumb last", CpuWatts.OfApp(new LearnedDrain(3, 0.4, 0.05, 0.1), 0.3, 20)(10, 5) == 4.5 && CpuWatts.OfApp(null, 0.3, 20)(10, 5) == 3 && CpuWatts.OfApp(null, null, 20)(10, 5) == 4);
Expect("cores: busy part of the time since the last reading, and nothing for the first one", CpuCores.Percents([(10, 100), (0, 100)], [(60, 200), (0, 100)]).SequenceEqual([50d, 0d]) && CpuCores.Percents([], [(1, 2)]).Count == 0);
Expect("cores: Windows tells every one", ProcessReader.ReadProcessorTicks().Length == Math.Min(64, Environment.ProcessorCount) && (CpuCores.AreFast.Count == 0 || CpuCores.AreFast.Count == Environment.ProcessorCount));

GraphPoint[] Every(double seconds, int count) => Enumerable.Range(0, count).Select(i => new GraphPoint(minute0.AddSeconds(i * seconds), i % 7)).ToArray();
Expect("graphs: the newest reading waits a little longer than the time between readings", LiveGraphControl.DelayFor(Every(2, 20)) == TimeSpan.FromSeconds(3) && LiveGraphControl.DelayFor([]) == TimeSpan.FromSeconds(1.2) && LiveGraphControl.DelayFor(Every(60, 5)) == TimeSpan.FromSeconds(6));
Expect("graphs: small ones and those on battery need fewer pictures", LiveGraphControl.FramesPerSecond(1, false) == 4 && LiveGraphControl.FramesPerSecond(16.5, false) == 17 && LiveGraphControl.FramesPerSecond(16.5, true) == 15 && LiveGraphControl.FramesPerSecond(99, false) == 30);
IReadOnlyList<GraphPoint> thin = LiveGraphControl.Thin(Every(1, 100), TimeSpan.FromSeconds(10));
Expect("graphs: fewer points keep every peak and the pauses", thin.Count is >= 10 and <= 11 && thin.Skip(1).SkipLast(1).All(point => point.Value == 6)
    && LiveGraphControl.Thin([.. Every(1, 10), new(minute0.AddSeconds(10), null), .. Every(1, 30).Skip(11)], TimeSpan.FromSeconds(100)).Count(point => point.Value is null) == 1);
Expect("graphs: the smallest scale that fits", PowerTray.ViewModels.MainViewModel.ScaleFor([3, null, 26], [25, 50, 100]) == 50 && PowerTray.ViewModels.MainViewModel.ScaleFor([], [25, 50]) == 25 && PowerTray.ViewModels.MainViewModel.ScaleFor([300], [25, 50]) == 50);
System.Windows.Rect screens = new(0, 0, 1920, 1080);
Expect("window: back where it was, and on the screen when that one is gone", PowerTray.TrayIconManager.FitScreen(new(100, 50, 1000, 700), screens) == new System.Windows.Rect(100, 50, 1000, 700) && PowerTray.TrayIconManager.FitScreen(new(3000, -500, 2500, 700), screens) == new System.Windows.Rect(0, 0, 1920, 700));
Expect("a moment belongs to the reading that covers it, the newest one to the last reading, a pause to none", AppUsageHistoryService.FindSlice(slices, minute0.AddSeconds(59)) == slices[0] && AppUsageHistoryService.FindSlice(slices, minute0.AddSeconds(61)) == slices[1]
    && AppUsageHistoryService.FindSlice(slices, minute0.AddSeconds(125)) == slices[1] && AppUsageHistoryService.FindSlice(slices, minute0.AddSeconds(200)) is null && AppUsageHistoryService.FindSlice(slices, minute0.AddSeconds(-30)) is null);
Expect("parts of Windows that hide their name cannot be slowed down", new[] { "audiodg", "csrss", "lsass" }.All(file => ProcessUsageInfo.IsSystemName(KnownProcessNames.ByName[file])));
Expect("cards: hiding the old CPU, GPU and temperature charts still hides all three", System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"ShowCpuGpuUsageTile\":false}") is { ShowGpuLane: false, ShowTemperatureLane: false } && new AppSettings { ShowCpuGpuUsageTile = false, ShowGpuLane = true }.ShowGpuLane);
Expect("saving battery lowers the brightness but never raises it", new[] { 100, 60, 30, 20, 10, 0 }.Select(now => PowerTray.ViewModels.MainViewModel.SavingBrightness(now, 50)).SequenceEqual([50, 30, 20, 20, 10, 0])
    && PowerTray.ViewModels.MainViewModel.SavingBrightness(80, 75) == 60 && PowerTray.ViewModels.MainViewModel.SavingBrightness(80, 100) == 80);

// 70 Wh battery, really using 14 W: 1% every 3 minutes.
(double? Watts, bool IsEstimate)[] RunWatts(double reported, int minutes = 40, int? gapAt = null)
{
    var check = new WattsCheck();
    return Enumerable.Range(0, minutes * 2).Select(i => check.Check(minute0.AddSeconds(i * 30 + (i >= gapAt * 2 ? 600 : 0)), false, 63 - i / 6, -reported, 70)).ToArray();
}

Expect("watts: right ones are left alone", RunWatts(14).All(value => value == (-14, false)) && RunWatts(20).All(value => !value.IsEstimate));
Expect("watts: a frozen number is replaced by what the percentage says", RunWatts(34.012) is { } frozen && frozen[0] == (-34.012, false) && frozen[^1].IsEstimate && Math.Abs(frozen[^1].Watts!.Value + 14) < 0.5 && frozen.TakeWhile(value => !value.IsEstimate).Count() <= 26);
Expect("watts: starts again after sleep, and never on the charger", !RunWatts(34.012, minutes: 24, gapAt: 20)[^1].IsEstimate && new WattsCheck().Check(minute0, true, 60, 38, 70) == (38, false));
var hwinfo = new HwinfoSensorProvider();
Expect("HWiNFO: numbers that stopped changing are not used", !hwinfo.IsFrozen(100, minute0) && !hwinfo.IsFrozen(101, minute0.AddMinutes(10)) && !hwinfo.IsFrozen(101, minute0.AddMinutes(12)) && hwinfo.IsFrozen(101, minute0.AddMinutes(14)) && !hwinfo.IsFrozen(102, minute0.AddMinutes(15)));

var knownWatts = new LearnedDrain(4, 0.5, 0.04, 0.2);
UsageSlice onCharger = Slice(0, 600, false, 30, 10, 0) with { Brightness = 50, GpuPercent = 5 };
UsageSlice asOnBattery = knownWatts.AsOnBattery(onCharger);
Expect("battery cost while plugged in: idle, CPU, screen and GPU added up", asOnBattery.OnBattery && Math.Abs(asOnBattery.DrainWattHours * 6 - (4 + 0.5 * onCharger.CpuPercent + 2 + 1)) < 0.001 && ReferenceEquals(knownWatts.AsOnBattery(busy[0]), busy[0]));
Expect("battery cost while plugged in: the busiest app costs the most", BatteryTimeRules.Costs([asOnBattery], minute0.AddSeconds(600), 40, DrainModel.Empty) is { } costs && costs["A"].Watts > costs["B"].Watts && costs["B"].Watts > 0);

// The app costs 3 W and closes after 5 minutes. Nobody started a test.
AppTestResult? RunClose(double otherCpuAfter = 3, bool reopen = false, double appCpu = 10, bool estimated = false)
{
    var watch = new AppCloseWatch();
    var readings = new List<UsageSlice>();
    AppTestResult? found = null;
    for (int i = 0; i < 120; i++)
    {
        double at = i * 5;
        bool runs = at < 300 || (reopen && at >= 330);
        readings.Add(new(minute0.AddSeconds(at), 5, true, 10, 5, ((runs ? 12 : 9) + (i / 4 % 2 == 0 ? 0.2 : -0.2)) * 5 / 3600, new() { ["A"] = runs ? appCpu * 5 : 0, ["B"] = (runs ? 3 : otherCpuAfter) * 5 }, null, 60, WattsEstimated: estimated));
        found ??= watch.Observe(minute0.AddSeconds(at + 5), runs ? new HashSet<string> { "A", "B" } : new HashSet<string> { "B" }, _ => readings);
    }

    return found;
}

Expect("closing a busy app measures it without a test", RunClose() is { App: "A", ByItself: true } closed && Math.Abs(closed.Watts!.Value - 3) < 0.1 && closed.Text.StartsWith("Without A: "));
Expect("closing an app: no result when it says nothing", RunClose(otherCpuAfter: 6) is null && RunClose(reopen: true) is null && RunClose(appCpu: 1) is null && RunClose(estimated: true) is null);

SensorSample Watts(double secondsAgo, double watts) => new() { Timestamp = weekEnd.AddSeconds(-secondsAgo), BatteryPowerWatts = watts };
SensorSample?[] drainSlots = PowerTray.ViewModels.MainViewModel.BuildDrainSlots([Watts(700, -9), Watts(300.9, -8), Watts(300.1, -30), Watts(299.9, -7), Watts(0, -5)], weekEnd, out DateTimeOffset drainStart);
int spike = Array.FindIndex(drainSlots, sample => sample?.BatteryPowerWatts == -30);
Expect("the watts graph goes by time and keeps spikes", drainSlots.Length == 300 && drainSlots.Count(sample => sample is not null) == 3 && drainSlots[^1]!.BatteryPowerWatts == -5 &&
    Math.Abs((drainStart.AddSeconds(2 * spike) - weekEnd.AddSeconds(-300.1)).TotalSeconds) <= 2);

double[] counted = PowerTray.ViewModels.MainViewModel.SampleSeconds([Watts(600, -9), Watts(100, -9), Watts(98, -9), Watts(97, -9), Watts(96, -9)], 2);
Expect("a reading counts until the next one, a pause does not", counted.SequenceEqual([5, 2, 1, 1, 0]));

var chart = new System.Windows.Rect(0, 0, 200, 60);
var labelSize = new System.Windows.Size(60, 14);
var labels = new List<System.Windows.Rect>();
foreach (double x in new[] { 190, 180, 185, 100, 95, 188 })
{
    if (PowerTray.Controls.ChartLabels.Place(labelSize, new System.Windows.Point(x, 55), chart, labels, 4) is { } label) labels.Add(label);
}

Expect("chart labels stay inside and apart", labels.Count >= 4 && labels.All(label => chart.Contains(label)) && labels.All(label => labels.Count(other => other.IntersectsWith(label)) == 1) &&
    PowerTray.Controls.ChartLabels.Place(labelSize, new System.Windows.Point(5, 5), new System.Windows.Rect(0, 0, 30, 10), [], 4) is null);

SleepLoss? Sleep(int before, bool pluggedBefore, int after, double hours)
{
    var watch = new SleepDrainWatch();
    watch.Observe(minute0, before, pluggedBefore);
    // The first reading after waking up is still the old one.
    return watch.Observe(minute0.AddHours(hours), before, false) ?? watch.Observe(minute0.AddHours(hours).AddSeconds(30), after, false);
}

Expect("battery loss during sleep is reported", Sleep(80, false, 71, 8) is { } lost && lost.Woke - lost.Asleep == TimeSpan.FromHours(8) && lost.Text.StartsWith("The battery lost 9% in 8h 0m of sleep"));
Expect("normal loss, charging, short gaps and slow loss are not", Sleep(77, false, 73, 7.7) is null && Sleep(80, false, 95, 8) is null && Sleep(80, true, 71, 8) is null && Sleep(80, false, 71, 0.5) is null && Sleep(80, false, 71, 48) is null);
Expect("chart scale is a round number above the highest bar", PowerTray.Controls.BatteryDaysChartControl.NiceMaximum(67) == 80 && PowerTray.Controls.BatteryDaysChartControl.NiceMaximum(18.2) == 20 && PowerTray.Controls.BatteryDaysChartControl.NiceMaximum(0) > 0);

string dataFolder = Path.Combine(Path.GetTempPath(), "PowerTrayUsage-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dataFolder);
try
{
    string usagePath = Path.Combine(dataFolder, "app-usage-history.jsonl");
    var usageHistory = new AppUsageHistoryService(dataFolder);
    for (int i = 0; i < 12; i++) usageHistory.Record(Slice(i * 10, 10, i >= 9, 20, 0.01, 0));
    usageHistory.Flush();
    File.AppendAllText(usagePath, "{\"Start\":\"2026-");
    var reopened = new AppUsageHistoryService(dataFolder);
    IReadOnlyList<UsageSlice> saved = reopened.GetSlices(minute0.AddHours(-1));
    Expect("minutes survive a restart and a cut-off line", saved.Count == 3 && saved.Sum(s => s.Seconds) == 120 && saved.Select(s => s.OnBattery).SequenceEqual([false, false, true]));
    Expect("tiny apps are saved as other without losing CPU time", !saved[0].AppCpuSeconds.ContainsKey("B") && Math.Abs(saved.Sum(s => s.AppCpuSeconds.Values.Sum()) - 120 * 20.01) < 0.1);
    reopened.Record(Slice(300, 10, false, 1, 1, 0));
    reopened.Flush();
    Expect("saving after a cut-off line keeps both", new AppUsageHistoryService(dataFolder).GetSlices(minute0.AddHours(-1)).Count == 4);
    Expect("the drain model is saved with the history", new AppUsageHistoryService(dataFolder).DrainModel.Minutes == 1);

    // Three days ago, 90 minutes in one go: six finished quarters of an hour, still there after the minutes are gone.
    string weekFolder = Path.Combine(dataFolder, "week");
    DateTimeOffset hour0 = new DateTimeOffset(DateTimeOffset.Now.UtcTicks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour, TimeSpan.Zero).AddDays(-3);
    var week = new AppUsageHistoryService(weekFolder);
    for (int i = 0; i < 90; i++) week.Record(Slice(0, 60, i < 30, 20, 10, 0) with { Start = hour0.AddMinutes(i), Away = i is >= 40 and < 50 });
    week.Flush();
    for (int i = 0; i < 2; i++)
    {
        IReadOnlyList<UsageSlice> hours = new AppUsageHistoryService(weekFolder).GetSlices(DateTimeOffset.Now.AddDays(-7));
        Expect($"a week is kept per quarter of an hour, power source and time away (start {i + 1})", hours.Count == 8 && hours.Where(h => h.Away).Sum(h => h.Seconds) == 600 && hours.Sum(h => h.Seconds) == 5400 && hours.Count(h => h.OnBattery) == 2 && Math.Abs(hours.Sum(h => h.AppCpuSeconds["A"]) - 5400 * 20) < 1);
        // The second start must not need the minutes any more, nor count them twice.
        if (i == 0) { var next = new AppUsageHistoryService(weekFolder); next.Record(Slice(0, 60, false, 1, 1, 0)); next.Flush(); File.Delete(Path.Combine(weekFolder, "app-usage-history.jsonl")); }
    }

    // Battery history of 0.9.7 and earlier: one file with everything in it.
    string batteryFolder = Path.Combine(dataFolder, "battery"), oldFile = Path.Combine(batteryFolder, "battery-usage-history.json"), samplesFile = Path.Combine(batteryFolder, "battery-usage-samples.jsonl");
    Directory.CreateDirectory(batteryFolder);
    string Sample(int minutesAgo) => $"{{\"timestamp\":\"{DateTimeOffset.Now.AddMinutes(-minutesAgo):O}\",\"batteryPercent\":57,\"isPluggedIn\":true}}";
    File.WriteAllText(oldFile, $"{{\"lastFullChargeCapacityMilliWattHours\":1234,\"samples\":[{Sample(60 * 24 * 9)},{Sample(20)},{Sample(10)}]}}");
    var batteryHistory = new BatteryUsageService(batteryFolder);
    batteryHistory.Record(new BatteryStatus { Percentage = 57 }, null);
    batteryHistory.Flush();
    string firstLines = File.ReadAllText(samplesFile);
    Expect("old battery history moves to the new file", File.ReadLines(samplesFile).Count() == 3 && !File.ReadAllText(oldFile).Contains("batteryPercent") && File.ReadAllText(oldFile).Contains("1234"));
    var batteryAgain = new BatteryUsageService(batteryFolder);
    batteryAgain.Record(new BatteryStatus { Percentage = 57 }, null);
    batteryAgain.Flush();
    // Two days ago: 80 -> 70% on battery with a 1% wobble, a charge nobody saw, then 90 -> 85% asleep.
    string daysFolder = Path.Combine(dataFolder, "days");
    Directory.CreateDirectory(daysFolder);
    DateTime dayStart = DateTime.Today.AddDays(-2).AddHours(10);
    string Reading(double minute, int percent, bool plugged) => $"{{\"timestamp\":\"{new DateTimeOffset(dayStart.AddMinutes(minute)):O}\",\"batteryPercent\":{percent},\"isPluggedIn\":{(plugged ? "true" : "false")},\"batteryWatts\":-99}}";
    File.WriteAllLines(Path.Combine(daysFolder, "battery-usage-samples.jsonl"), [Reading(0, 80, false), Reading(1, 79, false), Reading(2, 80, false), Reading(3, 70, false), Reading(200, 90, false), Reading(500, 85, true), Reading(501, 84, true)]);
    BatteryStatus full = new() { Percentage = 84, IsPluggedIn = true, BatteryHealth = new BatteryHealthInfo { FullChargeCapacityMilliWattHours = 70000 } };
    for (int i = 0; i < 2; i++)
    {
        var dayHistory = new BatteryUsageService(daysFolder);
        dayHistory.Record(full, null);
        IReadOnlyList<BatteryDay> days = dayHistory.GetSnapshot(DateTime.Today).Days;
        Expect($"one total per day, sleep included (start {i + 1})", days.Count == 2 && days[0] is { Percent: 15, Minutes: 3 } && days[1] is { Percent: 0 } && File.ReadLines(Path.Combine(daysFolder, "battery-days.jsonl")).Count() == 1);
    }

    // The clock of the PC was wrong: nothing saved may go, and readings from the future must not stop new ones.
    string linesPath = Path.Combine(dataFolder, "lines.jsonl");
    var numbers = new JsonLinesFile<int>(linesPath);
    numbers.Append(Enumerable.Range(0, 1000).ToArray(), Enumerable.Range(0, 1000).ToArray());
    numbers.Append([1000], [1000]);
    int afterWrongClock = numbers.Load().Count;
    numbers.Append([1001], Enumerable.Range(561, 440).ToArray());
    Expect("history file: only the usual part of it is deleted, never nearly all at once", afterWrongClock == 1001 && numbers.Load().Count == 440);
    string futureFolder = Path.Combine(dataFolder, "future");
    Directory.CreateDirectory(futureFolder);
    File.WriteAllLines(Path.Combine(futureFolder, "battery-usage-samples.jsonl"), [Sample(-60 * 24 * 400), Sample(10)]);
    File.WriteAllLines(Path.Combine(futureFolder, "battery-days.jsonl"), [$"{{\"Date\":\"{DateTime.Today.AddDays(400):yyyy-MM-dd}\",\"WattHours\":1,\"Percent\":2,\"Minutes\":3}}"]);
    var future = new BatteryUsageService(futureFolder);
    future.Record(new BatteryStatus { Percentage = 50 }, null);
    BatteryUsageSnapshot present = future.GetSnapshot(DateTime.Today);
    future.Reload();
    Expect("battery history: readings from the future stop nothing, and reading it again loses nothing", present.Days.All(day => day.Date <= DateOnly.FromDateTime(DateTime.Today)) && present.Buckets.Any(bucket => bucket.HasData && bucket.BatteryPercent == 50)
        && future.GetSnapshot(DateTime.Today).Buckets.Any(bucket => bucket.HasData && bucket.BatteryPercent == 50));

    // Last used 9 days ago, with the day before already added up.
    string breakFolder = Path.Combine(dataFolder, "break");
    Directory.CreateDirectory(breakFolder);
    dayStart = DateTime.Today.AddDays(-9).AddHours(10);
    File.WriteAllLines(Path.Combine(breakFolder, "battery-usage-samples.jsonl"), [Reading(0, 80, false), Reading(1, 75, false)]);
    File.WriteAllLines(Path.Combine(breakFolder, "battery-days.jsonl"), [$"{{\"Date\":\"{DateTime.Today.AddDays(-10):yyyy-MM-dd}\",\"WattHours\":1,\"Percent\":2,\"Minutes\":3}}"]);
    Expect("the last day before a long break gets its total", new BatteryUsageService(breakFolder).GetSnapshot(DateTime.Today).Days is [_, { Percent: 5 } lastDay, _] && lastDay.Date == DateOnly.FromDateTime(dayStart));

    DateTime changeDay = Enumerable.Range(0, 365).Select(day => DateTime.Today.AddDays(-day)).FirstOrDefault(day => new DateTimeOffset(day).Offset != new DateTimeOffset(day.AddDays(1)).Offset, DateTime.Today);
    IReadOnlyList<BatteryUsageBucket> changeBuckets = new BatteryUsageService(breakFolder).GetSnapshot(changeDay).Buckets;
    Expect($"the day the clock changes has all its hours ({changeBuckets.Count} quarters)", changeBuckets[^1].End == new DateTimeOffset(changeDay.AddDays(1)) && changeBuckets.Count == (new DateTimeOffset(changeDay.AddDays(1)) - new DateTimeOffset(changeDay)).TotalMinutes / 15);

    // Two programs with the same file name.
    string[] twins = new[] { "PING.EXE", "waitfor.exe" }.Select((source, i) =>
    {
        string copy = Path.Combine(dataFolder, $"twin{i}", "twin.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, source), copy);
        return copy;
    }).ToArray();
    var twinStats = new ProcessStatsService(Path.Combine(dataFolder, "twins"));
    var twinNames = new List<string?>();
    foreach ((string file, string arguments) in new[] { (twins[0], "-n 20 127.0.0.1"), (twins[1], "PowerTrayCheck /T 20") })
    {
        using var twin = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
        twinNames.Add(twinStats.ReadName(twin.Id));
        twin.Kill();
        twin.WaitForExit();
    }

    Expect($"two programs with one file name are two apps ({string.Join(", ", twinNames)})", twinNames.Distinct().Count() == 2 && !twinNames.Contains("twin") && twinStats.FindName("twin") is not null && twinStats.FindFileNames(twinNames[0]!) == "twin.exe");

    Expect("saving again adds to the battery history, never repeats it", File.ReadAllText(samplesFile).StartsWith(firstLines) && File.ReadLines(samplesFile).Distinct().Count() == File.ReadLines(samplesFile).Count() && File.ReadLines(samplesFile).Count() is 3 or 4);
}
finally
{
    Directory.Delete(dataFolder, recursive: true);
}

using (var slowed = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { RedirectStandardOutput = true, CreateNoWindow = true })!)
using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { RedirectStandardOutput = true, CreateNoWindow = true })!)
{
    try
    {
        var target = (slowed.Id, slowed.StartTime.ToFileTimeUtc());
        var before = slowed.PriorityClass; // Not always Normal: it can come from the parent process.
        var efficiency = new EfficiencyModeService();
        efficiency.SlowDown("Ping", [target]);
        slowed.Refresh();
        using var ended = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { RedirectStandardOutput = true, CreateNoWindow = true })!;
        ended.Kill();
        ended.WaitForExit(); // Windows still lists it while this handle is open, but its name cannot be read any more.
        var pingStats = new ProcessStatsService(checksRoot);
        pingStats.Sample(new BatteryStatus { IsPluggedIn = true }, null);
        Expect("a Windows tool has its own name, not the one all of Windows shares", pingStats.FindProcesses("TCP/IP Ping Command").Contains(target) && ProcessUsageInfo.IsSystemName(ProcessUsageInfo.WindowsProductName));
        Expect("Efficiency mode lowers an app's priority", efficiency.IsOn("ping") && slowed.PriorityClass == System.Diagnostics.ProcessPriorityClass.Idle);
        // What a process started by a slowed one looks like: already at the lowest priority.
        child.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle;
        efficiency.SlowDown("Ping", [target, (child.Id, child.StartTime.ToFileTimeUtc())]);
        efficiency.Restore("Ping");
        slowed.Refresh();
        child.Refresh();
        Expect("turning it off restores the priority", !efficiency.IsOn("Ping") && slowed.PriorityClass == before);
        Expect("processes started later get the app's old priority too", child.PriorityClass == before);
        child.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle;
        efficiency.SlowDown("Ping", [target, (child.Id, child.StartTime.ToFileTimeUtc())]);
        efficiency.Restore("Ping");
        child.Refresh();
        Expect("a process the app itself runs at low priority stays there", child.PriorityClass == System.Diagnostics.ProcessPriorityClass.Idle);
        efficiency.SlowDown("Ping", [(slowed.Id, 1)]);
        Expect("a reused process number is left alone", !efficiency.IsOn("Ping") && !EfficiencyModeService.CanChange([(slowed.Id, 1)]) && EfficiencyModeService.CanChange([target]));
        efficiency.SlowDown("Ping", [target]);
        efficiency.SlowDown("Ping", []);
        Expect("a closed app is forgotten", efficiency.Apps.Count == 0);
    }
    finally
    {
        slowed.Kill();
        child.Kill();
    }
}

Expect("Windows says which programs play sound", AudioSessions.GetActiveProcessIds() is not null || Environment.GetEnvironmentVariable("CI") is not null); // Build servers have no sound device.
LogService.Info("last line of the checks");
Expect("the checks write to their own log", LogService.LogPath != realLog && File.ReadAllText(LogService.LogPath).Contains("last line of the checks"));
Directory.Delete(checksRoot, recursive: true);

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

[System.Runtime.InteropServices.DllImport("advapi32.dll")]
static extern int EventRegister(in Guid provider, nint callback, nint context, out ulong handle);

[System.Runtime.InteropServices.DllImport("advapi32.dll")]
static extern int EventWrite(ulong provider, byte[] descriptor, int count, byte[] data);

[System.Runtime.InteropServices.DllImport("kernel32.dll")]
static extern IntPtr LocalFree(IntPtr memory);

// The same: what the report of Windows really looks like.
void CheckEnergyReport()
{
    if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
    {
        Console.WriteLine("SKIP battery check-up: only administrators may run it");
        return;
    }

    CommandResult result = EnergyCheck.Run(seconds: 5);
    IReadOnlyList<EnergyFinding> found = result.Success ? EnergyCheck.Read(result.StandardOutput) : [];
    foreach (EnergyFinding finding in found.DistinctBy(finding => finding.Name))
    {
        Console.WriteLine($"     check-up: {finding.Name}: {string.Join(", ", finding.Details.Select(detail => detail.Key))}");
    }

    // A PC in a data center always has a setting or a program that Windows does not like.
    Expect($"check-up: Windows examines this PC ({found.Count} findings, {result.Message.Split('\n')[0].Trim()})", result.Success && found.Count > 0 && found.All(finding => finding.Description.Length > 0) && found.Any(finding => finding.Details.Count > 0));
}

// Needs an administrator, so it runs for real on the build server.
async Task CheckProgramStartsAsync()
{
    if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
    {
        Console.WriteLine("SKIP short-lived programs of Windows: only administrators may listen");
        return;
    }

    using ProgramStarts starts = ProgramStarts.Listen();
    await Task.Delay(500);
    for (int i = 0; i < 3; i++)
    {
        using var tool = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("whoami") { RedirectStandardOutput = true, CreateNoWindow = true })!;
        await tool.WaitForExitAsync();
    }

    ProgramStart? seen = null;
    for (int i = 0; i < 50 && seen is not { Count: 3 }; i++)
    {
        await Task.Delay(100);
        seen = starts.Summarize().FirstOrDefault(program => program.Name.Equals("whoami.exe", StringComparison.OrdinalIgnoreCase) && program.StarterId == Environment.ProcessId);
    }

    Expect($"short-lived programs: Windows tells of each ({seen?.Count} starts, {seen?.CpuSeconds:N3} s CPU, {seen?.Seconds:N3} s each)", seen is { Count: 3, CpuSeconds: > 0 and < 3, Seconds: > 0 and < 5 });
}

// Closes a window of its own and starts it again.
async Task CheckRestartAsync()
{
    string marker = $"restart-{Guid.NewGuid():N}";
    var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"\"{System.Reflection.Assembly.GetExecutingAssembly().Location}\" --window {marker}") { CreateNoWindow = true };
    using System.Diagnostics.Process app = System.Diagnostics.Process.Start(start)!;
    (int, long)[] processes = [(app.Id, app.StartTime.ToFileTime())];
    try
    {
        for (int i = 0; i < 100 && !AppWindows.ReadProcessIds().Contains(app.Id); i++)
        {
            await Task.Delay(100);
        }

        StartCommand? command = AppRestart.FindStarts([(app.Id, Environment.ProcessId)], AppWindows.ReadProcessIds(), ProcessReader.ReadStartCommand).SingleOrDefault();
        Expect("restart: knows how the app was started", command is { AppId: "" } && command.Arguments.EndsWith($"--window {marker}") && command.Path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
        Expect("restart: the app closes when it is asked to", await AppRestart.CloseAsync(processes) && app.HasExited);
        // As PowerTray does it, this one would open a console on the screen of whoever runs the checks.
        using System.Diagnostics.Process again = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(command!.Path, command.Arguments) { CreateNoWindow = true })!;
        for (int i = 0; i < 100 && !AppWindows.ReadProcessIds().Contains(again.Id); i++)
        {
            await Task.Delay(100);
        }

        Expect("restart: it is there again", AppWindows.ReadProcessIds().Contains(again.Id));
        again.Kill();
    }
    finally
    {
        if (!app.HasExited)
        {
            app.Kill();
        }
    }
}

// Needs an administrator, so it runs for real on the build server.
void CheckDrivers()
{
    if (!new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
    {
        Console.WriteLine("SKIP drivers behind the interrupts: only administrators may listen");
        return;
    }

    IReadOnlyList<DriverUse> drivers = DriverMeter.Listen();
    Expect($"drivers: Windows names them ({string.Join(", ", drivers.Take(3).Select(driver => $"{Path.GetFileName(driver.File)} {driver.Percent:N2}%"))})",
        drivers.Any(driver => File.Exists(driver.File)) && drivers.Sum(driver => driver.Percent) is > 0 and < 100);
}

// Windows lets only administrators listen to its network events, so elsewhere the same kind of events comes from here.
async Task CheckNetworkMeterAsync()
{
    bool isAdministrator = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    const int sent = 1_000_000;
    Guid ownEvents = Guid.NewGuid();
    Expect("own events can be sent", EventRegister(ownEvents, 0, 0, out ulong provider) == 0);
    NetworkMeter meter;
    try
    {
        meter = new NetworkMeter(isAdministrator ? NetworkMeter.WindowsKernelNetwork : ownEvents);
    }
    catch (System.ComponentModel.Win32Exception ex) when (!isAdministrator && ex.NativeErrorCode == 5)
    {
        Console.WriteLine("SKIP network use per process: this user may not listen to events at all");
        return;
    }

    using (meter)
    {
        await Task.Delay(500);
        if (isAdministrator)
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync((System.Net.IPEndPoint)listener.LocalEndpoint);
            using System.Net.Sockets.TcpClient server = await listener.AcceptTcpClientAsync();
            Task sending = client.GetStream().WriteAsync(new byte[sent]).AsTask();
            await server.GetStream().ReadExactlyAsync(new byte[sent]);
            await sending;
            listener.Stop();
        }
        else
        {
            Send(10, 0x10, sent - 1);
            Send(59, 0x20, 1);
            Send(12, 0x10, 50); // A new connection is no traffic.
        }

        for (int i = 0; i < 50 && meter.Bytes.GetValueOrDefault(Environment.ProcessId) < sent; i++)
        {
            await Task.Delay(100);
        }

        long counted = meter.Bytes.GetValueOrDefault(Environment.ProcessId);
        Expect($"network use: counted per process ({(isAdministrator ? "events of Windows" : "own events")}, {counted:N0} bytes)", isAdministrator ? counted >= sent : counted == sent);
    }

    void Send(ushort id, ulong keyword, int size)
    {
        // EVENT_DESCRIPTOR: number, level and keyword. EVENT_DATA_DESCRIPTOR: where the data is and its size.
        byte[] descriptor = [.. BitConverter.GetBytes(id), 0, 0, 4, 0, 0, 0, .. BitConverter.GetBytes(keyword)];
        var values = System.Runtime.InteropServices.GCHandle.Alloc(new[] { Environment.ProcessId, size }, System.Runtime.InteropServices.GCHandleType.Pinned);
        Expect($"own event {id}", EventWrite(provider, descriptor, 1, [.. BitConverter.GetBytes(values.AddrOfPinnedObject().ToInt64()), .. BitConverter.GetBytes(8L)]) == 0);
        values.Free();
    }
}

void CheckOtherStart()
{
    var monday = new DateTimeOffset(new DateTime(2026, 12, 14));
    Expect("compare: the other line starts with the day or week of the other time", MainViewModel.OtherStart(monday, 1, monday.AddDays(-1).AddHours(8)) == monday.AddDays(-1) && MainViewModel.OtherStart(monday, 1, monday.AddDays(-1)) == monday.AddDays(-1)
        && MainViewModel.OtherStart(monday, 7, monday.AddDays(-3)) == monday.AddDays(-7) && MainViewModel.OtherStart(monday, 1, monday.AddDays(2).AddHours(1)) == monday.AddDays(2) && MainViewModel.OtherStart(monday, 1, monday.AddHours(5)) is null);
}

void CheckProblems()
{
    Expect("problems: an app that crashed, with the module", PcProblems.Parse("Application Error", 1000, ["tool.exe", "1.0", "0", "ntdll.dll"]) is { Kind: "App crashed", Name: "tool", Detail: "in ntdll.dll" });
    Expect("problems: a service, and nothing for unknown events", PcProblems.Parse("Service Control Manager", 7031, ["Some service", "3"]) is { Kind: "Service crashed", Name: "Some service" } && PcProblems.Parse("Other", 1, ["x"]) is null && PcProblems.Parse("Application Error", 1000, []) is null);
    Expect("problems: lost power is not a blue screen", PcProblems.Parse("Microsoft-Windows-Kernel-Power", 41, ["0", "0"])?.Kind == "Sudden power off" && PcProblems.Parse("Microsoft-Windows-Kernel-Power", 41, ["159"]) is { Kind: "Blue screen", Detail: "0x0000009f" }
        && PcProblems.Parse("Microsoft-Windows-WER-SystemErrorReporting", 1001, ["0x0000009f (0x1, 0x2)", "C:\\x.dmp"]) is { Kind: "Blue screen", Detail: "0x0000009f" });
    DateTimeOffset now = DateTimeOffset.Now;
    PcProblem At(double minutes, string kind = "Blue screen", string name = "Windows") => new(now.AddMinutes(minutes), kind, name, "");
    Expect("problems: one blue screen, told by two sources", PcProblems.WithoutDoubles([At(0), At(1), At(60), At(0.5, "App crashed", "a")]).Count() == 3);
    var hour = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    Expect("problems: the same one is one mark per hour", PcProblems.ForGraphs(Enumerable.Range(0, 120).Select(i => new PcProblem(hour.AddMinutes(i), "Service crashed", "s", ""))).Count == 2);
}

void CheckFolders()
{
    const long MB = 1L << 20, GB = 1L << 30;
    var before = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [@"C:\"] = 50 * GB, [@"C:\Users"] = 20 * GB, [@"C:\Users\me"] = 20 * GB, [@"C:\Users\me\Old"] = 3 * GB };
    var now = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [@"C:\"] = 60 * GB, [@"C:\Users"] = 30 * GB, [@"C:\Users\me"] = 30 * GB, [@"C:\Users\me\Downloads"] = 13 * GB, [@"C:\Users\me\Small"] = 60 * MB };
    IReadOnlyList<FolderGrowth> lines = FolderSizes.Describe(now, before);
    Expect("folders: what grew comes first, and every byte is in one line", lines[0] is { Path: @"C:\Users\me\Downloads", Grew: 13 * GB } && lines.Sum(line => line.Size) == 60 * GB && lines.Sum(line => line.Grew) == 10 * GB);
    Expect("folders: a deleted one is told too", lines.Any(line => line is { Path: @"C:\Users\me\Old", Size: 0, Grew: -3 * GB }) && lines.All(line => line.Path != @"C:\Users"));
    Expect("folders: nothing grew without an earlier measurement", FolderSizes.Describe(now, null).All(line => line.Grew is null));
    DateTimeOffset day = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    FolderSnapshot On(double days) => new(day.AddDays(days), []);
    List<FolderSnapshot> thin = FolderSizes.Thin([On(0), On(0.1), On(7), On(7.2), On(14), On(80), On(80.1)]);
    Expect("folders: one measurement per week is kept", thin.Select(item => Math.Round((item.At - day).TotalDays, 1)).SequenceEqual([80d, 80.1]) && FolderSizes.Thin([On(0), On(0.1)]).Count == 2 && FolderSizes.Thin([On(0), On(0.1), On(7), On(7.2)]).Select(item => Math.Round((item.At - day).TotalDays, 1)).SequenceEqual([0d, 7, 7.2]));
    Expect("folders: compared with about a month ago", FolderSizes.FindBefore([On(0), On(20), On(40)])?.At == On(20).At && FolderSizes.FindBefore([On(0), On(50)])?.At == On(0).At && FolderSizes.FindBefore([On(0)]) is null);
    string root = Directory.CreateTempSubdirectory("powertray-folders").FullName;
    try
    {
        string deep = Directory.CreateDirectory(Path.Combine(root, "a", "b")).FullName;
        using (FileStream file = File.Create(Path.Combine(deep, "large.bin")))
        {
            file.SetLength(80 * MB);
        }

        File.WriteAllText(Path.Combine(root, "small.txt"), "x");
        var sizes = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
        FolderSizes.Measure(root, sizes, threads: 4);
        Expect("folders: measured with everything inside", sizes.Count == 3 && sizes[root] == 80 * MB + 1 && sizes[deep] == 80 * MB);
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }

    (string, long, long)[] drives = [(@"C:\", 15 * GB, 1000 * GB), (@"D:\", 15 * GB, 100 * GB), (@"E:\", 22 * GB, 1000 * GB)];
    Expect("drives: almost full, and told only once", SystemAlertRules.FindFullDrives(drives, []) is [@"C:\"] && SystemAlertRules.FindFullDrives(drives, [@"E:\"]) is [@"C:\", @"E:\"]);
}

void CheckInternet()
{
    var good = new InternetReading("Wi-Fi", true, 3, 18, 0, -55, 800);
    Expect("internet: says where the slow part is", good.Judge().StartsWith("Fine") && (good with { Signal = -80 }).Judge().StartsWith("Weak Wi-Fi") && (good with { RouterMs = 90 }).Judge().Contains("router") && (good with { InternetMs = 300 }).Judge().StartsWith("Slow behind")
        && (good with { InternetMs = null }).Judge().Contains("provider") && (good with { InternetMs = null, RouterMs = null }).Judge().StartsWith("No answer") && (good with { RouterMs = null }).Judge().StartsWith("Fine") && (good with { Adapter = "" }).Judge() == "Not connected");
    Expect("internet: signal in percent", good.SignalPercent == 90 && (good with { Signal = -30 }).SignalPercent == 100 && (good with { Signal = null }).SignalPercent is null);
}

void CheckAppPermissions()
{
    string key = $@"Software\PowerTrayTest{Environment.ProcessId}"; // Not the real choices of this user.
    Microsoft.Win32.RegistryKey user = Microsoft.Win32.Registry.CurrentUser;
    try
    {
        const string File = @"C:\Apps\tool.exe";
        using (Microsoft.Win32.RegistryKey choices = user.CreateSubKey(key))
        {
            choices.SetValue(File, "SwapEffectUpgradeEnable=1;GpuPreference=2;");
        }

        int before = GraphicsChoice.Read(user, key, File);
        GraphicsChoice.Set(user, key, File, GraphicsChoice.PowerSaving);
        using (Microsoft.Win32.RegistryKey choices = user.OpenSubKey(key)!)
        {
            Expect("graphics chip: changed, and other choices for the app stay", before == GraphicsChoice.Fast && (string?)choices.GetValue(File) == "SwapEffectUpgradeEnable=1;GpuPreference=1;" && GraphicsChoice.Read(user, key, File) == GraphicsChoice.PowerSaving);
        }

        GraphicsChoice.Set(user, key, @"C:\Apps\other.exe", GraphicsChoice.Fast);
        GraphicsChoice.Set(user, key, @"C:\Apps\other.exe", GraphicsChoice.Automatic);
        using (Microsoft.Win32.RegistryKey choices = user.OpenSubKey(key)!)
        {
            Expect("graphics chip: Windows decides leaves nothing behind", choices.GetValueNames().Length == 1 && GraphicsChoice.Read(user, key, "not there") == GraphicsChoice.Automatic);
        }

        BackgroundApps.Switch(user, key, "App_1", isAllowed: false);
        bool isOff = !BackgroundApps.IsAllowed(user, key, "App_1");
        BackgroundApps.Switch(user, key, "App_1", isAllowed: true);
        Expect("background: off and on again, allowed without a choice", isOff && BackgroundApps.IsAllowed(user, key, "App_1") && BackgroundApps.IsAllowed(user, key, "App_2"));
    }
    finally
    {
        user.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
    }

    Expect("background: what starts the app", BackgroundApps.Describe("""<Extension Category="windows.backgroundTasks" EntryPoint="A.B"><BackgroundTasks><Task Type="timer"/><Task Type="systemEvent" /></BackgroundTasks></Extension><uap:Extension Category="windows.protocol"><x Type="other"/></uap:Extension>""") == "a timer, events of Windows"
        && BackgroundApps.Describe("""<Extension Category="windows.protocol"/>""") == "");
}

void CheckBrowserSites()
{
    DateTimeOffset now = DateTimeOffset.Now;
    using var sites = new BrowserSites();
    sites.Add([100, 7], [new(5, "news.example", "news.example"), new(6, "ads.example", "news.example"), new(8, "a.example", "a.example"), new(8, "b.example", "b.example"), new(8, "c.example", "c.example"), new(8, "ads.example", "a.example"), new(9, "", "x.example"), new(-1, "x.example", "x.example"), new(10, new string('x', 200), "x.example"), null!], now);
    Expect("browser sites: found by browser and page, parts of a page say where they are", sites.Find(7, 5, now) == "news.example" && sites.Find(100, 5, now) == "news.example" && sites.Find(8, 5, now) == "" && sites.Find(7, 6, now) == "ads.example in news.example" && sites.Find(7, 8, now) == "a.example, b.example and 1 more");
    Expect("browser sites: broken entries are left out", new[] { 0, 9, 10, -1 }.All(page => sites.Find(7, page, now) == ""));
    sites.Add([7], [new(5, "other.example", "other.example")], now.AddMinutes(4));
    Expect("browser sites: the newest counts, old ones are forgotten", sites.Find(7, 5, now.AddMinutes(4)) == "other.example" && sites.Find(7, 8, now.AddMinutes(4)) == "");
    sites.Count("Browser", "a.example", 30);
    sites.Count("Browser", "b.example", 60);
    sites.Count("browser", "a.example", 10);
    sites.Count("Another", "c.example", 500);
    IReadOnlyList<(string Site, double Share)> largest = sites.Largest("Browser", 6);
    Expect("browser sites: largest first, only of this browser", largest[0].Site == "b.example" && Math.Abs(largest.Sum(site => site.Share) - 1) < 0.2 && largest.All(site => site.Site != "c.example"));
    Expect("browser sites: page number from the command line", BrowserParts.ParsePage("chrome.exe --type=renderer --renderer-client-id=42 --x") == 42 && BrowserParts.ParsePage("chrome.exe") == 0);
    using (var self = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c pause") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
    {
        Expect("browser sites: who started a process", ProcessReader.ReadParentId(self.Id) == Environment.ProcessId);
        self.Kill();
    }
}

void CheckHotKeys()
{
    Expect("keys: as text and back", HotKey.ToText(System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.D7) == "Ctrl+Alt+7"
        && HotKey.TryParse("Ctrl+Alt+7", out uint modifiers, out uint key) && modifiers == 3 && key == 0x37 && HotKey.TryParse("Win+Shift+F9", out modifiers, out key) && modifiers == 12 && key == 0x78);
    Expect("keys: a letter alone or only Shift is no shortcut", HotKey.ToText(System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.A) is null && !HotKey.TryParse("A", out _, out _) && !HotKey.TryParse("Shift+A", out _, out _)
        && HotKey.ToText(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.LeftCtrl) is null && !HotKey.TryParse("", out _, out _) && !HotKey.TryParse("Ctrl+Nothing", out _, out _) && !HotKey.TryParse("Ctrl+999", out _, out _));
}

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
