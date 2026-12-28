namespace TarkovGammaAdjuster;

/// <summary>
/// Builds and applies a 256-entry-per-channel gamma ramp from simple
/// Gamma / Brightness / Contrast values, the same way display-tuning
/// tools (including NVIDIA Control Panel) do it under the hood.
///
/// Conventions used here (feel free to tweak the math to taste):
///   gamma      : 0.3 - 2.8, 1.0 = neutral   (NVCP shows this as "Gamma", default 1.0)
///   brightness : -0.2 - 0.2, 0 = neutral    (NVCP "Brightness" 0-100, default 50)
///   contrast   : 0.0 - 2.0, 1.0 = neutral   (NVCP "Contrast" 0-100, default 50)
/// </summary>
internal static class GammaRampBuilder
{
    /// <summary>
    /// Largest Brightness used, in either direction. Bigger values bend the curve
    /// so far that Windows may reject it, which would trip the kill switch.
    /// </summary>
    public const double MaxBrightness = 0.2;

    private const int ShadowFadeLevels = 16; // out of 255

    public static double LimitBrightness(double brightness) =>
        Math.Clamp(brightness, -MaxBrightness, MaxBrightness);

    public static NativeMethods.RAMP Build(double gamma, double brightness, double contrast)
    {
        brightness = LimitBrightness(brightness);
        double invGamma = 1.0 / Math.Max(gamma, 0.01);
        var raw = new double[256];

        for (int i = 0; i < 256; i++)
        {
            double normalized = i / 255.0;

            // Contrast pivots around mid-gray (0.5)
            double v = (normalized - 0.5) * contrast + 0.5;

            // Brightness is a simple additive offset
            v += brightness;

            // Gamma curve
            v = Math.Pow(Math.Clamp(v, 0.0, 1.0), invGamma);

            raw[i] = v;
        }

        // Brightness lifts every level, including black, which would turn black
        // into dark gray. Take that lift back out at level 0 and fade the
        // correction away by ShadowFadeLevels, so black stays black and
        // everything above gets the full brightness.
        double blackLift = raw[0];

        var ramp = new NativeMethods.RAMP
        {
            Red = new ushort[256],
            Green = new ushort[256],
            Blue = new ushort[256]
        };

        for (int i = 0; i < 256; i++)
        {
            double fade = 1.0 - Math.Min(1.0, i / (double)ShadowFadeLevels);
            double v = raw[i] - blackLift * fade * fade;
            ushort value = (ushort)Math.Clamp(v * 65535.0, 0, 65535);
            ramp.Red[i] = value;
            ramp.Green[i] = value;
            ramp.Blue[i] = value;
        }

        return ramp;
    }

    /// <summary>
    /// Windows refuses ramps with any level more than half of full scale away from
    /// normal. This keeps a little distance from that, because a refused write
    /// trips the kill switch.
    /// </summary>
    public static bool IsWithinWindowsLimit(NativeMethods.RAMP ramp)
    {
        const int MaxDifference = 29500; // 45% of full scale
        for (int i = 0; i < 256; i++)
        {
            // Build uses the same curve for red, green and blue.
            if (Math.Abs(ramp.Red[i] - i * 257) > MaxDifference) return false;
        }
        return true;
    }

    /// <summary>
    /// Builds the ramp, or the normal one if Windows might refuse it. Returns false
    /// in that case. The preset editor already stops such values, but config.json
    /// can be edited by hand.
    /// </summary>
    public static bool TryBuildAllowed(double gamma, double brightness, double contrast, out NativeMethods.RAMP ramp)
    {
        ramp = Build(gamma, brightness, contrast);
        if (IsWithinWindowsLimit(ramp)) return true;
        ramp = Build(1.0, 0.0, 1.0);
        return false;
    }

    // What the preset editor's sliders cover. Presets outside this are pulled in.
    public const double MinGamma = 0.5, MaxGamma = 2.5, MinContrast = 0.5, MaxContrast = 1.5;

    /// <summary>True if the values are in the editor's range and Windows accepts them together.</summary>
    public static bool IsAllowed(double gamma, double brightness, double contrast) =>
        gamma is >= MinGamma and <= MaxGamma && contrast is >= MinContrast and <= MaxContrast &&
        brightness is >= -MaxBrightness and <= MaxBrightness &&
        IsWithinWindowsLimit(Build(gamma, brightness, contrast));

