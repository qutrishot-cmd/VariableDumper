using DotNetVariableDumper.Models;
using DotNetVariableDumper.Services;
using DotNetVariableDumper.ViewModels;

namespace DotNetVariableDumper.Forms;

/// <summary>Main window. Forwards user actions to <see cref="MainViewModel"/> and displays its state.</summary>
public sealed partial class MainForm : Form
{
    /// <summary>Longest text drawn in a grid cell. The full value is in the panel below the grid.</summary>
    private const int MaxCellText = 300;

    private readonly MainViewModel _viewModel = new();
    private readonly System.Windows.Forms.Timer _filterTimer = new() { Interval = 200 };

    private List<FieldEntry> _rows = [];
    private int _sortColumn = -1;
    private bool _sortDescending;
    private bool _closeWhenIdle;

    public MainForm()
    {
        BuildLayout();
        WireEvents();
        UpdateState();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // Splitters can only be placed once the window has its real, DPI-scaled size.
        _mainSplit.SplitterDistance = LogicalToDeviceUnits(300);
        _detailSplit.SplitterDistance = Math.Max(100, _detailSplit.Height - LogicalToDeviceUnits(130));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // A dumped process stays suspended until the dump ends, so finish cleanly before exiting.
        if (_viewModel.IsBusy)
        {
            e.Cancel = true;
            _closeWhenIdle = true;
            _viewModel.Cancel();
        }
        else if (e.CloseReason == CloseReason.UserClosing && !ConfirmDiscard())
        {
            e.Cancel = true;
            _closeWhenIdle = false;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _filterTimer.Dispose();
            _viewModel.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                _filterBox.Focus();
                _filterBox.SelectAll();
                return true;
            case Keys.Escape when _viewModel.CanCancel:
                _viewModel.Cancel();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void WireEvents()
    {
        _viewModel.StateChanged += (_, _) => UpdateState();
        _viewModel.ResultChanged += (_, _) => ShowResult();
        _viewModel.ProgressChanged += (_, p) => ShowProgress(p);

        _staticButton.Click += (_, _) => _viewModel.Mode = DumpMode.Static;
        _liveButton.Click += (_, _) => _viewModel.Mode = DumpMode.Live;
        _openButton.Click += (_, _) => OpenFile();
        _openMenu.Click += (_, _) => OpenFile();
        _attachButton.Click += (_, _) => AttachProcess();
        _attachMenu.Click += (_, _) => AttachProcess();
        _dumpButton.Click += (_, _) => Dump();
        _dumpMenu.Click += (_, _) => Dump();
        _cancelButton.Click += (_, _) => _viewModel.Cancel();
        _exportButton.Click += (_, _) => Export();
        _exportMenu.Click += (_, _) => Export();
        _editButton.Click += (_, _) => EditSelectedValue();
        _editMenu.Click += (_, _) => EditSelectedValue();
        _saveButton.Click += (_, _) => SaveModified();
        _saveMenu.Click += (_, _) => SaveModified();
        _typePicker.SelectionChanged += (_, _) => _viewModel.VisibleKinds = _typePicker.SelectedKinds;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
                EditSelectedValue();
        };
        _exitMenu.Click += (_, _) => Close();
        _warningsMenu.Click += (_, _) => ShowWarnings();
        _aboutMenu.Click += (_, _) => MessageBox.Show(this,
            $".NET Variable Dumper {Application.ProductVersion.Split('+')[0]}\n\n" +
            "Reads field values from .NET files and processes.\nBuilt with AsmResolver and ClrMD.",
            "About", MessageBoxButtons.OK, MessageBoxIcon.Information);

        _instanceMenu.Click += (_, _) =>
            _viewModel.Options = _viewModel.Options with { IncludeInstanceFields = _instanceMenu.Checked };
        _frameworkMenu.Click += (_, _) =>
            _viewModel.Options = _viewModel.Options with { IncludeFrameworkTypes = _frameworkMenu.Checked };
        foreach (ToolStripItem item in _limitMenu.DropDownItems)
        {
            item.Click += (_, _) =>
                _viewModel.Options = _viewModel.Options with { MaxInstancesPerType = (int)item.Tag! };
        }

        _tree.BeforeExpand += (_, e) => FillFieldNodes(e.Node!);
        _tree.AfterSelect += (_, _) => RefreshRows();

        // Wait for a pause in typing before filtering a large list.
        _filterBox.TextChanged += (_, _) =>
        {
            _filterTimer.Stop();
            _filterTimer.Start();
        };
        _filterTimer.Tick += (_, _) =>
        {
            _filterTimer.Stop();
            RefreshRows();
        };

        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < _rows.Count)
                e.Value = GetCell(_rows[e.RowIndex], e.ColumnIndex);
        };
        _grid.CellFormatting += FormatCell;
        _grid.ColumnHeaderMouseClick += (_, e) => SortBy(e.ColumnIndex);
        // SelectionChanged fires before the current row moves, which would show the previous value.
        _grid.CurrentCellChanged += (_, _) => ShowSelectedValue();
        _grid.ContextMenuStrip = CreateGridMenu();

