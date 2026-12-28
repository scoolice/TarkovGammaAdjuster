namespace TarkovGammaAdjuster;

/// <summary>
/// The only place that writes to the display. One background thread does all the
/// work, so two writes can never overlap or finish in the wrong order.
///
/// Callers don't pass in a ramp. They call Request ("something changed, check
/// again") and the worker asks shouldUseTarkovRamp what should be showing right
/// before it writes. If a driver call hangs, requests made meanwhile are handled
/// as soon as it returns, so a late Tarkov write is always followed by a restore.
/// </summary>
internal sealed class GammaApplier
{
    private enum Outcome { UpToDate, Written, Skipped, Failed }

    private sealed record TintedDisplay(DisplayTarget Target, NativeMethods.RAMP Neutral);

    private readonly IDisplayGamma _display;
    private readonly RampMarkerStore _markerStore;
    private readonly Func<bool> _shouldUseTarkovRamp;
    private readonly Func<nint> _tarkovWindow;
    private readonly Func<TimeSpan> _timeout;

    private readonly object _lock = new();
    // Guarded by _lock:
    private NativeMethods.RAMP _tarkovRamp;
    private long _requested;
    private long _completed;
    private bool _force;
    private string _reason = "";
    private bool _lastSucceeded;
    private long _guardId; // id of the native call in progress, 0 = none
    private long _nextGuardId;

    // Only touched by the worker thread:
    private readonly Dictionary<string, NativeMethods.RAMP> _neutralByMonitor = new();
    private RampMarker? _marker;
    private TintedDisplay? _tinted; // display that may currently show the Tarkov ramp
    private string? _lastDeviceName;
    private bool _loggedNoDisplay;
    private readonly HashSet<string> _checkedMonitors = new(); // passed the self-test this session
    private string? _failure; // why the current update failed, for the message
    private volatile bool _startupCheckPending; // set by RequestStartupCheck, cleared on pass or failure
    private bool _loggedNoDisplayToCheck;
    private System.Diagnostics.Stopwatch? _startupCheckClock; // started by the first attempt
    private readonly HashSet<string> _loggedUnreadable = new();
    private volatile bool _timedOut; // a call in this update went past the time limit (already reported)

