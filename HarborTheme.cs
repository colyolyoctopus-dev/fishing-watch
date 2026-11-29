using System.Drawing.Drawing2D;

namespace FishingListener;

static class HarborTheme
{
    public static readonly Color Background = Color.FromArgb(16, 20, 24);
    public static readonly Color Panel = Color.FromArgb(29, 36, 41);
    public static readonly Color Field = Color.FromArgb(19, 26, 30);
    public static readonly Color Gold = Color.FromArgb(227, 183, 105);
    public static readonly Color Border = Color.FromArgb(105, 82, 50);
    public static readonly Color Text = Color.FromArgb(243, 230, 200);
    public static readonly Color Muted = Color.FromArgb(176, 189, 192);
    public static readonly Color Accent = Color.FromArgb(135, 213, 197);

    public static void Apply(Control container, Button primary)
    {
        foreach (Control child in container.Controls)
        {
            if (child is Button button)
            {
                bool main = button == primary;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = main ? Gold : Border;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(50, 67, 66);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(36, 51, 51);
                button.BackColor = main ? Color.FromArgb(57, 72, 59) : Panel;
                button.ForeColor = main ? Gold : Text;
                button.Padding = new Padding(9, 4, 9, 4);
                button.Cursor = Cursors.Hand;
            }
            else if (child is TextBoxBase or ListBox or ComboBox or NumericUpDown)
            {
                child.BackColor = Field;
                child.ForeColor = Text;
                if (child is ComboBox combo)
                {
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.DrawMode = DrawMode.OwnerDrawFixed;
                    combo.ItemHeight = 22;
                    combo.DrawItem += (_, args) =>
                    {
                        bool selected = (args.State & DrawItemState.Selected) != 0;
                        using var fill = new SolidBrush(selected ? Panel : Field);
                        args.Graphics.FillRectangle(fill, args.Bounds);
                        if (args.Index >= 0 && args.Index < combo.Items.Count)
                        {
                            var bounds = Rectangle.Inflate(args.Bounds, -4, 0);
                            string? label = combo.GetItemText(combo.Items[args.Index]);
                            TextRenderer.DrawText(args.Graphics, label, combo.Font, bounds,
                                combo.Enabled ? Text : Muted,
                                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        }
                        args.DrawFocusRectangle();
                    };
                }
            }
            Apply(child, primary);
        }
    }
}

sealed class HarborBanner : Control
{
    private readonly Bitmap logo = LoadLogo();
    private readonly Font titleFont = new("Georgia", 27, FontStyle.Bold);
    private readonly Font subtitleFont = new("Segoe UI", 10);
    public HarborBanner()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AccessibleName = "Fishing Watch";
        Dock = DockStyle.Fill;
        MinimumSize = new Size(0, 104);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var bounds = ClientRectangle;
        using var background = new LinearGradientBrush(bounds, Color.FromArgb(38, 66, 65), Color.FromArgb(21, 30, 37), 0f);
        e.Graphics.FillRectangle(background, bounds);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var edge = new Pen(HarborTheme.Border);
        e.Graphics.DrawRectangle(edge, 0, 0, bounds.Width - 1, bounds.Height - 1);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(logo, new Rectangle(13, 16, 70, 70));
        TextRenderer.DrawText(e.Graphics, "Fishing Watch", titleFont, new Point(94, 18), HarborTheme.Gold);
        TextRenderer.DrawText(e.Graphics, "World of Warcraft bite listener", subtitleFont, new Point(99, 64), HarborTheme.Text);
    }

    private static Bitmap LoadLogo()
    {
        using var stream = typeof(HarborBanner).Assembly.GetManifestResourceStream("FishingWatch.Logo")
            ?? throw new InvalidOperationException("The Fishing Watch logo resource is missing.");
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            logo.Dispose();
            titleFont.Dispose();
            subtitleFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

