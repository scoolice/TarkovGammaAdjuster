namespace TarkovGammaAdjuster.Tests;

/// <summary>Three pretend monitors, D1 to D3, with the ids m1 to m3.</summary>
internal abstract class FakeMonitors
{
    public readonly Dictionary<string, string> Connected = new() { ["D1"] = "m1", ["D2"] = "m2", ["D3"] = "m3" };
    public volatile string? TarkovIsOn = "D2"; // null = can't be told
    public volatile bool Refuse;
    public readonly ManualResetEventSlim NotStuck = new(true); // Reset() makes writes hang

    public DisplayTarget? FindPrimary() => new("D2", Connected["D2"]);
    public DisplayTarget? FindForWindow(nint window) => TarkovIsOn is { } name ? new(name, Connected[name]) : null;
    public string? FindDeviceByMonitor(string id) => Connected.FirstOrDefault(m => m.Value == id).Key;
    public IReadOnlyList<DisplayTarget> ListActive() => Connected.Select(m => new DisplayTarget(m.Key, m.Value)).ToList();

    /// <summary>Waits while stuck. False if this write should be refused.</summary>
    protected bool AcceptWrite()
    {
        NotStuck.Wait();
        return !Refuse;
    }
}

internal sealed class FakeGamma : FakeMonitors, IDisplayGamma
{
    private readonly Dictionary<string, NativeMethods.RAMP> _shown = new();
    public int Writes;
    public volatile bool ReadFails; // Read returns nothing
    public readonly HashSet<string> Unreadable = new(); // these devices' Read returns nothing
    public Func<NativeMethods.RAMP, NativeMethods.RAMP>? Keeps; // what the "driver" really keeps of a write
    private readonly List<(string Device, NativeMethods.RAMP Ramp)> _log = new();
    public List<(string Device, NativeMethods.RAMP Ramp)> Log { get { lock (_log) return _log.ToList(); } } // every accepted write, in order

    public FakeGamma(Func<string, NativeMethods.RAMP> normal)
    {
        foreach (string name in Connected.Keys) _shown[name] = normal(name);
    }

    public NativeMethods.RAMP this[string device]
    {
        get { lock (_shown) return _shown[device]; }
        set { lock (_shown) _shown[device] = value; }
    }

    public NativeMethods.RAMP? Read(string device)
    {
        lock (Unreadable) if (ReadFails || Unreadable.Contains(device)) return null;
        return this[device];
    }

    public bool Write(string device, NativeMethods.RAMP ramp)
    {
        if (!AcceptWrite()) return false;
        this[device] = Keeps?.Invoke(ramp) ?? ramp;
        lock (_log) _log.Add((device, ramp));
        Interlocked.Increment(ref Writes);
        return true;
    }
}

internal sealed class FakeVibrance : FakeMonitors, IVibranceDisplay
{
    public readonly Dictionary<string, int?> Level; // null = no NVIDIA on that monitor
    public int Calls;
    public Action? OnRead;
    public Func<int, int?>? Keeps; // what the "driver" really keeps of a write; null = reads fail after it
    private readonly List<(string Device, int Level)> _log = new();
    public List<(string Device, int Level)> Log { get { lock (_log) return _log.ToList(); } } // every accepted write, in order

    public FakeVibrance(int? d1 = 50, int? d2 = 55, int? d3 = 60) =>
        Level = new() { ["D1"] = d1, ["D2"] = d2, ["D3"] = d3 };

    public bool Shows(int d1, int d2, int d3) => Level["D1"] == d1 && Level["D2"] == d2 && Level["D3"] == d3;

    public int? Read(string device)
    {
        Calls++;
        OnRead?.Invoke();
        return Level[device];
    }

    public bool Write(string device, int level)
    {
        Calls++;
        if (!AcceptWrite()) return false;
        Level[device] = Keeps != null ? Keeps(level) : level;
        lock (_log) _log.Add((device, level));
        return true;
    }
}
