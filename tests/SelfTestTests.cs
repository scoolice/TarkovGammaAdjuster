using System.Text.Json;
using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

/// <summary>
/// The check before each monitor's first change: write what should normally
/// show, read it back, and stop the app on anything but a clean pass.
/// </summary>
internal static class SelfTestTests
{
    private static readonly NativeMethods.RAMP Normal = GammaRampBuilder.Build(1, 0, 1);
    private static readonly NativeMethods.RAMP Tarkov = GammaRampBuilder.Build(1.2, 0.07, 1.2);

    /// <summary>The real gamma worker, with failures handled the way Program.cs does (stop, then restore).</summary>
    private sealed class GammaRig
    {
        public readonly FakeGamma Display = new(_ => Normal);
        public readonly string Marker;
        public readonly GammaApplier Applier;
        public volatile bool Focused;
        public volatile bool Preview;
        public int Failures;
        public string FirstReason = ""; // later failures (a refused restore) don't overwrite it

        public GammaRig(string? marker = null, double timeoutSeconds = 2, NativeMethods.RAMP? tarkov = null, double retrySeconds = 0)
        {
            Marker = marker ?? NewTempFile();
            Applier = new GammaApplier(Display, new RampMarkerStore(Marker), tarkov ?? Tarkov, () => Focused, () => 1,
                () => TimeSpan.FromSeconds(timeoutSeconds)) { StartupRetryWindow = TimeSpan.FromSeconds(retrySeconds), IsPreview = () => Preview };
            Applier.ApplyFailed += reason =>
            {
                Interlocked.CompareExchange(ref FirstReason, reason, ""); // before counting, so a check never sees it missing
                if (Interlocked.Increment(ref Failures) != 1) return;
                Focused = false; // what the app's stop does
                Applier.Request("stopped", force: true);
            };
            Applier.Start();
        }

        public void Focus(bool focused)
        {
            Focused = focused;
            Applier.RequestAndWait("test", LongWait);
        }

        public bool Shows(NativeMethods.RAMP ramp) => GammaRampBuilder.Matches(Display["D2"], ramp, 0);
        public bool EverWroteTarkov => Display.Log.Any(w => GammaRampBuilder.Matches(w.Ramp, Tarkov, 0));
    }

    private sealed class VibranceRig
    {
        public readonly FakeVibrance Display = new(50, 55, 60);
        public readonly string Marker;
        public readonly VibranceApplier Applier;
        public int? Wanted;
        public int Stops, Failures, Timeouts;

        public VibranceRig(string? marker = null, double timeoutSeconds = 2)
        {
            Marker = marker ?? NewTempFile();
            Applier = new VibranceApplier(Display, Marker, () => Wanted, () => 1, () => TimeSpan.FromSeconds(timeoutSeconds));
            Applier.CheckFailed += _ => Stop(ref Stops);
            Applier.TimedOut += _ => Stop(ref Timeouts);
            Applier.Failed += _ => Interlocked.Increment(ref Failures);
            Applier.Start();
        }

        private void Stop(ref int counter)
        {
            Interlocked.Increment(ref counter);
            Wanted = null; // what the app's stop does
            Applier.Request();
        }

        public void Want(int? level)
        {
            Wanted = level;
            Applier.RequestAndWait(LongWait);
        }
    }

    public static void Run()
    {
        StartupCheck();
        GammaPasses();
        GammaFails();
        GammaAfterACrash();
        VibrancePasses();
        VibranceFails();
        VibranceAfterACrash();
        PreviewSafety();
        NoTestModeSetting();
    }

