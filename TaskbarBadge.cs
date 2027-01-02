using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Microsoft.Win32;

namespace CodexUsageWidget;

internal sealed class TaskbarBadge : IDisposable
{
    /// <summary>공간이 좁을 때 덜어내는 표시 단계. Full → Compact → Values → Micro 순서로 좁아진다.</summary>
    internal enum BadgeMode { Full, Compact, Values, Micro }

    /// <summary>작업표시줄 표의 한 칸. Label은 구간 이름, Remaining은 남은 비율, Reset은 초기화까지 남은 시간이다.</summary>
    internal sealed record Cell(string Label, int Remaining, string Reset)
    {
        /// <summary>배지에 그릴 때만 쓰는 짧은 이름. 툴팁과 접근성에는 Label을 그대로 쓴다.</summary>
        internal string ShortLabel => Label switch
        {
            "5시간" => "5H",
            "주간" => "W",
            "월간" => "M",
            "Opus" => "O-W",
            "Sonnet" => "S-W",
            "Fable" => "F-W",
            _ when Label.EndsWith("시간", StringComparison.Ordinal) => Label[..^2] + "H",
            _ when Label.EndsWith("분", StringComparison.Ordinal) => Label[..^1] + "m",
            _ => Label
        };

        /// <summary>
        /// 배지용 짧은 남은 시간. 60분이 넘으면 시간·분, 24시간이 넘으면 일·시간으로 나눈다.
        /// 예: (2시간 55분) → 2h55m, (5일 11시간) → 5d11h, (24시간) → 1d00h.
        /// </summary>
        internal string ShortReset
        {
            get
            {
                var matches = Regex.Matches(Reset, @"(\d+)\s*(일|시간|분)");
                if (matches.Count == 0)
                    return Reset.Trim('(', ')').Replace(" ", string.Empty);
                var totalMinutes = 0;
                foreach (Match match in matches)
                {
                    var value = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                    totalMinutes += match.Groups[2].Value switch
                    {
                        "일" => value * 24 * 60,
                        "시간" => value * 60,
                        _ => value
                    };
                }
                if (totalMinutes < 60) return $"{totalMinutes}m";
                if (totalMinutes < 24 * 60)
                    return $"{totalMinutes / 60}h{totalMinutes % 60:00}m";
                return $"{totalMinutes / (24 * 60)}d{totalMinutes % (24 * 60) / 60:00}h";
            }
        }
    }

    /// <summary>서비스 한 줄. Cells는 5시간·주간·월간 순서로 고정해 줄마다 열이 맞도록 한다.</summary>
    internal sealed record Row(string Service, IReadOnlyList<Cell?> Cells);

