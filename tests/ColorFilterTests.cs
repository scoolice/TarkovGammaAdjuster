using System.Text.Json;
using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

/// <summary>Windows' color filter, and choosing between it and NVIDIA.</summary>
internal static class ColorFilterTests
{
    private sealed class Rig
    {
        public readonly FakeVibrance Nvidia;
        public readonly string Marker;
        public float[] Shown = WindowsColorFilter.BuildEffect(50); // what Windows has on screen
        public VibranceMethod Method;
        public int? Wanted;
        public int Failures; // vibrance-only: turns vibrance off
        public int Stops; // failed self-test: stops the whole app
        public bool Refuse;
        private readonly VibranceApplier _applier;

        public Rig(VibranceMethod method, FakeVibrance? nvidia = null, string? marker = null)
        {
            Method = method;
            Nvidia = nvidia ?? new FakeVibrance(50, 50, 50);
            Marker = marker ?? NewTempFile();
            var filter = new WindowsColorFilter(() => (float[])Shown.Clone(), effect =>
            {
                if (Refuse) return false;
                Shown = effect;
                return true;
            });
            _applier = new VibranceApplier(new VibranceChooser(Nvidia, filter, () => Method), Marker,
                () => Wanted, () => 1, () => TimeSpan.FromSeconds(2));
            _applier.Failed += _ => Interlocked.Increment(ref Failures);
            _applier.CheckFailed += _ => Interlocked.Increment(ref Stops);
            _applier.Start();
        }

        public void Want(int? level)
        {
            Wanted = level;
            _applier.RequestAndWait(LongWait);
        }

        public bool FilterIs(int level) => Same(Shown, WindowsColorFilter.BuildEffect(level));
        public bool IsNormal => FilterIs(50) && Nvidia.Shows(50, 50, 50) && !File.Exists(Marker);
    }

    private static bool Same(float[] a, float[] b) => a.Zip(b).All(p => Math.Abs(p.First - p.Second) < 1e-4);

    public static void Run()
    {
        TheEffect();
        ChoosingAndSwitching();
        OtherPrograms();
        FailuresAndCrashes();
    }

    private static void TheEffect()
    {
        var identity = Enumerable.Range(0, 25).Select(i => i % 6 == 0 ? 1f : 0f).ToArray();
        Check("50 changes nothing", Same(WindowsColorFilter.BuildEffect(50), identity));
        Check("0 is grayscale, 80 is 1.8", WindowsColorFilter.GetSaturation(0) == 0 && Math.Abs(WindowsColorFilter.GetSaturation(80) - 1.8) < 1e-9);
        Check("grays and white never change", Enumerable.Range(0, 101).All(level =>
        {
            var effect = WindowsColorFilter.BuildEffect(level);
            return Enumerable.Range(0, 3).All(j => Math.Abs(effect[j] + effect[5 + j] + effect[10 + j] - 1) < 1e-5);
        }));
    }

    private static void ChoosingAndSwitching()
    {
        var rig = new Rig(VibranceMethod.Auto);
        rig.Want(80);
        Check("Auto with NVIDIA: filter stays off", rig.Nvidia.Level["D2"] == 80 && rig.FilterIs(50));
        rig.Method = VibranceMethod.Windows;
        rig.Want(80);
        Check("switched to Windows in-game: NVIDIA restored, filter on", rig.Nvidia.Shows(50, 50, 50) && rig.FilterIs(80));
        rig.Nvidia.TarkovIsOn = "D1";
        rig.Want(30);
        Check("other monitor and preset", rig.FilterIs(30) && rig.Nvidia.Shows(50, 50, 50));
        rig.Shown = WindowsColorFilter.BuildEffect(50);
        rig.Want(30);
        Check("dropped by Windows in-game: put back", rig.FilterIs(30));
        rig.Want(null);
        Check("tab out: normal", rig.IsNormal);
        rig.Nvidia.TarkovIsOn = null;
        rig.Want(80);
        Check("unknown monitor: nothing changes", rig.IsNormal);

        rig = new Rig(VibranceMethod.Auto, new FakeVibrance(50, null, 50));
        rig.Want(80);
        Check("Auto without NVIDIA: filter on", rig.FilterIs(80));
        rig.Nvidia.Level["D2"] = 50;
        rig.Want(80);
        Check("the choice doesn't change until restart", rig.FilterIs(80) && rig.Nvidia.Level["D2"] == 50);

        Check("older config.json: Auto", JsonSerializer.Deserialize<Config>("{}")!.VibranceMethod == VibranceMethod.Auto);
        var config = JsonSerializer.Deserialize<Config>("""{"VibranceMethod":"windows"}""")!;
        Check("config.json uses the names", config.VibranceMethod == VibranceMethod.Windows &&
                                            JsonSerializer.Serialize(config).Contains("\"VibranceMethod\":\"Windows\""));
    }

    private static void OtherPrograms()
    {
        var inverted = WindowsColorFilter.BuildEffect(50);
        inverted[0] = -1;

        var rig = new Rig(VibranceMethod.Windows) { Shown = inverted };
        rig.Want(80);
        Check("another program's filter is left alone", Same(rig.Shown, inverted) && rig.Failures == 0);

        rig = new Rig(VibranceMethod.Windows);
        rig.Want(80);
        rig.Shown = inverted;
        rig.Want(null);
        Check("also if it came on in-game", Same(rig.Shown, inverted) && !File.Exists(rig.Marker));
    }

    private static void FailuresAndCrashes()
    {
        // Refused at the very first change: the self-test fails, which stops everything.
        var rig = new Rig(VibranceMethod.Windows) { Refuse = true };
        rig.Want(80);
        Check("refused at the self-test: stops the app", Until(() => rig.Stops == 1) && rig.Failures == 0 && rig.FilterIs(50));

        // Refused later, after the self-test passed: vibrance only, as before.
        rig = new Rig(VibranceMethod.Windows);
        rig.Want(80);
        rig.Want(null);
        rig.Refuse = true;
        rig.Want(80);
        Check("refused after the self-test: reported", Until(() => rig.Failures == 1) && rig.Stops == 0);
        rig.Refuse = false;
        rig.Want(null);
        Check("refused: normal afterwards", rig.IsNormal);

        // Windows removes the filter itself in a crash. NVIDIA's level stays.
        rig.Want(80);
        rig = Restart(rig, VibranceMethod.Nvidia, new FakeVibrance(50, 50, 50));
        Check("crash with the filter, restarted with NVIDIA: clean", rig.IsNormal);
        rig.Want(80);
        rig = Restart(rig, VibranceMethod.Windows, new FakeVibrance(50, 80, 50));
        Check("crash with NVIDIA, restarted with the filter: restored", rig.IsNormal);
    }

    private static Rig Restart(Rig crashed, VibranceMethod method, FakeVibrance nvidia)
    {
        string marker = NewTempFile();
        File.Copy(crashed.Marker, marker);
        crashed.Want(null); // tidies up the "crashed" one's own file
        var rig = new Rig(method, nvidia, marker);
        rig.Want(null);
        return rig;
    }
}
