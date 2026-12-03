using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace CodexUsageWidget;

/// <summary>메인창 카드에 그릴 한 구간. Remaining은 이미 100 - 사용률로 계산된 값이다.</summary>
internal sealed record BoardWindow(string Label, int Remaining, int WindowMinutes, long ResetsAt);

/// <summary>메인창 카드 하나. 한 서비스의 모든 한도를 순환 없이 함께 보여준다.</summary>
internal sealed record BoardService(string Name, string Subtitle, Color Accent, bool Stale,
    IReadOnlyList<BoardWindow> Windows);

/// <summary>
/// 메인창의 사용량 영역. 서비스마다 유리 카드 하나를 그리고 그 안에 모든 한도를
/// 큰 잔여 비율·게이지바·초기화 시각과 함께 펼쳐 그린다.
/// </summary>
internal sealed class UsageBoard : Control
{
    private static readonly Color TextColor = Color.FromArgb(31, 45, 67);
    private static readonly Color Muted = Color.FromArgb(89, 108, 134);
    private static readonly Color Warning = Color.FromArgb(173, 109, 20);
    private static readonly Color Danger = Color.FromArgb(199, 58, 69);
    private static readonly Color StaleColor = Color.FromArgb(112, 121, 134);
    private readonly Font nameFont = new("Segoe UI", 10f, FontStyle.Bold);
    private readonly Font subtitleFont = new("Segoe UI", 7.5f);
    private readonly Font labelFont = new("Segoe UI", 8.5f);
    private readonly Font percentFont = new("Segoe UI", 15f, FontStyle.Bold);
    private readonly Font resetFont = new("Segoe UI", 7.5f);
    private readonly Font pillFont = new("Segoe UI", 7f, FontStyle.Bold);
    private IReadOnlyList<BoardService> services = Array.Empty<BoardService>();

