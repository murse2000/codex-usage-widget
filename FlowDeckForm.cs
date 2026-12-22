using System.Globalization;

namespace CodexUsageWidget;

/// <summary>고급 설정: 연결 방식·인터페이스·ADB·포트·인증서·토큰·집중 모드를 관리한다.</summary>
internal sealed class FlowDeckAdvancedForm : Form
{
    private readonly FlowDeckService service;
    private readonly FlowDeckSettings settings;
    private readonly Func<bool> saveSettings;
    private readonly Func<Task> applySettings;

    private readonly CheckBox enabledBox = new();
    private readonly ComboBox modeBox = new();
    private readonly ComboBox interfaceBox = new();
    private readonly ComboBox deviceBox = new();
    private readonly TextBox portBox = new();
    private readonly Label usbNote = new();
    private readonly Label addressLabel = new();
    private readonly TextBox fingerprintBox = new();
    private readonly TextBox tokenBox = new();
    private readonly CheckBox showToken = new();
    private readonly ComboBox focusKind = new();
    private readonly ComboBox focusProgram = new();
    private readonly TextBox focusShortcut = new();
    private readonly Label statusLabel = new();
    private readonly Label errorLabel = new();
    private readonly Button saveButton = new();
    private readonly PictureBox qrBox = new();
    private readonly Label qrAddress = new();
    private readonly Label qrCaption = new();
    private string? currentToken;
    private bool busy;

    internal bool HasQrImage => qrBox.Image is not null;

    private sealed record InterfaceItem(DeckInterface Value)
    {
        public override string ToString() => $"{Value.Name} ({Value.Address})";
    }

    internal FlowDeckAdvancedForm(FlowDeckService service, FlowDeckSettings settings, Func<bool> saveSettings,
        Func<Task> applySettings)
    {
        this.service = service;
        this.settings = settings;
        this.saveSettings = saveSettings;
        this.applySettings = applySettings;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Flow Deck 고급 설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 700);
        BackColor = Color.FromArgb(244, 248, 255);
        ForeColor = WidgetFormStyle.TextColor;
        Font = new Font("Segoe UI", 9f);

        var y = 14;
        enabledBox.Text = "Flow Deck 연결 사용";
        enabledBox.AutoSize = true;
        enabledBox.Location = new Point(18, y);
        Controls.Add(enabledBox);
        y += 32;

        Controls.Add(LabelAt("연결 방식", 18, y));
        modeBox.DropDownStyle = ComboBoxStyle.DropDownList;
        modeBox.Items.Add("Wi-Fi / USB 테더링 (사설 인터페이스에만 바인드)");
        modeBox.Items.Add("USB 디버깅 (PC 루프백 + adb reverse)");
        modeBox.Location = new Point(140, y - 2);
        modeBox.Width = 470;
        Controls.Add(modeBox);
        y += 34;

        Controls.Add(LabelAt("사설 인터페이스", 18, y));
        interfaceBox.DropDownStyle = ComboBoxStyle.DropDownList;
        interfaceBox.Location = new Point(140, y - 2);
        interfaceBox.Width = 380;
        Controls.Add(interfaceBox);
        var refreshInterfaces = new Button { Text = "새로고침", Location = new Point(528, y - 3), Size = new Size(82, 26) };
        refreshInterfaces.Click += (_, _) => LoadInterfaces();
        Controls.Add(refreshInterfaces);
        y += 34;

        Controls.Add(LabelAt("ADB 대상 기기", 18, y));
        deviceBox.DropDownStyle = ComboBoxStyle.DropDown;
        deviceBox.Location = new Point(140, y - 2);
        deviceBox.Width = 380;
        Controls.Add(deviceBox);
        var refreshDevices = new Button { Text = "기기 새로고침", Location = new Point(528, y - 3), Size = new Size(82, 26) };
        refreshDevices.Click += async (_, _) => await LoadDevicesAsync();
        Controls.Add(refreshDevices);
        y += 28;

