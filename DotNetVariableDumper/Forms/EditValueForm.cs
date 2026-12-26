using DotNetVariableDumper.Models;
using DotNetVariableDumper.Services;

namespace DotNetVariableDumper.Forms;

/// <summary>Asks for a new value and only closes with OK once the text is valid for the field's type.</summary>
public sealed class EditValueForm : Form
{
    private readonly EditInfo _edit;
    private readonly Control _input;
    private readonly Label _errorLabel = new()
    {
        AutoSize = true, ForeColor = Color.FromArgb(180, 30, 20), Margin = new Padding(3, 2, 3, 6),
    };

    public EditValueForm(FieldEntry entry)
    {
        _edit = entry.Edit ?? throw new ArgumentException("The field is read-only.", nameof(entry));
        _input = CreateInput(ValueParser.ToEditText(entry));
        BuildLayout(entry);
    }

    public string NewText => _input.Text;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
        (_input as TextBoxBase)?.SelectAll();
    }

    private Control CreateInput(string text)
    {
        // Bools and enums offer their names. An enum also accepts a number or "A | B".
        bool isBool = _edit.ValueKind == FieldKind.Bool;
        if (!isBool && _edit.EnumMembers is not { Count: > 0 })
            return new TextBox { Text = text, Dock = DockStyle.Fill };

        var box = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = isBool ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown,
        };
        box.Items.AddRange(isBool ? ["true", "false"] : _edit.EnumMembers!.Select(m => (object)m.Name).ToArray());
        if (isBool)
            box.SelectedItem = text == "true" ? "true" : "false";
        else
            box.Text = text;
        return box;
    }

    private void Accept()
    {
        try
        {
            ValueParser.Parse(NewText, _edit);
            DialogResult = DialogResult.OK;
        }
        catch (DumperException ex)
        {
            _errorLabel.Text = ex.Message;
            _input.Focus();
        }
    }

    private void BuildLayout(FieldEntry entry)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9F);
        Text = "Edit Value";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowIcon = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var ok = new Button { Text = "OK", AutoSize = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = ok;
        CancelButton = cancel;

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
        layout.Controls.Add(CreateLabel($"{entry.DeclaringType}.{entry.FieldName}", bold: true));
        layout.Controls.Add(CreateLabel(entry.FieldType, gray: true));
        layout.Controls.Add(_input);
        if (_edit.ValueKind == FieldKind.String)
            layout.Controls.Add(CreateLabel("Use \\n for a new line, \\t for a tab and \\\\ for a backslash.", gray: true));
        if (_edit.Note is { } note)
            layout.Controls.Add(CreateLabel(note, gray: true));
        _errorLabel.MaximumSize = new Size(410, 0);
        layout.Controls.Add(_errorLabel);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        ResumeLayout(performLayout: true);
    }

    private static Label CreateLabel(string text, bool gray = false, bool bold = false) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(410, 0), Margin = new Padding(3, 0, 3, 6), UseMnemonic = false,
        ForeColor = gray ? SystemColors.GrayText : SystemColors.ControlText,
        Font = new Font("Segoe UI", 9F, bold ? FontStyle.Bold : FontStyle.Regular),
    };
}
