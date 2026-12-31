namespace TarkovGammaAdjuster;

/// <summary>
/// Minimal file logger. Since this is a WinExe (no console attached),
/// this is the easiest way to see what's actually happening at runtime.
/// Writes to debug.log next to the exe. At 1 MB that becomes debug.old.log
/// (replacing the last one) and a new file is started.
///
/// People are asked to attach this file to a public GitHub issue, so it must
/// not name other programs or the Windows user: callers log only Tarkov's
/// name (see Config.NameForLog), and the user's folder is hidden in anything logged here.
/// </summary>
internal static class Logger
{
    public static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "debug.log");
    private static readonly string OldLogPath = Path.Combine(AppContext.BaseDirectory, "debug.old.log");
    private const long MaxBytes = 1_000_000;
    private static readonly object Lock = new();
    private static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static void Log(string message)
    {
        try
        {
            lock (Lock)
            {
                StartNewFileIfFull();
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {HidePrivate(message)}{Environment.NewLine}");
            }
        }
        catch
        {
            // Best-effort logging only — never let logging itself crash the app.
        }
    }

    /// <summary>Replaces the user's folder (it contains their Windows name) in a message.</summary>
    public static string HidePrivate(string message)
    {
        if (UserFolder.Length == 0) return message;
        message = message.Replace(UserFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        // Also the other spelling Windows uses in some messages: C:/Users/name.
        return message.Replace(UserFolder.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Deletes logs from versions that named every program the user switched to
    /// (1.0 did), so they can't end up in a public issue. Called once at startup.
    /// </summary>
    public static void DeleteLogsNamingPrograms()
    {
        lock (Lock)
        {
            foreach (string path in new[] { LogPath, OldLogPath })
            {
                try
                {
                    // Only those versions wrote a process id after the program's name.
                    if (File.Exists(path) && File.ReadLines(path).Any(line => line.Contains("' pid=") && line.Contains("matchesTarget=")))
                        File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Probably open in another program. The next start tries again.
                }
            }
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
