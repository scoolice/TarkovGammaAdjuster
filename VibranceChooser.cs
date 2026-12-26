namespace TarkovGammaAdjuster;

public enum VibranceMethod
{
    Auto,    // NVIDIA where it works, otherwise Windows' color filter
    Nvidia,  // only the monitor Tarkov is on
    Windows, // any graphics chip, but every monitor at once
}

/// <summary>
/// Picks how vibrance is changed. To VibranceApplier the two ways look like
/// different monitors, so switching from one to the other restores the first,
/// and a crash leftover is repaired the way it was made.
/// </summary>
internal sealed class VibranceChooser : IVibranceDisplay
{
    private readonly IVibranceDisplay _nvidia;
    private readonly IVibranceDisplay _filter;
    private readonly Func<VibranceMethod> _method;

    // Auto's choice per monitor. Kept until restart, so a short driver problem
    // can't make the colors jump between the two.
    private readonly Dictionary<string, bool> _useNvidia = new();

    public VibranceChooser(IVibranceDisplay nvidia, IVibranceDisplay filter, Func<VibranceMethod> method)
    {
        _nvidia = nvidia;
        _filter = filter;
        _method = method;
    }

    public DisplayTarget? FindForWindow(nint hwnd)
    {
        var monitor = _nvidia.FindForWindow(hwnd);
        if (monitor == null) return null;
        return ShouldUseNvidia(monitor) ? monitor : _filter.FindForWindow(hwnd);
    }

    public string? FindDeviceByMonitor(string monitorId) =>
        _filter.FindDeviceByMonitor(monitorId) ?? _nvidia.FindDeviceByMonitor(monitorId);

    public int? Read(string deviceName) => For(deviceName).Read(deviceName);

    public bool Write(string deviceName, int level) => For(deviceName).Write(deviceName, level);

    private IVibranceDisplay For(string deviceName) =>
        deviceName == WindowsColorFilter.AllMonitors.DeviceName ? _filter : _nvidia;

    private bool ShouldUseNvidia(DisplayTarget monitor)
    {
        var method = _method();
        if (method != VibranceMethod.Auto) return method == VibranceMethod.Nvidia;

        if (!_useNvidia.TryGetValue(monitor.MonitorId, out bool use))
        {
            use = _nvidia.Read(monitor.DeviceName) != null;
            _useNvidia[monitor.MonitorId] = use;
            Logger.Log($"Vibrance on {monitor.DeviceName} uses {(use ? "NVIDIA" : "Windows' color filter, which covers all monitors")}.");
        }
        return use;
    }
}
