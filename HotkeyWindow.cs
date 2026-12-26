namespace TarkovGammaAdjuster;

/// <summary>
/// An invisible window whose only job is to own the global hotkey registrations.
/// RegisterHotKey delivers WM_HOTKEY to a specific window's message queue, so
/// we need *some* window handle to receive it — this one never shows on
/// screen or in the taskbar.
///
/// Ctrl+Alt+Home turns the app off. It fires regardless of what else the app is
/// doing (even mid-apply on another thread), so it works as a true panic button
/// to force the display back to neutral immediately. It never turns anything
/// on, so pressing it twice by mistake is harmless.
///
/// Ctrl+Alt+End turns the app back on. Ctrl+Alt+Page Down switches to the next preset.
/// </summary>
internal sealed class HotkeyWindow : Form
{
    private const int TurnOffHotkeyId = 0xB00; // arbitrary app-unique id
    private const int NextPresetHotkeyId = 0xB01;
    private const int TurnOnHotkeyId = 0xB02;

    public event Action? TurnOffPressed;
    public event Action? TurnOnPressed;
    public event Action? NextPresetPressed;

    public HotkeyWindow()
    {
        // Keep this window fully invisible: no taskbar entry, no border, 0 size.
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        Opacity = 0;
        Width = 0;
        Height = 0;
        StartPosition = FormStartPosition.Manual;
        Location = new System.Drawing.Point(-2000, -2000);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        bool registered = NativeMethods.RegisterHotKey(
            Handle, TurnOffHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
            NativeMethods.VK_HOME);

        Logger.Log(registered
            ? "Off hotkey (Ctrl+Alt+Home) registered successfully."
            : $"WARNING: Failed to register the off hotkey, Ctrl+Alt+Home (Win32 error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}). " +
              "It may already be bound by another app. The tray menu's 'Turn off' still works.");

        bool onRegistered = NativeMethods.RegisterHotKey(
            Handle, TurnOnHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
            NativeMethods.VK_END);

        Logger.Log(onRegistered
            ? "On hotkey (Ctrl+Alt+End) registered successfully."
            : "Could not register the on hotkey (Ctrl+Alt+End). Another app may be using it; the tray menu still works.");

        bool presetRegistered = NativeMethods.RegisterHotKey(
            Handle, NextPresetHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
            NativeMethods.VK_NEXT);

        Logger.Log(presetRegistered
            ? "Preset hotkey (Ctrl+Alt+Page Down) registered successfully."
            : "Could not register the preset hotkey (Ctrl+Alt+Page Down). Another app may be using it; the tray menu still works.");
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == TurnOffHotkeyId)
        {
            Logger.Log("Off hotkey pressed.");
            TurnOffPressed?.Invoke();
        }
        else if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == TurnOnHotkeyId)
        {
            Logger.Log("On hotkey pressed.");
            TurnOnPressed?.Invoke();
        }
        else if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == NextPresetHotkeyId)
        {
            NextPresetPressed?.Invoke();
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        NativeMethods.UnregisterHotKey(Handle, TurnOffHotkeyId);
        NativeMethods.UnregisterHotKey(Handle, TurnOnHotkeyId);
        NativeMethods.UnregisterHotKey(Handle, NextPresetHotkeyId);
        base.Dispose(disposing);
    }
}
