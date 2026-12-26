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
    }

    private static void ConfigFile()
    {
        var reloaded = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(new Config()))!;
        Check("config.json keeps presets", reloaded.Presets.SequenceEqual(new Config().Presets));
        var old = JsonSerializer.Deserialize<Config>("""{"Gamma":1.6,"Brightness":0.02,"Contrast":1.05}""")!;
        Check("older config.json still works", old.Vibrance == null && old.ShowPresetName && old.FindActivePreset()?.Name == "Bright shadows");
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
        private readonly PresetEditor _editor;

        public EditorRig()
        {
            _editor = new PresetEditor(Config.GetUsablePresets(), Config.FindActivePreset, testMode: false, OnSave)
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
        editor.Set("_gamma", 2.5);
        editor.Set("_brightness", 0.2);
        editor.Set("_contrast", 1);
        Check("too strong is refused", !editor.SaveAndUse() && editor.Message.Contains("too strong"));
        editor.Set("_gamma", 1.2);
        editor.Set("_brightness", 0.07);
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
