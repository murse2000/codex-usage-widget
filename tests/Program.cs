using System.Collections;
using System.Reflection;
using CodexUsageWidget;

internal static class Program
{
    private static readonly Assembly App = Assembly.Load("CodexUsageWidget");
    private static readonly Type FormType = App.GetType("CodexUsageWidget.UsageForm")!;
    private static readonly Type RowType = FormType.GetNestedType("UsageRow", BindingFlags.NonPublic)!;
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static int checks;

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        if (!args.Contains("--tibo-delivery"))
        {
            var dataRoot = Path.GetFullPath(Path.Combine("obj", "verification-data"));
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, recursive: true);
            Directory.CreateDirectory(dataRoot);
            Environment.SetEnvironmentVariable("CODEX_USAGE_WIDGET_DATA_DIR", dataRoot);
        }
        if (args.Contains("--update-worker"))
        {
            try { UpdateVerification.InstallWorker(args[1], args[2]); }
            catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
            return;
        }
        if (args.Contains("--updates") || args.Contains("--release-live") || args.Contains("--taskbar") || args.Contains("--published-taskbar"))
        {
            Exception? failure = null;
            using var host = new Form { ShowInTaskbar = false, Opacity = 0 };
            host.Shown += (_, _) =>
            {
                try
                {
                    if (args.Contains("--published-taskbar")) TaskbarVerification.RunPublished(int.Parse(args[1]));
                    else if (args.Contains("--taskbar")) TaskbarVerification.Run();
                    else if (args.Contains("--release-live")) UpdateVerification.RunLive(args[1]);
                    else UpdateVerification.Run();
                }
                catch (Exception error) { failure = error; }
                finally { host.Close(); }
            };
            Application.Run(host);
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return;
        }
        if (args.Contains("--flow-deck-live"))
        {
            FlowDeckVerification.RunLive(args);
            return;
        }
        if (args.Contains("--flow-deck"))
        {
            FlowDeckVerification.Run();
            return;
        }
        if (args.Contains("--tibo-delivery"))
        {
            TiboVerification.VerifyDelivery();
            return;
        }
        if (args.Contains("--tibo"))
        {
            TiboVerification.Run(args.Contains("--live"));
            return;
        }
        if (args.Contains("--go"))
        {
            GoVerification.Run(args.Contains("--live"));
            return;
        }
        if (args.Contains("--peak"))
        {
            PeakVerification.Run();
            return;
        }
        if (args.Contains("--history"))
        {
            HistoryVerification.Run();
            return;
        }
        if (args.Contains("--forecast"))
        {
            ForecastVerification.Run();
            return;
        }
        if (args.Contains("--claude"))
        {
            ClaudeVerification.Run();
            return;
        }
        if (args.Contains("--gemini"))
        {
            GeminiVerification.Run(args.Contains("--live"));
            return;
        }
        if (args.Contains("--alert-policy"))
        {
            AlertPolicyVerification.Run();
            return;
        }
        if (args.Contains("--diagnostics"))
        {
            DiagnosticsVerification.Run();
            return;
        }
        var settingsPath = (string)FormType.GetField("SettingsPath", Private)!.GetValue(null)!;
        var backup = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        Directory.CreateDirectory("obj/layout-verification");
        using var form = (Form)Activator.CreateInstance(FormType, true)!;
        var retainedFonts = new List<Font>();
        try
        {
            form.Show();
            Application.DoEvents();
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while ((bool)FormType.GetField("refreshing", Private)!.GetValue(form)! && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
            Check(!(bool)FormType.GetField("refreshing", Private)!.GetValue(form)!, "초기 조회 종료");
            CheckAppearance(form, settingsPath);
            CheckDirectDispose();
            CheckNullSettingsNormalized(settingsPath);
            CheckCorruptSettingsIsolated(settingsPath);
            CheckBadgeTime();
            CheckUsagePalette();
            CheckTrayIcon(form);
            CheckServiceAvailability(form);
            CheckForecastLayout(form);
            CheckForecastIntegration(form);
            CheckWindowDragBehavior();
            CheckHiddenLayout(form);
            CheckShowMessage(form);
            foreach (var screen in Screen.AllScreens)
            {
                form.Location = new Point(screen.WorkingArea.Left + 30, screen.WorkingArea.Top + 30);
                Application.DoEvents();
                var dpi = form.DeviceDpi;
                Console.WriteLine($"모니터 {screen.DeviceName}, 실제 DPI {dpi}");
                foreach (var (codexRows, goRows) in new[] { (1, 0), (2, 0), (2, 3) })
                {
                    SetState(form, codexRows, goRows);
                    var status = Field<Label>(form, "status");
                    var forecast = Field<Label>(form, "forecast");
                    var originalStatus = (Font)status.Font.Clone();
                    var originalForecast = (Font)forecast.Font.Clone();
                    retainedFonts.Add(originalStatus);
                    retainedFonts.Add(originalForecast);
                    var fonts = new List<Font>();
                    try
                    {
                        foreach (var fontScale in new[] { 1f, 1.25f, 1.5f, 2f })
                        {
                            var statusFont = new Font(originalStatus.FontFamily, originalStatus.Size * fontScale, originalStatus.Style);
                            var forecastFont = new Font(originalForecast.FontFamily, originalForecast.Size * fontScale, originalForecast.Style);
                            fonts.Add(statusFont);
                            fonts.Add(forecastFont);
                            status.Font = statusFont;
                            forecast.Font = forecastFont;
                            status.Text = "3분마다 갱신 · 12:30 · Claude 로그인 필요";
                            Fit(form);
                            CheckBoard(form);
                            Check(form.ClientRectangle.Contains(status.Bounds), "상태줄이 창 내부에 표시");
                            Check(Status(form).Top >= BoardScroll(form).Bottom, "사용량 카드와 상태줄 겹침 없음");
                        }
                    }
                    finally
                    {
                        status.Font = originalStatus;
                        forecast.Font = originalForecast;
                        foreach (var font in fonts) font.Dispose();
                    }
                    SetState(form, codexRows, goRows);
                    Field<Label>(form, "status").Text = "3분마다 갱신 · 12:30";
                    Fit(form);
                    SaveImage(form, $"main-{dpi}-{codexRows}-{goRows}.png");
                }
                CheckServiceVisibility(form);
                CheckClaudeRows(form);
                CheckGeminiRows(form);
                CheckSparseTaskbarColumns(form);
                CheckHistoryIntegration(form);
                CheckAlertPolicyIntegration(form);
                CheckAlertNotificationGate();
                CheckDiagnosticsIntegration(form);
                CheckPicker(form, dpi);
            }
        }
        finally
        {
            form.Close();
            foreach (var font in retainedFonts) font.Dispose();
            if (backup is null) File.Delete(settingsPath); else File.WriteAllBytes(settingsPath, backup);
        }
        Console.WriteLine($"레이아웃 검증 {checks}개 통과");
    }

    private static void SetState(Form form, int codexRows, int goRows)
    {
        var windowType = FormType.GetNestedType("UsageWindow", BindingFlags.NonPublic)!;
        var snapshotType = FormType.GetNestedType("UsageSnapshot", BindingFlags.NonPublic)!;
        var now = DateTimeOffset.UtcNow;
        var primary = Activator.CreateInstance(windowType, new object[] { 27, 300, now.AddHours(3).ToUnixTimeSeconds() })!;
        object? secondary = codexRows > 1
            ? Activator.CreateInstance(windowType, new object[] { 46, 10080, now.AddDays(4).ToUnixTimeSeconds() })
            : null;
        FormType.GetField("codexUsage", Private)!.SetValue(form, Activator.CreateInstance(snapshotType, new[] { primary, secondary }));

        var goType = App.GetType("CodexUsageWidget.GoUsageWindow")!;
        if (goRows == 0)
        {
            FormType.GetField("goWindows", Private)!.SetValue(form, null);
        }
        else
        {
            var listType = typeof(List<>).MakeGenericType(goType);
            var list = (IList)Activator.CreateInstance(listType)!;
            var add = listType.GetMethod("Add")!;
            add.Invoke(list, new[] { Activator.CreateInstance(goType, new object[] { "rolling", "5시간 한도", 1, 300, now.AddHours(6).ToUnixTimeSeconds() }) });
            add.Invoke(list, new[] { Activator.CreateInstance(goType, new object[] { "weekly", "주간 한도", 40, 10080, now.AddDays(6).ToUnixTimeSeconds() }) });
            add.Invoke(list, new[] { Activator.CreateInstance(goType, new object[] { "monthly", "월간 한도", 72, 0, now.AddDays(10).ToUnixTimeSeconds() }) });
            FormType.GetField("goWindows", Private)!.SetValue(form, list);
        }
        FormType.GetField("claudeWindows", Private)!.SetValue(form, null);
        FormType.GetField("claudeStale", Private)!.SetValue(form, false);
        FormType.GetField("geminiWindows", Private)!.SetValue(form, null);
        FormType.GetField("geminiStale", Private)!.SetValue(form, false);
        FormType.GetMethod("RenderBoard", Private)!.Invoke(form, null);
        Fit(form);
    }

    private static void CheckBoard(Form form)
    {
        var board = Board(form);
        var scroll = BoardScroll(form);
        Check(board.Width > 0 && board.Height > 0, "사용량 카드 크기 확보");
        Check(form.ClientRectangle.Contains(scroll.Bounds), "사용량 카드가 창 내부에 표시");
        Check(board.Services.Count > 0, "표시할 서비스 카드 존재");
        Check(board.WindowCount == board.Services.Sum(service => service.Windows.Count), "모든 한도가 카드에 포함");
        Check(Status(form).Top >= scroll.Bottom, "사용량 카드와 상태줄 겹침 없음");
    }

    private static void CheckBadgeTime()
    {
        var method = FormType.GetMethod("BadgeResetText", Private)!;
        string Reset(int window, TimeSpan left) => (string)method.Invoke(null, new object[] { window, left })!;
        Check(Reset(10080, TimeSpan.FromHours(59.5)) == "(2일 11시간)", "주간 초기화는 24시간이 넘으면 일·시간 표시");
        Check(Reset(10080, TimeSpan.FromHours(20)) == "(20시간)", "주간 초기화는 24시간 미만이면 시간 표시");
        Check(Reset(10080, TimeSpan.FromHours(24)) == "(1일 0시간)", "24시간은 하루로 변환");
        Check(Reset(300, TimeSpan.FromMinutes(245)) == "(4시간 5분)", "5시간 초기화는 60분이 넘으면 시간·분 표시");
        Check(Reset(300, TimeSpan.FromMinutes(45)) == "(45분)", "5시간 초기화는 60분 미만이면 분 표시");
        Check(Reset(300, TimeSpan.FromMinutes(120)) == "(2시간)", "5시간 초기화는 정각이면 시간만 표시");
        Check(Reset(0, TimeSpan.FromHours(10 * 24 + 19)) == "(10일 19시간)", "월간 초기화는 일·시간 표시");
        Check(Reset(0, TimeSpan.FromHours(10)) == "(10시간)", "월간 초기화는 24시간 미만이면 시간 표시");
    }

    private static void CheckUsagePalette()
    {
        var warning = Color.FromArgb(173, 109, 20);
        var danger = Color.FromArgb(199, 58, 69);
        var high = UsagePalette.ForRemaining(90, warning, danger);
        var mid = UsagePalette.ForRemaining(55, warning, danger);
        var low = UsagePalette.ForRemaining(20, warning, danger);
        var critical = UsagePalette.ForRemaining(5, warning, danger);
        Check(high.R < mid.R && mid.R < low.R, "남은 양이 줄수록 초록에서 경고색으로 변함");
        Check(low == warning && critical == danger, "30% 미만 경고·10% 미만 위험 색상");
        Check(high != mid && mid != low, "남은 양에 따라 게이지 색이 연속으로 변함");
        Check(UsagePalette.ForRemaining(100, warning, danger) == UsagePalette.ForRemaining(80, warning, danger),
            "80% 이상은 같은 초록색");
    }

    private static void CheckTrayIcon(Form form)
    {
        SetState(form, 2, 3);
        var remaining = (int?)FormType.GetMethod("TrayRemaining", Private)!.Invoke(form, null);
        Check(remaining == 28, "트레이 아이콘은 가장 빠듯한 잔여량 선택");
        FormType.GetMethod("UpdateTrayText", Private)!.Invoke(form, null);
        var tray = (NotifyIcon)FormType.GetField("tray", Private)!.GetValue(form)!;
        Check(tray.Icon is not null && tray.Text.Contains("Go 28%", StringComparison.Ordinal),
            "트레이 아이콘과 툴팁 갱신");
        Check(FormType.GetField("trayUsageIcon", Private)!.GetValue(form) is Icon, "트레이 사용량 아이콘 생성");

        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var showCodex = settings.GetType().GetProperty("ShowCodex")!;
        var showGo = settings.GetType().GetProperty("ShowOpenCodeGo")!;
        var previousCodex = (bool)showCodex.GetValue(settings)!;
        var previousGo = (bool)showGo.GetValue(settings)!;
        var staleField = FormType.GetField("codexStale", Private)!;
        var previousStale = (bool)staleField.GetValue(form)!;
        showCodex.SetValue(settings, false);
        showGo.SetValue(settings, true);
        staleField.SetValue(form, true);
        var trayStale = FormType.GetMethod("TrayStale", Private)!;
        Check(!(bool)trayStale.Invoke(form, null)!, "숨긴 서비스의 실패 상태는 트레이 색에 반영하지 않음");
        showCodex.SetValue(settings, previousCodex);
        showGo.SetValue(settings, previousGo);
        staleField.SetValue(form, previousStale);
    }

    private static void CheckForecastLayout(Form form)
    {
        SetState(form, 2, 3);
        var forecast = Field<Label>(form, "forecast");
        forecast.Text = "예상 소진 Codex 5시간 23:10 · 주간 페이스 +12%p";
        Fit(form);
        Check(forecast.Visible && form.ClientRectangle.Contains(forecast.Bounds), "예측 문구가 창 안에 표시");
        Check(Status(form).Top >= forecast.Bottom, "예측 문구와 상태줄 겹침 없음");
        Directory.CreateDirectory("obj/layout-verification");
        SaveImage(form, "forecast.png");
        forecast.Text = string.Empty;
        Fit(form);
        Check(!forecast.Visible, "예측 문구가 없으면 숨김");
    }

    private static void CheckForecastIntegration(Form form)
    {
        var store = Field<UsageHistoryStore>(form, "usageHistory");
        var staleField = FormType.GetField("codexStale", Private)!;
        var previousStale = (bool)staleField.GetValue(form)!;
        staleField.SetValue(form, false);
        store.DeleteAll();
        var now = DateTimeOffset.Now;
        var reset = now.AddHours(4).ToUnixTimeSeconds();
        store.Record(new[]
        {
            new UsageHistoryPoint(now.AddMinutes(-45).ToUnixTimeSeconds(), "Codex", "300", "5시간", 80, reset),
            new UsageHistoryPoint(now.AddMinutes(-15).ToUnixTimeSeconds(), "Codex", "300", "5시간", 50, reset)
        });
        var method = FormType.GetMethod("UpdateForecast", Private)!;
        var forecasts = (IReadOnlyList<UsageForecast>)method.Invoke(form, null)!;
        var forecast = Field<Label>(form, "forecast");
        Check(forecasts.Count == 1 && forecast.Text.Contains("예상 소진", StringComparison.Ordinal),
            "히스토리 기록에서 예측 문구 갱신");

        staleField.SetValue(form, true);
        var stale = (IReadOnlyList<UsageForecast>)method.Invoke(form, null)!;
        Check(stale.Count == 0 && forecast.Text.Length == 0, "조회 실패 서비스는 예측에서 제외");
        staleField.SetValue(form, previousStale);

        var alertMethod = FormType.GetMethod("FindPaceAlert", Private)!;
        var paceReset = now.AddDays(5).ToUnixTimeSeconds();
        var sample = new UsageForecast("Codex", "10080", "주간", 50, paceReset,
            DateTimeOffset.FromUnixTimeSeconds(paceReset), null, 0, 21, true);
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var paceAlerts = (IDictionary)settings.GetType().GetProperty("PaceAlerts")!.GetValue(settings)!;
        paceAlerts.Clear();
        var first = alertMethod.Invoke(form, new object[] { new[] { sample } });
        Check(first is not null, "주간 페이스 경고 생성");
        var text = (string)first!.GetType().GetField("Item2")!.GetValue(first)!;
        Check(text.Contains("Codex 주간 페이스보다 21%p 빠릅니다", StringComparison.Ordinal),
            "주간 페이스 경고 문구");
        Check(paceAlerts.Contains("Codex:10080"), "페이스 경고 주기를 설정에 기록");
        Check(alertMethod.Invoke(form, new object[] { new[] { sample } }) is null,
            "같은 초기화 주기에는 페이스 경고를 반복하지 않음");
        paceAlerts.Clear();

        store.DeleteAll();
        forecast.Text = string.Empty;
        Fit(form);
    }

    private static void CheckHiddenLayout(Form form)
    {
        SetState(form, 2, 3);
        var visibleHeight = form.ClientSize.Height;
        form.Hide();
        Fit(form);
        var hiddenHeight = form.ClientSize.Height;
        Check(hiddenHeight >= visibleHeight, "숨긴 상태에서도 모든 한도 카드 높이 유지");
        Check(form.ClientRectangle.Contains(BoardScroll(form).Bounds), "숨긴 상태에서 계산한 카드가 창 안에 들어감");
        form.Show();
        Fit(form);
        Check(form.ClientSize.Height == hiddenHeight, "숨김·표시 상태의 레이아웃 높이 동일");
    }

    private static void CheckShowMessage(Form form)
    {
        var message = (int)App.GetType("CodexUsageWidget.Program")!.GetField("ShowWindowMessage", Private)!.GetValue(null)!;
        form.Hide();
        Application.DoEvents();
        Check(!form.Visible, "메시지 전 테스트 창 숨김");
        Native.SendMessage(form.Handle, message, IntPtr.Zero, IntPtr.Zero);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!form.Visible && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(20); }
        Check(form.Visible, "중복 실행 메시지로 기존 창 표시");
    }

    private static class Native
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        internal static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }

    private static void CheckServiceVisibility(Form form)
    {
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var showCodex = settings.GetType().GetProperty("ShowCodex")!;
        var showClaude = settings.GetType().GetProperty("ShowClaude")!;
        var showGo = settings.GetType().GetProperty("ShowOpenCodeGo")!;

        SetState(form, 2, 0);
        Check(Board(form).Services.Select(service => service.Name).SequenceEqual(new[] { "ChatGPT" }),
            "Go 데이터가 없으면 ChatGPT 카드만 표시");

        SetState(form, 2, 3);
        Check(Board(form).Services.Select(service => service.Name).SequenceEqual(new[] { "ChatGPT", "OpenCode Go" })
            && Board(form).WindowCount == 5, "Codex·Go의 모든 한도를 카드에 표시");

        showGo.SetValue(settings, false);
        Render(form);
        Check(Board(form).Services.All(service => service.Name != "OpenCode Go"), "표시 서비스에서 Go를 끄면 카드에서 제외");
        showGo.SetValue(settings, true);

        showCodex.SetValue(settings, false);
        SetState(form, 2, 3);
        Render(form);
        Check(Board(form).Services.All(service => service.Name != "ChatGPT")
            && Board(form).Services.Any(service => service.Name == "OpenCode Go"), "Codex를 끄면 Go 카드만 표시");
        showCodex.SetValue(settings, true);

        SetClaudeWindows(form, 42, 17);
        showClaude.SetValue(settings, true);
        Render(form);
        Check(Board(form).Services.Select(service => service.Name)
                .SequenceEqual(new[] { "ChatGPT", "Claude", "OpenCode Go" }),
            "Claude를 포함한 세 서비스 카드 표시");
        Check(Board(form).WindowCount == 7, "세 서비스의 모든 한도를 한 화면 카드에 표시");
        showClaude.SetValue(settings, false);
        Render(form);
        Check(Board(form).Services.All(service => service.Name != "Claude"), "Claude를 끄면 카드에서 제외");
        showClaude.SetValue(settings, true);
        FormType.GetField("claudeWindows", Private)!.SetValue(form, null);
        Render(form);

        SetState(form, 2, 3);
        var rows = TaskbarRows(form);
        Check(rows.Count == 2 && Service(rows[0]) == "Codex" && Service(rows[1]) == "Go", "작업표시줄에 Codex·Go 두 행");
        showGo.SetValue(settings, false);
        Fit(form);
        rows = TaskbarRows(form);
        var codexOnly = (TaskbarBadge.Row)rows.Single();
        Check(Service(codexOnly) == "Codex" && codexOnly.Cells[0] is not null && codexOnly.Cells[1] is not null,
            "Go를 끄면 Codex의 모든 한도를 한 행에 표시");
        showGo.SetValue(settings, true);
        showCodex.SetValue(settings, false);
        Fit(form);
        rows = TaskbarRows(form);
        var goOnly = (TaskbarBadge.Row)rows.Single();
        Check(Service(goOnly) == "Go" && goOnly.Cells[0] is not null && goOnly.Cells[1] is not null
            && goOnly.Cells[2] is not null, "Codex를 끄면 Go의 모든 한도를 한 행에 표시");
        showCodex.SetValue(settings, true);
        Fit(form);
    }

    private static void Render(Form form)
    {
        FormType.GetMethod("RenderBoard", Private)!.Invoke(form, null);
        Fit(form);
    }

    private static void SetClaudeWindows(Form form, int rollingUsed, int weeklyUsed)
    {
        var type = App.GetType("CodexUsageWidget.ClaudeUsageWindow")!;
        var now = DateTimeOffset.UtcNow;
        var listType = typeof(List<>).MakeGenericType(type);
        var list = (IList)Activator.CreateInstance(listType)!;
        var add = listType.GetMethod("Add")!;
        add.Invoke(list, new[] { Activator.CreateInstance(type, new object[] { "rolling", "5시간 한도", rollingUsed, 300, now.AddHours(4).ToUnixTimeSeconds() }) });
        add.Invoke(list, new[] { Activator.CreateInstance(type, new object[] { "weekly", "주간 한도", weeklyUsed, 10080, now.AddDays(5).ToUnixTimeSeconds() }) });
        FormType.GetField("claudeWindows", Private)!.SetValue(form, list);
        FormType.GetField("claudeStale", Private)!.SetValue(form, false);
    }

    private static List<object> TaskbarRows(Form form)
        => ((IEnumerable)FormType.GetMethod("TaskbarRows", Private)!.Invoke(form, null)!).Cast<object>().ToList();
    private static string Service(object row) => (string)row.GetType().GetProperty("Service")!.GetValue(row)!;

    private static void CheckClaudeRows(Form form)
    {
        SetState(form, 2, 3);
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var showClaude = settings.GetType().GetProperty("ShowClaude")!;
        var showClaudeValue = (bool)showClaude.GetValue(settings)!;

        SetClaudeWindows(form, 42, 17);
        showClaude.SetValue(settings, true);
        Render(form);

        var claude = Board(form).Services.SingleOrDefault(service => service.Name == "Claude");
        Check(claude is { Windows.Count: 2 }, "Claude 한도 카드 생성");
        Check(claude!.Windows[0].Label == "5시간 한도" && claude.Windows[0].Remaining == 58,
            "Claude 잔여량과 한도 이름 표시");
        Check(claude.Windows[1].Label == "주간 한도" && claude.Windows[1].Remaining == 83, "Claude 주간 한도 표시");
        Check(Board(form).WindowCount == 7, "메인창에 세 서비스의 모든 한도 표시");
        Check(Status(form).Top >= BoardScroll(form).Bottom, "Claude 카드와 상태줄 겹침 없음");
        SaveImage(form, "main-claude.png");

        showClaude.SetValue(settings, false);
        Render(form);
        Check(Board(form).Services.All(service => service.Name != "Claude"), "Claude 표시를 끄면 카드에서 제외");

        showClaude.SetValue(settings, showClaudeValue);
        FormType.GetField("claudeWindows", Private)!.SetValue(form, null);
        Render(form);
        SetState(form, 2, 3);
    }

    private static void CheckGeminiRows(Form form)
    {
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var showGemini = settings.GetType().GetProperty("ShowGemini")!;
        var showGeminiValue = (bool)showGemini.GetValue(settings)!;

        SetClaudeWindows(form, 42, 17);
        SetGeminiWindows(form, 18, 34);
        showGemini.SetValue(settings, true);
        Render(form);

        var gemini = Board(form).Services.SingleOrDefault(service => service.Name == "Gemini");
        Check(gemini is { Windows.Count: 2 }, "Gemini 한도 카드 생성");
        Check(gemini!.Windows[0].Label == "5시간 한도" && gemini.Windows[0].Remaining == 82,
            "Gemini 잔여량과 한도 이름 표시");
        Check(gemini.Windows[1].Label == "주간 한도" && gemini.Windows[1].Remaining == 66, "Gemini 주간 한도 표시");
        Check(gemini.Subtitle == "Antigravity", "Gemini 카드 출처 표시");
        Check(Board(form).Services.Any(service => service.Name == "Claude"), "Gemini 표시 중에도 Claude 카드 유지");
        var rows = TaskbarRows(form).Cast<TaskbarBadge.Row>().ToArray();
        Check(rows.Any(row => row.Service == "Gemini" && row.Cells[0] is not null && row.Cells[1] is not null),
            "작업표시줄 Gemini 한도 행");
        var points = ((IEnumerable)FormType.GetMethod("CaptureHistoryPoints", Private)!
                .Invoke(form, new object[] { true, true, false, true })!)
            .Cast<UsageHistoryPoint>().ToArray();
        Check(points.Count(point => point.Service == "Gemini") == 2, "Gemini 히스토리 포인트 생성");
        SaveImage(form, "main-gemini.png");

        showGemini.SetValue(settings, false);
        Render(form);
        Check(Board(form).Services.All(service => service.Name != "Gemini"), "Gemini 표시를 끄면 카드에서 제외");

        showGemini.SetValue(settings, showGeminiValue);
        FormType.GetField("geminiWindows", Private)!.SetValue(form, null);
        FormType.GetField("claudeWindows", Private)!.SetValue(form, null);
        Render(form);
        SetState(form, 2, 3);
    }

    private static void SetGeminiWindows(Form form, int rollingUsed, int weeklyUsed)
    {
        var type = App.GetType("CodexUsageWidget.GeminiUsageWindow")!;
        var now = DateTimeOffset.UtcNow;
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
        var add = list.GetType().GetMethod("Add")!;
        add.Invoke(list, new[]
        {
            Activator.CreateInstance(type, new object[] { "rolling", "5시간 한도", rollingUsed, 300, now.AddHours(3).ToUnixTimeSeconds() })
        });
        add.Invoke(list, new[]
        {
            Activator.CreateInstance(type, new object[] { "weekly", "주간 한도", weeklyUsed, 10080, now.AddDays(4).ToUnixTimeSeconds() })
        });
        FormType.GetField("geminiWindows", Private)!.SetValue(form, list);
        FormType.GetField("geminiStale", Private)!.SetValue(form, false);
    }

    private static void CheckSparseTaskbarColumns(Form form)
    {
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, false);
        settings.GetType().GetProperty("ShowOpenCodeGo")!.SetValue(settings, true);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        void SetGo(params string[] keys)
        {
            var windows = keys.Select(key => new GoUsageWindow(key, key switch
            {
                "rolling" => "5시간 한도", "weekly" => "주간 한도", _ => "월간 한도"
            }, 10, key == "rolling" ? 300 : key == "weekly" ? 10080 : 0, now)).ToArray();
            FormType.GetField("goWindows", Private)!.SetValue(form, windows);
            Fit(form);
        }

        SetGo("rolling", "monthly");
        var only = TaskbarRows(form).Cast<TaskbarBadge.Row>().Single();
        Check(only.Cells[0] is not null && only.Cells[1] is null && only.Cells[2] is not null,
            "5시간·월간만 있을 때도 월간을 세 번째 위치에 표시");
        SetGo("weekly", "monthly");
        only = TaskbarRows(form).Cast<TaskbarBadge.Row>().Single();
        Check(only.Cells[0] is null && only.Cells[1] is not null && only.Cells[2] is not null,
            "주간·월간만 있을 때도 주간을 두 번째 위치에 표시");
        SetGo("monthly");
        var single = TaskbarRows(form).Cast<TaskbarBadge.Row>().Single();
        Check(single.Cells[2] is not null, "월간만 있을 때도 세 번째 위치 유지");
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, true);
        SetState(form, 2, 3);
    }

    private static void CheckHistoryIntegration(Form form)
    {
        SetState(form, 2, 3);
        var capture = FormType.GetMethod("CaptureHistoryPoints", Private)
            ?? throw new InvalidOperationException("CaptureHistoryPoints not found");
        var points = ((IEnumerable)capture.Invoke(form, new object[] { true, true, false, false })!).Cast<UsageHistoryPoint>().ToArray();
        Check(points.Length == 5, "Codex·Go 성공 사용량을 히스토리 포인트로 변환");
        Check(points.All(point => point.Remaining is >= 0 and <= 100), "히스토리 잔여량 범위");
        FormType.GetMethod("RecordUsageHistory", Private)!.Invoke(form, new object[] { points });
        var stored = new UsageHistoryStore(AppPaths.DataDirectory).Load(TimeSpan.FromDays(1), DateTimeOffset.Now);
        Check(stored.Count >= 5, "성공 사용량 히스토리 저장");
        Check(form.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "사용량 기록·그래프"),
            "트레이에 히스토리 진입점 표시");
    }

    private static void CheckAlertPolicyIntegration(Form form)
    {
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var policies = settings.GetType().GetProperty("AlertPolicies")!.GetValue(settings)!;
        var defaultPolicy = (AlertPolicy)policies.GetType().GetMethod("Get", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(policies, new object[] { "codex:300" })!;
        Check(defaultPolicy.WarningPercent == 30, "기본 알림 정책은 경고 30%");
        Check(form.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "알림 정책…"),
            "트레이에 알림 정책 진입점 표시");
        FormType.GetMethod("ShowAlertPolicy", Private)!.Invoke(form, null);
        Check(form.OwnedForms.OfType<AlertPolicyForm>().Any(), "알림 정책 창 열기");
        foreach (var owned in form.OwnedForms.OfType<AlertPolicyForm>()) owned.Close();
    }

    private static void CheckAlertNotificationGate()
    {
        var method = FormType.GetMethod("ShouldShowUsageAlerts", Private)
            ?? throw new InvalidOperationException("ShouldShowUsageAlerts not found");
        Check(!(bool)method.Invoke(null, new object[] { false, 1 })!, "설정 저장 실패 시 사용량 알림 전송 억제");
        Check((bool)method.Invoke(null, new object[] { true, 1 })!, "설정 저장 성공 시 사용량 알림 전송");
        Check(!(bool)method.Invoke(null, new object[] { true, 0 })!, "전송할 사용량 알림이 없으면 표시하지 않음");
    }

    private static void CheckDiagnosticsIntegration(Form form)
    {
        Check(form.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Any(item => item.Text == "성능 진단…"),
            "트레이에 성능 진단 진입점 표시");
        FormType.GetMethod("ShowDiagnostics", Private)!.Invoke(form, null);
        Check(form.OwnedForms.OfType<DiagnosticsForm>().Any(), "성능 진단 창 열기");
        foreach (var owned in form.OwnedForms.OfType<DiagnosticsForm>()) owned.Close();
    }

    private static void CheckPickerDrag(Form picker, FlowLayoutPanel layout)
    {
        var header = layout.Controls.OfType<Panel>().First();
        var title = header.Controls.OfType<Label>().Single(label => label.Text == "위젯 설정");
        var mover = new FakeWindowMover();
        var previous = WidgetFormStyle.WindowMover;
        try
        {
            WidgetFormStyle.WindowMover = mover;
            RaiseMouseDown(header, MouseButtons.Left);
            RaiseMouseDown(title, MouseButtons.Left);
            RaiseMouseDown(layout, MouseButtons.Left);
            Check(mover.Handles.Count == 3 && mover.Handles.All(handle => handle == picker.Handle),
                "실제 위젯 설정 창 헤더·제목·상단 여백이 설정 창으로 이동 요청");
        }
        finally
        {
            WidgetFormStyle.WindowMover = previous;
        }
    }

    private static void CheckServiceAvailability(Form form)
    {
        var availability = FormType.GetMethod("ServiceAvailability", Private)!.Invoke(form, null)!;
        bool Item(int index) => (bool)availability.GetType().GetField($"Item{index}")!.GetValue(availability)!;
        var codexAvailable = Item(1);
        var claudeAvailable = Item(2);
        var goAvailable = Item(3);
        var geminiAvailable = Item(4);

        var services = form.ContextMenuStrip!.Items.OfType<ToolStripMenuItem>()
            .Single(item => item.Text == "표시 서비스");
        var items = services.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Check(items[0].Enabled == codexAvailable
            && items[0].Text == (codexAvailable ? "Codex" : "Codex (CLI 설치 필요)"), "트레이 Codex 메뉴 설치 여부 반영");
        Check(items[1].Enabled == claudeAvailable
            && items[1].Text == (claudeAvailable ? "Claude" : "Claude (CLI 설치 필요)"), "트레이 Claude 메뉴 설치 여부 반영");
        Check(items[2].Enabled == goAvailable
            && items[2].Text == (goAvailable ? "OpenCode Go" : "OpenCode Go (API 키 필요)"), "트레이 Go 메뉴 API 키 여부 반영");
        Check(items[3].Enabled == geminiAvailable
            && items[3].Text == (geminiAvailable ? "Gemini" : "Gemini (CLI 설치 필요)"), "트레이 Gemini 메뉴 설치 여부 반영");

        var pickerType = FormType.GetNestedType("OpacityPicker", BindingFlags.NonPublic)!;
        object[] PickerArgs(bool available) => new object[]
        {
            0.8, (Action<double>)(_ => { }), false, (Action<bool>)(_ => { }),
            true, (Action<bool>)(_ => { }),
            true, (Action<bool>)(_ => { }),
            true, (Action<bool>)(_ => { }),
            (Func<string, Task<string?>>)(_ => Task.FromResult<string?>(null)),
            (Func<string?>)(() => null),
            "상태",
            true, (Action<bool>)(_ => { }),
            available, available, available,
            true, (Action<bool>)(_ => { }), available
        };

        using (var picker = (Form)Activator.CreateInstance(pickerType, PickerArgs(false))!)
        {
            picker.Show(form);
            Application.DoEvents();
            var layout = picker.Controls.OfType<FlowLayoutPanel>().Single();
            var codex = layout.Controls.OfType<CheckBox>().Single(check => check.Text.StartsWith("Codex", StringComparison.Ordinal));
            var claude = layout.Controls.OfType<CheckBox>().Single(check => check.Text.StartsWith("Claude", StringComparison.Ordinal));
            var go = layout.Controls.OfType<CheckBox>().Single(check => check.Text.StartsWith("OpenCode Go", StringComparison.Ordinal));
            var gemini = layout.Controls.OfType<CheckBox>().Single(check => check.Text.StartsWith("Gemini", StringComparison.Ordinal));
            Check(!codex.Enabled && codex.Text.Contains("CLI 설치 필요", StringComparison.Ordinal), "설정 Codex CLI 없을 때 비활성화");
            Check(!claude.Enabled && claude.Text.Contains("CLI 설치 필요", StringComparison.Ordinal), "설정 Claude CLI 없을 때 비활성화");
            Check(!go.Enabled && go.Text.Contains("API 키 필요", StringComparison.Ordinal), "설정 Go 키 없을 때 비활성화");
            Check(!gemini.Enabled && gemini.Text.Contains("CLI 설치 필요", StringComparison.Ordinal), "설정 Gemini CLI 없을 때 비활성화");
            picker.Close();
        }

        using (var picker = (Form)Activator.CreateInstance(pickerType, PickerArgs(true))!)
        {
            picker.Show(form);
            Application.DoEvents();
            var layout = picker.Controls.OfType<FlowLayoutPanel>().Single();
            var codex = layout.Controls.OfType<CheckBox>().Single(check => check.Text == "Codex");
            var claude = layout.Controls.OfType<CheckBox>().Single(check => check.Text == "Claude");
            var go = layout.Controls.OfType<CheckBox>().Single(check => check.Text == "OpenCode Go");
            var gemini = layout.Controls.OfType<CheckBox>().Single(check => check.Text == "Gemini");
            Check(codex.Enabled && claude.Enabled && go.Enabled && gemini.Enabled, "설치·키가 있으면 서비스 선택 가능");
            picker.Close();
        }
    }

    private static void CheckPicker(Form owner, int dpi)
    {
        var type = FormType.GetNestedType("OpacityPicker", BindingFlags.NonPublic)!;
        foreach (var fontScale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var toggled = false;
            var alwaysOnTop = true;
            var codexEnabled = true;
            var goEnabled = true;
            var claudeEnabled = true;
            var geminiEnabled = true;
            var cleared = false;
            using var picker = (Form)Activator.CreateInstance(type, new object[]
            {
                0.8, (Action<double>)(_ => { }), false, (Action<bool>)(value => toggled = value),
                true, (Action<bool>)(value => alwaysOnTop = value),
                true, (Action<bool>)(value => codexEnabled = value),
                true, (Action<bool>)(value => goEnabled = value),
                (Func<string, Task<string?>>)(_ => Task.FromResult<string?>(null)),
                (Func<string?>)(() => { cleared = true; return null; }),
                "키 없음 · OpenCode Go 숨김",
                true, (Action<bool>)(value => claudeEnabled = value),
                true, true, true,
                true, (Action<bool>)(value => geminiEnabled = value), true
            })!;
            picker.Location = new Point(owner.Left, owner.Top);
            picker.Show(owner);
            Application.DoEvents();
            var layout = picker.Controls.OfType<FlowLayoutPanel>().Single();
            if (fontScale == 1f) CheckPickerDrag(picker, layout);
            var fonts = new List<Font>();
            try
            {
                foreach (Control child in layout.Controls)
                {
                    var font = new Font(child.Font.FontFamily, child.Font.Size * fontScale, child.Font.Style);
                    fonts.Add(font);
                    child.Font = font;
                }
                picker.PerformLayout();
                layout.PerformLayout();
                var children = layout.Controls.Cast<Control>().ToArray();
                foreach (var child in children)
                    Check(layout.ClientRectangle.Contains(child.Bounds), "설정 항목이 창 내부에 표시");
                for (var index = 1; index < children.Length; index++)
                    Check(children[index - 1].Bottom <= children[index].Top, "설정 항목 겹침 없음");

                var slider = layout.Controls.OfType<TrackBar>().Single();
                var startup = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "윈도우 시작 시 자동 실행");
                var topMost = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "항상 위");
                var codex = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "Codex");
                var claude = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "Claude");
                var go = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "OpenCode Go");
                var gemini = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "Gemini");
                var keyBox = layout.Controls.OfType<TextBox>().Single();
                var keyButtons = layout.Controls.OfType<FlowLayoutPanel>().Single(panel => panel != layout);
                Check(slider.Bottom + slider.Margin.Bottom <= topMost.Top && topMost.Bottom + topMost.Margin.Bottom <= startup.Top,
                    "슬라이더와 체크박스 겹침 없음");
                foreach (var checkbox in new[] { startup, topMost, codex, claude, go, gemini })
                {
                    var preferred = checkbox.GetPreferredSize(Size.Empty);
                    Check(checkbox.Width >= preferred.Width && checkbox.Height >= preferred.Height, "체크박스 문구·높이 확보");
                }
                Check(keyBox.Width >= 200 && keyBox.UseSystemPasswordChar, "API 키 입력란 크기와 마스킹");
                Check(keyButtons.Controls.OfType<Button>().Count() == 2, "API 키 저장·삭제 버튼");
                Check(layout.Controls.OfType<Label>().Any(label => label.Text.Contains("키 없음")), "API 키 상태 문구 표시");
                Check(layout.Controls.OfType<Label>().Single(label => label.Text == "투명도  80%").Height
                    >= layout.Controls.OfType<Label>().Single(label => label.Text == "투명도  80%").PreferredHeight, "투명도 문구 높이 확보");

                startup.Checked = true;
                Check(toggled, "자동 실행 체크 이벤트 유지");
                topMost.Checked = false;
                Check(!alwaysOnTop && !picker.TopMost, "항상 위 해제 즉시 적용");
                topMost.Checked = true;
                Check(alwaysOnTop && picker.TopMost, "항상 위 선택 즉시 적용");
                go.Checked = false;
                Check(!goEnabled, "서비스 표시 체크 이벤트 유지");
                go.Checked = true;
                Check(goEnabled, "서비스 표시 다시 켜기");
                claude.Checked = false;
                Check(!claudeEnabled, "Claude 표시 체크 이벤트 유지");
                claude.Checked = true;
                gemini.Checked = false;
                Check(!geminiEnabled, "Gemini 표시 체크 이벤트 유지");
                gemini.Checked = true;
                codex.Checked = false;
                Check(!codexEnabled, "Codex 표시 체크 이벤트 유지");
                codex.Checked = true;
                keyButtons.Controls.OfType<Button>().Single(button => button.Text == "키 지우기").PerformClick();
                Check(cleared, "API 키 지우기 실행");
                Check(picker.Region is { } region && !region.IsVisible(0, 0) && region.IsVisible(picker.ClientSize.Width / 2, picker.ClientSize.Height / 2), "설정 창 둥근 모서리와 클릭 영역");
                SaveImage(picker, $"picker-{dpi}-{fontScale}.png");
            }
            finally
            {
                picker.Close();
                foreach (var font in fonts) font.Dispose();
            }
        }
    }

    private static void CheckWindowDragBehavior()
    {
        using var form = new Form { ShowInTaskbar = false };
        var closed = 0;
        var header = WidgetFormStyle.CreateHeader("이동 테스트", 240, () => closed++);
        form.Controls.Add(header);
        form.Show();
        Application.DoEvents();
        var heading = header.Controls.OfType<Label>().Single(label => label.Text == "이동 테스트");
        var close = header.Controls.OfType<Button>().Single();
        var mover = new FakeWindowMover();
        var previous = WidgetFormStyle.WindowMover;
        try
        {
            WidgetFormStyle.WindowMover = mover;
            RaiseMouseDown(header, MouseButtons.Left);
            RaiseMouseDown(heading, MouseButtons.Left);
            Check(mover.Handles.Count == 2 && mover.Handles.All(handle => handle == form.Handle),
                "헤더·제목 왼쪽 클릭이 속한 창으로 이동 요청");
            RaiseMouseDown(header, MouseButtons.Right);
            RaiseMouseDown(heading, MouseButtons.Right);
            close.PerformClick();
            Check(mover.Handles.Count == 2 && closed == 1, "오른쪽 클릭·닫기 버튼은 이동 요청하지 않음");
            mover.Handles.Clear();
            var settingsHeader = new DraggablePanel();
            var settingsTitle = new DraggableLabel();
            WidgetFormStyle.EnableDrag(settingsHeader, settingsTitle);
            settingsHeader.Controls.Add(settingsTitle);
            form.Controls.Add(settingsHeader);
            RaiseMouseDown(settingsHeader, MouseButtons.Left);
            RaiseMouseDown(settingsTitle, MouseButtons.Left);
            Check(mover.Handles.Count == 2 && mover.Handles.All(handle => handle == form.Handle),
                "위젯 설정 공통 이동 연결이 실제 창으로 요청");
        }
        finally
        {
            WidgetFormStyle.WindowMover = previous;
        }
    }

    private static void RaiseMouseDown(Control control, MouseButtons button)
    {
        var method = control.GetType().GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic);
        method!.Invoke(control, new object[] { new MouseEventArgs(button, 1, 0, 0, 0) });
    }

    private sealed class FakeWindowMover : IWindowMover
    {
        internal List<IntPtr> Handles { get; } = new();
        public bool Move(IntPtr handle) { Handles.Add(handle); return true; }
    }

    private static void CheckDirectDispose()
    {
        var form = (Form)Activator.CreateInstance(FormType, true)!;
        form.Dispose();
        Check(!Field<NotifyIcon>(form, "tray").Visible, "직접 Dispose 시 트레이 아이콘 정리");
    }

    private static void CheckNullSettingsNormalized(string settingsPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, "{\"Alerts\":null,\"AlertPolicies\":null,\"QuietHours\":null,\"TiboAlertKeys\":null}");
        var settings = FormType.GetMethod("LoadSettings", Private)!.Invoke(null, null)!;
        foreach (var name in new[] { "Alerts", "AlertPolicies", "QuietHours", "TiboAlertKeys", "PaceAlerts" })
            Check(settings.GetType().GetProperty(name)!.GetValue(settings) is not null, $"{name} null 기본값 정규화");
    }

    private static void CheckCorruptSettingsIsolated(string settingsPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, "{broken");
        FormType.GetMethod("LoadSettings", Private)!.Invoke(null, null);
        var quarantine = Directory.EnumerateFiles(Path.GetDirectoryName(settingsPath)!, "settings.corrupt-*.json").Single();
        Check(File.ReadAllText(quarantine) == "{broken", "손상된 설정은 원본을 보존하고 격리");
        Check(!File.Exists(settingsPath), "손상된 설정을 기본값으로 덮어쓰지 않음");
    }

    private static void CheckAppearance(Form form, string settingsPath)
    {
        var settingsType = FormType.GetNestedType("WidgetSettings", BindingFlags.NonPublic)!;
        var oldSettings = System.Text.Json.JsonSerializer.Deserialize(
            "{\"Opacity\":0.8,\"Alerts\":{\"300\":{\"ResetsAt\":1,\"Level\":2}}}", settingsType)!;
        Check((bool)settingsType.GetProperty("AlwaysOnTop")!.GetValue(oldSettings)!, "기존 설정에는 항상 위 기본값 유지");
        Check((bool)settingsType.GetProperty("ShowCodex")!.GetValue(oldSettings)!, "기존 설정에는 Codex 표시 기본값 유지");
        Check((bool)settingsType.GetProperty("ShowClaude")!.GetValue(oldSettings)!, "기존 설정에는 Claude 표시 기본값 유지");
        Check((bool)settingsType.GetProperty("ShowOpenCodeGo")!.GetValue(oldSettings)!, "기존 설정에는 OpenCode Go 표시 기본값 유지");
        Check((bool)settingsType.GetProperty("ShowGemini")!.GetValue(oldSettings)!, "기존 설정에는 Gemini 표시 기본값 유지");
        Check(settingsType.GetProperty("OpenCodeGoKey")!.GetValue(oldSettings) is null, "기존 설정에는 API 키 없음");
        Check(form.Region is { } region && !region.IsVisible(0, 0) && region.IsVisible(form.ClientSize.Width / 2, form.ClientSize.Height / 2), "메인 창 둥근 모서리와 클릭 영역");
        var header = form.Controls.OfType<Panel>().First();
        var settingsButton = header.Controls.OfType<Button>().Single(button => button.AccessibleName == "위젯 설정");
        Check(settingsButton.Text.Length == 0, "설정 버튼은 글자 대신 아이콘으로 표시");
        Check(form.BackColor.GetBrightness() > 0.8 && Board(form).Width > 0 && Status(form).ForeColor.GetBrightness() < 0.5, "밝은 배경과 짙은 글자 색상");
        var previous = form.TopMost;
        FormType.GetMethod("ShowOpacityPicker", Private)!.Invoke(form, null);
        var pickerType = FormType.GetNestedType("OpacityPicker", BindingFlags.NonPublic)!;
        using var picker = form.OwnedForms.Single(ownedForm => ownedForm.GetType() == pickerType);
        var check = picker.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<CheckBox>().Single(control => control.Text == "항상 위");
        check.Checked = true;
        check.Checked = false;
        Check(!form.TopMost && !picker.TopMost, "체크박스로 메인 창과 설정 창 최상위 해제");
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(settingsPath)))
            Check(!json.RootElement.GetProperty("AlwaysOnTop").GetBoolean(), "항상 위 해제 상태 저장");
        using (var restored = (Form)Activator.CreateInstance(FormType, true)!)
            Check(!restored.TopMost, "재실행 시 항상 위 해제 복원");
        check.Checked = true;
        Check(form.TopMost && picker.TopMost, "체크박스로 두 창 최상위 적용");
        using (var restored = (Form)Activator.CreateInstance(FormType, true)!)
            Check(restored.TopMost, "재실행 시 항상 위 선택 복원");
        check.Checked = previous;
        var owned = form.OwnedForms.Length;
        FormType.GetMethod("ShowOpacityPicker", Private)!.Invoke(form, null);
        Check(form.OwnedForms.Length == owned, "설정 창 중복 열기 방지");
        Check(ReferenceEquals(form.OwnedForms.Single(ownedForm => ownedForm.GetType() == pickerType), picker),
            "중복 요청 시 기존 설정 창 유지");
        picker.Close();
    }

    private static UsageBoard Board(Form form) => Field<UsageBoard>(form, "board");
    private static Panel BoardScroll(Form form) => Field<Panel>(form, "boardScroll");
    private static Label Status(Form form) => Field<Label>(form, "status");
    private static T Field<T>(Form form, string name) => (T)FormType.GetField(name, Private)!.GetValue(form)!;
    private static void Fit(Form form) => FormType.GetMethod("FitUsageLayout", Private)!.Invoke(form, null);

    private static void SaveImage(Form form, string name)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine("obj/layout-verification", name));
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
    }
}
