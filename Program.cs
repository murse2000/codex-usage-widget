using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexUsageWidget;

internal static class Program
{
    /// <summary>이미 실행 중인 위젯에 창 표시를 요청하는 메시지. 창 제목에 의존하지 않도록 등록 메시지를 쓴다.</summary>
    internal static readonly int ShowWindowMessage = RegisterShowWindowMessage();

    [STAThread]
    private static void Main()
    {
        // 같은 사용자 세션에서 위젯은 하나만 실행한다. 두 번째 실행은 기존 창을 띄우고 끝난다.
        Mutex? mutex = null;
        var owned = true;
        try
        {
            mutex = new Mutex(false, @"Local\CodexUsageWidget");
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            // 잠금을 만들 수 없으면 중복 실행 차단만 포기하고 정상 실행한다.
            owned = true;
        }
        if (!owned)
        {
            ActivateExisting();
            mutex?.Dispose();
            return;
        }
        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new UsageForm());
        }
        finally
        {
            try { mutex?.ReleaseMutex(); }
            catch (ApplicationException) { }
            mutex?.Dispose();
        }
    }

    private static int RegisterShowWindowMessage()
    {
        var message = Native.RegisterWindowMessage("CodexUsageWidget.ShowWindow");
        return message != 0 ? (int)message : 0x8001;
    }

    private static void ActivateExisting()
    {
        // 등록 메시지를 최상위 창에 알린다. 우리 위젯만 처리하므로 제목이 바뀌어도 동작한다.
        Native.SendNotifyMessage(new IntPtr(0xFFFF), ShowWindowMessage, IntPtr.Zero, IntPtr.Zero);
    }

    private static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string message);
        [DllImport("user32.dll")] internal static extern bool SendNotifyMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }
}

