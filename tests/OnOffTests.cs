using static TarkovGammaAdjuster.Tests.Test;

namespace TarkovGammaAdjuster.Tests;

internal static class OnOffTests
{
    /// <summary>
    /// Both real workers and the real switch, joined the way Program.cs does it.
    /// If that changes, change this too.
    /// </summary>
    private sealed class FakeApp
    {
        private static readonly NativeMethods.RAMP Tarkov = GammaRampBuilder.Build(1.2, 0.07, 1.2);
        private static readonly NativeMethods.RAMP Normal = GammaRampBuilder.Build(1, 0, 1);

        public readonly FakeGamma Gamma = new(_ => Normal);
        public readonly FakeVibrance Vibrance = new(50, 50, 50);
        public readonly OnOffSwitch Switch = new();
        public int Stops;
        private readonly GammaApplier _gammaApplier;
        private readonly VibranceApplier _vibranceApplier;
        private volatile bool _focused;
        private volatile bool _checkPassed;

        public FakeApp(Action<FakeApp>? setUp = null) // setUp runs before the startup check
        {
            bool ShouldShow() => _checkPassed && _focused && Switch.AllowsChanges;
            _gammaApplier = new GammaApplier(Gamma, new RampMarkerStore(NewTempFile()), Tarkov, ShouldShow, () => 1,
                () => TimeSpan.FromMilliseconds(300));
            _gammaApplier.ApplyFailed += OnFailed;
            _gammaApplier.StartupCheckPassed += () => { _checkPassed = true; _vibranceApplier!.Request(); };
            _vibranceApplier = new VibranceApplier(Vibrance, NewTempFile(), () => ShouldShow() ? 80 : null, () => 1,
                () => TimeSpan.FromSeconds(2));
            _vibranceApplier.Failed += OnFailed; // any error closes the app
            _vibranceApplier.TimedOut += OnFailed;
            _vibranceApplier.CheckFailed += OnFailed;
            setUp?.Invoke(this);
            _gammaApplier.Start();
            _gammaApplier.RequestStartupCheck();
            _vibranceApplier.Start();
        }

        private void OnFailed(string reason)
        {
            if (!Switch.Fail()) return;
            Interlocked.Increment(ref Stops);
            Request(force: true);
        }

        private void Request(bool force)
        {
            _gammaApplier.Request("test", force);
            _vibranceApplier.Request();
        }

        public void TurnOff()
        {
            Switch.TurnOff();
            Request(force: true);
        }

        public void TurnOn()
        {
            if (Switch.AllowsChanges || !Switch.TryTurnOn()) return;
            Request(force: _focused);
        }

        public void Focus(bool focused)
        {
            _focused = focused;
            if (Switch.AllowsChanges) Request(force: true);
        }

        public void Watchdog() => Request(force: false);

        public bool ShowsTarkov => Settled() && GammaRampBuilder.Matches(Gamma["D2"], Tarkov, 0) && Vibrance.Level["D2"] == 80;
        public bool ShowsNormal => Settled() && GammaRampBuilder.Matches(Gamma["D2"], Normal, 0) && Vibrance.Level["D2"] == 50;

        private bool Settled()
        {
            _vibranceApplier.RequestAndWait(LongWait);
            Thread.Sleep(100); // no waiting request here: that would write, and hide a mistake
            return true;
        }
    }

    public static void Run()
    {
        OffAndOn();
        FailureWhileOff();
        StuckCall();
        FailedSelfTest();
    }

    private static void FailedSelfTest()
    {
        // The gamma driver keeps something else than what was written.
        var app = new FakeApp(a => a.Gamma.Keeps = ramp => { var kept = GammaRampBuilder.Build(1, 0, 1); kept.Red[128] ^= 0x4000; return kept; });
        app.Focus(true);
        Check("gamma self-test fails: stopped once", Until(() => app.Stops == 1) && app.Switch.HasFailed);
        Check("gamma self-test fails: vibrance never set either", Until(() => app.Vibrance.Level["D2"] == 50) &&
                                                               !app.Vibrance.Log.Any(w => w.Level == 80));
        app.TurnOn();
        app.Focus(true);
        Check("gamma self-test fails: End can't undo it", !app.Switch.AllowsChanges);

        // The vibrance driver keeps something else.
        app = new FakeApp(a => a.Vibrance.Keeps = level => level + 1);
        app.Focus(true);
        Check("vibrance self-test fails: stopped once", Until(() => app.Stops == 1) && app.Switch.HasFailed);
        Check("vibrance self-test fails: gamma back to normal",
            Until(() => GammaRampBuilder.Matches(app.Gamma["D2"], GammaRampBuilder.Build(1, 0, 1), 0)));
    }

    private static void OffAndOn()
    {
        var app = new FakeApp();
        app.Focus(true);
        Check("in Tarkov: colors on", app.ShowsTarkov);
        app.TurnOff();
        Check("Home: normal", app.ShowsNormal);
        app.TurnOff();
        app.TurnOff();
        Check("Home again: never turns it on", app.ShowsNormal && !app.Switch.AllowsChanges);
        app.Watchdog();
        app.Focus(false);
        app.Focus(true);
        Check("tabbing while off: normal", app.ShowsNormal);
        app.TurnOn();
        Check("End: colors back", app.ShowsTarkov);
        int writes = app.Gamma.Writes;
        app.TurnOn();
        Check("End when already on: nothing written", app.ShowsTarkov && app.Gamma.Writes == writes);

        app.TurnOff();
        app.Focus(false);
        app.TurnOn();
        Check("End outside Tarkov: stays normal", app.ShowsNormal);
        app.Focus(true);
        Check("then into Tarkov: colors on", app.ShowsTarkov);

        for (int i = 0; i < 200; i++)
        {
            app.TurnOff();
            app.TurnOn();
        }
        Check("200 fast presses, ending on", app.ShowsTarkov);
        app.TurnOff();
        Check("and off", app.ShowsNormal && app.Stops == 0);
    }

    private static void FailureWhileOff()
    {
        var app = new FakeApp();
        app.Focus(true);
        app.Gamma.Refuse = true;
        app.TurnOff();
        Check("restore refused after Home: stopped, once", Until(() => app.Stops == 1) && app.Switch.HasFailed);
        app.Gamma.Refuse = false;
        app.Watchdog();
        Check("the regular check finishes the restore", app.ShowsNormal);
        app.TurnOn();
        app.TurnOff();
        app.TurnOn();
        app.Focus(true);
        Check("End can't undo a failure", app.ShowsNormal && !app.Switch.AllowsChanges);
    }

    private static void StuckCall()
    {
        var app = new FakeApp();
        app.Gamma.NotStuck.Reset();
        app.Focus(true);
        app.TurnOff();
        app.TurnOn();
        Check("stuck call, Home and End before the time limit: stopped", Until(() => app.Switch.HasFailed));
        app.Gamma.NotStuck.Set();
        Check("normal once the call returns", app.ShowsNormal);
        app.TurnOn();
        Check("End can't undo that either", app.ShowsNormal);
    }
}
