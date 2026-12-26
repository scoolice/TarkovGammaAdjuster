using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class VibranceTests
{
    /// <summary>The real worker on pretend monitors.</summary>
    private sealed class Rig
    {
        public readonly FakeVibrance Display;
        public readonly string Marker;
        public readonly VibranceApplier Applier;
        public int? Wanted;
        public double TimeoutSeconds = 2;
        public int Failures, Timeouts;

        public Rig(FakeVibrance? display = null, string? marker = null)
        {
            Display = display ?? new FakeVibrance();
            Marker = marker ?? NewTempFile();
            Applier = new VibranceApplier(Display, Marker, () => Wanted, () => 1, () => TimeSpan.FromSeconds(TimeoutSeconds));
            Applier.Failed += _ => Interlocked.Increment(ref Failures);
            Applier.TimedOut += _ => Interlocked.Increment(ref Timeouts);
            Applier.Start();
        }

        public bool Want(int? level)
        {
            Wanted = level;
            return Applier.RequestAndWait(LongWait);
        }

        public bool IsNormal => Display.Shows(50, 55, 60) && !File.Exists(Marker);
    }

    public static void Run()
    {
        NormalUse();
        UnpluggedAndUnsupported();
        RefusedAndStuck();
        AfterACrash();
    }

    private static void NormalUse()
    {
        var rig = new Rig();
        rig.Want(null);
        Check("idle: driver never called", rig.Display.Calls == 0 && rig.IsNormal);
        rig.Want(80);
        Check("only Tarkov's monitor changes", rig.Display.Shows(50, 80, 60) && File.Exists(rig.Marker));
        rig.Want(null);
        Check("tab out: own level back", rig.IsNormal);
        int calls = rig.Display.Calls;
        rig.Want(null);
        Check("idle again: no driver calls", rig.Display.Calls == calls);

        rig.Want(80);
        rig.Want(30);
        Check("preset switch", rig.Display.Shows(50, 30, 60));
        rig.Display.TarkovIsOn = "D3";
        rig.Want(30);
        Check("follows Tarkov to another monitor", rig.Display.Shows(50, 55, 30));
        rig.Display.TarkovIsOn = null;
        rig.Want(80);
        Check("unknown monitor: nothing changes", rig.Display.Shows(50, 55, 30));
        rig.Display.TarkovIsOn = "D3";
        rig.Display.Level["D3"] = 50;
        rig.Want(30);
        Check("driver reset while in Tarkov: set again", rig.Display.Shows(50, 55, 30));
        rig.Want(null);
        Check("and the original level still comes back", rig.IsNormal);

        rig.Display.TarkovIsOn = "D2";
        rig.Display.Level["D2"] = 70;
        rig.Want(80);
        rig.Want(null);
        Check("a level you change between games is kept", rig.Display.Level["D2"] == 70);
        rig.Want(70);
        Check("already at that level: nothing to do", !File.Exists(rig.Marker));
        Check("no failures", rig.Failures == 0 && rig.Timeouts == 0);
    }

    private static void UnpluggedAndUnsupported()
    {
        var rig = new Rig();
        rig.Display.TarkovIsOn = "D3";
        rig.Want(80);
        rig.Display.Connected.Remove("D3");
        rig.Display.TarkovIsOn = "D2";
        rig.Want(80);
        rig.Want(null);
        Check("unplugged monitor is remembered, others restored", rig.Display.Level["D2"] == 55 && File.Exists(rig.Marker));
        rig.Display.Connected["D3"] = "m3";
        rig.Want(null);
        Check("restored when plugged back in", rig.IsNormal);

        rig = new Rig(new FakeVibrance(d2: null));
        rig.Want(80);
        Check("monitor without NVIDIA: left alone, not a failure", rig.Failures == 0 && !File.Exists(rig.Marker));
    }

    private static void RefusedAndStuck()
    {
        var rig = new Rig();
        rig.Display.OnRead = () => rig.Wanted = null; // focus is lost just before the write
        rig.Want(80);
        rig.Display.OnRead = null;
        Check("focus lost just before the change: not changed", rig.Display.Shows(50, 55, 60));
        rig.Want(null);
        Check("and cleaned up", rig.IsNormal);

        rig.Display.Refuse = true;
        Check("refused: reported once", !rig.Want(80) && Until(() => rig.Failures == 1));
        rig.Display.Refuse = false;
        rig.Want(null);
        Check("refused: normal afterwards", rig.IsNormal);

        rig.TimeoutSeconds = 0.2;
        rig.Display.NotStuck.Reset();
        rig.Wanted = 80;
        rig.Applier.Request();
        Check("stuck: reported", Until(() => rig.Timeouts == 1));
        rig.Wanted = null;
        Check("stuck: closing the app doesn't wait forever", !rig.Applier.RequestAndWait(TimeSpan.FromMilliseconds(300)));
        rig.Display.NotStuck.Set();
        rig.Want(null);
        Check("stuck: normal once the call returns", rig.IsNormal);
    }

    private static void AfterACrash()
    {
        var before = new Rig();
        before.Want(80);
        string marker = File.ReadAllText(before.Marker);
        before.Want(null);

        Check("crash: next start restores the level", RestartWith(marker, levelOnScreen: 80) is { IsNormal: true });
        var rig = RestartWith(marker, levelOnScreen: 65);
        Check("crash, then changed by you: left alone", rig.Display.Level["D2"] == 65 && !File.Exists(rig.Marker));
        rig = RestartWith("{broken", levelOnScreen: 55);
        Check("broken crash file: still works", rig.Want(80) && rig.Display.Level["D2"] == 80 && rig.Want(null) && rig.Display.Level["D2"] == 55);
    }

    private static Rig RestartWith(string marker, int levelOnScreen)
    {
        string file = NewTempFile();
        File.WriteAllText(file, marker);
        var rig = new Rig(new FakeVibrance(d2: levelOnScreen), file);
        rig.Want(null);
        return rig;
    }
}