    /// <summary>
    /// How long the startup check keeps retrying monitors it can't read yet,
    /// for example while Windows is still starting at sign-in.
    /// </summary>
    public TimeSpan StartupRetryWindow { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Reason for writes while a slider is dragged. Only the first in a row is logged.</summary>
    public const string PreviewReason = "live preview";
    private bool _loggedPreview;

    /// <summary>
    /// True while the preset editor is showing its values on screen. A monitor
    /// that can't be read then just isn't changed; with Tarkov on it, it's an error.
    /// </summary>
    public Func<bool> IsPreview { get; init; } = () => false;

    /// <summary>A call failed or timed out. Raised on a background thread.</summary>
    public event Action<string>? ApplyFailed;

    /// <summary>Every connected monitor passed the startup check. Raised on the worker thread.</summary>
    public event Action? StartupCheckPassed;

    public GammaApplier(IDisplayGamma display, RampMarkerStore markerStore,
        NativeMethods.RAMP tarkovRamp, Func<bool> shouldUseTarkovRamp, Func<nint> tarkovWindow,
        Func<TimeSpan> timeout)
    {
        _display = display;
        _markerStore = markerStore;
        _tarkovRamp = tarkovRamp;
        _shouldUseTarkovRamp = shouldUseTarkovRamp;
        _tarkovWindow = tarkovWindow;
        _timeout = timeout;
    }

    public void Start()
    {
        new Thread(WorkerLoop) { IsBackground = true, Name = "GammaRampApply" }.Start();
    }

    public void SetTarkovRamp(NativeMethods.RAMP ramp)
    {
        lock (_lock) _tarkovRamp = ramp;
    }

    /// <summary>
    /// Asks the worker to bring the display to the correct state. Never blocks.
    /// Without force, it only writes if the display doesn't already match.
    /// </summary>
    public void Request(string reason, bool force) => Enqueue(reason, force);

    /// <summary>
    /// Asks the worker to check every connected monitor before anything else:
    /// write its normal ramp back, read it again, compare. StartupCheckPassed
    /// or ApplyFailed tells the result. Also cleans up after a crash, since the
    /// normal ramp is what gets written.
    /// </summary>
    public void RequestStartupCheck()
    {
        _startupCheckPending = true;
        Enqueue("startup check", force: true);
    }

    /// <summary>Like a forced Request, but waits. Returns false on failure or timeout.</summary>
    public bool RequestAndWait(string reason, TimeSpan maxWait)
    {
        long id = Enqueue(reason, force: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        lock (_lock)
        {
            while (_completed < id)
            {
                var left = maxWait - clock.Elapsed;
                if (left <= TimeSpan.Zero) return false;
                Monitor.Wait(_lock, left);
            }
            return _lastSucceeded;
        }
    }

    private long Enqueue(string reason, bool force)
    {
        lock (_lock)
        {
            // Don't let a routine check hide the reason of a waiting forced request.
            if (force || !_force) _reason = reason;
            _force |= force;
            _requested++;
            Monitor.PulseAll(_lock);
            return _requested;
        }
    }

    private void WorkerLoop()
    {
        _marker = _markerStore.Load();

        while (true)
        {
            long id;
            bool force;
            string reason;
            lock (_lock)
            {
                while (_completed == _requested) Monitor.Wait(_lock);
                id = _requested;
                force = _force;
                reason = _reason;
                _force = false;
            }

            Outcome outcome;
            _failure = null;
            _timedOut = false;
            try
            {
                outcome = BringDisplayUpToDate(force, reason);
            }
            catch (Exception ex)
            {
                Logger.Log($"Gamma worker threw: {ex}");
                outcome = Outcome.Failed;
            }

            lock (_lock)
            {
                _completed = id;
                _lastSucceeded = outcome is Outcome.UpToDate or Outcome.Written;
                if (!_lastSucceeded && !_force)
                {
                    // The write is still owed: the next watchdog check does it.
                    _force = true;
                    _reason = $"retry of: {reason.Replace("retry of: ", "")}";
                }
                Monitor.PulseAll(_lock);
            }

            if (outcome == Outcome.Failed) RaiseFailed(_failure ?? "apply failed");
        }
    }

    private Outcome BringDisplayUpToDate(bool force, string reason)
    {
        if (_startupCheckPending)
        {
            var checkOutcome = RunStartupCheck();
            if (checkOutcome != Outcome.Written) return checkOutcome;
            force = false; // the check just wrote the normal ramps; don't write them again
        }

        // Asked on both sides, so a preview starting or ending right now counts as one.
        bool isPreview = IsPreview();
        bool useTarkov = _shouldUseTarkovRamp();
        isPreview |= IsPreview();

        // Looked up every time, because Windows can rename displays after a
        // driver reset (seen in the logs: DISPLAY1 became DISPLAY6), and Tarkov's
        // window can move to another monitor.
        var display = useTarkov ? FindTarkovDisplay() : FindDisplayToRestore();
        if (display == null)
        {
            // Happens briefly while displays are being reconfigured. Writing to a
            // guessed device is not safe, so wait for the next watchdog check.
            if (!_loggedNoDisplay)
                Logger.Log(useTarkov
                    ? "Can't tell which display Tarkov is on right now. Not writing; will check again."
                    : "No display to restore found right now. Not writing; will check again.");
            _loggedNoDisplay = true;
            return Outcome.Skipped;
        }
        _loggedNoDisplay = false;

        if (display.DeviceName != _lastDeviceName)
        {
            Logger.Log($"Target display: '{display.DeviceName}' (was '{_lastDeviceName ?? "none"}'), monitor '{display.MonitorId}'" +
                       $"{(useTarkov ? ", where Tarkov is" : "")}.");
            if (_lastDeviceName != null) force = true;
            _lastDeviceName = display.DeviceName;
        }

        // If the Tarkov ramp is on another monitor (Tarkov moved, or Windows
        // renumbered things), put that one back to normal first.
        if (!RestorePreviousMonitor(display)) return Outcome.Failed;

        var current = Guarded("ramp read", () => _display.Read(display.DeviceName));

        // Nothing of ours to undo here, and the normal ramp is unknown: writing
        // a guessed one would wipe the user's calibration.
        if (!useTarkov && current == null && _tinted == null && _marker == null &&
            !_neutralByMonitor.ContainsKey(display.MonitorId))
        {
            Logger.Log($"Could not read {display.DeviceName}, but nothing was changed there. Leaving it alone.");
            return Outcome.UpToDate;
        }

        // Tarkov's monitor must always pass the self-test, and that needs a ramp to
        // compare with. Comes before GetNeutral, which would remember a guessed
        // normal ramp that the restore would then write over the user's calibration.
        if (useTarkov && current == null && !_checkedMonitors.Contains(display.MonitorId))
        {
            if (isPreview)
            {
                if (_loggedUnreadable.Add(display.MonitorId))
                    Logger.Log($"Can't read {display.DeviceName}'s ramp, so presets aren't previewed on it.");
                return Outcome.UpToDate;
            }
            _failure = $"self-test: could not read {display.DeviceName}'s current ramp (Tarkov's monitor)";
            Logger.Log($"Self-test FAILED: {_failure}. Not changing gamma.");
            return Outcome.Failed;
        }

        var neutral = GetNeutral(display.MonitorId, current);

        // Before the first Tarkov change to a monitor this session, check that
        // its driver takes a write and keeps it. Comes after GetNeutral, so a
        // ramp left over from a crash is never mistaken for the normal one.
        if (useTarkov && !_checkedMonitors.Contains(display.MonitorId))
        {
            if (!SelfTest(display, neutral)) return Outcome.Failed;
            current = neutral; // what the self-test just put on screen
        }

        NativeMethods.RAMP target;
        lock (_lock) target = useTarkov ? _tarkovRamp : neutral;

        if (!force && current != null && GammaRampBuilder.Matches(current.Value, target))
        {
            if (!useTarkov) MarkNeutralShown();
            return Outcome.UpToDate;
        }

        if (useTarkov)
        {
            // Saved BEFORE the write, so a crash at any later point is recoverable.
            if (_marker == null || _marker.MonitorId != display.MonitorId ||
                !GammaRampBuilder.Matches(_marker.Applied, target, tolerance: 0))
            {
                _marker = new RampMarker(display.MonitorId, neutral, target, Before: current);
                _markerStore.Save(_marker);
            }
            _tinted = new TintedDisplay(display, neutral);

            // Focus may have been lost, or the kill switch pressed, since the check above.
            if (!_shouldUseTarkovRamp()) return Outcome.Skipped;
        }

        bool ok = Guarded("ramp write", () => _display.Write(display.DeviceName, target));
        if (!ok) return Outcome.Failed;

        if (reason != PreviewReason || !_loggedPreview)
            Logger.Log($"Wrote {(useTarkov ? "Tarkov" : "neutral")} ramp to {display.DeviceName} ({reason}).");
        _loggedPreview = reason == PreviewReason;
        if (!useTarkov) MarkNeutralShown();
        return Outcome.Written;
    }

    /// <summary>
    /// Writes the monitor's normal ramp back (no visible change, or a repair
    /// after a crash) and reads it again. A pass only shows that the driver
    /// responds; it can't show that stronger values are safe. Anything other
    /// than a clean pass counts as a failure, which stops the app.
    /// </summary>
    private bool SelfTest(DisplayTarget display, NativeMethods.RAMP neutral)
    {
        string where = display.DeviceName;
        bool written = Guarded("ramp write", () => _display.Write(where, neutral));
        var readBack = written && !_timedOut ? Guarded("ramp read", () => _display.Read(where)) : null;
        if (_timedOut)
        {
            _failure = $"self-test: a call to {where} timed out";
        }
        else if (!written)
        {
            _failure = $"self-test: {where} refused a write of its normal ramp";
        }
        else if (readBack == null)
        {
            _failure = $"self-test: could not read {where} back after writing its normal ramp";
        }
        else if (!GammaRampBuilder.Matches(readBack.Value, neutral))
        {
            _failure = $"self-test: {where} kept a different ramp than the one written";
        }
        else
        {
            _checkedMonitors.Add(display.MonitorId);
            Logger.Log($"Self-test passed on {where}: the display driver took the normal ramp and kept it.");
            return true;
        }

        Logger.Log($"Self-test FAILED: {_failure}. Not changing gamma.");
        return false;
    }

    /// <summary>
    /// The self-test on every connected monitor. A monitor that can't be read
    /// is never written to: it's retried for StartupRetryWindow, then skipped
    /// (it can't show Tarkov's colors either, since its first change needs a
    /// pass). A monitor that takes a write must keep it. A failure is final:
    /// the check stops there and isn't retried, so a failing display is written
    /// to only once.
    /// </summary>
    private Outcome RunStartupCheck()
    {
        _startupCheckClock ??= System.Diagnostics.Stopwatch.StartNew();
        bool stillWaiting = _startupCheckClock.Elapsed < StartupRetryWindow;

        var displays = Guarded("display lookup", _display.ListActive);
        if (_timedOut) return StopStartupCheck();
        if (displays.Count == 0)
        {
            if (stillWaiting)
            {
                // Can happen while Windows is still starting up. The watchdog asks again.
                if (!_loggedNoDisplayToCheck) Logger.Log("No monitors found for the startup check yet. Will check again.");
                _loggedNoDisplayToCheck = true;
                return Outcome.Skipped;
            }
            _failure = "self-test: no monitors found";
            Logger.Log($"Self-test FAILED: {_failure}.");
            return StopStartupCheck();
        }

        var unreadable = new List<string>();
        foreach (var display in displays)
        {
            if (_checkedMonitors.Contains(display.MonitorId)) continue;

            var current = Guarded("ramp read", () => _display.Read(display.DeviceName));
            if (_timedOut) return StopStartupCheck();
            if (current == null)
            {
                // Don't guess a normal ramp and write it over the user's calibration.
                unreadable.Add(display.DeviceName);
                if (_loggedUnreadable.Add(display.MonitorId))
                    Logger.Log($"Can't read {display.DeviceName}'s ramp. Not writing to it{(stillWaiting ? "; will check again" : "")}.");
                continue;
            }
            if (!SelfTest(display, GetNeutral(display.MonitorId, current))) return StopStartupCheck();
        }

        if (unreadable.Count > 0 && stillWaiting) return Outcome.Skipped; // the watchdog asks again
        if (_checkedMonitors.Count == 0)
        {
            _failure = "self-test: no monitor's ramp could be read";
            Logger.Log($"Self-test FAILED: {_failure}.");
            return StopStartupCheck();
        }

        _startupCheckPending = false;
        Logger.Log($"Startup check passed on {_checkedMonitors.Count} monitor(s)" +
                   (unreadable.Count > 0 ? $", skipped {string.Join(", ", unreadable)} (can't be read, so never written to)" : "") +
                   ". Changes are allowed now.");
        try
        {
            StartupCheckPassed?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Log($"StartupCheckPassed handler threw: {ex}");
        }
        return Outcome.Written;
    }

    private Outcome StopStartupCheck()
    {
        _startupCheckPending = false;
        _failure ??= "self-test: a display call timed out";
        return Outcome.Failed;
    }

    /// <summary>The display Tarkov's window is on, or null if that can't be told for sure.</summary>
    private DisplayTarget? FindTarkovDisplay()
    {
        nint window = _tarkovWindow();
        return Guarded("display lookup", () => _display.FindForWindow(window));
    }

    /// <summary>
    /// Where the normal ramp should go: the monitor that may be showing the Tarkov
    /// ramp (this session, or left over from a crash), otherwise the primary.
    /// </summary>
    private DisplayTarget? FindDisplayToRestore()
    {
        string? monitorId = _tinted?.Target.MonitorId ?? _marker?.MonitorId;
        if (monitorId != null)
        {
            string? device = Guarded("display lookup", () => _display.FindDeviceByMonitor(monitorId));
            if (device != null) return new DisplayTarget(device, monitorId);

            // Unplugged or turned off. Windows resets a monitor's ramp when it
            // comes back, so there's nothing left to restore on it.
            Logger.Log($"Monitor '{monitorId}' that had the Tarkov ramp is no longer connected. Nothing to restore there.");
            _tinted = null;
        }
        return Guarded("display lookup", _display.FindPrimary);
    }

    /// <summary>
    /// If the Tarkov ramp is showing on a different monitor than the one about to
    /// be written (Tarkov's window moved, or the displays changed), puts that
    /// monitor back to normal first.
    /// </summary>
    private bool RestorePreviousMonitor(DisplayTarget display)
    {
        if (_tinted == null || _tinted.Target.MonitorId == display.MonitorId) return true;

        var old = _tinted;
        string? oldDevice = Guarded("display lookup", () => _display.FindDeviceByMonitor(old.Target.MonitorId));
        if (oldDevice != null && oldDevice != display.DeviceName)
        {
            if (!Guarded("ramp write", () => _display.Write(oldDevice, old.Neutral))) return false;
            Logger.Log($"Tarkov ramp moved off {oldDevice}. Restored its neutral ramp.");
        }
        _tinted = null;
        return true;
    }

    /// <summary>The user's normal ramp for a monitor, captured the first time we see it.</summary>
    private NativeMethods.RAMP GetNeutral(string monitorId, NativeMethods.RAMP? current)
    {
        if (_neutralByMonitor.TryGetValue(monitorId, out var known)) return known;

        NativeMethods.RAMP neutral;
        if (current == null)
        {
            Logger.Log("Could not read the current ramp. Using a plain identity ramp as neutral.");
            neutral = GammaRampBuilder.Build(1.0, 0.0, 1.0);
        }
        else if (_marker != null && _marker.MonitorId == monitorId && _marker.IsLeftover(current.Value))
        {
            // What's on screen is our own Tarkov ramp, left over from a crash.
            // Capturing it would make it "normal", so use the saved one.
            Logger.Log("Display still shows a leftover Tarkov ramp. Using the saved neutral ramp.");
            neutral = _marker.Neutral;
        }
        else
        {
            neutral = current.Value;
        }

        _neutralByMonitor[monitorId] = neutral;
        return neutral;
    }

    private void MarkNeutralShown()
    {
        _tinted = null;
        if (_marker == null) return;
        _marker = null;
        _markerStore.Clear();
    }

    /// <summary>
    /// Runs one display call with a time limit. A stuck native call can't be
    /// stopped safely, so on timeout this reports the failure (which trips the
    /// kill switch) and the worker stays here until the call returns.
    /// </summary>
    private T Guarded<T>(string what, Func<T> nativeCall)
    {
        var timeout = _timeout();
        long id;
        lock (_lock) id = _guardId = ++_nextGuardId;

        using var timer = new System.Threading.Timer(_ =>
        {
            lock (_lock)
            {
                if (_guardId != id) return; // finished just in time
            }
            _timedOut = true;
            Logger.Log($"CRITICAL: {what} did not return within {timeout.TotalSeconds:0.#}s. Possible driver hang.");
            RaiseFailed($"{what} timed out");
        }, null, timeout, Timeout.InfiniteTimeSpan);

        try
        {
            return nativeCall();
        }
        finally
        {
            lock (_lock) _guardId = 0;
        }
    }

    private void RaiseFailed(string reason)
    {
        try
        {
            ApplyFailed?.Invoke(reason);
        }
        catch (Exception ex)
        {
            Logger.Log($"ApplyFailed handler threw: {ex}");
        }
    }
}
