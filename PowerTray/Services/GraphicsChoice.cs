using Microsoft.Win32;

namespace PowerTray.Services;

// Which graphics chip an app uses on a PC with two: the same choice as in the Windows settings, kept by Windows for each program file.
public static class GraphicsChoice
{
    public const int Automatic = 0, PowerSaving = 1, Fast = 2;
    private const string ChoicesKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string ChipsKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Name = "GpuPreference=";
    private static readonly Lazy<bool> HasTwo = new(() =>
    {
        try
        {
            using RegistryKey? chips = Registry.LocalMachine.OpenSubKey(ChipsKey);
            return (chips?.GetSubKeyNames() ?? []).Where(name => name.All(char.IsDigit)).Select(name =>
            {
                using RegistryKey? chip = chips!.OpenSubKey(name);
                // Virtual screens and remote desktops are no chips.
                return chip?.GetValue("MatchingDeviceId") is string id && id.StartsWith("pci", StringComparison.OrdinalIgnoreCase) ? chip.GetValue("DriverDesc") as string : null;
            }).OfType<string>().Distinct().Count() > 1;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    });

    public static bool IsOffered => HasTwo.Value;

    public static int Read(string file) => Read(Registry.CurrentUser, ChoicesKey, file);

    public static void Set(string file, int choice) => Set(Registry.CurrentUser, ChoicesKey, file, choice);

    public static int Read(RegistryKey root, string key, string file)
    {
        using RegistryKey? choices = root.OpenSubKey(key);
        return Parts(choices?.GetValue(file)).FirstOrDefault(part => part.StartsWith(Name, StringComparison.OrdinalIgnoreCase)) is { } part && int.TryParse(part[Name.Length..], out int choice) ? choice : Automatic;
    }

    // Other choices for the same program stay, for example the one for windowed games.
    public static void Set(RegistryKey root, string key, string file, int choice)
    {
        using RegistryKey choices = root.CreateSubKey(key);
        List<string> parts = Parts(choices.GetValue(file)).Where(part => !part.StartsWith(Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (choice != Automatic)
        {
            parts.Add(Name + choice);
        }

        if (parts.Count == 0)
        {
            choices.DeleteValue(file, throwOnMissingValue: false);
        }
        else
        {
            choices.SetValue(file, string.Join(";", parts) + ";");
        }
    }

    private static string[] Parts(object? value) => (value as string ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
