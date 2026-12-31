using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerTray.Services;

public sealed record BackgroundApp(string Name, string Family, string StartedBy, bool IsAllowed);

// Store apps that may work while their window is closed, and whether the user lets them. The same as "Background app permissions" in the Windows settings.
public static class BackgroundApps
{
    private const string PermissionsKey = @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications";
    private static readonly string[] Off = ["Disabled", "DisabledByUser"];
    // What starts them does not change while the app has the same version.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> StartedBy = new();

    public static IReadOnlyList<BackgroundApp> ReadAll()
    {
        using RegistryKey? packages = Registry.CurrentUser.OpenSubKey(StartupApps.PackagesKey + @"Repository\Packages");
        var apps = new Dictionary<string, BackgroundApp>(StringComparer.OrdinalIgnoreCase);
        foreach (string package in packages?.GetSubKeyNames() ?? [])
        {
            string[] parts = package.Split('_'); // name_version_processor_language_publisher
            using RegistryKey? details = packages!.OpenSubKey(package);
            if (parts.Length != 5 || details?.GetValue("PackageRootFolder") is not string folder || StartedBy.GetOrAdd(package, _ => ReadStarters(Path.Combine(folder, "AppxManifest.xml"))) is not { Length: > 0 } starters)
            {
                continue;
            }

            string family = $"{parts[0]}_{parts[4]}";
            apps[family] = new BackgroundApp(StartupApps.ReadText(details.GetValue("DisplayName") as string) ?? parts[0], family, starters, IsAllowed(Registry.CurrentUser, PermissionsKey, family));
        }

        return [.. apps.Values];
    }

    private static string ReadStarters(string manifest)
    {
        try
        {
            return File.Exists(manifest) ? Describe(File.ReadAllText(manifest)) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    // From the description every Store app brings along. Empty: it has nothing that runs in the background.
    public static string Describe(string manifest) => string.Join(", ", Regex.Matches(manifest, """Category="windows\.backgroundTasks".*?</(?:\w+:)?Extension>""", RegexOptions.Singleline)
        .SelectMany(extension => Regex.Matches(extension.Value, @"Task\s+Type=""(\w+)""")).Select(type => type.Groups[1].Value switch
        {
            "timer" => "a timer",
            "systemEvent" => "events of Windows",
            "pushNotification" => "messages from the internet",
            "audio" => "sound",
            "general" => "other reasons",
            "bluetooth" or "deviceConnectionChange" or "deviceUse" or "deviceServicing" => "devices",
            "location" => "the location",
            var other => other
        }).Distinct().DefaultIfEmpty(manifest.Contains("\"windows.backgroundTasks\"") ? "other reasons" : string.Empty));

    public static void Switch(string family, bool isAllowed) => Switch(Registry.CurrentUser, PermissionsKey, family, isAllowed);

    public static bool IsAllowed(RegistryKey root, string key, string family)
    {
        using RegistryKey? app = root.OpenSubKey($@"{key}\{family}");
        return Off.All(name => app?.GetValue(name) is not 1);
    }

    public static void Switch(RegistryKey root, string key, string family, bool isAllowed)
    {
        using RegistryKey app = root.CreateSubKey($@"{key}\{family}");
        foreach (string name in Off)
        {
            if (isAllowed)
            {
                app.DeleteValue(name, throwOnMissingValue: false);
            }
            else
            {
                app.SetValue(name, 1, RegistryValueKind.DWord);
            }
        }
    }
}
