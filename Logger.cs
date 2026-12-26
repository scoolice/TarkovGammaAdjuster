namespace TarkovGammaAdjuster;

/// <summary>
/// Minimal file logger. Since this is a WinExe (no console attached),
/// this is the easiest way to see what's actually happening at runtime.
/// Writes to debug.log next to the exe.
/// </summary>
internal static class Logger
{
    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "debug.log");
    private static readonly object Lock = new();

    public static void Log(string message)
    {
        try
        {
            lock (Lock)
            {
                File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Best-effort logging only — never let logging itself crash the app.
        }
    }
}
