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
    // Name of the process to watch for, WITHOUT the .exe extension.
    // Tarkov's live process is "EscapeFromTarkov"; the arena mode client differs, adjust if needed.
    public string ProcessName { get; set; } = "EscapeFromTarkov";

    public double Gamma { get; set; } = 1.35;
    public double Brightness { get; set; } = 0.06;
    public double Contrast { get; set; } = 1.15;
    public int? Vibrance { get; set; } // see Preset.Vibrance

    // How vibrance is changed: "Auto", "Nvidia" or "Windows".
    [JsonConverter(typeof(JsonStringEnumConverter<VibranceMethod>))]
    public VibranceMethod VibranceMethod { get; set; } = VibranceMethod.Auto;

    // Show the preset's name for a moment after switching with the hotkey.
    public bool ShowPresetName { get; set; } = true;

    // Safety: when true, the app always applies a true no-op ramp (Gamma 1.0,
    // Brightness 0, Contrast 1.0) instead of the values above, regardless of
    // Tarkov focus. Use this FIRST on a new machine to confirm the whole
    // pipeline (detection, CreateDC, SetDeviceGammaRamp, watchdog, hotkey) is
    // stable with zero visual change, before ever trying real adjustment
    // values. See README's staged testing procedure.
    public bool IdentityTestMode { get; set; } = true;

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
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(PathOnDisk, json);
    }
}
