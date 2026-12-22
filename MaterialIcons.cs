using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CodexUsageWidget;

/// <summary>
/// Android Flow Deck(Compose Material Icons Rounded)와 같은 모양의 아이콘을 그리기 위한 글꼴 도우미.
/// MaterialIconsRound-Regular.otf(Apache 2.0)를 실행 파일에 포함한다.
/// </summary>
internal static class MaterialIcons
{
    private static readonly Lazy<FontFamily> LazyFamily = new(LoadFamily, LazyThreadSafetyMode.ExecutionAndPublication);
    private static PrivateFontCollection? collection;
    private static IntPtr fontMemory;

    private static readonly Dictionary<string, string> Glyphs = new(StringComparer.Ordinal)
    {
        ["folder"] = "\uE2C7",
        ["note"] = "\uE873",
        ["calc"] = "\uEA5F",
        ["copy"] = "\uF08A",
        ["paste"] = "\uF098",
        ["cut"] = "\uF08B",
        ["save"] = "\uE161",
        ["shot"] = "\uE3C2",
        ["mic"] = "\uE02B",
        ["moon"] = "\uE51C",
        ["key"] = "\uE312",
        ["star"] = "\uE838",
        ["music"] = "\uE405",
        ["back"] = "\uE166",
        ["find"] = "\uE8B6",
        ["play"] = "\uE037",
        ["mute"] = "\uE04F",
        ["media"] = "\uE044",
        ["volume"] = "\uE050",
    };

    internal static FontFamily Family => LazyFamily.Value;

    internal static bool TryGetGlyph(string icon, out string glyph) => Glyphs.TryGetValue(icon, out glyph!);

    internal static Color Tint(string icon) => icon switch
    {
        "folder" => Color.FromArgb(0xff, 0xbb, 0x06),
        "note" or "save" => Color.FromArgb(0x08, 0x7c, 0xff),
        "moon" => Color.FromArgb(0x88, 0x53, 0xff),
        "mic" => Color.FromArgb(0xe7, 0x4e, 0x59),
        _ => Color.FromArgb(0x3a, 0x45, 0x59),
    };

    /// <summary>아이콘 글리프 윤곽을 지정한 중심·크기에 맞춰 그린다. 기준선 오차 없이 정중앙에 놓는다.</summary>
    internal static bool DrawGlyph(Graphics g, string icon, float centerX, float centerY, float pixelSize, Color tint)
    {
        if (!TryGetGlyph(icon, out var glyph)) return false;
        using var path = new GraphicsPath();
        path.AddString(glyph, Family, (int)FontStyle.Regular, pixelSize, PointF.Empty, StringFormat.GenericTypographic);
        if (path.PointCount == 0) return false;
        var bounds = path.GetBounds();
        using var matrix = new Matrix();
        matrix.Translate(centerX - (bounds.Left + bounds.Width / 2f), centerY - (bounds.Top + bounds.Height / 2f));
        path.Transform(matrix);
        using var brush = new SolidBrush(tint);
        g.FillPath(brush, path);
        return true;
    }

    private static FontFamily LoadFamily()
    {
        using var stream = typeof(MaterialIcons).Assembly.GetManifestResourceStream(
            "CodexUsageWidget.MaterialIconsRound-Regular.otf")
            ?? throw new InvalidOperationException("Material Icons 글꼴 리소스가 없습니다.");
        var bytes = new byte[stream.Length];
        var read = 0;
        while (read < bytes.Length)
        {
            var count = stream.Read(bytes, read, bytes.Length - read);
            if (count <= 0) break;
            read += count;
        }
        fontMemory = Marshal.AllocCoTaskMem(bytes.Length);
        Marshal.Copy(bytes, 0, fontMemory, bytes.Length);
        collection = new PrivateFontCollection();
        collection.AddMemoryFont(fontMemory, bytes.Length);
        if (collection.Families.Length == 0)
            throw new InvalidOperationException("Material Icons 글꼴을 불러오지 못했습니다.");
        return collection.Families[0];
    }
}
