using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CodexUsageWidget;

internal sealed class UsageHistoryForm : GlassForm
{
    private readonly UsageHistoryStore store;
    private readonly ComboBox rangeBox = WidgetFormStyle.CreateComboBox();
    private readonly ComboBox serviceBox = WidgetFormStyle.CreateComboBox();
    private readonly ComboBox windowBox = WidgetFormStyle.CreateComboBox();
    private readonly Label summary = new();
    private readonly HistoryChart chart = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 30_000 };

    internal UsageHistoryForm(UsageHistoryStore store)
    {
        this.store = store;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "사용량 기록";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(580, 380);
        ForeColor = WidgetFormStyle.TextColor;
        var header = WidgetFormStyle.CreateHeader("사용량 기록", 580, Close);

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 58,
            Padding = new Padding(15, 8, 15, 4),
            BackColor = Color.Transparent,
            WrapContents = false
        };
        rangeBox.Items.AddRange(new object[] { "24시간", "7일", "30일" });
        serviceBox.Items.AddRange(new object[] { "전체", "ChatGPT", "Claude", "OpenCode Go", "Gemini" });
        windowBox.Items.AddRange(new object[] { "전체", "5시간", "주간", "월간" });
        rangeBox.SelectedIndex = 2;
        serviceBox.SelectedIndex = 0;
        windowBox.SelectedIndex = 0;
        AddFilter(filters, "기간", rangeBox);
        AddFilter(filters, "서비스", serviceBox);
        AddFilter(filters, "구간", windowBox);
        var refreshButton = WidgetFormStyle.CreateButton("새로고침");
        refreshButton.Margin = new Padding(4, 18, 0, 0);
        refreshButton.Click += (_, _) => Rebuild();
        filters.Controls.Add(refreshButton);
        refreshTimer.Tick += (_, _) => { if (!IsDisposed) Rebuild(); };
        refreshTimer.Start();

        summary.Dock = DockStyle.Top;
        summary.Height = 24;
        summary.Padding = new Padding(15, 2, 15, 0);
        summary.ForeColor = WidgetFormStyle.Muted;
        summary.Font = new Font("Segoe UI", 7.5f);
        summary.BackColor = Color.Transparent;

        chart.Dock = DockStyle.Fill;
        chart.BackColor = Color.Transparent;
        Controls.Add(chart);
        Controls.Add(summary);
        Controls.Add(filters);
        Controls.Add(header);
        ResumeLayout(true);
        Rebuild();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refreshTimer.Stop();
            refreshTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private void AddFilter(FlowLayoutPanel layout, string label, ComboBox box)
    {
        var group = new Panel { Size = new Size(112, 45), Margin = new Padding(0, 0, 6, 0), BackColor = Color.Transparent };
        var caption = WidgetFormStyle.CreateFilterLabel(label);
        caption.Location = new Point(0, 0);
        box.Location = new Point(0, 19);
        box.SelectedIndexChanged += (_, _) => Rebuild();
        group.Controls.Add(caption);
        group.Controls.Add(box);
        layout.Controls.Add(group);
    }

    private void Rebuild()
    {
        var range = rangeBox.SelectedIndex switch { 0 => TimeSpan.FromHours(24), 1 => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(30) };
        var now = DateTimeOffset.Now;
        IReadOnlyList<UsageHistoryPoint> points;
        try
        {
            points = store.Load(range, now).Where(point => Matches(point)).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            summary.Text = "사용량 기록을 읽지 못했습니다. 잠시 후 다시 시도합니다.";
            chart.SetData(Array.Empty<UsageHistorySegment>(), now, range);
            return;
        }
        var segments = UsageHistorySeries.Build(points, range, now, 240);
        chart.SetData(segments, now, range);
        summary.Text = points.Count == 0
            ? "아직 기록이 없습니다. 사용량을 갱신하면 추세가 쌓입니다."
            : $"기록 {points.Count}개 · 최근 {DateTimeOffset.FromUnixTimeSeconds(points[^1].TimestampUtc).ToLocalTime():M/d HH:mm}";
    }

    private bool Matches(UsageHistoryPoint point)
    {
        var service = serviceBox.SelectedIndex;
        if (service == 1 && point.Service != "Codex") return false;
        if (service == 2 && point.Service != "Claude") return false;
        if (service == 3 && point.Service != "Go") return false;
        if (service == 4 && point.Service != "Gemini") return false;
        return windowBox.SelectedIndex switch
        {
            1 => point.Key is "300" or "rolling",
            2 => point.Key is "10080" or "weekly",
            3 => point.Key == "monthly",
            _ => true
        };
    }
}

