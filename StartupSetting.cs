using Microsoft.Win32;

namespace TarkovGammaAdjuster;

/// <summary>
/// The "Start with Windows" choice: an entry in the current user's Run list,
/// which Task Manager's Startup page also shows. Needs no admin rights.
/// </summary>
internal sealed class StartupSetting(string exePath, string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run")
{
    private const string EntryName = "TarkovGammaAdjuster";

    private string Command => $"\"{exePath}\"";

    /// <summary>False if the entry points to another copy of the app, e.g. after moving the folder.</summary>
    public bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey);
            return string.Equals(key?.GetValue(EntryName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        if (on) key.SetValue(EntryName, Command);
        else key.DeleteValue(EntryName, throwOnMissingValue: false);
    }
}