        DragEnter += (_, e) => e.Effect =
            _viewModel.CanOpenFile && e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                OpenPath(files[0]);
        };
    }

    // ---- Commands ----------------------------------------------------------------------------

    private void OpenFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = _viewModel.Mode == DumpMode.Static ? "Open .NET Assembly" : "Open Memory Dump",
            Filter = _viewModel.Mode == DumpMode.Static
                ? ".NET assemblies (*.dll;*.exe)|*.dll;*.exe|All files (*.*)|*.*"
                : "Memory dumps (*.dmp;*.mdmp)|*.dmp;*.mdmp|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            OpenPath(dialog.FileName);
    }

    private void AttachProcess()
    {
        using var dialog = new ProcessPickerForm();
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunCommand(() => _viewModel.AttachAsync(dialog.SelectedProcessId));
    }

    private void Dump() => RunCommand(_viewModel.DumpAsync);

    private async void EditSelectedValue()
    {
        if (SelectedEntry is not { } entry || !_viewModel.CanEdit(entry))
            return;

        using var dialog = new EditValueForm(entry);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            try
            {
                await _viewModel.SetValueAsync(entry, dialog.NewText);
            }
            catch (ValueChangedException ex)
            {
                var answer = MessageBox.Show(this, $"{ex.Message}\n\nChange it anyway?", "Value Has Changed",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Yes)
                    await _viewModel.SetValueAsync(entry, dialog.NewText, force: true);
            }
        }
        catch (Exception ex)
        {
            if (!_closeWhenIdle)
                MessageBox.Show(this, ex.Message, "Could Not Change Value", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        if (_closeWhenIdle)
        {
            Close();
            return;
        }

        _grid.Invalidate();
        ShowSelectedValue();
    }

    private void SaveModified()
    {
        if (_viewModel.AssemblyPath is not { } original)
            return;
        using var dialog = new SaveFileDialog
        {
            Title = "Save Modified Assembly",
            Filter = ".NET assemblies (*.dll;*.exe)|*.dll;*.exe|All files (*.*)|*.*",
            InitialDirectory = Path.GetDirectoryName(original),
            FileName = $"{Path.GetFileNameWithoutExtension(original)}.modified{Path.GetExtension(original)}",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunCommand(() => _viewModel.SaveModifiedAsync(dialog.FileName));
    }

    /// <summary>Asks before edits that were never saved are thrown away.</summary>
    private bool ConfirmDiscard() =>
        !_viewModel.HasUnsavedChanges ||
        MessageBox.Show(this, "The open assembly has changes that are not saved. Discard them?", "Unsaved Changes",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void OpenPath(string path)
    {
        if (_viewModel.Mode == DumpMode.Live || ConfirmDiscard())
            RunCommand(() => _viewModel.OpenFileAsync(path));
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export Results",
            Filter = "JSON (*.json)|*.json|CSV (*.csv)|*.csv",
            FileName = "dump",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunCommand(() => _viewModel.ExportAsync(dialog.FileName));
    }

    /// <summary>Runs a view model command and shows any failure in a message box.</summary>
    private async void RunCommand(Func<Task> command)
    {
        try
        {
            await command();
        }
        catch (Exception ex)
        {
            if (!_closeWhenIdle)
                MessageBox.Show(this, ex.Message, "Operation Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        if (_closeWhenIdle)
            Close();
    }

    private void ShowWarnings()
    {
        const int maxShown = 20;
        var warnings = _viewModel.Result?.Warnings ?? [];
        string text = string.Join("\n\n", warnings.Take(maxShown));
        if (warnings.Count > maxShown)
            text += $"\n\n...and {warnings.Count - maxShown:N0} more. Export to JSON to see them all.";
        MessageBox.Show(this, text, "Warnings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    // ---- State -------------------------------------------------------------------------------

    private void UpdateState()
    {
        bool isStatic = _viewModel.Mode == DumpMode.Static;
        _staticButton.Checked = isStatic;
        _liveButton.Checked = !isStatic;
        _staticButton.Enabled = _liveButton.Enabled = !_viewModel.IsBusy;

        _openButton.Enabled = _openMenu.Enabled = _viewModel.CanOpenFile;
        _openButton.ToolTipText = isStatic ? "Open a .NET DLL or EXE (Ctrl+O)" : "Open a memory dump (Ctrl+O)";
        _attachButton.Enabled = _attachMenu.Enabled = _viewModel.CanAttach;
        _dumpButton.Enabled = _dumpMenu.Enabled = _viewModel.CanDump;
        _exportButton.Enabled = _exportMenu.Enabled = _viewModel.CanExport;
        _cancelButton.Enabled = _viewModel.CanCancel;
        _saveButton.Enabled = _saveMenu.Enabled = _viewModel.CanSaveModified;
        _typePicker.Enabled = !_viewModel.IsBusy;
        UpdateEditButton();
        _warningsMenu.Enabled = _viewModel.Result is { Warnings.Count: > 0 };

        var options = _viewModel.Options;
        _instanceMenu.Enabled = _frameworkMenu.Enabled = _limitMenu.Enabled = !_viewModel.IsBusy;
        _instanceMenu.Checked = options.IncludeInstanceFields;
        _frameworkMenu.Checked = options.IncludeFrameworkTypes;
        foreach (ToolStripMenuItem item in _limitMenu.DropDownItems)
            item.Checked = (int)item.Tag! == options.MaxInstancesPerType;

        string? target = _viewModel.TargetDescription;
        Text = target is null ? ".NET Variable Dumper" : $"{target} - .NET Variable Dumper";
        _statusLabel.Text = _viewModel.StatusText;
        _targetLabel.Text = target ?? "Nothing loaded";
        _modeLabel.Text = isStatic ? "Static mode" : "Live mode";
        _progressBar.Visible = _viewModel.IsBusy;
        _progressBar.Style = ProgressBarStyle.Marquee;
    }

    private void UpdateEditButton() =>
        _editButton.Enabled = _editMenu.Enabled = _viewModel.CanEdit(SelectedEntry);

    private void ShowProgress(DumpProgress progress)
    {
        _statusLabel.Text = progress.Message;
        if (progress.Percent is { } percent)
        {
            _progressBar.Style = ProgressBarStyle.Blocks;
            _progressBar.Value = Math.Clamp(percent, 0, 100);
        }
        else
        {
            _progressBar.Style = ProgressBarStyle.Marquee;
        }
    }

    // ---- Tree --------------------------------------------------------------------------------

    private void ShowResult()
    {
        _tree.BeginUpdate();
        _tree.Nodes.Clear();

        var modules = _viewModel.VisibleEntries
            .GroupBy(e => e.Module)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var module in modules)
        {
            var moduleNode = CreateNode(module.Key, IconFactory.ModuleKey, module.ToList());
            var typeNodes = module.GroupBy(e => e.DeclaringType)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(type =>
                {
                    var node = CreateNode(type.Key, IconFactory.TypeKey, type.ToList());
                    // Placeholder that gives the node an expander. FillFieldNodes replaces it.
                    node.Nodes.Add(new TreeNode());
                    return node;
                });
            moduleNode.Nodes.AddRange(typeNodes.ToArray());
            _tree.Nodes.Add(moduleNode);
        }

        if (_tree.Nodes.Count == 1)
            _tree.Nodes[0].Expand();
        _tree.EndUpdate();
        RefreshRows();
    }

    /// <summary>Every node carries the entries it stands for, so selecting it is a simple lookup.</summary>
    private static TreeNode CreateNode(string text, string icon, List<FieldEntry> entries) =>
        new(text) { ImageKey = icon, SelectedImageKey = icon, Tag = entries };

    /// <summary>Creates field nodes on first expand. Building them all up front is slow for large targets.</summary>
    private static void FillFieldNodes(TreeNode node)
    {
        if (node.Nodes.Count != 1 || node.Nodes[0].Tag is not null || node.Tag is not List<FieldEntry> entries)
            return;

        node.Nodes.Clear();
        // An instance field has one entry per object but should appear once here.
        foreach (var field in entries.GroupBy(e => e.FieldName).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            node.Nodes.Add(CreateNode(field.Key, IconFactory.GetKey(field.First().Kind), field.ToList()));
    }

    // ---- Grid --------------------------------------------------------------------------------

    private void RefreshRows()
    {
        IEnumerable<FieldEntry> rows = _tree.SelectedNode?.Tag as List<FieldEntry>
            ?? _viewModel.VisibleEntries;

        string filter = _filterBox.Text.Trim();
        if (filter.Length > 0)
        {
            rows = rows.Where(e => Matches(e.FieldName) || Matches(e.FieldType) ||
                                   Matches(e.DeclaringType) || Matches(e.Value));
        }

        if (_sortColumn >= 0)
        {
            Func<FieldEntry, string> key = e => GetCell(e, _sortColumn).ToString()!;
            rows = _sortDescending
                ? rows.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(key, StringComparer.OrdinalIgnoreCase);
        }

        // Drop to zero rows first so the grid never asks for a row that no longer exists.
        var newRows = rows.ToList();
        var selected = SelectedEntry;
        _grid.RowCount = 0;
        _rows = newRows;
        _grid.RowCount = newRows.Count;

        // Keep the same variable selected when sorting, filtering or refreshing.
        int index = selected is null ? -1 : newRows.FindIndex(e => ReferenceEquals(e, selected));
        if (index > 0)
            _grid.CurrentCell = _grid[0, index];
        _grid.Invalidate();
        ShowSelectedValue();

        bool Matches(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static object GetCell(FieldEntry entry, int column) => column switch
    {
        0 => entry.FieldName,
        1 => entry.FieldType,
        2 => entry.DeclaringType,
        3 => entry.Value.Length > MaxCellText ? entry.Value[..MaxCellText] + "..." : entry.Value,
        4 => entry.Source,
        5 => entry.IsConstant,
        _ => entry.IsInferred,
    };

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        // Gray out statuses such as "<not initialized>" so that real values stand out.
        if (e.ColumnIndex == 3 && e.RowIndex < _rows.Count && e.CellStyle is { } style &&
            _rows[e.RowIndex].Value.StartsWith('<'))
        {
            style.ForeColor = SystemColors.GrayText;
        }
    }

    private void SortBy(int column)
    {
        _sortDescending = _sortColumn == column && !_sortDescending;
        _sortColumn = column;
        foreach (DataGridViewColumn c in _grid.Columns)
        {
            c.HeaderCell.SortGlyphDirection = c.Index != column
                ? SortOrder.None
                : _sortDescending ? SortOrder.Descending : SortOrder.Ascending;
        }

        RefreshRows();
    }

    private FieldEntry? SelectedEntry =>
        _grid.CurrentRow is { Index: var index } && index < _rows.Count ? _rows[index] : null;

    private void ShowSelectedValue()
    {
        _valueBox.Text = SelectedEntry?.Value ?? "";
        UpdateEditButton();
    }

    private ContextMenuStrip CreateGridMenu()
    {
        var menu = new ContextMenuStrip();
        var editItem = menu.Items.Add("&Edit Value...", null, (_, _) => EditSelectedValue());
        menu.Items.Add("Copy &Value", null, (_, _) => CopyText(SelectedEntry?.Value));
        menu.Items.Add("Copy &Field Name", null,
            (_, _) => CopyText(SelectedEntry is { } e ? $"{e.DeclaringType}.{e.FieldName}" : null));
        menu.Opening += (_, e) =>
        {
            e.Cancel = SelectedEntry is null;
            editItem.Enabled = _viewModel.CanEdit(SelectedEntry);
        };

        // Right-clicking does not move the selection by default.
        _grid.CellMouseDown += (_, e) =>
        {
            if (e is { Button: MouseButtons.Right, RowIndex: >= 0, ColumnIndex: >= 0 })
                _grid.CurrentCell = _grid[e.ColumnIndex, e.RowIndex];
        };
        return menu;
    }

    private void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // Another program can briefly hold the clipboard open.
            MessageBox.Show(this, ex.Message, "Copy Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
