// Tries changing NVIDIA digital vibrance on the main monitor for a few seconds,
// then puts back the level that was there before. Other monitors are not touched.
//
// It puts the level back when the time is up, on Ctrl+C, and when the window is
// closed. If the program is killed outright it can't, so it prints the old level
// first: set "Digital vibrance" to that in NVIDIA Control Panel.
//
// Usage: TryVibrance [level, default 80] [seconds, default 5]
//        TryVibrance check     (only reads; changes nothing)

using System.Runtime.InteropServices;
using System.Text;

// NVAPI exports only nvapi_QueryInterface; everything else is looked up by ID.
// The vibrance functions are not officially documented. These IDs and the struct
// below are the same in jNizM/NVIDIA_NvAPI, NvAPIWrapper and nmgwddj/nvapi-example.
const uint IdInitialize = 0x0150E828;
const uint IdUnload = 0xD22BDD7E;
const uint IdEnumNvidiaDisplayHandle = 0x9ABDD40D;
const uint IdGetAssociatedNvidiaDisplayName = 0x22A78B05;
const uint IdGetDVCInfoEx = 0x0E45002D;
const uint IdSetDVCLevelEx = 0x4A82C2B1;
const uint IdGetErrorMessage = 0x6C2D048C;
const int NvapiOk = 0;

bool checkOnly = args.Length > 0 && args[0] == "check";
int wanted = 80, seconds = 5;
if (!checkOnly && ((args.Length > 0 && !int.TryParse(args[0], out wanted)) ||
                   (args.Length > 1 && !int.TryParse(args[1], out seconds))))
{
    Console.WriteLine("Usage: TryVibrance [level] [seconds]   or   TryVibrance check");
    return 1;
}
seconds = Math.Clamp(seconds, 1, 30);

if (!NativeLibrary.TryLoad("nvapi64.dll", out nint lib) ||
    !NativeLibrary.TryGetExport(lib, "nvapi_QueryInterface", out nint queryPtr))
{
    Console.WriteLine("No usable NVIDIA driver here, so no vibrance control.");
    return 1;
}
var queryInterface = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(queryPtr);

T? Get<T>(uint id) where T : Delegate
{
    nint p = queryInterface(id);
    return p == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
}

var initialize = Get<NoArgFn>(IdInitialize);
var unload = Get<NoArgFn>(IdUnload);
var enumDisplays = Get<EnumDisplayFn>(IdEnumNvidiaDisplayHandle);
var getName = Get<GetNameFn>(IdGetAssociatedNvidiaDisplayName);
var getInfo = Get<DvcInfoExFn>(IdGetDVCInfoEx);
var setLevel = Get<DvcInfoExFn>(IdSetDVCLevelEx);
var getError = Get<GetErrorFn>(IdGetErrorMessage);

if (initialize == null || enumDisplays == null || getName == null || getInfo == null || setLevel == null)
{
    Console.WriteLine("This driver doesn't offer the functions needed. Nothing was changed.");
    return 1;
}

string Describe(int status)
{
    var text = new StringBuilder(64);
    getError?.Invoke(status, text);
    return $"status {status} {text}";
}

int init = initialize();
if (init != NvapiOk)
{
    Console.WriteLine($"NVAPI didn't start: {Describe(init)}. Nothing was changed.");
    return 1;
}

// Never fall back to "the first display": if the main monitor can't be matched
// by name, stop.
string? mainName = Screen.PrimaryScreen?.DeviceName;
nint display = 0;
for (uint i = 0; i < 16 && enumDisplays(i, out nint candidate) == NvapiOk; i++)
{
    var buffer = new byte[64];
    if (getName(candidate, buffer) == NvapiOk &&
        Encoding.ASCII.GetString(buffer).TrimEnd('\0') == mainName) display = candidate;
}
if (mainName == null || display == 0)
{
    Console.WriteLine($"NVIDIA's driver doesn't control the main monitor ({mainName ?? "none found"}). Nothing was changed.");
    unload?.Invoke();
    return 1;
}

static DvcInfoEx NewInfo() => new() { Version = (uint)Marshal.SizeOf<DvcInfoEx>() | 0x10000 };

bool TryRead(out DvcInfoEx info)
{
    info = NewInfo();
    int status = getInfo(display, 0, ref info);
    if (status != NvapiOk) Console.WriteLine($"Couldn't read vibrance: {Describe(status)}.");
    return status == NvapiOk;
}

bool Write(int level)
{
    var info = NewInfo();
    info.Current = level;
    int status = setLevel(display, 0, ref info);
    if (status != NvapiOk) Console.WriteLine($"Couldn't set vibrance to {level}: {Describe(status)}.");
    return status == NvapiOk;
}

if (!TryRead(out var before) || before.Max <= before.Min || before.Current < before.Min || before.Current > before.Max)
{
    Console.WriteLine("The current level didn't read back sensibly. Nothing was changed.");
    unload?.Invoke();
    return 1;
}
Console.WriteLine($"Main monitor {mainName}: vibrance is {before.Current} (default {before.Default}, range {before.Min} to {before.Max}).");

if (checkOnly)
{
    Console.WriteLine("Check only: the set function is available. Nothing was changed.");
    unload?.Invoke();
    return 0;
}

wanted = Math.Clamp(wanted, before.Min, before.Max);
Console.WriteLine($"If anything goes wrong, set Digital vibrance back to {before.Current}% in NVIDIA Control Panel.");

var restoreLock = new object();
bool restored = false;
bool restoreOk = false;
void Restore()
{
    lock (restoreLock)
    {
        if (restored) return;
        restored = true;
        restoreOk = Write(before.Current) && TryRead(out var after) && after.Current == before.Current;
        Console.WriteLine(restoreOk
            ? $"Put back to {before.Current}, and the driver confirms it."
            : $"NOT confirmed back to {before.Current}. Please set it in NVIDIA Control Panel.");
    }
}

using var stop = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); }; // Ctrl+C ends the wait early
AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();           // closing the window

bool applied;
try
{
    applied = Write(wanted);
    if (applied)
    {
        if (TryRead(out var now)) Console.WriteLine($"Set to {wanted}; the driver reports {now.Current}. Waiting {seconds}s...");
        stop.Wait(TimeSpan.FromSeconds(seconds));
    }
}
finally
{
    Restore();
}
unload?.Invoke();
return applied && restoreOk ? 0 : 1;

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
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DvcInfoExFn(nint display, uint outputId, ref DvcInfoEx info);
[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] delegate int GetErrorFn(int status, StringBuilder text);
