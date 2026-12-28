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
        LogFile();
    }

    private static void Hotkeys()
    {
        int off = 0, on = 0, next = 0;
        using var window = new HotkeyWindow();
        window.TurnOffPressed += () => off++;
        window.TurnOnPressed += () => on++;
        window.NextPresetPressed += () => next++;
        window.Show();
        SendMessage(window.Handle, NativeMethods.WM_HOTKEY, 0xB00, 0);
        Check("Home only turns off", (off, on, next) == (1, 0, 0));
        SendMessage(window.Handle, NativeMethods.WM_HOTKEY, 0xB02, 0);
        Check("End only turns on", (off, on, next) == (1, 1, 0));
        SendMessage(window.Handle, NativeMethods.WM_HOTKEY, 0xB01, 0);
        Check("Page Down only switches preset", (off, on, next) == (1, 1, 1));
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
