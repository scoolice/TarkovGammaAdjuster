using System.Drawing.Drawing2D;

namespace TarkovGammaAdjuster;

/// <summary>
/// Window for making, changing and deleting presets. It never touches the
/// display itself: showing changes on screen and saving go through callbacks.
/// While this window is in front, the values being edited show on screen, from
/// the first change until another window is chosen or this one closes.
/// </summary>
internal sealed class PresetEditor : Form
{
    /// <summary>Saves the list and, if a preset is given, uses it. Returns an error, or null if it worked.</summary>
    public delegate string? SaveHandler(List<Preset> presets, Preset? use);

    /// <summary>Where the values show. Note says why they don't, or null if they do.</summary>
    public sealed record PreviewResult(bool OnThisMonitor, string? Note);

    /// <summary>Shows a preset on screen, or stops doing so (null).</summary>
    public delegate PreviewResult PreviewHandler(Preset? preset);

    // Dragging a slider changes the value far more often than the display should be written to.
    private const int PreviewIntervalMilliseconds = 100;

    private sealed class Row(Preset? saved, Preset edited)
    {
        public Preset? Saved = saved; // as last saved; null = not saved yet
        public Preset Edited = edited;
        public override string ToString() => string.IsNullOrWhiteSpace(Edited.Name) ? "(no name)" : Edited.Name;
    }

