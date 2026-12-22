using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CodexUsageWidget;

/// <summary>launch로 실행 허용된 프로그램 ID와 exe 경로를 관리한다.</summary>
internal sealed class ProgramIdsForm : Form
{
    private readonly ProgramRegistry programs;
    private readonly ListBox list = new();
    private readonly TextBox idBox = new();
    private readonly TextBox pathBox = new();
    private readonly Label message = new();

    internal ProgramIdsForm(ProgramRegistry programs)
    {
        this.programs = programs;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Flow Deck 프로그램 관리";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 460);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        var note = new Label
        {
            Text = "등록된 ID만 launch 명령으로 실행됩니다. exe 파일 경로만 등록할 수 있으며 인자·URL·스크립트는 실행하지 않습니다.",
            Location = new Point(16, 12),
            Size = new Size(590, 34),
            ForeColor = WidgetFormStyle.Muted,
        };
        Controls.Add(note);

        list.Location = new Point(16, 50);
        list.Size = new Size(590, 220);
        list.IntegralHeight = false;
        list.SelectedIndexChanged += (_, _) => LoadSelected();
        Controls.Add(list);

        Controls.Add(new Label { Text = "프로그램 ID", Location = new Point(16, 284), AutoSize = true });
        idBox.Location = new Point(110, 280);
        idBox.Width = 160;
        idBox.MaxLength = 64;
        Controls.Add(idBox);
        Controls.Add(new Label { Text = "실행 파일", Location = new Point(16, 316), AutoSize = true });
        pathBox.Location = new Point(110, 312);
        pathBox.Width = 390;
        pathBox.ReadOnly = true;
        Controls.Add(pathBox);
        var browse = new Button { Text = "찾아보기…", Location = new Point(508, 310), Size = new Size(98, 28) };
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "실행 파일 (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) pathBox.Text = dialog.FileName;
        };
        Controls.Add(browse);

        var add = new Button { Text = "등록 / 수정", Location = new Point(16, 354), Size = new Size(110, 30) };
        add.Click += (_, _) => SaveEntry();
        var remove = new Button { Text = "삭제", Location = new Point(132, 354), Size = new Size(80, 30) };
        remove.Click += (_, _) => RemoveSelected();
        var close = new Button { Text = "닫기", Location = new Point(526, 406), Size = new Size(80, 30) };
        close.Click += (_, _) => Close();
        Controls.Add(add);
        Controls.Add(remove);
        Controls.Add(close);

        message.Location = new Point(16, 396);
        message.Size = new Size(500, 40);
        message.ForeColor = WidgetFormStyle.Muted;
        Controls.Add(message);

