using System.Runtime.InteropServices;

namespace TarkovGammaAdjuster;

/// <summary>
/// DeviceName is what the gamma API needs ("\\.\DISPLAY1") but can change after a
/// driver reset. MonitorId identifies the physical monitor on its connector.
/// </summary>
internal sealed record DisplayTarget(string DeviceName, string MonitorId);

internal static class DisplayHelper
{
    /// <summary>Every display that's part of the desktop right now.</summary>
    public static IReadOnlyList<DisplayTarget> ListActive() =>
        Enumerate(null, 0).Where(IsActive).Select(a => new DisplayTarget(a.DeviceName, GetMonitorId(a.DeviceName))).ToList();

    /// <summary>
    /// The current primary display, or null if there is none right now. Never
    /// falls back to the generic "DISPLAY" name, which was in use when the
    /// original blackout happened.
    /// </summary>
    public static DisplayTarget? FindPrimary()
    {
        foreach (var adapter in Enumerate(null, 0))
        {
            if (IsActive(adapter) && (adapter.StateFlags & NativeMethods.DisplayDeviceStateFlags.PrimaryDevice) != 0)
                return new DisplayTarget(adapter.DeviceName, GetMonitorId(adapter.DeviceName));
        }
        return null;
    }

    /// <summary>
    /// The display a window is on (the one holding most of it), or null if that
    /// can't be told for sure. The name Windows gives is checked against the
    /// list of active displays, so a stale or odd name is never written to.
    /// </summary>
    public static DisplayTarget? FindForWindow(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd)) return null;

        nint monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONULL);
        if (monitor == 0) return null;

        var info = new NativeMethods.MONITORINFOEX();
        info.cbSize = Marshal.SizeOf(info);
        if (!NativeMethods.GetMonitorInfo(monitor, ref info) || string.IsNullOrEmpty(info.szDevice)) return null;

        foreach (var adapter in Enumerate(null, 0))
        {
            if (IsActive(adapter) && string.Equals(adapter.DeviceName, info.szDevice, StringComparison.OrdinalIgnoreCase))
                return new DisplayTarget(adapter.DeviceName, GetMonitorId(adapter.DeviceName));
        }
        return null;
    }

    public static string? FindDeviceByMonitor(string monitorId)
    {
        foreach (var adapter in Enumerate(null, 0))
        {
            if (IsActive(adapter) && GetMonitorId(adapter.DeviceName) == monitorId)
                return adapter.DeviceName;
        }
        return null;
    }

    private static string GetMonitorId(string deviceName)
    {
        foreach (var monitor in Enumerate(deviceName, NativeMethods.EDD_GET_DEVICE_INTERFACE_NAME))
        {
            if (IsActive(monitor) && !string.IsNullOrEmpty(monitor.DeviceID))
                return monitor.DeviceID;
        }
        return deviceName; // best we can do
    }

    // AttachedToDesktop for adapters has the same value as "active" for monitors.
    private static bool IsActive(NativeMethods.DISPLAY_DEVICE device) =>
        (device.StateFlags & NativeMethods.DisplayDeviceStateFlags.AttachedToDesktop) != 0;

    private static IEnumerable<NativeMethods.DISPLAY_DEVICE> Enumerate(string? parent, uint flags)
    {
        for (uint i = 0; i < 32; i++)
        {
            var device = new NativeMethods.DISPLAY_DEVICE();
            device.cb = Marshal.SizeOf(device);
            if (!NativeMethods.EnumDisplayDevices(parent, i, ref device, flags)) yield break;
            yield return device;
        }
    }
}
