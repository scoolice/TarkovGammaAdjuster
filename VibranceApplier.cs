using System.Diagnostics;
using System.Text.Json;

namespace TarkovGammaAdjuster;

/// <summary>
/// Sets Tarkov's vibrance on the monitor it is on, and puts the user's own level
/// back afterwards. Works like GammaApplier (one worker that asks what should be
/// showing right before it acts) but on its own thread, so a stuck vibrance call
/// can never hold up restoring the gamma ramp.
///
/// The user's level is read just before each change, so changing it in NVIDIA
/// Control Panel between games is respected. While nothing is changed and
/// nothing needs changing, it doesn't call the driver at all.
/// </summary>
internal sealed class VibranceApplier
{
    /// <summary>
    /// A monitor that may be showing Tarkov's vibrance, and the user's own level.
    /// Before is what was showing just before the write, which is what a crash
    /// between saving this and writing would leave on screen.
    /// </summary>
    internal sealed record Changed(string MonitorId, int Normal, int Applied, int? Before = null);

    private readonly IVibranceDisplay _display;
    private readonly string _markerPath;
    private readonly Func<int?> _wantedLevel; // null = the user's own level should show
    private readonly Func<nint> _tarkovWindow;
    private readonly Func<TimeSpan> _timeout;

    private readonly object _lock = new();
    // Guarded by _lock:
    private long _requested;
    private long _completed;
    private bool _lastSucceeded;

    // Only touched by the worker thread:
    private readonly Dictionary<string, Changed> _changed = new();
    private readonly HashSet<string> _loggedUnsupported = new();
    private readonly HashSet<string> _checkedMonitors = new(); // passed the self-test this session

    /// <summary>A change was refused. Raised on the worker thread.</summary>
    public event Action<string>? Failed;

    /// <summary>
    /// The self-test before a monitor's first change didn't pass cleanly. Treated
    /// like a stuck call: it stops the whole app. Raised on the worker thread.
    /// </summary>
    public event Action<string>? CheckFailed;

    /// <summary>A driver call is stuck. Raised on a background thread.</summary>
    public event Action<string>? TimedOut;

    public VibranceApplier(IVibranceDisplay display, string markerPath, Func<int?> wantedLevel,
        Func<nint> tarkovWindow, Func<TimeSpan> timeout)
    {
        _display = display;
        _markerPath = markerPath;
        _wantedLevel = wantedLevel;
        _tarkovWindow = tarkovWindow;
        _timeout = timeout;
    }

    public void Start() =>
        new Thread(WorkerLoop) { IsBackground = true, Name = "VibranceApply" }.Start();

    /// <summary>Asks the worker to check what should be showing. Never blocks.</summary>
    public void Request() => Enqueue();