        RefreshList();
        Shown += (_, _) => { Activate(); BringToFront(); };
        ResumeLayout(true);
    }

    private void RefreshList()
    {
        var selected = list.SelectedIndex;
        list.Items.Clear();
        foreach (var entry in programs.Entries)
        {
            var path = string.IsNullOrWhiteSpace(entry.Path) || !File.Exists(entry.Path) ? "(경로 없음)" : entry.Path;
            list.Items.Add(entry.Id + "  —  " + path);
        }
        if (selected >= 0 && selected < list.Items.Count) list.SelectedIndex = selected;
    }

    private void LoadSelected()
    {
        var entries = programs.Entries;
        if (list.SelectedIndex < 0 || list.SelectedIndex >= entries.Count) return;
        var entry = entries[list.SelectedIndex];
        idBox.Text = entry.Id;
        pathBox.Text = entry.Path ?? "";
    }

    private void SaveEntry()
    {
        if (programs.TrySet(idBox.Text.Trim(), pathBox.Text, out var error))
        {
            message.ForeColor = WidgetFormStyle.Accent;
            message.Text = "저장했습니다.";
            RefreshList();
        }
        else
        {
            message.ForeColor = Color.FromArgb(196, 55, 68);
            message.Text = error;
        }
    }

    private void RemoveSelected()
    {
        var entries = programs.Entries;
        if (list.SelectedIndex < 0 || list.SelectedIndex >= entries.Count) return;
        var id = entries[list.SelectedIndex].Id;
        if (MessageBox.Show(this, $"'{id}' ID를 삭제할까요? 삭제하면 launch가 거부됩니다.", "Flow Deck 프로그램 ID",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        programs.Remove(id);
        idBox.Text = "";
        pathBox.Text = "";
        message.ForeColor = WidgetFormStyle.Accent;
        message.Text = "삭제했습니다.";
        RefreshList();
    }
}

/// <summary>
/// 6열 그리드 위에서 버튼을 직접 끌어 순서를 바꾸고, 오른쪽 가장자리를 끌어 너비를 조절하는 GUI 편집기.
/// </summary>
internal sealed class DeckLayoutCanvas : Control
{
    internal const int CellWidth = 74;
    internal const int CellHeight = 74;
    internal const int Gap = 8;
    internal const int CanvasPadding = 14;
    internal const int CanvasWidth = 6 * CellWidth + 5 * Gap + CanvasPadding * 2;

    private static readonly Color Ink = WidgetFormStyle.TextColor;
    private static readonly Color Muted = WidgetFormStyle.Muted;
    private static readonly Color Accent = Color.FromArgb(8, 124, 255);

    private List<DeckTile> tiles = new();
    private IReadOnlyList<Rectangle> rects = Array.Empty<Rectangle>();
    private int selectedIndex = -1;
    private int hoverIndex = -1;
    private int dragIndex = -1;
    private int dropIndex = -1;
    private int resizeIndex = -1;
    private bool moving;
    private Point downPoint;
    private Point dragPoint;
    private readonly Dictionary<string, Image?> imageCache = new(StringComparer.Ordinal);

    internal DeckLayoutCanvas()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        Width = CanvasWidth;
        Height = CanvasPadding * 2 + 3 * (CellHeight + Gap) - Gap;
        BackColor = Color.FromArgb(238, 245, 255);
        Font = new Font("Segoe UI", 9f);
    }

    internal IReadOnlyList<DeckTile> Tiles => tiles;
    internal int SelectedIndex => selectedIndex;

    internal event Action? SelectionChanged;
    internal event Action? TilesChanged;
    internal event Action? ContentSizeChanged;
    internal event Action<int>? EditRequested;
    internal event Action? AddRequested;
    internal event Action? DeleteRequested;

    internal void SetTiles(List<DeckTile> value, int select = -1)
    {
        tiles = value;
        selectedIndex = select >= 0 && select < tiles.Count ? select : (tiles.Count > 0 ? 0 : -1);
        dragIndex = -1;
        resizeIndex = -1;
        moving = false;
        Reflow();
        SelectionChanged?.Invoke();
    }

    internal void AddTile(DeckTile tile)
    {
        tiles.Add(tile);
        selectedIndex = tiles.Count - 1;
        CommitChange();
    }

    internal void ReplaceSelected(DeckTile tile)
    {
        if (selectedIndex < 0 || selectedIndex >= tiles.Count) return;
        tiles[selectedIndex] = tile;
        CommitChange();
    }

    internal void DeleteSelected()
    {
        if (selectedIndex < 0 || selectedIndex >= tiles.Count) return;
        tiles.RemoveAt(selectedIndex);
        selectedIndex = Math.Min(selectedIndex, tiles.Count - 1);
        CommitChange();
    }

    internal void DuplicateSelected()
    {
        if (selectedIndex < 0 || selectedIndex >= tiles.Count || tiles.Count >= DeckProtocol.MaxTiles) return;
        tiles.Insert(selectedIndex + 1, tiles[selectedIndex]);
        selectedIndex++;
        CommitChange();
    }

    internal void MoveSelected(int delta)
    {
        if (selectedIndex < 0 || selectedIndex >= tiles.Count) return;
        var target = selectedIndex + delta;
        if (target < 0 || target >= tiles.Count) return;
        (tiles[selectedIndex], tiles[target]) = (tiles[target], tiles[selectedIndex]);
        selectedIndex = target;
        CommitChange();
    }

    private void CommitChange()
    {
        Reflow();
        TilesChanged?.Invoke();
        SelectionChanged?.Invoke();
    }

    private void Reflow()
    {
        rects = DeckGridLayout.Arrange(tiles, CellWidth, CellHeight, Gap);
        var rows = 0;
        foreach (var rect in rects) rows = Math.Max(rows, rect.Bottom / (CellHeight + Gap) + 1);
        rows = Math.Max(3, rows);
        var height = CanvasPadding * 2 + rows * (CellHeight + Gap) - Gap;
        if (Height != height) Height = height;
        ContentSizeChanged?.Invoke();
        Invalidate();
    }

    private int HitTest(Point point)
    {
        for (var i = 0; i < rects.Count; i++)
            if (rects[i].Contains(point)) return i;
        return -1;
    }

    private bool IsResizeHandle(int index, Point point)
    {
        if (index < 0 || index >= rects.Count) return false;
        var rect = rects[index];
        return point.X >= rect.Right - 16 && point.Y >= rect.Top && point.Y <= rect.Bottom;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var hit = HitTest(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            Select(hit);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        if (hit >= 0 && IsResizeHandle(hit, e.Location))
        {
            Select(hit);
            resizeIndex = hit;
            Capture = true;
            return;
        }
        if (hit >= 0)
        {
            Select(hit);
            dragIndex = hit;
            downPoint = e.Location;
            dragPoint = e.Location;
            moving = false;
            dropIndex = hit;
            Capture = true;
        }
        else
        {
            Select(-1);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (resizeIndex >= 0 && resizeIndex < tiles.Count)
        {
            var rect = rects[resizeIndex];
            var tile = tiles[resizeIndex];
            var span = DeckGridLayout.SpanFromDrag(rect.Left, e.X, CellWidth, Gap, DeckGridLayout.MinimumSpan(tile));
            if (span != tile.Span)
            {
                tiles[resizeIndex] = tile with { Span = span };
                Reflow();
            }
            return;
        }
        if (dragIndex >= 0 && (e.Button & MouseButtons.Left) != 0)
        {
            if (!moving && Math.Abs(e.X - downPoint.X) + Math.Abs(e.Y - downPoint.Y) >= 5) moving = true;
            if (moving)
            {
                dragPoint = e.Location;
                dropIndex = DeckGridLayout.InsertIndex(tiles, rects, e.Location, dragIndex);
                Invalidate();
            }
            return;
        }
        var hovered = HitTest(e.Location);
        if (hovered != hoverIndex)
        {
            hoverIndex = hovered;
            Invalidate();
        }
        Cursor = hovered >= 0 && IsResizeHandle(hovered, e.Location) ? Cursors.SizeWE
            : hovered >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (resizeIndex >= 0)
        {
            resizeIndex = -1;
            Capture = false;
            TilesChanged?.Invoke();
            Invalidate();
            return;
        }
        if (dragIndex >= 0)
        {
            if (moving && dropIndex >= 0)
            {
                var dragged = tiles[dragIndex];
                tiles.RemoveAt(dragIndex);
                var target = Math.Clamp(dropIndex, 0, tiles.Count);
                tiles.Insert(target, dragged);
                selectedIndex = target;
            }
            dragIndex = -1;
            moving = false;
            dropIndex = -1;
            Capture = false;
            Reflow();
            TilesChanged?.Invoke();
            SelectionChanged?.Invoke();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        var hit = HitTest(e.Location);
        // 모달 편집 창을 열기 전에 드래그·캡처 상태를 정리해야 닫은 뒤 캔버스가 정상 동작한다.
        dragIndex = -1;
        resizeIndex = -1;
        moving = false;
        dropIndex = -1;
        Capture = false;
        if (hit >= 0)
        {
            Select(hit);
            Invalidate();
            EditRequested?.Invoke(hit);
        }
        else
        {
            Invalidate();
            AddRequested?.Invoke();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Delete)
        {
            DeleteRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter && selectedIndex >= 0)
        {
            EditRequested?.Invoke(selectedIndex);
            e.Handled = true;
        }
        else if (e.Control && e.KeyCode == Keys.D && selectedIndex >= 0)
        {
            DuplicateSelected();
            e.Handled = true;
        }
    }

    private void Select(int index)
    {
        if (selectedIndex == index) return;
        selectedIndex = index;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(BackColor);

        // 빈 그리드 슬롯 안내
        var slotBrush = new SolidBrush(Color.FromArgb(250, 252, 255));
        using var slotPen = new Pen(Color.FromArgb(222, 232, 247), 1f) { DashStyle = DashStyle.Dot };
        var rows = Math.Max(1, (Height - CanvasPadding * 2 + Gap) / (CellHeight + Gap));
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < 6; column++)
            {
                var slot = new Rectangle(CanvasPadding + column * (CellWidth + Gap), CanvasPadding + row * (CellHeight + Gap), CellWidth, CellHeight);
                using var path = Rounded(slot, 14);
                g.FillPath(slotBrush, path);
                g.DrawPath(slotPen, path);
            }
        }
        slotBrush.Dispose();

        for (var i = 0; i < tiles.Count; i++)
        {
            if (i >= rects.Count) break;
            DrawTile(g, i);
        }

        if (tiles.Count == 0)
        {
            using var emptyFont = new Font("Segoe UI", 10f);
            using var emptyBrush = new SolidBrush(Muted);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("빈 곳을 두 번 클릭하거나 '버튼 추가'로 시작하세요", emptyFont, emptyBrush,
                new RectangleF(CanvasPadding, CanvasPadding, CanvasWidth - CanvasPadding * 2, CellHeight), format);
        }

        // 드래그 중 놓일 자리 미리보기
        if (dragIndex >= 0 && moving && dropIndex >= 0)
        {
            var preview = new List<DeckTile>(tiles);
            if (dragIndex < preview.Count)
            {
                var dragged = preview[dragIndex];
                preview.RemoveAt(dragIndex);
                var target = Math.Clamp(dropIndex, 0, preview.Count);
                preview.Insert(target, dragged);
                var previewRects = DeckGridLayout.Arrange(preview, CellWidth, CellHeight, Gap);
                if (target < previewRects.Count)
                {
                    var targetRect = previewRects[target];
                    using var fill = new SolidBrush(Color.FromArgb(60, Accent));
                    using var pen = new Pen(Accent, 2f) { DashStyle = DashStyle.Dash };
                    using var path = Rounded(targetRect, 14);
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
            }
            if (dragIndex < tiles.Count)
            {
                var ghost = new Rectangle(dragPoint.X - 36, dragPoint.Y - 16, 72, 32);
                using var ghostPath = Rounded(ghost, 10);
                using var ghostBrush = new SolidBrush(Color.FromArgb(170, Color.White));
                using var ghostPen = new Pen(Accent, 1.5f);
                g.FillPath(ghostBrush, ghostPath);
                g.DrawPath(ghostPen, ghostPath);
                using var ghostFont = new Font("Segoe UI", 8f, FontStyle.Bold);
                using var ghostText = new SolidBrush(Ink);
                using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString(tiles[dragIndex].Name, ghostFont, ghostText, ghost, format);
            }
        }
    }

    private void DrawTile(Graphics g, int index)
    {
        var rect = rects[index];
        var tile = tiles[index];
        var selected = index == selectedIndex;
        var hovered = index == hoverIndex;
        using var path = Rounded(rect, 14);
        using var fill = new SolidBrush(selected ? Color.FromArgb(232, 242, 255) : Color.White);
        using var border = new Pen(selected ? Accent : hovered ? Color.FromArgb(150, 184, 235) : Color.FromArgb(211, 224, 242), selected ? 2.2f : 1f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);

        var iconArea = new RectangleF(rect.Left, rect.Top + 5, rect.Width, 30);
        if (!string.IsNullOrEmpty(tile.Image) && TryGetImage(tile.Image) is { } custom)
        {
            var target = Math.Min(30f, Math.Min(iconArea.Width - 6f, iconArea.Height));
            var x = rect.Left + (rect.Width - target) / 2f;
            var y = rect.Top + 5f + (30f - target) / 2f;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(custom, new RectangleF(x, y, target, target));
            g.PixelOffsetMode = PixelOffsetMode.Default;
        }
        else
        {
            DrawIcon(g, iconArea, tile.Icon);
        }

        using var ink = new SolidBrush(Ink);
        using var nameFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        using var nameFormat = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        g.DrawString(tile.Name, nameFont, ink, new RectangleF(rect.Left + 4, rect.Top + 31, rect.Width - 8, 19), nameFormat);

        using var captionFont = new Font("Segoe UI", 7f);
        using var mutedBrush = new SolidBrush(Muted);
        g.DrawString(Caption(tile), captionFont, mutedBrush, new RectangleF(rect.Left + 4, rect.Top + 50, rect.Width - 8, 16), nameFormat);

        if (selected)
        {
            using var handle = Rounded(new Rectangle(rect.Right - 12, rect.Top + rect.Height / 2 - 17, 6, 34), 3);
            using var handleBrush = new SolidBrush(Accent);
            g.FillPath(handleBrush, handle);
        }
    }

    private Image? TryGetImage(string imageBase64)
    {
        if (imageCache.TryGetValue(imageBase64, out var cached)) return cached;
        var image = FlowDeckIconImage.TryDecode(imageBase64);
        imageCache[imageBase64] = image;
        return image;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in imageCache.Values) image?.Dispose();
            imageCache.Clear();
        }
        base.Dispose(disposing);
    }

    private static GraphicsPath Rounded(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        if (rect.Width < d || rect.Height < d)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void DrawIcon(Graphics g, RectangleF area, string icon)
    {
        var cx = area.Left + area.Width / 2f;
        var cy = area.Top + area.Height / 2f;
        // Android Surface.kt의 Glyph()와 같은 커스텀 아이콘을 사용한다.
        switch (icon)
        {
            case "chrome": DrawChrome(g, cx, cy, 14.5f); return;
            case "code": DrawCode(g, cx, cy); return;
            case "term": DrawTerm(g, cx, cy); return;
        }
        if (!MaterialIcons.DrawGlyph(g, icon, cx, cy + 0.5f, 27f, MaterialIcons.Tint(icon)))
            MaterialIcons.DrawGlyph(g, "star", cx, cy + 0.5f, 27f, MaterialIcons.Tint("star"));
    }

    private static void DrawChrome(Graphics g, float cx, float cy, float radius)
    {
        var diameter = radius * 2f;
        var rect = new RectangleF(cx - radius, cy - radius, diameter, diameter);
        using (var red = new SolidBrush(Color.FromArgb(0xed, 0x41, 0x36)))
            g.FillPie(red, rect.X, rect.Y, rect.Width, rect.Height, 210f, 120.3f);
        using (var yellow = new SolidBrush(Color.FromArgb(0xff, 0xbc, 0x10)))
            g.FillPie(yellow, rect.X, rect.Y, rect.Width, rect.Height, 330f, 120.3f);
        using (var green = new SolidBrush(Color.FromArgb(0x16, 0xac, 0x64)))
            g.FillPie(green, rect.X, rect.Y, rect.Width, rect.Height, 90f, 120.3f);
        var whiteRadius = diameter * 0.235f;
        using (var white = new SolidBrush(Color.White))
            g.FillEllipse(white, cx - whiteRadius, cy - whiteRadius, whiteRadius * 2f, whiteRadius * 2f);
        var blueRadius = diameter * 0.193f;
        using (var blue = new SolidBrush(Color.FromArgb(0x08, 0x7c, 0xff)))
            g.FillEllipse(blue, cx - blueRadius, cy - blueRadius, blueRadius * 2f, blueRadius * 2f);
    }

    private static void DrawCode(Graphics g, float cx, float cy)
    {
        const float size = 28f;
        var left = cx - size / 2f;
        var top = cy - size / 2f;
        PointF P(float x, float y) => new(left + x * size, top + y * size);
        using var path = new GraphicsPath { FillMode = FillMode.Winding };
        path.AddPolygon(new[]
        {
            P(0f, .3f), P(.14f, .2f), P(.77f, .68f), P(.77f, .32f), P(.14f, .8f),
            P(0f, .7f), P(.75f, 0f), P(1f, .11f), P(1f, .89f), P(.75f, 1f),
        });
        using var gradient = new LinearGradientBrush(
            new PointF(left, top), new PointF(left + size, top + size),
            Color.FromArgb(0x00, 0xbc, 0xfd), Color.FromArgb(0x05, 0x68, 0xc5));
        g.FillPath(gradient, path);
    }

    private static void DrawTerm(Graphics g, float cx, float cy)
    {
        const float size = 28f;
        var rect = new Rectangle((int)Math.Round(cx - size / 2f), (int)Math.Round(cy - size / 2f), (int)size, (int)size);
        using var path = Rounded(rect, 5);
        using var fill = new SolidBrush(Color.FromArgb(0x18, 0x22, 0x35));
        g.FillPath(fill, path);
        using var font = new Font("Segoe UI", size * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var text = new SolidBrush(Color.White);
        using var center = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        g.DrawString(">_", font, text, new RectangleF(rect.X, rect.Y - 0.5f, rect.Width, rect.Height), center);
    }

    private static string Caption(DeckTile tile) => tile.Kind switch
    {
        "transport" => tile.Value switch
        {
            "prev" => "이전 곡",
            "toggle" => "재생/정지",
            "next" => "다음 곡",
            "mute" => "음소거",
            "up" => "볼륨 높이기",
            "down" => "볼륨 낮추기",
            _ => tile.Value,
        },
        "key" or "launch" => tile.Value,
        _ => tile.Kind switch
        {
            "mic" => "마이크",
            "focus" => "집중 모드",
            "media" => "재생 위젯",
            "volume" => "볼륨 위젯",
            _ => tile.Kind,
        },
    };
}

internal sealed class FlowDeckLayoutForm : Form
{
    private readonly FlowDeckService service;
    private readonly ComboBox profileBox = new();
    private readonly Label countLabel = new();
    private readonly DeckLayoutCanvas canvas = new();
    private readonly Panel scrollPanel = new();
    private readonly Label status = new();
    private readonly Button addButton = new();
    private readonly Button editButton = new();
    private readonly Button duplicateButton = new();
    private readonly Button deleteButton = new();
    private readonly Button upButton = new();
    private readonly Button downButton = new();
    private readonly Button resetButton = new();
    private readonly Button sendButton = new();
    private readonly Dictionary<int, List<DeckTile>> working = new();
    private readonly ContextMenuStrip menu = new();

    internal FlowDeckLayoutForm(FlowDeckService service)
    {
        this.service = service;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Flow Deck 버튼 편집";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 610);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        Controls.Add(new Label { Text = "프로필", Location = new Point(16, 16), AutoSize = true });
        profileBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var name in DeckProtocol.ProfileNames) profileBox.Items.Add(name);
        profileBox.Location = new Point(70, 12);
        profileBox.Width = 130;
        profileBox.SelectedIndexChanged += (_, _) => ShowProfile();
        Controls.Add(profileBox);
        countLabel.Location = new Point(214, 17);
        countLabel.AutoSize = true;
        countLabel.ForeColor = WidgetFormStyle.Muted;
        Controls.Add(countLabel);

        var hint = new Label
        {
            Location = new Point(16, 44),
            Size = new Size(790, 20),
            ForeColor = WidgetFormStyle.Muted,
            Text = "버튼을 마우스로 끌어 순서를 바꾸고, 오른쪽 가장자리를 끌어 너비를 조절하세요. 두 번 클릭하면 편집, 빈 곳을 두 번 클릭하면 추가합니다.",
        };
        Controls.Add(hint);

        scrollPanel.Location = new Point(16, 74);
        scrollPanel.Size = new Size(530, 464);
        scrollPanel.AutoScroll = true;
        scrollPanel.BackColor = canvas.BackColor;
        scrollPanel.Controls.Add(canvas);
        canvas.Location = new Point(0, 0);
        canvas.ContentSizeChanged += () => scrollPanel.AutoScrollMinSize = new Size(0, canvas.Height);
        canvas.SelectionChanged += UpdateButtons;
        canvas.TilesChanged += () => SetStatus("편집 중입니다. '태블릿으로 전송'을 눌러야 태블릿에 제안됩니다.", false);
        canvas.EditRequested += _ => EditTile();
        canvas.AddRequested += AddTile;
        canvas.DeleteRequested += RemoveTile;
        Controls.Add(scrollPanel);

        const int sideX = 560;
        const int sideWidth = 244;
        SetupButton(addButton, "＋ 버튼 추가", sideX, 74, sideWidth, 34, AddTile);
        SetupButton(editButton, "편집…", sideX, 116, sideWidth, 32, EditTile);
        SetupButton(duplicateButton, "복제", sideX, 156, sideWidth, 32, DuplicateTile);
        SetupButton(deleteButton, "삭제", sideX, 196, sideWidth, 32, RemoveTile);
        SetupButton(upButton, "앞으로 이동", sideX, 236, sideWidth, 32, () => MoveTile(-1));
        SetupButton(downButton, "뒤로 이동", sideX, 276, sideWidth, 32, () => MoveTile(1));
        SetupButton(resetButton, "초기화", sideX, 316, sideWidth, 32, ResetProfile);
        sendButton.Text = "태블릿으로 전송";
        sendButton.Location = new Point(sideX, 370);
        sendButton.Size = new Size(sideWidth, 40);
        sendButton.BackColor = WidgetFormStyle.BrandColor;
        sendButton.ForeColor = Color.White;
        sendButton.FlatStyle = FlatStyle.Flat;
        sendButton.FlatAppearance.BorderSize = 0;
        sendButton.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        sendButton.Click += (_, _) => SendOffer();
        Controls.Add(sendButton);

        var help = new Label
        {
            Location = new Point(sideX, 424),
            Size = new Size(sideWidth, 96),
            ForeColor = WidgetFormStyle.Muted,
            Text = "팁\r\n· 타일을 끌어다 놓으면 그 자리로 이동합니다.\r\n· 타일 오른쪽 파란 손잡이를 끌면 너비가 1~6칸으로 바뀝니다.\r\n· 두 번 클릭: 편집, 빈 곳 두 번 클릭: 추가\r\n· Delete: 삭제, Ctrl+D: 복제",
        };
        Controls.Add(help);

        status.Location = new Point(16, 548);
        status.Size = new Size(690, 44);
        status.ForeColor = WidgetFormStyle.Muted;
        Controls.Add(status);
        var close = new Button { Text = "닫기", Location = new Point(724, 566), Size = new Size(80, 30) };
        close.Click += (_, _) => Close();
        Controls.Add(close);

        var editItem = new ToolStripMenuItem("편집…", null, (_, _) => EditTile());
        var duplicateItem = new ToolStripMenuItem("복제", null, (_, _) => DuplicateTile());
        var deleteItem = new ToolStripMenuItem("삭제", null, (_, _) => RemoveTile());
        var upItem = new ToolStripMenuItem("앞으로 이동", null, (_, _) => MoveTile(-1));
        var downItem = new ToolStripMenuItem("뒤로 이동", null, (_, _) => MoveTile(1));
        menu.Items.Add(editItem);
        menu.Items.Add(duplicateItem);
        menu.Items.Add(deleteItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(upItem);
        menu.Items.Add(downItem);
        menu.Opening += (_, _) =>
        {
            var has = canvas.SelectedIndex >= 0;
            var tiles = Current;
            editItem.Enabled = duplicateItem.Enabled = deleteItem.Enabled = has;
            upItem.Enabled = has && canvas.SelectedIndex > 0;
            downItem.Enabled = has && canvas.SelectedIndex < tiles.Count - 1;
        };
        canvas.ContextMenuStrip = menu;

        profileBox.SelectedIndex = 0;
        ResumeLayout(true);
    }

    private List<DeckTile> Current => working[profileBox.SelectedIndex];

    internal bool AllActionButtonsAttached
        => new Control[] { addButton, editButton, duplicateButton, deleteButton, upButton, downButton, resetButton, sendButton }
            .All(Controls.Contains);

    private void SetupButton(Button button, string text, int x, int y, int width, int height, Action action)
    {
        button.Text = text;
        button.Location = new Point(x, y);
        button.Size = new Size(width, height);
        button.Click += (_, _) => action();
        Controls.Add(button);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        menu.Dispose();
        base.OnFormClosed(e);
    }

    private void ShowProfile()
    {
        if (profileBox.SelectedIndex < 0) return;
        var profile = profileBox.SelectedIndex;
        if (!working.TryGetValue(profile, out var tiles))
        {
            tiles = (service.Layouts.Load(profile) ?? LayoutStore.Defaults(profile)).ToList();
            working[profile] = tiles;
        }
        scrollPanel.AutoScrollPosition = new Point(0, 0);
        canvas.SetTiles(tiles, tiles.Count > 0 ? 0 : -1);
        scrollPanel.AutoScrollMinSize = new Size(0, canvas.Height);
        SetStatus("저장된 배치를 불러왔습니다. 드래그해서 편집한 뒤 '태블릿으로 전송'을 누르세요.", false);
    }

    private void UpdateButtons()
    {
        if (profileBox.SelectedIndex < 0) return;
        var tiles = Current;
        var index = canvas.SelectedIndex;
        var has = index >= 0 && index < tiles.Count;
        editButton.Enabled = duplicateButton.Enabled = deleteButton.Enabled = has;
        upButton.Enabled = has && index > 0;
        downButton.Enabled = has && index < tiles.Count - 1;
        countLabel.Text = $"{tiles.Count}개 / {DeckProtocol.MaxTiles}개";
    }

    private void AddTile()
    {
        var tiles = Current;
        if (tiles.Count >= DeckProtocol.MaxTiles)
        {
            SetStatus("버튼은 최대 60개까지 넣을 수 있습니다.", true);
            return;
        }
        using var editor = new TileEditorForm(null, service.Programs) { TopMost = TopMost };
        editor.StartPosition = FormStartPosition.CenterParent;
        if (editor.ShowDialog(this) != DialogResult.OK || editor.Result is null) return;
        canvas.AddTile(editor.Result);
        canvas.Focus();
    }

    private void EditTile()
    {
        var tiles = Current;
        var index = canvas.SelectedIndex;
        if (index < 0 || index >= tiles.Count) return;
        using var editor = new TileEditorForm(tiles[index], service.Programs) { TopMost = TopMost };
        editor.StartPosition = FormStartPosition.CenterParent;
        if (editor.ShowDialog(this) != DialogResult.OK || editor.Result is null) return;
        canvas.ReplaceSelected(editor.Result);
        canvas.Focus();
    }

    private void DuplicateTile()
    {
        if (Current.Count >= DeckProtocol.MaxTiles)
        {
            SetStatus("버튼은 최대 60개까지 넣을 수 있습니다.", true);
            return;
        }
        canvas.DuplicateSelected();
        canvas.Focus();
    }

    private void RemoveTile()
    {
        if (canvas.SelectedIndex < 0) return;
        canvas.DeleteSelected();
        canvas.Focus();
    }

    private void MoveTile(int delta)
    {
        canvas.MoveSelected(delta);
        canvas.Focus();
    }

    private void ResetProfile()
    {
        if (MessageBox.Show(this, "이 프로필의 편집 내용을 버리고 저장된 배치(없으면 기본 배치)를 불러올까요?", "Flow Deck 버튼 편집",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        working.Remove(profileBox.SelectedIndex);
        ShowProfile();
    }

    private void SendOffer()
    {
        var profile = profileBox.SelectedIndex;
        var tiles = Current.ToArray();
        if (!DeckProtocol.TryValidateOffer(profile, tiles, out var error))
        {
            SetStatus(error, true);
            return;
        }
        if (!service.SendOffer(profile, tiles, out error))
        {
            SetStatus(error, true);
            return;
        }
        SetStatus($"'{DeckProtocol.ProfileNames[profile]}' 프로필 {tiles.Length}개 버튼을 전송했습니다. 태블릿에서 승인하면 적용되고, 취소하면 기존 배치가 돌아옵니다.", false);
    }

    private void SetStatus(string text, bool error)
    {
        status.ForeColor = error ? Color.FromArgb(196, 55, 68) : WidgetFormStyle.Accent;
        if (!error && text.StartsWith("편집 중", StringComparison.Ordinal)) status.ForeColor = WidgetFormStyle.Muted;
        if (!error && text.StartsWith("저장된 배치", StringComparison.Ordinal)) status.ForeColor = WidgetFormStyle.Muted;
        status.Text = text;
    }
}

internal sealed class TileEditorForm : Form
{
    private readonly TextBox nameBox = new();
    private readonly ComboBox kindBox = new();
    private readonly ComboBox iconBox = new();
    private readonly TextBox valueBox = new();
    private readonly ComboBox commandBox = new();
    private readonly NumericUpDown spanBox = new();
    private readonly Label errorLabel = new();
    private readonly Label valueLabel = new();
    private readonly PictureBox imagePreview = new();
    private readonly Button clearImageButton = new();
    private readonly ProgramRegistry programs;
    private readonly ComboBox programBox = new();
    private readonly Button manageProgramsButton = new();
    private string selectedImage = "";
    private string launchValue = "";
    private bool loading = true;

    internal DeckTile? Result { get; private set; }

    internal IReadOnlyList<string> ProgramIds
        => programBox.Items.OfType<ProgramChoice>().Select(choice => choice.Id).ToArray();

    private sealed record ProgramChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal TileEditorForm(DeckTile? old, ProgramRegistry programs)
    {
        this.programs = programs;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = old is null ? "버튼 추가" : "버튼 편집";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 356);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        Controls.Add(LabelAt("이름 (1~16자)", 16, 20));
        nameBox.Location = new Point(150, 16);
        nameBox.Width = 330;
        nameBox.MaxLength = 16;
        Controls.Add(nameBox);

        Controls.Add(LabelAt("종류", 16, 54));
        kindBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var kind in DeckProtocol.Kinds) kindBox.Items.Add(KindLabel(kind));
        kindBox.Location = new Point(150, 50);
        kindBox.Width = 330;
        kindBox.SelectedIndexChanged += (_, _) => UpdateValueInputs();
        Controls.Add(kindBox);

        Controls.Add(LabelAt("기본 아이콘", 16, 88));
        iconBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var icon in DeckProtocol.Icons) iconBox.Items.Add(icon);
        iconBox.Location = new Point(150, 84);
        iconBox.Width = 150;
        iconBox.SelectedIndexChanged += (_, _) =>
        {
            if (loading) return;
            selectedImage = "";
            UpdateImagePreview();
        };
        Controls.Add(iconBox);
        var selectImage = new Button { Text = "이미지 선택…", Location = new Point(308, 83), Size = new Size(104, 28) };
        selectImage.Click += (_, _) => SelectImage();
        Controls.Add(selectImage);
        imagePreview.Location = new Point(424, 82);
        imagePreview.Size = new Size(48, 48);
        imagePreview.BackColor = Color.White;
        imagePreview.BorderStyle = BorderStyle.FixedSingle;
        imagePreview.SizeMode = PictureBoxSizeMode.Zoom;
        Controls.Add(imagePreview);
        clearImageButton.Text = "해제";
        clearImageButton.Location = new Point(480, 83);
        clearImageButton.Size = new Size(64, 28);
        clearImageButton.Click += (_, _) =>
        {
            selectedImage = "";
            UpdateImagePreview();
        };
        Controls.Add(clearImageButton);

        valueLabel.Text = "값";
        valueLabel.AutoSize = true;
        valueLabel.Location = new Point(16, 140);
        Controls.Add(valueLabel);
        valueBox.Location = new Point(150, 136);
        valueBox.Width = 330;
        valueBox.MaxLength = 64;
        Controls.Add(valueBox);
        commandBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var command in DeckProtocol.TransportCommands) commandBox.Items.Add(command);
        commandBox.Location = new Point(150, 136);
        commandBox.Width = 330;
        Controls.Add(commandBox);
        programBox.DropDownStyle = ComboBoxStyle.DropDownList;
        programBox.Location = new Point(150, 136);
        programBox.Width = 250;
        programBox.SelectedIndexChanged += (_, _) =>
        {
            if (!loading && programBox.SelectedItem is ProgramChoice choice) launchValue = choice.Id;
        };
        Controls.Add(programBox);
        manageProgramsButton.Text = "관리…";
        manageProgramsButton.Location = new Point(408, 135);
        manageProgramsButton.Size = new Size(72, 28);
        manageProgramsButton.Click += (_, _) => ManagePrograms();
        Controls.Add(manageProgramsButton);

        Controls.Add(LabelAt("너비 (1~6칸)", 16, 174));
        spanBox.Location = new Point(150, 170);
        spanBox.Width = 80;
        spanBox.Minimum = 1;
        spanBox.Maximum = 6;
        spanBox.Value = 1;
        Controls.Add(spanBox);

        var note = new Label
        {
            Location = new Point(16, 206),
            Size = new Size(526, 54),
            ForeColor = WidgetFormStyle.Muted,
            Text = "단축키 예: Ctrl+C, Win+Shift+S, F5 · 미디어·볼륨 위젯은 최소 2칸이며 값은 비워 둡니다.\r\n" +
                "launch 종류는 등록된 프로그램을 아래에서 고르고, '관리…'에서 실행 파일을 추가·수정·삭제할 수 있습니다.\r\n" +
                "이미지(PNG·JPG·BMP·GIF·SVG·WebP) 선택 시 48px 이하 PNG로 자동 변환되어 기본 아이콘 대신 표시됩니다. 기본 아이콘을 고르면 이미지가 해제됩니다.",
        };
        Controls.Add(note);

        errorLabel.Location = new Point(16, 262);
        errorLabel.Size = new Size(526, 32);
        errorLabel.ForeColor = Color.FromArgb(196, 55, 68);
        Controls.Add(errorLabel);

        var save = new Button { Text = "저장", Location = new Point(376, 310), Size = new Size(74, 30) };
        save.Click += (_, _) => SaveTile();
        var cancel = new Button { Text = "취소", Location = new Point(458, 310), Size = new Size(74, 30) };
        cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        Controls.Add(save);
        Controls.Add(cancel);

        if (old is not null)
        {
            nameBox.Text = old.Name;
            kindBox.SelectedIndex = Array.IndexOf(DeckProtocol.Kinds, old.Kind);
            iconBox.SelectedItem = old.Icon;
            valueBox.Text = old.Value;
            commandBox.SelectedItem = old.Value;
            if (old.Kind == "launch") launchValue = old.Value;
            spanBox.Value = Math.Clamp(old.Span, 1, 6);
            selectedImage = old.Image ?? "";
        }
        else
        {
            kindBox.SelectedIndex = 0;
            iconBox.SelectedItem = "star";
            commandBox.SelectedIndex = 0;
        }
        loading = false;
        UpdateValueInputs();
        UpdateImagePreview();
        Shown += (_, _) => { Activate(); BringToFront(); };
        FormClosed += (_, _) =>
        {
            imagePreview.Image?.Dispose();
            imagePreview.Image = null;
        };
        ResumeLayout(true);
    }

    private void SelectImage()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "아이콘 이미지 선택",
            Filter = "이미지 파일 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.svg;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.svg;*.webp|SVG 파일 (*.svg)|*.svg|WebP 파일 (*.webp)|*.webp",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!FlowDeckIconImage.TryFromFile(dialog.FileName, out var encoded, out var error))
        {
            errorLabel.Text = error;
            return;
        }
        selectedImage = encoded;
        errorLabel.Text = "";
        UpdateImagePreview();
    }

    private void UpdateImagePreview()
    {
        var previous = imagePreview.Image;
        imagePreview.Image = null;
        previous?.Dispose();
        if (selectedImage.Length > 0)
            imagePreview.Image = FlowDeckIconImage.TryDecode(selectedImage);
        clearImageButton.Enabled = selectedImage.Length > 0;
        imagePreview.Invalidate();
    }

    private static Label LabelAt(string text, int x, int y) => new()
    {
        Text = text,
        AutoSize = true,
        Location = new Point(x, y),
    };

    private static string KindLabel(string kind) => kind switch
    {
        "key" => "key (단축키)",
        "launch" => "launch (프로그램 ID)",
        "mic" => "mic (마이크 전환)",
        "focus" => "focus (집중 모드)",
        "media" => "media (재생 위젯)",
        "volume" => "volume (볼륨 위젯)",
        "transport" => "transport (미디어 명령)",
        _ => kind,
    };

    private string SelectedKind => DeckProtocol.Kinds[Math.Max(0, kindBox.SelectedIndex)];

    private void UpdateValueInputs()
    {
        var kind = SelectedKind;
        var transport = kind == "transport";
        var launch = kind == "launch";
        commandBox.Visible = transport;
        programBox.Visible = launch;
        manageProgramsButton.Visible = launch;
        valueBox.Visible = !transport && !launch;
        valueLabel.Text = kind switch
        {
            "key" => "단축키",
            "launch" => "프로그램",
            "mic" or "focus" => "값 (비움)",
            "media" or "volume" => "값 (비움)",
            _ => "값",
        };
        valueLabel.Visible = !transport;
        if (launch) ReloadPrograms();
        if (kind is "mic" or "focus" or "media" or "volume")
        {
            valueBox.Text = "";
            valueBox.ReadOnly = true;
        }
        else if (kind == "key") valueBox.ReadOnly = false;
        if (kind is "media" or "volume" && spanBox.Value < 2) spanBox.Value = 2;
    }

    private void ReloadPrograms()
    {
        var previous = loading;
        loading = true;
        programBox.Items.Clear();
        var entries = programs.Entries;
        foreach (var entry in entries)
        {
            var file = string.IsNullOrWhiteSpace(entry.Path) || !File.Exists(entry.Path)
                ? "(경로 없음)"
                : Path.GetFileName(entry.Path);
            programBox.Items.Add(new ProgramChoice(entry.Id, $"{entry.Id}  —  {file}"));
        }
        if (!string.IsNullOrEmpty(launchValue) && !entries.Any(entry => entry.Id == launchValue))
            programBox.Items.Add(new ProgramChoice(launchValue, $"{launchValue}  —  (미등록)"));
        var selected = -1;
        for (var i = 0; i < programBox.Items.Count; i++)
        {
            if (programBox.Items[i] is ProgramChoice choice && choice.Id == launchValue)
            {
                selected = i;
                break;
            }
        }
        if (selected < 0 && programBox.Items.Count > 0)
        {
            selected = 0;
            if (programBox.Items[0] is ProgramChoice first) launchValue = first.Id;
        }
        if (selected >= 0) programBox.SelectedIndex = selected;
        else
        {
            programBox.SelectedIndex = -1;
            launchValue = "";
        }
        loading = previous;
    }

    private void ManagePrograms()
    {
        using var form = new ProgramIdsForm(programs) { TopMost = TopMost };
        form.StartPosition = FormStartPosition.CenterParent;
        form.ShowDialog(this);
        ReloadPrograms();
    }

    private void SaveTile()
    {
        var kind = SelectedKind;
        string value;
        if (kind == "transport") value = commandBox.SelectedItem as string ?? "";
        else if (kind == "launch")
        {
            value = launchValue;
            if (string.IsNullOrWhiteSpace(value) || !programs.TryResolve(value, out _))
            {
                errorLabel.Text = string.IsNullOrWhiteSpace(value)
                    ? "실행할 프로그램이 없습니다. '관리…'에서 먼저 등록하세요."
                    : "등록된 실행 파일이 없습니다. '관리…'에서 경로를 확인하세요.";
                return;
            }
        }
        else if (kind is "mic" or "focus" or "media" or "volume") value = "";
        else value = valueBox.Text.Trim();
        var tile = new DeckTile(nameBox.Text.Trim(), iconBox.SelectedItem as string ?? "star", kind, value,
            (int)spanBox.Value, selectedImage);
        if (!DeckProtocol.TryValidateTile(tile, out var error))
        {
            errorLabel.Text = error;
            return;
        }
        Result = tile;
        DialogResult = DialogResult.OK;
    }
}
