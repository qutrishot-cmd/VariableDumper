using System.Reflection;

namespace DotNetVariableDumper.Forms;

// Control creation and layout. Behavior is in MainForm.cs.
partial class MainForm
{
    private readonly ToolStripMenuItem _openMenu = new("&Open File...") { ShortcutKeys = Keys.Control | Keys.O };
    private readonly ToolStripMenuItem _attachMenu = new("&Attach to Process...") { ShortcutKeys = Keys.Control | Keys.P };
    private readonly ToolStripMenuItem _dumpMenu = new("&Dump") { ShortcutKeys = Keys.F5 };
    private readonly ToolStripMenuItem _exportMenu = new("&Export...") { ShortcutKeys = Keys.Control | Keys.E };
    private readonly ToolStripMenuItem _editMenu = new("Edit &Value...") { ShortcutKeys = Keys.F2 };
    private readonly ToolStripMenuItem _saveMenu = new("&Save Modified Assembly...") { ShortcutKeys = Keys.Control | Keys.S };
    private readonly ToolStripMenuItem _exitMenu = new("E&xit");
    private readonly ToolStripMenuItem _instanceMenu = new("Read &Instance Fields") { CheckOnClick = true };
    private readonly ToolStripMenuItem _frameworkMenu = new("Include &Framework Types") { CheckOnClick = true };
    private readonly ToolStripMenuItem _limitMenu = new("&Objects per Type");
    private readonly ToolStripMenuItem _warningsMenu = new("Show &Warnings...");
    private readonly ToolStripMenuItem _aboutMenu = new("&About");

    private readonly ToolStripButton _staticButton = new("Static (DLL)");
    private readonly ToolStripButton _liveButton = new("Live (Process)");
    private readonly ToolStripButton _openButton = new("Open File");
    private readonly ToolStripButton _attachButton = new("Attach Process");
    private readonly ToolStripButton _dumpButton = new("Dump");
    private readonly ToolStripButton _cancelButton = new("Cancel");
    private readonly ToolStripButton _editButton = new("Edit Value");
    private readonly ToolStripButton _saveButton = new("Save Modified");
    private readonly ToolStripButton _exportButton = new("Export");

    private readonly TypePicker _typePicker = new() { Dock = DockStyle.Right, Width = 150 };

