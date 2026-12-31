# Tarkov Gamma Adjuster

A Windows tray app that watches for Escape From Tarkov, Tarkov Arena or any other
program you add gaining/losing foreground focus and swaps the display's Gamma/Brightness/Contrast (via the
same low-level API NVIDIA Control Panel uses) accordingly, restoring your
normal settings the instant you tab out (or keeping them on, if you prefer).

Where this page says "Tarkov", the same goes for any game in your list.

## ⚠️ Read this before running with real values

`SetDeviceGammaRamp` is a legacy display API that has been observed to
trigger a driver reset (TDR) — momentary "no signal" on all monitors — on
some multi-monitor / modern-driver combinations. This build adds real
safety infrastructure to limit the blast radius and give you fast recovery,
but it does **not** eliminate the underlying fragility of the API itself.

At startup the app checks every monitor before it changes anything, and it
closes on any display error (see below). That can't rule out every problem,
so know how to recover first:

**If your display goes black or shows "no signal":** press **Win + Ctrl +
Shift + B** to restart the graphics driver. If that doesn't help within a few
seconds, hold the power button. Nothing the app changes survives a reboot.
More detail in [If your display goes black](#if-your-display-goes-black-or-shows-no-signal).

## How it works

- **Detection**: `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` — event-driven,
  fires instantly on focus change.
- **Adjustment**: `SetDeviceGammaRamp` / `GetDeviceGammaRamp` (gdi32.dll)
  against an explicit primary-display device context (via
  `EnumDisplayDevices` + `CreateDC`), rather than the ambiguous generic
  `"DISPLAY"` string or a whole-desktop `GetDC(0)`.
- **Config**: `config.json` next to the .exe.
- **Watchdog**: a background timer checks the display every few seconds and
  rewrites the ramp only if it doesn't match what should be showing.
- **Timeout-guarded applies**: all display calls happen on one background
  thread with a hard timeout. If a call doesn't return in time (a possible
  sign of a driver hang), the app doesn't block: it logs a critical warning
  and closes the app (see Errors). The normal ramp is written as soon as the
  stuck call returns.
- **Startup check**: when the app starts, nothing changes until every
  connected monitor passes a check: its normal ramp is written back (no
  visible change, or a repair if a crash left Tarkov's ramp on screen), read
  again and compared. A monitor whose ramp can't be read at all (some USB or
  virtual displays) is never written to: the app retries it for about 15
  seconds, in case Windows is still starting, then skips it. Tarkov's colors
  are never shown on a skipped monitor. A monitor connected later gets the
  same check before its first change, and so does vibrance. A pass only shows that your display
  driver responds; it can't show that stronger values are safe. A failed
  check counts as an error (see Errors), and the check has already written
  once by then.
- **Crash recovery**: `active-ramp.json` exists next to the exe while the
  Tarkov ramp may be on screen. If the app crashes, the next launch uses it to
  restore your normal ramp. Leave it alone; it is deleted automatically.
- **Vibrance (optional)**: makes colors stronger or weaker while Tarkov is
  focused, then puts them back to normal. With NVIDIA it uses digital vibrance on
  Tarkov's monitor only. Without it, it uses Windows' full-screen color filter,
  **which changes every monitor** (see the disclaimer below). It runs on its own
  background thread. `active-vibrance.json` is its crash-recovery file and is
  also deleted automatically.
