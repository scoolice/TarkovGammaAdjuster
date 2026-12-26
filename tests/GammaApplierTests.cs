using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class GammaApplierTests
{
    public static void Run()
    {
        CheckWith("a no-op ramp", GammaRampBuilder.Build(1, 0, 1));
        CheckWith("tiny values", GammaRampBuilder.Build(1.05, 0.01, 1.02));
        CheckWith("real values", GammaRampBuilder.Build(1.6, 0.02, 1.05));

        // Digits are monitors seen by the regular check; r = Tarkov was focused again.
        Check("move: staying put is no move", CountMoves("222222") == 0);
        Check("move: reported once", CountMoves("22233333") == 1);
        Check("move: there and back", CountMoves("2233322") == 2);
        Check("move: flicker at the edge is ignored", CountMoves("2232323222") == 0);
        Check("move: unknown monitor is ignored", CountMoves("2200022") == 0);
        Check("move: focusing on another monitor is no move", CountMoves("222r333") == 0);
        Check("move: needs two sightings in a row", CountMoves("22303") == 0);
    }

    private static void CheckWith(string label, NativeMethods.RAMP tarkov)
    {
        var display = new FakeGamma(NormalOf);
        string marker = NewTempFile();
        bool focused = false;
        int failures = 0;
        var applier = NewApplier(display, marker, tarkov, () => focused);
        applier.ApplyFailed += _ => failures++;
        void Update() => applier.RequestAndWait("test", LongWait);

        Update();
        focused = true;
        Update();
        Check($"{label}: only Tarkov's monitor changes", Same(display["D2"], tarkov) && IsNormal(display, "D1", "D3"));

        display.TarkovIsOn = "D3";
        Update();
        Check($"{label}: follows Tarkov, old monitor back to its own normal", Same(display["D3"], tarkov) && IsNormal(display, "D1", "D2"));

        display.TarkovIsOn = null;
        int writes = display.Writes;
        Update();
        Check($"{label}: unknown monitor, nothing written", display.Writes == writes);

        focused = false;
        Update();
        Check($"{label}: all normal after tabbing out", IsNormal(display, "D1", "D2", "D3") && !File.Exists(marker) && failures == 0);

        // A crash left Tarkov's ramp on the third monitor.
        new RampMarkerStore(marker).Save(new RampMarker("m3", NormalOf("D3"), tarkov));
        display["D3"] = tarkov;
        display.TarkovIsOn = "D2";
        NewApplier(display, marker, tarkov, () => false).RequestAndWait("startup", LongWait);
        Check($"{label}: repaired at the next start after a crash", IsNormal(display, "D1", "D2", "D3") && !File.Exists(marker));
    }

    private static GammaApplier NewApplier(FakeGamma display, string marker, NativeMethods.RAMP tarkov, Func<bool> focused)
    {
        var applier = new GammaApplier(display, new RampMarkerStore(marker), tarkov, focused, () => 1, () => TimeSpan.FromSeconds(2));
        applier.Start();
        return applier;
    }

    /// <summary>Each monitor is calibrated a little differently, to catch mix-ups.</summary>
    private static NativeMethods.RAMP NormalOf(string device)
    {
        var ramp = GammaRampBuilder.Build(1, 0, 1);
        int shift = device switch { "D1" => 100, "D2" => 200, _ => 300 };
        for (int i = 1; i < 250; i++) ramp.Red[i] += (ushort)shift;
        return ramp;
    }

    private static bool Same(NativeMethods.RAMP a, NativeMethods.RAMP b) => GammaRampBuilder.Matches(a, b, tolerance: 0);
    private static bool IsNormal(FakeGamma display, params string[] devices) => devices.All(d => Same(display[d], NormalOf(d)));

    private static int CountMoves(string sequence)
    {
        var detector = new MonitorMoveDetector();
        int moves = 0;
        foreach (char step in sequence)
        {
            if (step == 'r') detector.Reset();
            else if (detector.HasMoved(step - '0')) moves++;
        }
        return moves;
    }
}
