# Tarkov Gamma Adjuster

A Windows tray app that watches for Escape From Tarkov gaining/losing
foreground focus and swaps the display's Gamma/Brightness/Contrast (via the
same low-level API NVIDIA Control Panel uses) accordingly, restoring your
normal settings the instant you tab out.

## ⚠️ Read this before running with real values

`SetDeviceGammaRamp` is a legacy display API that has been observed to
trigger a driver reset (TDR) — momentary "no signal" on all monitors — on
some multi-monitor / modern-driver combinations. This build adds real
safety infrastructure to limit the blast radius and give you fast recovery,
but it does **not** eliminate the underlying fragility of the API itself.

Before its first change to each monitor, the app runs a quick self-test (see
below). It can't rule out every problem, so know how to recover first:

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
  and trips the kill switch. The normal ramp is written as soon as the stuck
  call returns.
- **Self-test**: before the first change to each monitor in a session, the
  app writes that monitor's normal ramp back (no visible change, or a repair
  if a crash left Tarkov's ramp on screen), reads it again and checks it was
  kept. Vibrance gets the same check. Only then do your values apply. If the
  write is refused, hangs, can't be read back or comes back different, the
  app stops and puts colors back to normal, just like the kill switch.
  A pass only shows that your display driver responds. It can't show that
  stronger values are safe, and because the check itself writes once, a
  failed check may already have touched the display.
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
  never turns it on. The tray menu can do both too.
- **Kill switch**: if any display call fails or times out, the app puts the
  display back to normal and stays off until you restart it. `Ctrl+Alt+End`
  can't undo that.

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

## Being extra careful (optional)

You don't need this for normal use: the self-test runs on its own. If you want
to go step by step on a new machine anyway:

1. **Test mode.** Set `"IdentityTestMode": true` in `config.json`. Every change
   is then a no-op (Gamma 1.0 / Brightness 0 / Contrast 1.0, vibrance left
   alone), but the self-test still runs. Tab in and out of Tarkov a few times.
   You should see **no** change, and `debug.log` should show `Self-test passed`
   and a `Wrote ... ramp` line for each focus change, with no timeouts or
   kill-switch lines. When you're happy, choose **Turn off test mode** in the
   tray menu. It applies at once, no restart needed.
2. **Small nudge.** Pick or make a preset very close to normal (e.g. Gamma
   1.05, Brightness 0.01, Contrast 1.02) and test again.
3. **Increase gradually** toward your real values, retesting each step.

Either way, know your off switch: `Ctrl+Alt+Home`. If anything looks wrong —
flicker, lag, odd colors — press it immediately.

## Install

1. Download the zip from the repo's Releases page and unzip it into its own
   folder. Nothing else needs installing (64-bit Windows 10 or 11).
2. Run `TarkovGammaAdjuster.exe`. Windows may warn about an unknown publisher,
   because the exe isn't signed.
3. Right-click the tray icon to pick a preset, then switch to Tarkov. Read
   the warning at the top first.

To update, replace only the exe and keep your `config.json`. If you're coming
from 1.0, your `config.json` still has test mode on: choose **Turn off test
mode** in the tray menu once.

To start it when you sign in, tick **Start with Windows** in the tray menu. If you
move the app's folder, tick it again.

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
  "ProcessName": "EscapeFromTarkov",
  "Gamma": 1.35,
  "Brightness": 0.06,
  "Contrast": 1.15,
  "IdentityTestMode": false,
  "WatchdogIntervalSeconds": 5,
  "ApplyTimeoutMilliseconds": 1500
}
```

- `IdentityTestMode`: optional, `false` by default. When `true`, nothing
  visible changes; see [Being extra careful](#being-extra-careful-optional).
  The tray menu's **Turn off test mode** ends it at once.
- `WatchdogIntervalSeconds`: how often the app checks the display and corrects
  it if needed. Changing it requires a restart.
- `ApplyTimeoutMilliseconds`: how long a single gamma-ramp write is allowed
  to run before being treated as a possible hang.
- `Gamma` / `Brightness` / `Contrast`: 1.0 / 0 / 1.0 are neutral.
  `Brightness` is limited to -0.2 to 0.2. It lifts dark areas while keeping
  true black black, so small steps (0.01 to 0.02) are visible.
- `Vibrance` (optional): color strength, 0 to 100, on the same scale as NVIDIA
  Control Panel (50 is normal). Leave it out to keep vibrance unchanged. Off in
  test mode. If its self-test fails, the app stops, as with gamma. If a later
  change is refused, vibrance stays off until you restart the app and gamma
  keeps working. If colors ever stay too strong, exit the app
  (which removes the Windows filter), then set Digital vibrance back in NVIDIA
  Control Panel.
- `ShowPresetName`: shows the preset's name on screen for a moment when you switch
  with the hotkey. It is an ordinary small window and doesn't touch the game. Set it
  to `false` if you'd rather have nothing drawn over the game.
- `VibranceMethod`: `"Auto"` (the default) uses NVIDIA where it works and the
  Windows color filter elsewhere. `"Nvidia"` never uses the filter. `"Windows"`
  always uses it, on **all monitors**.

### Presets

`Presets` is a list of named values. Pick one from the tray menu, or press
`Ctrl+Alt+Page Down` to switch to the next one, including in-game. The choice is
copied into `Gamma` / `Brightness` / `Contrast` / `Vibrance` and saved.

To make your own, right-click the tray icon and choose **Edit presets...**:

1. Click **New**. It starts as a copy of the selected preset.
2. Type a name and move the sliders. The gray bars show the effect; your screen
   doesn't change while you drag. Tick **Vibrance** to include it in the preset;
   the bars can't show its effect.
3. Click **Save and use**, then click into Tarkov to see it. The window can stay
   open, so you can tab back out and adjust.

**Export...** saves your presets to a file, to share or move to another PC.
**Import...** adds presets from such a file, or from another `config.json`. It
skips ones you already have and ones that are too strong, and nothing is kept
until you save.

The editor won't save a preset so strong that Windows may refuse it. You can also
edit the list in `config.json` and choose Reload config. If a preset there is too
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
- `HotkeyWindow.cs` — invisible window owning the hotkeys
- `OnOffSwitch.cs` — tells "turned off by you" (reversible) from "stopped by a failure" (until restart)
- `DisplayHelper.cs` — finds the display Tarkov's window is on (or the primary) and identifies monitors
- `NativeMethods.cs` — P/Invoke declarations
- `MonitorMoveDetector.cs` — spots Tarkov's window moving to another monitor
- `PresetEditor.cs` — the Edit presets window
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

Takes a few seconds. The tests use pretend monitors, including ones that refuse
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
