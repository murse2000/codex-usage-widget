using System.Drawing.Drawing2D;

namespace CodexUsageWidget;

/// <summary>
/// 버튼 편집 작업대. 왼쪽 6열 보드에서 타일을 드래그·리사이즈하고,
/// 오른쪽 인스펙터에서 이름·종류·값·아이콘·이미지·너비를 즉시 편집한다.
/// </summary>
internal sealed class FlowDeckLayoutForm : Form
{
    private static readonly Color PageColor = Color.FromArgb(237, 243, 251);
    private static readonly Color Ink = Color.FromArgb(27, 42, 65);
    private static readonly Color Muted = Color.FromArgb(95, 115, 144);
    private static readonly Color Accent = Color.FromArgb(8, 124, 255);
    private static readonly Color AccentSoft = Color.FromArgb(228, 241, 255);
    private static readonly Color Border = Color.FromArgb(214, 226, 243);
    private static readonly Color Danger = Color.FromArgb(200, 55, 68);

    private readonly FlowDeckService service;
    private readonly DeckLayoutCanvas canvas = new();
    private readonly Panel scrollPanel = new();
    private readonly Label countLabel = new();
    private readonly Label statusLabel = new();
    private readonly Button[] profileButtons = new Button[DeckProtocol.ProfileNames.Length];

    private readonly Button addButton = new();
    private readonly Button sendButton = new();
    private readonly Button resetButton = new();
    private readonly Button duplicateTileButton = new();
    private readonly Button deleteTileButton = new();
    private readonly Button selectImageButton = new();
    private readonly Button clearImageButton = new();
    private readonly Button manageProgramsButton = new();

    private readonly Label inspectorHint = new();
    private readonly TextBox nameBox = new();
    private readonly ComboBox kindBox = new();
    private readonly Label valueLabel = new();
    private readonly TextBox valueBox = new();
    private readonly ComboBox commandBox = new();
    private readonly ComboBox programBox = new();
    private readonly Label noValueLabel = new();
    private readonly ComboBox iconBox = new();
    private readonly PictureBox imagePreview = new();
    private readonly NumericUpDown spanBox = new();
    private readonly Label errorLabel = new();

    private readonly Dictionary<int, List<DeckTile>> working = new();
    private readonly ContextMenuStrip menu = new();
    private string selectedImage = "";
    private string launchValue = "";
    private bool loadingInspector;
    private int activeProfile;

    internal bool AllActionButtonsAttached => AllButtonsInForm();

    internal bool IsWorkbenchVisible
        => addButton.Visible && sendButton.Visible && nameBox.Visible && canvas.Visible && kindBox.Visible && spanBox.Visible;

