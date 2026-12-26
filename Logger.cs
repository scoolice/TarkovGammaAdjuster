namespace TarkovGammaAdjuster;

/// <summary>
/// Minimal file logger. Since this is a WinExe (no console attached),
/// this is the easiest way to see what's actually happening at runtime.
/// Writes to debug.log next to the exe. At 1 MB that becomes debug.old.log
/// (replacing the last one) and a new file is started.
/// </summary>
internal static class Logger
{
    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "debug.log");
    private static readonly string OldLogPath = Path.Combine(AppContext.BaseDirectory, "debug.old.log");
    private const long MaxBytes = 1_000_000;
    private static readonly object Lock = new();

    public static void Log(string message)
    {
        try
        {
            lock (Lock)
            {
                StartNewFileIfFull();
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Best-effort logging only — never let logging itself crash the app.
        }
    }

    private static void StartNewFileIfFull()
    {
        try
        {
            var file = new FileInfo(LogPath);
            if (file.Exists && file.Length >= MaxBytes) File.Move(LogPath, OldLogPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Probably open in another program. Keep using the same file.
        }
    }
}