    private static void StartupCheck()
    {
        // Passes: every monitor gets its normal ramp written back, nothing else, and changes unlock.
        var rig = new GammaRig();
        int passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        rig.Applier.RequestStartupCheck();
        Check("startup: every monitor checked, then unlocked", Until(() => passed == 1) &&
              rig.Display.Log.Select(w => w.Device).OrderBy(d => d).SequenceEqual(["D1", "D2", "D3"]) &&
              rig.Display.Log.All(w => GammaRampBuilder.Matches(w.Ramp, Normal, 0)) && rig.Failures == 0);
        rig.Focus(true);
        Check("startup: no second check on Tarkov's monitor", rig.Display.Writes == 4 && rig.Shows(Tarkov) && passed == 1);

        // Fails: stops, never unlocks, and isn't retried, so the display is written to only once.
        rig = new GammaRig();
        passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        rig.Display.Keeps = ramp => { var kept = ramp; kept.Red = (ushort[])ramp.Red.Clone(); kept.Red[128] ^= 0x4000; return kept; };
        rig.Applier.RequestStartupCheck();
        Check("startup: a monitor kept something else: stopped", Until(() => rig.Failures >= 1) &&
              rig.FirstReason.Contains("self-test") && passed == 0);
        rig.Applier.RequestAndWait("watchdog", LongWait);
        rig.Applier.RequestAndWait("watchdog", LongWait);
        // The restore goes to the primary (D2); the check itself would write D1 again.
        Check("startup: a failed check isn't retried", passed == 0 && rig.Display.Log.Count(w => w.Device == "D1") == 1);

        // Can't read the current ramp: nothing is guessed and written over the user's calibration.
        rig = new GammaRig();
        rig.Display.ReadFails = true;
        rig.Applier.RequestStartupCheck();
        Check("startup: can't read: stopped without writing", Until(() => rig.Failures >= 1) &&
              rig.FirstReason.Contains("read") && rig.Display.Writes == 0);

        rig = new GammaRig();
        rig.Display.Refuse = true;
        rig.Applier.RequestStartupCheck();
        Check("startup: refused: stopped", Until(() => rig.Failures >= 1) && rig.FirstReason.Contains("refused"));

        // A crash left Tarkov's ramp on D2: the check writes the saved normal ramp, a repair.
        string marker = NewTempFile();
        new RampMarkerStore(marker).Save(new RampMarker("m2", Normal, Tarkov));
        rig = new GammaRig(marker);
        rig.Display["D2"] = Tarkov;
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("settle", LongWait);
        Check("startup: crash leftover repaired by the check", rig.Failures == 0 && rig.Shows(Normal) &&
              !rig.Display.Log.Any(w => GammaRampBuilder.Matches(w.Ramp, Tarkov, 0)) && !File.Exists(marker));

        // No monitors yet (Windows still starting): wait, then check once they appear.
        rig = new GammaRig(retrySeconds: 30);
        passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        var all = new Dictionary<string, string>(rig.Display.Connected);
        rig.Display.Connected.Clear();
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("watchdog", LongWait);
        Check("startup: no monitors yet: waits", passed == 0 && rig.Failures == 0 && rig.Display.Writes == 0);
        foreach (var m in all) rig.Display.Connected[m.Key] = m.Value;
        rig.Applier.Request("watchdog", force: false);
        Check("startup: then checks when they appear", Until(() => passed == 1) && rig.Failures == 0);

        StartupCheckHangs();
        StartupCheckSkipsUnreadable();
    }

    private static void StartupCheckHangs()
    {
        // The first monitor's write hangs past the time limit. When it returns, the check must stop there.
        var rig = new GammaRig(timeoutSeconds: 0.3);
        int passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        rig.Display.NotStuck.Reset();
        rig.Applier.RequestStartupCheck();
        Check("startup: stuck call: stopped by the time limit", Until(() => rig.Failures >= 1) && rig.FirstReason.Contains("timed out"));
        rig.Display.NotStuck.Set();
        rig.Applier.RequestAndWait("settle", LongWait);
        rig.Applier.RequestAndWait("watchdog", LongWait);
        Check("startup: stuck call: the check doesn't go on to the other monitors",
              passed == 0 && !rig.Display.Log.Any(w => w.Device == "D3"));
    }

