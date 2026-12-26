namespace TarkovGammaAdjuster;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Only one instance should ever own the display's gamma ramp at a time.
        // The old name is kept on purpose, so this can't run next to an exe from when
        // the app was called V2.
        using var singleInstance = new Mutex(true, "TarkovGammaAdjusterV2_SingleInstance", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("TarkovGammaAdjuster is already running (check your system tray).",
                "Already running", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApplicationContext());
    }
}

/// <summary>
/// ApplicationContext with no visible main window — just a tray icon (plus
/// an invisible HotkeyWindow for the hotkeys). Holds the "neutral" ramp
/// captured at startup so we can always restore the user's normal display
/// settings on exit, when Tarkov loses focus, or when the app is turned off.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly Config _config;
    private readonly ForegroundWatcher _watcher;
    private readonly HotkeyWindow _hotkeyWindow;
    private readonly System.Threading.Timer _watchdogTimer;
    private readonly TimeSpan _watchdogInterval;
    private readonly GammaApplier _applier; // the only thing that writes to the display

    private readonly VibranceApplier _vibrance; // the only thing that changes vibrance

    private volatile bool _vibranceFailed; // a change was refused: leave vibrance alone until restart
    private volatile bool _tarkovCurrentlyFocused;
    private readonly OnOffSwitch _switch = new(); // off by the user (reversible) or by a failure (until restart)
    private bool _valuesTooStrong; // Windows might refuse the current values, so the normal ramp is used instead
    private volatile bool _exiting;
    private readonly System.Windows.Forms.Timer _quickCheckTimer = new() { Interval = 200 };
    private readonly MonitorMoveDetector _moveDetector = new();
    private readonly PresetPopup _presetPopup = new();
    private readonly StartupSetting _startup = new(Environment.ProcessPath!);
    private PresetEditor? _presetEditor; // null when the window isn't open
    private int _forceNextCheck; // 1 = the next watchdog check writes even if the ramp looks right

    public TrayApplicationContext()
    {
        Logger.Log($"=== TarkovGammaAdjuster {Application.ProductVersion} starting ===");

        bool configOk = Config.TryLoad(out _config, out string configError);
        if (!configOk)
        {
            Logger.Log($"config.json could not be read, using safe defaults (file left as is): {configError}");
        }
        Logger.Log($"Loaded config: ProcessName='{_config.ProcessName}', Gamma={_config.Gamma}, " +
                   $"Brightness={_config.Brightness}, Contrast={_config.Contrast}, Vibrance={_config.Vibrance?.ToString() ?? "unchanged"} ({_config.VibranceMethod}), " +
                   $"IdentityTestMode={_config.IdentityTestMode}");

        if (_config.IdentityTestMode)
        {
            Logger.Log("Test mode is on: every change is a no-op (Gamma 1.0/Brightness 0/Contrast 1.0, vibrance untouched). " +
                       "\"Turn off test mode\" in the tray menu ends it right away.");
        }

        // Captures each monitor's normal ramp before it first writes to it, so
        // "restore" always means "back to how the user had it".
        _applier = new GammaApplier(
            new Win32DisplayGamma(),
            new RampMarkerStore(Path.Combine(AppContext.BaseDirectory, "active-ramp.json")),
            BuildTarkovRamp(),
            shouldUseTarkovRamp: ShouldShowTarkovColors,
            // The watcher is created further down; the worker only asks once it exists.
            tarkovWindow: () => _watcher?.TargetWindow ?? 0,
            timeout: () => ApplyTimeout);
        _applier.ApplyFailed += OnApplyFailed;

        _vibrance = new VibranceApplier(
            new VibranceChooser(new NvidiaVibrance(), new WindowsColorFilter(), () => _config.VibranceMethod),
            Path.Combine(AppContext.BaseDirectory, "active-vibrance.json"),
            wantedLevel: () => ShouldShowTarkovColors() && !_config.IdentityTestMode && !_vibranceFailed
                ? LimitVibrance(_config.Vibrance)
                : null,
            tarkovWindow: () => _watcher?.TargetWindow ?? 0,
            // The first call also starts NVIDIA's library, so allow a bit more.
            timeout: () => TimeSpan.FromMilliseconds(Math.Max(_config.ApplyTimeoutMilliseconds, 3000)));
        _vibrance.Failed += OnVibranceFailed;
        _vibrance.TimedOut += OnApplyFailed;
        _vibrance.CheckFailed += OnApplyFailed; // a failed self-test stops everything, like a stuck call

        // Invisible window that owns the hotkeys. Its events arrive on the UI thread.
        _hotkeyWindow = new HotkeyWindow();
        _hotkeyWindow.TurnOffPressed += () => TurnOff("Ctrl+Alt+Home");
        _hotkeyWindow.TurnOnPressed += () => TurnOn("Ctrl+Alt+End");
        _hotkeyWindow.NextPresetPressed += SwitchToNextPreset;
        _hotkeyWindow.Show(); // must be "shown" (even though invisible) to get a handle and pump messages

        _trayIcon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
            Text = BuildTrayText()
        };

        var menu = new ContextMenuStrip();

        // Read-only status line, refreshed every time the menu is opened so it
        // always reflects the currently loaded config, not just what was true
        // at startup.
        var statusItem = new ToolStripMenuItem(BuildStatusText()) { Enabled = false };
        menu.Items.Add(statusItem);
        menu.Items.Add(new ToolStripSeparator());
        var presetsItem = new ToolStripMenuItem("Presets (Ctrl+Alt+Page Down)");
        FillPresetsMenu(presetsItem);
        menu.Items.Add(presetsItem);
        menu.Items.Add("Edit presets...", null, (_, _) => OpenPresetEditor());
        menu.Items.Add("Reload config", null, (_, _) => ReloadConfig());
        menu.Items.Add("Restore default gamma now", null, (_, _) => RestoreNow());
        var testModeItem = new ToolStripMenuItem("Turn off test mode") { Visible = _config.IdentityTestMode };
        testModeItem.Click += (_, _) => TurnOffTestMode();
        menu.Items.Add(testModeItem);
        var onOffItem = new ToolStripMenuItem(BuildOnOffText());
        onOffItem.Click += (_, _) =>
        {
            if (_switch.IsOff) TurnOn("tray menu");
            else TurnOff("tray menu");
        };
        menu.Items.Add(onOffItem);
        var startupItem = new ToolStripMenuItem("Start with Windows");
        startupItem.Click += (_, _) => ToggleStartup();
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        menu.Opening += (_, _) =>
        {
            statusItem.Text = BuildStatusText();
            FillPresetsMenu(presetsItem);
            testModeItem.Visible = _config.IdentityTestMode; // Reload config can turn it back on
            startupItem.Checked = IsStartupOn();
            onOffItem.Text = BuildOnOffText();
            onOffItem.Enabled = !_switch.HasFailed; // only a restart clears a failure
        };
        _trayIcon.ContextMenuStrip = menu;

        _watcher = new ForegroundWatcher(_config.ProcessName);
        _watcher.FocusChanged += OnFocusChanged;

        // First check: captures the normal ramp, and cleans up after a crash.
        // Writes nothing if the display is already normal.
        _applier.Start();
        _applier.Request("startup", force: false);
        _vibrance.Start();
        _vibrance.Request();
        _watcher.Start();

        // Watchdog: periodically checks that the display shows what it should,
        // and only writes if it doesn't (e.g. after a driver reset).
        _watchdogInterval = TimeSpan.FromSeconds(Math.Max(_config.WatchdogIntervalSeconds, 2));
        _watchdogTimer = new System.Threading.Timer(_ => WatchdogTick(), null, _watchdogInterval, _watchdogInterval);
        Logger.Log($"Watchdog started, interval={_watchdogInterval.TotalSeconds}s.");

        // Notices a wrong focus event, or Tarkov moving to another monitor, much
        // sooner than the watchdog would. Only looks; writes nothing by itself.
        _quickCheckTimer.Tick += (_, _) =>
        {
            _watcher.Recheck();
            CheckForMonitorMove();
        };
        _quickCheckTimer.Start();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        if (!configOk)
        {
            _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
                "config.json has an error, so the app is in test mode (no visible change). Fix the file, then choose Reload config.",
                ToolTipIcon.Warning);
        }
        else if (_valuesTooStrong)
        {
            ShowTooStrongMessage();
        }
    }

    private static Icon LoadIcon()
    {
        using var file = typeof(TrayApplicationContext).Assembly.GetManifestResourceStream("app.ico");
        return file == null ? SystemIcons.Application : new Icon(file, SystemInformation.SmallIconSize);
    }

    private TimeSpan ApplyTimeout =>
        TimeSpan.FromMilliseconds(Math.Max(_config.ApplyTimeoutMilliseconds, 250));

    private bool ShouldShowTarkovColors() =>
        _tarkovCurrentlyFocused && _switch.AllowsChanges && !_exiting;

    private static int? LimitVibrance(int? level) => level == null ? null : Math.Clamp(level.Value, 0, 100);

    private NativeMethods.RAMP BuildTarkovRamp()
    {
        double used = GammaRampBuilder.LimitBrightness(_config.Brightness);
        if (used != _config.Brightness)
            Logger.Log($"Brightness {_config.Brightness} is outside the allowed range. Using {used}.");

        _valuesTooStrong = false;
        if (_config.IdentityTestMode) return GammaRampBuilder.Build(1.0, 0.0, 1.0);

        _valuesTooStrong = !GammaRampBuilder.TryBuildAllowed(_config.Gamma, _config.Brightness, _config.Contrast, out var ramp);
        if (_valuesTooStrong)
            Logger.Log($"Gamma {_config.Gamma}, Brightness {_config.Brightness}, Contrast {_config.Contrast} is too strong and Windows may refuse it. Using normal gamma instead.");
        return ramp;
    }

    private void ShowTooStrongMessage() =>
        _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
            "These values are too strong and Windows may refuse them, so gamma stays normal. " +
            "Pick another preset, or lower them in Edit presets.", ToolTipIcon.Warning);

    private string BuildTrayText()
    {
        // Kept short on purpose: NotifyIcon.Text throws if the tooltip is too
        // long. The longest result here is well under the strictest limit (63).
        string mode = _config.IdentityTestMode ? " [TEST MODE]" : "";
        string state = _switch.HasFailed ? "STOPPED, restart app"
            : _switch.IsOff ? "off"
            : _tarkovCurrentlyFocused ? "active"
            : "idle";
        return $"Tarkov Gamma{mode} - {state}";
    }

    /// <summary>
    /// Runs a tray-icon update on the UI thread, from any thread. Never blocks
    /// the caller and never throws, so a UI problem can't get in the way of the
    /// gamma-ramp safety code that calls it.
    /// </summary>
    private void PostToUi(Action action)
    {
        try
        {
            // _hotkeyWindow is used because its handle exists from startup. The
            // tray menu has no handle until it is first opened.
            _hotkeyWindow.BeginInvoke(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Logger.Log($"Tray UI update failed: {ex.Message}");
                }
            });
        }
        catch (InvalidOperationException ex)
        {
            // The window is already gone, i.e. the app is shutting down.
            Logger.Log($"Tray UI update skipped: {ex.Message}");
        }
    }

    private string BuildStatusText()
    {
        if (_config.IdentityTestMode)
            return "Values: test mode (no change)";

        string name = _config.FindActivePreset()?.Name ?? "Custom";
        return $"{name}: Gamma {_config.Gamma:0.###}, Brightness {GammaRampBuilder.LimitBrightness(_config.Brightness):0.###}, Contrast {_config.Contrast:0.###}" +
               (LimitVibrance(_config.Vibrance) is { } vibrance ? $", Vibrance {vibrance}%" : "") +
               (_valuesTooStrong ? " (too strong, not used)" : "");
    }

    /// <summary>
    /// Ends test mode right away and remembers that. Shown only while test mode
    /// is on, which also gives anyone updating from 1.0 (whose config.json
    /// still says true) a way out without editing the file. No restart is
    /// needed: each monitor's self-test runs before its first real change.
    /// </summary>
    private void TurnOffTestMode()
    {
        if (!_config.IdentityTestMode) return; // nothing to do

        if (!Config.TryLoad(out var onDisk, out string error))
        {
            ShowConfigError(error); // saving now would wipe the user's settings
            return;
        }
        onDisk.IdentityTestMode = false;
        onDisk.Save();
        _config.IdentityTestMode = false;

        _applier.SetTarkovRamp(BuildTarkovRamp());
        _applier.Request("test mode turned off", force: _tarkovCurrentlyFocused);
        _vibrance.Request();
        Logger.Log("Test mode turned off from the tray menu, now and for later starts.");
        _trayIcon.Text = BuildTrayText();
        _trayIcon.ShowBalloonTip(3000, "Tarkov Gamma Adjuster",
            "Test mode is off. Your values apply the next time Tarkov is in front.", ToolTipIcon.Info);
    }

    private string BuildOnOffText()
    {
        if (_switch.HasFailed) return "Stopped after a display problem (restart the app)";
        return _switch.IsOff ? "Turn on (Ctrl+Alt+End)" : "Turn off (Ctrl+Alt+Home)";
    }

    /// <summary>
    /// The panic button. Never blocks, and always asks for a normal-ramp write,
    /// even if the app is already off, so pressing it again retries the restore.
    /// </summary>
    private void TurnOff(string source)
    {
        bool wasOn = _switch.AllowsChanges;
        _switch.TurnOff();
        Logger.Log($"TURNED OFF ({source}). Forcing the normal ramp and ignoring Tarkov until turned on.");
        _applier.Request($"turned off: {source}", force: true);
        _vibrance.Request();
        PostToUi(() =>
        {
            _trayIcon.Text = BuildTrayText();
            if (wasOn)
                _trayIcon.ShowBalloonTip(3000, "Tarkov Gamma Adjuster",
                    "Off. Your display is back to normal. Press Ctrl+Alt+End to turn it back on.",
                    ToolTipIcon.Info);
        });
    }

    private void TurnOn(string source)
    {
        if (_switch.AllowsChanges) return; // already on
        if (!_switch.TryTurnOn())
        {
            Logger.Log($"Not turning on ({source}): a display call failed earlier. Restart the app.");
            _trayIcon.ShowBalloonTip(3000, "Tarkov Gamma Adjuster",
                "Can't turn on after a display problem. Restart the app first.", ToolTipIcon.Warning);
            return;
        }
        Logger.Log($"TURNED ON ({source}).");
        // Only forced in-game: anywhere else the normal ramp is already showing.
        _applier.Request($"turned on: {source}", force: _tarkovCurrentlyFocused);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
    }

    private void OnFocusChanged(bool tarkovFocused)
    {
        Logger.Log($"OnFocusChanged fired: tarkovFocused={tarkovFocused}");
        _tarkovCurrentlyFocused = tarkovFocused;

        if (!_switch.AllowsChanges)
        {
            Logger.Log(_switch.HasFailed
                ? "Kill switch is engaged — ignoring focus change, staying neutral."
                : "Turned off — ignoring focus change, staying neutral.");
            return;
        }

        _applier.Request(tarkovFocused ? "Tarkov focused" : "Tarkov lost focus", force: true);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
    }

    private void WatchdogTick()
    {
        bool force = Interlocked.Exchange(ref _forceNextCheck, 0) == 1;
        _applier.Request(force ? "display settings changed" : "watchdog check", force);
        _vibrance.Request();
    }

    /// <summary>Only looks at where the window is. Asks for a write once per actual move.</summary>
    private void CheckForMonitorMove()
    {
        if (!ShouldShowTarkovColors())
        {
            _moveDetector.Reset();
            return;
        }

        // The displays just changed: leave the driver alone and let the watchdog
        // handle it once things have settled.
        if (Volatile.Read(ref _forceNextCheck) == 1) return;

        nint monitor = NativeMethods.MonitorFromWindow(_watcher.TargetWindow, NativeMethods.MONITOR_DEFAULTTONULL);
        if (!_moveDetector.HasMoved(monitor)) return;
        _applier.Request("Tarkov moved to another monitor", force: false);
        _vibrance.Request();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Windows may report the old ramp even though the display was reset, so
        // make the next check write regardless. Restarting the countdown leaves
        // the driver alone while it is still settling.
        Logger.Log("Display settings changed.");
        Interlocked.Exchange(ref _forceNextCheck, 1);
        if (!_exiting) _watchdogTimer.Change(_watchdogInterval, _watchdogInterval);
    }

    /// <summary>
    /// A failed or hung display call is what caused real problems before, so trip
    /// the kill switch rather than keep trying. This also counts while the app is
    /// turned off, so it can't be turned back on after a failed restore.
    /// Called on a background thread.
    /// </summary>
    private void OnApplyFailed(string reason)
    {
        if (_exiting) return;
        if (!_switch.Fail()) return; // already stopped; the watchdog keeps retrying neutral
        EngageKillSwitch(reason);
    }

    /// <summary>
    /// Vibrance is an extra, so if the system refuses it, carry on with gamma only.
    /// Called on the vibrance thread. The watchdog keeps trying to restore.
    /// </summary>
    private void OnVibranceFailed(string reason)
    {
        if (_vibranceFailed || _exiting) return;
        _vibranceFailed = true;
        Logger.Log($"Vibrance turned off until restart: {reason}.");
        _vibrance.Request();
        PostToUi(() => _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
            "Vibrance could not be changed, so it is off until you restart the app. Gamma still works. " +
            "If colors look too strong, exit the app, then check Digital vibrance in NVIDIA Control Panel.",
            ToolTipIcon.Warning));
    }

    /// <summary>
    /// May be called from any thread and never blocks. Once the switch has failed the
    /// Tarkov ramp can't be chosen again, and the neutral ramp is the next write.
    /// </summary>
    private void EngageKillSwitch(string reason)
    {
        Logger.Log($"KILL SWITCH ENGAGED (reason: {reason}). Forcing neutral ramp and disabling further Tarkov-ramp applies until restart.");
        _applier.Request($"kill switch: {reason}", force: true);
        _vibrance.Request();
        PostToUi(() =>
        {
            _trayIcon.Text = BuildTrayText();
            // A self-test may already have written once, so don't promise the
            // monitor was left untouched, and keep the recovery keys in view.
            string text = reason.Contains("self-test")
                ? $"Your display didn't pass the check before the first change ({reason}). " +
                  "The app stopped and put colors back to normal. If the screen goes black, press Win+Ctrl+Shift+B."
                : $"Kill switch engaged ({reason}). Display forced to normal. Restart the app to re-enable.";
            _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster", text, ToolTipIcon.Warning);
        });
    }

    private void RestoreNow()
    {
        // Also covers a missed focus event that left us thinking Tarkov is focused.
        _tarkovCurrentlyFocused = false;
        _applier.Request("manual restore", force: true);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
    }

    /// <summary>Rebuilt each time the menu opens, since Reload config can change the list.</summary>
    private void FillPresetsMenu(ToolStripMenuItem presetsItem)
    {
        presetsItem.DropDownItems.Clear();
        var active = _config.FindActivePreset();
        foreach (var preset in _config.GetUsablePresets())
        {
            // "&&" shows as a plain "&"; a single one would mark a shortcut letter.
            var item = new ToolStripMenuItem(preset.Name.Replace("&", "&&")) { Checked = preset == active };
            item.Click += (_, _) => SwitchToPreset(preset);
            presetsItem.DropDownItems.Add(item);
        }
        presetsItem.Enabled = presetsItem.DropDownItems.Count > 0;
    }

    private void SwitchToNextPreset()
    {
        var next = _config.FindNextPreset();
        if (next == null) return;
        SwitchToPreset(next);
        if (_config.ShowPresetName) ShowPresetName(next.Name);
    }

    private void ShowPresetName(string name)
    {
        try
        {
            string note = _config.IdentityTestMode ? " (test mode)"
                : !_switch.AllowsChanges ? " (off)"
                : _valuesTooStrong ? " (too strong, not used)"
                : "";
            nint window = _watcher.TargetWindow;
            var screen = window != 0 && NativeMethods.IsWindow(window) ? Screen.FromHandle(window) : Screen.PrimaryScreen;
            if (screen != null) _presetPopup.ShowText(name + note, screen.Bounds);
        }
        catch (Exception ex)
        {
            Logger.Log($"Preset name not shown: {ex.Message}"); // only a nicety, so carry on
        }
    }

    private bool IsStartupOn()
    {
        try
        {
            return _startup.IsOn;
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not read the Start with Windows setting: {ex.Message}");
            return false;
        }
    }

    private void ToggleStartup()
    {
        try
        {
            bool on = !_startup.IsOn;
            _startup.Set(on);
            Logger.Log($"Start with Windows turned {(on ? "on" : "off")}.");
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not change Start with Windows: {ex.Message}");
            _trayIcon.ShowBalloonTip(3000, "Tarkov Gamma Adjuster",
                "Could not change Start with Windows. See debug.log.", ToolTipIcon.Warning);
        }
    }

    private void SwitchToPreset(Preset preset)
    {
        _config.UsePreset(preset);
        _applier.SetTarkovRamp(BuildTarkovRamp());
        // Only forced in-game: anywhere else the normal ramp is already showing.
        _applier.Request($"preset '{preset.Name}'", force: _tarkovCurrentlyFocused);
        _vibrance.Request();
        if (_valuesTooStrong) ShowTooStrongMessage();
        Logger.Log($"Preset '{preset.Name}' selected: Gamma={preset.Gamma}, Brightness={preset.Brightness}, Contrast={preset.Contrast}, Vibrance={preset.Vibrance?.ToString() ?? "unchanged"}.");

        // Remember the choice. Start from the file so other edits in it are kept.
        if (!Config.TryLoad(out var onDisk, out string error))
        {
            Logger.Log($"Preset choice not saved, config.json could not be read: {error}");
            return;
        }
        try
        {
            onDisk.UsePreset(preset);
            onDisk.Save();
        }
        catch (Exception ex)
        {
            Logger.Log($"Preset choice not saved: {ex.Message}");
        }
    }

    private void OpenPresetEditor()
    {
        if (_presetEditor != null)
        {
            _presetEditor.WindowState = FormWindowState.Normal;
            _presetEditor.Activate();
            return;
        }

        _presetEditor = new PresetEditor(_config.GetUsablePresets(), _config.FindActivePreset, _config.IdentityTestMode, SavePresets);
        _presetEditor.FormClosed += (_, _) => _presetEditor = null;
        _presetEditor.Show();
        _presetEditor.Activate();
    }

    /// <summary>Called by the preset editor. Returns an error, or null if it worked.</summary>
    private string? SavePresets(List<Preset> presets, Preset? use)
    {
        // Start from the file so other edits in it are kept.
        if (!Config.TryLoad(out var onDisk, out string error)) return $"config.json has an error. {error}";
        try
        {
            onDisk.Presets = presets;
            onDisk.Save();
        }
        catch (Exception ex)
        {
            Logger.Log($"Presets not saved: {ex.Message}");
            return ex.Message;
        }

        _config.Presets = presets;
        Logger.Log($"Presets saved from the editor ({presets.Count}).");
        if (use != null) SwitchToPreset(use);
        return null;
    }

    private void ShowConfigError(string error)
    {
        Logger.Log($"config.json could not be read, keeping current settings: {error}");
        _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
            $"config.json has an error. Nothing was changed. {error}", ToolTipIcon.Warning);
    }

    private void ReloadConfig()
    {
        if (!Config.TryLoad(out var fresh, out string error))
        {
            ShowConfigError(error);
            return;
        }

        bool wasIdentityMode = _config.IdentityTestMode;

        _config.Gamma = fresh.Gamma;
        _config.Brightness = fresh.Brightness;
        _config.Contrast = fresh.Contrast;
        _config.Vibrance = fresh.Vibrance;
        _config.VibranceMethod = fresh.VibranceMethod;
        _config.Presets = fresh.Presets;
        _config.ShowPresetName = fresh.ShowPresetName;
        _config.IdentityTestMode = fresh.IdentityTestMode;
        _config.WatchdogIntervalSeconds = fresh.WatchdogIntervalSeconds;
        _config.ApplyTimeoutMilliseconds = fresh.ApplyTimeoutMilliseconds;

        // A blank name would never match anything useful, so keep the old one.
        if (!string.IsNullOrWhiteSpace(fresh.ProcessName))
        {
            _config.ProcessName = fresh.ProcessName;
            _watcher.TargetProcessName = fresh.ProcessName;
        }

        _applier.SetTarkovRamp(BuildTarkovRamp());
        Logger.Log($"Config reloaded. ProcessName='{_config.ProcessName}', IdentityTestMode={_config.IdentityTestMode} (was {wasIdentityMode}).");
        if (_valuesTooStrong) ShowTooStrongMessage();
        else _trayIcon.ShowBalloonTip(1500, "Tarkov Gamma Adjuster", "Config reloaded.", ToolTipIcon.Info);
        _trayIcon.Text = BuildTrayText();
    }

    private void ExitApplication()
    {
        Logger.Log("Exiting — restoring neutral ramp.");
        _exiting = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _watchdogTimer.Dispose();
        _quickCheckTimer.Dispose();
        if (!_applier.RequestAndWait("app exit", ApplyTimeout))
        {
            Logger.Log("WARNING: could not confirm the neutral ramp was restored before exit.");
        }
        if (!_vibrance.RequestAndWait(ApplyTimeout))
        {
            Logger.Log("WARNING: could not confirm vibrance was restored before exit. The next start will check it.");
        }
        _watcher.Dispose();
        _presetPopup.Dispose();
        _presetEditor?.Dispose(); // no "save changes?" prompt, which could cancel the exit
        _hotkeyWindow.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        Application.Exit();
    }
}