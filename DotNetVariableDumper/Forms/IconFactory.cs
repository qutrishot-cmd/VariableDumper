using System.Drawing.Drawing2D;
using System.Drawing.Text;
using DotNetVariableDumper.Models;

namespace DotNetVariableDumper.Forms;

/// <summary>Draws the icons in code, so they stay sharp at any DPI and the repo needs no image files.</summary>
internal static class IconFactory
{
    public const string ModuleKey = "module";
    public const string TypeKey = "type";
    private const string BoolKey = "bool";
    private const string StringKey = "string";
    private const string FloatKey = "float";
    private const string IntegerKey = "integer";
    private const string CustomKey = "custom";

    private static readonly (string Key, string Text, Color Color)[] TreeIcons =
    [
        (ModuleKey, "M", Color.FromArgb(90, 98, 110)),
        (TypeKey, "T", Color.FromArgb(176, 112, 20)),
        (BoolKey, "B", Color.FromArgb(32, 98, 190)),
        (StringKey, "S", Color.FromArgb(168, 56, 40)),
        (FloatKey, "F", Color.FromArgb(20, 122, 112)),
        (IntegerKey, "I", Color.FromArgb(38, 124, 56)),
        (CustomKey, "C", Color.FromArgb(118, 70, 168)),
    ];

    /// <summary>Related types share an icon, so the tree stays easy to scan.</summary>
    public static string GetKey(FieldKind kind) => kind switch
    {
        FieldKind.Bool => BoolKey,
        FieldKind.String or FieldKind.Char => StringKey,
        FieldKind.Float or FieldKind.Double or FieldKind.Decimal => FloatKey,
        >= FieldKind.SByte and <= FieldKind.NUInt => IntegerKey,
        _ => CustomKey,
    };

    /// <summary>Rounded, colored letter tiles for the tree.</summary>
    public static ImageList CreateTreeImages(int size)
    {
        var images = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(size, size) };
        foreach (var (key, text, color) in TreeIcons)
            images.Images.Add(key, DrawTile(text, color, size));
        return images;
    }

    /// <summary>Toolbar icon taken from the icon font that ships with Windows 10 and 11.</summary>
    public static Bitmap CreateGlyph(char glyph, int size, Color color)
    {
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Segoe MDL2 Assets", size * 0.9F, FontStyle.Regular, GraphicsUnit.Pixel);
        DrawCentered(graphics, glyph.ToString(), font, color, size);
        return bitmap;
    }

    private static Bitmap DrawTile(string text, Color color, int size)
    {
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        float radius = size * 0.4F;
        float edge = size - 1.5F;
        using var path = new GraphicsPath();
        path.AddArc(0.5F, 0.5F, radius, radius, 180, 90);
        path.AddArc(edge - radius, 0.5F, radius, radius, 270, 90);
        path.AddArc(edge - radius, edge - radius, radius, radius, 0, 90);
        path.AddArc(0.5F, edge - radius, radius, radius, 90, 90);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        graphics.FillPath(brush, path);

        using var font = new Font("Segoe UI", size * 0.68F, FontStyle.Bold, GraphicsUnit.Pixel);
        DrawCentered(graphics, text, font, Color.White, size - 1);
        return bitmap;
    }

    private static void DrawCentered(Graphics graphics, string text, Font font, Color color, int size)
    {
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };
        using var brush = new SolidBrush(color);
        graphics.DrawString(text, font, brush, new RectangleF(0, 0, size, size), format);
    }
}
