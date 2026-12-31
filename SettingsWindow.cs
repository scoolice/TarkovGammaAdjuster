namespace TarkovGammaAdjuster;

internal enum SettingsTab { Presets, Keybinds, AppList, Behavior }

/// <summary>
/// The settings window, with a tab per page. Tells the presets page when it is
/// really in view, since that is when its values show on screen.
/// </summary>
internal sealed class SettingsWindow : Form
{
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
    private bool _inFront;

    public PresetEditor Presets { get; }
    public KeybindsPage Keybinds { get; }
    public AppListPage AppList { get; }
    public BehaviorPage Behavior { get; }

    public SettingsWindow(PresetEditor presets, KeybindsPage keybinds, AppListPage appList, BehaviorPage behavior)
    {
        Presets = presets;
        Keybinds = keybinds;
        AppList = appList;
        Behavior = behavior;

        Text = "Tarkov Gamma - Settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(700, 540);
        MinimumSize = new Size(620, 520);
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;

        // In the order of SettingsTab.
        AddTab("Presets", presets);
        AddTab("Keybinds", keybinds);
        AddTab("App List", appList);
        AddTab("Behavior", behavior);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
        frame.Controls.Add(_tabs);
        Controls.Add(frame);

        _tabs.SelectedIndexChanged += (_, _) =>
        {
            Keybinds.StopWaiting();
            if (Tab == SettingsTab.Behavior) Behavior.ShowState();
            UpdatePreview();
        };
    }

    private void AddTab(string title, Control page)
    {
        page.Dock = DockStyle.Fill;
        // Not the white tab style: sliders and labels would stand out as gray boxes.
        var tab = new TabPage(title) { UseVisualStyleBackColor = false, BackColor = SystemColors.Control };
        tab.Controls.Add(page);
        _tabs.TabPages.Add(tab);
    }

    public SettingsTab Tab
    {
        get => (SettingsTab)_tabs.SelectedIndex;
        set => _tabs.SelectedIndex = (int)value;
    }

    private void UpdatePreview() => Presets.SetInView(_inFront && Tab == SettingsTab.Presets);

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _inFront = true;
        UpdatePreview();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        _inFront = false;
        Keybinds.StopWaiting();
        UpdatePreview();
        base.OnDeactivate(e);
    }

    /// <summary>After moving the window: it may be on another monitor now.</summary>
    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        Presets.WindowMoved();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !Presets.CanClose())
        {
            e.Cancel = true;
            Tab = SettingsTab.Presets; // where the unsaved changes, or the reason they can't be saved, are
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _inFront = false;
        UpdatePreview();
        base.OnFormClosed(e);
    }
}
