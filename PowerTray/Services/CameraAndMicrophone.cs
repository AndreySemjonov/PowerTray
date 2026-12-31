using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerTray.Services;

// Ended is null while the app still uses it.
public sealed record DeviceUse(string App, DateTime Started, DateTime? Ended);

// Which app uses the camera or the microphone, and which one did last. Windows writes it down for its own privacy settings.
public static class CameraAndMicrophone
{
    public const string Camera = "webcam", Microphone = "microphone";
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    // Below it the programs that are no packages.
    private const string NonPackaged = "NonPackaged";

    // Empty when nothing used it so far.
    public static string Describe(string device, Func<string, string?> nameOf)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(Store + device);
        return key is null ? string.Empty : Describe(Read(key, nameOf), DateTime.Now);
    }

    public static string Describe(IReadOnlyList<DeviceUse> uses, DateTime now)
    {
        string[] using_ = uses.Where(use => use.Ended is null).Select(use => use.App).Distinct().ToArray();
        return using_.Length > 0 ? $"In use now by {string.Join(", ", using_)}"
            : uses.MaxBy(use => use.Ended) is { Ended: { } ended } last ? $"Not in use. Last by {last.App}, {(ended.Date == now.Date ? $"today {ended:HH:mm}" : ended.Year == now.Year ? $"{ended:d MMM HH:mm}" : $"{ended:d}")}"
            : string.Empty;
    }

    public static IReadOnlyList<DeviceUse> Read(RegistryKey device, Func<string, string?> nameOf)
    {
        using RegistryKey? programs = device.OpenSubKey(NonPackaged);
        return [.. ReadAll(device, NameOfPackage), .. programs is null ? [] : ReadAll(programs, NameOfProgram)];

        // "Microsoft.WindowsCamera_8wekyb3d8bbwe"
        string NameOfPackage(string package)
        {
            string name = package.Split('_')[0];
            return KnownProcessNames.ByName.GetValueOrDefault(name) ?? Regex.Replace(name[(name.LastIndexOf('.') + 1)..], "(?<=[a-z])(?=[A-Z])", " ");
        }

        // A path with # instead of \.
        string NameOfProgram(string path)
        {
            string file = Path.GetFileNameWithoutExtension(path[(path.LastIndexOf('#') + 1)..]);
            return nameOf(file) ?? KnownProcessNames.ByName.GetValueOrDefault(file, file);
        }
    }

    private static IEnumerable<DeviceUse> ReadAll(RegistryKey parent, Func<string, string> nameOf)
    {
        foreach (string name in parent.GetSubKeyNames().Where(name => name != NonPackaged))
        {
            using RegistryKey? app = parent.OpenSubKey(name);
            if (app?.GetValue("LastUsedTimeStart") is long and > 0 and var started)
            {
                yield return new DeviceUse(nameOf(name), DateTime.FromFileTime(started), app.GetValue("LastUsedTimeStop") is long and > 0 and var ended ? DateTime.FromFileTime(ended) : null);
            }
        }
    }
}
