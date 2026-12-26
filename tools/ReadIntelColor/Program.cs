// Asks Intel's graphics driver, through the Intel Graphics Control Library
// (ControlLib.dll), which displays it drives and what color controls each one
// offers, especially the 3x3 color matrix that saturation (vibrance) needs.
//
// Read-only on purpose: ctlPixelTransformationSetConfig is never looked up, so
// this can't change anything. Struct layouts are copied from Intel's igcl_api.h
// (github.com/intel/drivers.gpu.control-library, "v1-r1", impl version 1.1).
//
// Usage: ReadIntelColor [path to a specific ControlLib.dll]

using System.Runtime.InteropServices;
using Igcl;

const int Success = 0;

// Sizes worked out by hand from the C header with normal MSVC alignment. If
// C# lays a struct out differently, stop before handing it to the driver.
var expected = new (string Name, int Actual, int Expected)[]
{
    ("ctl_init_args_t", sizeof_<InitArgs>(), 36),
    ("ctl_device_adapter_properties_t", sizeof_<AdapterProperties>(), 320),
    ("ctl_display_properties_t", sizeof_<DisplayProperties>(), 200),
    ("ctl_pixtx_block_config_t", sizeof_<BlockConfig>(), 144),
    ("ctl_pixtx_pipe_get_config_t", sizeof_<PipeGetConfig>(), 272),
};
foreach (var (name, actual, want) in expected)
{
    if (actual != want)
    {
        Console.WriteLine($"Layout check failed: {name} is {actual} bytes here, expected {want}. Not calling the driver.");
        return 1;
    }
}

string libPath = args.Length > 0 ? args[0] : "ControlLib.dll";
nint lib = NativeLibrary.TryLoad(libPath, out var h) ? h : 0;
Console.WriteLine($"Library: {libPath}");
if (lib == 0)
{
    Console.WriteLine("ControlLib.dll not found: this Intel driver has no control library.");
    return 1;
}

