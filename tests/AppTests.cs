using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class AppTests
{
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtr(nint window, int index);

    public static void Run()
    {
        Hotkeys();
        Popup();
        StartWithWindows();
        BehaviorTab();
        LogFile();
    }

    private static void Hotkeys()
    {
        // Pretend registrations, so your real keys aren't touched.
        var registered = new Dictionary<int, Keys>();
        var taken = new HashSet<Keys>(); // by another program
        uint lastModifiers = 0;
        var pressed = new List<HotkeyAction>();
        using var window = new HotkeyWindow((_, id, modifiers, key) =>
        {
            lastModifiers = modifiers;
            var keys = (Keys)key | ((modifiers & 2) != 0 ? Keys.Control : 0) | ((modifiers & 1) != 0 ? Keys.Alt : 0) | ((modifiers & 4) != 0 ? Keys.Shift : 0);
            return !taken.Contains(keys) && !registered.ContainsValue(keys) && registered.TryAdd(id, keys);
        }, (_, id) => registered.Remove(id));
        window.Pressed += pressed.Add;
        window.Show();
        void Press(Keys keys)
        {
            pressed.Clear();
            foreach (int id in registered.Where(r => r.Value == keys).Select(r => r.Key).ToList())
                SendMessage(window.Handle, NativeMethods.WM_HOTKEY, id, 0);
        }
        const Keys CtrlAlt = Keys.Control | Keys.Alt;

        Check("keys: the defaults all work", window.UseAll(new HotkeySettings()) && registered.Count == 4);
        foreach (var (keys, action) in new[] { (Keys.Home, HotkeyAction.TurnOff), (Keys.End, HotkeyAction.TurnOn),
                     (Keys.PageDown, HotkeyAction.NextPreset), (Keys.PageUp, HotkeyAction.KeepOn) })
        {
            Press(CtrlAlt | keys);
            Check($"keys: {keys} only does '{Hotkey.Describe(action)}'", pressed.SequenceEqual([action]));
        }

        Check("keys: the off key can move", window.TrySet(HotkeyAction.TurnOff, Keys.F8) == null && lastModifiers == 0);
        Press(Keys.F8);
        Check("keys: the new one works", pressed.SequenceEqual([HotkeyAction.TurnOff]));
        Press(CtrlAlt | Keys.Home);
        Check("keys: the old one is free again", pressed.Count == 0 && registered.Count == 4);
        taken.Add(Keys.F9);
        Check("keys: one that's taken is refused, and the old one stays",
            window.TrySet(HotkeyAction.TurnOff, Keys.F9) != null && window.GetKeys(HotkeyAction.TurnOff) == Keys.F8 && registered.ContainsValue(Keys.F8));
        Check("keys: the same keys twice are refused", window.TrySet(HotkeyAction.TurnOn, Keys.F8)?.Contains("already used") == true);
        Check("keys: the off key can't be removed", window.TrySet(HotkeyAction.TurnOff, Keys.None) != null && registered.ContainsValue(Keys.F8));
        Check("keys: others can", window.TrySet(HotkeyAction.KeepOn, Keys.None) == null && registered.Count == 3);
        Check("keys: normal typing is protected", new[] { Keys.W, Keys.Shift | Keys.W, Keys.D1, CtrlAlt | Keys.Delete, Keys.Alt | Keys.F4, Keys.Escape }
            .All(k => window.TrySet(HotkeyAction.TurnOn, k) != null));

        // From config.json: swapped keys, a typo, a missing off key, one that's taken.
        Check("keys: swapped in the file", window.UseAll(new HotkeySettings { TurnOff = "ctrl + alt + end", TurnOn = "Ctrl+Alt+Home" }) &&
            window.GetKeys(HotkeyAction.TurnOff) == (CtrlAlt | Keys.End) && window.GetKeys(HotkeyAction.TurnOn) == (CtrlAlt | Keys.Home));
        foreach (string? off in new[] { "Ctrl+Alt+Hoem", "", null, "F9", "W", "+" })
            Check($"keys: off key '{off}' in the file falls back to Ctrl+Alt+Home",
                !window.UseAll(new HotkeySettings { TurnOff = off }) && window.GetKeys(HotkeyAction.TurnOff) == Hotkey.DefaultTurnOff);
        Check("keys: every name can be read back", Enum.GetValues<Keys>().Where(k => k != Keys.None && Hotkey.ToText(k) != "")
            .All(k => Hotkey.TryParse(Hotkey.ToText(k | CtrlAlt), out var back) && back == (k | CtrlAlt)));
        KeybindsTab(window);
    }

    private static void KeybindsTab(HotkeyWindow hotkeys)
    {
        hotkeys.UseAll(new HotkeySettings());
        using var window = new KeybindsPage(hotkeys.GetKeys, hotkeys.TrySet, () =>
        {
            hotkeys.UseAll(new HotkeySettings());
            return null;
        });
        var buttons = Field<Dictionary<HotkeyAction, Button>>(window, "_buttons");
        bool Type(Keys keys)
        {
            object[] arguments = [new Message(), keys];
            return (bool)typeof(KeybindsPage).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(window, arguments)!;
        }

        Check("keybinds tab: shows the keys", buttons[HotkeyAction.KeepOn].Text == "Ctrl+Alt+Page Up");
        Type(Keys.F7);
        Check("keybinds tab: typing does nothing until a key is clicked", hotkeys.GetKeys(HotkeyAction.KeepOn) == (Keys.Control | Keys.Alt | Keys.PageUp));
        Call(window, "StartChoosing", HotkeyAction.KeepOn);
        Type(Keys.ControlKey | Keys.Control);
        Check("keybinds tab: waits while only Ctrl is held", buttons[HotkeyAction.KeepOn].Text == "Press keys...");
        Type(Keys.Control | Keys.K);
        Check("keybinds tab: changed", hotkeys.GetKeys(HotkeyAction.KeepOn) == (Keys.Control | Keys.K) && buttons[HotkeyAction.KeepOn].Text == "Ctrl+K");
        Call(window, "StartChoosing", HotkeyAction.KeepOn);
        Type(Keys.Escape);
        Check("keybinds tab: Esc cancels", buttons[HotkeyAction.KeepOn].Text == "Ctrl+K");
        bool ignored = !window.TakePressedHotkey(HotkeyAction.TurnOn);
        Call(window, "StartChoosing", HotkeyAction.KeepOn);
        Check("keybinds tab: a key in use is explained, not run", ignored && window.TakePressedHotkey(HotkeyAction.TurnOn) &&
            Field<Label>(window, "_message").Text.Contains("already used for 'Turn on'") && buttons[HotkeyAction.KeepOn].Text == "Ctrl+K");
        Call(window, "ResetAll");
        Check("keybinds tab: reset", buttons[HotkeyAction.KeepOn].Text == "Ctrl+Alt+Page Up");
    }

    private static void Popup()
    {
        using var popup = new PresetPopup();
        var offScreen = new Rectangle(-20000, -20000, 1920, 1080);
        popup.ShowText("Night & fog", offScreen);
        Application.DoEvents();
        long style = GetWindowLongPtr(popup.Handle, -20);
        Check("popup: on top, can't take focus", (style & 0x8) != 0 && (style & 0x08000000) != 0 &&
                                                 NativeMethods.GetForegroundWindow() != popup.Handle);
        Check("popup: a plain window, not see-through or click-through", (style & 0x80000) == 0 && (style & 0x20) == 0);
        Check("popup: centered", Math.Abs(popup.Left + popup.Width / 2 - (offScreen.Left + 960)) <= 1);

        var clock = Stopwatch.StartNew();
        while (popup.Visible && clock.Elapsed < LongWait)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Check("popup: hides by itself", !popup.Visible);
    }

    private static void StartWithWindows()
    {
        // A throwaway key, so your real startup list isn't touched.
        string key = $@"Software\TarkovGammaTest-{Guid.NewGuid()}";
        try
        {
            var here = new StartupSetting(@"C:\My Games\T.exe", key);
            Check("startup: off at first", !here.IsOn);
            here.Set(true);
            using (var entry = Registry.CurrentUser.OpenSubKey(key))
                Check("startup: on, with the path in quotes", here.IsOn && Equals(entry!.GetValue("TarkovGammaAdjuster"), "\"C:\\My Games\\T.exe\""));
            var moved = new StartupSetting(@"D:\T.exe", key);
            Check("startup: shows as off after moving the app", !moved.IsOn);
            moved.Set(true);
            Check("startup: ticking it again repairs it", moved.IsOn);
            moved.Set(false);
            Check("startup: off again", !moved.IsOn);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }
    }

    private static void BehaviorTab()
    {
        bool on = false, fails = false;
        using var page = new BehaviorPage(() => on, wanted =>
        {
            if (fails) return "no access";
            on = wanted;
            return null;
        }, () => "reloaded");
        var box = Field<CheckBox>(page, "_startup");
        void Click() => Call(box, "OnClick", EventArgs.Empty);

        Click();
        Check("behavior tab: ticking turns it on", on && box.Checked);
        Click();
        Check("behavior tab: and off again", !on && !box.Checked);
        fails = true;
        Click();
        Check("behavior tab: stays unticked if Windows refuses, and says so", !box.Checked && Field<Label>(page, "_message").Text == "no access");
        on = true;
        page.ShowState();
        Check("behavior tab: follows a change made elsewhere", box.Checked);
    }

    private static void LogFile()
    {
        // These are the tests' own log files, next to the tests' exe.
        string log = Path.Combine(AppContext.BaseDirectory, "debug.log");
        string old = Path.Combine(AppContext.BaseDirectory, "debug.old.log");
        const int Full = 1_000_000;

        File.Delete(log);
        File.Delete(old);
        Logger.Log("one");
        Check("log: lines have the date", File.ReadAllText(log).StartsWith($"[{DateTime.Now:yyyy-MM-dd} "));
        File.WriteAllText(log, new string('x', Full));
        Logger.Log("two");
        Check("log: starts a new file when full", new FileInfo(log).Length < 100 && new FileInfo(old).Length == Full);
        File.WriteAllText(log, new string('x', Full));
        using (new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) Logger.Log("three");
        Check("log: keeps writing if the file is open elsewhere", File.ReadAllText(log).TrimEnd().EndsWith("three"));

        // Logs from 1.0 name other programs, so they go. Logs from this version stay.
        const string OldLine = "[2026-12-26 13:23:34.646] Foreground changed -> process='chrome' pid=34624 matchesTarget=False";
        File.WriteAllText(log, OldLine);
        File.WriteAllText(old, OldLine);
        Logger.DeleteLogsNamingPrograms();
        Check("log: old logs that name programs are deleted", !File.Exists(log) && !File.Exists(old));
        Logger.Log("Foreground changed -> another program matchesTarget=False");
        Logger.Log("Foreground changed -> process='EscapeFromTarkov' matchesTarget=True");
        Logger.DeleteLogsNamingPrograms();
        Check("log: logs from this version are kept", File.Exists(log));
        File.Delete(log);
        File.Delete(old);
    }
}
