using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Forms;

/// <summary>Drop-down button with a check box per field type. Controls which fields are listed.</summary>
internal sealed class TypePicker : Button
{
    private static readonly (FieldKind Kind, string Text)[] Choices =
    [
        (FieldKind.Bool, "bool"), (FieldKind.Char, "char"), (FieldKind.String, "string"),
        (FieldKind.SByte, "sbyte"), (FieldKind.Byte, "byte"), (FieldKind.Short, "short"), (FieldKind.UShort, "ushort"),
        (FieldKind.Int, "int"), (FieldKind.UInt, "uint"), (FieldKind.Long, "long"), (FieldKind.ULong, "ulong"),
        (FieldKind.NInt, "nint"), (FieldKind.NUInt, "nuint"),
        (FieldKind.Float, "float"), (FieldKind.Double, "double"), (FieldKind.Decimal, "decimal"),
        (FieldKind.Enum, "enum"), (FieldKind.Array, "array"), (FieldKind.Other, "other (classes, structs)"),
    ];

    private readonly ContextMenuStrip _menu = new() { ShowCheckMargin = true, ShowImageMargin = false };
    private bool _updating;

    public TypePicker()
    {
        TextAlign = ContentAlignment.MiddleLeft;
        _menu.Items.Add("Select all", null, (_, _) => SetAll(true));
        _menu.Items.Add("Clear all", null, (_, _) => SetAll(false));
        _menu.Items.Add(new ToolStripSeparator());
        foreach (var (kind, text) in Choices)
        {
            var item = new ToolStripMenuItem(text) { Tag = kind, Checked = true, CheckOnClick = true };
            item.CheckedChanged += (_, _) => OnSelectionChanged();
            _menu.Items.Add(item);
        }

        // Stay open while boxes are ticked, so several types can be chosen in one go.
        _menu.Closing += (_, e) => e.Cancel = e.CloseReason == ToolStripDropDownCloseReason.ItemClicked;
        UpdateText();
    }

    public event EventHandler? SelectionChanged;

    public IReadOnlySet<FieldKind> SelectedKinds =>
        KindItems.Where(i => i.Checked).Select(i => (FieldKind)i.Tag!).ToHashSet();

    private IEnumerable<ToolStripMenuItem> KindItems =>
        _menu.Items.OfType<ToolStripMenuItem>().Where(i => i.Tag is FieldKind);

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        _menu.Show(this, new Point(0, Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Small arrow to show that this opens a menu.
        float unit = DeviceDpi / 96F;
        float x = Width - 16 * unit, y = Height / 2F - 2 * unit;
        using var brush = new SolidBrush(ForeColor);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.FillPolygon(brush, new PointF[] { new(x, y), new(x + 8 * unit, y), new(x + 4 * unit, y + 4 * unit) });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _menu.Dispose();
        base.Dispose(disposing);
    }

    private void SetAll(bool selected)
    {
        _updating = true;
        foreach (var item in KindItems)
            item.Checked = selected;
        _updating = false;
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        if (_updating)
            return;
        UpdateText();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateText()
    {
        var selected = KindItems.Where(i => i.Checked).Select(i => i.Text!).ToList();
        Text = selected.Count == Choices.Length ? "Types: all"
            : selected.Count is 0 ? "Types: none"
            : selected.Count <= 2 ? $"Types: {string.Join(", ", selected)}"
            : $"Types: {selected.Count} selected";
    }
}