        usbNote.AutoSize = false;
        usbNote.Location = new Point(18, y);
        usbNote.Size = new Size(600, 46);
        usbNote.ForeColor = WidgetFormStyle.Muted;
        usbNote.Text = "USB 디버깅 방식은 PC가 127.0.0.1:8765에 열리고 선택한 기기에 adb reverse tcp:8765 tcp:8765를 적용합니다.\r\n" +
            "일반 USB 케이블만 연결해서는 동작하지 않습니다. Android 앱은 ADB 작업을 하지 않으며 태블릿 주소는 127.0.0.1:8765입니다.";
        Controls.Add(usbNote);
        y += 50;

        Controls.Add(LabelAt("포트", 18, y));
        portBox.Location = new Point(140, y - 3);
        portBox.Width = 80;
        portBox.MaxLength = 5;
        Controls.Add(portBox);
        addressLabel.AutoSize = true;
        addressLabel.Location = new Point(240, y);
        addressLabel.ForeColor = WidgetFormStyle.BrandColor;
        Controls.Add(addressLabel);
        y += 36;

        Controls.Add(LabelAt("인증서 지문 (SHA-256)", 18, y));
        y += 22;
        fingerprintBox.ReadOnly = true;
        fingerprintBox.Location = new Point(18, y);
        fingerprintBox.Width = 510;
        fingerprintBox.Font = new Font("Consolas", 9f);
        Controls.Add(fingerprintBox);
        var copyPin = new Button { Text = "복사", Location = new Point(534, y - 2), Size = new Size(76, 26) };
        copyPin.Click += (_, _) => CopyText(fingerprintBox.Text, "지문을 복사했습니다.");
        Controls.Add(copyPin);
        y += 32;
        var regenerate = new Button { Text = "인증서 재발급", Location = new Point(18, y), Size = new Size(120, 27) };
        regenerate.Click += async (_, _) => await RegenerateAsync();
        Controls.Add(regenerate);
        var pinNote = new Label
        {
            AutoSize = true,
            Location = new Point(150, y + 5),
            ForeColor = WidgetFormStyle.Muted,
            Text = "재발급하면 지문이 바뀌므로 태블릿에 새 지문을 다시 등록해야 합니다.",
        };
        Controls.Add(pinNote);
        y += 40;

        Controls.Add(LabelAt("연결 토큰", 18, y));
        y += 22;
        tokenBox.ReadOnly = true;
        tokenBox.Location = new Point(18, y);
        tokenBox.Width = 440;
        tokenBox.UseSystemPasswordChar = true;
        tokenBox.Font = new Font("Consolas", 9f);
        Controls.Add(tokenBox);
        showToken.Text = "표시";
        showToken.AutoSize = true;
        showToken.Location = new Point(466, y + 3);
        showToken.CheckedChanged += (_, _) => tokenBox.UseSystemPasswordChar = !showToken.Checked;
        Controls.Add(showToken);
        var copyToken = new Button { Text = "복사", Location = new Point(534, y - 2), Size = new Size(76, 26) };
        copyToken.Click += (_, _) => { if (currentToken is not null) CopyText(currentToken, "토큰을 복사했습니다."); };
        Controls.Add(copyToken);
        y += 32;
        var issueToken = new Button { Text = "토큰 발급", Location = new Point(18, y), Size = new Size(100, 27) };
        issueToken.Click += async (_, _) => await IssueTokenAsync();
        var revokeToken = new Button { Text = "토큰 폐기", Location = new Point(124, y), Size = new Size(100, 27) };
        revokeToken.Click += async (_, _) => await RevokeTokenAsync();
        Controls.Add(issueToken);
        Controls.Add(revokeToken);
        var tokenNote = new Label
        {
            AutoSize = true,
            Location = new Point(236, y + 5),
            ForeColor = WidgetFormStyle.Muted,
            Text = "토큰을 바꾸거나 폐기하면 연결된 태블릿이 즉시 끊깁니다.",
        };
        Controls.Add(tokenNote);
        y += 42;

