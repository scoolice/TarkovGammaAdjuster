using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class RampTests
{
    private static readonly NativeMethods.RAMP Normal = GammaRampBuilder.Build(1, 0, 1);

    public static void Run()
    {
        Check("neutral values change nothing", Enumerable.Range(0, 256).All(i => Math.Abs(Normal.Red[i] - i * 257) <= 1));
        Check("black stays black with brightness up", GammaRampBuilder.Build(1, 0.2, 1).Red[0] == 0);
        Check("no curve ever goes down", ForAllValues((g, b, c) => IsRising(GammaRampBuilder.Build(g, b, c))));
        Check("allowed curves are inside Windows' own limit", ForAllValues((g, b, c) =>
        {
            var ramp = GammaRampBuilder.Build(g, b, c);
            return !GammaRampBuilder.IsWithinWindowsLimit(ramp) ||
                   Enumerable.Range(0, 256).All(i => Math.Abs(ramp.Red[i] - i * 257) <= 32768);
        }));

        Check("usual presets are allowed", IsAllowed(1.6, 0.02, 1.05) && IsAllowed(1.2, 0.07, 1.2) && IsAllowed(2, 0.1, 1.25));
        Check("2.5 / 0.2 / 1 is too strong", IsReplacedByNormal(2.5, 0.2, 1));
        Check("typing mistakes are too strong", IsReplacedByNormal(16, 0.02, 1.05) && IsReplacedByNormal(1.2, 0, 0) &&
                                               IsReplacedByNormal(1.2, 0, -1) && IsReplacedByNormal(0, 0, 1));
        Check("endless and missing numbers are too strong", IsReplacedByNormal(double.PositiveInfinity, 0, 1) &&
            IsReplacedByNormal(1, 0, double.PositiveInfinity) && IsReplacedByNormal(1, 0, double.NaN));
    }

    private static bool IsAllowed(double gamma, double brightness, double contrast) =>
        GammaRampBuilder.TryBuildAllowed(gamma, brightness, contrast, out var ramp) &&
        GammaRampBuilder.Matches(ramp, GammaRampBuilder.Build(gamma, brightness, contrast), 0);

    private static bool IsReplacedByNormal(double gamma, double brightness, double contrast) =>
        !GammaRampBuilder.TryBuildAllowed(gamma, brightness, contrast, out var ramp) && GammaRampBuilder.Matches(ramp, Normal, 0);

    private static bool IsRising(NativeMethods.RAMP ramp) => Enumerable.Range(1, 255).All(i => ramp.Red[i] >= ramp.Red[i - 1]);

    private static bool ForAllValues(Func<double, double, double, bool> check)
    {
        for (int gamma = 50; gamma <= 250; gamma += 10)
            for (int brightness = -20; brightness <= 20; brightness += 2)
                for (int contrast = 50; contrast <= 150; contrast += 10)
                    if (!check(gamma / 100.0, brightness / 100.0, contrast / 100.0)) return false;
        return true;
    }
}
