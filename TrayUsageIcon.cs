using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CodexUsageWidget;

/// <summary>
/// 트레이 아이콘에 가장 빠듯한 잔여량을 숫자로 그린다.
/// 창을 숨겨도 색과 숫자만으로 상태를 알 수 있게 하는 것이 목적이다.
/// </summary>
internal static class TrayUsageIcon
{
    private static readonly Color Low = Color.FromArgb(199, 58, 69);
    private static readonly Color Warning = Color.FromArgb(173, 109, 20);
    private static readonly Color Normal = Color.FromArgb(18, 137, 105);
    private static readonly Color Stale = Color.FromArgb(112, 121, 134);

    internal static Color ColorFor(int remaining, bool stale)
        => stale ? Stale
            : remaining < 10 ? Low
            : remaining < 30 ? Warning
            : Normal;

    internal static Icon? Create(int? remaining, bool stale)
    {
        if (remaining is null) return null;
        var size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bitmap = Render(remaining.Value, stale, size);
        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    internal static Bitmap Render(int remaining, bool stale, int size = 16)
    {
        var pixels = Math.Max(8, size);
        var bitmap = new Bitmap(pixels, pixels);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Color.Transparent);

        var color = ColorFor(remaining, stale);
        using var background = new SolidBrush(color);
        using var shape = RoundedRectangle(new RectangleF(0.5f, 0.5f, pixels - 1f, pixels - 1f), pixels * 0.27f);
        graphics.FillPath(background, shape);

        var text = Math.Clamp(remaining, 0, 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var fontSize = text.Length >= 3 ? pixels * 0.40f : pixels * 0.54f;
        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var foreground = new SolidBrush(Color.White);
        graphics.DrawString(text, font, foreground, new RectangleF(0, 0, pixels, pixels), format);
        return bitmap;
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
