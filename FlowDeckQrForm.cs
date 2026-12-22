namespace CodexUsageWidget;

/// <summary>
/// 기본 연결 설정 창. QR 코드와 짧은 안내만 보여 주고, 수동·고급 설정은 '고급 설정…' 안에 접어 둔다.
/// </summary>
internal sealed class FlowDeckForm : Form
{
    private readonly FlowDeckService service;
    private readonly FlowDeckSettings settings;
    private readonly Func<bool> saveSettings;
    private readonly Func<Task> applySettings;
    private readonly Label statusLabel = new();
    private readonly PictureBox qrBox = new();
    private readonly Label addressLabel = new();
    private readonly Label hintLabel = new();
    private readonly Label warningLabel = new();
    private readonly Button advancedButton = new();
    private string? fingerprint;
    private bool disposed;

    internal bool HasQrImage => qrBox.Image is not null;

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
        ClientSize = new Size(450, 560);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        var title = new Label
        {
            Text = "PC 화면의 QR을 태블릿으로 촬영하세요",
            Location = new Point(20, 16),
            Size = new Size(410, 24),
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        Controls.Add(title);

        statusLabel.Location = new Point(20, 44);
        statusLabel.Size = new Size(410, 20);
        statusLabel.TextAlign = ContentAlignment.MiddleCenter;
        statusLabel.ForeColor = WidgetFormStyle.Muted;
        Controls.Add(statusLabel);

        qrBox.Location = new Point(65, 72);
        qrBox.Size = new Size(320, 320);
        qrBox.BackColor = Color.White;
        qrBox.BorderStyle = BorderStyle.FixedSingle;
        qrBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(qrBox);

        addressLabel.Location = new Point(20, 400);
        addressLabel.Size = new Size(410, 22);
        addressLabel.TextAlign = ContentAlignment.MiddleCenter;
        addressLabel.Font = new Font("Consolas", 10f, FontStyle.Bold);
        addressLabel.ForeColor = WidgetFormStyle.BrandColor;
        Controls.Add(addressLabel);

        hintLabel.Location = new Point(20, 426);
        hintLabel.Size = new Size(410, 40);
        hintLabel.TextAlign = ContentAlignment.MiddleCenter;
        hintLabel.ForeColor = WidgetFormStyle.Muted;
        hintLabel.Text = "Android Flow Deck 설정에서 'PC QR 코드 촬영'을 눌러\r\n이 QR을 찍으면 바로 연결됩니다.";
        Controls.Add(hintLabel);

        warningLabel.Location = new Point(20, 472);
        warningLabel.Size = new Size(410, 20);
        warningLabel.TextAlign = ContentAlignment.MiddleCenter;
        warningLabel.ForeColor = Color.FromArgb(173, 109, 20);
        warningLabel.Text = "QR에는 연결 토큰이 들어 있습니다. 화면 노출에 주의하세요.";
        Controls.Add(warningLabel);

        advancedButton.Text = "고급 설정…";
        advancedButton.Location = new Point(20, 510);
        advancedButton.Size = new Size(104, 32);
        advancedButton.Click += (_, _) => OpenAdvanced();
        Controls.Add(advancedButton);
        var closeButton = new Button { Text = "닫기", Location = new Point(346, 510), Size = new Size(84, 32) };
        closeButton.Click += (_, _) => Close();
        Controls.Add(closeButton);

        service.StatusChanged += OnServiceStatusChanged;
        FormClosed += (_, _) =>
        {
            service.StatusChanged -= OnServiceStatusChanged;
            disposed = true;
            qrBox.Image?.Dispose();
            qrBox.Image = null;
        };
        ResumeLayout(true);

        Shown += async (_, _) => await RefreshQrAsync();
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
        addressLabel.Text = "";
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
            addressLabel.Text = "PC 주소  " + host;
            hintLabel.Text = "Android Flow Deck 설정에서 'PC QR 코드 촬영'을 눌러\r\n이 QR을 찍으면 바로 연결됩니다.";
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