T? Get<T>(string name) where T : Delegate =>
    NativeLibrary.TryGetExport(lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

var init = Get<InitFn>("ctlInit");
var close = Get<CloseFn>("ctlClose");
var enumDevices = Get<EnumFn>("ctlEnumerateDevices");
var getAdapter = Get<GetAdapterFn>("ctlGetDeviceProperties");
var enumOutputs = Get<EnumFn>("ctlEnumerateDisplayOutputs");
var getDisplay = Get<GetDisplayFn>("ctlGetDisplayProperties");
var getPixTx = Get<GetPixTxFn>("ctlPixelTransformationGetConfig");
if (init == null || close == null || enumDevices == null || getAdapter == null ||
    enumOutputs == null || getDisplay == null || getPixTx == null)
{
    Console.WriteLine("ControlLib.dll is missing a needed function.");
    return 1;
}

var windowsDisplays = WindowsDisplays.List();
Console.WriteLine("Windows displays (adapter LUID / target id -> name):");
foreach (var d in windowsDisplays)
    Console.WriteLine($"  {d.AdapterLuid:X16} / {d.TargetId} -> {d.GdiName}");

// Try the header's version (1.1) first, then 1.0 for older drivers.
InitArgs initArgs = default;
nint api = 0;
int r = -1;
foreach (uint minor in new uint[] { 1, 0 })
{
    initArgs = new InitArgs { Size = (uint)sizeof_<InitArgs>(), AppVersion = (1u << 16) | minor }; // CTL_MAKE_VERSION(1, minor)
    r = init(ref initArgs, out api);
    Console.WriteLine($"ctlInit asking for API 1.{minor}: {Result(r)}.");
    if (r == Success) break;
}
if (r != Success)
{
    Console.WriteLine($"ctlInit failed: {Result(r)}.");
    return 1;
}
Console.WriteLine($"Control library started. Driver supports API version {initArgs.SupportedVersion >> 16}.{initArgs.SupportedVersion & 0xFFFF}.");

try
{
    uint deviceCount = 0;
    r = enumDevices(api, ref deviceCount, null);
    if (r != Success || deviceCount == 0)
    {
        Console.WriteLine($"No Intel graphics devices found ({Result(r)}, count {deviceCount}).");
        return 1;
    }
    var devices = new nint[deviceCount];
    r = enumDevices(api, ref deviceCount, devices);
    if (r != Success) { Console.WriteLine($"Listing devices failed: {Result(r)}."); return 1; }

    foreach (var device in devices)
    {
        long luid;
        string adapterName;
        unsafe
        {
            long* luidBuffer = stackalloc long[1]; // the adapter's Windows LUID is written here
            *luidBuffer = 0;
            var props = new AdapterProperties { Size = (uint)sizeof_<AdapterProperties>(), pDeviceID = (nint)luidBuffer, device_id_size = 8 };
            r = getAdapter(device, ref props);
            luid = *luidBuffer;
            adapterName = r == Success ? Marshal.PtrToStringAnsi((nint)props.name) ?? "?" : $"(properties failed: {Result(r)})";
        }
        Console.WriteLine($"\nAdapter: {adapterName}, LUID {luid:X16}");

        uint outputCount = 0;
        r = enumOutputs(device, ref outputCount, null);
        if (r != Success) { Console.WriteLine($"  Listing displays failed: {Result(r)}."); continue; }
        var outputs = new nint[outputCount];
        if (outputCount > 0) enumOutputs(device, ref outputCount, outputs);

        for (int i = 0; i < outputs.Length; i++)
        {
            var dp = new DisplayProperties { Size = (uint)sizeof_<DisplayProperties>() };
            r = getDisplay(outputs[i], ref dp);
            if (r != Success) { Console.WriteLine($"  Output {i}: properties failed: {Result(r)}."); continue; }

            bool active = (dp.DisplayConfigFlags & 1) != 0, attached = (dp.DisplayConfigFlags & 2) != 0;
            if (!attached) continue; // an unused connector

            var match = windowsDisplays.FirstOrDefault(d => d.AdapterLuid == luid && d.TargetId == dp.WindowsDisplayEncoderID);
            Console.WriteLine($"  Output {i}: type {OutputType(dp.Type)}, active {active}, " +
                              $"{dp.HActive}x{dp.VActive}, encoder id {dp.WindowsDisplayEncoderID} -> " +
                              $"{match?.GdiName ?? "no Windows display with this id"}");
            if (!active) continue;

            ReadColorBlocks(outputs[i]);
        }
    }
}
finally
{
    close(api);
}
return 0;

void ReadColorBlocks(nint output)
{
    var caps = new PipeGetConfig { Size = (uint)sizeof_<PipeGetConfig>(), QueryType = 0 /* CAPABILITY */ };
    int r = getPixTx(output, ref caps);
    if (r != Success) { Console.WriteLine($"    Color pipeline: not available ({Result(r)})."); return; }
    Console.WriteLine($"    Color pipeline: {caps.NumBlocks} block(s).");
    if (caps.NumBlocks == 0 || caps.NumBlocks > 32) return;

    // Second call with room for the blocks, zeroed like Intel's sample does.
    var blocks = new BlockConfig[caps.NumBlocks];
    unsafe
    {
        fixed (BlockConfig* p = blocks)
        {
            caps.pBlockConfigs = (nint)p;
            r = getPixTx(output, ref caps);
            caps.pBlockConfigs = 0;
        }
    }
    if (r != Success) { Console.WriteLine($"    Reading block details failed: {Result(r)}."); return; }

    foreach (var b in blocks)
    {
        string detail = b.BlockType switch
        {
            1 => $"1D LUT, {b.Lut1D_NumSamplesPerChannel} samples x {b.Lut1D_NumChannels} channels",
            2 => $"3D LUT, {b.Lut3D_NumSamplesPerChannel} samples per channel",
            3 => "3x3 color matrix (what saturation uses)",
            4 => "3x3 color matrix with offsets",
            _ => $"unknown type {b.BlockType}",
        };
        Console.WriteLine($"    Block id {b.BlockId}: {detail}");

        if (b.BlockType is 3 or 4) ReadCurrentMatrix(output, b);
    }
}

void ReadCurrentMatrix(nint output, BlockConfig capability)
{
    var block = new BlockConfig { Size = (uint)sizeof_<BlockConfig>(), BlockId = capability.BlockId, BlockType = capability.BlockType };
    block.Matrix_Size = 128; // sizeof(ctl_pixtx_matrix_config_t)
    var query = new PipeGetConfig { Size = (uint)sizeof_<PipeGetConfig>(), QueryType = 1 /* CURRENT */, NumBlocks = 1 };
    int r;
    unsafe
    {
        query.pBlockConfigs = (nint)(&block);
        r = getPixTx(output, ref query);
        query.pBlockConfigs = 0;
    }
    if (r != Success) { Console.WriteLine($"      Current matrix: can't be read ({Result(r)}). The app would have to remember what it set."); return; }

    unsafe
    {
        Console.WriteLine("      Current matrix:");
        for (int row = 0; row < 3; row++)
            Console.WriteLine($"        {block.Matrix[row * 3],8:0.0000} {block.Matrix[row * 3 + 1],8:0.0000} {block.Matrix[row * 3 + 2],8:0.0000}");
        bool identity = true;
        for (int k = 0; k < 9; k++) identity &= Math.Abs(block.Matrix[k] - (k % 4 == 0 ? 1 : 0)) < 1e-6;
        Console.WriteLine($"      {(identity ? "Identity: no saturation change right now." : "Not identity: something (Intel's control panel?) has already changed colors.")}");
    }
}

static int sizeof_<T>() where T : unmanaged { unsafe { return sizeof(T); } }

static string OutputType(uint t) => t switch { 1 => "DisplayPort", 2 => "HDMI", 3 => "DVI", 4 => "MIPI (built-in panel)", 5 => "VGA", _ => $"#{t}" };

static string Result(int r) => (uint)r switch
{
    0x00000000 => "success",
    0x40000001 => "not initialized",
    0x40000006 => "insufficient permissions",
    0x40000009 => "unsupported version",
    0x4000000a => "unsupported feature",
    0x4000000b => "invalid argument",
    0x4000000f => "invalid size",
    0x40000015 => "not implemented",
    0x48000007 => "invalid query type",
    0x4800000a => "invalid block id",
    0x4800000d => "not enough block memory",
    _ => $"0x{r:X8}",
};

namespace Igcl
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn(ref InitArgs args, out nint api);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CloseFn(nint api);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn(nint parent, ref uint count, [In, Out] nint[]? handles);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetAdapterFn(nint device, ref AdapterProperties props);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetDisplayFn(nint output, ref DisplayProperties props);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetPixTxFn(nint output, ref PipeGetConfig config);

    [StructLayout(LayoutKind.Sequential)]
    struct InitArgs // ctl_init_args_t
    {
        public uint Size; public byte Version;
        public uint AppVersion; public uint Flags; public uint SupportedVersion;
        public uint Uid1; public ushort Uid2; public ushort Uid3; public uint Uid4a, Uid4b; // ctl_application_id_t (Data4 is uint8_t[8], 4-byte aligned), all zero
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct AdapterProperties // ctl_device_adapter_properties_t
    {
        public uint Size; public byte Version;
        public nint pDeviceID; public uint device_id_size; public uint device_type; public uint supported_subfunction_flags;
        public ulong driver_version;
        public ulong fw_major, fw_minor, fw_build;
        public uint pci_vendor_id, pci_device_id, rev_id, num_eus_per_sub_slice, num_sub_slices_per_slice, num_slices;
        public fixed byte name[100];
        public uint graphics_adapter_properties; public uint Frequency;
        public ushort pci_subsys_id, pci_subsys_vendor_id;
        public byte bus, device, function;
        public uint num_xe_cores;
        public fixed byte reserved[108];
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct DisplayProperties // ctl_display_properties_t
    {
        public uint Size; public byte Version;
        // ctl_os_display_encoder_identifier_t: a union of a uint and { void*, uint }.
        public uint WindowsDisplayEncoderID; private uint _unionRest1; private ulong _unionRest2;
        public uint Type, AttachedDisplayMuxType, ProtocolConverterOutput;
        public byte SpecMajor, SpecMinor, SpecRevision;
        public uint SupportedOutputBPCFlags, ProtocolConverterType, DisplayConfigFlags;
        public uint FeatureEnabledFlags, FeatureSupportedFlags, AdvancedFeatureEnabledFlags, AdvancedFeatureSupportedFlags;
        // ctl_display_timing_t
        public uint TimingSize; public byte TimingVersion; public ulong PixelClock;
        public uint HActive, VActive, HTotal, VTotal, HBlank, VBlank, HSync, VSync;
        public float RefreshRate; public uint SignalStandard; public byte VicId;
        public fixed uint ReservedFields[16];
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    unsafe struct BlockConfig // ctl_pixtx_block_config_t; Config union starts at 16
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public uint BlockId;
        [FieldOffset(12)] public uint BlockType;
        // ctl_pixtx_1dlut_config_t
        [FieldOffset(16 + 12)] public uint Lut1D_NumSamplesPerChannel;
        [FieldOffset(16 + 16)] public uint Lut1D_NumChannels;
        // ctl_pixtx_3dlut_config_t
        [FieldOffset(16 + 8)] public uint Lut3D_NumSamplesPerChannel;
        // ctl_pixtx_matrix_config_t: PreOffsets[3] at 8, PostOffsets[3] at 32, Matrix[3][3] at 56
        [FieldOffset(16 + 0)] public uint Matrix_Size;
        [FieldOffset(16 + 56)] public fixed double Matrix[9];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PixelFormat // ctl_pixtx_pixel_format_t, 120 bytes
    {
        public uint Size; public byte Version; public uint BitsPerColor; public byte IsFloat;
        public uint EncodingType, ColorSpace, ColorModel;
        public uint PrimSize; public byte PrimVersion;
        public double xR, yR, xG, yG, xB, yB, xW, yW;
        public double MaxBrightness, MinBrightness;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PipeGetConfig // ctl_pixtx_pipe_get_config_t
    {
        public uint Size; public byte Version; public uint QueryType;
        public PixelFormat InputPixelFormat, OutputPixelFormat;
        public uint NumBlocks; public nint pBlockConfigs;
    }

    /// <summary>Windows' own list of active displays, to turn Intel's ids into \\.\DISPLAYn names.</summary>
    static class WindowsDisplays
    {
        public sealed record Entry(long AdapterLuid, uint TargetId, string GdiName);

        public static List<Entry> List()
        {
            var list = new List<Entry>();
            if (GetDisplayConfigBufferSizes(2 /* QDC_ONLY_ACTIVE_PATHS */, out uint pathCount, out uint modeCount) != 0) return list;
            var paths = new PathInfo[pathCount];
            var modes = new byte[modeCount * 64];
            if (QueryDisplayConfig(2, ref pathCount, paths, ref modeCount, modes, 0) != 0) return list;
            for (int i = 0; i < pathCount; i++)
            {
                var name = new SourceName { Type = 1 /* GET_SOURCE_NAME */, Size = 84, AdapterLow = paths[i].SourceAdapterLow, AdapterHigh = paths[i].SourceAdapterHigh, Id = paths[i].SourceId };
                string gdi = DisplayConfigGetDeviceInfo(ref name) == 0 ? name.GdiName : "?";
                long luid = ((long)paths[i].TargetAdapterHigh << 32) | paths[i].TargetAdapterLow;
                list.Add(new Entry(luid, paths[i].TargetId, gdi));
            }
            return list;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PathInfo // DISPLAYCONFIG_PATH_INFO, 72 bytes
        {
            public uint SourceAdapterLow; public int SourceAdapterHigh; public uint SourceId, SourceModeIdx, SourceFlags;
            public uint TargetAdapterLow; public int TargetAdapterHigh; public uint TargetId, TargetModeIdx;
            public uint OutputTechnology, Rotation, Scaling, RefreshNum, RefreshDen, ScanLineOrdering, TargetAvailable, TargetFlags;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SourceName // DISPLAYCONFIG_SOURCE_DEVICE_NAME, 84 bytes
        {
            public uint Type; public uint Size; public uint AdapterLow; public int AdapterHigh; public uint Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
        }

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths, ref uint modeCount, [Out] byte[] modes, nint topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName request);
    }
}