    internal UsageBoard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = false;
        AccessibleName = "사용량";
    }

    internal IReadOnlyList<BoardService> Services => services;
    internal int WindowCount => services.Sum(service => service.Windows.Count);

    internal void SetServices(IReadOnlyList<BoardService> next)
    {
        services = next;
        AccessibleDescription = next.Count == 0
            ? "표시할 사용량이 없습니다."
            : string.Join(". ", next.Select(service => service.Name + " " + string.Join(", ",
                service.Windows.Select(window => $"{window.Label} {window.Remaining}%"))));
        Invalidate();
    }

    private static float ScaleOf(Control control) => Math.Max(0.75f, control.DeviceDpi / 96f);

    /// <summary>카드 사이 여백까지 포함한 전체 높이.</summary>
    internal int ContentHeight
    {
        get
        {
            var scale = ScaleOf(this);
            var height = 4f;
            foreach (var service in services)
                height += CardHeight(service.Windows.Count, scale) + 10f * scale;
            return (int)Math.Ceiling(Math.Max(height, 44f * scale));
        }
    }

    private static float CardHeight(int windows, float scale) => (14f + 24f + windows * 58f + 10f) * scale;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        var scale = ScaleOf(this);
        var width = Math.Max(40f, ClientSize.Width - 12f * scale);
        var y = 2f * scale;

        if (services.Count == 0)
        {
            DrawEmpty(graphics, width, scale, y);
            return;
        }

        foreach (var service in services)
        {
            var card = new RectangleF(6f * scale, y, width, CardHeight(service.Windows.Count, scale));
            DrawCard(graphics, card, service, scale);
            y += card.Height + 10f * scale;
        }
    }

    private void DrawCard(Graphics graphics, RectangleF bounds, BoardService service, float scale)
    {
        DrawSurface(graphics, bounds, scale);

        var accent = service.Stale ? StaleColor : service.Accent;
        var left = bounds.X + 16f * scale;
        var top = bounds.Y + 14f * scale;
        using (var glow = new SolidBrush(Color.FromArgb(44, accent)))
            graphics.FillEllipse(glow, left - 3f * scale, top + 1f * scale, 16f * scale, 16f * scale);
        using (var dot = new SolidBrush(accent))
            graphics.FillEllipse(dot, left + 1f * scale, top + 5f * scale, 8f * scale, 8f * scale);
        DrawText(graphics, service.Name, nameFont, TextColor,
            new RectangleF(left + 16f * scale, top - 2f * scale, bounds.Width - 120f * scale, 20f * scale), StringAlignment.Near);

        var nameWidth = graphics.MeasureString(service.Name, nameFont).Width;
        if (!string.IsNullOrWhiteSpace(service.Subtitle))
            DrawText(graphics, service.Subtitle, subtitleFont, Muted,
                new RectangleF(left + 22f * scale + nameWidth, top + 1f * scale, bounds.Width - 150f * scale, 18f * scale),
                StringAlignment.Near);

        if (service.Stale)
        {
            var pill = new RectangleF(bounds.Right - 78f * scale, top + 1f * scale, 64f * scale, 18f * scale);
            using var pillPath = GlassForm.RoundedRectangle(pill, pill.Height / 2f);
            using var pillFill = new SolidBrush(Color.FromArgb(28, accent));
            graphics.FillPath(pillFill, pillPath);
            DrawText(graphics, "조회 지연", pillFont, accent,
                RectangleF.Inflate(pill, -6f * scale, 0), StringAlignment.Center);
        }

        var rowTop = top + 26f * scale;
        var barWidth = bounds.Width - 32f * scale;
        foreach (var window in service.Windows)
        {
            DrawText(graphics, window.Label, labelFont, Muted,
                new RectangleF(left, rowTop - 2f * scale, bounds.Width - 120f * scale, 18f * scale), StringAlignment.Near);
            DrawText(graphics, $"{window.Remaining}% 남음", percentFont, RemainingColor(window.Remaining, accent),
                new RectangleF(bounds.Right - 150f * scale, rowTop - 6f * scale, 134f * scale, 26f * scale), StringAlignment.Far);

            var bar = new RectangleF(left, rowTop + 20f * scale, barWidth, 6f * scale);
            using (var track = GlassForm.RoundedRectangle(bar, bar.Height / 2f))
            using (var trackBrush = new SolidBrush(Color.FromArgb(36, 60, 80, 110)))
                graphics.FillPath(trackBrush, track);
            var filled = Math.Max(bar.Height, bar.Width * Math.Clamp(window.Remaining, 0, 100) / 100f);
            if (window.Remaining > 0)
            {
                var fillBounds = new RectangleF(bar.X, bar.Y, filled, bar.Height);
                using var fillPath = GlassForm.RoundedRectangle(fillBounds, bar.Height / 2f);
                using var barBrush = new SolidBrush(RemainingColor(window.Remaining, accent));
                graphics.FillPath(barBrush, fillPath);
                using var gloss = new LinearGradientBrush(fillBounds,
                    Color.FromArgb(90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
                graphics.FillPath(gloss, fillPath);
            }

            var reset = window.ResetsAt > 0
                ? $"{DateTimeOffset.FromUnixTimeSeconds(window.ResetsAt).ToLocalTime():M/d HH:mm} 초기화 · {RemainingText(window.WindowMinutes, ResetLeft(window.ResetsAt))}"
                : "초기화 시각 정보 없음";
            DrawText(graphics, reset, resetFont, Muted,
                new RectangleF(left, rowTop + 29f * scale, barWidth, 15f * scale), StringAlignment.Near);
            rowTop += 58f * scale;
        }
    }

    private static void DrawSurface(Graphics graphics, RectangleF bounds, float scale)
    {
        for (var layer = 3; layer >= 1; layer--)
        {
            var shadow = RectangleF.Inflate(bounds, layer * scale, layer * scale);
            shadow.Offset(0, 2f * scale);
            using var shadowPath = GlassForm.RoundedRectangle(shadow, (20f + layer) * scale);
            using var shadowBrush = new SolidBrush(Color.FromArgb(8, 40, 60, 90));
            graphics.FillPath(shadowBrush, shadowPath);
        }
        using var card = GlassForm.RoundedRectangle(bounds, 20f * scale);
        using (var fill = new LinearGradientBrush(bounds,
            Color.FromArgb(248, 255, 255, 255), Color.FromArgb(200, 235, 244, 255), 90f))
            graphics.FillPath(fill, card);
        using (var gloss = new LinearGradientBrush(
            new RectangleF(bounds.X, bounds.Y, bounds.Width, Math.Max(1f, bounds.Height * 0.45f)),
            Color.FromArgb(120, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            graphics.FillPath(gloss, card);
        using var rim = new Pen(Color.FromArgb(225, 255, 255, 255), 1.1f * scale);
        graphics.DrawPath(rim, card);
    }

    private void DrawEmpty(Graphics graphics, float width, float scale, float y)
    {
        var bounds = new RectangleF(6f * scale, y, width, 52f * scale);
        DrawSurface(graphics, bounds, scale);
        DrawText(graphics, "표시할 사용량이 없습니다", labelFont, TextColor,
            RectangleF.Inflate(bounds, -16f * scale, 0), StringAlignment.Center);
    }

    /// <summary>잔여량에 따라 게이지 색을 정한다. 30% 미만은 경고, 10% 미만은 위험이다.</summary>
    internal static Color RemainingColor(int remaining, Color accent)
        => remaining < 10 ? Danger : remaining < 30 ? Warning : accent;

    private static TimeSpan ResetLeft(long resetsAt)
    {
        var left = DateTimeOffset.FromUnixTimeSeconds(resetsAt) - DateTimeOffset.Now;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    private static string RemainingText(int windowMinutes, TimeSpan left) => windowMinutes switch
    {
        300 => $"{(int)Math.Ceiling(left.TotalMinutes)}분 남음",
        10080 => $"{(int)left.TotalDays}일 {left.Hours}시간 남음",
        _ => left >= TimeSpan.FromDays(1)
            ? $"{(int)left.TotalDays}일 {left.Hours}시간 남음"
            : $"{(int)Math.Ceiling(left.TotalHours)}시간 남음"
    };

    private static void DrawText(Graphics graphics, string text, Font font, Color color,
        RectangleF bounds, StringAlignment horizontal)
    {
        using var format = new StringFormat
        {
            Alignment = horizontal,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        using var brush = new SolidBrush(color);
        graphics.DrawString(text, font, brush, bounds, format);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            nameFont.Dispose();
            subtitleFont.Dispose();
            labelFont.Dispose();
            percentFont.Dispose();
            resetFont.Dispose();
            pillFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