    private readonly Func<Preset?> _getActive;
    private readonly SaveHandler _save;
    private readonly PreviewHandler _showOnScreen;
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = PreviewIntervalMilliseconds };

    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Button _delete = new() { Text = "Delete", AutoSize = true };
    private readonly TextBox _name = new() { Dock = DockStyle.Fill, MaxLength = 40 };
    private readonly ValueSlider _gamma = new(0.50m, 2.50m);
    private readonly ValueSlider _brightness = new(-0.20m, 0.20m);
    private readonly ValueSlider _contrast = new(0.50m, 1.50m);
    private readonly CheckBox _changeVibrance = new() { Text = "Vibrance", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ValueSlider _vibrance = new(0m, 100m, decimals: 0);
    private readonly PreviewPanel _preview = new() { Dock = DockStyle.Fill };
    private readonly Label _message = new() { Dock = DockStyle.Fill, AutoSize = true };
    private readonly TableLayoutPanel _fields = new() { Dock = DockStyle.Fill, ColumnCount = 2 };

    private bool _loading; // true while filling the fields, so that isn't taken for an edit
    private bool _unsaved;
    private bool _previewing; // something was changed or picked, so show it whenever this window is in front
    private bool _inFront;
    private bool _previewWaiting; // changed again since the last time it was sent
    private string? _previewNote;
    private bool _wasLimited; // the last change went past what Windows accepts

    public PresetEditor(IEnumerable<Preset> presets, Func<Preset?> getActive, SaveHandler save, PreviewHandler showOnScreen)
    {
        _getActive = getActive;
        _save = save;
        _showOnScreen = showOnScreen;
        _previewTimer.Tick += (_, _) => PreviewTimerTick();

        Text = "Tarkov Gamma - Edit presets";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(680, 500);
        MinimumSize = new Size(600, 480);
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;

        BuildLayout();

        var active = getActive();
        var lowered = new List<string>();
        foreach (var preset in presets)
        {
            // Only possible if config.json was edited by hand.
            var allowed = GammaRampBuilder.LimitPreset(preset);
            if (!allowed.HasSameValues(preset)) lowered.Add($"'{preset.Name}'");
            _list.Items.Add(new Row(preset, allowed));
        }
        _unsaved = lowered.Count > 0;

        _gamma.Limit = v => Limit(v, (p, x) => p with { Gamma = x }, p => p.Gamma);
        _brightness.Limit = v => Limit(v, (p, x) => p with { Brightness = x }, p => p.Brightness);
        _contrast.Limit = v => Limit(v, (p, x) => p with { Contrast = x }, p => p.Contrast);

        _list.SelectedIndexChanged += (_, _) =>
        {
            ShowSelected();
            if (!_loading) StartPreview();
        };
        _name.TextChanged += (_, _) => FieldsChanged();
        _gamma.ValueChanged += FieldsChanged;
        _brightness.ValueChanged += FieldsChanged;
        _contrast.ValueChanged += FieldsChanged;
        _vibrance.ValueChanged += FieldsChanged;
        _changeVibrance.CheckedChanged += (_, _) =>
        {
            _vibrance.Enabled = _changeVibrance.Checked;
            FieldsChanged();
        };

        if (_list.Items.Count > 0)
            _list.SelectedIndex = Math.Max(0, Rows.ToList().FindIndex(r => r.Saved == active));
        ShowSelected();
        _previewing = false; // opening the window shouldn't change the screen by itself

        ShowMessage(lowered.Count > 0
            ? $"Too strong for Windows, so lowered: {string.Join(", ", lowered)}. Save to keep that."
            : "Changes show on screen while this window is in front. Tarkov uses them once you save.");
    }

    private IEnumerable<Row> Rows => _list.Items.Cast<Row>();
    private Row? Selected => _list.SelectedItem as Row;

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField("Name", _name);
        AddField("Gamma", _gamma);
        AddField("Brightness", _brightness);
        AddField("Contrast", _contrast);
        AddField(_changeVibrance, _vibrance);
        new ToolTip().SetToolTip(_changeVibrance, "Color strength, same scale as NVIDIA Control Panel (50 is normal). " +
            "Without NVIDIA it changes all monitors, not just Tarkov's. The bars below don't show it.");
        new ToolTip().SetToolTip(_preview, "While your changes show on this monitor, these are plain bars seen through them.");
        _fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _fields.Controls.Add(_preview, 0, _fields.RowCount++);
        _fields.SetColumnSpan(_preview, 2);

        var add = new Button { Text = "New", AutoSize = true };
        add.Click += (_, _) => AddPreset();
        _delete.Click += (_, _) => DeleteSelected();
        var listButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var import = new Button { Text = "Import...", AutoSize = true };
        import.Click += (_, _) => ImportFromFile();
        var export = new Button { Text = "Export...", AutoSize = true };
        export.Click += (_, _) => ExportToFile();
        listButtons.Controls.AddRange([add, _delete, import, export]);

        var saveAndUse = new Button { Text = "Save and use", AutoSize = true };
        saveAndUse.Click += (_, _) => Save(useSelected: true);
        var saveOnly = new Button { Text = "Save", AutoSize = true };
        saveOnly.Click += (_, _) => Save(useSelected: false);
        var close = new Button { Text = "Close", AutoSize = true };
        close.Click += (_, _) => Close();
        var saveButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        saveButtons.Controls.AddRange([close, saveOnly, saveAndUse]);

        root.Controls.Add(_list, 0, 0);
        root.Controls.Add(_fields, 1, 0);
        root.Controls.Add(_message, 0, 1);
        root.SetColumnSpan(_message, 2);
        root.Controls.Add(listButtons, 0, 2);
        root.Controls.Add(saveButtons, 1, 2);
        Controls.Add(root);
    }

    private void AddField(string label, Control control) =>
        AddField(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, control);

    private void AddField(Control label, Control control)
    {
        _fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _fields.Controls.Add(label, 0, _fields.RowCount);
        _fields.Controls.Add(control, 1, _fields.RowCount);
        _fields.RowCount++;
    }

    private void ShowSelected()
    {
        if (_loading) return;
        var preset = Selected?.Edited;
        _fields.Enabled = _delete.Enabled = preset != null;
        _loading = true;
        _name.Text = preset?.Name ?? "";
        _gamma.Value = preset?.Gamma ?? 1.0;
        _brightness.Value = preset?.Brightness ?? 0.0;
        _contrast.Value = preset?.Contrast ?? 1.0;
        _changeVibrance.Checked = _vibrance.Enabled = preset?.Vibrance != null;
        _vibrance.Value = preset?.Vibrance ?? 50;
        _loading = false;
        _preview.Show(preset ?? new Preset());
    }

    private void FieldsChanged()
    {
        if (_loading || Selected is not { } row) return;

        var before = row.Edited;
        row.Edited = new Preset
        {
            Name = _name.Text.Trim(),
            Gamma = _gamma.Value,
            Brightness = _brightness.Value,
            Contrast = _contrast.Value,
            Vibrance = _changeVibrance.Checked ? (int)_vibrance.Value : null
        };
        _unsaved |= row.Edited != before; // a slider pushed back by its limit changes nothing
        _preview.Show(row.Edited);
        if (!row.Edited.HasSameValues(before)) StartPreview();
        ShowMessage(FindProblem(row)
                    ?? (_wasLimited ? "That's as far as Windows allows with the other values." : _unsaved ? "Not saved yet." : "") +
                       (_previewNote == null ? "" : $" {_previewNote}"));
        _wasLimited = false;

        // Setting an item to itself makes the list redraw its name. That can
        // re-raise the selection event, which must not reload the text box.
        _loading = true;
        _list.Items[_list.SelectedIndex] = row;
        _loading = false;
    }

    /// <summary>Stops a slider where Windows would start refusing the values.</summary>
    private double Limit(double wanted, Func<Preset, double, Preset> change, Func<Preset, double> get)
    {
        if (_loading || Selected is not { } row) return wanted;
        double limited = GammaRampBuilder.LimitValue(get(row.Edited), wanted, value =>
        {
            var p = change(row.Edited, value);
            return GammaRampBuilder.IsAllowed(p.Gamma, p.Brightness, p.Contrast);
        });
        _wasLimited |= limited != wanted; // cleared once FieldsChanged has said so
        return limited;
    }

    // ---- Showing the values on screen ----

    private void StartPreview()
    {
        _previewing = true;
        SendPreview();
    }

    /// <summary>Sends the values now, or when the timer ticks if they were sent a moment ago.</summary>
    private void SendPreview()
    {
        if (!_previewing || !_inFront) return;
        if (_previewTimer.Enabled)
        {
            _previewWaiting = true;
            return;
        }
        _previewWaiting = false;
        _previewTimer.Start();
        var result = _showOnScreen(Selected?.Edited);
        _previewNote = result.Note;
        _preview.ShownOnScreen = result.OnThisMonitor && result.Note == null && Selected != null;
    }

    private void PreviewTimerTick()
    {
        _previewTimer.Stop();
        if (_previewWaiting) SendPreview();
    }

    private void PausePreview()
    {
        _inFront = false;
        _previewWaiting = false;
        _previewTimer.Stop();
        _preview.ShownOnScreen = false;
        if (_previewing) _showOnScreen(null);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _inFront = true;
        SendPreview();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        PausePreview();
        base.OnDeactivate(e);
    }

    /// <summary>After moving the window: it may be on another monitor now.</summary>
    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        SendPreview();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        PausePreview();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _previewTimer.Dispose();
        base.Dispose(disposing);
    }

    private void AddPreset()
    {
        var source = Selected?.Edited ?? new Preset(); // start from what is on screen
        string name = "My preset";
        for (int n = 2; Rows.Any(r => SameName(r.Edited.Name, name)); n++) name = $"My preset {n}";

        _list.Items.Add(new Row(null, source with { Name = name }));
        _list.SelectedIndex = _list.Items.Count - 1;
        _unsaved = true;
        ShowMessage("New preset, starting from the one you had selected. Not saved yet.");
        _name.Focus();
        _name.SelectAll();
    }

    private void DeleteSelected()
    {
        int index = _list.SelectedIndex;
        if (index < 0) return;
        _list.Items.RemoveAt(index);
        _list.SelectedIndex = Math.Min(index, _list.Items.Count - 1);
        ShowSelected();
        _unsaved = true;
        ShowMessage("Deleted once you save. Close without saving to keep it.");
    }

    private const string FileFilter = "Tarkov Gamma presets (*.json)|*.json";

    private void ImportFromFile()
    {
        using var dialog = new OpenFileDialog { Filter = FileFilter, Title = "Import presets" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Import(File.ReadAllText(dialog.FileName));
        }
        catch (Exception ex)
        {
            ShowMessage($"Not imported: {ex.Message}");
        }
    }

    private void Import(string text)
    {
        var (added, skipped) = PresetFile.PickNew(Rows.Select(r => r.Edited), PresetFile.Parse(text));
        foreach (var preset in added) _list.Items.Add(new Row(null, preset));
        if (added.Count > 0)
        {
            _list.SelectedIndex = _list.Items.Count - added.Count;
            _unsaved = true;
        }

        string result = added.Count == 0 ? "Nothing was added." : $"Added {added.Count}. Not saved yet.";
        if (skipped.Count > 0) result += $" Skipped {skipped.Count}: {string.Join(", ", skipped.Take(3))}{(skipped.Count > 3 ? "..." : ".")}";
        ShowMessage(result);
    }

    private void ExportToFile()
    {
        if (_list.Items.Count == 0)
        {
            ShowMessage("There are no presets to export.");
            return;
        }
        using var dialog = new SaveFileDialog { Filter = FileFilter, Title = "Export presets", FileName = "tarkov-presets.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dialog.FileName, PresetFile.ToText(Rows.Select(r => r.Edited)));
            ShowMessage($"Exported {_list.Items.Count} presets to {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex)
        {
            ShowMessage($"Not exported: {ex.Message}");
        }
    }

    private bool Save(bool useSelected)
    {
        // Selected one first: when two presets clash, stay on the one being
        // edited instead of jumping to the other.
        foreach (var row in Rows.OrderByDescending(r => r == Selected).ToList())
        {
            if (FindProblem(row) is not { } problem) continue;
            _list.SelectedItem = row;
            ShowMessage(problem);
            return false;
        }

        // If the preset in use was edited, the game should follow the edit.
        var active = _getActive();
        var use = useSelected ? Selected : Rows.FirstOrDefault(r => active != null && r.Saved == active);

        string? error = _save(Rows.Select(r => r.Edited).ToList(), use?.Edited);
        if (error != null)
        {
            ShowMessage($"Not saved: {error}");
            return false;
        }

        foreach (var row in Rows) row.Saved = row.Edited;
        _unsaved = false;
        ShowMessage(useSelected && use != null ? $"Saved. Now using '{use.Edited.Name}'." : "Saved.");
        return true;
    }

    private string? FindProblem(Row row)
    {
        var preset = row.Edited;
        if (string.IsNullOrWhiteSpace(preset.Name)) return "Give this preset a name.";

        // Switching finds the current preset by its values, so twins would
        // make the hotkey go round in circles.
        foreach (var other in Rows.Where(r => r != row))
        {
            if (SameName(other.Edited.Name, preset.Name)) return $"Another preset is already called '{preset.Name}'.";
            if (other.Edited.HasSameValues(preset)) return $"'{preset.Name}' has the same values as '{other.Edited.Name}'. Change one of them.";
        }

        // The sliders already stop before this; checked again because it matters.
        return GammaRampBuilder.IsAllowed(preset.Gamma, preset.Brightness, preset.Contrast)
            ? null
            : $"'{preset.Name}' is too strong and Windows may refuse it. Move the sliders closer to the middle.";
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void ShowMessage(string text) => _message.Text = text;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_unsaved && e.CloseReason == CloseReason.UserClosing)
        {
            var answer = MessageBox.Show(this, "Save your changes to the presets?", Text,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            e.Cancel = answer == DialogResult.Cancel || (answer == DialogResult.Yes && !Save(useSelected: false));
        }
        base.OnFormClosing(e);
    }

    /// <summary>A slider with a number box beside it, kept in step.</summary>
    private sealed class ValueSlider : TableLayoutPanel
    {
        private readonly TrackBar _bar;
        private readonly NumericUpDown _number;

        public event Action? ValueChanged;

        /// <summary>Turns a wanted value into an allowed one.</summary>
        public Func<double, double> Limit { get; set; } = value => value;

        public ValueSlider(decimal min, decimal max, int decimals = 2)
        {
            decimal scale = decimals == 0 ? 1 : 100; // the bar only does whole numbers
            ColumnCount = 2;
            AutoSize = true;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _bar = new TrackBar
            {
                Minimum = (int)(min * scale), Maximum = (int)(max * scale),
                TickStyle = TickStyle.None, AutoSize = false, Height = 28, Dock = DockStyle.Fill, LargeChange = 5
            };
            _number = new NumericUpDown
            {
                Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = 1 / scale, Width = 64, Anchor = AnchorStyles.Right
            };
            Controls.Add(_bar, 0, 0);
            Controls.Add(_number, 1, 0);

            _bar.Scroll += (_, _) =>
            {
                _number.Value = _bar.Value / scale;
                _bar.Value = (int)Math.Round(_number.Value * scale); // back to the limit if it was dragged past it
            };
            _number.ValueChanged += (_, _) =>
            {
                var allowed = (decimal)Limit((double)_number.Value);
                if (allowed != _number.Value)
                {
                    _number.Value = allowed; // comes back here with a value that's allowed
                    return;
                }
                _bar.Value = (int)Math.Round(_number.Value * scale);
                ValueChanged?.Invoke();
            };
        }

        public double Value
        {
            get => (double)_number.Value;
            set => _number.Value = Math.Clamp((decimal)value, _number.Minimum, _number.Maximum);
        }
    }

    /// <summary>
    /// Gray steps, normal above and with the preset below, for the dark end and the
    /// full range. While the preset shows on this monitor for real, plain steps:
    /// the screen already changes them, and drawing it in too would double it.
    /// </summary>
    private sealed class PreviewPanel : Panel
    {
        private const int Steps = 16;
        private NativeMethods.RAMP _ramp = GammaRampBuilder.Build(1.0, 0.0, 1.0);

        public PreviewPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        private bool _shownOnScreen;
        public bool ShownOnScreen
        {
            get => _shownOnScreen;
            set
            {
                if (_shownOnScreen == value) return;
                _shownOnScreen = value;
                Invalidate();
            }
        }

        public void Show(Preset preset)
        {
            _ramp = GammaRampBuilder.Build(preset.Gamma, preset.Brightness, preset.Contrast);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.None;
            int half = Height / 2;
            DrawPair(e.Graphics, _shownOnScreen ? "Dark areas, as Tarkov would show them" : "Dark areas (top: normal, bottom: this preset)", 0, half, brightest: 60);
            DrawPair(e.Graphics, "Full range", half, half, brightest: 255);
        }

        private void DrawPair(Graphics g, string title, int top, int height, int brightest)
        {
            int titleHeight = Font.Height + 4;
            TextRenderer.DrawText(g, title, Font, new Point(0, top + 2), ForeColor);
            int barHeight = Math.Max(1, (height - titleHeight - 4) / 2);

            for (int i = 0; i < Steps; i++)
            {
                int level = brightest * i / (Steps - 1);
                int left = Width * i / Steps;
                int width = Width * (i + 1) / Steps - left;
                Fill(g, level, new Rectangle(left, top + titleHeight, width, barHeight));
                Fill(g, _shownOnScreen ? level : _ramp.Red[level] >> 8, new Rectangle(left, top + titleHeight + barHeight, width, barHeight));
            }
        }

        private static void Fill(Graphics g, int gray, Rectangle area)
        {
            using var brush = new SolidBrush(Color.FromArgb(gray, gray, gray));
            g.FillRectangle(brush, area);
        }
    }
}