internal sealed class UsageForm : GlassForm
{
    private static readonly Color Muted = Color.FromArgb(89, 108, 134);
    private static readonly Color TextColor = Color.FromArgb(31, 45, 67);
    private static readonly Color Accent = Color.FromArgb(18, 137, 105);
    private static readonly Color BrandColor = Color.FromArgb(53, 102, 195);
    private static readonly Color ClaudeColor = Color.FromArgb(217, 119, 87);
    private static readonly Color GeminiColor = Color.FromArgb(124, 92, 240);
    private const int SectionTop = 31;
    private readonly IconButton refreshButton = new(IconButton.Icon.Refresh);
    private readonly UsageBoard board = new();
    private readonly Panel boardScroll = new();
    private readonly Label status = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 180_000 };
    private readonly System.Windows.Forms.Timer tiboTimer = new() { Interval = 120_000 };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 21_600_000 };
    private readonly ToolStripMenuItem updateStatus = new($"현재 v{AppUpdate.CurrentVersion.ToString(3)}") { Enabled = false };
    private readonly ToolStripMenuItem updateCheck = new("업데이트 확인");
    private readonly HttpClient tiboClient = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 262144 };
    private readonly HttpClient goClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = OpenCodeGoUsage.MaximumResponseSize };
    private readonly HttpClient claudeClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = ClaudeUsage.MaximumResponseSize };
    private readonly ToolStripMenuItem tiboStatus = new("아직 확인하지 않음") { Enabled = false };
    private readonly ToolStripMenuItem tiboOriginal = new("최근 예고·관찰 X 원문") { Enabled = false };
    private readonly NotifyIcon tray = new() { Text = "Codex 사용량" };
    private readonly Label forecast = new();
    private Icon? trayUsageIcon;
    private string? lastTrayIconKey;
    private readonly TaskbarBadge taskbarBadge;
    private readonly WidgetSettings settings = LoadSettings();
    private readonly UsageHistoryStore usageHistory = new();
    private readonly PerformanceDiagnostics diagnostics = new();
    private readonly FlowDeckService flowDeck;
    private ToolStripMenuItem? flowDeckEnabledItem;
    private ToolStripMenuItem? flowDeckStatusItem;
    private bool updatingFlowDeckMenu;
    private static readonly string SettingsPath = AppPaths.SettingsPath;
    private string? goApiKey;
    private long goKeyGeneration;
    private Process? codexProcess;
    private int codexRequestId;
    private IReadOnlyList<GoUsageWindow>? goWindows;
    private UsageSnapshot? codexUsage;
    private IReadOnlyList<ClaudeUsageWindow>? claudeWindows;
    private IReadOnlyList<GeminiUsageWindow>? geminiWindows;
    private bool codexStale;
    private bool goStale;
    private bool goAuthFailed;
    private bool goRateLimited;
    private bool claudeStale;
    private bool claudeAuthFailed;
    private bool claudeNotConfigured;
    private bool claudeRateLimited;
    private bool geminiStale;
    private bool geminiAuthFailed;
    private bool geminiNotConfigured;
    private bool geminiRateLimited;
    private bool historySaveFailed;
    private volatile bool closing;
    private bool resourcesDisposed;
    private bool refreshing;
    private bool checkingTibo;
    private DateTimeOffset nextTiboCheck;
    private TiboNotice? tiboNotice;
    private bool checkingUpdate;

    public UsageForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Codex Usage";
        Icon = LoadIcon();
        tray.Icon = Icon;
        tray.Visible = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = settings.AlwaysOnTop;
        ShowInTaskbar = false;
        ClientSize = new Size(252, 158);
        ForeColor = TextColor;
        goApiKey = SecretStore.Unprotect(settings.OpenCodeGoKey);
        flowDeck = new FlowDeckService(() => settings.FlowDeck);
        flowDeck.StatusChanged += OnFlowDeckStatusChanged;
        BuildUi();
        ResumeLayout(true);
        BuildTrayMenu();
        taskbarBadge = new TaskbarBadge(tray.ContextMenuStrip!, () => { if (!IsDisposed) BeginInvoke((Action)ShowWidget); });
        Opacity = Math.Clamp(settings.Opacity, 0.45, 1);
        RestorePosition();
        ResizeEnd += (_, _) => SavePosition();
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;
        DpiChanged += (_, _) => { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)FitUsageLayout); };
        timer.Tick += async (_, _) => await RefreshUsageAsync();
        tiboTimer.Tick += async (_, _) => await RefreshTiboAsync();
        Shown += async (_, _) => await RefreshUsageAsync();
        Shown += (_, _) => taskbarBadge.Start();
        Shown += async (_, _) => await RefreshTiboAsync();
        Shown += async (_, _) => await CheckUpdateAsync(false);
        Shown += async (_, _) => await ApplyFlowDeckSettingsAsync();
        updateTimer.Tick += async (_, _) => await CheckUpdateAsync(false);
        timer.Start();
        tiboTimer.Start();
        updateTimer.Start();
    }

    private void BuildUi()
    {
        var header = new Panel { Location = new Point(1, 1), Size = new Size(250, 25), BackColor = Color.Transparent };
        header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(header);
        header.MouseDown += WidgetFormStyle.DragWindow;

        var brand = new Label { Text = "사용량", Font = new Font("Segoe UI", 9, FontStyle.Bold), ForeColor = TextColor, Location = new Point(14, 2), Size = new Size(80, 19), BackColor = Color.Transparent };
        header.Controls.Add(brand);
        brand.MouseDown += WidgetFormStyle.DragWindow;

        StyleButton(refreshButton, new Point(202, 2), new Size(20, 20));
        refreshButton.Click += async (_, _) => await RefreshUsageAsync();
        header.Controls.Add(refreshButton);

        var settingsButton = new IconButton(IconButton.Icon.Settings);
        StyleButton(settingsButton, new Point(180, 2), new Size(20, 20));
        settingsButton.AccessibleName = "위젯 설정";
        settingsButton.Click += (_, _) => ShowOpacityPicker();
        header.Controls.Add(settingsButton);

        var close = new IconButton(IconButton.Icon.Close);
        StyleButton(close, new Point(225, 2), new Size(20, 20));
        close.FlatAppearance.MouseOverBackColor = Color.FromArgb(250, 218, 224);
        close.AccessibleName = "트레이로 숨기기";
        close.Click += (_, _) => Hide();
        header.Controls.Add(close);

        boardScroll.AutoScroll = true;
        boardScroll.BackColor = Color.Transparent;
        boardScroll.MouseDown += WidgetFormStyle.DragWindow;
        board.MouseDown += WidgetFormStyle.DragWindow;
        boardScroll.Controls.Add(board);
        Controls.Add(boardScroll);

        forecast.AutoSize = false;
        forecast.AutoEllipsis = false;
        forecast.TextAlign = ContentAlignment.MiddleLeft;
        forecast.Font = new Font("Segoe UI", 7.5f);
        forecast.ForeColor = Color.FromArgb(173, 109, 20);
        forecast.BackColor = Color.Transparent;
        forecast.Visible = false;
        forecast.AccessibleName = "사용량 예측";
        Controls.Add(forecast);

        status.Font = new Font("Segoe UI", 7.5f);
        status.AutoSize = true;
        status.ForeColor = Muted;
        Controls.Add(status);
        foreach (var label in Controls.OfType<Label>()) label.BackColor = Color.Transparent;
        // 헤더뿐 아니라 본문 카드·상태줄을 잡아도 창을 옮길 수 있게 한다.
        MouseDown += WidgetFormStyle.DragWindow;
        foreach (var surface in new Control[] { board, boardScroll, forecast, status })
            surface.MouseDown += WidgetFormStyle.DragWindow;
    }

    private static Icon LoadIcon()
    {
        using var stream = typeof(UsageForm).Assembly.GetManifestResourceStream("CodexUsageWidget.Widget.ico")!;
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    private void StyleButton(Button button, Point location, Size size, float fontSize = 9)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(215, 229, 248);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(197, 216, 243);
        button.Font = new Font("Segoe UI Symbol", fontSize);
        button.ForeColor = Muted;
        button.BackColor = Color.Transparent;
        button.Location = location;
        button.Size = size;
        button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
    }

    private sealed class IconButton : Button
    {
        public enum Icon { Refresh, Settings, Close }

        private readonly Icon icon;

        public IconButton(Icon icon)
        {
            this.icon = icon;
            Text = string.Empty;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var color = Enabled ? ForeColor : Muted;
            using var pen = new Pen(color, 1.7f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var centerX = ClientSize.Width / 2f;
            var centerY = ClientSize.Height / 2f;

            if (icon == Icon.Close)
            {
                e.Graphics.DrawLine(pen, centerX - 3.5f, centerY - 3.5f, centerX + 3.5f, centerY + 3.5f);
                e.Graphics.DrawLine(pen, centerX + 3.5f, centerY - 3.5f, centerX - 3.5f, centerY + 3.5f);
            }
            else if (icon == Icon.Settings)
            {
                // 톱니바퀴: 가운데 원 + 8개의 짧은 이 + 안쪽 원.
                const float radius = 3.4f;
                e.Graphics.DrawEllipse(pen, centerX - radius, centerY - radius, radius * 2, radius * 2);
                for (var step = 0; step < 8; step++)
                {
                    var angle = step * Math.PI / 4;
                    var inner = radius + 0.9f;
                    var outer = radius + 2.4f;
                    e.Graphics.DrawLine(pen,
                        centerX + (float)Math.Cos(angle) * inner, centerY + (float)Math.Sin(angle) * inner,
                        centerX + (float)Math.Cos(angle) * outer, centerY + (float)Math.Sin(angle) * outer);
                }
                e.Graphics.DrawEllipse(pen, centerX - 1.1f, centerY - 1.1f, 2.2f, 2.2f);
            }
            else
            {
                e.Graphics.DrawArc(pen, centerX - 5f, centerY - 5f, 10f, 10f, 45, 285);
                e.Graphics.DrawLine(pen, centerX + 3f, centerY - 5f, centerX + 5f, centerY - 5f);
                e.Graphics.DrawLine(pen, centerX + 5f, centerY - 5f, centerX + 5f, centerY - 3f);
            }
        }
    }

    private async Task RefreshUsageAsync()
    {
        if (refreshing || IsDisposed || closing) return;
        refreshing = true;
        refreshButton.Enabled = false;
        status.Text = "확인 중…";
        var refreshWatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var codexTask = settings.ShowCodex
                ? Task.Run(FetchCodex)
                : Task.FromResult(FetchResult<UsageSnapshot>.Empty);
            var goGeneration = Interlocked.Read(ref goKeyGeneration);
            var goTask = settings.ShowOpenCodeGo && goApiKey is { } apiKey
                ? FetchGoAsync(apiKey)
                : Task.FromResult(FetchResult<IReadOnlyList<GoUsageWindow>>.Empty);
            var claudeTask = settings.ShowClaude
                ? Task.Run(FetchClaude)
                : Task.FromResult(FetchResult<IReadOnlyList<ClaudeUsageWindow>>.Empty);
            var geminiTask = settings.ShowGemini
                ? Task.Run(FetchGemini)
                : Task.FromResult(FetchResult<IReadOnlyList<GeminiUsageWindow>>.Empty);
            await Task.WhenAll(codexTask, goTask, claudeTask, geminiTask);
            if (IsDisposed || closing) return;

            var alerts = new List<string>();
            var alertChanges = new List<AlertStateChange>();
            var codexSucceeded = settings.ShowCodex && codexTask.Result.Value is not null;
            var goSucceeded = settings.ShowOpenCodeGo && goGeneration == Interlocked.Read(ref goKeyGeneration)
                && goTask.Result.Value is not null;
            var claudeSucceeded = settings.ShowClaude && claudeTask.Result.Value is not null;
            var geminiSucceeded = settings.ShowGemini && geminiTask.Result.Value is not null;
            if (settings.ShowCodex) ApplyCodex(codexTask.Result, alerts, alertChanges);
            if (settings.ShowOpenCodeGo && goGeneration == Interlocked.Read(ref goKeyGeneration))
                ApplyGo(goTask.Result, alerts, alertChanges);
            if (settings.ShowClaude) ApplyClaude(claudeTask.Result);
            if (settings.ShowGemini) ApplyGemini(geminiTask.Result, alerts, alertChanges);
            UpdateFlowDeckUsage();
            RecordUsageHistory(CaptureHistoryPoints(codexSucceeded, goSucceeded, claudeSucceeded, geminiSucceeded));
            var forecasts = UpdateForecast();
            var paceAlert = FindPaceAlert(forecasts);
            if (paceAlert is { } pace) alerts.Add(pace.Text);
            RecordDiagnostics(refreshWatch.Elapsed, !settings.ShowCodex || codexSucceeded,
                !settings.ShowOpenCodeGo || goApiKey is null || goSucceeded);

            status.Text = StatusText();
            FitUsageLayout();
            KeepOnScreen(Screen.FromControl(this));
            var settingsSaved = AlertStateTransaction.Apply(settings.Alerts, alertChanges, SavePosition);
            if (ShouldShowUsageAlerts(settingsSaved, alerts.Count))
            {
                tray.ShowBalloonTip(10000, "사용량 알림", string.Join("\n", alerts), ToolTipIcon.Warning);
            }
            UpdateTrayText();
            taskbarBadge.Update(TaskbarRows(), AnyServiceStale());
            if (!settingsSaved)
            {
                status.Text = StatusText() + " · 설정 저장 실패";
                FitUsageLayout();
            }
        }
        catch
        {
            if (!IsDisposed)
            {
                status.Text = "갱신 실패 · " + DateTime.Now.ToString("HH:mm");
                FitUsageLayout();
            }
        }
        finally
        {
            refreshing = false;
            if (!IsDisposed) refreshButton.Enabled = true;
            // UIA COM 객체와 임시 할당은 finalizer로만 정리되므로 주기적으로 회수한다.
            CollectGarbage();
        }
    }

    private static void CollectGarbage()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        try { Native.EmptyWorkingSet(Native.GetCurrentProcess()); }
        catch (Exception) { }
    }

    private sealed class FetchResult<T>
    {
        internal FetchResult(T? value, Exception? error) { Value = value; Error = error; }
        internal T? Value { get; }
        internal Exception? Error { get; }
        internal static FetchResult<T> Empty { get; } = new(default, null);
    }

    private FetchResult<UsageSnapshot> FetchCodex()
    {
        try { return new(ReadUsage(), null); }
        catch (Exception error)
        {
            StopCodex();
            return new(default, error);
        }
    }

    private async Task<FetchResult<IReadOnlyList<GoUsageWindow>>> FetchGoAsync(string apiKey)
    {
        try { return new(await OpenCodeGoUsage.ReadAsync(goClient, apiKey).ConfigureAwait(false), null); }
        catch (Exception error) { return new(default, error); }
    }

    /// <summary>Claude Code가 저장한 OAuth 토큰을 매번 다시 읽어 사용량을 조회한다.</summary>
    private FetchResult<IReadOnlyList<ClaudeUsageWindow>> FetchClaude()
    {
        try
        {
            var credential = ClaudeCredentialStore.Read();
            var windows = ClaudeUsage.ReadAsync(claudeClient, credential.Token).GetAwaiter().GetResult();
            return new(windows, null);
        }
        catch (Exception error)
        {
            return new(default, error);
        }
    }

    private void ApplyClaude(FetchResult<IReadOnlyList<ClaudeUsageWindow>> result)
    {
        if (result.Value is { } windows)
        {
            claudeWindows = windows;
            claudeStale = claudeAuthFailed = claudeNotConfigured = claudeRateLimited = false;
        }
        else if (result.Error is ClaudeNotConfiguredException)
        {
            claudeWindows = null;
            claudeNotConfigured = true;
            claudeAuthFailed = claudeStale = claudeRateLimited = false;
        }
        else if (result.Error is ClaudeAuthException)
        {
            claudeWindows = null;
            claudeAuthFailed = true;
            claudeNotConfigured = claudeStale = claudeRateLimited = false;
        }
        else if (result.Error is ClaudeRateLimitException)
        {
            claudeStale = claudeRateLimited = true;
            claudeAuthFailed = claudeNotConfigured = false;
        }
        else if (result.Error is not null)
        {
            claudeStale = true;
            claudeAuthFailed = claudeNotConfigured = claudeRateLimited = false;
        }
        RenderBoard();
    }

    /// <summary>공식 Antigravity CLI(agy)의 usage 명령으로 Gemini 한도를 읽는다.</summary>
    private FetchResult<IReadOnlyList<GeminiUsageWindow>> FetchGemini()
    {
        try { return new(GeminiUsage.Read(), null); }
        catch (Exception error) { return new(default, error); }
    }

    private void ApplyGemini(FetchResult<IReadOnlyList<GeminiUsageWindow>> result,
        List<string> alerts, List<AlertStateChange> alertChanges)
    {
        if (result.Value is { } windows)
        {
            geminiWindows = windows;
            geminiStale = geminiAuthFailed = geminiNotConfigured = geminiRateLimited = false;
            foreach (var window in windows)
            {
                var remaining = 100 - Math.Clamp(window.UsedPercent, 0, 100);
                var threshold = EvaluateAlert(settings, $"gemini:{window.Key}", remaining, window.ResetsAt, alertChanges);
                if (threshold > 0) alerts.Add($"Gemini {window.Label} 잔여량이 {threshold}% 미만입니다. (현재 {remaining}%)");
            }
        }
        else if (result.Error is GeminiNotConfiguredException)
        {
            geminiWindows = null;
            geminiNotConfigured = true;
            geminiAuthFailed = geminiStale = geminiRateLimited = false;
        }
        else if (result.Error is GeminiAuthException)
        {
            geminiWindows = null;
            geminiAuthFailed = true;
            geminiNotConfigured = geminiStale = geminiRateLimited = false;
        }
        else if (result.Error is GeminiRateLimitException)
        {
            geminiStale = geminiRateLimited = true;
            geminiAuthFailed = geminiNotConfigured = false;
        }
        else if (result.Error is not null)
        {
            geminiStale = true;
            geminiAuthFailed = geminiNotConfigured = geminiRateLimited = false;
        }
        RenderBoard();
    }

    private bool AnyServiceStale() => codexStale || goStale || claudeStale || geminiStale;

    private void ApplyCodex(FetchResult<UsageSnapshot> result, List<string> alerts, List<AlertStateChange> alertChanges)
    {
        if (result.Value is { } usage)
        {
            codexUsage = usage;
            codexStale = false;
            foreach (var window in new[] { usage.Primary, usage.Secondary }.OfType<UsageWindow>())
            {
                var remaining = 100 - Math.Clamp(window.UsedPercent, 0, 100);
                var threshold = EvaluateAlert(settings, $"codex:{window.DurationMinutes}", remaining, window.ResetsAt, alertChanges);
                if (threshold > 0) alerts.Add($"{WindowName(window.DurationMinutes)} 잔여량이 {threshold}% 미만입니다. (현재 {remaining}%)");
            }
        }
        else if (result.Error is not null)
        {
            codexStale = true;
        }
        RenderBoard();
    }

    private void ApplyGo(FetchResult<IReadOnlyList<GoUsageWindow>> result, List<string> alerts, List<AlertStateChange> alertChanges)
    {
        if (result.Value is { } windows)
        {
            goWindows = windows;
            goStale = false;
            goAuthFailed = false;
            goRateLimited = false;
            foreach (var window in windows)
            {
                var remaining = 100 - Math.Clamp(window.UsedPercent, 0, 100);
                var threshold = EvaluateAlert(settings, $"go:{window.Key}", remaining, window.ResetsAt, alertChanges);
                if (threshold > 0) alerts.Add($"OpenCode Go {window.Label} 잔여량이 {threshold}% 미만입니다. (현재 {remaining}%)");
            }
        }
        else if (result.Error is OpenCodeGoAuthException)
        {
            // 인증되지 않은 키는 목록에 남기지 않는다.
            goWindows = null;
            goAuthFailed = true;
            goStale = false;
            goRateLimited = false;
        }
        else if (result.Error is OpenCodeGoRateLimitException)
        {
            goAuthFailed = false;
            goStale = true;
            goRateLimited = true;
        }
        else if (result.Error is not null)
        {
            goAuthFailed = false;
            goStale = true;
            goRateLimited = false;
        }
        RenderBoard();
    }

    private IReadOnlyList<UsageHistoryPoint> CaptureHistoryPoints(bool codexSucceeded, bool goSucceeded,
        bool claudeSucceeded, bool geminiSucceeded = false)
    {
        var points = new List<UsageHistoryPoint>(10);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (codexSucceeded && codexUsage is { } codex)
        {
            foreach (var window in new[] { codex.Primary, codex.Secondary }.OfType<UsageWindow>())
                points.Add(new UsageHistoryPoint(timestamp, "Codex",
                    window.DurationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture), WindowName(window.DurationMinutes),
                    100 - Math.Clamp(window.UsedPercent, 0, 100), window.ResetsAt));
        }
        if (goSucceeded && goWindows is { } go)
        {
            foreach (var window in go)
                points.Add(new UsageHistoryPoint(timestamp, "Go", window.Key, window.Label,
                    100 - Math.Clamp(window.UsedPercent, 0, 100), window.ResetsAt));
        }
        if (claudeSucceeded && claudeWindows is { } claude)
        {
            foreach (var window in claude)
                points.Add(new UsageHistoryPoint(timestamp, "Claude", window.Key, window.Label,
                    100 - Math.Clamp(window.UsedPercent, 0, 100), window.ResetsAt));
        }
        if (geminiSucceeded && geminiWindows is { } gemini)
        {
            foreach (var window in gemini)
                points.Add(new UsageHistoryPoint(timestamp, "Gemini", window.Key, window.Label,
                    100 - Math.Clamp(window.UsedPercent, 0, 100), window.ResetsAt));
        }
        return points;
    }

    private void RecordUsageHistory(IReadOnlyList<UsageHistoryPoint> points)
    {
        try
        {
            usageHistory.Record(points);
            historySaveFailed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            historySaveFailed = true;
        }
    }

    private void RecordDiagnostics(TimeSpan elapsed, bool codexOk, bool goOk)
    {
        try
        {
            int? processId = null;
            if (codexProcess is { HasExited: false }) processId = codexProcess.Id;
            diagnostics.RecordRefresh(elapsed, taskbarBadge.LastQueryMilliseconds, processId, codexOk, goOk);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private void RecordDiagnosticEvent(string kind, string message)
    {
        try { diagnostics.RecordEvent(kind, message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>메인창 카드에 표시할 서비스·한도를 모두 모은다. 순환하지 않는다.</summary>
    private IReadOnlyList<BoardService> BuildBoardServices()
    {
        var services = new List<BoardService>(4);
        if (settings.ShowCodex && codexUsage is { } usage)
        {
            var windows = new[] { usage.Primary, usage.Secondary }.OfType<UsageWindow>()
                .Select(window => new BoardWindow(WindowName(window.DurationMinutes),
                    100 - Math.Clamp(window.UsedPercent, 0, 100), window.DurationMinutes, window.ResetsAt))
                .ToArray();
            services.Add(new BoardService("ChatGPT", "Codex", BrandColor, codexStale, windows));
        }
        if (settings.ShowClaude && claudeWindows is { Count: > 0 } claude)
        {
            var windows = claude
                .Select(window => new BoardWindow(window.Label, 100 - Math.Clamp(window.UsedPercent, 0, 100),
                    window.WindowMinutes, window.ResetsAt))
                .ToArray();
            services.Add(new BoardService("Claude", "Claude Code", ClaudeColor, claudeStale, windows));
        }
        if (settings.ShowOpenCodeGo && goWindows is { Count: > 0 } go)
        {
            var windows = go
                .Select(window => new BoardWindow(window.Label, 100 - Math.Clamp(window.UsedPercent, 0, 100),
                    window.WindowMinutes, window.ResetsAt))
                .ToArray();
            services.Add(new BoardService("OpenCode Go", "Go", Accent, goStale, windows));
        }
        if (settings.ShowGemini && geminiWindows is { Count: > 0 } gemini)
        {
            var windows = gemini
                .Select(window => new BoardWindow(window.Label, 100 - Math.Clamp(window.UsedPercent, 0, 100),
                    window.WindowMinutes, window.ResetsAt))
                .ToArray();
            services.Add(new BoardService("Gemini", "Antigravity", GeminiColor, geminiStale, windows));
        }
        return services;
    }

    private void RenderBoard()
    {
        board.SetServices(BuildBoardServices());
        boardScroll.Invalidate();
    }

    private string StatusText()
    {
        if (!settings.ShowCodex && !settings.ShowClaude && !settings.ShowOpenCodeGo && !settings.ShowGemini)
            return "표시할 서비스가 없습니다 · 설정에서 선택";
        var text = "3분마다 갱신 · " + DateTime.Now.ToString("HH:mm");
        if (settings.ShowCodex && codexStale) text += " · Codex 실패";
        if (settings.ShowClaude)
        {
            if (claudeNotConfigured) text += " · Claude Code 로그인 필요";
            else if (claudeAuthFailed) text += " · Claude Code 로그인 만료";
            else if (claudeRateLimited) text += " · Claude 요청 제한";
            else if (claudeStale) text += " · Claude 조회 실패";
        }
        if (settings.ShowOpenCodeGo && goAuthFailed) text += " · Go 키 인증 실패";
        else if (settings.ShowOpenCodeGo && goRateLimited) text += " · Go 요청 제한";
        else if (settings.ShowOpenCodeGo && goStale) text += " · Go 조회 실패";
        if (settings.ShowGemini)
        {
            if (geminiNotConfigured) text += " · Antigravity CLI 설치 필요";
            else if (geminiAuthFailed) text += " · Gemini 로그인 필요";
            else if (geminiRateLimited) text += " · Gemini 요청 제한";
            else if (geminiStale) text += " · Gemini 조회 실패";
        }
        if (historySaveFailed) text += " · 기록 저장 실패";
        return text;
    }

    private void UpdateTrayText()
    {
        var parts = new List<string>();
        if (settings.ShowCodex && codexUsage is { } usage)
            parts.Add($"Codex {100 - Math.Clamp(usage.Primary.UsedPercent, 0, 100)}%");
        if (settings.ShowClaude && claudeWindows is { Count: > 0 } claude)
        {
            var lowest = claude.OrderBy(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)).First();
            parts.Add($"Claude {100 - Math.Clamp(lowest.UsedPercent, 0, 100)}%");
        }
        if (settings.ShowOpenCodeGo && goWindows is { Count: > 0 } windows)
        {
            var lowest = windows.OrderBy(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)).First();
            parts.Add($"Go {100 - Math.Clamp(lowest.UsedPercent, 0, 100)}%");
        }
        if (settings.ShowGemini && geminiWindows is { Count: > 0 } gemini)
        {
            var lowest = gemini.OrderBy(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)).First();
            parts.Add($"Gemini {100 - Math.Clamp(lowest.UsedPercent, 0, 100)}%");
        }
        tray.Text = parts.Count == 0 ? "Codex 사용량" : "Codex 사용량 · " + string.Join(" · ", parts);
        UpdateTrayIcon();
    }

    /// <summary>가장 빠듯한 잔여량 하나를 트레이 아이콘에 표시한다.</summary>
    private int? TrayRemaining()
    {
        var values = new List<int>(6);
        if (settings.ShowCodex && codexUsage is { } usage)
        {
            values.Add(100 - Math.Clamp(usage.Primary.UsedPercent, 0, 100));
            if (usage.Secondary is { } secondary)
                values.Add(100 - Math.Clamp(secondary.UsedPercent, 0, 100));
        }
        if (settings.ShowOpenCodeGo && goWindows is { Count: > 0 } windows)
            values.AddRange(windows.Select(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)));
        if (settings.ShowClaude && claudeWindows is { Count: > 0 } claude)
            values.AddRange(claude.Select(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)));
        if (settings.ShowGemini && geminiWindows is { Count: > 0 } gemini)
            values.AddRange(gemini.Select(window => 100 - Math.Clamp(window.UsedPercent, 0, 100)));
        return values.Count == 0 ? null : values.Min();
    }

    /// <summary>표시 중인 서비스가 실패했을 때만 아이콘을 회색으로 바꾼다.</summary>
    private bool TrayStale() => (settings.ShowCodex && codexStale)
        || (settings.ShowClaude && claudeStale)
        || (settings.ShowOpenCodeGo && goStale)
        || (settings.ShowGemini && geminiStale);

    private void UpdateTrayIcon()
    {
        var remaining = TrayRemaining();
        var stale = TrayStale();
        var key = remaining is null ? "none" : $"{remaining}:{stale}";
        if (key == lastTrayIconKey) return;
        Icon? next;
        try { next = remaining is null ? null : TrayUsageIcon.Create(remaining, stale); }
        catch (Exception error) when (error is ExternalException or ArgumentException or InvalidOperationException) { return; }
        lastTrayIconKey = key;
        tray.Icon = next ?? Icon;
        var previous = trayUsageIcon;
        trayUsageIcon = next;
        previous?.Dispose();
    }

    /// <summary>최근 기록으로 소진 예상과 주간 페이스를 다시 계산해 창 아래에 한 줄로 표시한다.</summary>
    private IReadOnlyList<UsageForecast> UpdateForecast()
    {
        UsageForecastSummary? summary = null;
        var forecasts = Array.Empty<UsageForecast>();
        if (!settings.ShowCodex && !settings.ShowClaude && !settings.ShowOpenCodeGo && !settings.ShowGemini)
        {
            forecast.Text = string.Empty;
            forecast.AccessibleDescription = string.Empty;
            return forecasts;
        }
        try
        {
            var now = DateTimeOffset.Now;
            var points = usageHistory.Load(TimeSpan.FromDays(8), now);
            forecasts = UsageForecastCalculator.Build(points, now)
                .Where(forecast => forecast.Service switch
                {
                    // 실제로 표시 중이고 조회가 성공한 서비스의 기록만 예측에 쓴다.
                    "Codex" => settings.ShowCodex && !codexStale && codexUsage is not null,
                    "Claude" => settings.ShowClaude && !claudeStale && claudeWindows is not null,
                    "Go" => settings.ShowOpenCodeGo && !goStale && goWindows is not null,
                    "Gemini" => settings.ShowGemini && !geminiStale && geminiWindows is not null,
                    _ => false
                })
                .ToArray();
            summary = UsageForecastCalculator.Summarize(forecasts, now);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        forecast.Text = summary?.Text ?? string.Empty;
        forecast.ForeColor = summary?.Urgent == true ? RemainingColor(5) : Color.FromArgb(173, 109, 20);
        forecast.AccessibleDescription = forecast.Text;
        return forecasts;
    }

    /// <summary>주간 페이스를 크게 벗어난 경우 리셋 주기마다 한 번만 알린다.</summary>
    private (string Key, string Text)? FindPaceAlert(IReadOnlyList<UsageForecast> forecasts)
    {
        var now = DateTimeOffset.Now;
        if (settings.QuietHours.IsQuiet(now)) return null;
        // 오래된 주기의 기록은 저장된 설정이 무한히 커지지 않도록 정리한다.
        var staleBefore = now.AddDays(-30).ToUnixTimeSeconds();
        foreach (var old in settings.PaceAlerts.Where(entry => entry.Value < staleBefore).Select(entry => entry.Key).ToArray())
            settings.PaceAlerts.Remove(old);
        foreach (var forecast in forecasts
            .Where(UsageForecastCalculator.IsPaceWarning)
            .OrderByDescending(forecast => forecast.PaceDeltaPercent))
        {
            var policyKey = forecast.Service switch
            {
                "Codex" => $"codex:{forecast.Key}",
                "Claude" => $"claude:{forecast.Key}",
                "Gemini" => $"gemini:{forecast.Key}",
                _ => $"go:{forecast.Key}"
            };
            if (!settings.AlertPolicies.Get(policyKey).Enabled) continue;
            var key = $"pace:{forecast.Service}:{forecast.Key}:{forecast.ResetsAt}";
            var storeKey = $"{forecast.Service}:{forecast.Key}";
            // 같은 초기화 주기에는 앱을 다시 시작해도 다시 알리지 않는다.
            if (forecast.ResetsAt > 0 && settings.PaceAlerts.TryGetValue(storeKey, out var alerted)
                && alerted >= forecast.ResetsAt) continue;
            if (forecast.ResetsAt > 0) settings.PaceAlerts[storeKey] = forecast.ResetsAt;
            var delta = (int)Math.Round(forecast.PaceDeltaPercent);
            return (key, $"{UsageForecastCalculator.DisplayName(forecast)} 페이스보다 {delta}%p 빠릅니다.");
        }
        return null;
    }

    /// <summary>
    /// 작업표시줄에는 서비스마다 한 줄씩, 5시간·주간·월간 순서의 열을 맞춰 표시한다.
    /// </summary>
    private IReadOnlyList<TaskbarBadge.Row> TaskbarRows()
    {
        var rows = new List<TaskbarBadge.Row>();
        if (settings.ShowCodex && codexUsage is { } usage)
        {
            rows.Add(new TaskbarBadge.Row("Codex", new[]
            {
                BadgeCell(usage.Primary),
                usage.Secondary is { } secondary ? BadgeCell(secondary) : null,
                null
            }));
        }
        if (settings.ShowClaude && claudeWindows is { Count: > 0 } claude)
        {
            rows.Add(new TaskbarBadge.Row("Claude", new[]
            {
                ClaudeBadgeCell(claude, "rolling"),
                ClaudeBadgeCell(claude, "weekly"),
                claude.Where(window => window.Key is not "rolling" and not "weekly")
                    .Select(window => (TaskbarBadge.Cell?)new TaskbarBadge.Cell(window.Label.Replace(" 한도", ""),
                        100 - Math.Clamp(window.UsedPercent, 0, 100),
                        BadgeResetText(window.WindowMinutes, ResetLeft(window.ResetsAt))))
                    .FirstOrDefault()
            }));
        }
        if (settings.ShowOpenCodeGo && goWindows is { Count: > 0 } windows)
        {
            rows.Add(new TaskbarBadge.Row("Go", new[]
            {
                GoBadgeCell(windows, "rolling"),
                GoBadgeCell(windows, "weekly"),
                GoBadgeCell(windows, "monthly")
            }));
        }
        if (settings.ShowGemini && geminiWindows is { Count: > 0 } gemini)
        {
            rows.Add(new TaskbarBadge.Row("Gemini", new[]
            {
                GeminiBadgeCell(gemini, "rolling"),
                GeminiBadgeCell(gemini, "weekly"),
                null
            }));
        }
        // 새 알약 배지는 한 서비스의 모든 한도를 한 줄에 넓게 보여주므로 행을 나누지 않는다.
        return rows;
    }

    private static TaskbarBadge.Cell BadgeCell(UsageWindow window)
        => new(WindowName(window.DurationMinutes).Replace(" 한도", ""), 100 - Math.Clamp(window.UsedPercent, 0, 100),
            BadgeResetText(window.DurationMinutes, ResetLeft(window.ResetsAt)));

    private static TaskbarBadge.Cell? GoBadgeCell(IReadOnlyList<GoUsageWindow> windows, string key)
        => windows.Where(window => window.Key == key)
            .Select(window => (TaskbarBadge.Cell?)new TaskbarBadge.Cell(window.Label.Replace(" 한도", ""),
                100 - Math.Clamp(window.UsedPercent, 0, 100),
                BadgeResetText(window.WindowMinutes, ResetLeft(window.ResetsAt))))
            .FirstOrDefault();

    private static TaskbarBadge.Cell? ClaudeBadgeCell(IReadOnlyList<ClaudeUsageWindow> windows, string key)
        => windows.Where(window => window.Key == key)
            .Select(window => (TaskbarBadge.Cell?)new TaskbarBadge.Cell(window.Label.Replace(" 한도", "").Replace(" 주간", ""),
                100 - Math.Clamp(window.UsedPercent, 0, 100),
                BadgeResetText(window.WindowMinutes, ResetLeft(window.ResetsAt))))
            .FirstOrDefault();

    private static TaskbarBadge.Cell? GeminiBadgeCell(IReadOnlyList<GeminiUsageWindow> windows, string key)
        => windows.Where(window => window.Key == key)
            .Select(window => (TaskbarBadge.Cell?)new TaskbarBadge.Cell(window.Label.Replace(" 한도", ""),
                100 - Math.Clamp(window.UsedPercent, 0, 100),
                BadgeResetText(window.WindowMinutes, ResetLeft(window.ResetsAt))))
            .FirstOrDefault();

    /// <summary>
    /// 작업표시줄에서는 초기화까지 남은 시간을 괄호로 짧게 적는다.
    /// 60분이 넘으면 시간·분으로, 24시간이 넘으면 일·시간으로 나눠 표시한다.
    /// </summary>
    private static string BadgeResetText(int windowMinutes, TimeSpan timeLeft)
    {
        if (windowMinutes == 300)
        {
            var minutes = (int)Math.Ceiling(timeLeft.TotalMinutes);
            if (minutes < 60) return $"({minutes}분)";
            return minutes % 60 == 0
                ? $"({minutes / 60}시간)"
                : $"({minutes / 60}시간 {minutes % 60}분)";
        }
        var hours = windowMinutes == 10080 || timeLeft >= TimeSpan.FromDays(1)
            ? (int)timeLeft.TotalHours
            : (int)Math.Ceiling(timeLeft.TotalHours);
        return hours < 24 ? $"({hours}시간)" : $"({hours / 24}일 {hours % 24}시간)";
    }

    private static TimeSpan ResetLeft(long resetsAt)
    {
        var left = DateTimeOffset.FromUnixTimeSeconds(resetsAt) - DateTimeOffset.Now;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    private async Task RefreshTiboAsync()
    {
        if (checkingTibo || IsDisposed || !settings.TiboAlertsEnabled || DateTimeOffset.UtcNow < nextTiboCheck) return;
        checkingTibo = true;
        nextTiboCheck = DateTimeOffset.UtcNow.AddMinutes(2);
        try
        {
            var result = await TiboResetFeed.ReadAsync(tiboClient);
            if (IsDisposed || !settings.TiboAlertsEnabled) return;
            nextTiboCheck = result.RetryAt;
            if (result.Snapshot is { } snapshot) ApplyTiboSnapshot(snapshot);
            else tiboStatus.Text = $"요청 제한 · {nextTiboCheck.LocalDateTime:HH:mm} 이후 재확인";
        }
        catch (Exception error)
        {
            if (!IsDisposed && settings.TiboAlertsEnabled)
                tiboStatus.Text = error is InvalidDataException ? error.Message : "공지 조회 실패 · 2분 후 재확인";
        }
        finally
        {
            checkingTibo = false;
            if (!IsDisposed)
            {
                tiboTimer.Stop();
                tiboTimer.Interval = (int)Math.Clamp(Math.Ceiling((nextTiboCheck - DateTimeOffset.UtcNow).TotalMilliseconds), 120_000, int.MaxValue);
                tiboTimer.Start();
            }
        }
    }

    private void ApplyTiboSnapshot(TiboSnapshot snapshot)
    {
        tiboNotice = snapshot.Notice;
        tiboOriginal.Enabled = tiboNotice is not null;
        tiboStatus.Text = (tiboNotice is null ? "등록된 예고·관찰 없음" : snapshot.ReferenceTimePassed ? "예고·관찰 기한 지남 · 원문 확인"
            : tiboNotice.IsWatch ? "리셋 가능성 관찰 · 확정 아님" : "리셋 예고 등록됨")
            + $" · 자료 {snapshot.GeneratedAt.LocalDateTime:M/d HH:mm}";
        if (!settings.TiboAlertsEnabled || tiboNotice is null || snapshot.ReferenceTimePassed || settings.TiboAlertKeys.Contains(tiboNotice.AlertKey)) return;

        settings.TiboAlertKeys.Add(tiboNotice.AlertKey);
        if (!SavePosition())
        {
            settings.TiboAlertKeys.Remove(tiboNotice.AlertKey);
            tiboStatus.Text = "설정 저장 실패 · 예고 알림 보류";
            return;
        }
        var alarm = new ResetAlarmForm(tiboNotice);
        alarm.FormClosed += (_, _) => alarm.Dispose();
        alarm.Show(this);
    }

    private async Task CheckUpdateAsync(bool manual)
    {
        if (checkingUpdate || IsDisposed) return;
        checkingUpdate = true;
        updateCheck.Enabled = false;
        string? directory = null;
        var installerStarted = false;
        var approved = false;
        try
        {
            updateStatus.Text = "새 버전 확인 중…";
            var release = await AppUpdate.FindAsync();
            if (IsDisposed) return;
            if (release is null)
            {
                updateStatus.Text = $"v{AppUpdate.CurrentVersion.ToString(3)} · 최신 버전";
                if (manual) MessageBox.Show(this, "현재 최신 버전을 사용하고 있습니다.", "Codex 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            updateStatus.Text = $"새 버전 {release.Tag} 사용 가능";
            if (!manual && settings.DeclinedUpdateVersion == release.Tag) return;
            ShowWidget();
            if (MessageBox.Show(this, AppUpdate.Prompt(release, AppUpdate.CurrentVersion),
                "Codex 업데이트", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                settings.DeclinedUpdateVersion = release.Tag;
                SavePosition();
                return;
            }
            updateStatus.Text = "업데이트 다운로드·검증 중…";
            approved = true;
            directory = await AppUpdate.DownloadAsync(release);
            if (IsDisposed) return;
            updateStatus.Text = "업데이트 설치 준비 중…";
            SavePosition();
            await AppUpdate.StartInstallerAsync(directory, Environment.ProcessPath!);
            installerStarted = true;
            Close();
        }
        catch (Exception error)
        {
            if (!IsDisposed)
            {
                updateStatus.Text = "확인/설치 실패 · 수동 확인으로 재시도";
                if (manual || approved)
                    MessageBox.Show(this, error.Message + "\n\n기존 실행 파일과 설정은 유지됩니다.", "Codex 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!installerStarted && directory is not null)
            {
                try { Directory.Delete(directory, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            checkingUpdate = false;
            if (!IsDisposed) updateCheck.Enabled = true;
        }
    }

    private void FitUsageLayout()
    {
        var width = LogicalToDeviceUnits(300);
        var boardWidth = width - LogicalToDeviceUnits(16);
        var content = board.ContentHeight;
        var area = Screen.FromControl(this).WorkingArea;
        var maxBoard = Math.Max(LogicalToDeviceUnits(140), area.Height - LogicalToDeviceUnits(150));
        var boardHeight = Math.Min(content, maxBoard);
        boardScroll.SetBounds(LogicalToDeviceUnits(8), LogicalToDeviceUnits(SectionTop),
            boardWidth, boardHeight);
        var scrollbar = content > boardHeight ? SystemInformation.VerticalScrollBarWidth : 0;
        board.SetBounds(0, 0, Math.Max(LogicalToDeviceUnits(40), boardWidth - scrollbar), content);

        var summaryTop = boardScroll.Bottom + LogicalToDeviceUnits(6);
        var hasForecast = forecast.Text.Length > 0;
        forecast.Visible = hasForecast;
        var forecastWidth = Math.Max(LogicalToDeviceUnits(40), width - LogicalToDeviceUnits(30));
        var forecastHeight = hasForecast
            ? Math.Max(LogicalToDeviceUnits(16),
                TextRenderer.MeasureText(forecast.Text, forecast.Font, new Size(forecastWidth, int.MaxValue),
                    TextFormatFlags.WordBreak).Height)
            : 0;
        forecast.SetBounds(LogicalToDeviceUnits(15), summaryTop, forecastWidth, forecastHeight);
        var statusTop = hasForecast ? forecast.Bottom + LogicalToDeviceUnits(4) : summaryTop;
        // 긴 상태 문구는 창 폭에 맞춰 줄바꿈하고, 늘어난 높이까지 창에 반영한다.
        status.MaximumSize = new Size(forecastWidth, 0);
        status.Location = new Point(LogicalToDeviceUnits(15), statusTop);
        var statusBottom = Math.Max(status.Bottom, statusTop + status.PreferredHeight);
        ClientSize = new Size(width, statusBottom + LogicalToDeviceUnits(9));
        KeepOnScreen(Screen.FromControl(this));
    }

    private static string WindowName(int minutes) => minutes switch
    {
        10080 => "주간 한도",
        300 => "5시간 한도",
        > 0 => $"{minutes}분 한도",
        _ => "사용 한도"
    };

    private UsageSnapshot ReadUsage()
    {
        var process = EnsureCodex();
        var id = ++codexRequestId;
        Send(process, new { id, method = "account/rateLimits/read", @params = new { excludeResetCreditDetails = true } });
        using var response = ReadResponse(process, id);
        var result = response.RootElement.GetProperty("result");
        var limits = result.GetProperty("rateLimits");
        if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object && byId.TryGetProperty("codex", out var codexLimit)) limits = codexLimit;
        var primary = ReadWindow(limits.GetProperty("primary"));
        UsageWindow? secondary = limits.TryGetProperty("secondary", out var value) && value.ValueKind == JsonValueKind.Object ? ReadWindow(value) : null;
        return new UsageSnapshot(primary, secondary);
    }

    /// <summary>
    /// codex app-server를 앱 수명 동안 하나만 유지하고 재사용한다.
    /// 3분마다 프로세스를 새로 띄우면 핸들·메모리가 계속 늘어난다.
    /// </summary>
    private Process EnsureCodex()
    {
        if (closing) throw new ObjectDisposedException(nameof(UsageForm));
        if (codexProcess is { HasExited: false } running) return running;
        var restarting = codexProcess is not null;
        StopCodex();
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = FindCodexExecutable(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            }
        };
        process.StartInfo.ArgumentList.Add("app-server");
        process.StartInfo.ArgumentList.Add("--stdio");
        if (!process.Start()) throw new InvalidOperationException();
        if (closing)
        {
            try { process.Kill(true); process.WaitForExit(5000); } catch { }
            process.Dispose();
            throw new ObjectDisposedException(nameof(UsageForm));
        }
        process.StandardInput.AutoFlush = true;
        codexProcess = process;
        RecordDiagnosticEvent(restarting ? "codex.restart" : "codex.start", $"pid={process.Id}");
        codexRequestId = 0;
        var id = ++codexRequestId;
        Send(process, new { id, method = "initialize", @params = new { clientInfo = new { name = "codex-usage-widget", title = "Codex Usage Widget", version = "1.0" }, capabilities = new { experimentalApi = false } } });
        using var initialized = ReadResponse(process, id);
        Send(process, new { method = "initialized" });
        return process;
    }

    private void StopCodex()
    {
        var process = Interlocked.Exchange(ref codexProcess, null);
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception) { }
        finally
        {
            process.Dispose();
        }
    }

    private static UsageWindow ReadWindow(JsonElement value) => new(
        value.GetProperty("usedPercent").GetInt32(),
        value.GetProperty("windowDurationMins").GetInt32(),
        value.GetProperty("resetsAt").GetInt64());

    private static void Send(Process process, object message) => process.StandardInput.WriteLine(JsonSerializer.Serialize(message));

    private static JsonDocument ReadResponse(Process process, int id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
            if (line is null) break;
            var message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("id", out var responseId) && responseId.GetInt32() == id)
            {
                if (message.RootElement.TryGetProperty("error", out var error))
                {
                    var errorText = error.TryGetProperty("message", out var text) ? text.GetString() : "Codex app-server 오류";
                    message.Dispose();
                    throw new InvalidOperationException(errorText);
                }
                return message;
            }
            message.Dispose();
        }
        throw new TimeoutException("Codex app-server 응답 시간이 초과됐습니다.");
    }

    /// <summary>서비스를 실제로 표시할 수 있는지 확인한다. CLI가 없거나 Go 키가 없으면 선택할 수 없다.</summary>
    private (bool Codex, bool Claude, bool Go, bool Gemini) ServiceAvailability()
        => (IsCodexCliInstalled(), IsClaudeCliInstalled(), !string.IsNullOrWhiteSpace(goApiKey), GeminiUsage.IsInstalled());

    private static bool IsCodexCliInstalled()
    {
        try
        {
            _ = FindCodexExecutable();
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    private static bool IsClaudeCliInstalled()
    {
        static bool ExistsIn(string? directory)
            => !string.IsNullOrWhiteSpace(directory)
                && (File.Exists(Path.Combine(directory.Trim('"'), "claude.exe"))
                    || File.Exists(Path.Combine(directory.Trim('"'), "claude.cmd"))
                    || File.Exists(Path.Combine(directory.Trim('"'), "claude")));

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (ExistsIn(directory)) return true;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ExistsIn(Path.Combine(home, ".local", "bin"))
            || ExistsIn(Path.Combine(appData, "npm"))
            || ExistsIn(Path.Combine(localAppData, "Programs", "claude"));
    }

    private void RefreshOpenPickerAvailability()
    {
        if (OwnedForms.OfType<OpacityPicker>().FirstOrDefault(picker => !picker.IsDisposed) is { } picker)
        {
            var availability = ServiceAvailability();
            picker.RefreshServiceAvailability(availability.Codex, availability.Claude, availability.Go, availability.Gemini);
        }
    }

    private static string FindCodexExecutable()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            var candidate = Path.Combine(directory.Trim('"'), "codex.exe");
            if (File.Exists(candidate)) return candidate;
        }
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        var candidateInApp = Directory.Exists(root)
            ? Directory.GetFiles(root, "codex.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
        return candidateInApp ?? throw new FileNotFoundException("Codex CLI를 찾을 수 없습니다.");
    }

    private static Color RemainingColor(int remaining) => remaining < 10
        ? Color.FromArgb(199, 58, 69)
        : remaining < 30 ? Color.FromArgb(173, 109, 20) : Accent;

    private static bool ShouldShowUsageAlerts(bool settingsSaved, int alertCount)
        => settingsSaved && alertCount > 0;

    private static int EvaluateAlert(WidgetSettings settings, string key, int remaining, long resetsAt,
        List<AlertStateChange> changes)
    {
        var previous = settings.Alerts.GetValueOrDefault(key);
        var current = previous ?? new AlertState { ResetsAt = resetsAt };
        var now = DateTimeOffset.Now;
        var evaluation = AlertTracker.Evaluate(current, settings.AlertPolicies.Get(key), remaining, resetsAt,
            now, settings.QuietHours.IsQuiet(now));
        changes.Add(new AlertStateChange(key, previous, evaluation.State));
        return evaluation.Threshold;
    }

    /// <summary>설치되지 않은 서비스와 키가 없는 Go는 표시 서비스에서 고를 수 없게 한다.</summary>
    private void RefreshServiceMenuAvailability(ToolStripMenuItem codexItem, ToolStripMenuItem claudeItem, ToolStripMenuItem goItem,
        ToolStripMenuItem geminiItem)
    {
        var availability = ServiceAvailability();
        codexItem.Enabled = availability.Codex;
        codexItem.Text = availability.Codex ? "Codex" : "Codex (CLI 설치 필요)";
        claudeItem.Enabled = availability.Claude;
        claudeItem.Text = availability.Claude ? "Claude" : "Claude (CLI 설치 필요)";
        goItem.Enabled = availability.Go;
        goItem.Text = availability.Go ? "OpenCode Go" : "OpenCode Go (API 키 필요)";
        geminiItem.Enabled = availability.Gemini;
        geminiItem.Text = availability.Gemini ? "Gemini" : "Gemini (CLI 설치 필요)";
    }

    private void BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        var toggle = new ToolStripMenuItem("위젯 숨기기", null, (_, _) => ToggleVisibility());
        menu.Items.Add(toggle);
        menu.Items.Add("새로고침", null, async (_, _) => await RefreshUsageAsync());
        menu.Items.Add("사용량 기록·그래프", null, (_, _) => ShowUsageHistory());
        menu.Items.Add("알림 정책…", null, (_, _) => ShowAlertPolicy());
        menu.Items.Add("성능 진단…", null, (_, _) => ShowDiagnostics());
        menu.Items.Add("위젯 설정", null, (_, _) => { ShowWidget(); ShowOpacityPicker(); });
        var services = new ToolStripMenuItem("표시 서비스");
        var codexItem = new ToolStripMenuItem("Codex") { CheckOnClick = true, Checked = settings.ShowCodex };
        codexItem.CheckedChanged += (_, _) => SetService(codex: codexItem.Checked);
        var claudeItem = new ToolStripMenuItem("Claude") { CheckOnClick = true, Checked = settings.ShowClaude };
        claudeItem.CheckedChanged += (_, _) => SetService(claude: claudeItem.Checked);
        var goItem = new ToolStripMenuItem("OpenCode Go") { CheckOnClick = true, Checked = settings.ShowOpenCodeGo };
        goItem.CheckedChanged += (_, _) => SetService(go: goItem.Checked);
        var geminiItem = new ToolStripMenuItem("Gemini") { CheckOnClick = true, Checked = settings.ShowGemini };
        geminiItem.CheckedChanged += (_, _) => SetService(gemini: geminiItem.Checked);
        RefreshServiceMenuAvailability(codexItem, claudeItem, goItem, geminiItem);
        services.DropDownItems.Add(codexItem);
        services.DropDownItems.Add(claudeItem);
        services.DropDownItems.Add(goItem);
        services.DropDownItems.Add(geminiItem);
        services.DropDownItems.Add(new ToolStripSeparator());
        services.DropDownItems.Add("OpenCode Go API 키…", null, (_, _) => { ShowWidget(); ShowOpacityPicker(); });
        menu.Items.Add(services);
        var flowDeckMenu = new ToolStripMenuItem("Flow Deck");
        flowDeckEnabledItem = new ToolStripMenuItem("연결 사용") { CheckOnClick = true, Checked = settings.FlowDeck.Enabled };
        flowDeckEnabledItem.CheckedChanged += async (_, _) =>
        {
            if (updatingFlowDeckMenu) return;
            var wanted = flowDeckEnabledItem.Checked;
            var previous = settings.FlowDeck.Enabled;
            settings.FlowDeck.Enabled = wanted;
            if (!SavePosition())
            {
                settings.FlowDeck.Enabled = previous;
                UpdateFlowDeckMenu();
                return;
            }
            UpdateFlowDeckMenu();
            await ApplyFlowDeckSettingsAsync();
        };
        flowDeckStatusItem = new ToolStripMenuItem("상태: 꺼짐") { Enabled = false };
        flowDeckMenu.DropDownItems.Add(flowDeckEnabledItem);
        flowDeckMenu.DropDownItems.Add(flowDeckStatusItem);
        flowDeckMenu.DropDownItems.Add(new ToolStripSeparator());
        flowDeckMenu.DropDownItems.Add("연결 설정·인증서·토큰…", null, (_, _) => ShowFlowDeckSettings());
        flowDeckMenu.DropDownItems.Add("프로그램 ID 목록…", null, (_, _) => ShowFlowDeckPrograms());
        flowDeckMenu.DropDownItems.Add("버튼 편집…", null, (_, _) => ShowFlowDeckLayout());
        menu.Items.Add(flowDeckMenu);
        UpdateFlowDeckMenu();
        var monitors = new ToolStripMenuItem("표시 모니터");
        menu.Items.Add(monitors);
        var tibo = new ToolStripMenuItem("Tibo 리셋 예고");
        var tiboEnabled = new ToolStripMenuItem("예고·관찰 알림 받기") { CheckOnClick = true, Checked = settings.TiboAlertsEnabled };
        tiboEnabled.CheckedChanged += async (_, _) =>
        {
            settings.TiboAlertsEnabled = tiboEnabled.Checked;
            SavePosition();
            if (settings.TiboAlertsEnabled)
            {
                tiboStatus.Text = "예고 확인 대기";
                await RefreshTiboAsync();
            }
            else tiboStatus.Text = "예고 알림 꺼짐";
        };
        if (!settings.TiboAlertsEnabled) tiboStatus.Text = "예고 알림 꺼짐";
        tiboOriginal.Click += (_, _) =>
        {
            if (tiboNotice is not null) Process.Start(new ProcessStartInfo(tiboNotice.Url.AbsoluteUri) { UseShellExecute = true });
        };
        tibo.DropDownItems.Add(tiboEnabled);
        tibo.DropDownItems.Add(tiboStatus);
        tibo.DropDownItems.Add(tiboOriginal);
        tibo.DropDownItems.Add("데이터: Codex Resets (비공식)", null,
            (_, _) => Process.Start(new ProcessStartInfo(TiboResetFeed.SourceUrl) { UseShellExecute = true }));
        menu.Items.Add(tibo);
        var updates = new ToolStripMenuItem("앱 업데이트");
        updates.DropDownItems.Add(updateStatus);
        updateCheck.Click += async (_, _) => await CheckUpdateAsync(true);
        updates.DropDownItems.Add(updateCheck);
        menu.Items.Add(updates);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("종료", null, (_, _) => Close());
        menu.Opening += (_, _) =>
        {
            toggle.Text = Visible ? "위젯 숨기기" : "위젯 보이기";
            RefreshServiceMenuAvailability(codexItem, claudeItem, goItem, geminiItem);
            if (codexItem.Checked != settings.ShowCodex) codexItem.Checked = settings.ShowCodex;
            if (claudeItem.Checked != settings.ShowClaude) claudeItem.Checked = settings.ShowClaude;
            if (goItem.Checked != settings.ShowOpenCodeGo) goItem.Checked = settings.ShowOpenCodeGo;
            if (geminiItem.Checked != settings.ShowGemini) geminiItem.Checked = settings.ShowGemini;
            UpdateFlowDeckMenu();
            while (monitors.DropDownItems.Count > 0) monitors.DropDownItems[0].Dispose();
            foreach (var screen in Screen.AllScreens)
            {
                var item = new ToolStripMenuItem($"{screen.DeviceName} ({screen.Bounds.Width} × {screen.Bounds.Height})")
                { Checked = screen.DeviceName == Screen.FromControl(this).DeviceName };
                item.Click += (_, _) =>
                {
                    var area = screen.WorkingArea;
                    Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
                    KeepOnScreen(screen);
                    SavePosition();
                    ShowWidget();
                };
                monitors.DropDownItems.Add(item);
            }
        };
        tray.ContextMenuStrip = menu;
        ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ToggleVisibility();
        tray.BalloonTipClicked += (_, _) => ShowWidget();
    }

    private void ToggleVisibility()
    {
        if (Visible) Hide(); else ShowWidget();
    }

    private void ShowWidget()
    {
        KeepOnScreen(Screen.FromControl(this));
        Show();
        Activate();
    }

    private void RestorePosition()
    {
        var screen = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == settings.Monitor) ?? Screen.PrimaryScreen!;
        var area = screen.WorkingArea;
        Location = settings.X is { } x && settings.Y is { } y
            ? new Point(area.Left + x, area.Top + y)
            : new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        KeepOnScreen(screen);
        taskbarBadge.SetMonitor(screen.DeviceName);
    }

    private void KeepOnScreen(Screen screen)
    {
        var area = screen.WorkingArea;
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { RestorePosition(); FitUsageLayout(); }));
    }

    private bool SavePosition()
    {
        var screen = Screen.FromControl(this);
        settings.Monitor = screen.DeviceName;
        taskbarBadge.SetMonitor(screen.DeviceName);
        settings.X = Left - screen.WorkingArea.Left;
        settings.Y = Top - screen.WorkingArea.Top;
        settings.Opacity = Opacity;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath + ".tmp", JsonSerializer.Serialize(settings));
            File.Move(SettingsPath + ".tmp", SettingsPath, true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "설정 저장 실패";
            return false;
        }
    }

    private static WidgetSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new();
            var settings = JsonSerializer.Deserialize<WidgetSettings>(File.ReadAllText(SettingsPath)) ?? new();
            settings.Alerts ??= new();
            settings.PaceAlerts ??= new();
            settings.AlertPolicies ??= new();
            settings.AlertPolicies.Normalize();
            settings.QuietHours ??= new();
            settings.QuietHours.Normalize();
            settings.TiboAlertKeys ??= new();
            settings.FlowDeck ??= new();
            settings.FlowDeck.Normalize();
            // 알림 키에 서비스 접두사를 붙이기 전에 저장된 기록을 옮긴다.
            foreach (var legacy in new[] { "300", "10080" })
                if (settings.Alerts.Remove(legacy, out var state) && !settings.Alerts.ContainsKey("codex:" + legacy))
                    settings.Alerts["codex:" + legacy] = state;
            return settings;
        }
        catch (JsonException)
        {
            QuarantineCorruptSettings();
            return new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    private static void QuarantineCorruptSettings()
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(directory);
            var quarantine = Path.Combine(directory, $"settings.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
            File.Move(SettingsPath, quarantine, false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed class WidgetSettings
    {
        public string? Monitor { get; set; }
        public int? X { get; set; }
        public int? Y { get; set; }
        public double Opacity { get; set; } = 1;
        public bool AlwaysOnTop { get; set; } = true;
        public bool ShowCodex { get; set; } = true;
        public bool ShowClaude { get; set; } = true;
        public bool ShowOpenCodeGo { get; set; } = true;
        public bool ShowGemini { get; set; } = true;
        public string? OpenCodeGoKey { get; set; }
        public Dictionary<string, AlertState> Alerts { get; set; } = new();
        public Dictionary<string, long> PaceAlerts { get; set; } = new();
        public AlertPolicySettings AlertPolicies { get; set; } = new();
        public AlertQuietHours QuietHours { get; set; } = new();
        public bool TiboAlertsEnabled { get; set; } = true;
        public HashSet<string> TiboAlertKeys { get; set; } = new();
        public string? DeclinedUpdateVersion { get; set; }
        public FlowDeckSettings FlowDeck { get; set; } = new();
    }

    private void SetService(bool? codex = null, bool? claude = null, bool? go = null, bool? gemini = null)
    {
        var previousCodex = settings.ShowCodex;
        var previousClaude = settings.ShowClaude;
        var previousGo = settings.ShowOpenCodeGo;
        var previousGemini = settings.ShowGemini;
        if (codex is { } codexValue) settings.ShowCodex = codexValue;
        if (claude is { } claudeValue) settings.ShowClaude = claudeValue;
        if (go is { } goValue) settings.ShowOpenCodeGo = goValue;
        if (gemini is { } geminiValue) settings.ShowGemini = geminiValue;
        if (!SavePosition())
        {
            settings.ShowCodex = previousCodex;
            settings.ShowClaude = previousClaude;
            settings.ShowOpenCodeGo = previousGo;
            settings.ShowGemini = previousGemini;
            status.Text = "설정 저장 실패";
            return;
        }
        status.Text = StatusText();
        RenderBoard();
        UpdateForecast();
        FitUsageLayout();
        UpdateTrayText();
        taskbarBadge.Update(TaskbarRows(), AnyServiceStale());
        UpdateFlowDeckUsage();
        if ((codex == true && codexUsage is null) || (claude == true && claudeWindows is null)
            || (go == true && goWindows is null) || (gemini == true && geminiWindows is null)) _ = RefreshUsageAsync();
    }

    private string GoKeyStatusText()
    {
        if (goApiKey is null) return "키 없음 · OpenCode Go 숨김";
        if (goAuthFailed) return "인증되지 않은 키 · OpenCode Go 숨김";
        if (goWindows is null) return "키 저장됨 · 확인 대기";
        return "인증 확인 · " + DateTime.Now.ToString("HH:mm");
    }

    private async Task<string?> SaveGoKeyAsync(string value)
    {
        if (value.Length == 0) return "키를 입력하세요.";
        var generation = Interlocked.Increment(ref goKeyGeneration);
        IReadOnlyList<GoUsageWindow> windows;
        try
        {
            windows = await OpenCodeGoUsage.ReadAsync(goClient, value).ConfigureAwait(true);
        }
        catch (OpenCodeGoAuthException)
        {
            return "인증되지 않은 키입니다.";
        }
        catch (Exception error)
        {
            return "확인 실패 · " + error.Message;
        }
        if (IsDisposed || generation != Interlocked.Read(ref goKeyGeneration))
            return "키가 변경되어 저장을 취소했습니다.";

        var protectedKey = SecretStore.Protect(value);
        if (protectedKey is null) return "키를 안전하게 저장하지 못했습니다.";
        var previousKey = settings.OpenCodeGoKey;
        var previousApiKey = goApiKey;
        var previousWindows = goWindows;
        var previousAuth = goAuthFailed;
        var previousStale = goStale;
        var previousRateLimit = goRateLimited;
        settings.OpenCodeGoKey = protectedKey;
        goApiKey = value;
        goAuthFailed = false;
        goWindows = windows;
        goStale = false;
        goRateLimited = false;
        if (!SavePosition())
        {
            settings.OpenCodeGoKey = previousKey;
            goApiKey = previousApiKey;
            goWindows = previousWindows;
            goAuthFailed = previousAuth;
            goStale = previousStale;
            goRateLimited = previousRateLimit;
            RenderBoard();
            FitUsageLayout();
            return "설정 저장 실패";
        }
        RenderBoard();
        status.Text = StatusText();
        FitUsageLayout();
        UpdateTrayText();
        taskbarBadge.Update(TaskbarRows(), AnyServiceStale());
        RefreshOpenPickerAvailability();
        UpdateFlowDeckUsage();
        return null;
    }

    private string? ClearGoKey()
    {
        Interlocked.Increment(ref goKeyGeneration);
        var previousKey = settings.OpenCodeGoKey;
        var previousApiKey = goApiKey;
        var previousWindows = goWindows;
        var previousAuth = goAuthFailed;
        var previousStale = goStale;
        var previousRateLimit = goRateLimited;
        settings.OpenCodeGoKey = null;
        goApiKey = null;
        goWindows = null;
        goAuthFailed = false;
        goStale = false;
        goRateLimited = false;
        if (!SavePosition())
        {
            settings.OpenCodeGoKey = previousKey;
            goApiKey = previousApiKey;
            goWindows = previousWindows;
            goAuthFailed = previousAuth;
            goStale = previousStale;
            goRateLimited = previousRateLimit;
            status.Text = "설정 저장 실패";
            return "설정 저장 실패";
        }
        status.Text = StatusText();
        FitUsageLayout();
        UpdateTrayText();
        taskbarBadge.Update(TaskbarRows(), AnyServiceStale());
        RefreshOpenPickerAvailability();
        UpdateFlowDeckUsage();
        return null;
    }

    private UsageAdapterInput BuildFlowDeckUsageInput()
    {
        UsageWindowSnapshot? primary = null;
        UsageWindowSnapshot? secondary = null;
        if (codexUsage is { } codex)
        {
            primary = new UsageWindowSnapshot(codex.Primary.UsedPercent, codex.Primary.DurationMinutes, codex.Primary.ResetsAt);
            if (codex.Secondary is { } second)
                secondary = new UsageWindowSnapshot(second.UsedPercent, second.DurationMinutes, second.ResetsAt);
        }
        return new UsageAdapterInput
        {
            ShowCodex = settings.ShowCodex,
            CodexPrimary = primary,
            CodexSecondary = secondary,
            CodexStale = codexStale,
            CodexIsCodexOnly = false,
            ShowGo = settings.ShowOpenCodeGo,
            GoWindows = goWindows?.ToArray(),
            GoStale = goStale,
            GoAuthFailed = goAuthFailed,
            GoRateLimited = goRateLimited,
            ShowClaude = settings.ShowClaude,
            ClaudeWindows = claudeWindows?.ToArray(),
            ClaudeStale = claudeStale,
            ClaudeAuthFailed = claudeAuthFailed,
            ClaudeRateLimited = claudeRateLimited,
            ShowGemini = settings.ShowGemini,
            GeminiWindows = geminiWindows?.ToArray(),
            GeminiStale = geminiStale,
            GeminiAuthFailed = geminiAuthFailed,
            GeminiRateLimited = geminiRateLimited,
        };
    }

    private void UpdateFlowDeckUsage()
    {
        try { flowDeck.UpdateUsage(BuildFlowDeckUsageInput()); }
        catch (Exception) { }
    }

    private void OnFlowDeckStatusChanged()
    {
        if (IsDisposed || Disposing || closing || !IsHandleCreated) return;
        try { BeginInvoke((Action)UpdateFlowDeckMenu); }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
    }

    private void UpdateFlowDeckMenu()
    {
        if (flowDeckEnabledItem is null || flowDeckStatusItem is null) return;
        updatingFlowDeckMenu = true;
        try { flowDeckEnabledItem.Checked = settings.FlowDeck.Enabled; }
        finally { updatingFlowDeckMenu = false; }
        flowDeckStatusItem.Text = "상태: " + flowDeck.StatusText;
    }

    private async Task ApplyFlowDeckSettingsAsync()
    {
        try { await flowDeck.RestartAsync(); }
        catch (Exception) { }
        if (!IsDisposed) UpdateFlowDeckMenu();
    }

    private void ShowFlowDeckSettings()
    {
        if (OwnedForms.OfType<FlowDeckForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var form = new FlowDeckForm(flowDeck, settings.FlowDeck, SavePosition, ApplyFlowDeckSettingsAsync)
        { TopMost = TopMost };
        form.Show(this);
        form.BringToFront();
    }

    private void ShowFlowDeckPrograms()
    {
        if (OwnedForms.OfType<ProgramIdsForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var form = new ProgramIdsForm(flowDeck.Programs) { TopMost = TopMost };
        form.Show(this);
        form.BringToFront();
    }

    private void ShowFlowDeckLayout()
    {
        if (OwnedForms.OfType<FlowDeckLayoutForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var form = new FlowDeckLayoutForm(flowDeck) { TopMost = TopMost };
        form.Show(this);
        form.BringToFront();
    }

    private void ShowUsageHistory()
    {
        if (OwnedForms.OfType<UsageHistoryForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var history = new UsageHistoryForm(usageHistory) { TopMost = TopMost };
        history.Show(this);
        history.BringToFront();
    }

    private void ShowAlertPolicy()
    {
        if (OwnedForms.OfType<AlertPolicyForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var form = new AlertPolicyForm(settings.AlertPolicies, settings.QuietHours, SaveAlertPolicies) { TopMost = TopMost };
        form.Show(this);
        form.BringToFront();
    }

    private void ShowDiagnostics()
    {
        if (OwnedForms.OfType<DiagnosticsForm>().FirstOrDefault(form => !form.IsDisposed) is { } existing)
        {
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var form = new DiagnosticsForm(diagnostics) { TopMost = TopMost };
        form.Show(this);
        form.BringToFront();
    }

    private string? SaveAlertPolicies(AlertPolicySettings policies, AlertQuietHours quietHours)
    {
        var previousPolicies = settings.AlertPolicies;
        var previousQuietHours = settings.QuietHours;
        settings.AlertPolicies = policies;
        settings.QuietHours = quietHours;
        if (!SavePosition())
        {
            settings.AlertPolicies = previousPolicies;
            settings.QuietHours = previousQuietHours;
            return "설정 저장 실패";
        }
        return null;
    }

    private void ShowOpacityPicker()
    {
        if (OwnedForms.OfType<OpacityPicker>().FirstOrDefault(picker => !picker.IsDisposed) is { } existing)
        {
            // 이미 설정 창이 열려 있으면 새로 만들지 않고 앞으로 가져온다.
            RefreshOpenPickerAvailability();
            existing.BringToFront();
            existing.Activate();
            return;
        }
        var availability = ServiceAvailability();
        var picker = new OpacityPicker(Opacity, value => { Opacity = value; SavePosition(); }, IsStartupEnabled(), SetStartupEnabled,
            TopMost, value =>
            {
                TopMost = settings.AlwaysOnTop = value;
                foreach (var owned in OwnedForms) owned.TopMost = value;
                SavePosition();
            },
            settings.ShowCodex, value => SetService(codex: value),
            settings.ShowOpenCodeGo, value => SetService(go: value),
            SaveGoKeyAsync, ClearGoKey, GoKeyStatusText(),
            settings.ShowClaude, value => SetService(claude: value),
            availability.Codex, availability.Claude, availability.Go,
            settings.ShowGemini, value => SetService(gemini: value), availability.Gemini);
        var area = Screen.FromControl(this).WorkingArea;
        var x = Math.Min(Right - picker.Width, area.Right - picker.Width - 8);
        var y = Bottom + 6;
        if (y + picker.Height > area.Bottom) y = Top - picker.Height - 6;
        picker.Location = new Point(Math.Max(area.Left + 8, x), Math.Max(area.Top + 8, y));
        picker.Show(this);
        picker.BringToFront();
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        var registeredPath = key?.GetValue("CodexUsageWidget") as string;
        var currentPath = Environment.ProcessPath;
        return currentPath is not null && string.Equals(registeredPath, $"\"{currentPath}\"", StringComparison.OrdinalIgnoreCase);
    }

    private static void SetStartupEnabled(bool enabled)
    {
        const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true)
            ?? throw new InvalidOperationException("시작프로그램 레지스트리를 열 수 없습니다.");

        if (enabled)
        {
            var currentPath = Environment.ProcessPath
                ?? throw new InvalidOperationException("현재 실행 파일의 경로를 확인할 수 없습니다.");
            key.SetValue("CodexUsageWidget", $"\"{currentPath}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("CodexUsageWidget", throwOnMissingValue: false);
        }
    }

    private sealed record UsageWindow(int UsedPercent, int DurationMinutes, long ResetsAt);
    private sealed record UsageSnapshot(UsageWindow Primary, UsageWindow? Secondary);

    private sealed class OpacityPicker : GlassForm
    {
        private readonly TrackBar slider = new();
        private readonly Label valueLabel = new();
        private readonly CheckBox startupCheck = new();
        private readonly CheckBox topMostCheck = new();
        private readonly CheckBox codexCheck = new();
        private readonly CheckBox claudeCheck = new();
        private readonly CheckBox goCheck = new();
        private readonly CheckBox geminiCheck = new();
        private readonly TextBox keyBox = new();
        private readonly Label keyStatusLabel = new();

        public OpacityPicker(double current, Action<double> onChange, bool startupEnabled, Action<bool> onStartupChange,
            bool alwaysOnTop, Action<bool> onTopMostChange, bool codexEnabled, Action<bool> onCodexChange,
            bool goEnabled, Action<bool> onGoChange, Func<string, Task<string?>> onSaveKey, Func<string?> onClearKey, string keyStatusText,
            bool claudeEnabled = false, Action<bool>? onClaudeChange = null,
            bool codexAvailable = true, bool claudeAvailable = true, bool goAvailable = true,
            bool geminiEnabled = false, Action<bool>? onGeminiChange = null, bool geminiAvailable = true)
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = alwaysOnTop;
            ForeColor = TextColor;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var layout = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(15),
                BackColor = Color.Transparent
            };
            layout.MouseDown += WidgetFormStyle.DragWindow;
            Controls.Add(layout);
            Text = "위젯 설정";
            var header = new DraggablePanel { Size = new Size(210, 28), Margin = new Padding(0, 0, 0, 8), BackColor = Color.Transparent };
            var title = new DraggableLabel { Text = "위젯 설정", AutoSize = true, Location = new Point(0, 3), Font = new Font("Segoe UI", 9, FontStyle.Bold), BackColor = Color.Transparent };
            var close = new IconButton(IconButton.Icon.Close) { Size = new Size(24, 24), Location = new Point(186, 0),
                Anchor = AnchorStyles.Top | AnchorStyles.Right, FlatStyle = FlatStyle.Flat, ForeColor = Muted, AccessibleName = "설정 닫기" };
            close.FlatAppearance.BorderSize = 0;
            close.FlatAppearance.MouseOverBackColor = Color.FromArgb(215, 229, 248);
            close.Click += (_, _) => Close();
            header.Controls.Add(title);
            header.Controls.Add(close);
            WidgetFormStyle.EnableDrag(header, title);
            layout.Controls.Add(header);
            valueLabel.Text = $"투명도  {Math.Round(current * 100)}%";
            valueLabel.Font = new Font("Segoe UI", 8.5f);
            valueLabel.ForeColor = TextColor;
            valueLabel.AutoSize = true;
            valueLabel.BackColor = Color.Transparent;
            valueLabel.Margin = new Padding(0, 0, 0, 4);
            layout.Controls.Add(valueLabel);

            slider.Minimum = 45;
            slider.Maximum = 100;
            slider.TickStyle = TickStyle.None;
            slider.BackColor = Color.FromArgb(239, 245, 254);
            slider.SmallChange = 5;
            slider.LargeChange = 10;
            slider.Value = Math.Clamp((int)Math.Round(current * 100), slider.Minimum, slider.Maximum);
            slider.AutoSize = false;
            slider.Size = new Size(210, 34);
            slider.Margin = new Padding(0, 0, 0, 8);
            slider.ValueChanged += (_, _) =>
            {
                valueLabel.Text = $"투명도  {slider.Value}%";
                onChange(slider.Value / 100d);
            };
            layout.Controls.Add(slider);

            topMostCheck.Text = "항상 위";
            topMostCheck.AccessibleName = "항상 위";
            topMostCheck.Font = new Font("Segoe UI", 9);
            topMostCheck.AutoSize = true;
            topMostCheck.BackColor = Color.Transparent;
            topMostCheck.Margin = new Padding(0, 0, 0, 10);
            topMostCheck.Checked = alwaysOnTop;
            topMostCheck.CheckedChanged += (_, _) =>
            {
                TopMost = topMostCheck.Checked;
                onTopMostChange(topMostCheck.Checked);
            };
            layout.Controls.Add(topMostCheck);

            startupCheck.Text = "윈도우 시작 시 자동 실행";
            startupCheck.Font = new Font("Segoe UI", 9);
            startupCheck.ForeColor = TextColor;
            startupCheck.BackColor = Color.Transparent;
            startupCheck.AutoSize = true;
            startupCheck.Margin = Padding.Empty;
            startupCheck.AccessibleName = "윈도우 시작 시 자동 실행";
            startupCheck.Checked = startupEnabled;
            var updatingStartupCheck = false;
            startupCheck.CheckedChanged += (_, _) =>
            {
                if (updatingStartupCheck) return;
                try
                {
                    onStartupChange(startupCheck.Checked);
                }
                catch (Exception error)
                {
                    updatingStartupCheck = true;
                    try { startupCheck.Checked = IsStartupEnabled(); }
                    catch { startupCheck.Checked = !startupCheck.Checked; }
                    updatingStartupCheck = false;
                    MessageBox.Show(this, $"시작프로그램 설정을 저장하지 못했습니다.\n{error.Message}", "Codex Usage", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            layout.Controls.Add(startupCheck);

            var servicesLabel = new Label { Text = "표시 서비스", Font = new Font("Segoe UI", 8, FontStyle.Bold), ForeColor = Muted,
                AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 14, 0, 5) };
            layout.Controls.Add(servicesLabel);

            codexCheck.Text = "Codex";
            StyleCheck(codexCheck, codexEnabled);
            codexCheck.CheckedChanged += (_, _) => onCodexChange(codexCheck.Checked);
            layout.Controls.Add(codexCheck);

            claudeCheck.Text = "Claude";
            StyleCheck(claudeCheck, claudeEnabled);
            if (onClaudeChange is not null) claudeCheck.CheckedChanged += (_, _) => onClaudeChange(claudeCheck.Checked);
            layout.Controls.Add(claudeCheck);

            goCheck.Text = "OpenCode Go";
            StyleCheck(goCheck, goEnabled);
            goCheck.CheckedChanged += (_, _) => onGoChange(goCheck.Checked);
            layout.Controls.Add(goCheck);

            geminiCheck.Text = "Gemini";
            StyleCheck(geminiCheck, geminiEnabled);
            geminiCheck.Margin = new Padding(0, 0, 0, 12);
            if (onGeminiChange is not null) geminiCheck.CheckedChanged += (_, _) => onGeminiChange(geminiCheck.Checked);
            layout.Controls.Add(geminiCheck);
            RefreshServiceAvailability(codexAvailable, claudeAvailable, goAvailable, geminiAvailable);

            var keyLabel = new Label { Text = "OpenCode Go API 키", Font = new Font("Segoe UI", 8, FontStyle.Bold), ForeColor = Muted,
                AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 4) };
            layout.Controls.Add(keyLabel);

            keyBox.Width = 210;
            keyBox.Font = new Font("Segoe UI", 9);
            keyBox.UseSystemPasswordChar = true;
            keyBox.PlaceholderText = "oc_sk_…";
            keyBox.AccessibleName = "OpenCode Go API 키";
            keyBox.Margin = new Padding(0, 0, 0, 5);
            layout.Controls.Add(keyBox);

            var keyButtons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                BackColor = Color.Transparent, Margin = new Padding(0, 0, 0, 5) };
            var saveKey = new Button { Text = "키 저장", AutoSize = true, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 0, 6, 0) };
            var clearKey = new Button { Text = "키 지우기", AutoSize = true, Padding = new Padding(8, 2, 8, 2), Margin = Padding.Empty };
            keyButtons.Controls.Add(saveKey);
            keyButtons.Controls.Add(clearKey);
            layout.Controls.Add(keyButtons);

            keyStatusLabel.Text = keyStatusText;
            keyStatusLabel.Font = new Font("Segoe UI", 7.5f);
            keyStatusLabel.ForeColor = Muted;
            keyStatusLabel.AutoSize = true;
            keyStatusLabel.BackColor = Color.Transparent;
            keyStatusLabel.Margin = Padding.Empty;
            keyStatusLabel.AccessibleName = "OpenCode Go 키 상태";
            layout.Controls.Add(keyStatusLabel);

            saveKey.Click += async (_, _) =>
            {
                if (IsDisposed) return;
                saveKey.Enabled = false;
                keyStatusLabel.Text = "확인 중…";
                keyStatusLabel.ForeColor = Muted;
                try
                {
                    var error = await onSaveKey(keyBox.Text.Trim());
                    if (IsDisposed) return;
                    if (error is null) keyBox.Clear();
                    keyStatusLabel.Text = error ?? "인증 확인 · 키 저장됨";
                    keyStatusLabel.ForeColor = error is null ? Accent : Color.FromArgb(173, 109, 20);
                }
                finally
                {
                    if (!IsDisposed) saveKey.Enabled = true;
                }
            };
            clearKey.Click += (_, _) =>
            {
                var error = onClearKey();
                if (IsDisposed) return;
                if (error is null)
                {
                    keyBox.Clear();
                    keyStatusLabel.Text = "키 없음 · OpenCode Go 숨김";
                    keyStatusLabel.ForeColor = Muted;
                }
                else
                {
                    keyStatusLabel.Text = error;
                    keyStatusLabel.ForeColor = Color.FromArgb(173, 109, 20);
                }
            };
            ResumeLayout(true);
        }

        /// <summary>CLI가 없거나 Go 키가 없으면 해당 서비스를 고를 수 없게 하고 이유를 붙인다.</summary>
        internal void RefreshServiceAvailability(bool codexAvailable, bool claudeAvailable, bool goAvailable,
            bool geminiAvailable = true)
        {
            codexCheck.Enabled = codexAvailable;
            codexCheck.Text = codexAvailable ? "Codex" : "Codex (CLI 설치 필요)";
            claudeCheck.Enabled = claudeAvailable;
            claudeCheck.Text = claudeAvailable ? "Claude" : "Claude (CLI 설치 필요)";
            goCheck.Enabled = goAvailable;
            goCheck.Text = goAvailable ? "OpenCode Go" : "OpenCode Go (API 키 필요)";
            geminiCheck.Enabled = geminiAvailable;
            geminiCheck.Text = geminiAvailable ? "Gemini" : "Gemini (CLI 설치 필요)";
        }

        private static void StyleCheck(CheckBox check, bool value)
        {
            check.Font = new Font("Segoe UI", 9);
            check.ForeColor = TextColor;
            check.BackColor = Color.Transparent;
            check.AutoSize = true;
            check.Margin = new Padding(0, 0, 0, 4);
            check.Checked = value;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            closing = true;
            timer.Stop();
            timer.Dispose();
            tiboTimer.Stop();
            tiboTimer.Dispose();
            tiboClient.Dispose();
            goClient.Dispose();
            claudeClient.Dispose();
            StopCodex();
            flowDeck.StatusChanged -= OnFlowDeckStatusChanged;
            flowDeck.Dispose();
            updateTimer.Stop();
            updateTimer.Dispose();
            SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
            foreach (var owned in OwnedForms.ToArray()) owned.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            trayUsageIcon?.Dispose();
            trayUsageIcon = null;
            taskbarBadge.Dispose();
            Icon?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message m)
    {
        // 두 번째 실행에서 보낸 요청이면 숨겨 둔 위젯을 다시 보여준다.
        if (m.Msg == Program.ShowWindowMessage)
        {
            ShowWidget();
            return;
        }
        base.WndProc(ref m);
    }

    private static class Native
    {
        [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
        [DllImport("psapi.dll")] internal static extern bool EmptyWorkingSet(IntPtr process);
    }
}
