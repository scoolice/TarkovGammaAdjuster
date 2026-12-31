// Runs every test and prints one line each. Exit code = number of failures.
// With part of a group's name, runs only that group.

using TarkovGammaAdjuster.Tests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Test.OnlyGroup = args.FirstOrDefault();

        Test.Group("Gamma ramp", RampTests.Run);
        Test.Group("Gamma on the right monitor", GammaApplierTests.Run);
        Test.Group("Vibrance", VibranceTests.Run);
        Test.Group("Windows color filter", ColorFilterTests.Run);
        Test.Group("Self-test before the first change", SelfTestTests.Run);
        Test.Group("Off, on and failures", OnOffTests.Run);
        Test.Group("Presets and their editor", PresetTests.Run);
        Test.Group("Windows, startup and log", AppTests.Run);

        Console.WriteLine($"\n{Test.Total - Test.Failed}/{Test.Total} passed");
        return Test.Failed;
    }
}