    private static void StartupCheckSkipsUnreadable()
    {
        // D3 can't be read (say a USB display without gamma): never written, retried, then skipped.
        var rig = new GammaRig(retrySeconds: 0.5);
        int passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        lock (rig.Display.Unreadable) rig.Display.Unreadable.Add("D3");
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("watchdog", LongWait);
        Check("startup: unreadable monitor: waits at first", passed == 0 && rig.Failures == 0);
        Thread.Sleep(600);
        rig.Applier.RequestAndWait("watchdog", LongWait);
        Check("startup: unreadable monitor: skipped after the wait, never written", passed == 1 && rig.Failures == 0 &&
              !rig.Display.Log.Any(w => w.Device == "D3"));
        rig.Focus(true);
        Check("startup: the others still work", rig.Shows(Tarkov));
        rig.Display.TarkovIsOn = "D3";
        rig.Focus(true);
        Check("startup: Tarkov on the unreadable monitor: stopped, still never written",
              Until(() => rig.Failures >= 1) && rig.FirstReason.Contains("Tarkov's monitor") &&
              !rig.Display.Log.Any(w => w.Device == "D3"));

        // The same on the main monitor, which is also where the restore goes: no guessed ramp is written there.
        rig = new GammaRig();
        lock (rig.Display.Unreadable) rig.Display.Unreadable.Add("D2");
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("watchdog", LongWait);
        rig.Focus(true);
        bool stopped = Until(() => rig.Failures >= 1);
        rig.Applier.RequestAndWait("restore", LongWait);
        Check("startup: Tarkov on an unreadable main monitor: stopped, still never written",
              stopped && !rig.Display.Log.Any(w => w.Device == "D2"));

        // Readable again within the wait (Windows finished starting): all three pass.
        rig = new GammaRig(retrySeconds: 30);
        passed = 0;
        rig.Applier.StartupCheckPassed += () => Interlocked.Increment(ref passed);
        lock (rig.Display.Unreadable) rig.Display.Unreadable.Add("D3");
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("watchdog", LongWait);
        lock (rig.Display.Unreadable) rig.Display.Unreadable.Clear();
        rig.Applier.RequestAndWait("watchdog", LongWait);
        Check("startup: readable within the wait: all checked", passed == 1 &&
              rig.Display.Log.Any(w => w.Device == "D3") && rig.Failures == 0);

        // Nothing readable at all, even after the wait: stopped, nothing written.
        rig = new GammaRig(retrySeconds: 0.3);
        rig.Display.ReadFails = true;
        rig.Applier.RequestStartupCheck();
        Thread.Sleep(400);
        rig.Applier.Request("watchdog", force: false);
        Check("startup: nothing readable after the wait: stopped, nothing written",
              Until(() => rig.Failures >= 1) && rig.Display.Writes == 0);

        Check("log: the user's folder is hidden",
              !Logger.HidePrivate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\x\\config.json")
                     .Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase));
    }

    private static void GammaPasses()
    {
        var rig = new GammaRig();
        rig.Focus(true);
        Check("gamma: normal ramp written back before Tarkov's", rig.Display.Log.Count == 2 &&
              GammaRampBuilder.Matches(rig.Display.Log[0].Ramp, Normal, 0) && rig.Shows(Tarkov) && rig.Failures == 0);

        rig.Focus(false);
        int writes = rig.Display.Writes;
        rig.Focus(true);
        Check("gamma: only once per monitor per session", rig.Display.Writes == writes + 1 && rig.Shows(Tarkov));

        rig.Display.TarkovIsOn = "D3";
        rig.Focus(true);
        Check("gamma: a new monitor gets its own check", rig.Display.Log.Any(w => w.Device == "D3" &&
              GammaRampBuilder.Matches(w.Ramp, Normal, 0)) && rig.Failures == 0);
    }

    private static void GammaFails()
    {
        // Driver keeps something else: stop, Tarkov's ramp never written.
        var rig = new GammaRig();
        rig.Display.Keeps = ramp => { var kept = ramp; kept.Red = (ushort[])ramp.Red.Clone(); kept.Red[128] ^= 0x4000; return kept; };
        rig.Focus(true);
        Check("gamma: kept a different ramp: stopped", Until(() => rig.Failures == 1) && !rig.EverWroteTarkov &&
              rig.FirstReason.Contains("self-test") && !File.Exists(rig.Marker));

        // Rounding by the driver is fine.
        rig = new GammaRig();
        rig.Display.Keeps = ramp => { var kept = ramp; kept.Red = ramp.Red.Select(v => (ushort)(v & 0xFFF0)).ToArray(); return kept; };
        rig.Focus(true);
        Check("gamma: small rounding by the driver still passes", rig.Failures == 0 && rig.EverWroteTarkov);

        rig = new GammaRig();
        rig.Display.Refuse = true;
        rig.Focus(true);
        Check("gamma: write refused: stopped", Until(() => rig.Failures >= 1) && !rig.EverWroteTarkov && rig.FirstReason.Contains("refused"));

        rig = new GammaRig();
        rig.Display.ReadFails = true;
        rig.Focus(true);
        Check("gamma: can't read back: stopped", Until(() => rig.Failures == 1) && !rig.EverWroteTarkov && rig.FirstReason.Contains("read"));

        // Stuck: the time limit stops the app; when the call returns, Tarkov's ramp still isn't written.
        rig = new GammaRig(timeoutSeconds: 0.3);
        rig.Display.NotStuck.Reset();
        rig.Focused = true;
        rig.Applier.Request("test", force: true);
        Check("gamma: stuck: stopped by the time limit", Until(() => rig.Failures >= 1) && rig.FirstReason.Contains("timed out"));
        rig.Display.NotStuck.Set();
        rig.Applier.RequestAndWait("settle", LongWait);
        Check("gamma: stuck: Tarkov's ramp never written after it returns", !rig.EverWroteTarkov && rig.Shows(Normal));
    }

    private static void GammaAfterACrash()
    {
        // Tarkov's ramp was left on D2. The check writes the saved normal ramp (a repair), never the leftover.
        string marker = NewTempFile();
        new RampMarkerStore(marker).Save(new RampMarker("m2", Normal, Tarkov));
        var rig = new GammaRig(marker);
        rig.Display["D2"] = Tarkov;
        rig.Focus(true);
        Check("gamma: crash leftover: normal ramp written first, not the leftover",
              rig.Display.Log.Count >= 2 && GammaRampBuilder.Matches(rig.Display.Log[0].Ramp, Normal, 0) && rig.Failures == 0);
        rig.Focus(false);
        Check("gamma: crash leftover: normal after tabbing out", rig.Shows(Normal) && !File.Exists(marker));
    }

    private static void VibrancePasses()
    {
        var rig = new VibranceRig();
        rig.Want(80);
        Check("vibrance: own level set back first, then Tarkov's", rig.Display.Log.Count == 2 &&
              rig.Display.Log[0] == ("D2", 55) && rig.Display.Level["D2"] == 80 && rig.Stops == 0);
        rig.Want(null);
        int writes = rig.Display.Log.Count;
        rig.Want(80);
        Check("vibrance: only once per monitor per session", rig.Display.Log.Count == writes + 1);

        rig = new VibranceRig();
        rig.Display.Level["D2"] = 80;
        rig.Want(80);
        Check("vibrance: nothing to change, nothing written", rig.Display.Log.Count == 0);
    }

    private static void VibranceFails()
    {
        var rig = new VibranceRig();
        rig.Display.Keeps = level => level + 1;
        rig.Want(80);
        Check("vibrance: kept a different level: stopped", Until(() => rig.Stops == 1) && rig.Failures == 0 &&
              !rig.Display.Log.Any(w => w.Level == 80));

        rig = new VibranceRig();
        rig.Display.Refuse = true;
        rig.Want(80);
        Check("vibrance: refused: stopped", Until(() => rig.Stops == 1) && rig.Display.Level["D2"] == 55);

        rig = new VibranceRig();
        rig.Display.Keeps = _ => null;
        rig.Want(80);
        Check("vibrance: can't read back: stopped", Until(() => rig.Stops == 1));

        rig = new VibranceRig(timeoutSeconds: 0.3);
        rig.Display.NotStuck.Reset();
        rig.Wanted = 80;
        rig.Applier.Request();
        Check("vibrance: stuck: stopped by the time limit", Until(() => rig.Timeouts >= 1));
        rig.Display.NotStuck.Set();
        rig.Applier.RequestAndWait(LongWait);
        Check("vibrance: stuck: Tarkov's level never set after it returns", rig.Display.Level["D2"] == 55);

        // No vibrance control on that monitor: nothing to test, and not a failure.
        rig = new VibranceRig();
        rig.Display.Level["D2"] = null;
        rig.Want(80);
        Check("vibrance: unsupported monitor: no check, no stop", rig.Stops == 0 && rig.Display.Log.Count == 0);
    }

    private static void VibranceAfterACrash()
    {
        string marker = NewTempFile();
        File.WriteAllText(marker, JsonSerializer.Serialize(new List<VibranceApplier.Changed> { new("m2", 55, 80) }));
        var rig = new VibranceRig(marker);
        rig.Display.Level["D2"] = 80;
        rig.Want(30);
        Check("vibrance: crash leftover: own level written first, then the new one",
              rig.Display.Log.Count == 2 && rig.Display.Log[0] == ("D2", 55) && rig.Display.Level["D2"] == 30 && rig.Stops == 0);
        rig.Want(null);
        Check("vibrance: crash leftover: own level after tabbing out", rig.Display.Level["D2"] == 55 && !File.Exists(marker));
    }

    private static void PreviewSafety()
    {
        // An unreadable monitor: with Tarkov on it that's an error, but a preview just doesn't show.
        var rig = new GammaRig { Preview = true };
        lock (rig.Display.Unreadable) rig.Display.Unreadable.Add("D2");
        rig.Focus(true);
        Check("preview: unreadable monitor: no error, never written", rig.Failures == 0 && rig.Display.Writes == 0);

        // Preview on D3, then the game on D2.
        rig = new GammaRig { Preview = true };
        rig.Display.TarkovIsOn = "D3";
        rig.Focus(true);
        bool previewed = GammaRampBuilder.Matches(rig.Display["D3"], Tarkov, 0);
        rig.Preview = false;
        rig.Display.TarkovIsOn = "D2";
        rig.Focus(true);
        Check("preview: moves to the game's monitor and leaves the other normal", previewed && rig.Shows(Tarkov) &&
              GammaRampBuilder.Matches(rig.Display["D3"], Normal, 0));

        // Dragging: the app died after saving the next step but before writing it,
        // so the screen still shows the step before. That must not become "normal".
        rig = new GammaRig();
        rig.Focus(true);
        var next = GammaRampBuilder.Build(1.6, 0.02, 1.05);
        rig.Applier.SetTarkovRamp(next);
        rig.Display.Refuse = true;
        rig.Applier.RequestAndWait("next step", LongWait);
        string copy = NewTempFile();
        File.Copy(rig.Marker, copy);
        var leftover = rig.Display["D2"];
        rig = new GammaRig(copy);
        rig.Display["D2"] = leftover;
        rig.Applier.RequestStartupCheck();
        rig.Applier.RequestAndWait("settle", LongWait);
        Check("crash between two steps: gamma repaired", GammaRampBuilder.Matches(leftover, Tarkov, 0) && rig.Shows(Normal) && rig.Failures == 0);

        string marker = NewTempFile();
        File.WriteAllText(marker, JsonSerializer.Serialize(new List<VibranceApplier.Changed> { new("m2", 55, 80, 75) }));
        var vibrance = new VibranceRig(marker);
        vibrance.Display.Level["D2"] = 75;
        vibrance.Want(null);
        Check("crash between two steps: vibrance repaired", vibrance.Display.Level["D2"] == 55);
        File.WriteAllText(marker, """[{"MonitorId":"m2","Normal":55,"Applied":80}]""");
        vibrance = new VibranceRig(marker);
        vibrance.Display.Level["D2"] = 80;
        vibrance.Want(null);
        Check("a vibrance marker from an older version still works", vibrance.Display.Level["D2"] == 55);
    }

    private static void NoTestModeSetting()
    {
        // A 1.0 config.json says "IdentityTestMode": true. It must still load, and the key does nothing.
        var old = JsonSerializer.Deserialize<Config>("""{"IdentityTestMode":true,"Gamma":1.5}""")!;
        Check("test mode: a 1.0 config.json still loads", old.Gamma == 1.5);
        Check("test mode: no such setting any more", typeof(Config).GetProperty("IdentityTestMode") == null);
        string shipped = File.ReadAllText(Path.Combine(FindRepo(), "config.json"));
        Check("test mode: not in the shipped config.json", !shipped.Contains("IdentityTestMode"));
    }

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "TarkovGammaAdjuster.csproj"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo folder not found");
    }
}