internal sealed class HistoryChart : Control
{
    private static readonly Color GridColor = Color.FromArgb(34, 89, 108, 134);
    private static readonly Color AxisColor = Color.FromArgb(130, 89, 108, 134);
    private IReadOnlyList<UsageHistorySegment> segments = Array.Empty<UsageHistorySegment>();
    private DateTimeOffset now;
    private TimeSpan range = TimeSpan.FromDays(30);

    internal HistoryChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    internal void SetData(IReadOnlyList<UsageHistorySegment> value, DateTimeOffset now, TimeSpan range)
    {
        // 리셋 주기별 조각을 유지해 0으로 떨어지는 선을 잇지 않는다.
        // 구간마다 최근 60주기, 조각마다 80점으로 제한해 30일 기록에서도 가볍게 그린다.
        segments = value
            .Where(segment => segment.Points.Count > 0)
            .GroupBy(segment => (segment.Service, segment.Key))
            .SelectMany(group => group
                .OrderByDescending(segment => segment.Points[^1].TimestampUtc)
                .Take(60))
            .Select(segment => new UsageHistorySegment(segment.Service, segment.Key, segment.Label,
                segment.ResetsAt, UsageHistorySeries.Downsample(segment.Points, 80)))
            .ToArray();
        this.now = now;
        this.range = range;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        try
        {
            PaintChart(e.Graphics);
        }
        catch (Exception error)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                File.AppendAllText(Path.Combine(AppPaths.DataDirectory, "chart-error.log"),
                    $"{DateTimeOffset.Now:O} {error}{Environment.NewLine}");
            }
            catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
            e.Graphics.Clear(BackColor);
            using var font = new Font("Segoe UI", 8f);
            TextRenderer.DrawText(e.Graphics, "그래프를 표시하지 못했습니다. 기록은 그대로 보관됩니다.",
                font, ClientRectangle, WidgetFormStyle.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    private void PaintChart(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var scale = Math.Max(0.9f, DeviceDpi / 96f);
        using var legendFont = new Font("Segoe UI", 7.5f);
        using var axisFont = new Font("Segoe UI", 7f);
        using var legendBrush = new SolidBrush(WidgetFormStyle.Muted);

        var legend = segments.GroupBy(segment => new { segment.Service, segment.Key })
            .Select(group => group.First())
            .Take(6)
            .ToArray();
        var rowsBottom = DrawLegend(g, legend, legendFont, scale);
        var plot = new RectangleF(40f * scale, rowsBottom + 10f * scale,
            Math.Max(1f, Width - 56f * scale), Math.Max(1f, Height - rowsBottom - 40f * scale));
        if (plot.Width < 20 || plot.Height < 30) return;

        DrawPlotSurface(g, plot, scale);
        using (var clip = GlassForm.RoundedRectangle(plot, 12f * scale))
            g.SetClip(clip);

        foreach (var percent in new[] { 0, 25, 50, 75, 100 })
        {
            var y = plot.Bottom - plot.Height * percent / 100f;
            using var grid = new Pen(GridColor, Math.Max(1f, scale)) { DashStyle = DashStyle.Dash };
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            if (percent is 0 or 50 or 100)
                TextRenderer.DrawText(g, $"{percent}%", axisFont, new Point((int)(4 * scale), (int)(y - axisFont.Height / 2f)),
                    AxisColor, TextFormatFlags.NoPadding);
        }

        var start = now - range;
        for (var index = 0; index <= 4; index++)
        {
            var x = plot.Left + plot.Width * index / 4f;
            var time = start + range * index / 4.0;
            var text = range.TotalDays >= 1.5
                ? time.ToLocalTime().ToString("M/d")
                : time.ToLocalTime().ToString("HH:mm");
            var width = TextRenderer.MeasureText(g, text, axisFont).Width;
            TextRenderer.DrawText(g, text, axisFont,
                new Point((int)Math.Clamp(x - width / 2f, 2, Math.Max(2, Width - width - 2)),
                    (int)(plot.Bottom + 7f * scale)), AxisColor, TextFormatFlags.NoPadding);
        }

        var latestByKey = segments
            .GroupBy(segment => (segment.Service, segment.Key))
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(segment => segment.Points[^1].TimestampUtc).First());
        var projected = segments
            .Select(segment => (segment, points: segment.Points.Select(point => Project(point, plot, start)).ToArray()))
            .Where(item => item.points.Length > 0)
            .ToArray();

        // 오래된 리셋 주기는 선으로만 그리고, 현재 주기만 은은한 영역을 채운다.
        foreach (var (segment, points) in projected.Where(item => item.points.Length > 1))
        {
            if (!latestByKey.TryGetValue((segment.Service, segment.Key), out var latest)
                || !ReferenceEquals(latest, segment)) continue;
            using var line = SmoothLine(points);
            using var area = (GraphicsPath)line.Clone();
            area.AddLine(points[^1], new PointF(points[^1].X, plot.Bottom));
            area.AddLine(new PointF(points[^1].X, plot.Bottom), new PointF(points[0].X, plot.Bottom));
            area.CloseFigure();
            var color = ColorFor(segment);
            using var fill = new LinearGradientBrush(
                new RectangleF(plot.Left, plot.Top, plot.Width, plot.Height),
                Color.FromArgb(46, color), Color.FromArgb(0, color), 90f);
            g.FillPath(fill, area);
        }

        foreach (var (segment, points) in projected)
        {
            var color = ColorFor(segment);
            if (points.Length == 1)
            {
                using var dot = new SolidBrush(color);
                g.FillEllipse(dot, points[0].X - 2.6f * scale, points[0].Y - 2.6f * scale, 5.2f * scale, 5.2f * scale);
                continue;
            }
            using var pen = new Pen(color, Math.Max(1.6f, 1.9f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen, points);
            var last = points[^1];
            using var ring = new Pen(color, Math.Max(1.5f, 1.8f * scale));
            using var center = new SolidBrush(Color.FromArgb(248, 252, 255));
            g.FillEllipse(center, last.X - 3.1f * scale, last.Y - 3.1f * scale, 6.2f * scale, 6.2f * scale);
            g.DrawEllipse(ring, last.X - 3.1f * scale, last.Y - 3.1f * scale, 6.2f * scale, 6.2f * scale);
        }
        g.ResetClip();

        if (segments.Count == 0)
            TextRenderer.DrawText(g, "기록이 쌓이면 여기에 추세가 표시됩니다", legendFont,
                new Rectangle((int)plot.Left, (int)(plot.Top + plot.Height / 2 - 12), (int)plot.Width, 24),
                WidgetFormStyle.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    /// <summary>범례 칩을 그리고 다음에 그릴 위치(아래 끝)를 돌려준다.</summary>
    private int DrawLegend(Graphics g, IReadOnlyList<UsageHistorySegment> legend, Font font, float scale)
    {
        var x = 14f * scale;
        var y = 8f * scale;
        var height = 21f * scale;
        var right = 14f * scale;
        foreach (var segment in legend)
        {
            var label = SegmentName(segment);
            var textWidth = TextRenderer.MeasureText(g, label, font).Width;
            var logoSize = 13f * scale;
            var width = 8f * scale + logoSize + 5f * scale + textWidth + 9f * scale;
            if (x + width > Width - 12f * scale)
            {
                x = 14f * scale;
                y += height + 5f * scale;
            }
            var chip = new RectangleF(x, y, width, height);
            using (var path = GlassForm.RoundedRectangle(chip, height / 2f))
            {
                using var fill = new SolidBrush(Color.FromArgb(22, 89, 108, 134));
                g.FillPath(fill, path);
                using var rim = new Pen(Color.FromArgb(40, 89, 108, 134), Math.Max(1f, scale));
                g.DrawPath(rim, path);
            }
            var color = ColorFor(segment);
            using (var mark = new SolidBrush(color))
                g.FillEllipse(mark, x + 6f * scale, y + height / 2f - 2f * scale, 4f * scale, 4f * scale);
            ServiceLogos.Draw(g, segment.Service,
                new RectangleF(x + 13f * scale, y + (height - logoSize) / 2f, logoSize, logoSize), WidgetFormStyle.TextColor);
            TextRenderer.DrawText(g, label, font,
                new Point((int)(x + 18f * scale + logoSize), (int)(y + (height - font.Height) / 2f)),
                WidgetFormStyle.Muted, TextFormatFlags.NoPadding);
            x += width + 6f * scale;
            right = Math.Max(right, y + height);
        }
        return (int)right;
    }

    /// <summary>그래프 카드: 은은한 그림자와 유리 질감의 둥근 판.</summary>
    private static void DrawPlotSurface(Graphics g, RectangleF plot, float scale)
    {
        for (var layer = 2; layer >= 1; layer--)
        {
            var shadow = RectangleF.Inflate(plot, layer * scale, layer * scale);
            shadow.Offset(0, 2f * scale);
            using var path = GlassForm.RoundedRectangle(shadow, (12f + layer) * scale);
            using var brush = new SolidBrush(Color.FromArgb(7, 40, 60, 90));
            g.FillPath(brush, path);
        }
        using (var path = GlassForm.RoundedRectangle(plot, 12f * scale))
        {
            using var fill = new LinearGradientBrush(plot,
                Color.FromArgb(186, 255, 255, 255), Color.FromArgb(120, 238, 246, 255), 90f);
            g.FillPath(fill, path);
            using var rim = new Pen(Color.FromArgb(210, 255, 255, 255), Math.Max(1f, 1.1f * scale));
            g.DrawPath(rim, path);
            using var edge = new Pen(Color.FromArgb(32, 89, 108, 134), Math.Max(1f, scale));
            g.DrawPath(edge, path);
        }
    }

    private PointF Project(UsageHistoryPoint point, RectangleF plot, DateTimeOffset start)
    {
        var elapsed = DateTimeOffset.FromUnixTimeSeconds(point.TimestampUtc) - start;
        var x = plot.Left + (float)(elapsed.TotalMilliseconds / Math.Max(1d, range.TotalMilliseconds)) * plot.Width;
        var y = plot.Bottom - Math.Clamp(point.Remaining, 0, 100) / 100f * plot.Height;
        return new PointF(x, y);
    }

    /// <summary>점들을 부드러운 3차 베지어 곡선으로 잇는다.</summary>
    private static GraphicsPath SmoothLine(PointF[] points)
    {
        var path = new GraphicsPath();
        if (points.Length == 0) return path;
        if (points.Length == 1)
        {
            path.AddEllipse(points[0].X - 1, points[0].Y - 1, 2, 2);
            return path;
        }
        for (var index = 0; index < points.Length - 1; index++)
        {
            var previous = index == 0 ? points[0] : points[index - 1];
            var current = points[index];
            var next = points[index + 1];
            var after = index + 2 < points.Length ? points[index + 2] : next;
            var control1 = new PointF(current.X + (next.X - previous.X) / 6f, current.Y + (next.Y - previous.Y) / 6f);
            var control2 = new PointF(next.X - (after.X - current.X) / 6f, next.Y - (after.Y - current.Y) / 6f);
            path.AddBezier(current, control1, control2, next);
        }
        return path;
    }

    /// <summary>범례에는 서비스명 대신 창 구간만 적고, 서비스는 로고로 구분한다.</summary>
    private static string SegmentName(UsageHistorySegment segment) => segment.Service switch
    {
        "Codex" => segment.Key switch { "300" => "5시간", "10080" => "주간", _ => segment.Label },
        "Go" => segment.Key switch { "rolling" => "5시간", "weekly" => "주간", "monthly" => "월간", _ => segment.Label },
        _ => segment.Key switch { "rolling" => "5시간", "weekly" => "주간", _ => segment.Label }
    };

    private static Color ColorFor(UsageHistorySegment segment) => segment.Service switch
    {
        "Codex" => segment.Key == "300" ? WidgetFormStyle.BrandColor : Color.FromArgb(112, 146, 216),
        "Claude" => segment.Key == "rolling" ? Color.FromArgb(217, 119, 87)
            : segment.Key == "weekly" ? Color.FromArgb(232, 155, 125) : Color.FromArgb(176, 96, 74),
        "Go" => segment.Key switch
        {
            "rolling" => WidgetFormStyle.Accent,
            "weekly" => Color.FromArgb(65, 166, 137),
            "monthly" => Color.FromArgb(120, 158, 92),
            _ => WidgetFormStyle.Accent
        },
        "Gemini" => segment.Key switch
        {
            "rolling" => Color.FromArgb(124, 92, 240),
            "weekly" => Color.FromArgb(166, 142, 246),
            _ => Color.FromArgb(97, 74, 196)
        },
        _ => WidgetFormStyle.Muted
    };
}
