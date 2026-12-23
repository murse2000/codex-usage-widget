namespace CodexUsageWidget;

/// <summary>
/// 기본 연결 설정 창. 왼쪽에 PC 연결 QR, 오른쪽에 Android 앱 설치 QR을 함께 보여 주고
/// 수동·고급 설정은 '고급 설정…' 안에 접어 둔다.
/// </summary>
internal sealed class FlowDeckForm : Form
{
    private readonly FlowDeckService service;
    private readonly FlowDeckSettings settings;
    private readonly Func<bool> saveSettings;
    private readonly Func<Task> applySettings;
    private readonly Label statusLabel = new();
    private readonly PictureBox qrBox = new();
    private readonly PictureBox installQrBox = new();
    private readonly Label hintLabel = new();
    private readonly Label installHint = new();
    private readonly Label warningLabel = new();
    private readonly Button advancedButton = new();
    private string? fingerprint;
    private bool disposed;

    internal bool HasQrImage => qrBox.Image is not null;
    internal bool HasInstallQrImage => installQrBox.Image is not null;

    internal FlowDeckForm(FlowDeckService service, FlowDeckSettings settings, Func<bool> saveSettings,
        Func<Task> applySettings)
    {
        this.service = service;
        this.settings = settings;
        this.saveSettings = saveSettings;
        this.applySettings = applySettings;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Flow Deck 연결 설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(800, 516);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        statusLabel.Location = new Point(20, 14);
        statusLabel.Size = new Size(760, 22);
        statusLabel.TextAlign = ContentAlignment.MiddleCenter;
        statusLabel.ForeColor = WidgetFormStyle.Muted;
        statusLabel.Font = new Font("Segoe UI", 10f);
        Controls.Add(statusLabel);

        var pcTitle = SectionLabel("PC 연결", 22);
        Controls.Add(pcTitle);
        qrBox.Location = new Point(67, 74);
        qrBox.Size = new Size(280, 280);
        qrBox.BackColor = Color.White;
        qrBox.BorderStyle = BorderStyle.FixedSingle;
        qrBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(qrBox);
        hintLabel.Location = new Point(22, 362);
        hintLabel.Size = new Size(370, 40);
        hintLabel.TextAlign = ContentAlignment.MiddleCenter;
        hintLabel.ForeColor = WidgetFormStyle.Muted;
        hintLabel.Text = "Android Flow Deck 설정에서 'PC QR 코드 촬영'으로\r\n이 QR을 스캔하세요.";
        Controls.Add(hintLabel);

        var divider = new Panel { Location = new Point(399, 48), Size = new Size(1, 352), BackColor = Color.FromArgb(214, 226, 243) };
        Controls.Add(divider);

        var installTitle = SectionLabel("Android 앱 설치", 407);
        Controls.Add(installTitle);
        installQrBox.Location = new Point(452, 74);
        installQrBox.Size = new Size(280, 280);
        installQrBox.BackColor = Color.White;
        installQrBox.BorderStyle = BorderStyle.FixedSingle;
        installQrBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(installQrBox);
        installHint.Location = new Point(407, 362);
        installHint.Size = new Size(370, 40);
        installHint.TextAlign = ContentAlignment.MiddleCenter;
        installHint.ForeColor = WidgetFormStyle.Muted;
        installHint.Text = "스캔하면 GitHub 릴리스 페이지가 열립니다.\r\nAPK를 내려받아 설치하세요.";
        Controls.Add(installHint);

        warningLabel.Location = new Point(20, 420);
        warningLabel.Size = new Size(760, 20);
        warningLabel.TextAlign = ContentAlignment.MiddleCenter;
        warningLabel.ForeColor = Color.FromArgb(173, 109, 20);
        warningLabel.Text = "왼쪽 QR에는 연결 토큰이 들어 있습니다. 화면 노출에 주의하세요.";
        Controls.Add(warningLabel);

        advancedButton.Text = "고급 설정…";
        advancedButton.Location = new Point(24, 466);
        advancedButton.Size = new Size(104, 32);
        advancedButton.Click += (_, _) => OpenAdvanced();
        Controls.Add(advancedButton);
        var closeButton = new Button { Text = "닫기", Location = new Point(692, 466), Size = new Size(84, 32) };
        closeButton.Click += (_, _) => Close();
        Controls.Add(closeButton);

        service.StatusChanged += OnServiceStatusChanged;
        FormClosed += (_, _) =>
        {
            service.StatusChanged -= OnServiceStatusChanged;
            disposed = true;
            qrBox.Image?.Dispose();
            qrBox.Image = null;
            installQrBox.Image?.Dispose();
            installQrBox.Image = null;
        };
        ResumeLayout(true);

        LoadInstallQr();
        Shown += async (_, _) => await RefreshQrAsync();
    }

