using System.Text.Json;
using System.Text.Json.Serialization;

namespace TarkovGammaAdjuster;

/// <summary>A named set of values that can be picked from the tray menu.</summary>
public sealed record Preset
{
    public string Name { get; set; } = "";
    public double Gamma { get; set; } = 1.0;
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1.0;

    /// <summary>Color strength, 0 to 100 as in NVIDIA Control Panel (50 is normal). Null = leave it alone.</summary>
    public int? Vibrance { get; set; }

    public bool HasSameValues(Preset other) =>
        Gamma == other.Gamma && Brightness == other.Brightness &&
        Contrast == other.Contrast && Vibrance == other.Vibrance;
}

public sealed class Config
{
    private static readonly string[] DefaultProcessNames = ["EscapeFromTarkov", "EscapeFromTarkovArena"];

    // The programs to watch for, by process name. Tarkov and Tarkov Arena to start with.
    public List<string> ProcessNames { get; set; } = [.. DefaultProcessNames];

    // The single name used up to 1.0. Only read, and moved into ProcessNames.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProcessName { get; set; }

    public double Gamma { get; set; } = 1.35;
    public double Brightness { get; set; } = 0.06;
    public double Contrast { get; set; } = 1.15;
    public int? Vibrance { get; set; } // see Preset.Vibrance

    // How vibrance is changed: "Auto", "Nvidia" or "Windows".
    [JsonConverter(typeof(JsonStringEnumConverter<VibranceMethod>))]
    public VibranceMethod VibranceMethod { get; set; } = VibranceMethod.Auto;

    // Show the preset's name for a moment after switching with the hotkey.
    public bool ShowPresetName { get; set; } = true;

    // Keep the colors on while a game is open but not in front.
    public bool KeepOnWhenTabbedOut { get; set; }

    public HotkeySettings Hotkeys { get; set; } = new();

    // There's no test mode setting: the app checks every monitor itself at
    // startup. An "IdentityTestMode" left in a 1.0 config.json is ignored.

    // How often the watchdog re-asserts the current target ramp, as a
    // self-healing measure in case a prior write silently failed or got
    // reverted by something else (e.g. a driver reset restoring defaults).
    public int WatchdogIntervalSeconds { get; set; } = 5;

    // How long a single SetDeviceGammaRamp call is allowed to run before
    // we treat it as a possible hang and bail out rather than block forever.
    public int ApplyTimeoutMilliseconds { get; set; } = 1500;

    // Used when config.json has no Presets entry, e.g. a file from an older version.
    public List<Preset> Presets { get; set; } =
    [
        new() { Name = "Bright shadows", Gamma = 1.6, Brightness = 0.02, Contrast = 1.05 },
        new() { Name = "NVIDIA-like", Gamma = 1.2, Brightness = 0.07, Contrast = 1.2 },
    ];

    /// <summary>The names to look for; tolerates gaps and ".exe" in a hand-edited file. Never empty.</summary>
    public List<string> GetUsableProcessNames()
    {
        var names = (ProcessNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(ToProcessName)
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count > 0 ? names : [.. DefaultProcessNames];
    }

    /// <summary>What Windows calls a program, from what someone typed: a name, with or without ".exe", or a path.</summary>
    public static string ToProcessName(string text)
    {
        string name = Path.GetFileName(text.Trim().Trim('"')).Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4].Trim() : name;
    }

    /// <summary>
    /// How a watched program appears in the log. That may end up in a public
    /// issue, so only the games everyone has in their list are named.
    /// </summary>
    public static string NameForLog(string processName) =>
        DefaultProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase) ? processName : "(added by user)";

    public string DescribeGamesForLog() => string.Join(", ", GetUsableProcessNames().Select(NameForLog));

    /// <summary>Keeps a game name someone set in 1.0. Those files get Arena through the default list.</summary>
    public void MoveOldProcessName()
    {
        if (!string.IsNullOrWhiteSpace(ProcessName) &&
            !GetUsableProcessNames().Contains(ToProcessName(ProcessName), StringComparer.OrdinalIgnoreCase))
            ProcessNames = [.. GetUsableProcessNames(), ToProcessName(ProcessName)];
        ProcessName = null;
    }

    /// <summary>Presets with a name; tolerates gaps in a hand-edited file.</summary>
    public List<Preset> GetUsablePresets() =>
        (Presets ?? []).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Name)).ToList();

    /// <summary>
    /// The preset matching the current values, or null if they were set by hand.
    /// Gamma/Brightness/Contrast/Vibrance above are always what is in use.
    /// </summary>
    public Preset? FindActivePreset() =>
        GetUsablePresets().Find(p => p.Gamma == Gamma && p.Brightness == Brightness &&
                                     p.Contrast == Contrast && p.Vibrance == Vibrance);

    /// <summary>The preset after the active one, wrapping around. Null if there are none.</summary>
    public Preset? FindNextPreset()
    {
        var presets = GetUsablePresets();
        if (presets.Count == 0) return null;

        var active = FindActivePreset();
        int index = active == null ? -1 : presets.FindIndex(p => p.Name == active.Name);
        return presets[(index + 1) % presets.Count];
    }

    public void UsePreset(Preset preset)
    {
        Gamma = preset.Gamma;
        Brightness = preset.Brightness;
        Contrast = preset.Contrast;
        Vibrance = preset.Vibrance;
    }

    private static string PathOnDisk =>
        Path.Combine(AppContext.BaseDirectory, "config.json");

    /// <summary>
    /// Reads config.json, creating it with defaults if it doesn't exist. If it
    /// exists but can't be read (for example a typo), returns false with the
    /// error and leaves the file untouched so the user can fix it.
    /// </summary>
    public static bool TryLoad(out Config config, out string error)
    {
        config = new Config();
        error = "";
        try
        {
            if (!File.Exists(PathOnDisk))
            {
                config.Save(); // write out a starter file the user can edit
                return true;
            }

            var loaded = JsonSerializer.Deserialize<Config>(File.ReadAllText(PathOnDisk));
            if (loaded == null)
            {
                error = "the file contains no settings";
                return false;
            }
            loaded.MoveOldProcessName();
            config = loaded;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            // Otherwise "Ctrl+Alt+Home" is written as "Ctrl\u002BAlt\u002BHome".
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(PathOnDisk, json);
    }
}
