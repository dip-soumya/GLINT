using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using GLINT.Core.Voice;

namespace GLINT.Infrastructure.Windows.Screen;

/// <summary>
/// Draws GLINT's on-screen pointers (glowing ring, step number, label) onto a transparent 32-bit bitmap that a
/// layered window shows over the desktop. Kept separate from the window so it can be rendered to a file and inspected.
/// </summary>
public static class PointerRenderer
{
    private static readonly Color Accent = Color.FromArgb(255, 0x4C, 0xC2, 0xFF);
    private static readonly Color Glow = Color.FromArgb(70, 0x3D, 0x8B, 0xFF);
    private static readonly Color Badge = Color.FromArgb(255, 0x3D, 0x8B, 0xFF);
    private static readonly Color LabelBack = Color.FromArgb(225, 0x0B, 0x0E, 0x14);

    /// <param name="origin">Top-left of the area the bitmap covers, in the same (physical) pixels as the points.</param>
    /// <param name="scale">DPI scale (1.0 = 96 dpi) so pointers look the same size on every display.</param>
    public static Bitmap Render(IReadOnlyList<ScreenPoint> points, Point origin, Size size, double scale)
    {
        ArgumentNullException.ThrowIfNull(points);
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque background
        float s = (float)scale, ring = 17 * s, badge = 9 * s; // small enough that neighbouring menu items don't overlap

        using var glow = new SolidBrush(Glow);
        using var ringPen = new Pen(Accent, 3 * s);
        using var dot = new SolidBrush(Accent);
        using var badgeFill = new SolidBrush(Badge);
        using var white = new SolidBrush(Color.White);
        using var labelBack = new SolidBrush(LabelBack);
        using var numberFont = new Font("Segoe UI", 8.5f * s, FontStyle.Bold, GraphicsUnit.Point);
        using var labelFont = new Font("Segoe UI Semibold", 10f * s, FontStyle.Regular, GraphicsUnit.Point);
        using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        var showNumbers = points.Count > 1;
        foreach (var p in points)
        {
            float x = p.X - origin.X, y = p.Y - origin.Y;
            g.FillEllipse(glow, x - ring * 1.25f, y - ring * 1.25f, ring * 2.5f, ring * 2.5f);
            g.DrawEllipse(ringPen, x - ring, y - ring, ring * 2, ring * 2);
            g.FillEllipse(dot, x - 2.5f * s, y - 2.5f * s, 5 * s, 5 * s);

            float bx = x + ring * 0.75f, by = y - ring * 0.75f;
            if (showNumbers)
            {
                g.FillEllipse(badgeFill, bx - badge, by - badge, badge * 2, badge * 2);
                g.DrawString(p.Step.ToString(CultureInfo.InvariantCulture), numberFont, white, new RectangleF(bx - badge, by - badge, badge * 2, badge * 2), centered);
            }
            if (p.Label.Length == 0) continue;

            var text = g.MeasureString(p.Label, labelFont);
            float padX = 8 * s, padY = 4 * s, w = text.Width + padX * 2, h = text.Height + padY * 2;
            // Label to the right of the ring; flip left near the right edge so it stays on screen.
            var lx = x + ring + 8 * s + w <= size.Width ? x + ring + 8 * s : x - ring - 8 * s - w;
            var ly = Math.Clamp(y - h / 2, 0, Math.Max(0, size.Height - h));
            using var pill = RoundedRect(new RectangleF(lx, ly, w, h), h / 2);
            g.FillPath(labelBack, pill);
            g.DrawString(p.Label, labelFont, white, lx + padX, ly + padY);
        }
        return bitmap;
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
