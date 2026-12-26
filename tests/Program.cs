// Runs every test and prints one line each. Exit code = number of failures.

using TarkovGammaAdjuster.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();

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
