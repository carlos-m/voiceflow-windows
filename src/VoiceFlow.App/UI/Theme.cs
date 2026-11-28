using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace VoiceFlow.App.UI;

internal static class Theme
{
    // Dark palette taken from the floating indicator: near-black page, slightly raised cards,
    // a desaturated blue-grey accent and no saturated blocks of colour.
    public static readonly Color Background = Color.FromArgb(11, 14, 19);
    public static readonly Color Panel = Color.FromArgb(22, 27, 34);
    public static readonly Color Surface = Color.FromArgb(22, 27, 34);
    public static readonly Color SurfaceRaised = Color.FromArgb(27, 33, 42);
    public static readonly Color SurfaceBorder = Color.FromArgb(38, 46, 56);
    public static readonly Color Border = Color.FromArgb(38, 46, 56);
    public static readonly Color InputBorder = Color.FromArgb(51, 61, 73);
    public static readonly Color TextPrimary = Color.FromArgb(242, 245, 249);
    public static readonly Color TextSecondary = Color.FromArgb(170, 180, 192);
    public static readonly Color TextMuted = Color.FromArgb(132, 146, 163);
    public static readonly Color Accent = Color.FromArgb(174, 196, 218);
    public static readonly Color AccentHover = Color.FromArgb(199, 216, 232);
    public static readonly Color AccentSoft = Color.FromArgb(34, 43, 53);
    public static readonly Color OnAccent = Color.FromArgb(13, 16, 21);
    public static readonly Color Hover = Color.FromArgb(27, 34, 43);
    public static readonly Color Listening = Color.FromArgb(240, 90, 96);
    public static readonly Color Success = Color.FromArgb(126, 201, 168);
    public static readonly Color SuccessSoft = Color.FromArgb(20, 35, 29);
    public static readonly Color Danger = Color.FromArgb(224, 108, 117);
    public static readonly Color DangerFill = Color.FromArgb(168, 67, 75);
    public static readonly Color DangerHover = Color.FromArgb(190, 78, 87);
    public static readonly Color DangerSoft = Color.FromArgb(42, 25, 28);
    public static readonly Color Warning = Color.FromArgb(224, 164, 106);
    public static readonly Color WarningText = Color.FromArgb(233, 190, 144);
    public static readonly Color WarningSoft = Color.FromArgb(42, 35, 27);
    public static readonly Color Disabled = Color.FromArgb(107, 118, 132);
    public static readonly Color DisabledSurface = Color.FromArgb(26, 31, 39);
    public static readonly Color SwitchOff = Color.FromArgb(58, 67, 80);
    public static readonly Color SwitchOffHover = Color.FromArgb(75, 85, 99);
    public static readonly Color SwitchOn = Color.FromArgb(94, 122, 148);
    public static readonly Color SwitchKnob = Color.FromArgb(242, 245, 249);

    public static Font UiFont(float size = 9.5f, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", size, style, GraphicsUnit.Point);

    public static Font MonoFont(float size = 9f) =>
        new("Consolas", size, FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>Converts a 96-DPI design value to device pixels for custom painting.</summary>
    public static int Scale(Control control, int value) =>
        Math.Max(1, (int)Math.Round(value * control.DeviceDpi / 96.0));

    public static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(1, radius * 2);
        if (diameter >= bounds.Width || diameter >= bounds.Height)
        {
            path.AddEllipse(bounds);
            return path;
        }

        var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal static class VoiceFlowIcons
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateTrayIcon(bool listening)
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);

        using var background = new SolidBrush(listening ? Theme.Listening : Color.FromArgb(32, 35, 45));
        graphics.FillEllipse(background, 1, 1, 30, 30);

        using var pen = new Pen(Color.White, 2.2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };

        graphics.DrawRoundedCapsule(pen, new RectangleF(12.5f, 7f, 7f, 11f));
        graphics.DrawArc(pen, 9.5f, 12.5f, 13f, 10f, 0, 180);
        graphics.DrawLine(pen, 16f, 22.5f, 16f, 25.5f);
        graphics.DrawLine(pen, 12.5f, 25.7f, 19.5f, 25.7f);

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public static Icon CreateWindowIcon()
    {
        using var bitmap = new Bitmap(64, 64);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.Transparent);
        using var background = new SolidBrush(Color.FromArgb(32, 35, 45));
        graphics.FillEllipse(background, 1, 1, 62, 62);
        using var pen = new Pen(Color.White, 4.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawRoundedCapsule(pen, new RectangleF(25f, 14f, 14f, 22f));
        graphics.DrawArc(pen, 19f, 25f, 26f, 20f, 0, 180);
        graphics.DrawLine(pen, 32f, 45f, 32f, 51f);
        graphics.DrawLine(pen, 25f, 51.5f, 39f, 51.5f);

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static void DrawRoundedCapsule(this Graphics graphics, Pen pen, RectangleF bounds)
    {
        using var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, bounds.Width, bounds.Width, 180, 180);
        path.AddArc(bounds.Left, bounds.Bottom - bounds.Width, bounds.Width, bounds.Width, 0, 180);
        path.CloseFigure();
        graphics.DrawPath(pen, path);
    }
}
