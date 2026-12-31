using System.Reflection;

namespace TarkovGammaAdjuster.Tests;

internal static class Test
{
    public static readonly TimeSpan LongWait = TimeSpan.FromSeconds(5);

    public static int Total { get; private set; }
    public static int Failed { get; private set; }

    public static string? OnlyGroup { get; set; } // null = all

    public static void Group(string name, Action run)
    {
        if (OnlyGroup != null && !name.Contains(OnlyGroup, StringComparison.OrdinalIgnoreCase)) return;
        Console.WriteLine($"\n{name}");
        try
        {
            run();
        }
        catch (Exception ex)
        {
            Check($"stopped early: {ex}", false);
        }
    }

    public static void Check(string what, bool ok)
    {
        Total++;
        if (!ok) Failed++;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    }

    public static string NewTempFile() => Path.Combine(Path.GetTempPath(), $"tarkov-gamma-test-{Guid.NewGuid()}.json");

    /// <summary>Waits for something another thread does. False if it takes too long.</summary>
    public static bool Until(Func<bool> condition) => SpinWait.SpinUntil(condition, LongWait);

    // For private parts of a window that a user would reach with the mouse.
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    public static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Hidden)!.GetValue(owner)!;

    public static object? Call(object owner, string method, params object[] arguments) =>
        owner.GetType().GetMethod(method, Hidden)!.Invoke(owner, arguments);
}