    private const float BadgeFontSize = 8.5f;
    private const int Columns = 3;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30000 };
    private readonly System.Windows.Forms.Timer rainbowTimer = new() { Interval = 90 };
    private readonly System.Windows.Forms.Timer rotationTimer = new() { Interval = 6000 };
    private readonly ToolTip toolTip = new()
    {
        InitialDelay = 350,
        ReshowDelay = 120,
        AutoPopDelay = 20000,
        ShowAlways = true,
        UseFading = true,
        UseAnimation = true
    };
    private int currentRow;
    private static readonly BlockingCollection<Action> StaWork = new();
    private static readonly CacheRequest LayoutCache = CreateLayoutCache();
    private bool? lightTheme;
    private DateTimeOffset themeCheckedAt;
    private readonly Action openWidget;
    private readonly ContextMenuStrip menu;
    private BadgeButton? button;
    private IReadOnlyList<Row> rows = Array.Empty<Row>();
    private string text = "Codex\n확인 중…";
    private BadgeMode mode = BadgeMode.Full;
    private bool empty;
    private bool refreshing;
    private bool pendingRefresh;
    private bool disposed;
    private bool stale;
    private int stateVersion;
    private string? monitor;
    private static readonly TimeSpan UiaRefreshInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SlowUiaBackoff = TimeSpan.FromMinutes(3);
    private IntPtr cachedUiaTaskbar;
    private string? cachedUiaMonitor;
    private int cachedUiaVersion = -1;
    private string cachedUiaSignature = "";
    private List<Rectangle> cachedUiaOccupied = new();
    private DateTimeOffset lastUiaRefresh = DateTimeOffset.MinValue;
    private TimeSpan lastUiaDuration;
    internal long? LastQueryMilliseconds { get; private set; }
    internal DateTimeOffset? LastQueryAt { get; private set; }

    internal TaskbarBadge(ContextMenuStrip menu, Action openWidget)
    {
        this.menu = menu;
        // 탐색기와 배율이 달라도 메뉴는 앱의 좌표계에서 생성한다.
        _ = menu.Handle;
        this.openWidget = openWidget;
        timer.Tick += (_, _) => _ = RefreshAsync();
        rotationTimer.Tick += (_, _) => Advance();
        rainbowTimer.Tick += (_, _) =>
        {
            if (button is { IsDisposed: false, Visible: true }) button.Invalidate();
        };
    }

    static TaskbarBadge()
    {
        // UIA는 STA에서 호출하고 한 스레드에서 COM 객체를 재사용해야 프록시가 쌓이지 않는다.
        var thread = new Thread(() =>
        {
            foreach (var action in StaWork.GetConsumingEnumerable()) action();
        })
        { IsBackground = true, Name = "UIA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static Task<T> OnSta<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        StaWork.Add(() =>
        {
            try { completion.SetResult(work()); }
            catch (Exception error) { completion.SetException(error); }
        });
        return completion.Task;
    }

    private static CacheRequest CreateLayoutCache()
    {
        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.None
        };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        return cache;
    }

    private bool IsLightTheme()
    {
        if (lightTheme is { } cached && DateTimeOffset.UtcNow - themeCheckedAt < TimeSpan.FromSeconds(30)) return cached;
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        lightTheme = key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
        themeCheckedAt = DateTimeOffset.UtcNow;
        return lightTheme.Value;
    }

    internal void Start()
    {
        timer.Start();
        rotationTimer.Start();
        _ = RefreshAsync();
    }

    internal void SetMonitor(string value)
    {
        if (monitor == value) return;
        stateVersion++;
        if (refreshing) pendingRefresh = true;
        monitor = value;
        if (timer.Enabled) _ = RefreshAsync();
    }

    internal void Update(IReadOnlyList<Row> value, bool? stale = null)
    {
        stateVersion++;
        if (refreshing) pendingRefresh = true;
        var desiredService = Current?.Service;
        rows = value;
        empty = value.Count == 0;
        currentRow = FindRow(desiredService);
        text = BuildText(value);
        if (stale is { } isStale) this.stale = isStale;
        if (empty) button?.Hide();
        else ApplyText();
        // 열 너비와 높이를 즉시 다시 맞춘다.
        _ = RefreshAsync();
    }

    private Row? Current => rows.Count == 0 ? null : rows[Math.Clamp(currentRow, 0, rows.Count - 1)];

    private int FindRow(string? service)
    {
        if (string.IsNullOrEmpty(service)) return 0;
        for (var index = 0; index < rows.Count; index++)
            if (rows[index].Service == service) return index;
        return Math.Clamp(currentRow, 0, Math.Max(0, rows.Count - 1));
    }

    private int ServiceCount => rows.Count(row => !string.IsNullOrEmpty(row.Service));

    /// <summary>다음 서비스로 넘어간다. 한 서비스가 두 줄로 나뉜 경우에는 머리 행만 센다.</summary>
    private void Advance()
    {
        if (disposed || refreshing || ServiceCount <= 1 || mode == BadgeMode.Micro) return;
        for (var step = 1; step <= rows.Count; step++)
        {
            var next = (currentRow + step) % rows.Count;
            if (string.IsNullOrEmpty(rows[next].Service)) continue;
            currentRow = next;
            // Explorer 소유 작업표시줄의 자식 창은 프레임마다 변경하지 않는다.
            // Micro는 모든 서비스를 동시에 그리므로 너비와 표시 내용이 고정된다.
            if (button is { IsDisposed: false, Visible: true, SlotWidth: > 0 } current
                && current.IsHandleCreated && Native.IsWindow(current.Taskbar))
            {
                try
                {
                    using var context = new DpiContext(current.Taskbar);
                    using var graphics = current.CreateGraphics();
                    var width = WidthForCurrent(graphics, current.Font, current.ValueFont, current.Dpi, current.SlotWidth);
                    if (current.Width != width)
                    {
                        current.Width = width;
                        current.UpdateRoundedRegion();
                    }
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
                {
                    // 탐색기 재시작 중이면 다음 배치 갱신에서 다시 연결한다.
                }
            }
            ApplyText();
            UpdateRainbow();
            return;
        }
    }

    internal void MarkStale()
    {
        stale = true;
        ApplyText();
    }

    private static string BuildText(IReadOnlyList<Row> value) => value.Count == 0
        ? "Codex\n확인 중…"
        : string.Join("\n", value.Select(row =>
        {
            var cells = string.Join(" · ", row.Cells.Where(cell => cell is not null)
                .Select(cell => $"{cell!.Label} {cell.Remaining}% {cell.Reset}"));
            return string.IsNullOrEmpty(row.Service) ? cells : row.Service + " " + cells;
        }));

    private static string RowText(Row row, bool stale)
    {
        var cells = string.Join(" · ", row.Cells.Where(cell => cell is not null)
            .Select(cell => $"{cell!.Label} {cell.Remaining}%{Decorate(stale)} {cell.Reset}"));
        return string.IsNullOrEmpty(row.Service) ? cells : row.Service + " " + cells;
    }

    private static string Decorate(bool stale) => stale ? " !" : string.Empty;

    private void ApplyText()
    {
        if (button is not { IsDisposed: false }) return;
        var displayText = mode == BadgeMode.Micro && Current is { } microRow
            ? MicroText(microRow, stale)
            : Current is { } row ? RowText(row, stale) : text;
        button.Text = displayText;
        button.Rows = rows;
        button.CurrentIndex = currentRow;
        button.Mode = mode;
        button.Stale = stale;
        var position = ServiceCount > 1 ? $" {ServicePosition()}/{ServiceCount}." : string.Empty;
        button.AccessibleName = (stale ? "갱신 실패 · 마지막 확인값. " : "")
            + $"Codex 잔여량 {displayText}.{position} 마우스를 올리면 전체 사용량, 클릭하면 위젯을 엽니다.";
        button.Invalidate();
        if (button.IsHandleCreated) toolTip.SetToolTip(button, ToolTipText());
    }

    private static string MicroText(Row row, bool stale)
    {
        var cell = row.Cells.Where(cell => cell is not null).OrderBy(cell => cell!.Remaining).FirstOrDefault();
        return cell is null ? row.Service : $"{Tag(row.Service)}{cell.Remaining}%{(stale ? " !" : "")}";
    }

    /// <summary>현재 배지에 보이는 서비스가 전체 몇 번째인지 센다.</summary>
    private int ServicePosition()
    {
        var position = 0;
        for (var index = 0; index <= currentRow && index < rows.Count; index++)
            if (!string.IsNullOrEmpty(rows[index].Service)) position++;
        return Math.Max(1, position);
    }

    /// <summary>마우스를 올렸을 때 모든 서비스·한도의 정확한 값을 보여준다.</summary>
    private string ToolTipText() => string.Join("\n", rows.Select(row =>
    {
        var cells = string.Join("\n", row.Cells.Where(cell => cell is not null)
            .Select(cell => $"    {cell!.Label}  {cell.Remaining}% 남음  {cell.Reset}"));
        return (string.IsNullOrEmpty(row.Service) ? "  " : row.Service + "\n") + cells;
    }));

    private async Task RefreshAsync()
    {
        if (disposed || refreshing) return;
        refreshing = true;
        pendingRefresh = false;
        var version = stateVersion;
        var target = monitor;
        try
        {
            if (empty)
            {
                if (button is not null) button.Visible = false;
                return;
            }
            var queryWatch = Stopwatch.StartNew();
            LayoutProbe probe;
            try
            {
                probe = await OnSta(() => ReadLayoutSmart(target));
            }
            finally
            {
                LastQueryMilliseconds = queryWatch.ElapsedMilliseconds;
                LastQueryAt = DateTimeOffset.UtcNow;
            }
            if (disposed || empty || version != stateVersion || target != monitor) return;
            if (probe.Transient)
            {
                // 시작 메뉴가 열리면 UIA에서 작업표시줄 구조가 잠시 사라진다.
                // 이때 배지를 숨기지 않고 마지막 배치를 그대로 둔다.
                return;
            }
            if (probe.Layout is not { } layout || !IsUsableLayout(layout))
            {
                if (button is not null) button.Visible = false;
                return;
            }
            // 위치·크기·측정은 모두 작업표시줄과 같은 DPI 맥락에서 해야 배율이 달라도 어긋나지 않는다.
            using var placementContext = new DpiContext(layout.Taskbar);
            if (button is null || button.IsDisposed || !button.IsHandleCreated || button.Taskbar != layout.Taskbar || button.Dpi != layout.Dpi)
            {
                button?.Dispose();
                button = new BadgeButton(layout.Taskbar, layout.Dpi) { ContextMenuStrip = menu };
                button.Click += (_, _) => openWidget();
                // 상세 툴팁을 읽는 동안에는 다음 서비스로 넘어가지 않는다.
                button.MouseEnter += (_, _) => rotationTimer.Stop();
                button.MouseLeave += (_, _) => rotationTimer.Start();
                _ = button.Handle;
                toolTip.SetToolTip(button, ToolTipText());
            }
            var margin = layout.Dpi * 4 / 96;
            var available = Math.Max(layout.Dpi * 18 / 96, layout.Bounds.Height - 2 * margin);
            using var graphics = button.CreateGraphics();
            // 맨 왼쪽 앱 아이콘 없이 서비스 로고가 여백 안에서 시작한다.
            var left = layout.Dpi * 8 / 96;
            var free = LargestGap(layout.Bounds, layout.Occupied, margin);
            Size size;
            if (rows.Count == 0)
            {
                mode = BadgeMode.Full;
                var width = Math.Max(TextRenderer.MeasureText(graphics, "5시간 100%\n주간 100%", button.Font).Width,
                    TextRenderer.MeasureText(graphics, text + (stale ? " !" : ""), button.Font).Width) + layout.Dpi * 16 / 96;
                if (width + margin > free) { button.Visible = false; return; }
                var height = Math.Min(available, Measure(graphics, text, button.Font).Height + 4);
                size = new Size(width, height);
            }
            else
            {
                // 창이 많아 빈 공간이 좁으면 초기화 시간 → 구간 이름 → 서비스 이름 순으로 덜어낸다.
                // 한 서비스가 두 줄로 나뉜 경우에는 값만 남기면 열 의미가 사라지므로 Values 단계를 건너뛴다.
                var split = rows.Any(row => string.IsNullOrEmpty(row.Service));
                TableLayout? chosen = null;
                foreach (var candidate in new[] { BadgeMode.Full, BadgeMode.Compact, BadgeMode.Values })
                {
                    if (candidate == BadgeMode.Values && split) continue;
                    var measured = MeasureTable(graphics, button.Font, rows, stale, left, layout.Dpi, candidate, button.ValueFont);
                    if (measured.Width + margin > free) continue;
                    mode = candidate;
                    chosen = measured;
                    break;
                }
                if (chosen is not null)
                {
                    size = new Size(chosen.Width, Math.Min(available, chosen.Height));
                }
                else
                {
                    // 그래도 자리가 없으면 서비스별 최저 잔여량만 남긴다.
                    var micro = MeasureMicro(graphics, button.Font, rows, layout.Dpi, stale, button.ValueFont);
                    if (micro.Lines.Count == 0 || micro.Width + margin > free) { button.Visible = false; return; }
                    mode = BadgeMode.Micro;
                    size = new Size(micro.Width, Math.Min(available, micro.Height));
                }
            }
            var location = FindSpace(layout.Bounds, layout.Occupied, size, margin);
            if (location is null) { button.Visible = false; return; }
            var slotWidth = size.Width;
            button.SlotWidth = slotWidth;
            if (mode != BadgeMode.Micro)
                size.Width = WidthForCurrent(graphics, button.Font, button.ValueFont, layout.Dpi, slotWidth);
            button.SetBounds(location.Value.X - layout.Bounds.X, location.Value.Y - layout.Bounds.Y, size.Width, size.Height);
            using var outline = GlassForm.RoundedRectangle(button.ClientRectangle, layout.Dpi * 8f / 96);
            var previous = button.Region;
            button.Region = new Region(outline);
            previous?.Dispose();
            // 글자색과 투명 키는 테마 밝기에만 맞춘다. 작업표시줄·배경화면 색은 읽지 않으므로
            // 배경화면이 바뀌어도 배지 배경은 항상 투명하고 키 색이 변하지 않는다.
            var light = IsLightTheme();
            button.SetBackgroundKey(light ? Color.FromArgb(243, 243, 243) : Color.FromArgb(32, 32, 32));
            button.ForeColor = light ? Color.FromArgb(38, 60, 90) : Color.FromArgb(234, 241, 250);
            button.WarningColor = light ? Color.FromArgb(173, 109, 20) : Color.FromArgb(230, 169, 74);
            button.DangerColor = light ? Color.FromArgb(199, 58, 69) : Color.FromArgb(240, 120, 130);
            ApplyText();
            button.Visible = true;
            Native.SetWindowPos(button.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
        }
        catch (Exception error) when (error is COMException or ElementNotAvailableException or InvalidOperationException or Win32Exception or ArgumentException)
        {
            // 탐색기 전환 중에는 다음 조회에서 다시 연결한다.
            if (!disposed && button is { IsDisposed: false }) button.Visible = false;
        }
        finally
        {
            refreshing = false;
            var refreshAgain = !disposed && (pendingRefresh || version != stateVersion || target != monitor);
            pendingRefresh = false;
            if (refreshAgain) _ = RefreshAsync();
            if (!disposed) UpdateRainbow();
        }
    }

    /// <summary>Go 행이 보이고 딥시크 피크 시간일 때만 무지개 애니메이션을 돌린다.</summary>
    private void UpdateRainbow()
    {
        var showsGo = mode == BadgeMode.Micro ? rows.Any(row => row.Service == "Go") : Current?.Service == "Go";
        var active = button is { IsDisposed: false, Visible: true } && showsGo && DeepSeekPeak.IsPeak(DateTimeOffset.Now);
        if (active == rainbowTimer.Enabled) return;
        if (active) rainbowTimer.Start();
        else rainbowTimer.Stop();
        // 피크가 시작·종료될 때 즉시 다시 그려 마지막 색이 남지 않게 한다.
        if (button is { IsDisposed: false }) button.Invalidate();
    }

    internal sealed record Layout(IntPtr Taskbar, Rectangle Bounds, int Dpi, Rectangle[] Occupied);

    internal static bool IsUsableLayout(Layout? layout)
        => layout is { Dpi: > 0 } && layout.Taskbar != IntPtr.Zero && Native.IsWindow(layout.Taskbar);

    /// <summary>
    /// 레이아웃 조회 결과. Transient는 작업표시줄은 정상인데 시작 메뉴 등으로
    /// UIA 트리가 잠시 비어 있는 경우로, 마지막 배치를 그대로 유지해야 한다.
    /// </summary>
    internal sealed record LayoutProbe(Layout? Layout, bool Transient);

    private sealed record TableLayout(int Width, int Height, int LineHeight, int ServiceWidth, int Gap, int HalfGap,
        int[] LabelWidths, int[] ValueWidths, int[] TimeWidths, int[] BlockWidths, bool ShowLabels, bool ShowTimes,
        int PillHeight, int PillPad);

    /// <summary>
    /// 서비스 이름, 구간 이름, 남은 비율, 초기화까지 남은 시간을 열로 맞춰 그리기 위한 크기를 계산한다.
    /// 열마다 가장 넓은 칸을 기준으로 하므로 줄이 달라도 같은 열 위치를 쓰고, 구간별로 남는 여백은 생기지 않는다.
    /// </summary>
    private static TableLayout MeasureTable(Graphics graphics, Font font, IReadOnlyList<Row> rows, bool stale, int left, int dpi,
        BadgeMode mode, Font? valueFont = null)
    {
        var scale = dpi / 96f;
        var boldFont = valueFont ?? font;
        var gap = Math.Max(4, (int)Math.Round(10 * scale));
        var halfGap = Math.Max(3, (int)Math.Round(5 * scale));
        var showLabels = mode != BadgeMode.Values;
        var showTimes = mode == BadgeMode.Full;
        var serviceWidth = 0;
        var columns = 0;
        var logoWidth = Math.Max(1, (int)Math.Round(16 * scale));
        foreach (var row in rows)
        {
            serviceWidth = Math.Max(serviceWidth, logoWidth);
            for (var index = 0; index < row.Cells.Count && index < Columns; index++)
                if (row.Cells[index] is not null) columns = Math.Max(columns, index + 1);
        }
        var labelWidths = new int[columns];
        var valueWidths = new int[columns];
        var timeWidths = new int[columns];
        var blockWidths = new int[columns];
        var usedColumns = new bool[columns];
        foreach (var row in rows)
        {
            for (var index = 0; index < row.Cells.Count && index < columns; index++)
            {
                var cell = row.Cells[index];
                if (cell is null) continue;
                usedColumns[index] = true;
                if (showLabels) labelWidths[index] = Math.Max(labelWidths[index], Measure(graphics, cell.ShortLabel, font).Width);
                valueWidths[index] = Math.Max(valueWidths[index], Measure(graphics, ValueText(cell.Remaining, stale), boldFont).Width);
                if (showTimes) timeWidths[index] = Math.Max(timeWidths[index], Measure(graphics, cell.ShortReset, font).Width);
            }
        }
        var blocks = 0;
        var hasBlock = false;
        var pillPad = Math.Max(2, (int)Math.Round(3 * scale));
        for (var index = 0; index < columns; index++)
        {
            // 값이 없는 열은 폭과 간격을 모두 0으로 두어 앞선 빈 구간이 로고와 내용을 떼어 놓지 않게 한다.
            if (!usedColumns[index]) continue;
            blockWidths[index] = (showLabels ? labelWidths[index] + halfGap : 0) + valueWidths[index]
                + (showTimes ? halfGap + timeWidths[index] : 0) + pillPad * 2;
            blocks += (hasBlock ? gap : 0) + blockWidths[index];
            hasBlock = true;
        }
        var width = left + serviceWidth + gap + blocks + (int)Math.Round(8 * scale);
        var lineHeight = Math.Max(1, Measure(graphics, "Ag", font).Height);
        var pillHeight = Math.Max(lineHeight + (int)Math.Round(8 * scale), (int)Math.Round(22 * scale));
        var height = pillHeight + (int)Math.Round(4 * scale);
        return new(width, height, lineHeight, serviceWidth, gap, halfGap, labelWidths, valueWidths, timeWidths, blockWidths, showLabels, showTimes,
            pillHeight, pillPad);
    }

    /// <summary>현재 서비스의 한도 수에 맞춘 배지 너비. 예약된 최대 너비는 넘지 않는다.</summary>
    private int WidthForCurrent(Graphics graphics, Font font, Font valueFont, int dpi, int maxWidth)
    {
        if (rows.Count == 0) return maxWidth;
        var row = rows[Math.Clamp(currentRow, 0, rows.Count - 1)];
        var left = dpi * 8 / 96;
        var table = MeasureTable(graphics, font, new[] { row }, stale, left, dpi, mode, valueFont);
        return Math.Min(maxWidth, Math.Max(dpi * 64 / 96, table.Width));
    }

    private sealed record MicroLine(string Tag, int Remaining, bool Stale)
    {
        internal string Text => $"{Tag}{Remaining}%{(Stale ? " !" : "")}";
    }

    private sealed record MicroLayout(int Width, int Height, int LineHeight, int TextWidth, int LeftPad, List<MicroLine> Lines,
        int[] TagWidths);

    /// <summary>
    /// 아주 좁은 빈 공간에서는 서비스별로 가장 적게 남은 구간 하나만 "C 46 / G 27"처럼 표시한다.
    /// 한 서비스가 두 줄로 나뉜 경우(이름 없는 줄)는 앞 줄에 합쳐 최저값을 쓴다.
    /// </summary>
    private static MicroLayout MeasureMicro(Graphics graphics, Font font, IReadOnlyList<Row> rows, int dpi, bool stale,
        Font? valueFont = null)
    {
        var scale = dpi / 96f;
        var boldFont = valueFont ?? font;
        var lines = MicroLines(rows, stale);
        var tagWidths = lines.Select(line => string.IsNullOrEmpty(line.Tag) ? 0 : Measure(graphics, line.Tag, font).Width).ToArray();
        var lineWidths = lines.Select((line, index) => tagWidths[index]
            + Measure(graphics, ValueText(line.Remaining, line.Stale), boldFont).Width).ToArray();
        var textWidth = lineWidths.Length == 0 ? 0 : lineWidths.Max();
        var leftPad = Math.Max(2, (int)Math.Round(4 * scale));
        var lineHeight = Math.Max(1, Measure(graphics, "Ag", font).Height);
        var height = lines.Count * lineHeight + (int)Math.Round(4 * scale);
        return new(textWidth + leftPad * 2, height, lineHeight, textWidth, leftPad, lines, tagWidths);
    }

    private static List<MicroLine> MicroLines(IReadOnlyList<Row> rows, bool stale)
    {
        var lines = new List<MicroLine>();
        foreach (var row in rows)
        {
            var cell = row.Cells.Where(cell => cell is not null).OrderBy(cell => cell!.Remaining).FirstOrDefault();
            if (cell is null) continue;
            if (string.IsNullOrEmpty(row.Service) && lines.Count > 0)
            {
                if (cell.Remaining < lines[^1].Remaining) lines[^1] = new MicroLine(lines[^1].Tag, cell.Remaining, stale);
                continue;
            }
            lines.Add(new MicroLine(Tag(row.Service), cell.Remaining, stale));
        }
        return lines;
    }

    private static string Tag(string service) => service switch
    {
        "Codex" => "C",
        "Go" => "G",
        "Gemini" => "Ge",
        _ => service.Length > 0 ? service[..1] : string.Empty
    };

    /// <summary>작업표시줄에서 아이콘 사이로 비어 있는 가장 넓은 폭.</summary>
    private static int LargestGap(Rectangle taskbar, IReadOnlyList<Rectangle> occupied, int margin)
    {
        var cursor = taskbar.Left + margin;
        var best = 0;
        foreach (var item in occupied.Where(rect => rect.IntersectsWith(taskbar)).OrderBy(rect => rect.Left)
            .Append(new Rectangle(taskbar.Right, taskbar.Top, 0, taskbar.Height)))
        {
            best = Math.Max(best, item.Left - cursor);
            cursor = Math.Max(cursor, item.Right + margin);
        }
        return best;
    }

    private static Size Measure(Graphics graphics, string value, Font font)
        => TextRenderer.MeasureText(graphics, value, font, new Size(10000, 10000), TextFormatFlags.NoPadding);

    private static string ValueText(int remaining, bool stale) => $"{remaining}%{(stale ? " !" : "")}";

    /// <summary>
    /// 평소에는 Win32 자식 창 열거로 레이아웃을 갱신하고, Explorer UIA 열거는
    /// 60초마다 또는 배지 데이터·작업표시줄 창 구성이 바뀔 때만 수행한다.
    /// </summary>
    private LayoutProbe ReadLayoutSmart(string? monitorName)
    {
        var screen = Screen.AllScreens.FirstOrDefault(item => item.DeviceName == monitorName) ?? Screen.PrimaryScreen!;
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || Screen.FromHandle(taskbar).DeviceName != screen.DeviceName)
        {
            taskbar = IntPtr.Zero;
            while ((taskbar = Native.FindWindowEx(IntPtr.Zero, taskbar, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                if (Screen.FromHandle(taskbar).DeviceName == screen.DeviceName) break;
        }
        if (taskbar == IntPtr.Zero || !Native.IsWindow(taskbar) || !Native.IsWindowVisible(taskbar))
            return new(null, false);
        try
        {
            using var context = new DpiContext(taskbar);
            if (!Native.GetWindowRect(taskbar, out var bounds) || bounds.Width <= bounds.Height || bounds.Height < 20)
                return new(null, false);
            var area = bounds.Rectangle;
            var dpi = (int)Native.GetDpiForWindow(taskbar);
            var win32 = ReadWin32Occupied(taskbar, area, out var signature);
            var sameTaskbar = taskbar == cachedUiaTaskbar && monitorName == cachedUiaMonitor;
            var interval = lastUiaDuration.TotalMilliseconds > 2000 ? SlowUiaBackoff : UiaRefreshInterval;
            var now = DateTimeOffset.UtcNow;
            var refreshUia = !sameTaskbar || stateVersion != cachedUiaVersion
                || signature != cachedUiaSignature || now - lastUiaRefresh >= interval;
            if (refreshUia)
            {
                var watch = Stopwatch.StartNew();
                var uia = ReadUiaOccupied(taskbar, area);
                watch.Stop();
                lastUiaDuration = watch.Elapsed;
                if (uia is not null)
                {
                    cachedUiaOccupied = uia;
                    cachedUiaTaskbar = taskbar;
                    cachedUiaMonitor = monitorName;
                    cachedUiaVersion = stateVersion;
                    cachedUiaSignature = signature;
                    lastUiaRefresh = DateTimeOffset.UtcNow;
                }
                else if (!sameTaskbar || cachedUiaOccupied.Count == 0)
                {
                    return new(null, true);
                }
            }
            var occupied = new List<Rectangle>(win32.Count + cachedUiaOccupied.Count);
            occupied.AddRange(win32);
            occupied.AddRange(cachedUiaOccupied);
            var layout = new Layout(taskbar, area, dpi, occupied.ToArray());
            return IsUsableLayout(layout) ? new(layout, false) : new(null, false);
        }
        catch (Exception error) when (error is COMException or ElementNotAvailableException or InvalidOperationException or Win32Exception or ArgumentException)
        {
            return new(null, true);
        }
    }

    private static List<Rectangle>? ReadUiaOccupied(IntPtr taskbar, Rectangle bounds)
    {
        try
        {
            var root = AutomationElement.FromHandle(taskbar);
            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image)));
            var occupied = new List<Rectangle>();
            using (LayoutCache.Activate())
            {
                var elements = root.FindAll(TreeScope.Descendants, condition);
                foreach (AutomationElement element in elements)
                {
                    if (element.Cached.ProcessId == Environment.ProcessId) continue;
                    var rect = element.Cached.BoundingRectangle;
                    if (rect.IsEmpty) continue;
                    var item = Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top),
                        (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
                    if (item.Width > bounds.Width * 3 / 4) continue;
                    if (item.IntersectsWith(bounds)) occupied.Add(item);
                }
            }
            if (occupied.Count == 0) return null;
            var tray = Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var trayBounds)) occupied.Add(trayBounds.Rectangle);
            return occupied;
        }
        catch (Exception error) when (error is COMException or ElementNotAvailableException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static List<Rectangle> ReadWin32Occupied(IntPtr taskbar, Rectangle bounds, out string signature)
    {
        var items = new List<Rectangle>();
        var ownProcess = (uint)Environment.ProcessId;
        Native.EnumChildWindows(taskbar, (window, _) =>
        {
            if (!Native.IsWindowVisible(window)) return true;
            Native.GetWindowThreadProcessId(window, out var processId);
            if (processId == ownProcess) return true;
            if (!Native.GetWindowRect(window, out var rect)) return true;
            var item = rect.Rectangle;
            if (item.Width <= 0 || item.Height <= 0) return true;
            if (item.Width > bounds.Width * 3 / 4) return true;
            if (!item.IntersectsWith(bounds)) return true;
            items.Add(item);
            return true;
        }, IntPtr.Zero);
        signature = string.Join(";", items.Select(item => $"{item.Left},{item.Top},{item.Right},{item.Bottom}")
            .OrderBy(value => value, StringComparer.Ordinal));
        return items.Distinct().ToList();
    }

    internal static LayoutProbe ReadLayout(string? monitor)
    {
        var screen = Screen.AllScreens.FirstOrDefault(item => item.DeviceName == monitor) ?? Screen.PrimaryScreen!;
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || Screen.FromHandle(taskbar).DeviceName != screen.DeviceName)
        {
            taskbar = IntPtr.Zero;
            while ((taskbar = Native.FindWindowEx(IntPtr.Zero, taskbar, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
                if (Screen.FromHandle(taskbar).DeviceName == screen.DeviceName) break;
        }
        if (taskbar == IntPtr.Zero || !Native.IsWindow(taskbar) || !Native.IsWindowVisible(taskbar)) return new(null, false);
        try
        {
            using var context = new DpiContext(taskbar);
            if (!Native.GetWindowRect(taskbar, out var bounds) || bounds.Width <= bounds.Height || bounds.Height < 20) return new(null, false);
            var root = AutomationElement.FromHandle(taskbar);
            // 버튼·탭 항목뿐 아니라 검색 상자처럼 편집·그룹·이미지로 노출되는 요소도 자리를 차지한 것으로 본다.
            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image)));
            var occupied = new List<Rectangle>();
            // 요소마다 COM 속성을 읽지 않고 필요한 값만 한 번에 캐시한다.
            using (LayoutCache.Activate())
            {
                var elements = root.FindAll(TreeScope.Descendants, condition);
                foreach (AutomationElement element in elements)
                {
                    if (element.Cached.ProcessId == Environment.ProcessId) continue;
                    var rect = element.Cached.BoundingRectangle;
                    if (rect.IsEmpty) continue;
                    var item = Rectangle.FromLTRB((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top), (int)Math.Ceiling(rect.Right), (int)Math.Ceiling(rect.Bottom));
                    // 작업표시줄 전체를 감싸는 컨테이너는 빈 공간을 모두 덮으므로 제외한다.
                    if (item.Width > bounds.Width * 3 / 4) continue;
                    if (item.IntersectsWith(bounds.Rectangle)) occupied.Add(item);
                }
            }
            // 시작 메뉴가 열리면 UIA에서 작업표시줄 자식이 잠시 0개로 보인다. 숨기지 말고 마지막 배치를 유지한다.
            if (occupied.Count == 0) return new(null, true);
            foreach (var item in ReadWin32Occupied(taskbar, bounds.Rectangle, out _)) occupied.Add(item);
            var tray = Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var trayBounds)) occupied.Add(trayBounds.Rectangle);
            var layout = new Layout(taskbar, bounds.Rectangle, (int)Native.GetDpiForWindow(taskbar), occupied.Distinct().ToArray());
            return IsUsableLayout(layout) ? new(layout, false) : new(null, false);
        }
        catch (Exception error) when (error is COMException or ElementNotAvailableException or InvalidOperationException or Win32Exception)
        {
            // 탐색기 전환 중에는 다음 조회에서 다시 연결한다.
            return new(null, true);
        }
    }

    internal static Point? FindSpace(Rectangle taskbar, IReadOnlyList<Rectangle> occupied, Size size, int margin)
    {
        if (size.Height <= 0 || size.Height + 2 * margin > taskbar.Height || size.Width + 2 * margin > taskbar.Width) return null;
        var cursor = taskbar.Left + margin;
        foreach (var item in occupied.Where(rect => rect.IntersectsWith(taskbar)).OrderBy(rect => rect.Left)
            .Append(new Rectangle(taskbar.Right, taskbar.Top, 0, taskbar.Height)))
        {
            if (item.Left - cursor >= size.Width + margin)
                return new Point(cursor, taskbar.Top + (taskbar.Height - size.Height) / 2);
            cursor = Math.Max(cursor, item.Right + margin);
        }
        return null;
    }

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
        timer.Dispose();
        rotationTimer.Stop();
        rotationTimer.Dispose();
        rainbowTimer.Stop();
        rainbowTimer.Dispose();
        toolTip.Dispose();
        button?.Dispose();
    }

    private sealed class BadgeButton : Button
    {
        internal IntPtr Taskbar { get; }
        internal int Dpi { get; }
        internal IReadOnlyList<Row> Rows { get; set; } = Array.Empty<Row>();
        internal int CurrentIndex { get; set; }
        internal int SlotWidth { get; set; }
        internal BadgeMode Mode { get; set; } = BadgeMode.Full;
        internal bool Stale { get; set; }
        internal Color WarningColor { get; set; } = Color.FromArgb(173, 109, 20);
        internal Color DangerColor { get; set; } = Color.FromArgb(199, 58, 69);
        internal Color BackgroundKey => backgroundKey;
        private Color backgroundKey = Color.Black;
        private readonly Font textFont;
        private readonly Font valueFont;
        internal Font ValueFont => valueFont;

        internal BadgeButton(IntPtr taskbar, int dpi)
        {
            Taskbar = taskbar;
            Dpi = dpi;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            textFont = new Font("Segoe UI", BadgeFontSize);
            valueFont = new Font("Segoe UI", BadgeFontSize, FontStyle.Bold);
            Font = textFont;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            TabStop = false;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.Parent = Taskbar;
                parameters.Style = (parameters.Style | 0x40000000) & ~unchecked((int)0x80000000);
                parameters.ExStyle |= 0x08080080;
                return parameters;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyLayeredAttributes();
        }

        private void ApplyLayeredAttributes()
        {
            if (!IsHandleCreated) return;
            var key = (uint)(backgroundKey.ToArgb() & 0xFFFFFF);
            if (!Native.SetLayeredWindowAttributes(Handle, key, 255, 3))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal void SetBackgroundKey(Color color)
        {
            if (backgroundKey.ToArgb() == color.ToArgb()) return;
            backgroundKey = color;
            ApplyLayeredAttributes();
            if (IsHandleCreated) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(backgroundKey);
            DrawContent(e.Graphics);
        }

        private void DrawContent(Graphics graphics)
        {
            var left = Dpi * 8 / 96;
            if (Rows.Count == 0)
            {
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(left, 0, Width - left - Dpi * 8 / 96, Height),
                    ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                return;
            }
            if (Mode == BadgeMode.Micro)
            {
                var micro = MeasureMicro(graphics, Font, Rows, Dpi, Stale, ValueFont);
                var microTop = (Height - micro.Lines.Count * micro.LineHeight) / 2;
                var microFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                for (var index = 0; index < micro.Lines.Count; index++)
                    DrawMicroLine(graphics, micro.Lines[index], micro.TagWidths[index], micro.LeftPad,
                        microTop + index * micro.LineHeight, micro.TextWidth, micro.LineHeight, microFlags);
                return;
            }

            var currentIndex = Math.Clamp(CurrentIndex, 0, Rows.Count - 1);
            var row = Rows[currentIndex];
            var table = MeasureTable(graphics, Font, new[] { row }, Stale, left, Dpi, Mode, ValueFont);
            var pillTop = (Height - table.PillHeight) / 2;
            var pillFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            // 서비스 이름 글자 대신 로고로 구분한다.
            var logoSize = Dpi * 16f / 96f;
            var logoY = pillTop + (table.PillHeight - logoSize) / 2f;
            var now = DateTimeOffset.Now;
            var logoColor = row.Service == "Go" && DeepSeekPeak.IsPeak(now)
                ? DeepSeekPeak.Rainbow(now, 0, RainbowLightness)
                : ForeColor;
            ServiceLogos.Draw(graphics, row.Service, new RectangleF(left, logoY, logoSize, logoSize), logoColor);
            var x = left + table.ServiceWidth + table.Gap;
            for (var block = 0; block < row.Cells.Count && block < table.BlockWidths.Length; block++)
            {
                if (table.BlockWidths[block] == 0) continue;
                var cell = row.Cells[block];
                if (cell is not null)
                {
                    var pill = new RectangleF(x, pillTop, table.BlockWidths[block], table.PillHeight);
                    DrawPillGauge(graphics, pill, cell.Remaining);
                    var textHeight = Math.Max(1, table.PillHeight - Math.Max(6, Dpi * 8 / 96));
                    var textTop = (int)pill.Y + 1;
                    var textX = (int)pill.X + 1;
                    if (table.ShowLabels)
                    {
                        DrawPillText(graphics, cell.ShortLabel, Font,
                            new Rectangle(textX, textTop, Math.Max(1, table.LabelWidths[block]), textHeight), pillFlags);
                        textX += table.LabelWidths[block] + table.HalfGap;
                    }
                    DrawPillText(graphics, ValueText(cell.Remaining, Stale), ValueFont,
                        new Rectangle(textX, textTop, Math.Max(1, table.ValueWidths[block]), textHeight), pillFlags);
                    textX += table.ValueWidths[block];
                    if (table.ShowTimes)
                    {
                        textX += table.HalfGap;
                        DrawPillText(graphics, cell.ShortReset, Font,
                            new Rectangle(textX, textTop, Math.Max(1, table.TimeWidths[block]), textHeight), pillFlags);
                    }
                }
                x += table.BlockWidths[block] + table.Gap;
            }
        }

        internal void UpdateRoundedRegion()
        {
            using var context = new DpiContext(Taskbar);
            using var outline = GlassForm.RoundedRectangle(ClientRectangle, Dpi * 8f / 96);
            var previous = Region;
            Region = new Region(outline);
            previous?.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                textFont.Dispose();
                valueFont.Dispose();
            }
        }

        /// <summary>
        /// 한도 하나를 텍스트 아래 얇은 진행 바로 그린다. 왼쪽 남은량은 녹색, 오른쪽 사용량은 빨간색으로 채운다.
        /// 감싸는 알약 배경이나 외곽선은 쓰지 않는다.
        /// </summary>
        private void DrawPillGauge(Graphics graphics, RectangleF bounds, int remaining)
        {
            if (bounds.Width <= 1 || bounds.Height <= 1) return;
            var barHeight = Math.Max(3, Dpi * 4 / 96);
            var bar = new RectangleF(bounds.X, bounds.Bottom - barHeight, bounds.Width, barHeight);
            var remainingWidth = bar.Width * Math.Clamp(remaining, 0, 100) / 100f;
            using var outline = GlassForm.RoundedRectangle(bar, barHeight / 2f);
            var state = graphics.Save();
            graphics.SetClip(outline);
            try
            {
                if (remainingWidth > 0)
                {
                    using var remainingBrush = new SolidBrush(Stale ? Color.FromArgb(150, UsagePalette.Green) : UsagePalette.Green);
                    graphics.FillRectangle(remainingBrush, bar.X, bar.Y, remainingWidth, bar.Height);
                }
                if (remainingWidth < bar.Width)
                {
                    using var usageBrush = new SolidBrush(Stale ? Color.FromArgb(150, DangerColor) : DangerColor);
                    graphics.FillRectangle(usageBrush, bar.X + remainingWidth, bar.Y, bar.Width - remainingWidth, bar.Height);
                }
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        /// <summary>진행 바 위쪽에 이름·잔여 비율·남은 시간을 각각의 글꼴로 쓴다. 잔여 비율만 굵게 표시한다.</summary>
        private void DrawPillText(Graphics graphics, string text, Font font, Rectangle bounds, TextFormatFlags flags)
            => TextRenderer.DrawText(graphics, text, font, bounds, ForeColor, flags);

        /// <summary>서비스마다 로고 색을 달리해 작업표시줄에서도 한눈에 구분한다.</summary>
        private Color ValueColor(int remaining) => remaining < 10 ? DangerColor : remaining < 30 ? WarningColor : ForeColor;

        private float RainbowLightness => ForeColor.GetBrightness() < 0.5f ? 0.45f : 0.68f;

        /// <summary>아주 좁은 표시에서도 서비스 태그는 보통 굵기, 잔여 비율은 굵게 쓰고 Go 태그만 무지개로 구분한다.</summary>
        private void DrawMicroLine(Graphics graphics, MicroLine line, int tagWidth, int x, int y, int width, int lineHeight, TextFormatFlags flags)
        {
            var now = DateTimeOffset.Now;
            var color = ValueColor(line.Remaining);
            var value = ValueText(line.Remaining, line.Stale);
            if (line.Tag != "G" || !DeepSeekPeak.IsPeak(now))
            {
                if (line.Tag.Length > 0)
                    TextRenderer.DrawText(graphics, line.Tag, Font, new Rectangle(x, y, Math.Max(1, tagWidth), lineHeight), color, flags);
                TextRenderer.DrawText(graphics, value, ValueFont,
                    new Rectangle(x + tagWidth, y, Math.Max(0, width - tagWidth), lineHeight), color, flags);
                return;
            }
            TextRenderer.DrawText(graphics, line.Tag, Font, new Rectangle(x, y, Math.Max(1, tagWidth), lineHeight),
                DeepSeekPeak.Rainbow(now, 0, RainbowLightness), flags);
            TextRenderer.DrawText(graphics, value, ValueFont,
                new Rectangle(x + tagWidth, y, Math.Max(0, width - tagWidth), lineHeight), color, flags);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x007B && ContextMenuStrip is { } menu)
            {
                var keyboard = m.LParam == new IntPtr(-1);
                // 메뉴 위치는 비동기로 띄우기 전에 화면 좌표로 확정한다. 이후 배지 버튼이 교체돼도 메뉴 요청이 사라지지 않는다.
                var screenPoint = keyboard ? PointToScreen(new Point(Width / 2, Height / 2)) : Cursor.Position;
                menu.BeginInvoke((Action)(() =>
                {
                    if (menu.IsDisposed) return;
                    menu.Show(screenPoint);
                    Native.SetForegroundWindow(menu.Handle);
                }));
                return;
            }
            base.WndProc(ref m);
        }
    }

    private readonly struct DpiContext : IDisposable
    {
        private readonly IntPtr previous;
        internal DpiContext(IntPtr window)
            => previous = Native.SetThreadDpiAwarenessContext(Native.GetWindowDpiAwarenessContext(window));
        public void Dispose()
        {
            if (previous != IntPtr.Zero) Native.SetThreadDpiAwarenessContext(previous);
        }
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect
        {
            internal int Left, Top, Right, Bottom;
            internal readonly int Width => Right - Left;
            internal readonly int Height => Bottom - Top;
            internal readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindow(string className, string? title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] internal static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
        [DllImport("user32.dll")] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    }
}
