using System.Windows.Input;

namespace PowerTray.Services;

// Keys like "Ctrl+Alt+D", as text for the settings and as numbers for Windows.
public static class HotKey
{
    private static readonly (ModifierKeys Key, string Name)[] Names = [(ModifierKeys.Control, "Ctrl"), (ModifierKeys.Alt, "Alt"), (ModifierKeys.Shift, "Shift"), (ModifierKeys.Windows, "Win")];

    // Null: no keys for a shortcut. Shift alone would take a letter away from typing.
    public static string? ToText(ModifierKeys modifiers, Key key) =>
        (modifiers & ~ModifierKeys.Shift) == 0 || key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System or Key.ImeProcessed or Key.DeadCharProcessed
            ? null
            : string.Join("+", Names.Where(name => modifiers.HasFlag(name.Key)).Select(name => name.Name).Append(key is >= Key.D0 and <= Key.D9 ? key.ToString()[1..] : key.ToString()));

    // The flags of ModifierKeys are the ones that Windows wants.
    public static bool TryParse(string text, out uint modifiers, out uint key)
    {
        string[] parts = text.Split('+');
        ModifierKeys flags = ModifierKeys.None;
        (modifiers, key) = (0, 0);
        foreach (string part in parts[..^1])
        {
            ModifierKeys flag = Names.FirstOrDefault(name => name.Name.Equals(part, StringComparison.OrdinalIgnoreCase)).Key;
            if (flag == ModifierKeys.None)
            {
                return false;
            }

            flags |= flag;
        }

        string last = parts[^1] is [>= '0' and <= '9'] ? $"D{parts[^1]}" : parts[^1];
        if (!Enum.TryParse(last, ignoreCase: true, out Key parsed) || !Enum.IsDefined(parsed) || ToText(flags, parsed) is null)
        {
            return false;
        }

        (modifiers, key) = ((uint)flags, (uint)KeyInterop.VirtualKeyFromKey(parsed));
        return key != 0;
    }
}
