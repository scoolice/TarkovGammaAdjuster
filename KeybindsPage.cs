namespace TarkovGammaAdjuster;

/// <summary>The Keybinds tab, for choosing the hotkeys. Every change is saved and used right away.</summary>
internal sealed class KeybindsPage : UserControl
{
    /// <summary>Saves and uses the keys (None = no key). Returns an error, or null if it worked.</summary>
    public delegate string? SetHandler(HotkeyAction action, Keys keys);

    private readonly Func<HotkeyAction, Keys> _getKeys;
    private readonly SetHandler _set;
    private readonly Func<string?> _reset;
    private readonly Dictionary<HotkeyAction, Button> _buttons = new();
    private readonly Label _message = new() { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(3, 8, 3, 8) };
    private HotkeyAction? _choosing; // waiting for the user to press keys for this one

    public KeybindsPage(Func<HotkeyAction, Keys> getKeys, SetHandler set, Func<string?> reset)
    {
        _getKeys = getKeys;
        _set = set;
        _reset = reset;

        BuildLayout();
        ShowKeys();
        ShowMessage("Click a key to change it. Games and other programs won't get these keys while the app runs, so pick ones you don't use.");
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 0, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var keys = new Button { Height = 28, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            keys.Click += (_, _) => StartChoosing(action);
            _buttons[action] = keys;
            root.Controls.Add(new Label { Text = Hotkey.Describe(action), AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            root.Controls.Add(keys, 1, row);
            if (action == HotkeyAction.TurnOff) continue; // always needs a key
            var clear = new Button { Text = "Clear", AutoSize = true };
            clear.Click += (_, _) => Change(action, Keys.None);
            root.Controls.Add(clear, 2, row);
        }

        int messageRow = root.RowCount++;
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_message, 0, messageRow);
        root.SetColumnSpan(_message, 3);

        int buttonRow = root.RowCount++;
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var reset = new Button { Text = "Reset to defaults", AutoSize = true };
        reset.Click += (_, _) => ResetAll();
        root.Controls.Add(reset, 0, buttonRow);
        Controls.Add(root);
    }

    /// <summary>Shows the keys that work now, also after config.json was reloaded.</summary>
    public void ShowKeys()
    {
        foreach (var (action, button) in _buttons)
        {
            string text = Hotkey.ToText(_getKeys(action));
            button.Text = _choosing == action ? "Press keys..." : text.Length == 0 ? "None" : text;
        }
    }

    private void StartChoosing(HotkeyAction action)
    {
        _choosing = action;
        ShowKeys();
        ShowMessage($"Press the new keys for '{Hotkey.Describe(action)}'. Esc cancels.");
    }

    private void StopChoosing(string message)
    {
        _choosing = null;
        ShowKeys();
        ShowMessage(message);
    }

    private void Change(HotkeyAction action, Keys keys)
    {
        string? error = _set(action, keys);
        string now = Hotkey.ToText(keys);
        StopChoosing(error ?? (now.Length == 0
            ? $"'{Hotkey.Describe(action)}' has no key now. The tray menu still has it."
            : $"Saved. '{Hotkey.Describe(action)}' is now {now}."));
    }

    private void ResetAll() => StopChoosing(_reset() ?? "All keys are back to the defaults.");

    /// <summary>
    /// Keys that are already one of the app's hotkeys never reach this page, so
    /// the app passes them on. Returns true if they were meant as a new choice.
    /// </summary>
    public bool TakePressedHotkey(HotkeyAction pressed)
    {
        if (_choosing is not { } choosing) return false;
        string keys = Hotkey.ToText(_getKeys(pressed));
        StopChoosing(pressed == choosing ? $"{keys} is what it already was." : $"{keys} is already used for '{Hotkey.Describe(pressed)}'.");
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_choosing is not { } action) return base.ProcessCmdKey(ref msg, keyData);

        var key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return true; // more to come
        if (keyData == Keys.Escape) StopChoosing("Nothing changed.");
        else Change(action, keyData);
        return true;
    }

    /// <summary>Another tab or window came to the front.</summary>
    public void StopWaiting()
    {
        if (_choosing != null) StopChoosing("Nothing changed.");
    }

    private void ShowMessage(string text) => _message.Text = text;
}
