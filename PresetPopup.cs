namespace TarkovGammaAdjuster;

/// <summary>
/// Shows the preset's name for a moment after switching with the hotkey. It is an
/// ordinary small, solid window, much like a volume popup. It never takes focus,
/// since that would make Tarkov lose it and turn the colors off.
/// </summary>
internal sealed class PresetPopup : Form
{
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080; // not in the taskbar or alt-tab
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Label _label = new() { AutoSize = true, ForeColor = Color.White, Padding = new Padding(16, 10, 16, 10) };
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 1500 };

    public PresetPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(38, 42, 46);
        Font = new Font("Segoe UI", 14f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Controls.Add(_label);
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return p;
        }
    }

    /// <summary>Shows the text near the top middle of the given screen area.</summary>
    public void ShowText(string text, Rectangle screen)
    {
        _label.Text = text.Replace("&", "&&"); // a single one would underline a letter
        Size = GetPreferredSize(Size.Empty);
        Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Top + screen.Height / 12);
        _hideTimer.Stop();
        _hideTimer.Start();
        if (!Visible) Show();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hideTimer.Dispose();
        base.Dispose(disposing);
    }
}
