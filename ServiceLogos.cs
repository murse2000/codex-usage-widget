using System.Drawing.Drawing2D;

namespace CodexUsageWidget;

/// <summary>그래프 범례에 쓰는 서비스 로고. OpenAI는 내장 PNG를, OpenCode는 벡터를 그린다.</summary>
internal static class ServiceLogos
{
    private static readonly Dictionary<int, Bitmap> Tinted = new();
    private static Bitmap? openAiSource;

    internal static void Draw(Graphics graphics, string service, RectangleF bounds, Color color)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        switch (service)
        {
            case "Codex":
                DrawOpenAi(graphics, bounds, color);
                break;
            case "Go":
                DrawOpenCode(graphics, bounds, color);
                break;
            case "Gemini":
                DrawGemini(graphics, bounds, color);
                break;
            default:
                DrawClaude(graphics, bounds, color);
                break;
        }
    }

    private static void DrawOpenAi(Graphics graphics, RectangleF bounds, Color color)
    {
        if (OpenAiSource() is not { } source) return;
        if (!Tinted.TryGetValue(color.ToArgb(), out var tinted))
        {
            tinted = new Bitmap(source.Width, source.Height);
            for (var y = 0; y < source.Height; y++)
                for (var x = 0; x < source.Width; x++)
                {
                    var pixel = source.GetPixel(x, y);
                    if (pixel.A == 0) continue;
                    tinted.SetPixel(x, y, Color.FromArgb(pixel.A, color));
                }
            Tinted[color.ToArgb()] = tinted;
        }
        var previous = graphics.InterpolationMode;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(tinted, bounds);
        graphics.InterpolationMode = previous;
    }

    private static Bitmap? OpenAiSource()
    {
        if (openAiSource is not null) return openAiSource;
        using var stream = typeof(ServiceLogos).Assembly.GetManifestResourceStream("CodexUsageWidget.openai.png");
        if (stream is null) return null;
        openAiSource = new Bitmap(stream);
        return openAiSource;
    }

    /// <summary>OpenCode 마크: 안쪽이 뚫린 굵은 사각 프레임.</summary>
    private static void DrawOpenCode(Graphics graphics, RectangleF bounds, Color color)
    {
        var scale = Math.Min(bounds.Width / 24f, bounds.Height / 24f);
        var left = bounds.X + (bounds.Width - 24f * scale) / 2f;
        var top = bounds.Y + (bounds.Height - 24f * scale) / 2f;
        using var path = new GraphicsPath(FillMode.Alternate);
        path.AddRectangle(new RectangleF(left + 2f * scale, top, 20f * scale, 24f * scale));
        path.AddRectangle(new RectangleF(left + 7f * scale, top + 4.8f * scale, 10f * scale, 14.4f * scale));
        using var brush = new SolidBrush(color);
        graphics.FillPath(brush, path);
    }

    /// <summary>Gemini 마크: 안쪽으로 휘는 네 갈래 반짝임.</summary>
    private static void DrawGemini(Graphics graphics, RectangleF bounds, Color color)
    {
        var centerX = bounds.X + bounds.Width / 2f;
        var centerY = bounds.Y + bounds.Height / 2f;
        var rx = bounds.Width * 0.46f;
        var ry = bounds.Height * 0.46f;
        var innerX = rx * 0.16f;
        var innerY = ry * 0.16f;
        var top = new PointF(centerX, centerY - ry);
        var right = new PointF(centerX + rx, centerY);
        var bottom = new PointF(centerX, centerY + ry);
        var left = new PointF(centerX - rx, centerY);
        using var path = new GraphicsPath();
        path.StartFigure();
        path.AddBezier(top, new PointF(centerX + innerX, centerY - innerY),
            new PointF(centerX + innerX, centerY - innerY), right);
        path.AddBezier(right, new PointF(centerX + innerX, centerY + innerY),
            new PointF(centerX + innerX, centerY + innerY), bottom);
        path.AddBezier(bottom, new PointF(centerX - innerX, centerY + innerY),
            new PointF(centerX - innerX, centerY + innerY), left);
        path.AddBezier(left, new PointF(centerX - innerX, centerY - innerY),
            new PointF(centerX - innerX, centerY - innerY), top);
        path.CloseFigure();
        using var brush = new SolidBrush(color);
        graphics.FillPath(brush, path);
    }

    /// <summary>Claude 마크: 여섯 갈래 별.</summary>
    private static void DrawClaude(Graphics graphics, RectangleF bounds, Color color)
    {
        var centerX = bounds.X + bounds.Width / 2f;
        var centerY = bounds.Y + bounds.Height / 2f;
        var radius = Math.Min(bounds.Width, bounds.Height) * 0.43f;
        using var pen = new Pen(color, Math.Max(1.3f, bounds.Width * 0.14f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        for (var index = 0; index < 6; index++)
        {
            var angle = index * Math.PI / 3 - Math.PI / 2;
            graphics.DrawLine(pen,
                centerX + (float)Math.Cos(angle) * radius * 0.18f,
                centerY + (float)Math.Sin(angle) * radius * 0.18f,
                centerX + (float)Math.Cos(angle) * radius,
                centerY + (float)Math.Sin(angle) * radius);
        }
    }
}