    private bool AllButtonsInForm()
    {
        var all = new List<Control>();
        void Collect(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                all.Add(child);
                Collect(child);
            }
        }
        Collect(this);
        return new Control[]
        {
            addButton, sendButton, resetButton, duplicateTileButton, deleteTileButton,
            selectImageButton, clearImageButton, manageProgramsButton, nameBox, kindBox,
            valueBox, commandBox, programBox, iconBox, spanBox,
        }.All(all.Contains);
    }

    private sealed record ProgramChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal FlowDeckLayoutForm(FlowDeckService service)
    {
        this.service = service;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Flow Deck 버튼 편집";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1080, 680);
        MinimumSize = new Size(940, 600);
        BackColor = PageColor;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;

        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White };
        var headerLine = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Border };
        header.Controls.Add(headerLine);
        var title = new Label
        {
            Text = "버튼 편집",
            Location = new Point(22, 18),
            AutoSize = true,
            Font = new Font("Segoe UI", 13f, FontStyle.Bold),
            ForeColor = Ink,
        };
        header.Controls.Add(title);
        var tabs = new Panel { Location = new Point(150, 15), Size = new Size(236, 34), BackColor = Color.FromArgb(239, 245, 253) };
        for (var i = 0; i < profileButtons.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Text = DeckProtocol.ProfileNames[i],
                Location = new Point(i * 78 + 2, 2),
                Size = new Size(74, 30),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                TabStop = true,
            };
            button.FlatAppearance.BorderSize = 0;
            button.Click += (_, _) => SwitchProfile(index);
            profileButtons[i] = button;
            tabs.Controls.Add(button);
        }
        header.Controls.Add(tabs);
        countLabel.Location = new Point(402, 23);
        countLabel.AutoSize = true;
        countLabel.ForeColor = Muted;
        header.Controls.Add(countLabel);

        var headerActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 560,
            Height = 62,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 14, 18, 0),
        };
        var closeButton = StyledButton("닫기", false);
        closeButton.Click += (_, _) => Close();
        headerActions.Controls.Add(closeButton);
        resetButton.Text = "초기화";
        StyleButton(resetButton, false);
        resetButton.Click += (_, _) => ResetProfile();
        headerActions.Controls.Add(resetButton);
        sendButton.Text = "태블릿으로 전송";
        StyleButton(sendButton, true);
        sendButton.Width = 126;
        sendButton.Click += (_, _) => SendOffer();
        headerActions.Controls.Add(sendButton);
        addButton.Text = "＋ 버튼 추가";
        StyleButton(addButton, false);
        addButton.ForeColor = Accent;
        addButton.Width = 104;
        addButton.Click += (_, _) => AddTile();
        headerActions.Controls.Add(addButton);
        header.Controls.Add(headerActions);

        var statusBar = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Color.FromArgb(232, 239, 249) };
        statusLabel.Location = new Point(22, 8);
        statusLabel.Size = new Size(1030, 18);
        statusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right;
        statusLabel.ForeColor = Muted;
        statusBar.Controls.Add(statusLabel);

        var workspace = new Panel { Dock = DockStyle.Fill, BackColor = PageColor };
        var inspector = BuildInspector();
        workspace.Controls.Add(inspector);
        var divider = new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Border };
        workspace.Controls.Add(divider);
        var canvasArea = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(232, 240, 251) };
        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 34,
            Padding = new Padding(20, 9, 0, 0),
            ForeColor = Muted,
            BackColor = Color.Transparent,
            Text = "타일을 끌어 순서를 바꾸고, 오른쪽 가장자리를 끌어 너비를 조절하세요. 두 번 클릭하면 오른쪽에서 이름을 바로 고칠 수 있습니다.",
        };
        scrollPanel.Dock = DockStyle.Fill;
        scrollPanel.AutoScroll = true;
        scrollPanel.BackColor = Color.FromArgb(232, 240, 251);
        scrollPanel.Controls.Add(canvas);
        canvas.ContentSizeChanged += PositionCanvas;
        scrollPanel.Resize += (_, _) => PositionCanvas();
        canvas.SelectionChanged += () =>
        {
            LoadInspector();
            UpdateActionButtons();
        };
        canvas.TilesChanged += OnCanvasTilesChanged;
        canvas.EditRequested += _ =>
        {
            nameBox.Focus();
            nameBox.SelectAll();
        };
        canvas.AddRequested += AddTile;
        canvas.DeleteRequested += RemoveTile;
        var menu = BuildContextMenu();
        canvas.ContextMenuStrip = menu;
        canvasArea.Controls.Add(scrollPanel);
        canvasArea.Controls.Add(hint);
        workspace.Controls.Add(canvasArea);

        Controls.Add(workspace);
        Controls.Add(statusBar);
        Controls.Add(header);

        canvas.ContextMenuStrip = menu;
        activeProfile = 0;
        SwitchProfile(0);
        ResumeLayout(true);
    }

    private Panel BuildInspector()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Right,
            Width = 350,
            BackColor = Color.White,
            AutoScroll = true,
        };
        var heading = new Label
        {
            Text = "선택한 버튼",
            Location = new Point(22, 18),
            AutoSize = true,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            ForeColor = Ink,
        };
        panel.Controls.Add(heading);
        inspectorHint.Location = new Point(22, 46);
        inspectorHint.Size = new Size(306, 18);
        inspectorHint.ForeColor = Muted;
        inspectorHint.Text = "타일을 선택하거나 + 버튼 추가를 누르세요.";
        panel.Controls.Add(inspectorHint);

        panel.Controls.Add(FieldLabel("이름", 76));
        nameBox.Location = new Point(22, 96);
        nameBox.Width = 300;
        nameBox.MaxLength = 16;
        nameBox.BorderStyle = BorderStyle.FixedSingle;
        nameBox.Font = new Font("Segoe UI", 10f);
        nameBox.TextChanged += (_, _) => ApplyFromInspector();
        panel.Controls.Add(nameBox);

        panel.Controls.Add(FieldLabel("종류", 134));
        kindBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var kind in DeckProtocol.Kinds) kindBox.Items.Add(KindLabel(kind));
        kindBox.Location = new Point(22, 154);
        kindBox.Width = 300;
        kindBox.SelectedIndexChanged += (_, _) => OnKindChanged();
        panel.Controls.Add(kindBox);

        valueLabel.Location = new Point(22, 192);
        valueLabel.AutoSize = true;
        valueLabel.ForeColor = Muted;
        valueLabel.Font = new Font("Segoe UI", 8.5f);
        valueLabel.Text = "값";
        panel.Controls.Add(valueLabel);

        valueBox.Location = new Point(22, 212);
        valueBox.Width = 300;
        valueBox.MaxLength = 64;
        valueBox.BorderStyle = BorderStyle.FixedSingle;
        valueBox.TextChanged += (_, _) => ApplyFromInspector();
        panel.Controls.Add(valueBox);

        commandBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var command in DeckProtocol.TransportCommands) commandBox.Items.Add(command);
        commandBox.Location = new Point(22, 212);
        commandBox.Width = 300;
        commandBox.SelectedIndexChanged += (_, _) => ApplyFromInspector();
        panel.Controls.Add(commandBox);

        programBox.DropDownStyle = ComboBoxStyle.DropDownList;
        programBox.Location = new Point(22, 212);
        programBox.Width = 216;
        programBox.SelectedIndexChanged += (_, _) =>
        {
            if (!loadingInspector && programBox.SelectedItem is ProgramChoice choice)
            {
                launchValue = choice.Id;
                ApplyFromInspector();
            }
        };
        panel.Controls.Add(programBox);
        manageProgramsButton.Text = "관리…";
        manageProgramsButton.Location = new Point(244, 211);
        manageProgramsButton.Size = new Size(78, 28);
        StyleButton(manageProgramsButton, false);
        manageProgramsButton.Click += (_, _) => ManagePrograms();
        panel.Controls.Add(manageProgramsButton);

        noValueLabel.Location = new Point(22, 216);
        noValueLabel.AutoSize = true;
        noValueLabel.ForeColor = Muted;
        noValueLabel.Text = "이 버튼은 값이 필요 없습니다.";
        panel.Controls.Add(noValueLabel);

        panel.Controls.Add(FieldLabel("아이콘", 254));
        iconBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var icon in DeckProtocol.Icons) iconBox.Items.Add(icon);
        iconBox.Location = new Point(22, 274);
        iconBox.Width = 180;
        iconBox.SelectedIndexChanged += (_, _) =>
        {
            if (loadingInspector) return;
            selectedImage = "";
            UpdateImagePreview();
            ApplyFromInspector();
        };
        panel.Controls.Add(iconBox);
        imagePreview.Location = new Point(214, 270);
        imagePreview.Size = new Size(46, 46);
        imagePreview.BackColor = Color.FromArgb(247, 250, 255);
        imagePreview.BorderStyle = BorderStyle.FixedSingle;
        imagePreview.SizeMode = PictureBoxSizeMode.Zoom;
        panel.Controls.Add(imagePreview);
        selectImageButton.Text = "이미지 선택…";
        selectImageButton.Location = new Point(22, 326);
        selectImageButton.Size = new Size(146, 30);
        StyleButton(selectImageButton, false);
        selectImageButton.Click += (_, _) => SelectImage();
        panel.Controls.Add(selectImageButton);
        clearImageButton.Text = "이미지 해제";
        clearImageButton.Location = new Point(174, 326);
        clearImageButton.Size = new Size(100, 30);
        StyleButton(clearImageButton, false);
        clearImageButton.Click += (_, _) =>
        {
            selectedImage = "";
            UpdateImagePreview();
            ApplyFromInspector();
        };
        panel.Controls.Add(clearImageButton);
        var imageHint = new Label
        {
            Location = new Point(22, 362),
            Size = new Size(300, 16),
            ForeColor = Muted,
            Font = new Font("Segoe UI", 7.5f),
            Text = "PNG·JPG·GIF·BMP·SVG·WebP · 기본 아이콘을 고르면 이미지가 해제됩니다.",
        };
        panel.Controls.Add(imageHint);

        panel.Controls.Add(FieldLabel("너비", 388));
        spanBox.Location = new Point(22, 408);
        spanBox.Width = 70;
        spanBox.Minimum = 1;
        spanBox.Maximum = 6;
        spanBox.Value = 1;
        spanBox.ValueChanged += (_, _) => ApplyFromInspector();
        panel.Controls.Add(spanBox);
        var spanHint = new Label
        {
            Location = new Point(104, 412),
            AutoSize = true,
            ForeColor = Muted,
            Font = new Font("Segoe UI", 7.5f),
            Text = "1~6칸 · 미디어·볼륨은 최소 2칸",
        };
        panel.Controls.Add(spanHint);

        errorLabel.Location = new Point(22, 446);
        errorLabel.Size = new Size(300, 34);
        errorLabel.ForeColor = Danger;
        panel.Controls.Add(errorLabel);

        duplicateTileButton.Text = "복제";
        duplicateTileButton.Location = new Point(22, 492);
        duplicateTileButton.Size = new Size(146, 32);
        StyleButton(duplicateTileButton, false);
        duplicateTileButton.Click += (_, _) => DuplicateTile();
        panel.Controls.Add(duplicateTileButton);
        deleteTileButton.Text = "삭제";
        deleteTileButton.Location = new Point(174, 492);
        deleteTileButton.Size = new Size(100, 32);
        StyleButton(deleteTileButton, false);
        deleteTileButton.ForeColor = Danger;
        deleteTileButton.Click += (_, _) => RemoveTile();
        panel.Controls.Add(deleteTileButton);
        return panel;
    }

    private static Label FieldLabel(string text, int y) => new()
    {
        Text = text,
        Location = new Point(22, y),
        AutoSize = true,
        ForeColor = Muted,
        Font = new Font("Segoe UI", 8.5f),
    };

    private static Button StyledButton(string text, bool primary)
    {
        var button = new Button { Text = text, Width = 78, Height = 32, Margin = new Padding(8, 0, 0, 0) };
        StyleButton(button, primary);
        return button;
    }

    private static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.Cursor = Cursors.Hand;
        button.Font = new Font("Segoe UI", 9f, primary ? FontStyle.Bold : FontStyle.Regular);
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = Border;
        if (primary)
        {
            button.BackColor = Accent;
            button.ForeColor = Color.White;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 106, 224);
        }
        else
        {
            button.BackColor = Color.White;
            button.ForeColor = Ink;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(239, 245, 253);
        }
        button.UseVisualStyleBackColor = false;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var duplicateItem = new ToolStripMenuItem("복제", null, (_, _) => DuplicateTile());
        var deleteItem = new ToolStripMenuItem("삭제", null, (_, _) => RemoveTile());
        var upItem = new ToolStripMenuItem("앞으로 이동", null, (_, _) => MoveTile(-1));
        var downItem = new ToolStripMenuItem("뒤로 이동", null, (_, _) => MoveTile(1));
        menu.Items.Add(duplicateItem);
        menu.Items.Add(deleteItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(upItem);
        menu.Items.Add(downItem);
        menu.Opening += (_, _) =>
        {
            var tiles = Current;
            var index = canvas.SelectedIndex;
            var has = index >= 0 && index < tiles.Count;
            duplicateItem.Enabled = deleteItem.Enabled = has;
            upItem.Enabled = has && index > 0;
            downItem.Enabled = has && index < tiles.Count - 1;
        };
        return menu;
    }

    private List<DeckTile> Current => working[activeProfile];

    private DeckTile? SelectedTile
        => canvas.SelectedIndex >= 0 && canvas.SelectedIndex < canvas.Tiles.Count
            ? canvas.Tiles[canvas.SelectedIndex]
            : null;

    private string SelectedKind => DeckProtocol.Kinds[Math.Max(0, kindBox.SelectedIndex)];

    private void PositionCanvas()
    {
        var available = scrollPanel.ClientSize.Width - (scrollPanel.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0);
        var x = Math.Max(18, (available - canvas.Width) / 2);
        canvas.Location = new Point(x, 10);
        scrollPanel.AutoScrollMinSize = new Size(0, canvas.Height + 20);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        menu.Dispose();
        imagePreview.Image?.Dispose();
        base.OnFormClosed(e);
    }

    private void SwitchProfile(int profile)
    {
        if (profile < 0 || profile >= DeckProtocol.ProfileNames.Length) return;
        activeProfile = profile;
        StyleProfileTabs();
        if (!working.TryGetValue(profile, out var tiles))
        {
            tiles = (service.Layouts.Load(profile) ?? LayoutStore.Defaults(profile)).ToList();
            working[profile] = tiles;
        }
        scrollPanel.AutoScrollPosition = new Point(0, 0);
        canvas.SetTiles(tiles, tiles.Count > 0 ? 0 : -1);
        PositionCanvas();
        UpdateCount();
        SetStatus("저장된 배치를 불러왔습니다. 바꾼 내용은 '태블릿으로 전송'을 눌러야 적용됩니다.", false);
    }

    private void StyleProfileTabs()
    {
        for (var i = 0; i < profileButtons.Length; i++)
        {
            var active = i == activeProfile;
            profileButtons[i].BackColor = active ? Accent : Color.Transparent;
            profileButtons[i].ForeColor = active ? Color.White : Muted;
            profileButtons[i].FlatAppearance.BorderSize = 0;
            profileButtons[i].FlatAppearance.MouseOverBackColor = active ? Accent : Color.FromArgb(226, 237, 251);
        }
    }

    private void UpdateCount()
    {
        countLabel.Text = $"{Current.Count} / {DeckProtocol.MaxTiles}";
    }

    private void UpdateActionButtons()
    {
        var has = SelectedTile is not null;
        duplicateTileButton.Enabled = deleteTileButton.Enabled = has;
        clearImageButton.Enabled = has && selectedImage.Length > 0;
    }

    private void OnCanvasTilesChanged()
    {
        UpdateCount();
        SetStatus("편집 중입니다. '태블릿으로 전송'을 누르면 태블릿에 제안됩니다.", false);
        if (!loadingInspector && SelectedTile is { } tile)
        {
            var min = DeckGridLayout.MinimumSpan(tile);
            if (spanBox.Minimum != min || spanBox.Value != Math.Clamp(tile.Span, min, 6))
            {
                loadingInspector = true;
                spanBox.Minimum = min;
                spanBox.Value = Math.Clamp(tile.Span, min, 6);
                loadingInspector = false;
            }
        }
    }

    private void LoadInspector()
    {
        loadingInspector = true;
        var tile = SelectedTile;
        var has = tile is not null;
        foreach (var control in new Control[]
        {
            nameBox, kindBox, valueBox, commandBox, programBox, manageProgramsButton, iconBox,
            selectImageButton, clearImageButton, spanBox, duplicateTileButton, deleteTileButton,
        }) control.Enabled = has;
        inspectorHint.Text = has ? "바꾸면 보드에 바로 반영됩니다." : "타일을 선택하거나 + 버튼 추가를 누르세요.";
        errorLabel.Text = "";
        if (tile is null)
        {
            nameBox.Text = "";
            selectedImage = "";
            launchValue = "";
            UpdateImagePreview();
            loadingInspector = false;
            return;
        }
        nameBox.Text = tile.Name;
        kindBox.SelectedIndex = Math.Max(0, Array.IndexOf(DeckProtocol.Kinds, tile.Kind));
        valueBox.Text = tile.Value;
        commandBox.SelectedItem = tile.Value;
        iconBox.SelectedItem = tile.Icon;
        selectedImage = tile.Image;
        var min = DeckGridLayout.MinimumSpan(tile);
        spanBox.Minimum = min;
        spanBox.Value = Math.Clamp(tile.Span, min, 6);
        launchValue = tile.Kind == "launch" ? tile.Value : "";
        if (tile.Kind == "launch") ReloadPrograms(tile.Value);
        UpdateKindInputs();
        UpdateImagePreview();
        loadingInspector = false;
    }

    private void UpdateKindInputs()
    {
        var kind = SelectedKind;
        var transport = kind == "transport";
        var launch = kind == "launch";
        var needsValue = kind is "key" or "launch" or "transport";
        valueLabel.Visible = true;
        valueLabel.Text = kind switch
        {
            "key" => "단축키",
            "launch" => "프로그램",
            "transport" => "미디어 명령",
            _ => "값",
        };
        valueBox.Visible = kind == "key";
        commandBox.Visible = transport;
        programBox.Visible = launch;
        manageProgramsButton.Visible = launch;
        noValueLabel.Visible = !needsValue;
    }

    private void OnKindChanged()
    {
        if (loadingInspector) return;
        var kind = SelectedKind;
        loadingInspector = true;
        var min = kind is "media" or "volume" ? 2 : 1;
        spanBox.Minimum = min;
        if (spanBox.Value < min) spanBox.Value = min;
        if (kind == "key") valueBox.Text = "Ctrl+C";
        else if (kind == "transport") commandBox.SelectedItem = "toggle";
        else if (kind == "launch")
        {
            launchValue = "";
            ReloadPrograms("");
        }
        loadingInspector = false;
        UpdateKindInputs();
        ApplyFromInspector();
    }

    private void ReloadPrograms(string preferred)
    {
        var previous = loadingInspector;
        loadingInspector = true;
        programBox.Items.Clear();
        var entries = service.Programs.Entries;
        foreach (var entry in entries)
        {
            var file = string.IsNullOrWhiteSpace(entry.Path) || !File.Exists(entry.Path)
                ? "(경로 없음)"
                : Path.GetFileName(entry.Path);
            programBox.Items.Add(new ProgramChoice(entry.Id, $"{entry.Id}  —  {file}"));
        }
        if (!string.IsNullOrWhiteSpace(preferred) && !entries.Any(entry => entry.Id == preferred))
            programBox.Items.Add(new ProgramChoice(preferred, $"{preferred}  —  (미등록)"));
        var selected = -1;
        for (var i = 0; i < programBox.Items.Count; i++)
        {
            if (programBox.Items[i] is ProgramChoice choice && choice.Id == preferred)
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
        loadingInspector = previous;
    }

    private void ManagePrograms()
    {
        using var form = new ProgramIdsForm(service.Programs) { TopMost = TopMost };
        form.StartPosition = FormStartPosition.CenterParent;
        form.ShowDialog(this);
        ReloadPrograms(launchValue);
        ApplyFromInspector();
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
        ApplyFromInspector();
    }

    private void UpdateImagePreview()
    {
        var previous = imagePreview.Image;
        imagePreview.Image = null;
        previous?.Dispose();
        if (selectedImage.Length > 0)
            imagePreview.Image = FlowDeckIconImage.TryDecode(selectedImage);
        imagePreview.Invalidate();
        UpdateActionButtons();
    }

    private void ApplyFromInspector()
    {
        if (loadingInspector || canvas.SelectedIndex < 0 || SelectedTile is not { } current) return;
        var kind = SelectedKind;
        var value = kind switch
        {
            "key" => valueBox.Text.Trim(),
            "launch" => launchValue,
            "transport" => commandBox.SelectedItem as string ?? "",
            _ => "",
        };
        if (kind == "launch" && (string.IsNullOrWhiteSpace(value) || !service.Programs.TryResolve(value, out _)))
        {
            errorLabel.Text = string.IsNullOrWhiteSpace(value)
                ? "실행할 프로그램이 없습니다. '관리…'에서 먼저 등록하세요."
                : "등록된 실행 파일이 없습니다. '관리…'에서 경로를 확인하세요.";
            return;
        }
        var tile = new DeckTile(nameBox.Text.Trim(), iconBox.SelectedItem as string ?? "star", kind, value,
            (int)spanBox.Value, selectedImage);
        if (!DeckProtocol.TryValidateTile(tile, out var error))
        {
            errorLabel.Text = error;
            return;
        }
        errorLabel.Text = "";
        canvas.UpdateSelectedSilently(tile, reflow: true);
    }

    private void AddTile()
    {
        var tiles = Current;
        if (tiles.Count >= DeckProtocol.MaxTiles)
        {
            SetStatus("버튼은 최대 60개까지 넣을 수 있습니다.", true);
            return;
        }
        canvas.AddTile(new DeckTile("새 버튼", "star", "key", "Ctrl+C", 1));
        nameBox.Focus();
        nameBox.SelectAll();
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
        working.Remove(activeProfile);
        SwitchProfile(activeProfile);
    }

    private void SendOffer()
    {
        var profile = activeProfile;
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
        SetStatus($"'{DeckProtocol.ProfileNames[profile]}' 프로필 {tiles.Length}개 버튼을 전송했습니다. 태블릿에서 승인하면 적용됩니다.", false);
    }

    private void SetStatus(string text, bool error)
    {
        statusLabel.ForeColor = error ? Danger : Muted;
        statusLabel.Text = text;
    }

    private static string KindLabel(string kind) => kind switch
    {
        "key" => "key · 단축키",
        "launch" => "launch · 프로그램",
        "mic" => "mic · 마이크 전환",
        "focus" => "focus · 집중 모드",
        "media" => "media · 재생 위젯",
        "volume" => "volume · 볼륨 위젯",
        "transport" => "transport · 미디어 명령",
        _ => kind,
    };
}
