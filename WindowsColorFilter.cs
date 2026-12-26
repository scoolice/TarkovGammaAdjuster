using System.Runtime.InteropServices;

namespace TarkovGammaAdjuster;

/// <summary>
/// Changes color strength with Windows' full-screen color effect (Magnification
/// API). It works on any graphics chip, but always covers every monitor, so it
/// presents itself as a single "monitor" standing for all of them.
///
/// Windows removes the effect by itself when the app ends, even after a crash.
/// If another program already has an effect on, that one is left alone.
/// Use from one thread only.
/// </summary>
internal sealed class WindowsColorFilter : IVibranceDisplay
{
    public static readonly DisplayTarget AllMonitors = new("all monitors (Windows color filter)", "windows-color-filter");

    private const int Normal = 50;

    private readonly Func<float[]?> _getEffect;
    private readonly Func<float[], bool> _setEffect;
    private bool _triedToStart;
    private bool _started;
    private int _lastLevel = Normal;

    public WindowsColorFilter()
    {
        _getEffect = GetFromWindows;
        _setEffect = SetInWindows;
    }

    /// <summary>For tests.</summary>
    internal WindowsColorFilter(Func<float[]?> getEffect, Func<float[], bool> setEffect)
    {
        _getEffect = getEffect;
        _setEffect = setEffect;
    }

    public DisplayTarget? FindForWindow(nint hwnd) => AllMonitors;

    public string? FindDeviceByMonitor(string monitorId) =>
        monitorId == AllMonitors.MonitorId ? AllMonitors.DeviceName : null;

    public int? Read(string deviceName)
    {
        var effect = _getEffect();
        if (effect == null) return null;
        if (IsSame(effect, BuildEffect(Normal))) return Normal;
        return IsSame(effect, BuildEffect(_lastLevel)) ? _lastLevel : null; // null = someone else's effect
    }

    public bool Write(string deviceName, int level)
    {
        if (_getEffect() != null && Read(deviceName) == null)
        {
            Logger.Log("Another program's full-screen color effect is on. Leaving it alone.");
            return true;
        }
        if (!_setEffect(BuildEffect(level))) return false;
        _lastLevel = level;
        return true;
    }

    /// <summary>
    /// 50 = unchanged and 0 = grayscale, as with NVIDIA's slider. 80 = 1.8 times
    /// the color, the strength that was clearly visible in testing. This is not
    /// an exact match for NVIDIA's look.
    /// </summary>
    internal static double GetSaturation(int level) =>
        level <= Normal ? level / (double)Normal : 1 + (level - Normal) * 0.8 / 30;

    /// <summary>
    /// Mixes each color with its own brightness (Rec. 709 weights), which changes
    /// the color strength but not the brightness. Row i says how much of input
    /// channel i goes into each output channel.
    /// </summary>
    internal static float[] BuildEffect(int level)
    {
        double saturation = GetSaturation(level);
        double[] weights = [0.2126, 0.7152, 0.0722];
        var effect = new float[25];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                effect[i * 5 + j] = (float)((1 - saturation) * weights[i] + (i == j ? saturation : 0));
        effect[18] = 1; // alpha unchanged
        effect[24] = 1; // no offsets
        return effect;
    }

    private static bool IsSame(float[] a, float[] b) =>
        a.Zip(b).All(pair => Math.Abs(pair.First - pair.Second) < 0.001);

    private bool Start()
    {
        if (_triedToStart) return _started;
        _triedToStart = true;
        _started = MagInitialize();
        if (!_started) Logger.Log($"Windows' color filter didn't start (Win32 error {Marshal.GetLastWin32Error()}).");
        return _started;
    }

    private float[]? GetFromWindows()
    {
        var effect = new float[25];
        return Start() && MagGetFullscreenColorEffect(effect) ? effect : null;
    }

    private bool SetInWindows(float[] effect)
    {
        if (!Start()) return false;
        if (MagSetFullscreenColorEffect(effect)) return true;
        Logger.Log($"Setting Windows' color filter FAILED (Win32 error {Marshal.GetLastWin32Error()}).");
        return false;
    }

    // MAGCOLOREFFECT is a float[5][5], passed by pointer.
    [DllImport("Magnification.dll", SetLastError = true)] private static extern bool MagInitialize();
    [DllImport("Magnification.dll", SetLastError = true)] private static extern bool MagSetFullscreenColorEffect([In] float[] effect);
    [DllImport("Magnification.dll", SetLastError = true)] private static extern bool MagGetFullscreenColorEffect([Out] float[] effect);
}