    private readonly TreeView _tree = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false,
        FullRowSelect = true, ShowLines = false,
    };

    private readonly TextBox _filterBox = new()
    {
        Dock = DockStyle.Fill, PlaceholderText = "Filter by name, type or value (Ctrl+F)",
    };

    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        VirtualMode = true, // Live dumps can have 100,000+ rows; only the visible ones are created.
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Color.FromArgb(232, 232, 232),
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
    };

    private readonly TextBox _valueBox = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, BackColor = SystemColors.Window,
    };

    private readonly ToolStripStatusLabel _statusLabel = new()
    {
        Spring = true, TextAlign = ContentAlignment.MiddleLeft,
    };

    private readonly ToolStripStatusLabel _targetLabel = new() { BorderSides = ToolStripStatusLabelBorderSides.Left };
    private readonly ToolStripStatusLabel _modeLabel = new() { BorderSides = ToolStripStatusLabelBorderSides.Left };
    private readonly ToolStripProgressBar _progressBar = new() { Visible = false };

    private readonly SplitContainer _mainSplit = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
    private readonly SplitContainer _detailSplit = new()
    {
        Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2,
    };

    private void BuildLayout()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        ClientSize = new Size(1280, 760);
        MinimumSize = new Size(900, 480);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        // Docking runs from the last control added to the first, so the filling panel comes first.
        Controls.Add(BuildContent());
        Controls.Add(BuildToolbar());
        Controls.Add(BuildMenu());
        Controls.Add(BuildStatusBar());
        ResumeLayout(performLayout: true);
    }

    private MenuStrip BuildMenu()
    {
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            _openMenu, _attachMenu, new ToolStripSeparator(), _dumpMenu, _editMenu, new ToolStripSeparator(), _saveMenu, _exportMenu, new ToolStripSeparator(), _exitMenu,
        });

        foreach (int limit in new[] { 1, 10, 100, 1000 })
            _limitMenu.DropDownItems.Add(new ToolStripMenuItem(limit.ToString("N0")) { Tag = limit });
        var options = new ToolStripMenuItem("Live &Options");
        options.DropDownItems.AddRange(new ToolStripItem[] { _instanceMenu, _frameworkMenu, _limitMenu });

        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.AddRange(new ToolStripItem[] { _warningsMenu, _aboutMenu });

        var menu = new MenuStrip { Dock = DockStyle.Top, BackColor = SystemColors.Window };
        menu.Items.AddRange(new ToolStripItem[] { file, options, help });
        MainMenuStrip = menu;
        return menu;
    }

    private ToolStrip BuildToolbar()
    {
        int size = LogicalToDeviceUnits(16);
        var ink = Color.FromArgb(60, 60, 60);
        var accent = Color.FromArgb(0, 95, 184);
        void SetIcon(ToolStripButton button, int glyph, Color color, string toolTip)
        {
            button.Image = IconFactory.CreateGlyph((char)glyph, size, color);
            button.ToolTipText = toolTip;
            button.Padding = new Padding(4, 2, 4, 2);
        }

        SetIcon(_staticButton, 0xE8A5, ink, "Read a .NET file from disk without running it");
        SetIcon(_liveButton, 0xE9D9, ink, "Read a running process or a memory dump");
        SetIcon(_openButton, 0xE8E5, accent, "Open File (Ctrl+O)");
        SetIcon(_attachButton, 0xE71B, accent, "Attach to a running process (Ctrl+P)");
        SetIcon(_dumpButton, 0xE768, Color.FromArgb(16, 124, 16), "Read all fields (F5)");
        SetIcon(_cancelButton, 0xE711, Color.FromArgb(196, 43, 28), "Stop the current dump (Esc)");
        SetIcon(_editButton, 0xE70F, accent, "Change the selected value (F2 or double-click)");
        SetIcon(_saveButton, 0xE792, accent, "Save the edited assembly as a new file (Ctrl+S)");
        SetIcon(_exportButton, 0xE74E, accent, "Save the results as JSON or CSV (Ctrl+E)");

        var toolbar = new ToolStrip
        {
            Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, BackColor = SystemColors.Window,
            ImageScalingSize = new Size(size, size), Padding = new Padding(6, 3, 6, 3),
        };
        toolbar.Items.AddRange(new ToolStripItem[]
        {
            _staticButton, _liveButton, new ToolStripSeparator(), _openButton, _attachButton,
            new ToolStripSeparator(), _dumpButton, _cancelButton, new ToolStripSeparator(), _editButton, _saveButton,
            new ToolStripSeparator(), _exportButton,
        });
        return toolbar;
    }

    private StatusStrip BuildStatusBar()
    {
        var status = new StatusStrip { Dock = DockStyle.Bottom, ShowItemToolTips = true };
        status.Items.AddRange(new ToolStripItem[] { _statusLabel, _progressBar, _targetLabel, _modeLabel });
        return status;
    }

    private Control BuildContent()
    {
        _tree.ImageList = IconFactory.CreateTreeImages(LogicalToDeviceUnits(16));
        _tree.ItemHeight = LogicalToDeviceUnits(22);

        AddTextColumn("Field", 140);
        AddTextColumn("Type", 140);
        AddTextColumn("Declaring type", 140);
        AddTextColumn("Value", 260, fill: true);
        AddTextColumn("Source", 170);
        AddCheckColumn("Const");
        AddCheckColumn("Inferred");

        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersHeight = 28;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(246, 246, 246);
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(246, 246, 246);
        _grid.RowTemplate.Height = 24;
        _grid.DefaultCellStyle.Padding = new Padding(2, 0, 2, 0);

        // DoubleBuffered is protected on DataGridView, and without it scrolling flickers.
        typeof(DataGridView).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(_grid, true);

        var filterPanel = new Panel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6), BackColor = SystemColors.Window };
        filterPanel.Controls.Add(_filterBox);
        filterPanel.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 6 });
        filterPanel.Controls.Add(_typePicker);

        var valuePanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 4, 4), BackColor = SystemColors.Window };
        valuePanel.Controls.Add(_valueBox);
        var valueHeader = new Label
        {
            Dock = DockStyle.Top, Height = 26, Text = "Full value", Padding = new Padding(6, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft, BackColor = SystemColors.Window, ForeColor = SystemColors.GrayText,
        };

        _detailSplit.Panel1.Controls.Add(_grid);
        _detailSplit.Panel1.Controls.Add(filterPanel);
        _detailSplit.Panel2.Controls.Add(valuePanel);
        _detailSplit.Panel2.Controls.Add(valueHeader);

        _mainSplit.Panel1.BackColor = SystemColors.Window;
        _mainSplit.Panel1.Padding = new Padding(4, 6, 0, 4);
        _mainSplit.Panel1.Controls.Add(_tree);
        _mainSplit.Panel2.Controls.Add(_detailSplit);
        return _mainSplit;
    }

    private void AddTextColumn(string header, int width, bool fill = false) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header, Width = width, MinimumWidth = fill ? 220 : 60, SortMode = DataGridViewColumnSortMode.Programmatic,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None,
        });

    private void AddCheckColumn(string header) =>
        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            HeaderText = header, Width = 60, SortMode = DataGridViewColumnSortMode.Programmatic,
        });
}
