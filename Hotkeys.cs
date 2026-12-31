namespace TarkovGammaAdjuster;

internal enum HotkeyAction { TurnOff, TurnOn, NextPreset, KeepOn }

/// <summary>The keys in config.json, written like "Ctrl+Alt+Home". Empty = no key.</summary>
public sealed class HotkeySettings
{
    public string? TurnOff { get; set; } = "Ctrl+Alt+Home";
    public string? TurnOn { get; set; } = "Ctrl+Alt+End";
    public string? NextPreset { get; set; } = "Ctrl+Alt+Page Down";
    public string? KeepOn { get; set; } = "Ctrl+Alt+Page Up";

    internal string? Get(HotkeyAction action) => action switch
    {
        HotkeyAction.TurnOff => TurnOff,
        HotkeyAction.TurnOn => TurnOn,
        HotkeyAction.NextPreset => NextPreset,
        _ => KeepOn
    };

    internal void Set(HotkeyAction action, string text)
    {
        switch (action)
        {
            case HotkeyAction.TurnOff: TurnOff = text; break;
            case HotkeyAction.TurnOn: TurnOn = text; break;
            case HotkeyAction.NextPreset: NextPreset = text; break;
            default: KeepOn = text; break;
        }
    }
}

/// <summary>Turns key combinations into text and back, and says which ones can be used.</summary>
internal static class Hotkey
{
    public const Keys DefaultTurnOff = Keys.Control | Keys.Alt | Keys.Home;

    private static readonly Dictionary<Keys, string> Names = BuildNames();

    private static Dictionary<Keys, string> BuildNames()
    {
        var names = new Dictionary<Keys, string>
        {
            [Keys.Home] = "Home", [Keys.End] = "End", [Keys.PageUp] = "Page Up", [Keys.PageDown] = "Page Down",
            [Keys.Insert] = "Insert", [Keys.Delete] = "Delete", [Keys.Space] = "Space",
            [Keys.Up] = "Up", [Keys.Down] = "Down", [Keys.Left] = "Left", [Keys.Right] = "Right",
            [Keys.Pause] = "Pause", [Keys.Scroll] = "Scroll Lock",
            [Keys.Multiply] = "Num Multiply", [Keys.Add] = "Num Plus", [Keys.Subtract] = "Num Minus",
            [Keys.Divide] = "Num Divide", [Keys.Decimal] = "Num Point",
        };
        for (var key = Keys.A; key <= Keys.Z; key++) names[key] = key.ToString();
        for (int i = 0; i <= 9; i++)
        {
            names[Keys.D0 + i] = i.ToString();
            names[Keys.NumPad0 + i] = $"Num {i}";
        }
        for (int i = 0; i < 24; i++) names[Keys.F1 + i] = $"F{i + 1}";
        return names;
    }

    /// <summary>What an action is called in the Keybinds window and its messages.</summary>
    public static string Describe(HotkeyAction action) => action switch
    {
        HotkeyAction.TurnOff => "Turn off",
        HotkeyAction.TurnOn => "Turn on",
        HotkeyAction.NextPreset => "Next preset",
        _ => "Keep colors on when I tab out"
    };

    /// <summary>For example "Ctrl+Alt+Home". Empty for no key.</summary>
    public static string ToText(Keys keys)
    {
        if (!Names.TryGetValue(keys & Keys.KeyCode, out string? name)) return "";
        return (keys.HasFlag(Keys.Control) ? "Ctrl+" : "") + (keys.HasFlag(Keys.Alt) ? "Alt+" : "") +
               (keys.HasFlag(Keys.Shift) ? "Shift+" : "") + name;
    }

    /// <summary>Reads what ToText wrote. Nothing at all means no key; false means it isn't understood.</summary>
    public static bool TryParse(string? text, out Keys keys)
    {
        keys = Keys.None;
        if (string.IsNullOrWhiteSpace(text)) return true;

        string[] parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = Keys.None;
        foreach (string part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": modifiers |= Keys.Control; break;
                case "alt": modifiers |= Keys.Alt; break;
                case "shift": modifiers |= Keys.Shift; break;
                default: return false;
            }
        }
        var key = Names.FirstOrDefault(n => n.Value.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)).Key;
        if (key == Keys.None) return false;
        keys = key | modifiers;
        return true;
    }

    /// <summary>
    /// Why these keys can't be used for this action, or null if they can. A hotkey
    /// is taken away from every other program, so a plain letter would make it
    /// impossible to type.
    /// </summary>
    public static string? FindProblem(HotkeyAction action, Keys keys)
    {
        if (keys == Keys.None)
            return action == HotkeyAction.TurnOff ? "The off key can be changed but not removed: it's the way out if your screen looks wrong." : null;

        var key = keys & Keys.KeyCode;
        if (!Names.ContainsKey(key)) return "That key can't be used.";
        if (keys is (Keys.Control | Keys.Alt | Keys.Delete) or (Keys.Alt | Keys.F4) or (Keys.Alt | Keys.Space))
            return $"Windows uses {ToText(keys)} itself.";
        bool worksAlone = key is (>= Keys.F1 and <= Keys.F24) or Keys.Pause or Keys.Scroll;
        return worksAlone || (keys & (Keys.Control | Keys.Alt)) != 0
            ? null
            : $"Hold Ctrl or Alt too. {ToText(keys)} alone would stop working in every other program.";
    }
}
