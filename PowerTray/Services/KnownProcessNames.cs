namespace PowerTray.Services;

// Display names for processes and Store packages, shared by the live process list and the Windows battery report.
public static class KnownProcessNames
{
    public static readonly IReadOnlyDictionary<string, string> ByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Code"] = "Visual Studio Code",
        ["Codex"] = "Codex",
        ["conhost"] = "Console Window Host",
        ["devenv"] = "Visual Studio",
        ["dotnet"] = ".NET",
        ["dwm"] = "Desktop Window Manager",
        ["EXCEL"] = "Microsoft Excel",
        ["explorer"] = "File Explorer",
        ["HWiNFO64"] = "HWiNFO",
        ["Idle"] = "System Idle",
        ["Microsoft.ScreenSketch"] = "Snipping Tool",
        ["msedge"] = "Microsoft Edge",
        ["msedgewebview2"] = "Edge WebView2",
        ["MsMpEng"] = "Microsoft Defender",
        ["MSTeams"] = "Microsoft Teams",
        ["OneDrive"] = "Microsoft OneDrive",
        ["OpenAI.Codex"] = "Codex",
        ["powershell"] = "PowerShell",
        ["pwsh"] = "PowerShell",
        ["SearchHost"] = "Windows Search",
        ["SecurityHealthService"] = "Windows Security",
        ["ShellHost"] = "Windows Shell",
        ["StartMenuExperienceHost"] = "Start Menu",
        ["svchost"] = "Windows Service Host",
        ["System"] = "System",
        ["Taskmgr"] = "Task Manager",
        ["TextInputHost"] = "Text Input",
        ["windows.immersivecontrolpanel"] = "Settings",
        ["WmiPrvSE"] = "WMI Provider Host"
    };
}
