using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerTray.Services;

// ApprovedKey and ValueName: where Windows keeps whether it is on. Empty for apps from the Store, which Windows switches by itself.
public sealed record StartupApp(string Name, string Path, string Source, bool IsForEveryone, bool IsOn, string ApprovedKey, string ValueName)
{
    public bool IsTask => Source == ScheduledTasks.Source;
    // What is for everyone needs an administrator.
    public bool CanSwitch => !IsForEveryone && (IsTask || ApprovedKey.Length > 0);
}

// The apps that start when you sign in, as in Task Manager, and the scheduled tasks that do the same.
public static class StartupApps
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    internal const string PackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";
    // Windows opens the app for its name, which is slow.
    private static readonly ConcurrentDictionary<string, string?> Texts = new();

    public static IReadOnlyList<StartupApp> ReadAll() =>
    [
        .. Read(Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), isForEveryone: false),
        .. Read(Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), isForEveryone: true),
        .. ReadStoreApps(),
        .. ScheduledTasks.ReadAll()
    ];

    public static IEnumerable<StartupApp> Read(RegistryKey root, string folder, bool isForEveryone)
    {
        foreach ((string runKey, string approved) in new[] { (RunKey, "Run"), (Run32Key, "Run32") })
        {
            using RegistryKey? run = root.OpenSubKey(runKey);
            using RegistryKey? states = root.OpenSubKey(ApprovedKey + approved);
            foreach (string name in run?.GetValueNames() ?? [])
            {
                if (name.Length > 0 && run!.GetValue(name) is string command)
                {
                    yield return new StartupApp(name, ProgramOf(command), "Registry", isForEveryone, !IsOff(states?.GetValue(name)), ApprovedKey + approved, name);
                }
            }
        }

        using RegistryKey? folderStates = root.OpenSubKey(ApprovedKey + "StartupFolder");
        foreach (string path in Directory.Exists(folder) ? Directory.GetFiles(folder) : [])
        {
            string file = Path.GetFileName(path);
            if (!file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                yield return new StartupApp(Path.GetFileNameWithoutExtension(file), path, "Startup folder", isForEveryone, !IsOff(folderStates?.GetValue(file)), ApprovedKey + "StartupFolder", file);
            }
        }
    }

    // Takes effect at the next sign-in; what runs now keeps running.
    public static void Switch(RegistryKey root, StartupApp app, bool isOn)
    {
        if (app.IsTask)
        {
            ScheduledTasks.Switch(app.ValueName, isOn);
            return;
        }

        using RegistryKey key = root.CreateSubKey(app.ApprovedKey, writable: true);
        // As Task Manager writes it: the state, and since when it is off.
        byte[] state = [isOn ? (byte)2 : (byte)3, 0, 0, 0, .. BitConverter.GetBytes(isOn ? 0L : DateTime.Now.ToFileTime())];
        key.SetValue(app.ValueName, state, RegistryValueKind.Binary);
    }

    // Windows uses several numbers; the odd ones are off.
    public static bool IsOff(object? state) => state is byte[] { Length: > 0 } bytes && (bytes[0] & 1) != 0;

    // Only the program: the rest of a command line can hold passwords.
    public static string ProgramOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command).Trim();
        if (command.StartsWith('"'))
        {
            return command.Split('"')[1];
        }

        // Without quotes a path may still have spaces.
        Match program = Regex.Match(command, @"^.+?\.(exe|com|cmd|bat|vbs|js|lnk)(?=\s|$)", RegexOptions.IgnoreCase);
        return program.Success ? program.Value : command.Split(' ')[0];
    }

    private static IEnumerable<StartupApp> ReadStoreApps()
    {
        using RegistryKey? apps = Registry.CurrentUser.OpenSubKey(PackagesKey + "SystemAppData");
        using RegistryKey? packages = Registry.CurrentUser.OpenSubKey(PackagesKey + @"Repository\Packages");
        string[] installed = packages?.GetSubKeyNames() ?? [];
        foreach (string family in apps?.GetSubKeyNames() ?? [])
        {
            // Family: name_publisher. Package: name_version_processor_language_publisher.
            string[] parts = family.Split('_');
            if (parts.Length != 2 || installed.FirstOrDefault(package => package.StartsWith(parts[0] + "_", StringComparison.OrdinalIgnoreCase) && package.EndsWith("_" + parts[1], StringComparison.OrdinalIgnoreCase)) is not { } package)
            {
                continue;
            }

            using RegistryKey? app = apps!.OpenSubKey(family);
            foreach (string task in app?.GetSubKeyNames() ?? [])
            {
                using RegistryKey? taskKey = app!.OpenSubKey(task);
                if (taskKey?.GetValue("State") is int state)
                {
                    using RegistryKey? details = packages!.OpenSubKey(package);
                    // 2 and 4: on, by you or by your company.
                    yield return new StartupApp(ReadText(details?.GetValue("DisplayName") as string) ?? parts[0], string.Empty, "Store app", false, state is 2 or 4, string.Empty, $"{family} {task}");
                }
            }
        }
    }

    // Names of Store apps are mostly links to a text inside the app.
    internal static string? ReadText(string? text)
    {
        if (text is null || !text.StartsWith('@'))
        {
            return text;
        }

        return Texts.GetOrAdd(text, link =>
        {
            var result = new StringBuilder(512);
            return SHLoadIndirectString(link, result, result.Capacity, IntPtr.Zero) == 0 && result.Length > 0 ? result.ToString() : null;
        });
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder result, int length, IntPtr reserved);
}
