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
            CheckTrayIcon(form);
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
                    var primary = ResetLabel(form, "codexPrimary");
                    var secondary = ResetLabel(form, "codexSecondary");
                    var goMonthly = ResetLabel(form, "goMonthly");
                    var original = (Font)primary.Font.Clone();
                    retainedFonts.Add(original);
                    var fonts = new List<Font>();
                    try
                    {
                        foreach (var fontScale in new[] { 1f, 1.25f, 1.5f, 2f })
                        {
                            var font = new Font(original.FontFamily, original.Size * fontScale, original.Style);
                            fonts.Add(font);
                            foreach (var label in new[] { primary, secondary, goMonthly }) label.Font = font;
                            foreach (var label in new[] { primary, secondary, goMonthly })
                                label.Text = "12/31 23:59 (999일 23시간 남음)";
                            Fit(form);
                            CheckRows(form);
                            foreach (var label in new[] { primary, secondary, goMonthly }.Where(label => label.Visible))
                                CheckText(form, label);
                            Check(Status(form).Top >= LastReset(form).Bottom, "초기화 문구와 상태줄 겹침 없음");
                        }
                    }
                    finally
                    {
                        primary.Font = secondary.Font = goMonthly.Font = original;
                        foreach (var font in fonts) font.Dispose();
                    }
                    SetState(form, codexRows, goRows);
                    Field<Label>(form, "status").Text = "3분마다 갱신 · 12:30";
                    Fit(form);
                    SaveImage(form, $"main-{dpi}-{codexRows}-{goRows}.png");
                }
                CheckGoHidden(form);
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
        FormType.GetMethod("RenderCodex", Private)!.Invoke(form, null);
        FormType.GetMethod("RenderGo", Private)!.Invoke(form, null);
        Fit(form);
    }

    private static void CheckRows(Form form)
    {
        var rows = new[] { "codexPrimary", "codexSecondary", "goRolling", "goWeekly", "goMonthly" };
        foreach (var name in rows)
        {
            var row = Row(form, name);
            if (!(bool)row.GetType().GetProperty("Shown", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(row)!) continue;
            foreach (var part in new[] { "Name", "Percent", "Bar", "ResetCaption", "Reset" })
            {
                var control = (Control)row.GetType().GetProperty(part, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(row)!;
                Check(control.Width > 0 && control.Height > 0, $"{name}.{part} 크기 확보");
                Check(form.ClientRectangle.Contains(control.Bounds), $"{name}.{part} 창 내부 표시");
            }
        }
    }

    private static void CheckBadgeTime()
    {
        var method = FormType.GetMethod("BadgeResetText", Private)!;
        Check((string)method.Invoke(null, new object[] { 10080, TimeSpan.FromHours(59.5) })! == "(59시간)", "주간 초기화는 시간 단위 표시");
        Check((string)method.Invoke(null, new object[] { 300, TimeSpan.FromMinutes(245) })! == "(245분)", "5시간 초기화는 분 단위 표시");
        Check((string)method.Invoke(null, new object[] { 0, TimeSpan.FromHours(10 * 24 + 19) })! == "(10일 19시간)", "월간 초기화는 일·시간 표시");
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
        var shown = Field<HashSet<string>>(form, "paceAlertsShown");
        shown.Clear();
        var first = alertMethod.Invoke(form, new object[] { new[] { sample } });
        Check(first is not null, "주간 페이스 경고 생성");
        var key = (string)first!.GetType().GetField("Item1")!.GetValue(first)!;
        var text = (string)first.GetType().GetField("Item2")!.GetValue(first)!;
        Check(text.Contains("Codex 주간 페이스보다 21%p 빠릅니다", StringComparison.Ordinal),
            "주간 페이스 경고 문구");
        shown.Add(key);
        Check(alertMethod.Invoke(form, new object[] { new[] { sample } }) is null,
            "같은 초기화 주기에는 페이스 경고를 반복하지 않음");
        shown.Clear();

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
        Check(hiddenHeight >= visibleHeight, "숨긴 상태에서도 다섯 행 높이 유지");
        Check(form.ClientRectangle.Contains(ResetLabel(form, "goMonthly").Bounds), "숨긴 상태에서 계산한 마지막 행이 창 안에 들어감");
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

    private static void CheckGoHidden(Form form)
    {
        var settings = FormType.GetField("settings", Private)!.GetValue(form)!;
        var goSection = Field<Label>(form, "goSection");
        SetState(form, 2, 0);
        Check(!goSection.Visible && !Shown(form, "goRolling"), "키 미설정·인증 실패 시 Go 목록 숨김");

        SetState(form, 2, 3);
        Check(goSection.Visible && Shown(form, "goRolling") && Shown(form, "goMonthly"), "인증된 키의 Go 목록 표시");

        settings.GetType().GetProperty("ShowOpenCodeGo")!.SetValue(settings, false);
        Fit(form);
        Check(!goSection.Visible && !Shown(form, "goMonthly"), "표시 서비스에서 Go를 끄면 목록 숨김");
        settings.GetType().GetProperty("ShowOpenCodeGo")!.SetValue(settings, true);

        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, false);
        SetState(form, 2, 3);
        Fit(form);
        Check(!Field<Label>(form, "codexSection").Visible && goSection.Visible, "Codex만 끄면 Go 목록은 유지");
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, true);
        Fit(form);

        SetState(form, 2, 3);
        var rows = TaskbarRows(form);
        Check(rows.Count == 2 && Service(rows[0]) == "Codex" && Service(rows[1]) == "Go", "작업표시줄에 Codex·Go 두 줄");
        settings.GetType().GetProperty("ShowOpenCodeGo")!.SetValue(settings, false);
        Fit(form);
        rows = TaskbarRows(form);
        Check(rows.Count == 2 && Service(rows[0]) == "Codex" && Service(rows[1]) == string.Empty, "Go를 끄면 Codex를 두 줄로 표시");
        var split = (TaskbarBadge.Row)rows[1];
        Check(split.Cells[0] is null && split.Cells[1] is not null, "두 번째 줄에서도 주간 열 위치 유지");
        settings.GetType().GetProperty("ShowOpenCodeGo")!.SetValue(settings, true);
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, false);
        Fit(form);
        rows = TaskbarRows(form);
        Check(rows.Count == 2 && Service(rows[0]) == "Go" && Service(rows[1]) == string.Empty, "Codex를 끄면 Go를 두 줄로 표시");
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, true);
        Fit(form);
    }

    private static List<object> TaskbarRows(Form form)
        => ((IEnumerable)FormType.GetMethod("TaskbarRows", Private)!.Invoke(form, null)!).Cast<object>().ToList();
    private static string Service(object row) => (string)row.GetType().GetProperty("Service")!.GetValue(row)!;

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
        var split = TaskbarRows(form).Cast<TaskbarBadge.Row>().ToArray();
        Check(split.Length == 2 && split[0].Cells[0] is not null && split[1].Cells[1] is null && split[1].Cells[2] is not null,
            "5시간·월간만 있을 때도 월간을 세 번째 열에 표시");
        SetGo("weekly", "monthly");
        split = TaskbarRows(form).Cast<TaskbarBadge.Row>().ToArray();
        Check(split.Length == 2 && split[0].Cells[1] is not null && split[1].Cells[1] is null && split[1].Cells[2] is not null,
            "주간·월간만 있을 때도 주간을 두 번째 열에 표시");
        SetGo("monthly");
        var single = TaskbarRows(form).Cast<TaskbarBadge.Row>().Single();
        Check(single.Cells[2] is not null, "월간만 있을 때도 세 번째 열 위치 유지");
        settings.GetType().GetProperty("ShowCodex")!.SetValue(settings, true);
        SetState(form, 2, 3);
    }

    private static void CheckHistoryIntegration(Form form)
    {
        SetState(form, 2, 3);
        var capture = FormType.GetMethod("CaptureHistoryPoints", Private)
            ?? throw new InvalidOperationException("CaptureHistoryPoints not found");
        var points = ((IEnumerable)capture.Invoke(form, new object[] { true, true })!).Cast<UsageHistoryPoint>().ToArray();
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

    private static void CheckPicker(Form owner, int dpi)
    {
        var type = FormType.GetNestedType("OpacityPicker", BindingFlags.NonPublic)!;
        foreach (var fontScale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var toggled = false;
            var alwaysOnTop = true;
            var codexEnabled = true;
            var goEnabled = true;
            var cleared = false;
            using var picker = (Form)Activator.CreateInstance(type, new object[]
            {
                0.8, (Action<double>)(_ => { }), false, (Action<bool>)(value => toggled = value),
                true, (Action<bool>)(value => alwaysOnTop = value),
                true, (Action<bool>)(value => codexEnabled = value),
                true, (Action<bool>)(value => goEnabled = value),
                (Func<string, Task<string?>>)(_ => Task.FromResult<string?>(null)),
                (Func<string?>)(() => { cleared = true; return null; }),
                "키 없음 · OpenCode Go 숨김"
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
                var go = layout.Controls.OfType<CheckBox>().Single(control => control.Text == "OpenCode Go");
                var keyBox = layout.Controls.OfType<TextBox>().Single();
                var keyButtons = layout.Controls.OfType<FlowLayoutPanel>().Single(panel => panel != layout);
                Check(slider.Bottom + slider.Margin.Bottom <= topMost.Top && topMost.Bottom + topMost.Margin.Bottom <= startup.Top,
                    "슬라이더와 체크박스 겹침 없음");
                foreach (var checkbox in new[] { startup, topMost, codex, go })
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
        foreach (var name in new[] { "Alerts", "AlertPolicies", "QuietHours", "TiboAlertKeys" })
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
        Check((bool)settingsType.GetProperty("ShowOpenCodeGo")!.GetValue(oldSettings)!, "기존 설정에는 OpenCode Go 표시 기본값 유지");
        Check(settingsType.GetProperty("OpenCodeGoKey")!.GetValue(oldSettings) is null, "기존 설정에는 API 키 없음");
        Check(form.Region is { } region && !region.IsVisible(0, 0) && region.IsVisible(form.ClientSize.Width / 2, form.ClientSize.Height / 2), "메인 창 둥근 모서리와 클릭 영역");
        Check(form.BackColor.GetBrightness() > 0.8 && NameLabel(form, "codexPrimary").ForeColor.GetBrightness() < 0.5, "밝은 배경과 짙은 글자 색상");
        var previous = form.TopMost;
        FormType.GetMethod("ShowOpacityPicker", Private)!.Invoke(form, null);
        using var picker = form.OwnedForms.Single();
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
        Check(ReferenceEquals(form.OwnedForms.Single(), picker), "중복 요청 시 기존 설정 창 유지");
        picker.Close();
    }

    private static object Row(Form form, string name) => FormType.GetField(name, Private)!.GetValue(form)!;
    private static Label NameLabel(Form form, string row) => Part<Label>(Row(form, row), "Name");
    private static Label ResetLabel(Form form, string row) => Part<Label>(Row(form, row), "Reset");
    private static bool Shown(Form form, string row) => (bool)Row(form, row).GetType()
        .GetProperty("Shown", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Row(form, row))!;
    private static T Part<T>(object row, string name) => (T)row.GetType()
        .GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(row)!;
    private static Label Status(Form form) => Field<Label>(form, "status");
    private static Label LastReset(Form form) => new[] { "goMonthly", "goWeekly", "goRolling", "codexSecondary", "codexPrimary" }
        .Select(name => ResetLabel(form, name)).First(label => label.Visible);
    private static T Field<T>(Form form, string name) => (T)FormType.GetField(name, Private)!.GetValue(form)!;
    private static void Fit(Form form) => FormType.GetMethod("FitUsageLayout", Private)!.Invoke(form, null);

    private static void CheckText(Form form, Label label)
    {
        var preferred = label.GetPreferredSize(Size.Empty);
        Check(label.Width >= preferred.Width && label.Height >= preferred.Height, "초기화 문구 전체 크기 확보");
        Check(form.ClientRectangle.Contains(label.Bounds), "초기화 문구 끝부분이 창 내부에 표시");
    }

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
