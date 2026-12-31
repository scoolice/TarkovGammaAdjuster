using System.Diagnostics;

namespace TarkovGammaAdjuster;

/// <summary>
/// The App List tab: which programs get the colors. Every change is saved and
/// used right away. It never touches the display itself.
/// </summary>
internal sealed class AppListPage : UserControl
{
    /// <summary>Saves and uses the list. Returns an error, or null if it worked.</summary>
    public delegate string? SaveHandler(List<string> names);

    private readonly SaveHandler _save;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly ComboBox _name = new() { Dock = DockStyle.Fill, MaxLength = 260, Margin = new Padding(3, 5, 3, 3) };
    private readonly Label _message = new() { Dock = DockStyle.Fill, AutoSize = true };

    public AppListPage(IEnumerable<string> names, SaveHandler save)
    {
        _save = save;

        BuildLayout();
        ShowNames(names);
        _name.DropDown += (_, _) => ListRunningPrograms();
        ShowMessage("To add one, type its .exe name, open the list to pick a running program, or browse for it.");
    }

    /// <summary>Fills the list, also after config.json was reloaded.</summary>
    public void ShowNames(IEnumerable<string> names)
    {
        _list.Items.Clear();
        _list.Items.AddRange([.. names]);
    }

    private IEnumerable<string> Names => _list.Items.Cast<string>();

    private void BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var add = new Button { Text = "Add", AutoSize = true };
        add.Click += (_, _) => Add(_name.Text);
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) => BrowseForProgram();
        var remove = new Button { Text = "Remove", AutoSize = true };
        remove.Click += (_, _) => RemoveSelected();

        AddRow(root, new Label { Text = "Your preset is used while one of these apps is in front:", AutoSize = true }, 0);
        AddRow(root, _list, 1);
        root.Controls.Add(_name, 0, 2);
        root.Controls.Add(add, 1, 2);
        root.Controls.Add(browse, 2, 2);
        AddRow(root, _message, 3);
        root.Controls.Add(remove, 0, 4);
        Controls.Add(root);
    }

    private static void AddRow(TableLayoutPanel root, Control control, int row)
    {
        root.Controls.Add(control, 0, row);
        root.SetColumnSpan(control, 3);
    }

    private void ListRunningPrograms()
    {
        var running = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != 0) running.Add(process.ProcessName);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It just closed, or Windows won't tell. Leave it out.
                }
            }
        }
        running.ExceptWith(Names);
        _name.Items.Clear();
        _name.Items.AddRange([.. running]);
    }

    private void BrowseForProgram()
    {
        using var dialog = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose an app" };
        if (dialog.ShowDialog(this) == DialogResult.OK) Add(dialog.FileName);
    }

    private void Add(string text)
    {
        string name = Config.ToProcessName(text);
        if (name.Length == 0)
        {
            ShowMessage("Type a name first, for example Game.exe.");
            return;
        }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowMessage("That can't be a program's name.");
            return;
        }
        if (string.Equals(name, Path.GetFileNameWithoutExtension(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("That's this app.");
            return;
        }
        if (Names.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            ShowMessage($"{name} is already in the list.");
            return;
        }

        if (!Save([.. Names, name])) return;
        _list.Items.Add(name);
        _list.SelectedItem = name;
        _name.Text = "";
        ShowMessage($"Added {name}.");
    }

    private void RemoveSelected()
    {
        if (_list.SelectedItem is not string name)
        {
            ShowMessage("Select an app in the list first.");
            return;
        }
        if (_list.Items.Count == 1)
        {
            ShowMessage("Keep at least one. Add another app before removing this one.");
            return;
        }
        if (!Save(Names.Where(n => n != name).ToList())) return;
        _list.Items.Remove(name);
        ShowMessage($"Removed {name}.");
    }

    private bool Save(List<string> names)
    {
        if (_save(names) is not { } error) return true;
        ShowMessage($"Not saved: {error}");
        return false;
    }

    /// <summary>Enter in the name box adds what was typed.</summary>
    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Enter || !_name.ContainsFocus || _name.DroppedDown) return base.ProcessDialogKey(keyData);
        Add(_name.Text);
        return true;
    }

    private void ShowMessage(string text) => _message.Text = text;
}
