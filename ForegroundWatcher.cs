using System.Diagnostics;

namespace TarkovGammaAdjuster;

/// <summary>
/// Watches for foreground-window changes via SetWinEventHook (event-driven,
/// no polling) and raises FocusChanged whenever the target process
/// gains or loses foreground focus.
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    /// <summary>
    /// Process to watch for, without ".exe". Can be changed while running (from
    /// the UI thread); takes effect on the next foreground change.
    /// </summary>
    public string TargetProcessName { get; set; }

    /// <summary>
    /// The target process's most recent foreground window, 0 if none seen yet.
    /// Used to find which monitor Tarkov is on. Read from the gamma worker
    /// thread, hence volatile.
    /// </summary>
    public nint TargetWindow => _targetWindow;
    private volatile nint _targetWindow;

    private readonly NativeMethods.WinEventDelegate _callback; // keep alive: GC won't collect a delegate passed to native code
    private nint _hook;
    private bool _isTargetFocused;
    private nint _lastWindow; // the window the current state is based on
    private nint _recheckCandidate;

    public event Action<bool>? FocusChanged; // true = target just gained focus, false = target just lost it

    public ForegroundWatcher(string targetProcessName)
    {
        TargetProcessName = targetProcessName;
        _callback = OnWinEvent; // store the delegate as a field, not a local, so it isn't GC'd
    }

    public void Start()
    {
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            0,
            _callback,
            0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);
    }

    private void OnWinEvent(nint hWinEventHook, uint eventType, nint hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd != 0) Update(hwnd, "Foreground changed");
    }

    /// <summary>
    /// Compares the last event with the window that is really in front, and
    /// corrects the state if they differ twice in a row. Needed because switching
    /// windows can end with an event for Explorer a few milliseconds after
    /// Tarkov's. Call regularly, on the UI thread.
    /// </summary>
    public void Recheck()
    {
        nint hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == 0 || hwnd == _lastWindow)
        {
            _recheckCandidate = 0;
            return;
        }
        if (hwnd != _recheckCandidate)
        {
            _recheckCandidate = hwnd; // could be mid-switch, with the event still on its way
            return;
        }
        _recheckCandidate = 0;
        Update(hwnd, "Foreground corrected");
    }

    private void Update(nint hwnd, string source)
    {
        _lastWindow = hwnd;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);

        string? processName = null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            processName = proc.ProcessName;
        }
        catch (Exception ex)
        {
            // Process may have already exited between the event firing and us querying it; ignore — but log it.
            Logger.Log($"GetProcessById({pid}) failed: {ex.Message}");
        }

        bool nowFocused = string.Equals(processName, TargetProcessName, StringComparison.OrdinalIgnoreCase);

        // Only Tarkov is named: the log may be attached to a public issue, and
        // which other programs someone uses is none of anyone's business.
        Logger.Log($"{source} -> {(nowFocused ? $"process='{processName}'" : "another program")} matchesTarget={nowFocused}");

        // Set before FocusChanged fires, so the write it triggers sees this window.
        if (nowFocused) _targetWindow = hwnd;

        if (nowFocused != _isTargetFocused)
        {
            _isTargetFocused = nowFocused;
            FocusChanged?.Invoke(nowFocused);
        }
    }

    public void Dispose()
    {
        if (_hook != 0)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = 0;
        }
    }
}
