using DotNetVariableDumper.Services;

namespace DotNetVariableDumper.Forms;

/// <summary>Lets the user pick a running process from a list or type a PID.</summary>
public sealed class ProcessPickerForm : Form
{
    private readonly TextBox _searchBox = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "Search by name, title or PID",
    };

    private readonly CheckBox _showAllBox = new()
    {
        Anchor = AnchorStyles.Left, AutoSize = true, Text = "Show &all processes",
    };

    private readonly Button _refreshButton = new() { Text = "&Refresh", AutoSize = true };

    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
    };

    private readonly Label _pidLabel = new() { Text = "&PID:", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox _pidBox = new() { Width = 90, Anchor = AnchorStyles.Left };
    private readonly Label _statusLabel = new()
    {
        AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText,
    };

    private readonly Button _attachButton = new() { Text = "Attach", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly Button _cancelButton = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };

    private List<ProcessEntry> _processes = [];

    public ProcessPickerForm()
    {
        BuildLayout();

        _searchBox.TextChanged += (_, _) => ShowProcesses();
        _showAllBox.CheckedChanged += (_, _) => ShowProcesses();
        _refreshButton.Click += (_, _) => RefreshProcesses();
        _pidBox.TextChanged += (_, _) => UpdateAttachButton();
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItems.Count > 0)
                _pidBox.Text = _list.SelectedItems[0].SubItems[1].Text;
        };
        _list.ItemActivate += (_, _) => _attachButton.PerformClick();
        Shown += (_, _) => RefreshProcesses();
        UpdateAttachButton();
    }

    /// <summary>Valid when the dialog returned <see cref="DialogResult.OK"/>.</summary>
    public int SelectedProcessId => int.TryParse(_pidBox.Text, out int id) ? id : 0;

    private void UpdateAttachButton() => _attachButton.Enabled = SelectedProcessId > 0;

    private async void RefreshProcesses()
    {
        _refreshButton.Enabled = false;
        _statusLabel.Text = "Scanning processes...";
        try
        {
            _processes = await ProcessScanner.ScanAsync();
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                MessageBox.Show(this, ex.Message, "Could Not List Processes", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        // The dialog may have been closed during the scan.
        if (IsDisposed)
            return;
        _refreshButton.Enabled = true;
        ShowProcesses();
    }

    private void ShowProcesses()
    {
        string search = _searchBox.Text.Trim();
        var visible = _processes
            .Where(p => _showAllBox.Checked || p.Runtime.Length > 0)
            .Where(p => search.Length == 0 ||
                        p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.WindowTitle.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.Id.ToString().Contains(search))
            .ToList();

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var p in visible)
        {
            _list.Items.Add(new ListViewItem(
                [p.Name, p.Id.ToString(), p.Runtime, p.Is32Bit ? "32-bit" : "64-bit", p.WindowTitle]));
        }

        _list.EndUpdate();
        _statusLabel.Text = _showAllBox.Checked
            ? $"Processes: {visible.Count:N0}"
            : $".NET processes: {visible.Count:N0}";
    }

    private void BuildLayout()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        Text = "Attach to Process";
        ClientSize = new Size(680, 440);
        MinimumSize = new Size(520, 320);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowIcon = false;
        ShowInTaskbar = false;
        AcceptButton = _attachButton;
        CancelButton = _cancelButton;

        _list.Columns.Add("Process", 170);
        _list.Columns.Add("PID", 65, HorizontalAlignment.Right);
        _list.Columns.Add("Runtime", 110);
        _list.Columns.Add("Platform", 70);
        _list.Columns.Add("Window title", 220);

        var top = CreateRow(columns: 3, fillColumn: 0);
        top.Controls.Add(_searchBox, 0, 0);
        top.Controls.Add(_showAllBox, 1, 0);
        top.Controls.Add(_refreshButton, 2, 0);

        var bottom = CreateRow(columns: 5, fillColumn: 2);
        bottom.Controls.Add(_pidLabel, 0, 0);
        bottom.Controls.Add(_pidBox, 1, 0);
        bottom.Controls.Add(_statusLabel, 2, 0);
        bottom.Controls.Add(_attachButton, 3, 0);
        bottom.Controls.Add(_cancelButton, 4, 0);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(bottom, 0, 2);
        Controls.Add(layout);
        ResumeLayout(performLayout: true);
    }

    private static TableLayoutPanel CreateRow(int columns, int fillColumn)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = columns, RowCount = 1, Margin = new Padding(0),
        };
        for (int i = 0; i < columns; i++)
        {
            row.ColumnStyles.Add(i == fillColumn
                ? new ColumnStyle(SizeType.Percent, 100)
                : new ColumnStyle(SizeType.AutoSize));
        }

        return row;
    }
}
