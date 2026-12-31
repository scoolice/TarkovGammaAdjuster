using System.Runtime.InteropServices;

namespace TarkovGammaAdjuster;

/// <summary>
/// An invisible window whose only job is to own the global hotkey registrations.
/// RegisterHotKey delivers WM_HOTKEY to a specific window's message queue, so
/// we need *some* window handle to receive it — this one never shows on
/// screen or in the taskbar.
///
/// The off key fires regardless of what else the app is doing (even mid-apply on
/// another thread), so it works as a true panic button to force the display back
/// to neutral immediately. It never turns anything on, so pressing it twice by
/// mistake is harmless. It can be moved to other keys but is never left without
/// one: a new key is registered before the old one is let go.
/// </summary>
internal sealed class HotkeyWindow : Form
{
    public delegate bool RegisterCall(nint window, int id, uint modifiers, uint key);

    private readonly RegisterCall _register;
    private readonly Action<nint, int> _unregister;
    private readonly Dictionary<HotkeyAction, (int Id, Keys Keys)> _active = new();
    private int _nextId = 0xB00; // arbitrary; every registration gets a new one

    public event Action<HotkeyAction>? Pressed;

    public HotkeyWindow() : this(NativeMethods.RegisterHotKey, (window, id) => NativeMethods.UnregisterHotKey(window, id)) { }

    /// <summary>For tests, which must not take over real keys.</summary>
    internal HotkeyWindow(RegisterCall register, Action<nint, int> unregister)
    {
        _register = register;
        _unregister = unregister;

        // Keep this window fully invisible: no taskbar entry, no border, 0 size.
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        Opacity = 0;
        Width = 0;
        Height = 0;
        StartPosition = FormStartPosition.Manual;
        Location = new System.Drawing.Point(-2000, -2000);
    }

    /// <summary>The keys that work right now, None if there are none.</summary>
    public Keys GetKeys(HotkeyAction action) => _active.TryGetValue(action, out var hotkey) ? hotkey.Keys : Keys.None;

    /// <summary>
    /// Uses all the keys from config.json. The off key goes first and falls back to
    /// Ctrl+Alt+Home. Returns false if the off key isn't the one asked for.
    /// </summary>
    public bool UseAll(HotkeySettings settings)
    {
        foreach (var action in _active.Keys.ToList()) Remove(action);

        bool offKeyAsAsked = true;
        foreach (var action in Enum.GetValues<HotkeyAction>()) // TurnOff is the first
        {
            string? text = settings.Get(action);
            string? problem = Hotkey.TryParse(text, out var keys) ? TrySet(action, keys) : "not understood";
            if (problem != null)
            {
                Logger.Log($"WARNING: can't use '{text}' for '{Hotkey.Describe(action)}': {problem}");
                if (action == HotkeyAction.TurnOff)
                {
                    offKeyAsAsked = false;
                    TrySet(action, Hotkey.DefaultTurnOff);
                }
            }
            Logger.Log($"Hotkey for '{Hotkey.Describe(action)}': {(GetKeys(action) == Keys.None ? "none, use the tray menu" : Hotkey.ToText(GetKeys(action)))}.");
        }
        return offKeyAsAsked;
    }

    /// <summary>
    /// Changes one action's keys; None removes them. Returns why not, or null if it
    /// worked. If it didn't, the old keys still work.
    /// </summary>
    public string? TrySet(HotkeyAction action, Keys keys)
    {
        if (Hotkey.FindProblem(action, keys) is { } problem) return problem;
        if (keys == GetKeys(action)) return null;
        if (keys == Keys.None)
        {
            Remove(action);
            return null;
        }
        foreach (var (other, hotkey) in _active)
        {
            if (hotkey.Keys == keys) return $"{Hotkey.ToText(keys)} is already used for '{Hotkey.Describe(other)}'.";
        }

        uint modifiers = (keys.HasFlag(Keys.Control) ? NativeMethods.MOD_CONTROL : 0) |
                         (keys.HasFlag(Keys.Alt) ? NativeMethods.MOD_ALT : 0) |
                         (keys.HasFlag(Keys.Shift) ? NativeMethods.MOD_SHIFT : 0) |
                         // Holding the off key keeps asking for the restore; the others count once.
                         (action == HotkeyAction.TurnOff ? 0 : NativeMethods.MOD_NOREPEAT);
        int id = _nextId++;
        if (!_register(Handle, id, modifiers, (uint)(keys & Keys.KeyCode)))
        {
            Logger.Log($"Windows refused {Hotkey.ToText(keys)} (Win32 error {Marshal.GetLastWin32Error()}).");
            return $"{Hotkey.ToText(keys)} is taken by another program.";
        }
        Remove(action);
        _active[action] = (id, keys);
        return null;
    }

    private void Remove(HotkeyAction action)
    {
        if (_active.Remove(action, out var old)) _unregister(Handle, old.Id);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            foreach (var (action, hotkey) in _active)
            {
                if (hotkey.Id != id) continue;
                Logger.Log($"Hotkey pressed: {Hotkey.Describe(action)}.");
                Pressed?.Invoke(action);
                break; // the handler may have changed the list
            }
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var action in _active.Keys.ToList()) Remove(action);
        base.Dispose(disposing);
    }
}
