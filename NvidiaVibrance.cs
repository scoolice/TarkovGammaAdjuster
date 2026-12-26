using System.Runtime.InteropServices;
using System.Text;

namespace TarkovGammaAdjuster;

/// <summary>
/// What VibranceApplier needs from the system. An interface so it can be tested
/// with fake monitors.
/// </summary>
internal interface IVibranceDisplay
{
    DisplayTarget? FindForWindow(nint hwnd);
    string? FindDeviceByMonitor(string monitorId);
    int? Read(string deviceName); // null = this monitor's vibrance can't be controlled
    bool Write(string deviceName, int level);
}

/// <summary>
/// Reads and sets NVIDIA "Digital vibrance", per monitor, on the same 0 to 100
/// scale as NVIDIA Control Panel. Monitors driven by another GPU can't be read.
///
/// The functions are not officially documented. Their IDs and the struct are the
/// same in jNizM/NVIDIA_NvAPI, NvAPIWrapper and nmgwddj/nvapi-example, and
/// tools/TryVibrance proved them on the desktop. Use from one thread only.
/// </summary>
internal sealed class NvidiaVibrance : IVibranceDisplay
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumNvidiaDisplayHandle = 0x9ABDD40D;
    private const uint IdGetAssociatedNvidiaDisplayName = 0x22A78B05;
    private const uint IdGetDVCInfoEx = 0x0E45002D;
    private const uint IdSetDVCLevelEx = 0x4A82C2B1;
    private const int NvapiOk = 0;
    private const uint MaxDisplays = 16;

    private bool _triedToLoad;
    private EnumDisplayFn? _enumDisplays;
    private GetNameFn? _getName;
    private DvcInfoExFn? _getInfo;
    private DvcInfoExFn? _setLevel;

    public DisplayTarget? FindForWindow(nint hwnd) => DisplayHelper.FindForWindow(hwnd);

    public string? FindDeviceByMonitor(string monitorId) => DisplayHelper.FindDeviceByMonitor(monitorId);

    public int? Read(string deviceName) => ReadInfo(deviceName, out _)?.Current;

    public bool Write(string deviceName, int level)
    {
        if (ReadInfo(deviceName, out nint display) is not { } info)
        {
            Logger.Log($"Vibrance on {deviceName} can't be reached right now.");
            return false;
        }

        var request = NewInfo();
        request.Current = Math.Clamp(level, info.Min, info.Max);
        int status = _setLevel!(display, 0, ref request);
        if (status != NvapiOk) Logger.Log($"Setting vibrance on {deviceName} FAILED (NVAPI status {status}).");
        return status == NvapiOk;
    }

    private DvcInfoEx? ReadInfo(string deviceName, out nint display)
    {
        display = 0;
        if (!Load()) return null;

        // Looked up every time: Windows can rename displays after a driver reset.
        display = FindDisplay(deviceName);
        if (display == 0) return null;

        var info = NewInfo();
        if (_getInfo!(display, 0, ref info) != NvapiOk) return null;
        bool sensible = info.Min < info.Max && info.Current >= info.Min && info.Current <= info.Max;
        return sensible ? info : null;
    }

    private nint FindDisplay(string deviceName)
    {
        for (uint i = 0; i < MaxDisplays && _enumDisplays!(i, out nint display) == NvapiOk; i++)
        {
            var name = new byte[64];
            if (_getName!(display, name) == NvapiOk &&
                string.Equals(Encoding.ASCII.GetString(name).TrimEnd('\0'), deviceName, StringComparison.OrdinalIgnoreCase))
                return display;
        }
        return 0;
    }

    private bool Load()
    {
        if (_triedToLoad) return _setLevel != null;
        _triedToLoad = true;

        if (!NativeLibrary.TryLoad("nvapi64.dll", out nint lib) ||
            !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out nint queryPtr))
        {
            Logger.Log("No NVIDIA driver found, so NVIDIA vibrance is not available.");
            return false;
        }

        var query = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(queryPtr);
        T? Get<T>(uint id) where T : Delegate
        {
            nint p = query(id);
            return p == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        var initialize = Get<InitializeFn>(IdInitialize);
        _enumDisplays = Get<EnumDisplayFn>(IdEnumNvidiaDisplayHandle);
        _getName = Get<GetNameFn>(IdGetAssociatedNvidiaDisplayName);
        _getInfo = Get<DvcInfoExFn>(IdGetDVCInfoEx);
        var setLevel = Get<DvcInfoExFn>(IdSetDVCLevelEx);

        if (initialize == null || _enumDisplays == null || _getName == null || _getInfo == null || setLevel == null)
        {
            Logger.Log("This NVIDIA driver has no vibrance control.");
            return false;
        }
        int status = initialize();
        if (status != NvapiOk)
        {
            Logger.Log($"NVAPI didn't start (status {status}), so NVIDIA vibrance is not available.");
            return false;
        }
        _setLevel = setLevel; // set last: means everything above worked
        return true;
    }

    private static DvcInfoEx NewInfo() => new() { Version = (uint)Marshal.SizeOf<DvcInfoEx>() | 0x10000 };

    [StructLayout(LayoutKind.Sequential)]
    private struct DvcInfoEx // NV_DISPLAY_DVC_INFO_EX, 20 bytes
    {
        public uint Version;
        public int Current;
        public int Min;
        public int Max;
        public int Default;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint QueryInterfaceFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumDisplayFn(uint index, out nint display);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetNameFn(nint display, [Out] byte[] name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DvcInfoExFn(nint display, uint outputId, ref DvcInfoEx info);
}
