using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Automation;

internal static class TaskbarVerification
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    private static readonly Type Badge = Assembly.Load("CodexUsageWidget").GetType("CodexUsageWidget.TaskbarBadge")!;
    private static int checks;

    public static void RunPublished(int processId)
    {
        var lookup = Task.Run(() =>
        {
            var taskbars = new List<IntPtr> { FindWindow("Shell_TrayWnd", null) };
            var secondary = IntPtr.Zero;
            while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) taskbars.Add(secondary);
            return taskbars.Where(window => window != IntPtr.Zero).Select(window => AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))).FirstOrDefault(element => element is not null);
        });
        Wait(() => lookup.IsCompleted);
        var element = lookup.GetAwaiter().GetResult()!;
        Check(element is not null && element.Current.Name.Contains('%'), "배포 EXE의 작업표시줄에 실제 잔여량 표시");
        var button = new IntPtr(element!.Current.NativeWindowHandle);
        var main = FindWindow(null, "Codex Usage");
        GetWindowThreadProcessId(main, out var owner);
        Check(main != IntPtr.Zero && owner == processId, "배포 EXE의 메인 창 확인");
        ShowWindow(main, 0);
        Check(!IsWindowVisible(main), "배포 EXE 창 숨김");
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Wait(() => IsWindowVisible(main));
        Check(GetWindowRect(button, out var rect), "배포 EXE의 작업표시줄 표시 영역 확인");
        Directory.CreateDirectory("obj/taskbar-verification");
        using var image = new Bitmap(rect.Right - rect.Left, rect.Bottom - rect.Top);
        using (var graphics = Graphics.FromImage(image)) graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, image.Size);
        image.Save("obj/taskbar-verification/published.png");
        ShowWindow(main, 0);
        var point = new Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        RightClickAt(button, point);
        var popupLookup = Task.Run(async () =>
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            do
            {
                var windows = new List<IntPtr>();
                EnumWindows((window, _) =>
                {
                    GetWindowThreadProcessId(window, out var owner);
                    if (owner == processId && IsWindowVisible(window)) windows.Add(window);
                    return true;
                }, IntPtr.Zero);
                var result = windows.Select(AutomationElement.FromHandle).FirstOrDefault(element => element.Current.ControlType == ControlType.Menu);
                if (result is not null) return result;
                await Task.Delay(50);
            } while (DateTime.UtcNow < deadline);
            return null;
        });
        Wait(() => popupLookup.IsCompleted);
        var popup = popupLookup.GetAwaiter().GetResult();
        Check(popup is not null, "배포 EXE에서 작업표시줄 우클릭으로 메뉴 표시");
        var show = popup!.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, "위젯 보이기"));
        Check(show is not null, "배포 EXE 메뉴에 실제 창 상태 반영");
        ((InvokePattern)show!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Wait(() => IsWindowVisible(main));
        Console.WriteLine($"배포 실행 파일 검증 {checks}개 통과");
    }

    public static void Run()
    {
        VerifyLayoutValidation();
        var bounds = new Rectangle(-2400, 1300, 2400, 50);
        var occupied = new[] { new Rectangle(-2400, 1300, 150, 50), new Rectangle(-1200, 1300, 600, 50) };
        Check(Find(bounds, occupied, new Size(130, 38)) == new Point(-2244, 1306), "음수 좌표에서 날씨 옆 첫 빈 공간 선택");
        Check(Find(bounds, new[] { bounds }, new Size(130, 38)) is null, "공간 부족 시 다른 아이콘과 겹치지 않음");
        Check(Find(bounds, occupied, new Size(130, 50)) is null, "높이 부족 시 표시하지 않음");
        var gapBounds = new Rectangle(0, 1000, 1000, 48);
        var gapItems = new[] { new Rectangle(0, 1000, 200, 48), new Rectangle(600, 1000, 400, 48) };
        Check((int)Badge.GetMethod("LargestGap", Flags)!.Invoke(null, new object[] { gapBounds, gapItems, 4 })! == 396,
            "아이콘 사이 가장 넓은 빈 공간 계산");
        using (var measure = Graphics.FromHwnd(IntPtr.Zero))
        using (var font = new Font("Segoe UI", 8.5f))
        using (var boldFont = new Font("Segoe UI", 8.5f, FontStyle.Bold))
        {
            var tableRows = Rows(
                ("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null }),
                ("Go", new object?[] { Cell("5시간", 98, "(142분)"), Cell("주간", 100, "(155시간)"), Cell("월간", 27, "(10일 19시간)") }));
            var measureTable = Badge.GetMethod("MeasureTable", Flags)!;
            var modeType = Badge.GetNestedType("BadgeMode", Flags)!;
            int Width(string mode)
            {
                var layout = measureTable.Invoke(null,
                    new object[] { measure, font, tableRows, false, 40, 96, Enum.Parse(modeType, mode), boldFont })!;
                return (int)layout.GetType().GetProperty("Width")!.GetValue(layout)!;
            }
            Check(Width("Full") > Width("Compact") && Width("Compact") > Width("Values"), "공간이 좁을수록 좁은 표시 단계 선택");
            var weeklyOnly = Rows(("Gemini", new object?[] { null, Cell("주간", 100, "(6일 23시간)"), null }));
            var firstColumnOnly = Rows(("Gemini", new object?[] { Cell("주간", 100, "(6일 23시간)"), null, null }));
            object MeasureRow(object rows) => measureTable.Invoke(null,
                new object[] { measure, font, rows, false, 8, 96, Enum.Parse(modeType, "Full"), boldFont })!;
            var weeklyLayout = MeasureRow(weeklyOnly);
            var firstColumnLayout = MeasureRow(firstColumnOnly);
            var weeklyBlocks = (int[])weeklyLayout.GetType().GetProperty("BlockWidths")!.GetValue(weeklyLayout)!;
            var weeklyWidth = (int)weeklyLayout.GetType().GetProperty("Width")!.GetValue(weeklyLayout)!;
            var firstColumnWidth = (int)firstColumnLayout.GetType().GetProperty("Width")!.GetValue(firstColumnLayout)!;
            Check(weeklyBlocks[0] == 0, "비어 있는 선행 열의 게이지 폭 0");
            Check(weeklyWidth == firstColumnWidth, "주간 한도만 있어도 빈 선행 열이 아이콘과 내용을 떨어뜨리지 않음");
            var measureMicro = Badge.GetMethod("MeasureMicro", Flags)!;
            object MeasureMicro(bool isStale) => microWithFont(measureMicro, isStale);
            object microWithFont(System.Reflection.MethodInfo method, bool isStale) => method.Invoke(null,
                new object[] { measure, font, tableRows, 96, isStale, boldFont })!;
            var micro = MeasureMicro(false);
            var microWidth = (int)micro.GetType().GetProperty("Width", Flags)!.GetValue(micro)!;
            var microLines = ((System.Collections.IEnumerable)micro.GetType().GetProperty("Lines", Flags)!.GetValue(micro)!)
                .Cast<object>().Select(line => (string)line.GetType().GetProperty("Text", Flags)!.GetValue(line)!).ToList();
            Check(microWidth < Width("Values"), "아주 좁은 공간에서는 더 좁은 표시 단계 선택");
            Check(microLines.Count == 2 && microLines[0] == "C54%" && microLines[1] == "G27%",
                "좁은 공간에서는 서비스별 최저 잔여량만 표시");
            var staleMicro = MeasureMicro(true);
            var staleMicroWidth = (int)staleMicro.GetType().GetProperty("Width", Flags)!.GetValue(staleMicro)!;
            var staleMicroLines = ((System.Collections.IEnumerable)staleMicro.GetType().GetProperty("Lines", Flags)!.GetValue(staleMicro)!)
                .Cast<object>().Select(line => (string)line.GetType().GetProperty("Text", Flags)!.GetValue(line)!).ToList();
            Check(staleMicroLines[0] == "C54% !", "Micro 모드 측정 텍스트에 stale 실패 표시 반영");
            Check(staleMicroWidth > microWidth, "Micro 모드 stale 표시를 포함한 너비 계산");

            var shortLabel = CellType.GetProperty("ShortLabel", Flags)!;
            var shortReset = CellType.GetProperty("ShortReset", Flags)!;
            string Short(string label, string reset)
                => (string)shortLabel.GetValue(Cell(label, 50, reset))!;
            string Time(string reset)
                => (string)shortReset.GetValue(Cell("5시간", 50, reset))!;
            Check(Short("5시간", "(223분)") == "5H" && Short("주간", "(132시간)") == "W"
                && Short("월간", "(11일 2시간)") == "M", "배지 한도 이름 축약");
            Check(Short("Opus", "x") == "O-W" && Short("Sonnet", "x") == "S-W", "Claude 모델별 축약");
            Check(Time("(45분)") == "45m" && Time("(2시간 55분)") == "2h55m" && Time("(1시간 5분)") == "1h05m",
                "배지 남은 시간: 60분이 넘으면 시간·분으로 표시");
            Check(Time("(20시간)") == "20h00m" && Time("(132시간)") == "5d12h" && Time("(24시간)") == "1d00h"
                && Time("(25시간)") == "1d01h" && Time("(11일 2시간)") == "11d02h",
                "배지 남은 시간: 24시간이 넘으면 일·시간으로 표시");
        }
        using var menu = new ContextMenuStrip();
        menu.Items.Add("검증 메뉴");
        VerifyContextMenuSurvivesButtonRecreation();
        VerifyRenderingColumnPositions();
        var clicked = false;
        using var badge = (IDisposable)Activator.CreateInstance(Badge, Flags, null, new object[] { menu, (Action)(() => clicked = true) }, null)!;
        // 주 모니터를 덮는 전체화면 앱에 가려지지 않도록 보조 모니터가 있으면 그쪽에 배지를 둔다.
        var testScreen = Screen.AllScreens.Skip(1).FirstOrDefault() ?? Screen.PrimaryScreen!;
        Invoke(badge, "SetMonitor", testScreen.DeviceName);
        Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })));
        Invoke(badge, "Start");
        Wait(() => Button(badge) is { Visible: true } first && Math.Abs(first.Font.Size - 8.5f) < 0.01f);
        var button = Button(badge)!;
        VerifyQueryDiagnostics(badge);
        Check(ReferenceEquals(button.ContextMenuStrip, menu), "작업표시줄 버튼에 공유 메뉴 연결");
        Check(!button.Font.Bold, "배지 이름·남은 시간은 보통 굵기");
        Check(((Font)button.GetType().GetProperty("ValueFont", Flags)!.GetValue(button)!).Bold, "배지 잔여율은 굵게");
        var probe = Badge.GetMethod("ReadLayout", Flags)!.Invoke(null, new object?[] { testScreen.DeviceName })!;
        Check(!(bool)probe.GetType().GetProperty("Transient")!.GetValue(probe)!, "작업표시줄 레이아웃 조회 가능 상태");
        var layout = probe.GetType().GetProperty("Layout")!.GetValue(probe)
            ?? throw new InvalidOperationException("작업표시줄 레이아웃을 조회하지 못했습니다.");
        var taskbar = (IntPtr)layout.GetType().GetProperty("Taskbar")!.GetValue(layout)!;
        var area = (Rectangle)layout.GetType().GetProperty("Bounds")!.GetValue(layout)!;
        var obstacles = (Rectangle[])layout.GetType().GetProperty("Occupied")!.GetValue(layout)!;
        Check(GetParent(button.Handle) == taskbar, "실제 Windows 작업표시줄의 자식 창으로 표시");
        Check(GetWindowRect(button.Handle, out var rect) && area.Contains(rect.Rectangle), "버튼이 작업표시줄 내부에 표시");
        Check(!obstacles.Any(item => item.IntersectsWith(rect.Rectangle)), "실제 날씨·시작·앱·트레이 아이콘과 겹침 없음");
        // 마우스가 배지 위에 있으면 툴팁이 클릭 판정을 가리므로 치우고 바로 확인한다.
        // 타이머가 배지를 재생성할 수 있어 판정 직전에 현재 핸들과 위치를 다시 읽는다.
        SetCursorPos(5, 5);
        button = Button(badge)!;
        Check(GetWindowRect(button.Handle, out rect), "배지 표시 영역 다시 확인");
        var hitPoint = button.PointToScreen(OpaquePoint(button));
        Check(WindowFromPoint(hitPoint) == button.Handle,
            "작업표시줄 위에서 실제 클릭 가능한 위치");
        Check(button.Text == "Codex 5시간 73% (245분) · 주간 54% (59시간)", "서비스 한 줄 잔여량 표시");
        Check(Math.Abs(button.Font.Size - 8.5f) < 0.01f, "한 줄일 때도 기존 글자 크기");
        Check(button.Height >= 20, "한 줄 글자와 게이지바 높이 확보");

        Invoke(badge, "Update", Rows(
            ("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null }),
            ("Go", new object?[] { Cell("5시간", 98, "(142분)"), Cell("주간", 100, "(155시간)"), Cell("월간", 27, "(10일 19시간)") })));
        Wait(() => Button(badge) is { IsDisposed: false, Visible: true } current
            && current.Text.StartsWith("Codex", StringComparison.Ordinal));
        var twoRows = Button(badge)!;
        Check(!twoRows.Text.Contains('\n'), "배지는 한 서비스만 한 줄로 표시");
        Check(twoRows.Text.StartsWith("Codex", StringComparison.Ordinal), "순환 시작은 첫 서비스");
        Wait(() => !Refreshing(badge));
        var codexWidth = twoRows.Width;
        Invoke(badge, "Advance");
        var animationTimer = (System.Windows.Forms.Timer)Badge.GetField("animationTimer", Flags)!.GetValue(badge)!;
        animationTimer.Stop();
        var slide = twoRows.GetType().GetProperty("SlideProgress", Flags)!;
        var pendingField = Badge.GetField("pendingService", Flags)!;
        var oldWidthField = twoRows.GetType().GetProperty("TransitionOldWidth", Flags)!;
        var newWidthField = twoRows.GetType().GetProperty("TransitionNewWidth", Flags)!;
        Check((float)slide.GetValue(twoRows)! < 1f, "서비스 전환 슬라이드 애니메이션 시작");
        Check((string?)pendingField.GetValue(badge) == "Go", "전환 대기 서비스 등록");
        Check(twoRows.Text.StartsWith("Codex", StringComparison.Ordinal), "전환 전에는 이전 서비스 유지");
        var oldWidth = (int)oldWidthField.GetValue(twoRows)!;
        var newWidth = (int)newWidthField.GetValue(twoRows)!;
        Check(newWidth > oldWidth, "전환 중 배지 목표 폭 계산");
        Check(twoRows.Width == oldWidth, "전반기에는 이전 너비 유지");
        // 지속 시간을 길게 잡고 시작점을 고정해 벽시계에 흔들리지 않게 전·후반기를 나눠 검증한다.
        var startedTicks = twoRows.GetType().GetProperty("TransitionStartedTicks", Flags)!;
        twoRows.GetType().GetProperty("TransitionDurationMs", Flags)!.SetValue(twoRows, 100000);
        startedTicks.SetValue(twoRows,
            System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency * 25);
        Invoke(badge, "StepAnimation");
        Check(twoRows.Text.StartsWith("Codex", StringComparison.Ordinal), "전환 전반기에는 이전 서비스 유지");
        startedTicks.SetValue(twoRows,
            System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency * 75);
        Invoke(badge, "StepAnimation");
        Check(twoRows.Text.StartsWith("Go", StringComparison.Ordinal), "전환 후반기에는 새 서비스 유지");
        startedTicks.SetValue(twoRows,
            System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency * 110);
        Invoke(badge, "StepAnimation");
        Wait(() => (float)slide.GetValue(twoRows)! >= 1f);
        Check(Math.Abs((float)slide.GetValue(twoRows)! - 1f) < 0.001f, "슬라이드 애니메이션 완료");
        Check(pendingField.GetValue(badge) is null, "전환 후 대기 서비스 정리");
        Check(twoRows.Text.StartsWith("Go", StringComparison.Ordinal), "전환 후 다음 서비스로 교체");
        Check(twoRows.Width == newWidth, "전환 완료 후 목표 폭 적용");
        Check(twoRows.Width > codexWidth, "한도가 많은 서비스는 배지 너비를 늘림");
        Check(twoRows.Region is { } grown && grown.IsVisible(twoRows.Width - 2, twoRows.Height / 2),
            "넓어진 배지의 오른쪽 끝까지 표시 영역 유지");
        Invoke(badge, "Advance");
        Wait(() => (float)slide.GetValue(twoRows)! >= 1f);
        Check(twoRows.Text.StartsWith("Codex", StringComparison.Ordinal), "마지막 다음은 첫 서비스로 순환");
        Check(twoRows.Width == codexWidth, "한도가 적은 서비스는 남는 공간 없이 너비를 줄임");
        var valueColor = twoRows.GetType().GetMethod("ValueColor", Flags)!;
        var warning = (Color)twoRows.GetType().GetProperty("WarningColor", Flags)!.GetValue(twoRows)!;
        var danger = (Color)twoRows.GetType().GetProperty("DangerColor", Flags)!.GetValue(twoRows)!;
        Check((Color)valueColor.Invoke(twoRows, new object[] { 50 })! == twoRows.ForeColor, "30% 이상은 기본 색");
        Check((Color)valueColor.Invoke(twoRows, new object[] { 29 })! == warning, "30% 미만은 노란색");
        Check((Color)valueColor.Invoke(twoRows, new object[] { 9 })! == danger, "10% 미만은 빨간색");
        Check(GetWindowRect(twoRows.Handle, out var twoRect) && area.Contains(twoRect.Rectangle)
            && twoRect.Bottom - twoRect.Top <= area.Height, "순환 배지가 작업표시줄 안에 표시");
        var settle = DateTime.UtcNow.AddSeconds(1);
        while (DateTime.UtcNow < settle) { Application.DoEvents(); Thread.Sleep(20); }
        Check(!Button(badge)!.Text.Contains('\n') && Button(badge)!.Height >= 20,
            "한 줄 게이지 배지가 잘리거나 줄어들지 않고 유지");

        button = Button(badge)!;
        button.PerformClick();
        Check(clicked, "버튼 클릭 시 창 열기 콜백 호출");
        button.Refresh();
        var paintDeadline = DateTime.UtcNow.AddMilliseconds(500);
        while (DateTime.UtcNow < paintDeadline) { Application.DoEvents(); Thread.Sleep(20); }
        Directory.CreateDirectory("obj/taskbar-verification");
        Check(GetWindowRect(button.Handle, out var badgeRect), "배지 표시 영역 확인");
        using (var image = new Bitmap(badgeRect.Right - badgeRect.Left, badgeRect.Bottom - badgeRect.Top))
        {
            using var graphics = Graphics.FromImage(image);
            graphics.CopyFromScreen(badgeRect.Left, badgeRect.Top, 0, 0, image.Size);
            image.Save("obj/taskbar-verification/taskbar.png");
            using var rendered = new Bitmap(button.Width, button.Height);
            button.DrawToBitmap(rendered, button.ClientRectangle);
            var backgroundKey = ((Color)button.GetType().GetProperty("BackgroundKey", Flags)!.GetValue(button)!).ToArgb();
            var screenInk = 0;
            var drawnInk = 0;
            var insetX = Math.Max(1, image.Width / 10);
            var insetY = Math.Max(1, image.Height / 10);
            for (var y = insetY; y < image.Height - insetY; y++)
                for (var x = insetX; x < image.Width - insetX; x++)
                {
                    if (image.GetPixel(x, y).GetBrightness() < 0.55f) screenInk++;
                    var drawn = rendered.GetPixel(x, y);
                    if (drawn.ToArgb() != backgroundKey && drawn.GetBrightness() < 0.55f) drawnInk++;
                }
            Check(screenInk > 20 && screenInk > drawnInk * 0.5,
                "실제 화면에서도 버튼 내용이 가려지지 않고 표시");
        }
        Invoke(badge, "MarkStale");
        Check(button.Text == "Codex 5시간 73% ! (245분) · 주간 54% ! (59시간)",
            "조회 실패 시 마지막 확인값과 실패 표시 유지");
        Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })));
        Check(button.Text.Contains('!'), "stale 값을 생략한 Update는 기존 실패 표시 유지");
        Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })), false);
        Check(!button.Text.Contains('!'), "stale false를 명시한 Update는 실패 표시 해제");
        Invoke(badge, "MarkStale");
        var microModeType = Badge.GetNestedType("BadgeMode", Flags)!;
        Badge.GetField("mode", Flags)!.SetValue(badge, Enum.Parse(microModeType, "Micro"));
        Invoke(badge, "ApplyText");
        Check(button.Text == "C54% !", "Micro 모드 버튼 텍스트에 stale 실패 표시 반영");
        Check(button.AccessibleName?.Contains("Codex 잔여량 C54% !.") == true, "Micro 모드 접근성 텍스트가 표시 텍스트와 일치");
        using var staleMicroImage = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(staleMicroImage, button.ClientRectangle);
        Badge.GetField("stale", Flags)!.SetValue(badge, false);
        Invoke(badge, "ApplyText");
        using var freshMicroImage = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(freshMicroImage, button.ClientRectangle);
        Check(!ImagesMatch(staleMicroImage, freshMicroImage), "Micro 모드 실제 렌더링에 stale 실패 표시 반영");
        Badge.GetField("mode", Flags)!.SetValue(badge, Enum.Parse(microModeType, "Full"));
        Badge.GetField("stale", Flags)!.SetValue(badge, false);
        Invoke(badge, "ApplyText");
        button.Dispose();
        Wait(() => Button(badge) is { IsDisposed: false, Visible: true } replacement && !ReferenceEquals(replacement, button));
        Check(Button(badge)!.Text == "Codex 5시간 73% (245분) · 주간 54% (59시간)", "표시 창 재생성 시 잔여량 유지");
        Check(ReferenceEquals(Button(badge)!.ContextMenuStrip, menu), "표시 창 재생성 시 공유 메뉴 유지");

        // 작업표시줄 핸들이 사라진 배지여도 Advance가 예외 없이 다음 서비스로 넘어가야 한다.
        Invoke(badge, "Update", Rows(
            ("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null }),
            ("Go", new object?[] { Cell("5시간", 98, "(142분)"), Cell("주간", 100, "(155시간)"), Cell("월간", 27, "(10일 19시간)") })));
        Wait(() => Button(badge) is { IsDisposed: false, Visible: true } current
            && current.Text.StartsWith("Codex", StringComparison.Ordinal));
        Wait(() => !Refreshing(badge));
        var originalButton = Button(badge)!;
        var badgeButtonType = Badge.GetNestedType("BadgeButton", Flags)!;
        var orphan = (Button)Activator.CreateInstance(badgeButtonType, Flags, null,
            new object[] { new IntPtr(999999), 96 }, null)!;
        try
        {
            orphan.GetType().GetProperty("SlotWidth", Flags)!.SetValue(orphan, 120);
            Badge.GetField("button", Flags)!.SetValue(badge, orphan);
            Invoke(badge, "Advance");
            Check(orphan.Text.StartsWith("Go", StringComparison.Ordinal), "핸들 없는 배지도 예외 없이 다음 서비스로 교체");
            Check(Badge.GetField("pendingService", Flags)!.GetValue(badge) is null, "핸들 없는 배지의 전환 대기 정리");
        }
        finally
        {
            Badge.GetField("button", Flags)!.SetValue(badge, originalButton);
            orphan.Dispose();
        }

        Invoke(badge, "Update", Rows());
        Wait(() => Button(badge) is { IsDisposed: false, Visible: false });
        Check(Button(badge) is { Visible: false }, "표시할 서비스가 없으면 배지 숨김");
        var handle = Button(badge)!.Handle;
        badge.Dispose();
        Check(!IsWindow(handle), "종료 시 작업표시줄 표시 제거");
        VerifyMainForm();
        VerifyMonitorChangeDuringQueryQueuesLatestRefresh(menu);
        VerifyGenerationChangeDuringQueryQueuesLatestRefresh(menu);
        VerifyEmptyUpdateDuringQueryStaysHidden(menu);
        VerifyTimerExceptionDoesNotEscape();
        Console.WriteLine($"작업표시줄 검증 {checks}개 통과");
    }

    private static void VerifyContextMenuSurvivesButtonRecreation()
    {
        using var menu = new ContextMenuStrip();
        menu.Items.Add("검증 메뉴");
        using var badge = CreateBadge(menu);
        Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })));
        Invoke(badge, "Start");
        Wait(() => Button(badge) is { Visible: true });
        var button = Button(badge)!;
        var client = new Point(button.Width / 2, button.Height / 2);
        var lParam = new IntPtr((client.Y << 16) | (client.X & 0xFFFF));
        SendMessage(button.Handle, 0x007B, IntPtr.Zero, lParam);
        button.Dispose();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!menu.Visible && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        Check(menu.Visible, "버튼 교체 직후에도 우클릭 메뉴 표시");
        menu.Close();
    }

    private static void VerifyRenderingColumnPositions()
    {
        var taskbar = FindWindow("Shell_TrayWnd", null);
        var dpi = taskbar == IntPtr.Zero ? 96 : (int)GetDpiForWindow(taskbar);
        var buttonType = Badge.GetNestedType("BadgeButton", Flags)!;
        using var measure = Graphics.FromHwnd(IntPtr.Zero);
        using var font = new Font("Segoe UI", 8.5f);
        using var boldFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        var rows = Rows(
            ("Codex", new object?[] { Cell("5시간", 5, "(1분)"), null, Cell("월간", 5, "(1일)") }));
        var mode = Enum.Parse(Badge.GetNestedType("BadgeMode", Flags)!, "Full");
        var left = dpi * 8 / 96;
        var table = Badge.GetMethod("MeasureTable", Flags)!.Invoke(null, new object[] { measure, font, rows, false, left, dpi, mode, boldFont })!;
        var width = (int)table.GetType().GetProperty("Width", Flags)!.GetValue(table)!;
        var height = (int)table.GetType().GetProperty("Height", Flags)!.GetValue(table)!;
        var pillHeight = (int)table.GetType().GetProperty("PillHeight", Flags)!.GetValue(table)!;
        using var button = (Button)Activator.CreateInstance(buttonType, Flags, null, new object[] { taskbar, dpi }, null)!;
        button.GetType().GetProperty("Rows", Flags)!.SetValue(button, rows);
        button.GetType().GetProperty("Mode", Flags)!.SetValue(button, mode);
        button.GetType().GetProperty("CurrentIndex", Flags)!.SetValue(button, 0);
        button.GetType().GetProperty("DangerColor", Flags)!.SetValue(button, Color.FromArgb(255, 0, 0));
        button.ForeColor = Color.White;
        button.Size = new Size(width, height);
        button.Visible = false;
        Check(!button.Font.Bold && ((Font)button.GetType().GetProperty("ValueFont", Flags)!.GetValue(button)!).Bold,
            "렌더링에서 잔여율만 굵은 글꼴 사용");
        using var image = new Bitmap(width, height);
        button.DrawToBitmap(image, button.ClientRectangle);
        var black = 0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (image.GetPixel(x, y).ToArgb() == Color.Black.ToArgb()) black++;
        Check(black > 100, "배지 배경은 투명 키로 비움");
        var top = Math.Max(0, (height - pillHeight) / 2);
        var stripHeight = Math.Max(3, dpi * 4 / 96);
        var stripY = top + pillHeight - stripHeight;
        var rowPixels = RedPixels(image, stripY + stripHeight / 2, stripY + stripHeight / 2 + 1, left);
        var segments = rowPixels.Count == 0 ? 0
            : 1 + rowPixels.Zip(rowPixels.Skip(1), (first, second) => second - first).Count(gap => gap > 6);
        Check(segments >= 2, "한도마다 게이지바 렌더링");
        var remainingPixels = GreenPixels(image, stripY + stripHeight / 2, stripY + stripHeight / 2 + 1, left);
        Check(remainingPixels.Count > 0, "남은량 게이지는 녹색으로 표시");
        Check(rowPixels.Count > remainingPixels.Count, "사용량 게이지는 빨간색으로 남은량보다 넓게 표시");
        var white = WhitePixels(image, top, top + pillHeight, left);
        Check(white.Count > 0, "게이지 위에 한도 이름·잔여 비율·남은 시간 텍스트 렌더링");
    }

    private static List<int> WhitePixels(Bitmap image, int top, int bottom, int left)
    {
        var result = new List<int>();
        for (var y = top; y < bottom; y++)
            for (var x = left; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == Color.White.ToArgb()) result.Add(x);
        return result;
    }

    private static List<int> RedPixels(Bitmap image, int top, int bottom, int left)
    {
        var result = new List<int>();
        for (var y = top; y < bottom; y++)
            for (var x = left; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == Color.Red.ToArgb()) result.Add(x);
        return result;
    }

    private static List<int> GreenPixels(Bitmap image, int top, int bottom, int left)
    {
        var result = new List<int>();
        for (var y = top; y < bottom; y++)
            for (var x = left; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == UsagePalette.Green.ToArgb()) result.Add(x);
        return result;
    }

    private static void VerifyLayoutValidation()
    {
        var layoutType = Badge.GetNestedType("Layout", Flags)!;
        var isUsable = Badge.GetMethod("IsUsableLayout", Flags);
        Check(isUsable is not null, "DPI·HWND 유효성을 검사하는 레이아웃 경계 제공");
        bool Usable(IntPtr taskbar, int dpi)
        {
            var layout = Activator.CreateInstance(layoutType,
                new object[] { taskbar, new Rectangle(0, 0, 1000, 48), dpi, Array.Empty<Rectangle>() })!;
            return (bool)isUsable!.Invoke(null, new object?[] { layout })!;
        }
        var validWindow = FindWindow("Shell_TrayWnd", null);
        if (validWindow == IntPtr.Zero)
        {
            var secondary = IntPtr.Zero;
            while ((secondary = FindWindowEx(IntPtr.Zero, secondary, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                validWindow = secondary;
                break;
            }
        }
        Check(validWindow != IntPtr.Zero && Usable(validWindow, 96), "유효한 작업표시줄 HWND·DPI 허용");
        Check(!Usable(IntPtr.Zero, 96), "유효하지 않은 작업표시줄 HWND는 Unavailable");
        Check(!Usable(validWindow, 0), "DPI 0은 Unavailable");
        Check(!Usable(validWindow, -96), "음수 DPI는 Unavailable");
    }

    private static void VerifyQueryDiagnostics(IDisposable badge)
    {
        var milliseconds = Badge.GetProperty("LastQueryMilliseconds", Flags);
        var queriedAt = Badge.GetProperty("LastQueryAt", Flags);
        Check(milliseconds is not null && queriedAt is not null, "마지막 UIA 조회 시간·시각을 internal 속성으로 노출");
        var before = DateTimeOffset.UtcNow;
        var query = (Task)Badge.GetMethod("RefreshAsync", Flags)!.Invoke(badge, null)!;
        Wait(() => query.IsCompleted);
        query.GetAwaiter().GetResult();
        var elapsed = Convert.ToInt64(milliseconds!.GetValue(badge));
        var timestamp = (DateTimeOffset?)queriedAt!.GetValue(badge);
        Check(elapsed >= 0 && timestamp is { } value && value >= before && value <= DateTimeOffset.UtcNow,
            "UIA 조회 경과 시간과 마지막 조회 시각 기록");
    }

    private static void VerifyMonitorChangeDuringQueryQueuesLatestRefresh(ContextMenuStrip menu)
    {
        var result = ObserveRefreshRace(menu, badge => Invoke(badge, "SetMonitor", @"\\.\DISPLAY__VERIFY_CHANGED__"));
        Check(result.Queued == 1, "UIA 조회 중 모니터 변경 시 최신 요청을 한 번 더 예약");
    }

    private static void VerifyGenerationChangeDuringQueryQueuesLatestRefresh(ContextMenuStrip menu)
    {
        var result = ObserveRefreshRace(menu, badge => Invoke(badge, "Update",
            Rows(("Codex", new object?[] { Cell("5시간", 46, "(245분)"), Cell("주간", 54, "(59시간)"), null }))));
        Check(result.Queued == 1, "UIA 조회 중 데이터 세대 변경 시 최신 요청을 한 번 더 예약");
    }

    private static void VerifyEmptyUpdateDuringQueryStaysHidden(ContextMenuStrip menu)
    {
        var result = ObserveRefreshRace(menu, badge => Invoke(badge, "Update", Rows()));
        Check(!result.Visible, "UIA 조회 중 빈 목록 수신 후 배지가 다시 표시되지 않음");
        Check(result.Queued == 0, "빈 목록 후속 갱신에서 불필요한 UIA 재조회 없음");
    }

    private static (bool Visible, int Queued) ObserveRefreshRace(ContextMenuStrip menu, Action<IDisposable> change)
    {
        using var badge = CreateBadge(menu);
        Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })));
        Wait(() => Button(badge) is { Visible: true } && !Refreshing(badge));
        var staWork = (BlockingCollection<Action>)Badge.GetField("StaWork", Flags)!.GetValue(null)!;
        using var firstEntered = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        using var secondEntered = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        staWork.Add(() => { firstEntered.Set(); releaseFirst.Wait(); });
        var query = (Task)Badge.GetMethod("RefreshAsync", Flags)!.Invoke(badge, null)!;
        try
        {
            Wait(() => firstEntered.IsSet);
            change(badge);
            staWork.Add(() => { secondEntered.Set(); releaseSecond.Wait(); });
            releaseFirst.Set();
            Wait(() => query.IsCompleted);
            query.GetAwaiter().GetResult();
            Wait(() => secondEntered.IsSet);
            return (Button(badge)?.Visible == true, staWork.Count);
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
            Wait(() => !Refreshing(badge) && staWork.Count == 0);
        }
    }

    private static void VerifyTimerExceptionDoesNotEscape()
    {
        Exception? failure = null;
        var escaped = 0;
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                using var menu = new ContextMenuStrip();
                using var badge = CreateBadge(menu);
                Invoke(badge, "Update", Rows(("Codex", new object?[] { Cell("5시간", 73, "(245분)"), Cell("주간", 54, "(59시간)"), null })));
                Invoke(badge, "Start");
                Wait(() => Button(badge) is { Visible: true } && !Refreshing(badge));
                var timer = (System.Windows.Forms.Timer)Badge.GetField("timer", Flags)!.GetValue(badge)!;
                ThreadExceptionEventHandler handler = (_, _) => Interlocked.Increment(ref escaped);
                Application.ThreadException += handler;
                try
                {
                    Button(badge)!.Dispose();
                    timer.Interval = 1;
                    var deadline = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
                }
                finally
                {
                    timer.Stop();
                    Application.ThreadException -= handler;
                }
                if (escaped != 0) failure = new InvalidOperationException("타이머 갱신의 예상 예외가 앱 경계로 새었습니다.");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
        Check(true, "타이머 갱신의 예상 예외가 앱 경계로 새지 않음");
    }

    private static IDisposable CreateBadge(ContextMenuStrip menu)
        => (IDisposable)Activator.CreateInstance(Badge, Flags, null, new object[] { menu, (Action)(() => { }) }, null)!;
    private static bool Refreshing(IDisposable badge) => (bool)Badge.GetField("refreshing", Flags)!.GetValue(badge)!;

    private static void VerifyMainForm()
    {
        var type = Badge.Assembly.GetType("CodexUsageWidget.UsageForm")!;
        var settings = (string)type.GetField("SettingsPath", Flags)!.GetValue(null)!;
        var backup = File.Exists(settings) ? File.ReadAllBytes(settings) : null;
        using var form = (Form)Activator.CreateInstance(type, true)!;
        try
        {
            // Windows 11 작업표시줄 XAML 호스트가 화면 오른쪽 아래 기본 위치를 덮을 수 있어 안쪽에 띄운다.
            form.Location = new Point(120, 120);
            form.Show();
            var badge = (IDisposable)type.GetField("taskbarBadge", Flags)!.GetValue(form)!;
            Wait(() => Button(badge) is { Visible: true });
            Wait(() => !(bool)type.GetField("refreshing", Flags)!.GetValue(form)!);
            var board = type.GetField("board", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
            var windowCount = (int)board.GetType().GetProperty("WindowCount", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(board)!;
            Check(windowCount > 0 && Button(badge)!.Text.Contains('%'), "메인 창과 작업표시줄이 같은 사용량을 표시");
            Check(form.DeviceDpi == (int)GetDpiForWindow(form.Handle), "버튼 생성 후 메인 창 DPI 유지");
            form.Hide();
            Button(badge)!.PerformClick();
            Wait(() => form.Visible);
            Check(!form.ShowInTaskbar, "클릭 시 기존 창을 표시하고 일반 앱 버튼을 추가하지 않음");
            VerifyContextMenu(form, Button(badge)!);
            VerifyMonitorSwitch(form, badge);
        }
        finally
        {
            form.Close();
            if (backup is null) File.Delete(settings); else File.WriteAllBytes(settings, backup);
        }
    }

    private static void VerifyMonitorSwitch(Form form, IDisposable badge)
    {
        var menu = form.ContextMenuStrip!;
        foreach (var screen in Screen.AllScreens)
        {
            menu.Show(form, Point.Empty);
            var monitors = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "표시 모니터");
            monitors.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text?.StartsWith(screen.DeviceName + " ") == true).PerformClick();
            menu.Close();
            Wait(() => !menu.Visible);
            Wait(() => Button(badge) is { IsDisposed: false, Visible: true } button
                && Screen.FromHandle(GetParent(button.Handle)).DeviceName == screen.DeviceName);
            Check(Screen.FromControl(form).DeviceName == screen.DeviceName, "선택한 모니터로 바탕화면 위젯 이동");
            var button = Button(badge)!;
            var point = button.PointToScreen(OpaquePoint(button));
            Check(screen.Bounds.Contains(point), "선택한 모니터의 작업표시줄로 표시 이동");
            // 메뉴 닫힘 애니메이션이 끝나기 전에는 그 창이 버튼 위를 덮을 수 있다.
            var hitDeadline = DateTime.UtcNow.AddSeconds(3);
            while (WindowFromPoint(point) != button.Handle && DateTime.UtcNow < hitDeadline)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            RightClick(button, point);
            Check(menu.Visible && screen.Bounds.Contains(menu.Bounds), "이동한 작업표시줄에서도 실제 우클릭 메뉴 표시");
            menu.Close();
        }
    }

    private static void VerifyContextMenu(Form form, Button button)
    {
        var tray = (NotifyIcon)form.GetType().GetField("tray", Flags)!.GetValue(form)!;
        var menu = tray.ContextMenuStrip!;
        Check(ReferenceEquals(form.ContextMenuStrip, menu) && ReferenceEquals(button.ContextMenuStrip, menu), "위젯 창·작업표시줄·트레이에서 같은 메뉴 인스턴스 공유");
        var point = button.PointToScreen(OpaquePoint(button));
        form.Hide();
        RightClick(button, point);
        Check(menu.Items[0].Text == "위젯 보이기" && !form.Visible, "숨겨진 창을 강제로 열지 않고 우클릭 메뉴 표시");
        Check(GetForegroundWindow() == menu.Handle, "탐색기 대신 우클릭 메뉴에 입력 포커스 부여");
        var anchor = new Point(point.X, Math.Min(point.Y, Screen.FromPoint(point).WorkingArea.Bottom - 1));
        Check(Rectangle.Inflate(menu.Bounds, 8, 8).Contains(anchor), "작업표시줄 바로 위에 메뉴 표시");
        Check(Screen.FromPoint(point).Bounds.Contains(menu.Bounds), "작업표시줄 메뉴가 화면 밖으로 잘리지 않음");
        var monitorMenu = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "표시 모니터");
        Check(monitorMenu.DropDownItems.Count == Screen.AllScreens.Length, "공유 메뉴의 모니터 목록 갱신");
        var item = menu.Items[0].Bounds;
        var click = new IntPtr(((item.Top + item.Height / 2) << 16) | (item.Left + item.Width / 2));
        SendMessage(menu.Handle, 0x0201, new IntPtr(1), click);
        SendMessage(menu.Handle, 0x0202, IntPtr.Zero, click);
        Wait(() => form.Visible);
        Check(form.Visible, "공유 메뉴의 위젯 보이기 실행");
        var source = form.Controls.OfType<Label>().First(label => label.Visible && label.Width > 0);
        point = source.PointToScreen(new Point(source.Width / 2, source.Height / 2));
        RightClick(source, point);
        Check(menu.Items[0].Text == "위젯 숨기기", "바탕화면 위젯의 글자 위에서도 같은 메뉴 표시");
        menu.Items[0].PerformClick();
        menu.Close();
        Check(!form.Visible, "공유 메뉴의 위젯 숨기기 실행");
        RightClick(button, button.PointToScreen(OpaquePoint(button)));
        menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "위젯 설정").PerformClick();
        menu.Close();
        var setters = form.OwnedForms.OfType<Form>().Where(owned => owned.GetType().Name == "OpacityPicker").ToArray();
        Check(form.Visible && setters.Length == 1, "공유 메뉴의 설정 창 열기 실행");
        setters[0].Close();
    }

    private static Point OpaquePoint(Button button)
    {
        // 배경은 투명해 실제로 그려진 내용 위에서만 창이 마우스 입력을 받는다.
        using var rendered = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(rendered, button.ClientRectangle);
        var key = ((Color)button.GetType().GetProperty("BackgroundKey", Flags)!.GetValue(button)!).ToArgb();
        for (var y = button.Height - 2; y >= 0; y--)
            for (var x = button.Width / 3; x < Math.Max(1, button.Width - 1); x++)
                if (rendered.GetPixel(x, y).ToArgb() != key) return new Point(x, y);
        return new Point(button.Width / 2, button.Height / 2);
    }

    private static void RightClick(Control control, Point screen)
    {
        RightClickAt(control.Handle, screen);
        Wait(() => Application.OpenForms.Cast<Form>().Any(form => form.ContextMenuStrip?.Visible == true));
    }

    private static void RightClickAt(IntPtr window, Point screen)
    {
        // 이전 호버의 말풍선이 남아 있으면 대상 위젯을 가리므로 먼저 닫는다.
        SetCursorPos(0, 0);
        Application.DoEvents();
        Thread.Sleep(120);
        var deadline = DateTime.UtcNow.AddSeconds(1);
        while (WindowFromPoint(screen) != window && DateTime.UtcNow < deadline)
        {
            // 전체화면 앱이 작업표시줄을 덮고 있으면 소유 창(작업표시줄/폼)을 앞으로 가져온다.
            var owner = GetParent(window);
            if (owner != IntPtr.Zero)
                SetWindowPos(owner, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
            Application.DoEvents();
            Thread.Sleep(20);
        }
        Check(WindowFromPoint(screen) == window, "실제 우클릭 위치가 대상 위젯에 해당");
        Check(SetCursorPos(screen.X, screen.Y), "마우스 포인터를 위젯 위치로 이동");
        var inputs = new[] { new Input { Mouse = new MouseInput { Flags = 8 } }, new Input { Mouse = new MouseInput { Flags = 16 } } };
        Check(SendInput(2, inputs, Marshal.SizeOf<Input>()) == 2, "운영체제에 실제 오른쪽 버튼 누름·뗌 입력 전달");
    }

    private static Point? Find(Rectangle bounds, Rectangle[] occupied, Size size)
        => (Point?)Badge.GetMethod("FindSpace", Flags)!.Invoke(null, new object[] { bounds, occupied, size, 6 });
    private static readonly Type CellType = Badge.GetNestedType("Cell", Flags)!;
    private static readonly Type RowType = Badge.GetNestedType("Row", Flags)!;

    private static object Cell(string label, int remaining, string reset)
        => Activator.CreateInstance(CellType, new object[] { label, remaining, reset })!;

    private static object Rows(params (string Service, object?[] Cells)[] rows)
    {
        var cellList = typeof(List<>).MakeGenericType(CellType);
        var rowList = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(RowType))!;
        foreach (var (service, cells) in rows)
        {
            var list = (IList)Activator.CreateInstance(cellList)!;
            foreach (var cell in cells) list.Add(cell);
            rowList.Add(Activator.CreateInstance(RowType, new object?[] { service, list })!);
        }
        return rowList;
    }
    private static Button? Button(IDisposable badge) => (Button?)Badge.GetField("button", Flags)!.GetValue(badge);
    private static bool ImagesMatch(Bitmap first, Bitmap second)
    {
        if (first.Size != second.Size) return false;
        for (var y = 0; y < first.Height; y++)
            for (var x = 0; x < first.Width; x++)
                if (first.GetPixel(x, y).ToArgb() != second.GetPixel(x, y).ToArgb()) return false;
        return true;
    }
    private static void Invoke(IDisposable badge, string method, params object[] args)
    {
        var target = Badge.GetMethod(method, Flags)!;
        var parameters = target.GetParameters();
        var values = args.Concat(parameters.Skip(args.Length).Select(_ => Type.Missing)).ToArray();
        target.Invoke(badge, values);
    }
    private static void Wait(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        Check(condition(), "작업표시줄 표시 준비");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
        Console.WriteLine("통과: " + message);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { internal int X, Y; internal uint MouseData, Flags, Time; internal UIntPtr Extra; }
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