    private static Label SectionLabel(string text, int x) => new()
    {
        Text = text,
        Location = new Point(x, 44),
        Size = new Size(370, 24),
        TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 11f, FontStyle.Bold),
        ForeColor = WidgetFormStyle.TextColor,
    };

    private void LoadInstallQr()
    {
        try
        {
            var png = FlowDeckQr.CreatePng(FlowDeckQr.AndroidInstallUrl, 6);
            using var stream = new MemoryStream(png);
            using var decoded = Image.FromStream(stream);
            installQrBox.Image = new Bitmap(decoded);
        }
        catch (Exception)
        {
            installHint.Text = "설치 QR을 만들지 못했습니다.\r\n" + FlowDeckQr.AndroidInstallUrl;
        }
    }

    private void OnServiceStatusChanged()
    {
        if (disposed || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke((Action)RefreshStatus); }
        catch (Exception) { }
    }

    private void RefreshStatus()
    {
        if (IsDisposed) return;
        statusLabel.Text = service.StatusText;
        RefreshQr();
    }

    private async Task RefreshQrAsync()
    {
        try
        {
            fingerprint = await service.GetFingerprintAsync();
        }
        catch (Exception)
        {
            fingerprint = null;
        }
        if (IsDisposed) return;
        RefreshStatus();
    }

    private void RefreshQr()
    {
        if (disposed || qrBox.IsDisposed) return;
        var previous = qrBox.Image;
        qrBox.Image = null;
        previous?.Dispose();
        var token = service.Store.LoadToken();
        if (token is null)
        {
            hintLabel.Text = "연결 토큰이 없습니다.\r\n트레이에서 연결을 켜거나 고급 설정에서 토큰을 발급하세요.";
            return;
        }
        settings.Normalize();
        if (!DeckNetwork.TryResolveBindAddress(settings, out var address, out _, out var error))
        {
            hintLabel.Text = error + "\r\n고급 설정에서 연결 방식을 확인하세요.";
            return;
        }
        var host = address + ":" + settings.Port;
        if (fingerprint is null)
        {
            hintLabel.Text = "인증서를 준비하는 중입니다.";
            return;
        }
        try
        {
            var payload = FlowDeckQr.CreatePayload(host, fingerprint, token);
            var png = FlowDeckQr.CreatePng(payload, 4);
            using var stream = new MemoryStream(png);
            using var decoded = Image.FromStream(stream);
            qrBox.Image = new Bitmap(decoded);
            hintLabel.Text = "Android Flow Deck 설정에서 'PC QR 코드 촬영'으로\r\n이 QR을 스캔하세요.";
        }
        catch (Exception)
        {
            hintLabel.Text = "QR을 만들지 못했습니다.\r\n고급 설정에서 주소·토큰을 확인하세요.";
        }
    }

    private void OpenAdvanced()
    {
        using var advanced = new FlowDeckAdvancedForm(service, settings, saveSettings, applySettings)
        {
            TopMost = TopMost,
        };
        advanced.StartPosition = FormStartPosition.CenterParent;
        advanced.ShowDialog(this);
        RefreshStatus();
    }
}