        Controls.Add(LabelAt("집중 모드 동작", 18, y));
        focusKind.DropDownStyle = ComboBoxStyle.DropDownList;
        focusKind.Items.Add("사용 안 함");
        focusKind.Items.Add("등록된 프로그램 실행");
        focusKind.Items.Add("단축키 보내기");
        focusKind.Location = new Point(140, y - 2);
        focusKind.Width = 180;
        focusKind.SelectedIndexChanged += (_, _) => UpdateFocusControls();
        Controls.Add(focusKind);
        focusProgram.DropDownStyle = ComboBoxStyle.DropDownList;
        focusProgram.Location = new Point(330, y - 2);
        focusProgram.Width = 150;
        Controls.Add(focusProgram);
        focusShortcut.Location = new Point(330, y - 2);
        focusShortcut.Width = 150;
        Controls.Add(focusShortcut);
        y += 30;
        var focusNote = new Label
        {
            AutoSize = false,
            Location = new Point(18, y),
            Size = new Size(600, 18),
            ForeColor = WidgetFormStyle.Muted,
            Text = "설정한 동작이 없으면 태블릿의 집중 모드 버튼은 실패로 응답합니다. 실행할 때마다 표시 상태가 전환됩니다.",
        };
        Controls.Add(focusNote);
        y += 30;

        Controls.Add(LabelAt("연결 상태", 18, y));
        statusLabel.AutoSize = false;
        statusLabel.Location = new Point(18, y + 20);
        statusLabel.Size = new Size(600, 20);
        statusLabel.ForeColor = WidgetFormStyle.BrandColor;
        Controls.Add(statusLabel);
        y += 48;
        errorLabel.AutoSize = false;
        errorLabel.Location = new Point(18, y);
        errorLabel.Size = new Size(600, 20);
        errorLabel.ForeColor = Color.FromArgb(196, 55, 68);
        Controls.Add(errorLabel);
        y += 26;

        saveButton.Text = "저장하고 적용";
        saveButton.Location = new Point(18, y);
        saveButton.Size = new Size(120, 30);
        saveButton.Click += async (_, _) => await SaveAsync();
        Controls.Add(saveButton);
        var closeButton = new Button { Text = "닫기", Location = new Point(144, y), Size = new Size(80, 30) };
        closeButton.Click += (_, _) => Close();
        Controls.Add(closeButton);

        // 태블릿에서 촬영해 주소·지문·토큰을 한 번에 등록하는 QR 패널
        var qrTitle = LabelAt("태블릿에서 QR 촬영", 664, 18);
        qrTitle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        Controls.Add(qrTitle);
        qrBox.Location = new Point(664, 46);
        qrBox.Size = new Size(290, 290);
        qrBox.BackColor = Color.White;
        qrBox.BorderStyle = BorderStyle.FixedSingle;
        qrBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(qrBox);
        qrAddress.Location = new Point(664, 344);
        qrAddress.Size = new Size(290, 20);
        qrAddress.Font = new Font("Consolas", 9f);
        qrAddress.ForeColor = WidgetFormStyle.BrandColor;
        Controls.Add(qrAddress);
        qrCaption.AutoSize = false;
        qrCaption.Location = new Point(664, 370);
        qrCaption.Size = new Size(290, 96);
        qrCaption.ForeColor = WidgetFormStyle.Muted;
        qrCaption.Text = "Android Flow Deck의 연결 설정에서 'PC QR 코드 촬영'을 누르고 이 QR을 찍으면 주소·지문·토큰이 자동으로 저장되고 바로 연결됩니다.";
        Controls.Add(qrCaption);
        var qrWarning = new Label
        {
            AutoSize = false,
            Location = new Point(664, 476),
            Size = new Size(290, 60),
            ForeColor = Color.FromArgb(173, 109, 20),
            Text = "QR에는 인증서 지문과 연결 토큰이 들어 있습니다. 다른 사람이 촬영하지 않도록 화면 노출에 주의하세요.",
        };
        Controls.Add(qrWarning);
        var qrHelp = new Label
        {
            AutoSize = false,
            Location = new Point(664, 548),
            Size = new Size(290, 60),
            ForeColor = WidgetFormStyle.Muted,
            Text = "USB 디버깅 모드에서는 127.0.0.1:8765 주소로 QR이 만들어집니다. 먼저 PC에서 '저장하고 적용'을 눌러 adb reverse가 적용되게 하세요.",
        };
        Controls.Add(qrHelp);

