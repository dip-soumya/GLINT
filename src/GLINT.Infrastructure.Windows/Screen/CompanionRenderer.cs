using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace GLINT.Infrastructure.Windows.Screen;

public enum CompanionMood { Idle, Listening, Thinking, Speaking, Acting, Waiting, Done, Problem }

/// <param name="Seconds">A running clock for the idle twinkle and other loops.</param>
/// <param name="MoodSeconds">Time since the mood began, for one-off effects (the "done" burst, the "problem" shake).</param>
/// <param name="Level">Microphone loudness 0–1 while listening.</param>
/// <param name="Focus">Fraction of a focus session left (1 = just started), or null.</param>
/// <param name="Label">Shown beside the sparkle while it points at something.</param>
public sealed record CompanionFrame(CompanionMood Mood, double Seconds, double MoodSeconds = 10, double Level = 0, double? Focus = null, string? Label = null);

/// <summary>
/// Draws GLINT's cursor companion: a small glowing four-point sparkle (a "glint") whose motion says what GLINT is doing.
/// Kept apart from the window so frames can be rendered to files and looked at.
/// </summary>
public static class CompanionRenderer
{
    /// <summary>Where the sparkle's centre sits in the bitmap, in DIPs (the window is placed so this lands on the target).</summary>
    public const float AnchorDip = 26;
    /// <summary>The sparkle's centre relative to the mouse pointer's tip, in DIPs: just below-right of the arrow, not on it.</summary>
    public const float CursorOffsetXDip = 26, CursorOffsetYDip = 30;
    private const float HeightDip = 52, BodyWidthDip = 82;

    private static readonly Color Blue = Color.FromArgb(0x4C, 0xC2, 0xFF), Violet = Color.FromArgb(0x7A, 0x6C, 0xFF),
        Cyan = Color.FromArgb(0x3D, 0xDB, 0xFF), Amber = Color.FromArgb(0xFF, 0xB5, 0x47), Green = Color.FromArgb(0x3D, 0xDC, 0x97),
        Red = Color.FromArgb(0xFF, 0x5C, 0x6C), LabelBack = Color.FromArgb(230, 0x0B, 0x0E, 0x14);

    public static Color ColorOf(CompanionMood mood) => mood switch
    {
        CompanionMood.Thinking => Violet,
        CompanionMood.Acting => Cyan,
        CompanionMood.Waiting => Amber,
        CompanionMood.Done => Green,
        CompanionMood.Problem => Red,
        _ => Blue
    };

    public static Bitmap Render(CompanionFrame f, double scale)
    {
        ArgumentNullException.ThrowIfNull(f);
        var s = (float)scale;
        using var measure = Graphics.FromHwnd(0);
        using var labelFont = new Font("Segoe UI Semibold", 9.5f * s, FontStyle.Regular, GraphicsUnit.Point);
        var labelSize = f.Label is { Length: > 0 } label ? measure.MeasureString(label, labelFont) : SizeF.Empty;
        var width = (int)Math.Ceiling(BodyWidthDip * s + (labelSize.Width > 0 ? labelSize.Width + 20 * s : 0));
        var bitmap = new Bitmap(width, (int)Math.Ceiling(HeightDip * s), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var color = ColorOf(f.Mood);
        float cx = AnchorDip * s, cy = AnchorDip * s, r = 9f * s, t = (float)f.Seconds, m = (float)f.MoodSeconds;
        var spin = 0f;
        var size = 1f;
        switch (f.Mood)
        {
            case CompanionMood.Idle:
                spin = MathF.Sin(t * 0.8f) * 12;
                size = 1 + 0.06f * MathF.Sin(t * 2.1f);
                break;
            case CompanionMood.Listening:
                size = 1.08f + 0.25f * (float)Math.Clamp(f.Level, 0, 1);
                Bars(g, cx + r * 1.9f, cy, s, t, f.Level, color);
                break;
            case CompanionMood.Thinking:
                spin = t * 140;
                Orbit(g, cx, cy, r * 1.75f, s, t, color);
                break;
            case CompanionMood.Speaking:
                size = 1 + 0.14f * MathF.Abs(MathF.Sin(t * 7));
                Ripple(g, cx, cy, r, s, t % 1f, color);
                break;
            case CompanionMood.Acting:
                spin = t * 90;
                Spinner(g, cx, cy, r * 1.7f, s, t, color);
                break;
            case CompanionMood.Waiting:
                size = 1 + 0.1f * MathF.Sin(t * 3);
                break;
            case CompanionMood.Done:
                size = 1.15f;
                if (m < 0.7f) Ripple(g, cx, cy, r, s, m / 0.7f, color);
                break;
            case CompanionMood.Problem:
                cx += MathF.Sin(m * 40) * 2.5f * s * MathF.Max(0, 1 - m * 1.6f);
                break;
        }
        if (f.Focus is { } focus) FocusRing(g, cx, cy, r * 2.25f, s, (float)Math.Clamp(focus, 0, 1));

        Glow(g, cx, cy, r * 2.4f * size, color);
        Sparkle(g, cx, cy, r * size, spin, color);
        // The small companion glint, twinkling a little out of step with the big one.
        var twinkle = 0.5f + 0.5f * MathF.Sin(t * 2.6f + 1.3f);
        Sparkle(g, cx + r * 1.15f, cy - r * 1.15f, r * 0.32f * (0.7f + 0.3f * twinkle), -spin, Color.FromArgb((int)(120 + 135 * twinkle), color));

        if (labelSize.Width > 0) Label(g, f.Label!, labelFont, cx + r * 2.2f, cy, labelSize, s);
        return bitmap;
    }

    /// <summary>A four-point star whose sides curve inwards, white at the heart.</summary>
    private static void Sparkle(Graphics g, float cx, float cy, float r, float degrees, Color color)
    {
        using var path = new GraphicsPath();
        var c = r * 0.12f;
        PointF P(float x, float y) => new(cx + x, cy + y);
        path.AddBezier(P(0, -r), P(c, -c), P(c, -c), P(r, 0));
        path.AddBezier(P(r, 0), P(c, c), P(c, c), P(0, r));
        path.AddBezier(P(0, r), P(-c, c), P(-c, c), P(-r, 0));
        path.AddBezier(P(-r, 0), P(-c, -c), P(-c, -c), P(0, -r));
        path.CloseFigure();
        using var turn = new Matrix();
        turn.RotateAt(degrees, new PointF(cx, cy));
        path.Transform(turn);
        using var fill = new PathGradientBrush(path)
        {
            CenterPoint = new PointF(cx, cy),
            CenterColor = Color.FromArgb(color.A, 255, 255, 255),
            SurroundColors = [color]
        };
        g.FillPath(fill, path);
        // A darker edge keeps it visible on white pages, where the white-to-blue fill alone washes out.
        using var edge = new Pen(Color.FromArgb(color.A * 3 / 4, Darker(color)), Math.Max(1f, r * 0.11f)) { LineJoin = LineJoin.Round };
        g.DrawPath(edge, path);
    }

    private static Color Darker(Color c) => Color.FromArgb(c.R * 55 / 100, c.G * 55 / 100, c.B * 55 / 100);

    private static void Glow(Graphics g, float cx, float cy, float radius, Color color)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(cx - radius, cy - radius, radius * 2, radius * 2);
        using var glow = new PathGradientBrush(path) { CenterColor = Color.FromArgb(95, color), SurroundColors = [Color.FromArgb(0, color)] };
        g.FillPath(glow, path);
    }

