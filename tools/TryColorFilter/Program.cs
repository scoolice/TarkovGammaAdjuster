// Tries Windows' full-screen color filter (Magnification API) as a saturation
// ("vibrance") control that works on any GPU, including a laptop's Intel chip.
// Windows' desktop compositor applies it to every monitor, not the driver.
//
// What it does: reads the current effect, applies a saturation boost for a few
// seconds, then removes it. With "no-reset" it exits WITHOUT removing it, to
// check that Windows drops the effect by itself when the program ends (what a
// crash would look like).
//
// Usage: TryColorFilter [saturation, default 1.3] [seconds, default 5] [no-reset]

using System.Globalization;
using System.Runtime.InteropServices;

float saturation = args.Length > 0 ? float.Parse(args[0], CultureInfo.InvariantCulture) : 1.3f;
int seconds = args.Length > 1 ? int.Parse(args[1]) : 5;
bool reset = !(args.Length > 2 && args[2] == "no-reset");

saturation = Math.Clamp(saturation, 0f, 2f);
seconds = Math.Clamp(seconds, 1, 30);

if (!Mag.MagInitialize())
{
    Console.WriteLine($"MagInitialize failed (error {Marshal.GetLastWin32Error()}).");
    return 1;
}

var current = new float[25];
Console.WriteLine(Mag.MagGetFullscreenColorEffect(current)
    ? $"Current effect: {(IsIdentity(current) ? "none (identity)" : "already changed by something else")}"
    : $"Couldn't read the current effect (error {Marshal.GetLastWin32Error()}).");

var effect = SaturationMatrix(saturation);
if (!Mag.MagSetFullscreenColorEffect(effect))
{
    Console.WriteLine($"MagSetFullscreenColorEffect failed (error {Marshal.GetLastWin32Error()}).");
    Mag.MagUninitialize();
    return 1;
}
Console.WriteLine($"Saturation {saturation} applied for {seconds}s...");
var readBack = new float[25];
if (Mag.MagGetFullscreenColorEffect(readBack))
    Console.WriteLine($"Windows reports the effect as: {(IsIdentity(readBack) ? "none (so it was NOT kept)" : $"set (red row {readBack[0]:0.000} {readBack[1]:0.000} {readBack[2]:0.000})")}");
Thread.Sleep(seconds * 1000);

if (!reset)
{
    Console.WriteLine("Exiting without removing it. Colors should return to normal as this program ends.");
    return 0;
}

bool removed = Mag.MagSetFullscreenColorEffect(SaturationMatrix(1f));
Mag.MagUninitialize();
Console.WriteLine(removed ? "Removed. Colors should be back to normal." : "Removing failed; it should still go away as this program ends.");
return 0;

// Mixes each color with its own brightness (Rec. 709 weights): 1 = unchanged,
// above 1 = more saturated, 0 = grayscale. Row-vector layout, as Windows uses:
// row i says how much of input channel i goes into each output channel.
static float[] SaturationMatrix(float s)
{
    float[] lum = [0.2126f, 0.7152f, 0.0722f];
    var m = new float[25];
    for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
            m[i * 5 + j] = (1 - s) * lum[i] + (i == j ? s : 0);
    m[3 * 5 + 3] = 1; // alpha unchanged
    m[4 * 5 + 4] = 1; // no offsets
    return m;
}

static bool IsIdentity(float[] m)
{
    for (int k = 0; k < 25; k++)
        if (Math.Abs(m[k] - (k % 6 == 0 ? 1 : 0)) > 1e-4) return false;
    return true;
}

static class Mag
{
    // MAGCOLOREFFECT is a float[5][5], passed by pointer.
    [DllImport("Magnification.dll", SetLastError = true)] public static extern bool MagInitialize();
    [DllImport("Magnification.dll", SetLastError = true)] public static extern bool MagUninitialize();
    [DllImport("Magnification.dll", SetLastError = true)] public static extern bool MagSetFullscreenColorEffect([In] float[] effect);
    [DllImport("Magnification.dll", SetLastError = true)] public static extern bool MagGetFullscreenColorEffect([Out] float[] effect);
}