- **Off and on**: `Ctrl+Alt+Home` instantly puts the display back to normal and
  keeps it that way. `Ctrl+Alt+End` turns the app back on. Pressing Home twice
  never turns it on. The tray menu can do both too. This page uses the default
  keys; you can [change them](#keybinds).
- **Errors**: if any display call fails, times out or fails the check, for
  gamma or vibrance, at startup or mid-game, the app puts colors back to
  normal and shows a message, then closes. The message has buttons to open
  a GitHub issue and to show `debug.log`: please report it and attach the log.
  The log holds the app's settings, your monitors' model IDs and what the app
  did, with times. It doesn't name other programs you use, and your Windows
  user folder is replaced with `%USERPROFILE%`. Logs from 1.0 did name other
  programs, so they are deleted when the new version starts.

## ⚠️ Disclaimer: the Windows color filter changes all your monitors

If your monitor isn't driven by an NVIDIA GPU (common on laptops, where the
Intel or AMD chip often drives the screen), vibrance uses Windows' full-screen
color filter instead of NVIDIA's. Windows can only apply that to **every monitor
at once**, so while Tarkov is focused your other screens change color too. They go
back to normal when you tab out.

- Gamma, brightness and contrast still only change Tarkov's monitor.
- It may cost some FPS or add input delay. Neither has been measured.
- It needs borderless windowed; exclusive fullscreen hasn't been tested.
- It won't look exactly like NVIDIA's vibrance at the same number.
- To avoid it, leave `Vibrance` out of your presets, or set `VibranceMethod` to
  `"Nvidia"`.

## Know your off switch

`Ctrl+Alt+Home` puts everything back to normal at once. If anything looks
wrong — flicker, lag, odd colors — press it immediately. If you're nervous
about a new machine, start with a preset close to normal (e.g. Gamma 1.05,
Brightness 0.01, Contrast 1.02) and work up from there.

## Install

1. Download the zip from the repo's Releases page and unzip it into its own
   folder. Nothing else needs installing (64-bit Windows 10 or 11).
2. Run `TarkovGammaAdjuster.exe`. Windows may warn about an unknown publisher,
   because the exe isn't signed.
3. Right-click the tray icon to pick a preset (double-click it for settings), then switch to Tarkov. Read
   the warning at the top first.

To update, replace only the exe and keep your `config.json`. Test mode from
1.0 is gone: an `IdentityTestMode` line left in your `config.json` is ignored.

To start it when you sign in, tick **Start with Windows** in Settings, on the **Behavior** tab. If you
move the app's folder, tick it again.

## Other games

Double-click the tray icon and open the **App List** tab. Type the game's `.exe`
name, open the list to pick a program that's running, or browse for it. Changes are
saved and used right away. All games use the preset that's selected.

The app only looks at which program is in front. It doesn't open, read or change
the game itself.

## Keeping the colors on when you tab out

Tick **Keep colors on when I tab out** in the tray menu, or press `Ctrl+Alt+Page Up`. The colors then stay on the
game's monitor until you untick it, close the game, turn the app off
(`Ctrl+Alt+Home`) or exit it. **Restore default gamma now** puts them back to normal
until you next switch to the game. If vibrance uses the Windows color filter, all
monitors stay changed.

## Keybinds

Double-click the tray icon and open the **Keybinds** tab. Click a key, then
press the new one. Changes are saved and used right away.

| Default | What it does |
|---|---|
| `Ctrl+Alt+Home` | Turn off (normal colors at once) |
| `Ctrl+Alt+End` | Turn on |
| `Ctrl+Alt+Page Down` | Next preset |
| `Ctrl+Alt+Page Up` | Keep colors on when you tab out: on or off |

Games and other programs don't get these keys while the app runs. That's why most
keys need Ctrl or Alt with them; F1 to F24, Pause and Scroll Lock work alone. The off
key can be changed but not removed, since it's your way out if the screen looks
wrong. If it can't be used when the app starts, `Ctrl+Alt+Home` is used instead.

