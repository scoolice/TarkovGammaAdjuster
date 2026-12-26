// Lists the displays NVIDIA's driver controls and prints each one's digital
// vibrance (the "Digital vibrance" slider in NVIDIA Control Panel).
//
// Read-only on purpose: the IDs of the functions that SET vibrance are not even
// in this file, so it cannot ask the driver for them.
//
// Displays driven by another GPU (for example an Intel chip running a laptop's
// built-in screen) won't be listed: NVIDIA's driver can't change those.
//
// Usage: ReadVibrance

using System.Runtime.InteropServices;
using System.Text;

// NVAPI exports only nvapi_QueryInterface. Every other function is looked up by
// its ID. IDs from jNizM/NVIDIA_NvAPI (Class_NvAPI.ahk and the nvapi-min gist).
const uint IdInitialize = 0x0150E828;
const uint IdUnload = 0xD22BDD7E;
const uint IdEnumNvidiaDisplayHandle = 0x9ABDD40D;
const uint IdGetAssociatedNvidiaDisplayName = 0x22A78B05;
const uint IdGetDVCInfo = 0x4085DE45;
const uint IdGetDVCInfoEx = 0x0E45002D;
const uint IdGetErrorMessage = 0x6C2D048C;

const int NvapiOk = 0;
const int NvapiEndEnumeration = -7;

nint lib = NativeLibrary.TryLoad("nvapi64.dll", out var h) ? h : 0;
if (lib == 0)
{
    Console.WriteLine("nvapi64.dll not found: no NVIDIA driver here, so no vibrance control.");
    return 1;
}
if (!NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out var qiPtr))
{
    Console.WriteLine("nvapi64.dll has no nvapi_QueryInterface. Unexpected driver; stopping.");
    return 1;
}
var queryInterface = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(qiPtr);

T? Get<T>(uint id) where T : Delegate
{
    nint p = queryInterface(id);
    return p == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
}

var initialize = Get<NoArgFn>(IdInitialize);
var unload = Get<NoArgFn>(IdUnload);
var enumDisplays = Get<EnumDisplayFn>(IdEnumNvidiaDisplayHandle);
var getName = Get<GetNameFn>(IdGetAssociatedNvidiaDisplayName);
var getInfo = Get<GetDvcInfoFn>(IdGetDVCInfo);
var getInfoEx = Get<GetDvcInfoExFn>(IdGetDVCInfoEx);
var getError = Get<GetErrorFn>(IdGetErrorMessage);

string Describe(int status)
{
    if (getError == null) return $"status {status}";
    var text = new StringBuilder(64);
    getError(status, text);
    return $"status {status} ({text})";
}

if (initialize == null || enumDisplays == null || getInfo == null)
{
    Console.WriteLine("This driver doesn't offer the functions needed to read vibrance.");
    return 1;
}

int init = initialize();
if (init != NvapiOk)
{
    Console.WriteLine($"NVAPI didn't start: {Describe(init)}.");
    Console.WriteLine("Usually means no NVIDIA GPU is active, or no display is connected to it.");
    return 1;
}

try
{
    Console.WriteLine("Active displays (Windows names): " +
        string.Join(", ", Screen.AllScreens.Select(s => s.DeviceName + (s.Primary ? " (primary)" : ""))));

    int found = 0;
    for (uint i = 0; i < 16; i++)
    {
        int status = enumDisplays(i, out nint display);
        if (status == NvapiEndEnumeration) break;
        if (status != NvapiOk)
        {
            Console.WriteLine($"NVIDIA display #{i}: couldn't list it: {Describe(status)}.");
            break;
        }
        found++;

        string name = "(unknown)";
        if (getName != null)
        {
            var buffer = new byte[64];
            if (getName(display, buffer) == NvapiOk)
                name = Encoding.ASCII.GetString(buffer).TrimEnd('\0');
        }

        // The "Ex" version also reports the driver default; fall back to the basic one.
        string levels;
        var ex = new DvcInfoEx { Version = (uint)Marshal.SizeOf<DvcInfoEx>() | 0x10000 };
        int exStatus = getInfoEx?.Invoke(display, 0, ref ex) ?? -1;
        if (exStatus == NvapiOk)
        {
            levels = $"current {ex.Current}, default {ex.Default}, range {ex.Min} to {ex.Max}";
        }
        else
        {
            var basic = new DvcInfo { Version = (uint)Marshal.SizeOf<DvcInfo>() | 0x10000 };
            int basicStatus = getInfo(display, 0, ref basic);
            levels = basicStatus == NvapiOk
                ? $"current {basic.Current}, range {basic.Min} to {basic.Max} (no default reported)"
                : $"vibrance not readable: {Describe(basicStatus)}";
        }

        Console.WriteLine($"NVIDIA display #{i}: {name}: {levels}");
    }

    if (found == 0)
        Console.WriteLine("NVIDIA's driver controls none of the active displays, so vibrance can't be changed on them.");
}
finally
{
    unload?.Invoke();
}
return 0;

[StructLayout(LayoutKind.Sequential)]
struct DvcInfo // NV_DISPLAY_DVC_INFO, 16 bytes
{
    public uint Version;
    public uint Current;
    public uint Min;
    public uint Max;
}

[StructLayout(LayoutKind.Sequential)]
struct DvcInfoEx // NV_DISPLAY_DVC_INFO_EX, 20 bytes
{
    public uint Version;
    public int Current;
    public int Min;
    public int Max;
    public int Default;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate nint QueryInterfaceFn(uint id);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NoArgFn();
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumDisplayFn(uint index, out nint display);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetNameFn(nint display, [Out] byte[] name);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetDvcInfoFn(nint display, uint outputId, ref DvcInfo info);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetDvcInfoExFn(nint display, uint outputId, ref DvcInfoEx info);
[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int GetErrorFn(int status, StringBuilder text);
