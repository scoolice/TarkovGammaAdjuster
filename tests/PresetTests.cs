using System.Reflection;
using System.Text.Json;
using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class PresetTests
{
    private static Preset NewPreset(string name, double gamma, double brightness, double contrast, int? vibrance = null) =>
        new() { Name = name, Gamma = gamma, Brightness = brightness, Contrast = contrast, Vibrance = vibrance };

    public static void Run()
    {
        ConfigFile();
        ImportAndExport();
        Editing();
        ImportInTheEditor();
        Limits();
        LivePreview();
    }

    private static void ConfigFile()
    {
        var reloaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(new Config()))!;
        Check("config.json keeps presets", reloaded.Presets.SequenceEqual(new Config().Presets));
        var old = JsonSerializer.Deserialize<Config>("""{"Gamma":1.6,"Brightness":0.02,"Contrast":1.05}""")!;
        Check("older config.json still works", old.Vibrance == null && old.ShowPresetName && old.FindActivePreset()?.Name == "Bright shadows");
        GameNames();
    }

    private static void GameNames()
    {
        string[] both = ["EscapeFromTarkov", "EscapeFromTarkovArena"];
        Check("games: Tarkov and Arena by default", new Config().GetUsableProcessNames().SequenceEqual(both));

        var old = JsonSerializer.Deserialize<Config>("""{"ProcessName":"EscapeFromTarkov"}""")!;
        old.MoveOldProcessName();
        Check("games: a 1.0 config.json gets Arena too", old.GetUsableProcessNames().SequenceEqual(both));
        string saved = JsonSerializer.Serialize(old);
        Check("games: and is saved with the list only", saved.Contains("\"ProcessNames\"") && !saved.Contains("\"ProcessName\""));

        old = JsonSerializer.Deserialize<Config>("""{"ProcessName":"SomethingElse.exe"}""")!;
        old.MoveOldProcessName();
        Check("games: another name set in 1.0 is kept", old.GetUsableProcessNames().SequenceEqual([.. both, "SomethingElse"]));
        var odd = JsonSerializer.Deserialize<Config>("""{"ProcessNames":[null," ","escapefromtarkovarena.exe "]}""")!;
        Check("games: gaps and .exe are fine", odd.GetUsableProcessNames().SequenceEqual(["escapefromtarkovarena"]));
        Check("games: an empty list means the default", new Config { ProcessNames = [] }.GetUsableProcessNames().SequenceEqual(both));

        using var watcher = new ForegroundWatcher(both);
        Check("games: only the games themselves match", watcher.IsTarget("EscapeFromTarkov") && watcher.IsTarget("escapefromtarkovarena") &&
              !new[] { "EscapeFromTarkov_BE", "EscapeFromTarkovArena_BE", "BsgLauncher", "", null }.Any(watcher.IsTarget));
    }

    private static void ImportAndExport()
    {
        List<Preset> presets = [NewPreset("Å & \"q\"", 1.3, 0.01, 1.1, 70), NewPreset("B", 1.4, 0, 1)];
        Check("export and import give the same presets", PresetFile.Parse(PresetFile.ToText(presets)).SequenceEqual(presets));
        Check("a whole config.json can be imported",
            PresetFile.Parse(JsonSerializer.Serialize(new Config())).SequenceEqual(new Config().Presets));
        string[] wrong = ["", "hello", "[]", "{}", """{"Presets":5}""", """{"Presets":[{"Gamma":"x"}]}"""];
        Check("files without presets are refused", wrong.All(IsRefused));

        string longName = new('x', 90);
        var (added, skipped) = PresetFile.PickNew(new Config().Presets,
        [
            NewPreset("nvidia-LIKE", 1.3, 0, 1),
            NewPreset("Twin", 1.6, 0.02, 1.05),
            NewPreset("Strong", 2.5, 0.2, 1),
            NewPreset("Out of range", 9, 0, 1),
            NewPreset("Vibrance 500", 1.1, 0, 1, 500),
            NewPreset("  ", 1.15, 0, 1),
            NewPreset(longName, 1.25, 0, 1),
            NewPreset(longName, 1.26, 0, 1)
        ]);
        Check("import: twins and bad values skipped", skipped.Count == 4 && added.Count == 4);
        Check("import: taken, blank and long names fixed", added[0].Name == "nvidia-LIKE (2)" && added[1].Name == "Imported" &&
            added[2].Name.Length == 40 && added[3].Name.Length == 40 && added[3].Name.EndsWith("(2)"));
    }

    private static bool IsRefused(string text)
    {
        try
        {
            PresetFile.Parse(text);
            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    /// <summary>The real editor, off screen, with a config that lives only in memory.</summary>
    private sealed class EditorRig : IDisposable
    {
        public readonly Config Config = new() { Gamma = 1.6, Brightness = 0.02, Contrast = 1.05 };
        public Preset? LastUsed;
        public string? SaveError;
        public readonly List<Preset?> Shown = new(); // everything sent to the screen, null = stopped
        public string? PreviewNote;
        private readonly PresetEditor _editor;

        public EditorRig(params Preset[] extra)
        {
            Config.Presets.AddRange(extra);
            _editor = new PresetEditor(Config.GetUsablePresets(), Config.FindActivePreset, OnSave, preset =>
            {
                Shown.Add(preset);
                return new(true, PreviewNote);
            })
            {
                StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false
            };
            _editor.Show();
            Application.DoEvents();
        }

        private string? OnSave(List<Preset> presets, Preset? use)
        {
            if (SaveError != null) return SaveError;
            Config.Presets = presets;
            LastUsed = use;
            if (use != null) Config.UsePreset(use);
            return null;
        }

        public ListBox List => Field<ListBox>(_editor, "_list");
        public TextBox Name => Field<TextBox>(_editor, "_name");
        public CheckBox UsesVibrance => Field<CheckBox>(_editor, "_changeVibrance");
        public string Message => Field<Label>(_editor, "_message").Text;
        public bool Unsaved => Field<bool>(_editor, "_unsaved");

        public void Set(string slider, double value)
        {
            var control = Field<Control>(_editor, slider);
            control.GetType().GetProperty("Value")!.SetValue(control, value);
        }

        public double Get(string slider)
        {
            var control = Field<Control>(_editor, slider);
            return (double)control.GetType().GetProperty("Value")!.GetValue(control)!;
        }

        /// <summary>Moves the bar itself, the way dragging does.</summary>
        public int Drag(string slider, int position)
        {
            var bar = Field<TrackBar>(Field<Control>(_editor, slider), "_bar");
            bar.Value = position;
            Call(bar, "OnScroll", EventArgs.Empty);
            return bar.Value;
        }

        public void ToFront() => Call(_editor, "OnActivated", EventArgs.Empty);
        public void ToBack() => Call(_editor, "OnDeactivate", EventArgs.Empty);
        public void Close()
        {
            _editor.GetType().GetField("_unsaved", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(_editor, false); // no question
            _editor.Close();
        }

        /// <summary>Lets the window's timers run.</summary>
        public static void Wait(int milliseconds)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }

        public bool Save() => (bool)Call(_editor, "Save", false)!;
        public bool SaveAndUse() => (bool)Call(_editor, "Save", true)!;
        public void New() => Call(_editor, "AddPreset");
        public void Delete() => Call(_editor, "DeleteSelected");
        public void Import(params Preset[] presets) => Call(_editor, "Import", PresetFile.ToText(presets));
        public void Dispose() => _editor.Dispose();
    }

    private static void Editing()
    {
        using var editor = new EditorRig();
        Check("opens on the preset in use", editor.Name.Text == "Bright shadows" && !editor.Unsaved);
        editor.New();
        Check("an unchanged copy can't be saved, and stays selected",
            !editor.SaveAndUse() && editor.Message.Contains("same values") && editor.List.SelectedIndex == 2);

        editor.Set("_gamma", 1.4);
        editor.Name.Text = "Night raid ";
        Check("typing a space doesn't reset the name box", editor.Name.Text == "Night raid ");
        Check("save and use", editor.SaveAndUse() && editor.LastUsed == NewPreset("Night raid", 1.4, 0.02, 1.05) &&
                              editor.Config.FindActivePreset()?.Name == "Night raid");
        Check("the hotkey goes through all three", NextNames(editor.Config, 3) == "Bright shadows, NVIDIA-like, Night raid");

        editor.UsesVibrance.Checked = true;
        editor.Set("_vibrance", 80);
        Check("vibrance is saved", editor.SaveAndUse() && editor.Config.Vibrance == 80);
        editor.List.SelectedIndex = 0;
        Check("and only for that preset", !editor.UsesVibrance.Checked && !editor.Unsaved);
        editor.List.SelectedIndex = 2;
        editor.UsesVibrance.Checked = false;
        Check("vibrance can be removed again", editor.SaveAndUse() && editor.Config.Vibrance == null);

        editor.Set("_gamma", 1.45);
        Check("saving the preset in use changes the game too", editor.Save() && editor.Config.Gamma == 1.45);
        editor.List.SelectedIndex = 1;
        editor.Set("_contrast", 1.25);
        Check("saving another one doesn't switch to it", editor.Save() && editor.Config.FindActivePreset()?.Name == "Night raid");

        editor.Name.Text = "night RAID";
        Check("a taken name is refused", !editor.Save());
        editor.Name.Text = "";
        Check("a blank name is refused", !editor.Save());
        editor.Name.Text = "NVIDIA-like";
        editor.Set("_contrast", 1);
        editor.SaveError = "disk full";
        Check("a failed save is reported", !editor.Save() && editor.Message.Contains("disk full") && editor.Unsaved);
        editor.SaveError = null;

        editor.List.SelectedIndex = 2;
        editor.Delete();
        Check("deleting the preset in use keeps its values", editor.Save() && editor.Config.Presets.Count == 2 &&
                                                            editor.Config.Gamma == 1.45 && editor.Config.FindActivePreset() == null);
        editor.Delete();
        editor.Delete();
        Check("no presets at all is fine", editor.Save() && editor.Config.FindNextPreset() == null);
    }

    private static void Limits()
    {
        double[] gammas = [0.1, 0.5, 1, 1.7, 2.5, 16], brightnesses = [-3, -0.2, 0, 0.2, 5], contrasts = [0, 0.5, 1, 1.5, 40];
        var all = from g in gammas from b in brightnesses from c in contrasts select NewPreset("x", g, b, c, 500);
        Check("limit: any preset ends up allowed", all.Select(GammaRampBuilder.LimitPreset).All(p =>
            GammaRampBuilder.IsAllowed(p.Gamma, p.Brightness, p.Contrast) && p.Vibrance == 100));
        var fine = NewPreset("fine", 1.6, 0.02, 1.05, 80);
        Check("limit: an allowed preset isn't changed", GammaRampBuilder.LimitPreset(fine) == fine);

        using var editor = new EditorRig();
        editor.Set("_brightness", 0.2);
        editor.Set("_gamma", 2.5);
        double most = editor.Get("_gamma");
        Check("limit: slider stops at the strongest allowed value", most is > 1.6 and < 2.5 &&
            GammaRampBuilder.IsAllowed(most, 0.2, 1.05) && !GammaRampBuilder.IsAllowed(Math.Round(most + 0.01, 2), 0.2, 1.05));
        Check("limit: says so", editor.Message.Contains("as far as Windows allows"));
        Check("limit: dragging further leaves the bar at the limit",
            editor.Drag("_gamma", 250) == (int)Math.Round(most * 100) && editor.Get("_gamma") == most &&
            editor.Message.Contains("as far as Windows allows"));
        Check("limit: it can be saved", editor.SaveAndUse() && editor.Config.Gamma == most);
        editor.Drag("_gamma", 250);
        Check("limit: pushing against it isn't an unsaved change", !editor.Unsaved);

        using var strong = new EditorRig(NewPreset("Typing mistake", 16, 0.02, 1.05));
        Check("limit: too strong in config.json is lowered, not saved by itself", strong.Unsaved &&
            strong.Message.Contains("'Typing mistake'") && strong.Config.Presets[2].Gamma == 16);
        Check("limit: and can then be saved", strong.Save() && strong.Config.Presets[2].Gamma is > 1 and <= 2.5);
    }

    private static void LivePreview()
    {
        using var editor = new EditorRig();
        editor.ToFront();
        EditorRig.Wait(150);
        Check("preview: opening the window changes nothing", editor.Shown.Count == 0);

        editor.Set("_gamma", 1.5);
        Check("preview: a change shows at once", editor.Shown.Count == 1 && editor.Shown[0]!.Gamma == 1.5);
        editor.Shown.Clear();
        for (int i = 0; i < 40; i++)
        {
            editor.Set("_gamma", 1.2 + i * 0.01);
            EditorRig.Wait(10);
        }
        EditorRig.Wait(250);
        Check($"preview: dragging is limited to about ten a second ({editor.Shown.Count})", editor.Shown.Count is >= 3 and <= 10);
        Check("preview: ends on the last value", editor.Shown[^1]!.Gamma == 1.59);

        editor.Shown.Clear();
        editor.Name.Text = "Other name";
        EditorRig.Wait(150);
        Check("preview: typing a name sends nothing", editor.Shown.Count == 0);
        editor.List.SelectedIndex = 1;
        Check("preview: picking another preset shows it", editor.Shown.Count == 1 && editor.Shown[0]!.Name == "NVIDIA-like");

        editor.Set("_gamma", 1.3); // still waiting for its turn when the window loses focus
        editor.ToBack();
        EditorRig.Wait(250);
        Check("preview: another window in front stops it", editor.Shown.Count == 2 && editor.Shown[^1] == null);
        editor.Set("_gamma", 1.35);
        EditorRig.Wait(150);
        Check("preview: nothing is sent from behind", editor.Shown.Count == 2);
        editor.ToFront();
        Check("preview: back in front shows it again", editor.Shown.Count == 3 && editor.Shown[^1]!.Gamma == 1.35);

        EditorRig.Wait(150);
        editor.PreviewNote = "The app is off.";
        editor.Set("_gamma", 1.4);
        Check("preview: says why nothing shows", editor.Message.Contains("The app is off."));
        editor.Close();
        Check("preview: closing stops it", editor.Shown[^1] == null);
    }

    private static string NextNames(Config config, int count)
    {
        var names = new List<string>();
        for (int i = 0; i < count; i++)
        {
            var next = config.FindNextPreset()!;
            config.UsePreset(next);
            names.Add(next.Name);
        }
        return string.Join(", ", names);
    }

    private static void ImportInTheEditor()
    {
        using var editor = new EditorRig();
        editor.Import(NewPreset("Friend", 1.3, 0.01, 1.1, 70), editor.Config.Presets[0]);
        Check("import: new one selected, not saved yet", editor.Name.Text == "Friend" && editor.Unsaved && editor.Config.Presets.Count == 2);
        Check("import: saves", editor.Save() && editor.Config.Presets.Count == 3);
        editor.Import(editor.Config.Presets[0]);
        Check("import: nothing new", editor.Message.StartsWith("Nothing") && !editor.Unsaved);
    }
}