## Build & run

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
# in the repo folder:
dotnet build
dotnet run
# or, for a standalone exe:
dotnet publish -c Release -r win-x64 --self-contained true
```

## If your display goes black or shows "no signal"

1. Press **Win + Ctrl + Shift + B** — forces a graphics driver restart.
2. If that doesn't help within a few seconds, hard-reboot (hold the power
   button). This is safe: nothing here persists across a reboot.
3. Once back, open the app's `debug.log` and check what the last few lines
   say before reporting/investigating further.

## Config reference

```json
{
  "ProcessNames": [ "EscapeFromTarkov", "EscapeFromTarkovArena" ],
  "Gamma": 1.35,
  "Brightness": 0.06,
  "Contrast": 1.15,
  "KeepOnWhenTabbedOut": false,
  "Hotkeys": {
    "TurnOff": "Ctrl+Alt+Home",
    "TurnOn": "Ctrl+Alt+End",
    "NextPreset": "Ctrl+Alt+Page Down",
    "KeepOn": "Ctrl+Alt+Page Up"
  },
  "WatchdogIntervalSeconds": 5,
  "ApplyTimeoutMilliseconds": 1500
}
```

- `ProcessNames`: the games to watch for (see [Other games](#other-games)). Tarkov
  and Tarkov Arena are included. The single `ProcessName` from 1.0 still works.
- `KeepOnWhenTabbedOut`: `true` keeps the colors on while the game is open but not in front.
- `Hotkeys`: see [Keybinds](#keybinds). `""` means no key.
- `WatchdogIntervalSeconds`: how often the app checks the display and corrects
  it if needed. Changing it requires a restart.
- `ApplyTimeoutMilliseconds`: how long a single gamma-ramp write is allowed
  to run before being treated as a possible hang.
- `Gamma` / `Brightness` / `Contrast`: 1.0 / 0 / 1.0 are neutral.
  `Brightness` is limited to -0.2 to 0.2. It lifts dark areas while keeping
  true black black, so small steps (0.01 to 0.02) are visible.
- `Vibrance` (optional): color strength, 0 to 100, on the same scale as NVIDIA
  Control Panel (50 is normal). Leave it out to keep vibrance unchanged. Any
  vibrance error closes the app, as with gamma. If colors ever stay too strong, exit the app
  (which removes the Windows filter), then set Digital vibrance back in NVIDIA
  Control Panel.
- `ShowPresetName`: shows the preset's name on screen for a moment when you switch
  with the hotkey, and a short note when you use the keep-colors-on key. It is an ordinary small window and doesn't touch the game. Set it
  to `false` if you'd rather have nothing drawn over the game.
- `VibranceMethod`: `"Auto"` (the default) uses NVIDIA where it works and the
  Windows color filter elsewhere. `"Nvidia"` never uses the filter. `"Windows"`
  always uses it, on **all monitors**.

### Presets

`Presets` is a list of named values. Pick one from the tray menu, or press
`Ctrl+Alt+Page Down` to switch to the next one, including in-game. The choice is
copied into `Gamma` / `Brightness` / `Contrast` / `Vibrance` and saved.

To make your own, double-click the tray icon and open the **Presets** tab:

1. Click **New**. It starts as a copy of the selected preset.
2. Type a name and move the sliders. Your changes show on screen as you make
   them: on Tarkov's monitor if the game is open and not minimized, otherwise on
   the monitor this window is on. The screen goes back to normal when you open
   another tab or window, or close this one. Tick **Vibrance** to include it in the preset.
   The sliders stop where Windows would refuse the values.
3. Click **Save and use** to use it in Tarkov. The window can stay open, so you can
   tab back out and adjust.

**Export...** saves your presets to a file, to share or move to another PC.
**Import...** adds presets from such a file, or from another `config.json`. It
skips ones you already have and ones that are too strong, and nothing is kept
until you save.

The editor doesn't allow a preset so strong that Windows may refuse it, and lowers
any it finds in your list (nothing is kept until you save). You can also
edit the list in `config.json` and choose **Reload config** on the **Behavior** tab. If a preset there is too
strong, the app says so and keeps gamma normal while it's selected:

```json
"Presets": [
  { "Name": "Bright shadows", "Gamma": 1.6, "Brightness": 0.02, "Contrast": 1.05 },
  { "Name": "NVIDIA-like", "Gamma": 1.2, "Brightness": 0.07, "Contrast": 1.2, "Vibrance": 80 }
]
```

## Multi-monitor note

The app changes the monitor Tarkov's window is on, whichever one that is,
and leaves the others alone. If Tarkov's window moves to another monitor,
the app notices in about half a second, puts the old monitor back to
normal, and changes the new one. If the app can't tell which monitor
Tarkov is on, it writes nothing rather than guess. When nothing is
changed, startup checks use the primary display.

To read a specific monitor's ramp with the read-only tool, run
`ReadRamp list` for the names, then `ReadRamp "label" ramps.csv \\.\DISPLAY2`.

## Files

- `Program.cs` — tray icon, watchdog, kill-switch wiring, lifecycle
- `ForegroundWatcher.cs` — WinEventHook wrapper, raises focus-change events
- `GammaRamp.cs` — builds, reads and writes the gamma ramp
- `GammaApplier.cs` — the single worker that decides when to write, with timeout guard
- `NvidiaVibrance.cs` — reads and sets digital vibrance through NVIDIA's driver
- `WindowsColorFilter.cs` — the same through Windows' full-screen color filter (all monitors)
- `VibranceChooser.cs` — picks one of the two
- `VibranceApplier.cs` — the single worker that decides when to change vibrance
- `RampMarker.cs` — crash-recovery file (`active-ramp.json`)
- `Hotkeys.cs` — the hotkey settings, and which keys can be used
- `SettingsWindow.cs` — the settings window and its tabs
- `KeybindsPage.cs` — the Keybinds tab
- `HotkeyWindow.cs` — invisible window owning the hotkeys
- `OnOffSwitch.cs` — tells "turned off by you" (reversible) from "stopped by a failure" (until restart)
- `DisplayHelper.cs` — finds the display Tarkov's window is on (or the primary) and identifies monitors
- `NativeMethods.cs` — P/Invoke declarations
- `MonitorMoveDetector.cs` — spots Tarkov's window moving to another monitor
- `AppListPage.cs` — the App List tab
- `BehaviorPage.cs` — the Behavior tab
- `PresetEditor.cs` — the Presets tab
- `app.ico` — the app and tray icon
- `PresetFile.cs` — reads and writes exported presets
- `PresetPopup.cs` — shows the preset's name after switching
- `StartupSetting.cs` — the Start with Windows choice
- `Config.cs` — loads/saves `config.json`
- `Logger.cs` — writes `debug.log` next to the exe (moved to `debug.old.log` at 1 MB)

## Tests

```powershell
dotnet run --project tests
```

Takes a few seconds. To run one group, add part of its name: `dotnet run --project tests -- vibrance`. The tests use pretend monitors, including ones that refuse
changes, get stuck or are unplugged, so they never change your real display. Run
them after every change.

## Tools (not part of the app build)

Run any of these with `dotnet run --project tools/<name>`.

- `ReadRamp` — read-only: prints a display's current gamma ramp. `list` shows display names.
- `ReadVibrance` — read-only: lists NVIDIA-driven displays and their digital vibrance.
- `TryVibrance` — changes the main monitor's NVIDIA digital vibrance for a few seconds, then puts it back. Example: `TryVibrance 80 5`. `TryVibrance check` only reads.
- `ReadIntelColor` — read-only: asks Intel's control library about each display's color pipeline. Needs a recent Intel driver.
- `TryColorFilter` — applies Windows' full-screen saturation filter for a few seconds, then removes it. Example: `TryColorFilter 1.8 10`. Add `no-reset` to check that Windows removes it when the program ends.
- `match-chart.html` — chart for matching curves by eye.

## License

Copyright (C) 2026 scoolice

This program is free software: you can redistribute it and/or modify it under
the terms of version 3 of the GNU General Public License, as published by the
Free Software Foundation. It comes with **no warranty**, to the extent the law
allows. See [LICENSE](LICENSE) for the full terms.
