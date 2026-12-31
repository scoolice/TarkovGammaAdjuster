namespace TarkovGammaAdjuster;

/// <summary>The Behavior tab: Start with Windows, and reading config.json again.</summary>
internal sealed class BehaviorPage : UserControl
{
    /// <summary>Turns Start with Windows on or off. Returns an error, or null if it worked.</summary>
    public delegate string? StartupHandler(bool on);

    private readonly Func<bool> _isStartupOn;
    private readonly CheckBox _startup = new() { Text = "Start with Windows", AutoSize = true, AutoCheck = false };
    private readonly Label _message = new() { AutoSize = true, Margin = new Padding(3, 16, 3, 3) };

    /// <summary>Reload returns what to tell the user.</summary>
    public BehaviorPage(Func<bool> isStartupOn, StartupHandler setStartup, Func<string> reload)
    {
        _isStartupOn = isStartupOn;

        // The box only follows what Windows has stored, so it can't show something that isn't true.
        _startup.Click += (_, _) =>
        {
            bool on = !_startup.Checked;
            string? error = setStartup(on);
            ShowState();
            _message.Text = error ?? (on ? "The app now starts when you sign in." : "The app no longer starts by itself.");
        };
        var reloadButton = new Button { Text = "Reload config", AutoSize = true, Margin = new Padding(3, 20, 3, 3) };
        reloadButton.Click += (_, _) => _message.Text = reload();

        var root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8), AutoScroll = true };
        root.Controls.AddRange(
        [
            _startup,
            Explain("If you move the app's folder, tick this again."),
            reloadButton,
            Explain("Only needed after editing config.json by hand."),
            _message
        ]);
        Controls.Add(root);
        ShowState();
    }

    private static Label Explain(string text) => new() { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText };

    /// <summary>Looks at the setting again: Task Manager or another copy of the app can change it.</summary>
    public void ShowState()
    {
        _startup.Checked = _isStartupOn();
        _message.Text = "";
    }
}