    /// <summary>
    /// The value closest to wanted that is still allowed, walking there from one
    /// that is, in steps of 0.01 as the sliders do.
    /// </summary>
    public static double LimitValue(double from, double wanted, Func<double, bool> isAllowed)
    {
        if (isAllowed(wanted)) return wanted;
        double step = wanted > from ? 0.01 : -0.01;
        double best = from;
        for (int i = 1; i <= 1000; i++)
        {
            double next = Math.Round(from + i * step, 2);
            if ((step > 0 ? next > wanted : next < wanted) || !isAllowed(next)) break;
            best = next;
        }
        return best;
    }

    /// <summary>
    /// The preset itself if its values are allowed. Otherwise a copy moved toward
    /// normal just far enough, keeping the proportions between the values.
    /// </summary>
    public static Preset LimitPreset(Preset preset)
    {
        var limited = preset with
        {
            Gamma = Math.Clamp(preset.Gamma, MinGamma, MaxGamma),
            Brightness = LimitBrightness(preset.Brightness),
            Contrast = Math.Clamp(preset.Contrast, MinContrast, MaxContrast),
            Vibrance = preset.Vibrance is { } level ? Math.Clamp(level, 0, 100) : null
        };
        var start = limited;
        for (int percent = 99; percent >= 0 && !IsAllowed(limited.Gamma, limited.Brightness, limited.Contrast); percent--)
        {
            double part = percent / 100.0;
            limited = start with
            {
                Gamma = Math.Round(1 + (start.Gamma - 1) * part, 2),
                Brightness = Math.Round(start.Brightness * part, 2),
                Contrast = Math.Round(1 + (start.Contrast - 1) * part, 2)
            };
        }
        return limited;
    }

    /// <summary>
    /// Compares ramps. The default tolerance (under 1% of full scale) allows for
    /// drivers that round the values they hand back.
    /// </summary>
    public static bool Matches(NativeMethods.RAMP a, NativeMethods.RAMP b, int tolerance = 512)
    {
        for (int i = 0; i < 256; i++)
        {
            if (Math.Abs(a.Red[i] - b.Red[i]) > tolerance ||
                Math.Abs(a.Green[i] - b.Green[i]) > tolerance ||
                Math.Abs(a.Blue[i] - b.Blue[i]) > tolerance)
                return false;
        }
        return true;
    }
}

/// <summary>
/// Everything that touches the real display. An interface so GammaApplier can be
/// tested with a fake display, including hangs and failures.
/// </summary>
internal interface IDisplayGamma
{
    DisplayTarget? FindPrimary();
    DisplayTarget? FindForWindow(nint hwnd);
    string? FindDeviceByMonitor(string monitorId);
    IReadOnlyList<DisplayTarget> ListActive(); // every monitor that's on, for the startup check
    NativeMethods.RAMP? Read(string deviceName); // null = could not read
    bool Write(string deviceName, NativeMethods.RAMP ramp);
}

internal sealed class Win32DisplayGamma : IDisplayGamma
{
    public DisplayTarget? FindPrimary() => DisplayHelper.FindPrimary();

    public IReadOnlyList<DisplayTarget> ListActive() => DisplayHelper.ListActive();

    public DisplayTarget? FindForWindow(nint hwnd) => DisplayHelper.FindForWindow(hwnd);

    public string? FindDeviceByMonitor(string monitorId) => DisplayHelper.FindDeviceByMonitor(monitorId);

    public NativeMethods.RAMP? Read(string deviceName)
    {
        var ramp = new NativeMethods.RAMP
        {
            Red = new ushort[256],
            Green = new ushort[256],
            Blue = new ushort[256]
        };

        nint hdc = NativeMethods.CreateDC(deviceName, null, null, 0);
        try
        {
            if (hdc != 0 && NativeMethods.GetDeviceGammaRamp(hdc, ref ramp)) return ramp;

            Logger.Log($"Could not read the gamma ramp of {deviceName}.");
            return null;
        }
        finally
        {
            if (hdc != 0) NativeMethods.DeleteDC(hdc);
        }
    }

    public bool Write(string deviceName, NativeMethods.RAMP ramp)
    {
        nint hdc = NativeMethods.CreateDC(deviceName, null, null, 0);
        try
        {
            if (hdc == 0)
            {
                int createErr = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                Logger.Log($"CreateDC(\"{deviceName}\") FAILED (Win32 error {createErr}) — cannot apply gamma ramp.");
                return false;
            }

            bool ok = NativeMethods.SetDeviceGammaRamp(hdc, ref ramp);
            if (!ok)
            {
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                Logger.Log($"SetDeviceGammaRamp FAILED on {deviceName} (Win32 error {err}).");
            }
            return ok;
        }
        finally
        {
            if (hdc != 0) NativeMethods.DeleteDC(hdc);
        }
    }
}
