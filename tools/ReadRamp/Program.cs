// Reads a display's current gamma ramp (the primary unless one is named), prints a summary and appends
// the full ramp to ramps.csv. Used to measure what the NVIDIA Control Panel
// sliders really do.
//
// Read-only on purpose: SetDeviceGammaRamp is not even declared here.
//
// Usage: ReadRamp "gamma 1.6" [path to ramps.csv] [display name, e.g. \\.\DISPLAY2]
// Run it with "list" as the only argument to see the display names.

using System.Diagnostics;
using System.Runtime.InteropServices;

string label = args.Length > 0 ? args[0] : "unlabeled";
string csvPath = args.Length > 1 ? args[1] : "ramps.csv";

if (Process.GetProcessesByName("TarkovGammaAdjuster").Length > 0 ||
    Process.GetProcessesByName("TarkovGammaAdjusterV2").Length > 0) // its name before 1.0
    Console.WriteLine("WARNING: the tray app is running and may overwrite the NVIDIA sliders. Exit it before measuring.");

if (args is ["list"])
{
    foreach (var screen in Screen.AllScreens)
        Console.WriteLine($"{screen.DeviceName}{(screen.Primary ? "  (primary)" : "")}  {screen.Bounds.Width}x{screen.Bounds.Height}");
    return 0;
}

string? device = args.Length > 2 ? args[2] : Screen.PrimaryScreen?.DeviceName;
if (device == null)
{
    Console.WriteLine("No primary display found.");
    return 1;
}
if (!Screen.AllScreens.Any(s => string.Equals(s.DeviceName, device, StringComparison.OrdinalIgnoreCase)))
{
    Console.WriteLine($"{device} is not an active display. Run ReadRamp list to see the names.");
    return 1;
}

var ramp = new ushort[3 * 256]; // red, then green, then blue
nint hdc = Native.CreateDC(device, null, null, 0);
if (hdc == 0)
{
    Console.WriteLine($"Could not open {device}.");
    return 1;
}
try
{
    if (!Native.GetDeviceGammaRamp(hdc, ramp))
    {
        Console.WriteLine($"Could not read the gamma ramp of {device}.");
        return 1;
    }
}
finally
{
    Native.DeleteDC(hdc);
}

bool channelsEqual = Enumerable.Range(0, 256).All(i => ramp[i] == ramp[256 + i] && ramp[i] == ramp[512 + i]);
int largestChange = Enumerable.Range(0, 256).Max(i => Math.Abs(ramp[i] - i * 257));

Console.WriteLine($"{label} on {device}");
int[] levels = [0, 4, 8, 16, 32, 64, 96, 128, 160, 192, 224, 255];
Console.WriteLine("in : " + string.Join(" ", levels.Select(i => $"{i,5}")));
Console.WriteLine("out: " + string.Join(" ", levels.Select(i => $"{ramp[i] / 257.0,5:0.0}")));
Console.WriteLine($"Largest change from a plain ramp: {largestChange / 257.0:0.0} of 255. Red, green and blue equal: {channelsEqual}");

if (!File.Exists(csvPath))
    File.WriteAllText(csvPath, "time,label,device," + string.Join(",", Enumerable.Range(0, 768).Select(i => $"{"RGB"[i / 256]}{i % 256}")) + "\n");
File.AppendAllText(csvPath, $"{DateTime.Now:s},\"{label.Replace("\"", "'")}\",{device},{string.Join(",", ramp)}\n");
return 0;

internal static class Native
{
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern nint CreateDC(string driver, string? device, string? output, nint initData);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    public static extern bool GetDeviceGammaRamp(nint hdc, [Out] ushort[] ramp);
}