        // 초기 값
        enabledBox.Checked = settings.Enabled;
        modeBox.SelectedIndex = settings.Mode == FlowDeckMode.UsbDebugging ? 1 : 0;
        portBox.Text = settings.Port.ToString(CultureInfo.InvariantCulture);
        modeBox.SelectedIndexChanged += (_, _) => { UpdateAddressPreview(); UpdateModeControls(); };
        interfaceBox.SelectedIndexChanged += (_, _) => UpdateAddressPreview();
        portBox.TextChanged += (_, _) => UpdateAddressPreview();
        LoadInterfaces();
        if (!string.IsNullOrWhiteSpace(settings.AdbSerial)) deviceBox.Text = settings.AdbSerial;
        focusProgram.Items.Clear();
        foreach (var entry in service.Programs.Entries) focusProgram.Items.Add(entry.Id);
        if (string.IsNullOrWhiteSpace(settings.FocusProgramId) && string.IsNullOrWhiteSpace(settings.FocusShortcut))
            focusKind.SelectedIndex = 0;
        else if (!string.IsNullOrWhiteSpace(settings.FocusProgramId))
        {
            focusKind.SelectedIndex = 1;
            focusProgram.SelectedItem = settings.FocusProgramId;
        }
        else
        {
            focusKind.SelectedIndex = 2;
            focusShortcut.Text = settings.FocusShortcut ?? "";
        }
        currentToken = service.Store.LoadToken();
        ShowToken();
        UpdateAddressPreview();
        UpdateModeControls();
        UpdateFocusControls();
        RefreshStatus();
        service.StatusChanged += OnServiceStatusChanged;
        FormClosed += (_, _) =>
        {
            service.StatusChanged -= OnServiceStatusChanged;
            qrBox.Image?.Dispose();
            qrBox.Image = null;
        };
        ResumeLayout(true);