    /// <summary>Like Request, but waits. Returns false on failure or timeout.</summary>
    public bool RequestAndWait(TimeSpan maxWait)
    {
        long id = Enqueue();
        var clock = Stopwatch.StartNew();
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

    private long Enqueue()
    {
        lock (_lock)
        {
            _requested++;
            Monitor.PulseAll(_lock);
            return _requested;
        }
    }

    private void WorkerLoop()
    {
        LoadLeftovers();
        while (true)
        {
            long id;
            lock (_lock)
            {
                while (_completed == _requested) Monitor.Wait(_lock);
                id = _requested;
            }

            bool ok;
            try
            {
                ok = BringUpToDate();
            }
            catch (Exception ex)
            {
                Logger.Log($"Vibrance worker threw: {ex}");
                ok = false;
            }

            lock (_lock)
            {
                _completed = id;
                _lastSucceeded = ok;
                Monitor.PulseAll(_lock);
            }
            if (!ok) Raise(Failed, "vibrance could not be changed");
        }
    }

    private bool BringUpToDate()
    {
        int? wanted = _wantedLevel();
        if (wanted == null) return RestoreAllExcept(null);

        var target = Guarded("display lookup", () => _display.FindForWindow(_tarkovWindow()));
        if (target == null) return true; // never guess a monitor; the next watchdog check tries again

        // If Tarkov moved, put the monitor it left back to normal first.
        if (!RestoreAllExcept(target.MonitorId)) return false;

        int? current = Guarded("vibrance read", () => _display.Read(target.DeviceName));
        if (current == null)
        {
            if (_loggedUnsupported.Add(target.MonitorId))
                Logger.Log($"Vibrance can't be controlled on {target.DeviceName}. Leaving it alone.");
            return true;
        }
        if (current == wanted) return true;

        int normal = _changed.TryGetValue(target.MonitorId, out var known) ? known.Normal : current.Value;

        if (!_checkedMonitors.Contains(target.MonitorId))
        {
            if (!SelfTest(target, normal))
            {
                // Not "return false": that would only turn vibrance off. A failed
                // self-test stops everything, and the restore follows from that.
                return true;
            }
            if (normal == wanted)
            {
                // The self-test already put the wanted level on screen (a repair
                // after a crash), so there's nothing left to undo here.
                _changed.Remove(target.MonitorId);
                SaveMarker();
                return true;
            }
        }

        // Saved BEFORE the change, so a crash at any later point is recoverable.
        _changed[target.MonitorId] = new Changed(target.MonitorId, normal, wanted.Value, current);
        SaveMarker();

        // Focus may have been lost, or the kill switch pressed, since the check
        // above. Whatever changed that also made a request, which runs next.
        if (_wantedLevel() != wanted) return true;

        if (!Guarded("vibrance write", () => _display.Write(target.DeviceName, wanted.Value))) return false;
        Logger.Log($"Set vibrance on {target.DeviceName} to {wanted} (normal is {normal}).");
        return true;
    }

    /// <summary>
    /// Sets the monitor's normal level (no visible change, or a repair after a
    /// crash) and reads it back. A pass only shows that the driver responds.
    /// </summary>
    private bool SelfTest(DisplayTarget target, int normal)
    {
        string where = target.DeviceName;
        string failure;
        if (!Guarded("vibrance write", () => _display.Write(where, normal)))
            failure = $"vibrance self-test: {where} refused its normal level ({normal})";
        else if (Guarded("vibrance read", () => _display.Read(where)) is not { } readBack)
            failure = $"vibrance self-test: could not read {where} back after setting its normal level";
        else if (readBack != normal)
            failure = $"vibrance self-test: {where} kept {readBack} instead of {normal}";
        else
        {
            _checkedMonitors.Add(target.MonitorId);
            Logger.Log($"Vibrance self-test passed on {where}: the driver took level {normal} and kept it.");
            return true;
        }

        Logger.Log($"Self-test FAILED: {failure}. Not changing vibrance.");
        Raise(CheckFailed, failure);
        return false;
    }

    private bool RestoreAllExcept(string? monitorId)
    {
        bool ok = true;
        foreach (var item in _changed.Values.Where(c => c.MonitorId != monitorId).ToList())
        {
            // Unplugged or off: it may come back still changed, so keep it on
            // the list (and in the marker file) and try again later.
            string? device = Guarded("display lookup", () => _display.FindDeviceByMonitor(item.MonitorId));
            if (device == null) continue;

            if (!Guarded("vibrance write", () => _display.Write(device, item.Normal)))
            {
                ok = false;
                continue;
            }
            Logger.Log($"Restored vibrance on {device} to {item.Normal}.");
            _changed.Remove(item.MonitorId);
            SaveMarker();
        }
        return ok;
    }

    // ---- Marker file: exists only while a monitor may be showing Tarkov's vibrance ----

    private void LoadLeftovers()
    {
        try
        {
            if (!File.Exists(_markerPath)) return;
            Logger.Log("Found a vibrance marker: the previous run did not restore vibrance everywhere.");
            foreach (var item in JsonSerializer.Deserialize<List<Changed>>(File.ReadAllText(_markerPath)) ?? [])
            {
                // Only undo our own change. If the level is something else by now,
                // the user or a restart already dealt with it.
                string? device = Guarded("display lookup", () => _display.FindDeviceByMonitor(item.MonitorId));
                int? current = device == null ? null : Guarded("vibrance read", () => _display.Read(device));
                if (current == null || current == item.Applied || current == item.Before) _changed[item.MonitorId] = item;
            }
            SaveMarker();
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not use the vibrance marker: {ex.Message}");
        }
    }

    private void SaveMarker()
    {
        try
        {
            if (_changed.Count == 0)
            {
                File.Delete(_markerPath);
                return;
            }
            // Write then rename, so a crash can't leave a half-written file.
            File.WriteAllText(_markerPath + ".tmp", JsonSerializer.Serialize(_changed.Values.ToList()));
            File.Move(_markerPath + ".tmp", _markerPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not update the vibrance marker: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs one call with a time limit. A stuck native call can't be stopped
    /// safely, so this only reports it; the worker stays here until it returns.
    /// </summary>
    private T Guarded<T>(string what, Func<T> call)
    {
        var timeout = _timeout();
        int finished = 0;
        using var timer = new System.Threading.Timer(_ =>
        {
            if (Volatile.Read(ref finished) == 1) return;
            Logger.Log($"CRITICAL: {what} did not return within {timeout.TotalSeconds:0.#}s. Possible driver hang.");
            Raise(TimedOut, $"{what} timed out");
        }, null, timeout, Timeout.InfiniteTimeSpan);

        try
        {
            return call();
        }
        finally
        {
            Volatile.Write(ref finished, 1);
        }
    }

    private static void Raise(Action<string>? handler, string reason)
    {
        try
        {
            handler?.Invoke(reason);
        }
        catch (Exception ex)
        {
            Logger.Log($"Vibrance event handler threw: {ex}");
        }
    }
}
