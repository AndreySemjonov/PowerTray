namespace PowerTray.Services;

// Display names for processes and Store packages, shared by the live process list and the Windows battery report.
public static class KnownProcessNames
{
    public static readonly IReadOnlyDictionary<string, string> ByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["audiodg"] = "Windows Audio",
        ["Code"] = "Visual Studio Code",
        ["Codex"] = "Codex",
        ["conhost"] = "Console Window Host",
        ["csrss"] = "Windows Client Server Runtime",
        ["devenv"] = "Visual Studio",
        ["dotnet"] = ".NET",
        ["dwm"] = "Desktop Window Manager",
        // Reports usage data to Intel. Its files carry no name at all, only Intel's signature.
        ["esrv"] = "Intel Energy Server",
        ["esrv_svc"] = "Intel Energy Server",
        ["EXCEL"] = "Microsoft Excel",
        ["explorer"] = "File Explorer",
        ["HWiNFO64"] = "HWiNFO",
        ["Idle"] = "System Idle",
        ["lsass"] = "Windows Sign-in Security",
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