        Shown += async (_, _) =>
        {
            await LoadFingerprintAsync();
            if (modeBox.SelectedIndex == 1) await LoadDevicesAsync();
        };
    }

    private static Label LabelAt(string text, int x, int y) => new()
    {
        Text = text,
        AutoSize = true,
        Location = new Point(x, y),
        ForeColor = WidgetFormStyle.TextColor,
    };

    private void LoadInterfaces()
    {
        var previous = (interfaceBox.SelectedItem as InterfaceItem)?.Value.Id ?? settings.InterfaceId;
        interfaceBox.Items.Clear();
        foreach (var item in DeckNetwork.GetPrivateInterfaces()) interfaceBox.Items.Add(new InterfaceItem(item));
        var index = 0;
        for (var i = 0; i < interfaceBox.Items.Count; i++)
        {
            if (interfaceBox.Items[i] is InterfaceItem item && item.Value.Id == previous) { index = i; break; }
        }
        if (interfaceBox.Items.Count > 0) interfaceBox.SelectedIndex = index;
        UpdateAddressPreview();
    }

    private string? CurrentAddress()
    {
        if (!int.TryParse(portBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535) return null;
        if (modeBox.SelectedIndex == 1) return "127.0.0.1:" + port;
        return interfaceBox.SelectedItem is InterfaceItem item ? $"{item.Value.Address}:{port}" : null;
    }

    private void RefreshQr()
    {
        if (qrBox.IsDisposed) return;
        var previous = qrBox.Image;
        qrBox.Image = null;
        previous?.Dispose();
        var address = CurrentAddress();
        var pin = fingerprintBox.Text.Trim();
        if (address is null || pin.Length != 64 || currentToken is null)
        {
            qrAddress.Text = currentToken is null ? "연결 토큰을 발급하면 QR이 표시됩니다." : "";
            return;
        }
        try
        {
            var payload = FlowDeckQr.CreatePayload(address, pin, currentToken);
            var png = FlowDeckQr.CreatePng(payload, 4);
            using var stream = new MemoryStream(png);
            using var decoded = Image.FromStream(stream);
            if (decoded.Width > qrBox.Width || decoded.Height > qrBox.Height)
            {
                png = FlowDeckQr.CreatePng(payload, 3);
                using var smallerStream = new MemoryStream(png);
                using var smaller = Image.FromStream(smallerStream);
                qrBox.Image = new Bitmap(smaller);
            }
            else
            {
                qrBox.Image = new Bitmap(decoded);
            }
            qrAddress.Text = "주소 " + address;
        }
        catch (Exception)
        {
            qrAddress.Text = "QR을 만들지 못했습니다.";
        }
    }

    private void UpdateAddressPreview()
    {
        if (addressLabel is null || modeBox.SelectedIndex < 0) return;
        var address = CurrentAddress();
        if (modeBox.SelectedIndex == 1)
        {
            var port = int.TryParse(portBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 1 and <= 65535
                ? parsed : 8765;
            addressLabel.Text = $"태블릿 입력 주소 127.0.0.1:{port}";
        }
        else if (interfaceBox.SelectedItem is InterfaceItem item)
        {
            var port = int.TryParse(portBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 1 and <= 65535
                ? parsed : 8765;
            addressLabel.Text = $"태블릿 입력 주소 {item.Value.Address}:{port}";
        }
        else
        {
            addressLabel.Text = "선택할 사설 IPv4 인터페이스가 없습니다.";
        }
        _ = address;
        RefreshQr();
    }

    private void UpdateModeControls()
    {
        var usb = modeBox.SelectedIndex == 1;
        interfaceBox.Enabled = !usb;
        usbNote.ForeColor = usb ? WidgetFormStyle.TextColor : WidgetFormStyle.Muted;
    }

    private void UpdateFocusControls()
    {
        focusProgram.Visible = focusKind.SelectedIndex == 1;
        focusShortcut.Visible = focusKind.SelectedIndex == 2;
    }

    private void ShowToken()
    {
        tokenBox.Text = currentToken ?? "토큰 없음 (Flow Deck을 켜면 자동 발급)";
        RefreshQr();
    }

    private async Task LoadFingerprintAsync()
    {
        try
        {
            var fingerprint = await service.GetFingerprintAsync();
            if (!IsDisposed)
            {
                fingerprintBox.Text = fingerprint;
                RefreshQr();
            }
        }
        catch (Exception)
        {
            if (!IsDisposed) errorLabel.Text = "인증서를 준비하지 못했습니다.";
        }
    }

    private async Task LoadDevicesAsync()
    {
        var adb = AdbHelper.FindAdb();
        if (adb is null)
        {
            errorLabel.Text = "adb.exe를 찾을 수 없습니다. Android SDK platform-tools 경로를 확인하세요.";
            return;
        }
        var devices = await Task.Run(() => AdbHelper.ListDevices(adb));
        if (IsDisposed) return;
        var previous = deviceBox.Text;
        deviceBox.Items.Clear();
        foreach (var device in devices)
            deviceBox.Items.Add(device.Online ? $"{device.Serial} ({device.State})" : $"{device.Serial} ({device.State})");
        if (!string.IsNullOrWhiteSpace(previous)) deviceBox.Text = previous;
        else if (devices.Count > 0) deviceBox.Text = devices[0].Serial;
        errorLabel.Text = devices.Count == 0
            ? "ADB에 연결된 기기가 없습니다. USB 디버깅 또는 무선 디버깅을 확인하세요."
            : "";
    }

    private static string NormalizeSerial(string text)
    {
        var trimmed = text.Trim();
        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private async Task SaveAsync()
    {
        if (busy) return;
        errorLabel.Text = "";
        if (!int.TryParse(portBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            errorLabel.Text = "포트는 1~65535 사이의 정수여야 합니다.";
            return;
        }
        var usb = modeBox.SelectedIndex == 1;
        var selectedInterface = (interfaceBox.SelectedItem as InterfaceItem)?.Value.Id;
        if (!usb && selectedInterface is null)
        {
            errorLabel.Text = "Wi-Fi 또는 USB 테더링의 사설 인터페이스가 필요합니다.";
            return;
        }
        string? focusProgramId = null;
        string? focusShortcutValue = null;
        if (focusKind.SelectedIndex == 1)
        {
            focusProgramId = focusProgram.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(focusProgramId)) { errorLabel.Text = "집중 모드로 실행할 등록 프로그램을 고르세요."; return; }
        }
        else if (focusKind.SelectedIndex == 2)
        {
            focusShortcutValue = focusShortcut.Text.Trim();
            if (!KeyCombination.TryParse(focusShortcutValue, out _))
            {
                errorLabel.Text = "집중 모드 단축키 형식이 올바르지 않습니다. 예: Ctrl+Alt+M";
                return;
            }
        }

        busy = true;
        saveButton.Enabled = false;
        try
        {
            settings.Enabled = enabledBox.Checked;
            settings.Mode = usb ? FlowDeckMode.UsbDebugging : FlowDeckMode.WiFi;
            settings.Port = port;
            settings.InterfaceId = usb ? settings.InterfaceId : selectedInterface;
            settings.AdbSerial = usb ? NormalizeSerial(deviceBox.Text) : settings.AdbSerial;
            if (settings.AdbSerial?.Length == 0) settings.AdbSerial = null;
            settings.FocusProgramId = focusProgramId;
            settings.FocusShortcut = focusShortcutValue;
            if (!saveSettings())
            {
                errorLabel.Text = "설정 저장 실패";
                return;
            }
            statusLabel.Text = "적용 중…";
            await applySettings();
            RefreshStatus();
        }
        finally
        {
            busy = false;
            if (!IsDisposed) saveButton.Enabled = true;
        }
    }

    private async Task IssueTokenAsync()
    {
        if (busy) return;
        if (currentToken is not null && MessageBox.Show(this,
                "새 토큰을 발급하면 기존 토큰과 연결된 태블릿이 끊깁니다. 계속할까요?", "Flow Deck 토큰",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true;
        try
        {
            currentToken = await service.IssueTokenAsync();
            ShowToken();
            RefreshStatus();
        }
        catch (Exception)
        {
            errorLabel.Text = "토큰을 발급하지 못했습니다.";
        }
        finally { busy = false; }
    }

    private async Task RevokeTokenAsync()
    {
        if (busy) return;
        if (MessageBox.Show(this, "토큰을 폐기하면 태블릿이 더 이상 연결할 수 없습니다. 계속할까요?", "Flow Deck 토큰",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true;
        try
        {
            await service.RevokeTokenAsync();
            currentToken = null;
            ShowToken();
            RefreshStatus();
        }
        catch (Exception)
        {
            errorLabel.Text = "토큰을 폐기하지 못했습니다.";
        }
        finally { busy = false; }
    }

    private async Task RegenerateAsync()
    {
        if (busy) return;
        if (MessageBox.Show(this, "인증서를 재발급하면 지문이 바뀌어 태블릿에 다시 등록해야 합니다. 계속할까요?", "Flow Deck 인증서",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        busy = true;
        try
        {
            await service.RegenerateIdentityAsync();
            await LoadFingerprintAsync();
            RefreshStatus();
        }
        catch (Exception)
        {
            errorLabel.Text = "인증서를 재발급하지 못했습니다.";
        }
        finally { busy = false; }
    }

    private void CopyText(string text, string message)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
            errorLabel.ForeColor = WidgetFormStyle.Accent;
            errorLabel.Text = message;
        }
        catch (Exception)
        {
            errorLabel.ForeColor = Color.FromArgb(196, 55, 68);
            errorLabel.Text = "클립보드에 복사하지 못했습니다.";
        }
    }

    private void OnServiceStatusChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke((Action)RefreshStatus); }
        catch (Exception) { }
    }

    private void RefreshStatus()
    {
        if (IsDisposed) return;
        statusLabel.Text = service.StatusText;
    }
}
