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

        Logger.DeleteLogsNamingPrograms();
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

    private volatile bool _checkPassed; // every monitor passed the startup check; nothing changes before
    private volatile bool _configBroken; // config.json couldn't be read: change nothing until it's fixed
    private volatile bool _tarkovCurrentlyFocused;
    private readonly OnOffSwitch _switch = new(); // off by the user (reversible) or by a failure (until restart)
    private bool _valuesTooStrong; // Windows might refuse the current values, so the normal ramp is used instead
    private volatile bool _exiting;
    private int _exitStarted; // 1 once ExitApplication has begun, so it can only run once
    private readonly System.Windows.Forms.Timer _quickCheckTimer = new() { Interval = 200 };
    private readonly MonitorMoveDetector _moveDetector = new();
    private readonly PresetPopup _presetPopup = new();
    private readonly StartupSetting _startup = new(Environment.ProcessPath!);
    private SettingsWindow? _settingsWindow; // null when it isn't open
    private bool _wasKeptOn; // at the last quick check
    private volatile Preset? _preview; // what the editor shows on screen right now, null = nothing
    private volatile nint _editorWindow; // where the preview goes when Tarkov isn't open
    private int _forceNextCheck; // 1 = the next watchdog check writes even if the ramp looks right

    public TrayApplicationContext()
    {
        Logger.Log($"=== TarkovGammaAdjuster {Application.ProductVersion} starting ===");

        bool configOk = Config.TryLoad(out _config, out string configError);
        if (!configOk)
        {
            Logger.Log($"config.json could not be read, using safe defaults (file left as is): {configError}");
        }
        Logger.Log($"Loaded config: watching for {_config.DescribeGamesForLog()}, KeepOnWhenTabbedOut={_config.KeepOnWhenTabbedOut}, Gamma={_config.Gamma}, " +
                   $"Brightness={_config.Brightness}, Contrast={_config.Contrast}, Vibrance={_config.Vibrance?.ToString() ?? "unchanged"} ({_config.VibranceMethod})");
        _configBroken = !configOk;

        // Captures each monitor's normal ramp before it first writes to it, so
        // "restore" always means "back to how the user had it".
        _applier = new GammaApplier(
            new Win32DisplayGamma(),
            new RampMarkerStore(Path.Combine(AppContext.BaseDirectory, "active-ramp.json")),
            BuildTarkovRamp(),
            shouldUseTarkovRamp: ShouldShowTarkovColors,
            tarkovWindow: FindWindowToColor,
            timeout: () => ApplyTimeout) { IsPreview = () => _preview != null };
        _applier.ApplyFailed += OnApplyFailed;
        _applier.StartupCheckPassed += OnStartupCheckPassed;

        _vibrance = new VibranceApplier(
            new VibranceChooser(new NvidiaVibrance(), new WindowsColorFilter(), () => _config.VibranceMethod),
            Path.Combine(AppContext.BaseDirectory, "active-vibrance.json"),
            wantedLevel: () => ShouldShowTarkovColors() ? LimitVibrance(_preview is { } p ? p.Vibrance : _config.Vibrance) : null,
            tarkovWindow: FindWindowToColor,
            // The first call also starts NVIDIA's library, so allow a bit more.
            timeout: () => TimeSpan.FromMilliseconds(Math.Max(_config.ApplyTimeoutMilliseconds, 3000)));
        // Any error closes the app, vibrance included.
        _vibrance.Failed += OnApplyFailed;
        _vibrance.TimedOut += OnApplyFailed;
        _vibrance.CheckFailed += OnApplyFailed;

        // Invisible window that owns the hotkeys. Its events arrive on the UI thread.
        _hotkeyWindow = new HotkeyWindow();
        _hotkeyWindow.Pressed += OnHotkeyPressed;
        _hotkeyWindow.Show(); // must be "shown" (even though invisible) to get a handle and pump messages
        bool offKeyAsAsked = _hotkeyWindow.UseAll(_config.Hotkeys ?? new());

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
        var presetsItem = new ToolStripMenuItem(WithKeys("Presets", HotkeyAction.NextPreset));
        FillPresetsMenu(presetsItem);
        menu.Items.Add(presetsItem);
        menu.Items.Add("Settings...", null, (_, _) => OpenSettings());
        var keepOnItem = new ToolStripMenuItem(WithKeys("Keep colors on when I tab out", HotkeyAction.KeepOn));
        keepOnItem.Click += (_, _) => ToggleKeepOn();
        menu.Items.Add(keepOnItem);
        menu.Items.Add("Restore default gamma now", null, (_, _) => RestoreNow());
        var onOffItem = new ToolStripMenuItem(BuildOnOffText());
        onOffItem.Click += (_, _) =>
        {
            if (_switch.IsOff) TurnOn("tray menu");
            else TurnOff("tray menu");
        };
        menu.Items.Add(onOffItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());
        menu.Opening += (_, _) =>
        {
            statusItem.Text = BuildStatusText();
            FillPresetsMenu(presetsItem);
            presetsItem.Text = WithKeys("Presets", HotkeyAction.NextPreset);
            keepOnItem.Text = WithKeys("Keep colors on when I tab out", HotkeyAction.KeepOn);
            keepOnItem.Checked = _config.KeepOnWhenTabbedOut;
            onOffItem.Text = BuildOnOffText();
            onOffItem.Enabled = !_switch.HasFailed; // only a restart clears a failure
        };
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenSettings();
        };

        _watcher = new ForegroundWatcher(_config.GetUsableProcessNames());
        _watcher.FocusChanged += OnFocusChanged;

        // Nothing changes until every monitor passes this check: its normal ramp
        // is written back and read again. Also captures the normal ramps and
        // cleans up after a crash. A failure closes the app.
        Logger.Log("Checking every monitor before allowing changes.");
        _applier.Start();
        _applier.RequestStartupCheck();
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
            CheckForClosedGame();
            CheckForMonitorMove();
        };
        _quickCheckTimer.Start();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        if (!configOk)
        {
            _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
                "config.json has an error, so nothing will change on screen. Fix the file, then choose Reload config in Settings under Behavior.",
                ToolTipIcon.Warning);
        }
        else if (!offKeyAsAsked)
        {
            ShowOffKeyMessage();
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
        CanShowColors && (_tarkovCurrentlyFocused || IsKeptOn || _preview != null);

    /// <summary>
    /// The game isn't in front but still open, and the user wants its colors to
    /// stay. Doesn't look at the off switch; CanShowColors does. Any thread.
    /// </summary>
    private bool IsKeptOn => !_tarkovCurrentlyFocused && _config.KeepOnWhenTabbedOut && _watcher?.IsTargetOpen == true;

    private bool CanShowColors => _checkPassed && !_configBroken && _switch.AllowsChanges && !_exiting;

    /// <summary>
    /// The window whose monitor gets the colors: Tarkov's. The editor's preview
    /// uses its own window if Tarkov isn't open or is minimized. Any thread.
    /// </summary>
    private nint FindWindowToColor()
    {
        // The watcher is created after the workers, which may ask before it exists.
        nint tarkov = _watcher?.TargetWindow ?? 0;
        if (_preview == null) return tarkov;
        return tarkov != 0 && NativeMethods.IsWindow(tarkov) && !NativeMethods.IsIconic(tarkov) ? tarkov : _editorWindow;
    }

    private static int? LimitVibrance(int? level) => level == null ? null : Math.Clamp(level.Value, 0, 100);

    private NativeMethods.RAMP BuildTarkovRamp()
    {
        double used = GammaRampBuilder.LimitBrightness(_config.Brightness);
        if (used != _config.Brightness)
            Logger.Log($"Brightness {_config.Brightness} is outside the allowed range. Using {used}.");

        _valuesTooStrong = !GammaRampBuilder.TryBuildAllowed(_config.Gamma, _config.Brightness, _config.Contrast, out var ramp);
        if (_valuesTooStrong)
            Logger.Log($"Gamma {_config.Gamma}, Brightness {_config.Brightness}, Contrast {_config.Contrast} is too strong and Windows may refuse it. Using normal gamma instead.");
        return ramp;
    }

    private void ShowTooStrongMessage() =>
        _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
            "These values are too strong and Windows may refuse them, so gamma stays normal. " +
            "Pick another preset, or lower them in Settings.", ToolTipIcon.Warning);

    private string BuildTrayText()
    {
        // Kept short on purpose: NotifyIcon.Text throws if the tooltip is too
        // long. The longest result here is well under the strictest limit (63).
        string mode = _configBroken ? " [config error]" : !_checkPassed ? " [checking]" : "";
        string state = _switch.HasFailed ? "STOPPED, restart app"
            : _switch.IsOff ? "off"
            : _tarkovCurrentlyFocused ? "active"
            : IsKeptOn ? "staying on"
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
        if (_configBroken)
            return "config.json has an error: fix it, then Settings > Behavior > Reload config";
        if (!_checkPassed && !_switch.HasFailed)
            return "Checking your display...";

        string name = _config.FindActivePreset()?.Name ?? "Custom";
        return $"{name}: Gamma {_config.Gamma:0.###}, Brightness {GammaRampBuilder.LimitBrightness(_config.Brightness):0.###}, Contrast {_config.Contrast:0.###}" +
               (LimitVibrance(_config.Vibrance) is { } vibrance ? $", Vibrance {vibrance}%" : "") +
               (_valuesTooStrong ? " (too strong, not used)" : "");
    }

    private string BuildOnOffText()
    {
        if (_switch.HasFailed) return "Stopped after a display problem (restart the app)";
        return _switch.IsOff ? WithKeys("Turn on", HotkeyAction.TurnOn) : WithKeys("Turn off", HotkeyAction.TurnOff);
    }

    /// <summary>Adds the action's hotkey in brackets, if it has one.</summary>
    private string WithKeys(string text, HotkeyAction action)
    {
        string keys = Hotkey.ToText(_hotkeyWindow.GetKeys(action));
        return keys.Length == 0 ? text : $"{text} ({keys})";
    }

    /// <summary>How to turn the app back on, for messages.</summary>
    private string HowToTurnOn()
    {
        string keys = Hotkey.ToText(_hotkeyWindow.GetKeys(HotkeyAction.TurnOn));
        return keys.Length == 0 ? "Use the tray menu to turn it back on." : $"Press {keys} to turn it back on.";
    }

    private void ShowOffKeyMessage()
    {
        string keys = Hotkey.ToText(_hotkeyWindow.GetKeys(HotkeyAction.TurnOff));
        _trayIcon.ShowBalloonTip(5000, "Tarkov Gamma Adjuster",
            keys.Length == 0
                ? "The off key is taken by another program, so there is none right now. Choose one in Settings under Keybinds, or use the tray menu."
                : $"Your off key couldn't be used, so it's {keys} for now. You can change it in Settings under Keybinds.",
            ToolTipIcon.Warning);
    }

    private void OnHotkeyPressed(HotkeyAction action)
    {
        // Before anything else, and also while choosing keys: it has to work always.
        if (action == HotkeyAction.TurnOff) TurnOff("hotkey");
        if (_settingsWindow?.Keybinds.TakePressedHotkey(action) == true) return;

        switch (action)
        {
            case HotkeyAction.TurnOn: TurnOn("hotkey"); break;
            case HotkeyAction.NextPreset: SwitchToNextPreset(); break;
            case HotkeyAction.KeepOn:
                ToggleKeepOn();
                if (_config.ShowPresetName)
                    ShowPopup(_config.KeepOnWhenTabbedOut ? "Colors stay on when you tab out" : "Colors go back to normal when you tab out");
                break;
        }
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
                    $"Off. Your display is back to normal. {HowToTurnOn()}",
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
        if (tarkovFocused) ShowPreview(null); // the game shows what's saved, whichever window event comes first

        if (!_switch.AllowsChanges)
        {
            Logger.Log(_switch.HasFailed
                ? "Kill switch is engaged — ignoring focus change, staying neutral."
                : "Turned off — ignoring focus change, staying neutral.");
            return;
        }

        // Not forced when the colors stay: they are already showing, so this only
        // writes if switching windows reset them.
        if (IsKeptOn) _applier.Request("Tarkov lost focus, keeping colors on", force: false);
        else _applier.Request(tarkovFocused ? "Tarkov focused" : "Tarkov lost focus", force: true);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
    }

    private void WatchdogTick()
    {
        bool force = Interlocked.Exchange(ref _forceNextCheck, 0) == 1;
        _applier.Request(force ? "display settings changed" : "watchdog check", force);
        _vibrance.Request();
    }

    /// <summary>
    /// A game that closes in the background causes no focus change, so its colors
    /// would stay until the watchdog notices.
    /// </summary>
    private void CheckForClosedGame()
    {
        bool keptOn = IsKeptOn;
        if (_wasKeptOn && !keptOn && !_tarkovCurrentlyFocused)
        {
            _applier.Request("colors no longer kept on", force: false);
            _vibrance.Request();
            _trayIcon.Text = BuildTrayText();
        }
        _wasKeptOn = keptOn;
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

        nint monitor = NativeMethods.MonitorFromWindow(FindWindowToColor(), NativeMethods.MONITOR_DEFAULTTONULL);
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
    /// Every monitor passed the startup check, so changes are allowed now.
    /// Called on the gamma thread.
    /// </summary>
    private void OnStartupCheckPassed()
    {
        _checkPassed = true;
        _vibrance.Request();
        PostToUi(() => _trayIcon.Text = BuildTrayText());
        // The gamma thread goes on to bring the display up to date by itself.
    }

    /// <summary>
    /// Any failed or hung display call, gamma or vibrance, at startup or later:
    /// put colors back to normal, tell the user to report it, and close. A
    /// failed or hung call is what caused real problems before, so the app
    /// never carries on after one. Called on a background thread.
    /// </summary>
    private void OnApplyFailed(string reason)
    {
        if (_exiting) return;
        if (!_switch.Fail()) return; // already handling an error
        Logger.Log($"KILL SWITCH ENGAGED (reason: {reason}). Restoring normal colors, then closing.");
        _applier.Request($"kill switch: {reason}", force: true);
        _vibrance.Request();
        PostToUi(() => ShowErrorAndClose(reason));
    }

    private void ShowErrorAndClose(string reason)
    {
        if (_exiting) return;
        try
        {
            ShowErrorDialog(reason);
        }
        catch (Exception ex)
        {
            Logger.Log($"Error dialog failed: {ex.Message}");
        }
        finally
        {
            ExitApplication(); // always, even if the dialog failed; does nothing if Exit was chosen meanwhile
        }
    }

    private void ShowErrorDialog(string reason)
    {
        _trayIcon.Text = BuildTrayText();

        // The restore was asked for already; wait for it so the message can say how it went.
        bool restored = _applier.RequestAndWait("restore before closing", ApplyTimeout) &
                        _vibrance.RequestAndWait(ApplyTimeout);
        Logger.Log(restored ? "Normal colors confirmed before closing." : "WARNING: could not confirm normal colors before closing.");

        var report = new TaskDialogButton("Open an issue on GitHub") { AllowCloseDialog = false };
        report.Click += (_, _) => OpenInShell(BuildIssueUrl(reason));
        var log = new TaskDialogButton("Show debug.log") { AllowCloseDialog = false };
        log.Click += (_, _) => OpenInShell("explorer.exe", $"/select,\"{Logger.LogPath}\"");
        var close = new TaskDialogButton("Close");

        TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "Tarkov Gamma Adjuster",
            Heading = "A display error occurred, so the app will close",
            Text = $"Error: {reason}{Environment.NewLine}{Environment.NewLine}" +
                   (restored
                       ? "Your colors have been put back to normal."
                       : "The app couldn't confirm your colors are back to normal. If they look wrong, restart your PC.") +
                   $"{Environment.NewLine}{Environment.NewLine}Please open an issue on GitHub and attach debug.log, so this can be fixed. " +
                   "The log holds the app's settings, your monitors' model IDs and what the app did, with times. " +
                   "It doesn't name other programs or your Windows user." +
                   $"{Environment.NewLine}{Environment.NewLine}If your screen goes black, press Win+Ctrl+Shift+B.",
            Icon = TaskDialogIcon.Error,
            Buttons = { report, log, close },
            DefaultButton = report,
        }, TaskDialogStartupLocation.CenterScreen);
    }

    private static string BuildIssueUrl(string reason)
    {
        string title = $"Display error: {reason}";
        string body = $"**What were you doing when it happened?**{Environment.NewLine}{Environment.NewLine}{Environment.NewLine}" +
                      $"**Error:** {reason}{Environment.NewLine}" +
                      $"**App version:** {Application.ProductVersion}{Environment.NewLine}" +
                      $"**Windows:** {Environment.OSVersion.Version}{Environment.NewLine}{Environment.NewLine}" +
                      "Please attach debug.log (from the app's folder) by dragging it into this box.";
        return "https://github.com/scoolice/TarkovGammaAdjuster/issues/new" +
               $"?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }

    private static void OpenInShell(string target, string? arguments = null)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target)
            {
                Arguments = arguments ?? "",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not open {target}: {ex.Message}");
        }
    }

    private void RestoreNow()
    {
        // Also covers a missed focus event that left us thinking Tarkov is focused.
        _tarkovCurrentlyFocused = false;
        _watcher.ForgetTarget(); // or "keep colors on" would bring them straight back
        _applier.Request("manual restore", force: true);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
    }

    /// <summary>Rebuilt each time the menu opens, since the settings window can change the list.</summary>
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
        if (_config.ShowPresetName) ShowPopup(next.Name, _valuesTooStrong ? " (too strong, not used)" : "");
    }

    private void ShowPopup(string text, string extraNote = "")
    {
        try
        {
            string note = _configBroken ? " (config error)"
                : !_checkPassed ? " (checking display)"
                : !_switch.AllowsChanges ? " (off)"
                : extraNote;
            nint window = _watcher.TargetWindow;
            var screen = window != 0 && NativeMethods.IsWindow(window) ? Screen.FromHandle(window) : Screen.PrimaryScreen;
            if (screen != null) _presetPopup.ShowText(text + note, screen.Bounds);
        }
        catch (Exception ex)
        {
            Logger.Log($"Popup not shown: {ex.Message}"); // only a nicety, so carry on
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

    /// <summary>Called by the Behavior page. Returns an error, or null if it worked.</summary>
    private string? SetStartup(bool on)
    {
        try
        {
            _startup.Set(on);
            Logger.Log($"Start with Windows turned {(on ? "on" : "off")}.");
            return null;
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not change Start with Windows: {ex.Message}");
            return $"Could not change it: {ex.Message}";
        }
    }

    private void SwitchToPreset(Preset preset)
    {
        _config.UsePreset(preset);
        UpdateRamp();
        // Only forced in-game: anywhere else the normal ramp is already showing.
        _applier.Request($"preset '{preset.Name}'", force: _tarkovCurrentlyFocused);
        _vibrance.Request();
        if (_valuesTooStrong) ShowTooStrongMessage();
        Logger.Log($"Preset '{preset.Name}' selected: Gamma={preset.Gamma}, Brightness={preset.Brightness}, Contrast={preset.Contrast}, Vibrance={preset.Vibrance?.ToString() ?? "unchanged"}.");

        ChangeConfigFile(file => file.UsePreset(preset)); // remember the choice
    }

    /// <summary>Changes one thing in config.json, keeping other edits in it. Returns an error, or null if it worked.</summary>
    private static string? ChangeConfigFile(Action<Config> change)
    {
        if (!Config.TryLoad(out var onDisk, out string error))
        {
            Logger.Log($"Not saved, config.json could not be read: {error}");
            return $"config.json has an error. {error}";
        }
        try
        {
            change(onDisk);
            onDisk.Save();
            return null;
        }
        catch (Exception ex)
        {
            Logger.Log($"config.json not saved: {ex.Message}");
            return ex.Message;
        }
    }

    private void ToggleKeepOn()
    {
        bool on = !_config.KeepOnWhenTabbedOut;
        _config.KeepOnWhenTabbedOut = on;
        Logger.Log($"Keep colors on when tabbed out: {(on ? "on" : "off")}.");
        _applier.Request("keep-on setting changed", force: false);
        _vibrance.Request();
        _trayIcon.Text = BuildTrayText();
        if (ChangeConfigFile(file => file.KeepOnWhenTabbedOut = on) != null)
            _trayIcon.ShowBalloonTip(3000, "Tarkov Gamma Adjuster",
                "Changed for now, but it could not be saved for next time. See debug.log.", ToolTipIcon.Warning);
    }

    /// <summary>Called by the App List page. Returns an error, or null if it worked.</summary>
    private string? SaveGames(List<string> names)
    {
        if (ChangeConfigFile(file => file.ProcessNames = names) is { } error) return error;
        _config.ProcessNames = names;
        _watcher.SetTargets(_config.GetUsableProcessNames());
        Logger.Log($"Games changed. Watching for {_config.DescribeGamesForLog()}.");
        return null;
    }

    /// <summary>Called by the Keybinds page. Returns an error, or null if it worked.</summary>
    private string? ChangeHotkey(HotkeyAction action, Keys keys)
    {
        var before = _hotkeyWindow.GetKeys(action);
        if (_hotkeyWindow.TrySet(action, keys) is { } problem) return problem;
        if (ChangeConfigFile(file => (file.Hotkeys ??= new()).Set(action, Hotkey.ToText(keys))) is { } error)
        {
            _hotkeyWindow.TrySet(action, before);
            return $"Not saved: {error}";
        }
        Logger.Log($"Hotkey for '{Hotkey.Describe(action)}' changed to {(keys == Keys.None ? "none" : Hotkey.ToText(keys))}.");
        return null;
    }

    private string? ResetHotkeys()
    {
        var defaults = new HotkeySettings();
        if (ChangeConfigFile(file => file.Hotkeys = defaults) is { } error) return $"Not saved: {error}";
        _hotkeyWindow.UseAll(defaults);
        return Enum.GetValues<HotkeyAction>().Any(a => _hotkeyWindow.GetKeys(a) == Keys.None)
            ? "Reset, but the ones showing None are taken by another program."
            : null;
    }

    /// <summary>Opens the settings window or brings it to the front.</summary>
    private void OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(
                new PresetEditor(_config.GetUsablePresets(), _config.FindActivePreset, SavePresets, ShowPreview),
                new KeybindsPage(_hotkeyWindow.GetKeys, ChangeHotkey, ResetHotkeys),
                new AppListPage(_config.GetUsableProcessNames(), SaveGames),
                new BehaviorPage(IsStartupOn, SetStartup, ReloadConfig));
            _editorWindow = _settingsWindow.Handle;
            _settingsWindow.FormClosed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        _settingsWindow.WindowState = FormWindowState.Normal;
        _settingsWindow.Activate();
    }

    /// <summary>Gives the worker the ramp to use: the preview while there is one, otherwise the current values.</summary>
    private void UpdateRamp()
    {
        var ramp = BuildTarkovRamp(); // always, since it also checks the current values
        if (_preview is { } p) GammaRampBuilder.TryBuildAllowed(p.Gamma, p.Brightness, p.Contrast, out ramp);
        _applier.SetTarkovRamp(ramp);
    }

    /// <summary>
    /// Called by the Presets page while it is in view, at most about ten
    /// times a second. Null stops the preview. Uses the same worker, checks and
    /// off switch as the game does.
    /// </summary>
    private PresetEditor.PreviewResult ShowPreview(Preset? preset)
    {
        if (preset == null)
        {
            if (_preview == null) return new(false, null);
            _preview = null;
            UpdateRamp();
            Logger.Log("Preview ended.");
            _applier.Request("preview ended", force: true);
            _vibrance.Request();
            return new(false, null);
        }

        // The ramp first: the worker may look at any moment.
        GammaRampBuilder.TryBuildAllowed(preset.Gamma, preset.Brightness, preset.Contrast, out var ramp);
        _applier.SetTarkovRamp(ramp);
        _preview = preset;
        if (!CanShowColors)
        {
            return new(false, _switch.IsOff ? $"The app is off, so changes don't show on screen. {HowToTurnOn()}"
                : _configBroken ? "config.json has an error, so changes don't show on screen."
                : "Changes don't show on screen yet.");
        }
        _applier.Request(GammaApplier.PreviewReason, force: true);
        _vibrance.Request();

        nint shownOn = NativeMethods.MonitorFromWindow(FindWindowToColor(), NativeMethods.MONITOR_DEFAULTTONULL);
        return new(shownOn == NativeMethods.MonitorFromWindow(_editorWindow, NativeMethods.MONITOR_DEFAULTTONULL), null);
    }

    /// <summary>Called by the Presets page. Returns an error, or null if it worked.</summary>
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

    /// <summary>Called by the Behavior page. Returns what to tell the user.</summary>
    private string ReloadConfig()
    {
        if (!Config.TryLoad(out var fresh, out string error))
        {
            Logger.Log($"config.json could not be read, keeping current settings: {error}");
            return $"config.json has an error. Nothing was changed. {error}";
        }
        if (_settingsWindow?.Presets.CanReload() == false) return "Not reloaded.";

        _config.Gamma = fresh.Gamma;
        _config.Brightness = fresh.Brightness;
        _config.Contrast = fresh.Contrast;
        _config.Vibrance = fresh.Vibrance;
        _config.VibranceMethod = fresh.VibranceMethod;
        _config.Presets = fresh.Presets;
        _config.ShowPresetName = fresh.ShowPresetName;
        _config.WatchdogIntervalSeconds = fresh.WatchdogIntervalSeconds;
        _config.ApplyTimeoutMilliseconds = fresh.ApplyTimeoutMilliseconds;

        _config.ProcessNames = fresh.ProcessNames;
        _config.KeepOnWhenTabbedOut = fresh.KeepOnWhenTabbedOut;
        _watcher.SetTargets(_config.GetUsableProcessNames());
        bool offKeyAsAsked = _hotkeyWindow.UseAll(fresh.Hotkeys ?? new());
        // Or the window would still show, and save, the old list.
        _settingsWindow?.AppList.ShowNames(_config.GetUsableProcessNames());
        _settingsWindow?.Keybinds.ShowKeys();
        _settingsWindow?.Presets.ShowPresets(_config.GetUsablePresets());

        UpdateRamp();
        _configBroken = false;
        _applier.Request("config reloaded", force: false);
        _vibrance.Request();
        Logger.Log($"Config reloaded. Watching for {_config.DescribeGamesForLog()}. KeepOnWhenTabbedOut={_config.KeepOnWhenTabbedOut}.");
        if (!offKeyAsAsked) ShowOffKeyMessage();
        else if (_valuesTooStrong) ShowTooStrongMessage();
        _trayIcon.Text = BuildTrayText();
        return "config.json was reloaded.";
    }

    private void ExitApplication()
    {
        // The tray menu still works while the error dialog is open, so Exit
        // there and then Close in the dialog would otherwise run this twice.
        if (Interlocked.Exchange(ref _exitStarted, 1) == 1) return;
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
        _settingsWindow?.Dispose(); // no "save changes?" prompt, which could cancel the exit
        _hotkeyWindow.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        Application.Exit();
    }
}