    /// <summary>Voice bars that follow the microphone, each a little out of phase so it reads as speech.</summary>
    private static void Bars(Graphics g, float x, float cy, float s, float t, double level, Color color)
    {
        using var brush = new SolidBrush(color);
        var loud = (float)Math.Clamp(level, 0, 1);
        for (var i = 0; i < 4; i++)
        {
            var h = (3 + 15 * loud * (0.55f + 0.45f * MathF.Abs(MathF.Sin(t * 9 + i * 1.3f)))) * s;
            using var bar = Rounded(new RectangleF(x + i * 4.5f * s, cy - h / 2, 2.6f * s, h), 1.3f * s);
            g.FillPath(brush, bar);
        }
    }

    private static void Orbit(Graphics g, float cx, float cy, float radius, float s, float t, Color color)
    {
        using var dot = new SolidBrush(color);
        for (var i = 0; i < 3; i++)
        {
            var a = t * 4 + i * MathF.PI * 2 / 3;
            g.FillEllipse(dot, cx + radius * MathF.Cos(a) - 1.7f * s, cy + radius * MathF.Sin(a) - 1.7f * s, 3.4f * s, 3.4f * s);
        }
    }

    private static void Ripple(Graphics g, float cx, float cy, float r, float s, float phase, Color color)
    {
        var radius = r + phase * 13 * s;
        using var pen = new Pen(Color.FromArgb((int)(170 * (1 - phase)), color), 1.6f * s);
        g.DrawEllipse(pen, cx - radius, cy - radius, radius * 2, radius * 2);
    }

    private static void Spinner(Graphics g, float cx, float cy, float radius, float s, float t, Color color)
    {
        using var pen = new Pen(color, 2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, cx - radius, cy - radius, radius * 2, radius * 2, t * 360 % 360, 250);
    }

    private static void FocusRing(Graphics g, float cx, float cy, float radius, float s, float left)
    {
        using var track = new Pen(Color.FromArgb(55, Green), 1.6f * s);
        using var arc = new Pen(Green, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(track, cx - radius, cy - radius, radius * 2, radius * 2);
        if (left > 0.002f) g.DrawArc(arc, cx - radius, cy - radius, radius * 2, radius * 2, -90, 360 * left);
    }

    private static void Label(Graphics g, string text, Font font, float x, float cy, SizeF size, float s)
    {
        float padX = 8 * s, padY = 3.5f * s, w = size.Width + padX * 2, h = size.Height + padY * 2;
        using var pill = Rounded(new RectangleF(x, cy - h / 2, w, h), h / 2);
        using var back = new SolidBrush(LabelBack);
        using var white = new SolidBrush(Color.White);
        g.FillPath(back, pill);
        g.DrawString(text, font, white, x + padX, cy - h / 2 + padY);
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
