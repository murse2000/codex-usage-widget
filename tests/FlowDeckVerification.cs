using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using CodexUsageWidget;

internal static class FlowDeckVerification
{
    private static int checks;

    internal static void Run()
    {
        VerifyUsageAdapter();
        VerifyProtocolParsing();
        VerifyProtocolSerialization();
        VerifyLayoutValidation();
        VerifySettingsDefaults();
        VerifyIdentityAndToken();
        VerifyLayoutStore();
        VerifyProgramRegistry();
        VerifyActionValidation();
        VerifyServer();
        VerifyServiceLifecycle();
        VerifyWindowsIntegrationQueries();
        VerifyLayoutGridEditing();
        VerifyCanvasEditing();
        VerifyQr();
        VerifyMaterialIcons();
        VerifyIconImages();
        VerifyFormsSmoke();
        Console.WriteLine($"Flow Deck 검증 통과: {checks}개");
    }

    /// <summary>
    /// 실행 중인 실제 PC 앱에 Android 규격 클라이언트로 접속해 상태·명령·역방향 갱신을 확인한다.
    /// 사용법: --flow-deck-live &lt;dataDir&gt; &lt;host&gt; &lt;port&gt;
    /// </summary>
    internal static void RunLive(string[] args)
    {
        if (args.Contains("--restore-volume"))
        {
            var value = int.Parse(args[Array.IndexOf(args, "--restore-volume") + 1]);
            Check(new WindowsAudio().TrySetPlayback(value, out _), "볼륨 복원");
            Console.WriteLine("volume restored");
            return;
        }
        if (args.Contains("--audio-info"))
        {
            var probe = new WindowsAudio();
            probe.TryGetPlayback(out var probeVolume);
            probe.TryGetMicMuted(out var probeMic);
            Console.WriteLine($"volume={probeVolume} micMuted={probeMic}");
            return;
        }
        if (args.Contains("--clipboard-window"))
        {
            RunClipboardWindow(int.Parse(args[Array.IndexOf(args, "--clipboard-window") + 1]));
            return;
        }
        if (args.Contains("--offer-host"))
        {
            RunOfferHost(args);
            return;
        }
        var dataDirectory = Path.GetFullPath(args[1]);
        var host = args[2];
        var port = int.Parse(args[3]);
        var store = new FlowDeckStore(Path.Combine(dataDirectory, "flowdeck"));
        using var identity = store.LoadOrCreateIdentity();
        var token = store.LoadToken() ?? throw new InvalidOperationException("토큰이 없습니다.");
        using var client = new DeckTestClient(port, identity.Fingerprint, token, host);
        client.UpgradeAndHello();
        var state = client.ReadJson();
        Check(state.GetProperty("type").GetString() == "state", "라이브 hello state");
        var initialVolume = state.GetProperty("volume").GetInt32();
        var initialMic = state.GetProperty("micMuted").GetBoolean();
        Console.WriteLine($"live state: volume={initialVolume} micMuted={initialMic} playing={state.GetProperty("playing").GetBoolean()} focus={state.GetProperty("focus").GetBoolean()}");
        Console.WriteLine("live usage: " + state.GetProperty("usage").GetRawText());

        // 잘못된 범위·미등록 ID는 실패 ack + 현재 state
        client.SendText("""{"v":1,"type":"action","id":1,"action":"volume","value":"101"}""");
        var invalid = client.ReadJson();
        Check(invalid.GetProperty("type").GetString() == "ack" && !invalid.GetProperty("ok").GetBoolean(), "라이브 잘못된 범위 실패 ack");
        Check(client.ReadJson().GetProperty("type").GetString() == "state", "라이브 실패 후 state");
        client.SendText("""{"v":1,"type":"action","id":2,"action":"launch","value":"__unregistered__"}""");
        Check(!client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 미등록 ID 실패 ack");
        client.ReadJson();

        // 볼륨 절대값 변경 → state·OS 반영, 중복 id 재실행 방지, 원래 값 복원
        var audio = new WindowsAudio();
        Check(audio.TryGetPlayback(out var originalSystemVolume), "라이브 시스템 볼륨 조회");
        var target = initialVolume >= 60 ? 35 : 65;
        client.SendText($$"""{"v":1,"type":"action","id":10,"action":"volume","value":"{{target}}"}""");
        var volumeAck = client.ReadJson();
        Check(volumeAck.GetProperty("id").GetInt64() == 10 && volumeAck.GetProperty("ok").GetBoolean(), "라이브 볼륨 ack");
        var volumeState = client.ReadJson();
        Check(volumeState.GetProperty("volume").GetInt32() == target, "라이브 볼륨 state 반영");
        Check(audio.TryGetPlayback(out var afterVolume) && afterVolume == target, "라이브 OS 볼륨 반영");
        var other = target == 35 ? 36 : 34;
        client.SendText($$"""{"v":1,"type":"action","id":10,"action":"volume","value":"{{other}}"}""");
        Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 중복 id 캐시 ack");
        Check(client.ReadJson().GetProperty("volume").GetInt32() == target, "라이브 중복 id 재실행 방지");
        client.SendText($$"""{"v":1,"type":"action","id":11,"action":"volume","value":"{{originalSystemVolume}}"}""");
        Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 볼륨 복원 ack");
        Check(client.ReadJson().GetProperty("volume").GetInt32() == originalSystemVolume, "라이브 볼륨 복원 state");

        // PC에서 직접 바꾼 볼륨이 state로 방송되는지 (역방향 갱신)
        var directTarget = originalSystemVolume >= 60 ? 30 : 70;
        audio.TrySetPlayback(directTarget, out _);
        var seenDirect = false;
        var deadline = Environment.TickCount64 + 4000;
        while (Environment.TickCount64 < deadline)
        {
            var message = client.TryReadFrame(600);
            if (message is null) continue;
            if (message.Value.Opcode != 0x1) continue;
            using var doc = JsonDocument.Parse(message.Value.Text);
            if (doc.RootElement.GetProperty("type").GetString() == "state"
                && doc.RootElement.GetProperty("volume").GetInt32() == directTarget)
            {
                seenDirect = true;
                break;
            }
        }
        Check(seenDirect, "PC 직접 볼륨 변경 역방향 state 방송");
        audio.TrySetPlayback(originalSystemVolume, out _);
        WaitVolumeBroadcast(client, originalSystemVolume);

        // 마이크 음소거 전환 후 복원
        if (audio.TryGetMicMuted(out _))
        {
            client.SendText("""{"v":1,"type":"action","id":12,"action":"mic","value":""}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 mic ack");
            var toggled = client.ReadJson().GetProperty("micMuted").GetBoolean();
            Check(toggled != initialMic, "라이브 mic 상태 전환");
            client.SendText("""{"v":1,"type":"action","id":13,"action":"mic","value":""}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 mic 복원 ack");
            Check(client.ReadJson().GetProperty("micMuted").GetBoolean() == initialMic, "라이브 mic 상태 복원");
        }
        else Console.WriteLine("live mic: 기본 입력 장치 없음 · 건너뜀");

        // 재생 상태 전환(가능한 경우 원상 복구)
        var playingBefore = state.GetProperty("playing").GetBoolean();
        client.SendText("""{"v":1,"type":"action","id":14,"action":"transport","value":"toggle"}""");
        Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 transport toggle ack");
        var playingAfter = client.ReadJson().GetProperty("playing").GetBoolean();
        if (playingAfter != playingBefore)
        {
            Thread.Sleep(400);
            client.SendText("""{"v":1,"type":"action","id":15,"action":"transport","value":"toggle"}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 transport 복원 ack");
            client.ReadJson();
        }
        Console.WriteLine($"live transport: playing {playingBefore} -> {playingAfter}");

        // 안전한 테스트 창 포커스에서 단축키·집중 모드 단축키 전달 확인
        VerifyKeyIntoTestWindow(client, initialVolume);

        // 등록된 프로그램 실행(메모장) 확인 후 새 프로세스만 종료
        if (args.Contains("--launch"))
        {
            var before = Process.GetProcessesByName("notepad").Select(p => p.Id).ToHashSet();
            client.SendText("""{"v":1,"type":"action","id":20,"action":"launch","value":"note"}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 launch note ack");
            client.ReadJson();
            Process? launched = null;
            var launchDeadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < launchDeadline && launched is null)
            {
                launched = Process.GetProcessesByName("notepad")
                    .FirstOrDefault(p => !before.Contains(p.Id) && !p.HasExited);
                if (launched is null) Thread.Sleep(150);
            }
            Check(launched is not null, "라이브 launch note 새 프로세스 확인");
            try { launched!.CloseMainWindow(); launched.WaitForExit(2000); } catch { }
            try { if (!launched!.HasExited) launched.Kill(); } catch { }
            Console.WriteLine("live launch: notepad 프로세스 시작 확인 후 종료");
        }

        // 태블릿 layout 수신 저장 확인
        var layoutJson = """{"v":1,"type":"layout","profile":0,"tiles":[{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":1},{"name":"볼륨","icon":"volume","kind":"volume","value":"","span":3}]}""";
        client.SendText(layoutJson);
        var layoutPath = Path.Combine(dataDirectory, "flowdeck", "layout-0.json");
        var layoutDeadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < layoutDeadline && !File.Exists(layoutPath)) Thread.Sleep(50);
        Check(File.Exists(layoutPath) && File.ReadAllText(layoutPath).Contains("복사"), "라이브 layout 저장");
        client.SendText(layoutJson);
        Thread.Sleep(150);
        Console.WriteLine("live layout: 저장 및 반복 수신 확인");
        Console.WriteLine($"live 검증 통과: {checks}개");
    }

    private static void RunOfferHost(string[] args)
    {
        var index = Array.IndexOf(args, "--offer-host");
        var dataDirectory = Path.GetFullPath(args[index + 1]);
        var interfaceId = args[index + 2];
        var mode = args[index + 3];
        var seconds = int.Parse(args[index + 4]);
        var store = new FlowDeckStore(Path.Combine(dataDirectory, "flowdeck"));
        var settings = new FlowDeckSettings
        {
            Enabled = true,
            Mode = FlowDeckMode.WiFi,
            Port = 8765,
            InterfaceId = interfaceId,
        };
        using var service = new FlowDeckService(() => settings, store,
            new ProgramRegistry(Path.Combine(dataDirectory, "flowdeck", "programs.json")), applyAdbReverse: false);
        service.RestartAsync().GetAwaiter().GetResult();
        Console.WriteLine("host: " + service.StatusText);
        var connectDeadline = Environment.TickCount64 + 45000;
        while (Environment.TickCount64 < connectDeadline && service.ConnectedClients == 0) Thread.Sleep(200);
        Console.WriteLine("host connected=" + service.ConnectedClients);
        Check(service.ConnectedClients > 0, "offer 호스트에 태블릿 연결");
        var offer = mode == "approve"
            ? new[]
            {
                new DeckTile("PC 제안", "star", "key", "Shift+A", 2),
                new DeckTile("볼륨", "volume", "volume", "", 3),
                new DeckTile("집중 모드", "moon", "focus", "", 1),
            }
            : new[]
            {
                new DeckTile("취소 제안", "star", "key", "Ctrl+A", 2),
                new DeckTile("볼륨", "volume", "volume", "", 3),
            };
        Check(service.SendOffer(0, offer, out var offerError), "offer 전송: " + mode + " " + offerError);
        Console.WriteLine("offer sent: " + mode);
        if (mode == "approve")
        {
            var deadline = Environment.TickCount64 + seconds * 1000L;
            IReadOnlyList<DeckTile>? saved = null;
            while (Environment.TickCount64 < deadline)
            {
                saved = service.Layouts.Load(0);
                if (saved is not null && saved.Any(tile => tile.Name == "PC 제안")) break;
                Thread.Sleep(200);
            }
            Console.WriteLine("final: " + (saved is null ? "none" : string.Join(",", saved.Select(tile => tile.Name + ":" + tile.Span))));
            Check(saved is not null && saved.Any(tile => tile.Name == "PC 제안"), "승인 후 전체 배치 저장");
        }
        else
        {
            Thread.Sleep(seconds * 1000);
            var saved = service.Layouts.Load(0);
            Console.WriteLine("final: " + (saved is null ? "none" : string.Join(",", saved.Select(tile => tile.Name + ":" + tile.Span))));
            Check(saved is not null && saved.Any(tile => tile.Name == "PC 제안") && saved.All(tile => tile.Name != "취소 제안"),
                "취소 후 기존 배치 유지");
        }
        service.StopAsync().GetAwaiter().GetResult();
        Console.WriteLine($"offer-host 통과: {checks}개");
    }

    private static void RunClipboardWindow(int seconds)
    {
        using var host = new Form
        {
            Text = "FlowDeck 안전 테스트 창",
            Width = 420,
            Height = 150,
            TopMost = true,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(120, 120),
        };
        var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, Font = new Font("Segoe UI", 12f), Text = "FlowDeckCopyTest" };
        host.Controls.Add(text);
        string? captured = null;
        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (_, _) =>
        {
            try
            {
                var current = Clipboard.GetText();
                if (current.Contains("FlowDeckCopyTest", StringComparison.Ordinal))
                {
                    captured = current;
                    host.Close();
                }
            }
            catch (Exception) { }
        };
        var timeout = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        timeout.Tick += (_, _) => host.Close();
        host.Shown += (_, _) =>
        {
            try { Clipboard.SetText("sentinel-flowdeck"); } catch (Exception) { }
            host.TopMost = true;
            host.BringToFront();
            host.Activate();
            text.Focus();
            text.SelectAll();
            NativeWindow.SetForeground(host.Handle);
            Console.WriteLine("foregroundMatched=" + (GetForegroundWindow() == host.Handle));
            timer.Start();
            timeout.Start();
        };
        Application.Run(host);
        timer.Dispose();
        timeout.Dispose();
        string currentClipboard;
        try { currentClipboard = Clipboard.GetText(); } catch (Exception) { currentClipboard = "<unavailable>"; }
        Console.WriteLine("clipboard=" + (captured ?? "<timeout>") + " current=" + currentClipboard);
    }

    private static class NativeWindow
    {
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool BringWindowToTop(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);

        internal static void SetForeground(IntPtr window)
        {
            ShowWindow(window, 5);
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void WaitVolumeBroadcast(DeckTestClient client, int volume)
    {
        var deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            var message = client.TryReadFrame(500);
            if (message is null) continue;
            if (message.Value.Opcode != 0x1) continue;
            using var doc = JsonDocument.Parse(message.Value.Text);
            if (doc.RootElement.GetProperty("type").GetString() == "state"
                && doc.RootElement.GetProperty("volume").GetInt32() == volume) return;
        }
        throw new InvalidOperationException("볼륨 복원 방송 대기 실패");
    }

    private static void VerifyKeyIntoTestWindow(DeckTestClient client, int initialVolume)
    {
        Exception? failure = null;
        using var host = new Form { Text = "FlowDeck 안전 테스트 창", Width = 360, Height = 140, StartPosition = FormStartPosition.Manual, Location = new Point(80, 80), TopMost = true, ShowInTaskbar = true };
        var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, Font = new Font("Segoe UI", 12f) };
        host.Controls.Add(text);
        host.Shown += (_, _) =>
        {
            try
            {
                host.Activate();
                text.Focus();
                SetForegroundWindow(host.Handle);
                Application.DoEvents();
                client.SendText("""{"v":1,"type":"action","id":30,"action":"key","value":"Shift+A"}""");
                var ack = client.ReadJson();
                Check(ack.GetProperty("ok").GetBoolean(), "라이브 key Shift+A ack");
                client.ReadJson();
                PumpUntil(() => text.Text.Contains('A'), 2000);
                Check(text.Text.Contains('A'), "라이브 key 전경 테스트 창 전달");

                // 집중 모드 단축키(Shift+A)와 상태 토글
                text.Clear();
                client.SendText("""{"v":1,"type":"action","id":31,"action":"focus","value":""}""");
                var focusAck = client.ReadJson();
                Check(focusAck.GetProperty("ok").GetBoolean(), "라이브 focus ack");
                var focusState = client.ReadJson();
                Check(focusState.GetProperty("focus").GetBoolean(), "라이브 focus 표시 켜짐");
                PumpUntil(() => text.Text.Contains('A'), 2000);
                Check(text.Text.Contains('A'), "라이브 focus 동작 단축키 전달");
                text.Clear();
                client.SendText("""{"v":1,"type":"action","id":32,"action":"focus","value":""}""");
                Check(client.ReadJson().GetProperty("ok").GetBoolean(), "라이브 focus 복원 ack");
                Check(!client.ReadJson().GetProperty("focus").GetBoolean(), "라이브 focus 표시 꺼짐");
                PumpUntil(() => text.Text.Contains('A'), 2000);
                Check(text.Text.Contains('A'), "라이브 focus 두 번째 동작");
            }
            catch (Exception error) { failure = error; }
            finally { host.Close(); }
        };
        Application.Run(host);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline && !condition())
        {
            Application.DoEvents();
            Thread.Sleep(20);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    private static void Check(bool condition, string name)
    {
        checks++;
        if (!condition) throw new InvalidOperationException("검증 실패: " + name);
    }

    private static void VerifyUsageAdapter()
    {
        var input = new UsageAdapterInput
        {
            ShowCodex = true,
            CodexPrimary = new UsageWindowSnapshot(28, 300, 1800000000),
            CodexSecondary = new UsageWindowSnapshot(100, 10080, 0),
            ShowGo = true,
            GoWindows = new[]
            {
                new GoUsageWindow("rolling", "5시간 한도", 0, 300, 1800000000),
                new GoUsageWindow("weekly", "주간 한도", 17, 10080, 1800400000),
                new GoUsageWindow("monthly", "월간 한도", 10, 0, 1802200000),
            },
            ShowClaude = true,
            ClaudeWindows = new[]
            {
                new ClaudeUsageWindow("five_hour", "5시간 한도", 62, 300, 0),
                new ClaudeUsageWindow("weekly", "주간 한도", 48, 10080, 1800400000),
                new ClaudeUsageWindow("sonnet", "Sonnet 주간", 20, 10080, 1800400000),
            },
            ShowGemini = true,
            GeminiWindows = new[]
            {
                new GeminiUsageWindow("weekly", "주간 한도", 20, 10080, 1800400000),
                new GeminiUsageWindow("rolling", "5시간 한도", 5, 300, 1800000000),
            },
        };
        var snapshot = UsageAdapter.Build(input);
        Check(snapshot.Services.Count == 4, "서비스 4개 순서 유지");
        Check(snapshot.Services[0].Name == "ChatGPT", "Codex 서비스 기본 이름 ChatGPT");
        Check(snapshot.Services[1].Name == "OpenCode Go", "OpenCode Go 이름");
        Check(snapshot.Services[2].Name == "Claude", "Claude 이름");
        Check(snapshot.Services[3].Name == "Gemini", "Gemini 이름");

        var codex = snapshot.Services[0].Limits;
        Check(codex.Count == 2 && codex[0].Period == "5H" && codex[0].Remaining == 72 && codex[0].ResetAt == 1800000000, "Codex 5H 매핑·잔여율·리셋");
        Check(codex[1].Period == "W" && codex[1].Remaining == 0 && codex[1].ResetAt is null, "실제 소진 0 유지·리셋 시각 없음 null");

        var go = snapshot.Services[1].Limits;
        Check(go.Count == 3, "Go 3기간");
        Check(go[0].Period == "5H" && go[0].Remaining == 100, "Go rolling 100%");
        Check(go[1].Period == "W" && go[1].Remaining == 83, "Go weekly W");
        Check(go[2].Period == "M" && go[2].Remaining == 90, "Go monthly M(분 값 0)");

        var claude = snapshot.Services[2].Limits;
        Check(claude.Count == 2, "Claude 중복 기간 제거");
        Check(claude[0].ResetAt is null, "Claude resetAt 0 → null");
        Check(claude[1].Period == "W" && claude[1].Remaining == 52, "Claude 주간 첫 항목만");

        var gemini = snapshot.Services[3].Limits;
        Check(gemini.Count == 2 && gemini[0].Period == "W" && gemini[1].Period == "5H", "Gemini 기간 매핑·원본 순서");

        // stale/인증 실패는 값을 null로 만들고 기간 목록은 유지한다.
        var stale = UsageAdapter.Build(input with { CodexStale = true, GoStale = true, ClaudeStale = true, GeminiStale = true });
        Check(stale.Services.Count == 4, "stale에도 서비스 유지");
        Check(stale.Services.SelectMany(s => s.Limits).All(l => l.Remaining is null && l.ResetAt is null), "stale 수치·시각 null");
        var auth = UsageAdapter.Build(input with { GoAuthFailed = true, GoWindows = null, ClaudeAuthFailed = true, ClaudeWindows = null });
        Check(auth.Services.Count == 2 && auth.Services.All(s => s.Name is "ChatGPT" or "Gemini"), "인증 실패 서비스 제외");

        // 표시 서비스 설정을 끈 서비스는 전송하지 않는다.
        var hidden = UsageAdapter.Build(input with { ShowClaude = false, ShowGemini = false });
        Check(hidden.Services.Count == 2 && hidden.Services[1].Name == "OpenCode Go", "숨김 서비스 제외");

        // 매핑 불가 기간은 주간으로 임의 매핑하지 않는다.
        var nonStandard = UsageAdapter.Build(new UsageAdapterInput
        {
            ShowCodex = true,
            CodexPrimary = new UsageWindowSnapshot(50, 600, 1800000000),
            CodexSecondary = new UsageWindowSnapshot(10, 43200, 1800000000),
            ShowGo = true,
            GoWindows = new[] { new GoUsageWindow("weekly", "주간 한도", 10, 120, 1800000000) },
        });
        Check(nonStandard.Services.Count == 0, "비표준 기간 매핑 안 함 → 서비스 없음");

        // Codex 전용 원본이면 이름을 Codex로 표시한다.
        var codexOnly = UsageAdapter.Build(input with { CodexIsCodexOnly = true });
        Check(codexOnly.Services[0].Name == "Codex", "Codex 전용 원본 이름");

        // 불변 복사: 입력 컬렉션 변경이 스냅샷에 영향을 주지 않는다.
        var list = new List<GoUsageWindow> { new("rolling", "5시간 한도", 20, 300, 1800000000) };
        var copied = UsageAdapter.Build(new UsageAdapterInput { ShowGo = true, GoWindows = list });
        list.Clear();
        Check(copied.Services.Single().Limits.Single().Remaining == 80, "입력 컬렉션과 분리된 불변 스냅샷");

        var clamped = UsageAdapter.Build(new UsageAdapterInput
        {
            ShowGemini = true,
            GeminiWindows = new[]
            {
                new GeminiUsageWindow("high", "높음", 140, 300, 1800000000),
                new GeminiUsageWindow("neg", "음수", -5, 10080, 1800400000),
            },
        });
        Check(clamped.Services.Single().Limits[0].Remaining == 0 && clamped.Services.Single().Limits[1].Remaining == 100, "잔여율 0~100 제한");
    }

    private static void VerifyProtocolParsing()
    {
        Check(DeckProtocol.TryParse("""{"v":1,"type":"hello","client":"android"}""", out var hello, out _)
            && hello.Kind == ClientMessageKind.Hello && hello.Client == "android", "hello 파싱");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"action","id":1,"action":"launch","value":"chrome"}""", out var action, out _)
            && action.Kind == ClientMessageKind.Action && action.ActionId == 1 && action.Action == "launch" && action.Value == "chrome", "action 파싱");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"action","id":9,"action":"volume","value":"80"}""", out var volume, out _)
            && volume.Action == "volume" && volume.Value == "80", "volume 문자열 값 파싱");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"action","id":10,"action":"unknown","value":""}""", out var unknown, out _)
            && unknown.Kind == ClientMessageKind.Action, "미지원 action은 파싱 후 디스패처가 거부");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"layout","profile":0,"tiles":[]}""", out var emptyLayout, out _)
            && emptyLayout.Kind == ClientMessageKind.Layout && emptyLayout.Profile == 0 && emptyLayout.Tiles.Count == 0, "빈 layout 허용");
        Check(!emptyLayout.IsOffer, "수신 layout은 offer가 아님");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"layout","profile":2,"tiles":[{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":1},{"name":"볼륨","icon":"volume","kind":"volume","value":"","span":3}]}""", out var layout, out _)
            && layout.Profile == 2 && layout.Tiles.Count == 2 && layout.Tiles[1].Span == 3, "layout 타일 파싱");

        CheckRejected("""not json""", "잘못된 JSON 거부");
        CheckRejected("""{"v":2,"type":"hello","client":"android"}""", "버전 불일치 거부");
        CheckRejected("""{"type":"hello","client":"android"}""", "버전 누락 거부");
        CheckRejected("""{"v":1,"type":"bogus"}""", "알 수 없는 type 거부");
        CheckRejected("""{"v":1,"type":"hello"}""", "client 누락 거부");
        CheckRejected("""{"v":1,"type":"action","action":"mic","value":""}""", "action id 누락 거부");
        CheckRejected("""{"v":1,"type":"action","id":1.5,"action":"mic","value":""}""", "action id 정수 아님 거부");
        CheckRejected("""{"v":1,"type":"action","id":1,"action":"volume","value":80}""", "문자열 아닌 value 거부");
        CheckRejected("""{"v":1,"type":"action","id":1,"action":"mic"}""", "value 누락 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":3,"tiles":[]}""", "profile 범위 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"","icon":"copy","kind":"key","value":"Ctrl+C","span":1}]}""", "빈 타일 이름 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"12345678901234567","icon":"copy","kind":"key","value":"Ctrl+C","span":1}]}""", "16자 초과 이름 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"복사","icon":"bogus","kind":"key","value":"Ctrl+C","span":1}]}""", "허용 외 icon 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"복사","icon":"copy","kind":"bogus","value":"x","span":1}]}""", "허용 외 kind 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":7}]}""", "span 범위 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":0}]}""", "span 0 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"키","icon":"copy","kind":"key","value":"Ctrl++C","span":1}]}""", "잘못된 단축키 형식 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"키","icon":"copy","kind":"key","value":"Ctrl+한글","span":1}]}""", "비ASCII 단축키 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"앱","icon":"chrome","kind":"launch","value":"chrome --flag","span":1}]}""", "launch 값 형식 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"재생","icon":"play","kind":"transport","value":"bogus","span":1}]}""", "transport 명령 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"볼륨","icon":"volume","kind":"volume","value":"","span":1}]}""", "volume 최소 2칸 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"재생","icon":"media","kind":"media","value":"","span":1}]}""", "media 최소 2칸 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"볼륨","icon":"volume","kind":"volume","value":"x","span":2}]}""", "volume 값 비어있지 않음 거부");
        CheckRejected("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"집중","icon":"moon","kind":"focus","value":"x","span":1}]}""", "focus 값 비어있지 않음 거부");
        var tooMany = "{\"v\":1,\"type\":\"layout\",\"profile\":0,\"tiles\":[" +
            string.Join(",", Enumerable.Repeat("""{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":1}""", 61)) + "]}";
        CheckRejected(tooMany, "layout 60개 초과 거부");

        Check(DeckProtocol.TryParse("""{"v":1,"type":"action","id":1,"action":"volume","value":"101"}""", out _, out _), "volume 범위는 디스패처가 검증하도록 구조 파싱");
    }

    private static void CheckRejected(string json, string name)
        => Check(!DeckProtocol.TryParse(json, out _, out _), name);

    private static void VerifyProtocolSerialization()
    {
        var state = new DeckState(41, false, true, false, new DeckUsageSnapshot(new[]
        {
            new DeckServiceUsage("ChatGPT", new[]
            {
                new DeckLimit("5H", 0, 1800000000),
                new DeckLimit("W", null, null),
            }),
        }));
        using var document = JsonDocument.Parse(DeckProtocol.SerializeState(state));
        var root = document.RootElement;
        Check(root.GetProperty("v").GetInt32() == 1 && root.GetProperty("type").GetString() == "state", "state v/type");
        Check(root.GetProperty("volume").GetInt32() == 41 && root.GetProperty("micMuted").GetBoolean() == false
            && root.GetProperty("playing").GetBoolean() && root.GetProperty("focus").GetBoolean() == false, "state 필수 필드");
        var limits = root.GetProperty("usage")[0].GetProperty("limits");
        Check(limits[0].GetProperty("remaining").GetInt32() == 0 && limits[0].GetProperty("resetAt").GetInt64() == 1800000000, "0과 리셋 시각 유지");
        Check(limits[1].GetProperty("remaining").ValueKind == JsonValueKind.Null && limits[1].GetProperty("resetAt").ValueKind == JsonValueKind.Null, "null 명시");

        using var empty = JsonDocument.Parse(DeckProtocol.SerializeState(new DeckState(0, true, false, true, DeckUsageSnapshot.Empty)));
        Check(empty.RootElement.GetProperty("usage").GetArrayLength() == 0, "빈 usage 배열 전송");

        using var omitted = JsonDocument.Parse(DeckProtocol.SerializeState(new DeckState(0, true, false, true, null)));
        Check(!omitted.RootElement.TryGetProperty("usage", out _), "usage 생략 가능(null)");

        using var ack = JsonDocument.Parse(DeckProtocol.SerializeAck(7, true, null));
        Check(ack.RootElement.GetProperty("type").GetString() == "ack" && ack.RootElement.GetProperty("id").GetInt64() == 7
            && ack.RootElement.GetProperty("ok").GetBoolean() && !ack.RootElement.TryGetProperty("error", out _), "성공 ack");
        using var failed = JsonDocument.Parse(DeckProtocol.SerializeAck(8, false, "지원하지 않는 단축키입니다."));
        Check(!failed.RootElement.GetProperty("ok").GetBoolean() && failed.RootElement.GetProperty("error").GetString() == "지원하지 않는 단축키입니다.", "실패 ack 오류 문구");

        using var offer = JsonDocument.Parse(DeckProtocol.SerializeOffer(1, new[]
        {
            new DeckTile("복사", "copy", "key", "Ctrl+C", 1),
            new DeckTile("볼륨", "volume", "volume", "", 3),
        }));
        Check(offer.RootElement.GetProperty("type").GetString() == "layout.offer"
            && offer.RootElement.GetProperty("profile").GetInt32() == 1
            && offer.RootElement.GetProperty("tiles").GetArrayLength() == 2, "layout.offer 직렬화");
        Check(offer.RootElement.GetProperty("tiles")[0].GetProperty("name").GetString() == "복사", "한글 이름 이스케이프 최소화");
    }

    private static void VerifyLayoutValidation()
    {
        var valid = new[] { new DeckTile("복사", "copy", "key", "Ctrl+C", 1) };
        Check(DeckProtocol.TryValidateOffer(0, valid, out _), "유효한 offer");
        Check(!DeckProtocol.TryValidateOffer(0, Array.Empty<DeckTile>(), out _), "빈 offer 거부");
        var many = Enumerable.Range(0, 61).Select(_ => new DeckTile("복사", "copy", "key", "Ctrl+C", 1)).ToArray();
        Check(!DeckProtocol.TryValidateOffer(0, many, out _), "61개 offer 거부");
        Check(DeckProtocol.TryValidateOffer(2, many.Take(60).ToArray(), out _), "60개 offer 허용");
        Check(!DeckProtocol.TryValidateOffer(3, valid, out _), "offer profile 범위 거부");
        Check(!DeckProtocol.TryValidateOffer(0, new[] { new DeckTile("앱", "chrome", "launch", "chrome --flag", 1) }, out _), "offer launch 값 검증");
        Check(DeckProtocol.TryValidateOffer(0, new[] { new DeckTile("앱", "chrome", "launch", "chrome", 1) }, out _), "offer launch ID 검증");
        Check(!DeckProtocol.TryValidateTile(new DeckTile("집중", "moon", "focus", "x", 1), out _), "타일 검증 focus 값");
    }

    private static string TempDirectory()
    {
        var path = Path.GetFullPath(Path.Combine("obj", "flowdeck-test", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void VerifyIdentityAndToken()
    {
        var root = TempDirectory();
        try
        {
            var store = new FlowDeckStore(root);
            using var identity = store.LoadOrCreateIdentity();
            Check(System.Text.RegularExpressions.Regex.IsMatch(identity.Fingerprint, "^[a-f0-9]{64}$"), "지문 64자리 소문자 hex");
            var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity.Certificate.RawData)).ToLowerInvariant();
            Check(identity.Fingerprint == expected, "지문은 인증서 DER SHA-256");
            Check(identity.Certificate.HasPrivateKey, "개인키 포함");
            Check(identity.Certificate.Subject.Contains("CN=Flow Deck"), "인증서 주체");
            Check(identity.Certificate.NotAfter > DateTime.UtcNow.AddYears(4), "인증서 유효기간");
            Check(identity.Certificate.SignatureAlgorithm.Value == "1.2.840.113549.1.1.11", "RSA SHA-256 서명");
            var firstFingerprint = identity.Fingerprint;

            using var reloaded = store.LoadOrCreateIdentity();
            Check(reloaded.Fingerprint == firstFingerprint, "재시작 후 인증서 유지");

            var token = store.IssueToken();
            Check(System.Text.RegularExpressions.Regex.IsMatch(token, "^[a-f0-9]{64}$"), "토큰 32바이트 hex 64자리");
            Check(store.LoadToken() == token, "토큰 영속 저장");
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                var bytes = File.ReadAllBytes(file);
                var text = System.Text.Encoding.UTF8.GetString(bytes);
                Check(!text.Contains(token, StringComparison.Ordinal), "파일에 토큰 평문 없음: " + Path.GetFileName(file));
                Check(!text.Contains("BEGIN PRIVATE KEY", StringComparison.Ordinal), "파일에 개인키 평문 없음: " + Path.GetFileName(file));
                Check(!text.Contains("BEGIN RSA PRIVATE KEY", StringComparison.Ordinal), "파일에 RSA 개인키 평문 없음: " + Path.GetFileName(file));
            }
            store.RevokeToken();
            Check(store.LoadToken() is null, "토큰 폐기");
            var reissued = store.IssueToken();
            Check(reissued != token && store.LoadToken() == reissued, "토큰 재발급");

            using var regenerated = store.RegenerateIdentity();
            Check(regenerated.Fingerprint != firstFingerprint, "인증서 재발급 시 지문 변경");
            using var afterRegenerate = store.LoadOrCreateIdentity();
            Check(afterRegenerate.Fingerprint == regenerated.Fingerprint, "재발급 인증서 유지");

            // 손상된 보호 파일은 예외로 앱을 망가뜨리지 않고 새로 발급한다.
            File.WriteAllBytes(Path.Combine(root, "identity.pfx.protected"), new byte[] { 1, 2, 3 });
            using var recovered = store.LoadOrCreateIdentity();
            Check(System.Text.RegularExpressions.Regex.IsMatch(recovered.Fingerprint, "^[a-f0-9]{64}$"), "손상된 인증서 파일 복구");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void VerifyLayoutStore()
    {
        var root = TempDirectory();
        try
        {
            var store = new FlowDeckStore(root);
            var layouts = new LayoutStore(store);
            Check(layouts.Load(0) is null, "저장된 배치 없음");
            var tiles = new[]
            {
                new DeckTile("복사", "copy", "key", "Ctrl+C", 1),
                new DeckTile("볼륨", "volume", "volume", "", 3),
                new DeckTile("마이크", "mic", "mic", "", 1),
            };
            Check(layouts.SaveFromTablet(1, tiles), "layout 저장");
            var loaded = layouts.Load(1);
            Check(loaded is not null && loaded.SequenceEqual(tiles), "layout 왕복 일치");
            Check(layouts.Load(1)!.SequenceEqual(tiles), "동일 layout 반복 무해");
            Check(!layouts.SaveFromTablet(0, new[] { new DeckTile("볼륨", "volume", "volume", "", 1) }), "잘못된 layout 거부");
            Check(layouts.Load(0) is null, "잘못된 layout은 저장하지 않음");
            Check(layouts.SaveFromTablet(2, Array.Empty<DeckTile>()), "빈 layout 저장 허용");
            Check(layouts.Load(2) is { Count: 0 }, "빈 layout 불러오기");
            Check(!layouts.SaveFromTablet(3, tiles), "프로필 범위 거부");
            Check(layouts.Load(3) is null, "범위 밖 프로필 없음");
            Check(LayoutStore.Defaults(0).Any(t => t.Kind == "media" && t.Span >= 2)
                && LayoutStore.Defaults(0).Any(t => t.Kind == "volume" && t.Span >= 2), "기본 배치에 미디어·볼륨 위젯 포함");
            Check(DeckProtocol.TryValidateOffer(1, LayoutStore.Defaults(1).ToArray(), out _), "기본 개발 배치는 유효한 offer");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void VerifyProgramRegistry()
    {
        var root = TempDirectory();
        try
        {
            var file = Path.Combine(root, "programs.json");
            var registry = new ProgramRegistry(file);
            var ids = registry.Entries.Select(e => e.Id).ToArray();
            foreach (var expected in new[] { "chrome", "folder", "code", "term", "note", "calc" })
                Check(ids.Contains(expected), "기본 프로그램 ID " + expected);
            Check(registry.TryResolve("folder", out var folderPath) && File.Exists(folderPath), "탐색기 실행 경로 확인");
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var cmd = Path.Combine(system, "cmd.exe");
            Check(registry.TrySet("custom", cmd, out _), "사용자 ID 등록");
            Check(registry.TryResolve("custom", out var customPath) && customPath == cmd, "사용자 ID 실행 경로");
            Check(!registry.TrySet("bad id", cmd, out _), "잘못된 ID 거부");
            Check(!registry.TrySet("relative", "cmd.exe", out _), "상대 경로 거부");
            Check(!registry.TrySet("missing", Path.Combine(root, "missing.exe"), out _), "없는 파일 거부");
            Check(!registry.TrySet("notexe", Path.Combine(root, "programs.json"), out _), "exe 외 파일 거부");
            Check(registry.Remove("calc"), "기본 ID 제거");
            Check(!registry.TryResolve("calc", out _), "제거된 ID 거부");

            var reloaded = new ProgramRegistry(file);
            Check(reloaded.TryResolve("custom", out _), "사용자 ID 영속 저장");
            Check(!reloaded.TryResolve("calc", out _), "제거 상태 영속 저장");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private sealed class FakeDeckExecutor : IActionExecutor
    {
        internal readonly List<string> Calls = new();
        internal int Volume = 30;
        internal bool MicMuted;
        internal bool Fail;

        public bool LaunchProgram(string path, out string error)
        {
            Calls.Add("launch:" + path);
            error = Fail ? "실행 실패" : "";
            return !Fail;
        }

        public bool SendKey(string combination, out string error)
        {
            Calls.Add("key:" + combination);
            error = Fail ? "키 전달 실패" : "";
            return !Fail;
        }

        public bool Transport(string command, out string error)
        {
            Calls.Add("transport:" + command);
            error = Fail ? "미디어 실패" : "";
            return !Fail;
        }

        public bool SetVolume(int value, out string error)
        {
            Calls.Add("volume:" + value);
            Volume = value;
            error = Fail ? "볼륨 실패" : "";
            return !Fail;
        }

        public bool ToggleMic(out string error)
        {
            Calls.Add("mic");
            MicMuted = !MicMuted;
            error = Fail ? "마이크 실패" : "";
            return !Fail;
        }
    }

    private sealed class TestDeck : IDisposable
    {
        internal readonly FlowDeckStore Store;
        internal readonly DeckIdentity Identity;
        internal readonly LayoutStore Layouts;
        internal readonly ProgramRegistry Programs;
        internal readonly FakeDeckExecutor Executor = new();
        internal readonly ActionDispatcher Dispatcher;
        internal readonly DeckServer Server;
        internal readonly string Token = new string('a', 64);
        internal string? TokenOverride;
        internal DeckState BaseState;

        internal TestDeck(string? root = null)
        {
            root ??= TempDirectory();
            Store = new FlowDeckStore(root);
            Identity = Store.LoadOrCreateIdentity();
            Layouts = new LayoutStore(Store);
            Programs = new ProgramRegistry(Path.Combine(root, "programs.json"));
            Dispatcher = new ActionDispatcher(Programs, () => null, () => null, Executor);
            BaseState = new DeckState(41, false, false, false, null);
            Server = new DeckServer(new DeckServerOptions
            {
                Port = 0,
                Certificate = Identity.Certificate,
                TokenProvider = () => TokenOverride ?? Token,
                Dispatcher = Dispatcher,
                Layouts = Layouts,
                StateReader = () => new DeckState(Executor.Volume, Executor.MicMuted, false, Dispatcher.FocusActive, null),
            });
            Server.StartAsync().GetAwaiter().GetResult();
            Server.UpdateState(BaseState);
        }

        internal int Port => Server.Port;

        internal DeckTestClient Connect(string pin = "")
            => new(Server.Port, pin == "" ? Identity.Fingerprint : pin, Token);

        public void Dispose()
        {
            Server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Identity.Dispose();
        }
    }

    private sealed class DeckTestClient : IDisposable
    {
        private readonly TcpClient tcp;
        private readonly SslStream ssl;
        private readonly string? defaultToken;
        private readonly string hostName;

        internal DeckTestClient(int port, string pin, string? token = null, string host = "127.0.0.1")
        {
            defaultToken = token;
            hostName = host;
            tcp = new TcpClient();
            tcp.Connect(host, port);
            ssl = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
            {
                if (certificate is null) return false;
                using var x509 = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
                var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(x509.RawData)).ToLowerInvariant();
                return fingerprint == pin;
            });
            ssl.AuthenticateAsClient("localhost");
            ssl.ReadTimeout = 4000;
            ssl.WriteTimeout = 4000;
        }

        internal int LastStatus { get; private set; }
        internal string LastResponse { get; private set; } = "";

        internal void Request(string path, string? token, params string[] extraHeaders)
        {
            var key = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
            var lines = new List<string>
            {
                $"GET {path} HTTP/1.1",
                $"Host: {hostName}:{((System.Net.IPEndPoint)tcp.Client.RemoteEndPoint!).Port}",
                "Upgrade: websocket",
                "Connection: Upgrade",
                "Sec-WebSocket-Version: 13",
                "Sec-WebSocket-Key: " + key,
            };
            if (token is not null) lines.Add("Authorization: Bearer " + token);
            lines.AddRange(extraHeaders);
            var request = string.Join("\r\n", lines) + "\r\n\r\n";
            ssl.Write(System.Text.Encoding.ASCII.GetBytes(request));
            ssl.Flush();
            var response = ReadHttpResponse();
            LastResponse = response;
            LastStatus = int.Parse(response.Split(' ')[1]);
        }

        internal void UpgradeAndHello(string path = "/deck", string? token = null)
        {
            Request(path, token ?? defaultToken);
            if (LastStatus != 101) throw new InvalidOperationException("업그레이드 실패: " + LastStatus);
            SendText("""{"v":1,"type":"hello","client":"android"}""");
        }

        private string ReadHttpResponse()
        {
            var bytes = new List<byte>();
            while (bytes.Count < 8192)
            {
                var value = ssl.ReadByte();
                if (value < 0) break;
                bytes.Add((byte)value);
                if (bytes.Count >= 4 && bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n') break;
            }
            return System.Text.Encoding.ASCII.GetString(bytes.ToArray());
        }

        internal void SendText(string text)
            => SendFrame(0x1, System.Text.Encoding.UTF8.GetBytes(text), masked: true);

        internal void SendBinary(byte[] payload) => SendFrame(0x2, payload, masked: true);

        internal void SendPing(byte[] payload) => SendFrame(0x9, payload, masked: true);

        internal void SendRawFrame(byte opcode, byte[] payload, bool fin = true, bool masked = true)
            => SendFrame(opcode, payload, masked, fin);

        private void SendFrame(byte opcode, byte[] payload, bool masked, bool fin = true)
        {
            using var buffer = new MemoryStream();
            buffer.WriteByte((byte)((fin ? 0x80 : 0) | opcode));
            var maskBit = masked ? 0x80 : 0;
            if (payload.Length < 126) buffer.WriteByte((byte)(maskBit | payload.Length));
            else if (payload.Length <= 65535)
            {
                buffer.WriteByte((byte)(maskBit | 126));
                buffer.WriteByte((byte)(payload.Length >> 8));
                buffer.WriteByte((byte)payload.Length);
            }
            else
            {
                buffer.WriteByte((byte)(maskBit | 127));
                var length = (ulong)payload.Length;
                for (var shift = 56; shift >= 0; shift -= 8) buffer.WriteByte((byte)(length >> shift));
            }
            if (masked)
            {
                var mask = new byte[] { 0x12, 0x34, 0x56, 0x78 };
                buffer.Write(mask);
                for (var i = 0; i < payload.Length; i++) buffer.WriteByte((byte)(payload[i] ^ mask[i % 4]));
            }
            else buffer.Write(payload);
            ssl.Write(buffer.ToArray());
            ssl.Flush();
        }

        internal (byte Opcode, byte[] Payload, string Text)? TryReadFrame(int timeout = 2500)
        {
            ssl.ReadTimeout = timeout;
            try
            {
                var first = ssl.ReadByte();
                if (first < 0) return null;
                var second = ssl.ReadByte();
                if (second < 0) return null;
                var length = second & 0x7F;
                if (length == 126)
                {
                    var high = ssl.ReadByte();
                    var low = ssl.ReadByte();
                    length = (high << 8) | low;
                }
                else if (length == 127)
                {
                    long extended = 0;
                    for (var i = 0; i < 8; i++) extended = (extended << 8) | (byte)ssl.ReadByte();
                    length = (int)extended;
                }
                if (length > 200000) return null;
                var payload = new byte[length];
                var read = 0;
                while (read < length)
                {
                    var chunk = ssl.Read(payload, read, length - read);
                    if (chunk <= 0) return null;
                    read += chunk;
                }
                var opcode = (byte)(first & 0x0F);
                var text = opcode == 0x1 ? System.Text.Encoding.UTF8.GetString(payload) : "";
                return (opcode, payload, text);
            }
            catch (IOException)
            {
                return null;
            }
        }

        internal JsonElement ReadJson(int timeout = 2500)
        {
            var deadline = Environment.TickCount64 + timeout;
            while (Environment.TickCount64 < deadline)
            {
                var frame = TryReadFrame((int)Math.Max(100, deadline - Environment.TickCount64));
                if (frame is null) break;
                if (frame.Value.Opcode == 0x1) return JsonDocument.Parse(frame.Value.Text).RootElement.Clone();
            }
            throw new InvalidOperationException("JSON 메시지를 받지 못했습니다.");
        }

        internal bool ExpectClosed(int timeout = 2500)
        {
            var deadline = Environment.TickCount64 + timeout;
            while (Environment.TickCount64 < deadline)
            {
                var frame = TryReadFrame((int)Math.Max(100, deadline - Environment.TickCount64));
                if (frame is null) return true;
                if (frame.Value.Opcode == 0x8) return true;
            }
            return false;
        }

        public void Dispose()
        {
            try { ssl.Dispose(); } catch { }
            tcp.Dispose();
        }
    }

    private static void VerifyActionValidation()
    {
        var root = TempDirectory();
        try
        {
            var registry = new ProgramRegistry(Path.Combine(root, "programs.json"));
            var executor = new FakeDeckExecutor();
            var dispatcher = new ActionDispatcher(registry, () => null, () => null, executor);

            Check(dispatcher.Dispatch("launch", "folder").Ok, "등록된 launch 허용");
            Check(executor.Calls.Last().StartsWith("launch:"), "launch 실행 위임");
            Check(!dispatcher.Dispatch("launch", "notregistered").Ok, "미등록 launch 거부");
            Check(!dispatcher.Dispatch("launch", "../evil").Ok, "경로 형태 launch 거부");
            Check(!dispatcher.Dispatch("launch", "chrome --flag").Ok, "인자 launch 거부");

            Check(dispatcher.Dispatch("key", "Ctrl+C").Ok, "단축키 Ctrl+C");
            Check(dispatcher.Dispatch("key", "Win+Shift+S").Ok, "단축키 Win+Shift+S");
            Check(dispatcher.Dispatch("key", "F5").Ok, "단축키 F5");
            Check(dispatcher.Dispatch("key", "Ctrl+Shift+P").Ok, "단축키 Ctrl+Shift+P");
            Check(!dispatcher.Dispatch("key", "Ctrl++C").Ok, "잘못된 단축키 형식");
            Check(!dispatcher.Dispatch("key", "Hyper+C").Ok, "미지원 키");
            Check(!dispatcher.Dispatch("key", "Ctrl+Ctrl").Ok, "키 없는 조합 거부");
            Check(!dispatcher.Dispatch("key", "Ctrl+C+V").Ok, "키 두 개 조합 거부");
            Check(!dispatcher.Dispatch("key", "한글").Ok, "비ASCII 단축키 거부");
            Check(!dispatcher.Dispatch("key", new string('A', 65)).Ok, "단축키 길이 제한");

            Check(dispatcher.Dispatch("transport", "toggle").Ok, "transport toggle");
            Check(!dispatcher.Dispatch("transport", "bogus").Ok, "미지원 transport 거부");
            Check(dispatcher.Dispatch("volume", "80").Ok && executor.Volume == 80, "volume 절대값");
            Check(dispatcher.Dispatch("volume", "0").Ok && executor.Volume == 0, "volume 0");
            Check(dispatcher.Dispatch("volume", "100").Ok, "volume 100");
            Check(!dispatcher.Dispatch("volume", "101").Ok, "volume 범위 초과");
            Check(!dispatcher.Dispatch("volume", "-1").Ok, "volume 음수");
            Check(!dispatcher.Dispatch("volume", "abc").Ok, "volume 문자열");
            Check(!dispatcher.Dispatch("volume", "").Ok, "volume 빈 값");
            Check(dispatcher.Dispatch("mic", "").Ok, "mic 전환");
            Check(!dispatcher.Dispatch("mic", "x").Ok, "mic 값 거부");
            Check(!dispatcher.Dispatch("focus", "").Ok, "focus 미설정 거부");
            Check(!dispatcher.Dispatch("bogus", "").Ok, "미지원 action 거부");
            Check(!dispatcher.Dispatch("focus", "x").Ok, "focus 값 거부");
            Check(!dispatcher.FocusActive, "focus 미설정 시 상태 변화 없음");

            var focusDispatcher = new ActionDispatcher(registry, () => "folder", () => null, executor);
            Check(focusDispatcher.Dispatch("focus", "").Ok && focusDispatcher.FocusActive, "focus 등록 동작 실행·토글");
            Check(focusDispatcher.Dispatch("focus", "").Ok && !focusDispatcher.FocusActive, "focus 다시 토글");
            var shortcutDispatcher = new ActionDispatcher(registry, () => null, () => "Ctrl+C", executor);
            Check(shortcutDispatcher.Dispatch("focus", "").Ok && executor.Calls.Last() == "key:Ctrl+C", "focus 단축키 동작");
            var badShortcut = new ActionDispatcher(registry, () => null, () => "Ctrl++C", executor);
            Check(!badShortcut.Dispatch("focus", "").Ok, "focus 잘못된 단축키 설정 거부");

            // 키 조합 가상키 변환
            Check(KeyCombination.TryParse("Ctrl+Shift+P", out var keys) && keys.Count == 3 && keys[^1] == 0x50, "키 조합 파싱");
            Check(KeyCombination.TryParse("F5", out var f5) && f5.Count == 1 && f5[0] == 0x74, "F5 파싱");

            executor.Fail = true;
            Check(!dispatcher.Dispatch("transport", "toggle").Ok, "실행 실패 시 실패 결과");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void VerifyServer()
    {
        using var deck = new TestDeck();
        // 인증 거부
        using (var client = new DeckTestClient(deck.Port, deck.Identity.Fingerprint))
        {
            client.Request("/deck", null);
            Check(client.LastStatus == 401, "인증 헤더 없음 401");
        }
        using (var client = new DeckTestClient(deck.Port, deck.Identity.Fingerprint))
        {
            client.Request("/deck", new string('b', 64));
            Check(client.LastStatus == 401, "잘못된 토큰 401");
        }
        using (var client = new DeckTestClient(deck.Port, deck.Identity.Fingerprint))
        {
            client.Request("/other", deck.Token);
            Check(client.LastStatus == 404, "잘못된 경로 404");
        }
        deck.TokenOverride = " ";
        using (var client = new DeckTestClient(deck.Port, deck.Identity.Fingerprint))
        {
            client.Request("/deck", deck.Token);
            Check(client.LastStatus == 401, "토큰 불일치 401");
        }
        deck.TokenOverride = null;

        // hello 후 즉시 전체 state, 상태·usage 갱신, ping/pong, 두 번째 클라이언트
        using (var first = deck.Connect())
        {
            first.Request("/deck", deck.Token);
            Check(first.LastStatus == 101, "정상 업그레이드 101");
            first.SendText("""{"v":1,"type":"hello","client":"android"}""");
            var state = first.ReadJson();
            Check(state.GetProperty("type").GetString() == "state" && state.GetProperty("volume").GetInt32() == 41
                && state.GetProperty("micMuted").GetBoolean() == false && state.GetProperty("playing").GetBoolean() == false
                && state.GetProperty("focus").GetBoolean() == false, "hello 즉시 전체 state");
            Check(state.GetProperty("usage").GetArrayLength() == 0, "초기 usage 빈 배열");

            deck.Server.UpdateState(new DeckState(55, true, true, false, null));
            var changed = first.ReadJson();
            Check(changed.GetProperty("volume").GetInt32() == 55 && changed.GetProperty("micMuted").GetBoolean()
                && changed.GetProperty("playing").GetBoolean() && !changed.TryGetProperty("usage", out _), "상태 변경 시 usage 생략");

            first.SendPing(new byte[] { 1, 2, 3 });
            var pong = first.TryReadFrame();
            Check(pong is not null && pong.Value.Opcode == 0xA && pong.Value.Payload.SequenceEqual(new byte[] { 1, 2, 3 }), "Ping 응답 Pong");

            var usage = new DeckUsageSnapshot(new[]
            {
                new DeckServiceUsage("ChatGPT", new[] { new DeckLimit("5H", 72, 1800000000) }),
            });
            deck.Server.UpdateUsage(usage);
            var withUsage = first.ReadJson();
            Check(withUsage.GetProperty("usage")[0].GetProperty("name").GetString() == "ChatGPT", "usage 갱신 포함");
            deck.Server.UpdateUsage(DeckUsageSnapshot.Empty);
            Check(first.ReadJson().GetProperty("usage").GetArrayLength() == 0, "빈 usage로 비우기");

            using (var second = deck.Connect())
            {
                second.UpgradeAndHello();
                var secondState = second.ReadJson();
                Check(secondState.GetProperty("volume").GetInt32() == 55 && secondState.TryGetProperty("usage", out _), "새 연결에 최신 전체 state");
            }
        }

        // 프로토콜 오류는 연결 종료
        CheckProtocolRejected(deck, "not json", 0x1);
        CheckProtocolRejected(deck, """{"v":2,"type":"hello","client":"android"}""", 0x1);
        CheckProtocolRejected(deck, """{"v":1,"type":"action","id":1,"action":"mic","value":""}""", 0x1, hello: false);
        CheckProtocolRejected(deck, """{"v":1,"type":"action","id":1,"action":"volume","value":80}""", 0x1, hello: true);
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendBinary(new byte[] { 1, 2, 3 });
            Check(client.ExpectClosed(), "바이너리 프레임 거부");
        }
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            try
            {
                client.SendText("{\"v\":1,\"type\":\"action\",\"id\":1,\"action\":\"launch\",\"value\":\"" + new string('x', 66000) + "\"}");
            }
            catch (IOException) { }
            Check(client.ExpectClosed(), "64KiB 초과 거부");
        }
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendRawFrame(0x1, System.Text.Encoding.UTF8.GetBytes("""{"v":1,"type":"hello","client":"android"}"""), masked: false);
            Check(client.ExpectClosed(), "마스크 없는 클라이언트 프레임 거부");
        }
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendRawFrame(0x1, System.Text.Encoding.UTF8.GetBytes("""{"v":1,"type":"hello","client":"android"}"""), fin: false);
            Check(client.ExpectClosed(), "단편화 프레임 거부");
        }

        // action 디스패치·중복 id·실패 ack+state
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendText("""{"v":1,"type":"action","id":1,"action":"launch","value":"folder"}""");
            var ack = client.ReadJson();
            Check(ack.GetProperty("type").GetString() == "ack" && ack.GetProperty("id").GetInt64() == 1 && ack.GetProperty("ok").GetBoolean(), "launch 성공 ack");
            var afterAction = client.ReadJson();
            Check(afterAction.GetProperty("type").GetString() == "state", "명령 처리 후 state 갱신");
            var launchCount = deck.Executor.Calls.Count(c => c.StartsWith("launch:"));
            Check(launchCount == 1, "launch 1회 실행");

            client.SendText("""{"v":1,"type":"action","id":1,"action":"launch","value":"folder"}""");
            var duplicateAck = client.ReadJson();
            Check(duplicateAck.GetProperty("id").GetInt64() == 1 && duplicateAck.GetProperty("ok").GetBoolean(), "중복 id ack 재전송");
            Check(deck.Executor.Calls.Count(c => c.StartsWith("launch:")) == 1, "중복 id 재실행 방지");
            client.ReadJson(); // state

            client.SendText("""{"v":1,"type":"action","id":2,"action":"bogus","value":""}""");
            var failed = client.ReadJson();
            Check(!failed.GetProperty("ok").GetBoolean() && failed.GetProperty("error").GetString()!.Length > 0, "미지원 action 실패 ack");
            Check(client.ReadJson().GetProperty("type").GetString() == "state", "실패 후 현재 state");

            client.SendText("""{"v":1,"type":"action","id":3,"action":"launch","value":"missing"}""");
            Check(!client.ReadJson().GetProperty("ok").GetBoolean(), "미등록 launch 실패 ack");
            client.ReadJson();

            client.SendText("""{"v":1,"type":"action","id":4,"action":"volume","value":"80"}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean() && deck.Executor.Volume == 80, "volume 성공");
            Check(client.ReadJson().GetProperty("volume").GetInt32() == 80, "볼륨 변경 state 반영");

            client.SendText("""{"v":1,"type":"action","id":5,"action":"key","value":"Ctrl++C"}""");
            Check(!client.ReadJson().GetProperty("ok").GetBoolean(), "잘못된 단축키 실패 ack");
            client.ReadJson();

            client.SendText("""{"v":1,"type":"action","id":6,"action":"focus","value":""}""");
            Check(!client.ReadJson().GetProperty("ok").GetBoolean(), "focus 미설정 실패 ack");
            client.ReadJson();
        }

        // 새 연결에서는 같은 id 재사용 가능
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendText("""{"v":1,"type":"action","id":1,"action":"launch","value":"folder"}""");
            Check(client.ReadJson().GetProperty("ok").GetBoolean(), "연결이 바뀌면 id 재사용 가능");
            Check(deck.Executor.Calls.Count(c => c.StartsWith("launch:")) == 2, "새 연결에서 action 실행");
            client.ReadJson();
        }

        // layout 저장·offer 전송
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            var layoutJson = """{"v":1,"type":"layout","profile":1,"tiles":[{"name":"복사","icon":"copy","kind":"key","value":"Ctrl+C","span":1},{"name":"볼륨","icon":"volume","kind":"volume","value":"","span":3}]}""";
            client.SendText(layoutJson);
            WaitUntil(() => deck.Layouts.Load(1) is not null, "layout 저장");
            var saved = deck.Layouts.Load(1)!;
            Check(saved.Count == 2 && saved[1].Span == 3, "layout 내용");
            client.SendText(layoutJson);
            Thread.Sleep(100);
            Check(deck.Layouts.Load(1)!.SequenceEqual(saved), "동일 layout 반복 무해");
            client.SendText("""{"v":1,"type":"layout","profile":0,"tiles":[]}""");
            WaitUntil(() => deck.Layouts.Load(0) is { Count: 0 }, "빈 layout 저장");
            Check(!deck.Layouts.SaveFromTablet(0, new[] { new DeckTile("볼륨", "volume", "volume", "", 1) }), "잘못된 layout 저장 거부");

            var offerTiles = new[] { new DeckTile("저장", "save", "key", "Ctrl+S", 2) };
            Check(deck.Server.SendOffer(2, offerTiles, out _), "연결 중 offer 전송");
            var offer = client.ReadJson();
            Check(offer.GetProperty("type").GetString() == "layout.offer" && offer.GetProperty("profile").GetInt32() == 2
                && offer.GetProperty("tiles")[0].GetProperty("span").GetInt32() == 2, "offer 메시지 형식");
            Check(client.TryReadFrame(300) is null, "자동 재제안 없음");
            Check(!deck.Server.SendOffer(0, Array.Empty<DeckTile>(), out _), "빈 offer 거부");
            Check(!deck.Server.SendOffer(0, new[] { new DeckTile("볼륨", "volume", "volume", "", 1) }, out _), "잘못된 offer 거부");
        }
        WaitUntil(() => deck.Server.ConnectedClients == 0, "연결 종료 반영");
        Check(!deck.Server.SendOffer(0, new[] { new DeckTile("복사", "copy", "key", "Ctrl+C", 1) }, out _), "연결 없을 때 offer 거부");

        // 잘못된 layout은 연결 종료
        using (var client = deck.Connect())
        {
            client.UpgradeAndHello();
            client.ReadJson();
            client.SendText("""{"v":1,"type":"layout","profile":0,"tiles":[{"name":"볼륨","icon":"volume","kind":"volume","value":"","span":1}]}""");
            Check(client.ExpectClosed(), "잘못된 layout 거부");
        }
        Check(deck.Layouts.Load(0) is { Count: 0 }, "잘못된 layout은 기존 유지");

        // 연결 복구
        using (var recovered = deck.Connect())
        {
            recovered.UpgradeAndHello();
            var state = recovered.ReadJson();
            Check(state.GetProperty("type").GetString() == "state", "재접속 후 state");
            recovered.SendText("""{"v":1,"type":"action","id":1,"action":"mic","value":""}""");
            Check(recovered.ReadJson().GetProperty("ok").GetBoolean(), "재접속 후 action");
            recovered.ReadJson();
        }

        // 토큰 폐기 후 인증 거부
        deck.TokenOverride = " ";
        using (var revoked = new DeckTestClient(deck.Port, deck.Identity.Fingerprint))
        {
            revoked.Request("/deck", deck.Token);
            Check(revoked.LastStatus == 401, "폐기된 토큰 거부");
        }
        deck.TokenOverride = null;

        // 잘못된 지문 클라이언트는 TLS 단계에서 거부
        var failedPin = false;
        try
        {
            using var wrong = new DeckTestClient(deck.Port, new string('0', 64));
        }
        catch (System.Security.Authentication.AuthenticationException) { failedPin = true; }
        catch (IOException) { failedPin = true; }
        Check(failedPin, "지문 불일치 TLS 거부");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void VerifyServiceLifecycle()
    {
        var root = TempDirectory();
        try
        {
            var store = new FlowDeckStore(root);
            var registry = new ProgramRegistry(Path.Combine(root, "programs.json"));
            var settings = new FlowDeckSettings
            {
                Enabled = true,
                Mode = FlowDeckMode.UsbDebugging,
                Port = FreePort(),
            };
            using (var service = new FlowDeckService(() => settings, store, registry, applyAdbReverse: false))
            {
                service.RestartAsync().GetAwaiter().GetResult();
                Check(service.Running, "서비스 시작");
                Check(service.StatusText.Contains("실행 중") && !service.StatusText.Contains("127.0.0.1"),
                    "서비스 상태는 주소 없이 간단히 표시");
                var token = store.LoadToken();
                Check(token is not null, "시작 시 토큰 자동 준비");
                using var identity = store.LoadOrCreateIdentity();
                using (var client = new DeckTestClient(settings.Port, identity.Fingerprint, token))
                {
                    client.UpgradeAndHello();
                    var state = client.ReadJson();
                    Check(state.GetProperty("type").GetString() == "state", "서비스 hello state");
                    service.UpdateUsage(new UsageAdapterInput
                    {
                        ShowCodex = true,
                        CodexPrimary = new UsageWindowSnapshot(28, 300, 1800000000),
                    });
                    var updated = client.ReadJson();
                    Check(updated.GetProperty("usage")[0].GetProperty("name").GetString() == "ChatGPT", "서비스 usage 방송");
                    Check(service.SendOffer(0, new[] { new DeckTile("복사", "copy", "key", "Ctrl+C", 1) }, out _), "서비스 offer 전송");
                    Check(client.ReadJson().GetProperty("type").GetString() == "layout.offer", "서비스 offer 수신");
                }
                service.RevokeTokenAsync().GetAwaiter().GetResult();
                Check(store.LoadToken() is null, "서비스 토큰 폐기");
                service.RestartAsync().GetAwaiter().GetResult();
                Check(service.Running && store.LoadToken() is null, "폐기한 토큰은 재시작해도 자동 재발급하지 않음");
                Check(service.StatusText.Contains("토큰 없음"), "토큰 없음 상태 표시");
                var reissued = service.IssueTokenAsync().GetAwaiter().GetResult();
                Check(reissued.Length == 64 && store.LoadToken() == reissued, "토큰 재발급 후 저장");
                Check(!service.StatusText.Contains("토큰 없음"), "토큰 재발급 후 상태 갱신");
                service.StopAsync().GetAwaiter().GetResult();
                Check(!service.Running && service.StatusText == "꺼짐", "서비스 종료 상태");
                var refused = false;
                try { using var probe = new TcpClient(); probe.Connect(System.Net.IPAddress.Loopback, settings.Port); }
                catch (SocketException) { refused = true; }
                Check(refused, "종료 후 포트 닫힘");
            }
            var disabled = new FlowDeckSettings { Enabled = false, Mode = FlowDeckMode.UsbDebugging, Port = FreePort() };
            using (var service = new FlowDeckService(() => disabled, store, registry, applyAdbReverse: false))
            {
                service.RestartAsync().GetAwaiter().GetResult();
                Check(!service.Running && service.StatusText == "꺼짐", "기본 꺼짐 상태에서는 서버 미기동");
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void VerifyWindowsIntegrationQueries()
    {
        // 사용자 오디오 설정을 바꾸지 않는 읽기 전용 확인만 수행한다.
        var audio = new WindowsAudio();
        var playback = audio.TryGetPlayback(out var volume);
        Check(!playback || volume is >= 0 and <= 100, "볼륨 조회 0~100");
        var mic = audio.TryGetMicMuted(out _);
        Check(mic || !mic, "마이크 음소거 조회 호출 안전");
        var media = new WindowsMediaState();
        _ = media.TryGetPlaying();

        using var monitor = new SystemStateMonitor(() => false);
        var state = monitor.Refresh();
        Check(state.Volume is >= 0 and <= 100 && state.Usage is null, "상태 감시 기본 조회");
        var launches = new WindowsActionExecutor();
        Check(!launches.LaunchProgram(Path.Combine(TempDirectory(), "missing.exe"), out var error) && error.Length > 0,
            "없는 실행 파일 거부");
        Check(!launches.SendKey("Ctrl++C", out _), "실행기 단축키 검증");
    }

    private static void VerifyNetworkingHelpers()
    {
        Check(DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("192.168.1.17")), "192.168/16 사설");
        Check(DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("10.0.0.5")), "10/8 사설");
        Check(DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("172.16.10.1")), "172.16 사설");
        Check(DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("172.31.255.1")), "172.31 사설");
        Check(!DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("172.32.0.1")), "172.32 공인");
        Check(!DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("100.64.0.1")), "100.64 Tailscale 제외");
        Check(!DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("127.0.0.1")), "루프백 제외");
        Check(!DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("169.254.1.1")), "링크로컬 제외");
        Check(!DeckNetwork.IsPrivateIPv4(System.Net.IPAddress.Parse("8.8.8.8")), "공인 IP 제외");
        var list = DeckNetwork.GetPrivateInterfaces();
        Check(list.All(item => DeckNetwork.IsPrivateIPv4(item.Address)), "선택 목록은 사설 IPv4만");

        var parsed = AdbHelper.ParseDevices("List of devices attached\r\n" +
            "adb-R9PT80RRP3N-IzAKn8._adb-tls-connect._tcp device product:gta7litewifixx model:SM_T220 device:gta7litewifi transport_id:4\r\n" +
            "emulator-5554\tunauthorized\r\n" +
            "ABC123\tdevice\r\n");
        Check(parsed.Count == 3, "adb device 파싱 수");
        Check(parsed[0].Serial == "adb-R9PT80RRP3N-IzAKn8._adb-tls-connect._tcp" && parsed[0].Online, "무선 adb 기기 파싱");
        Check(parsed[1].Serial == "emulator-5554" && !parsed[1].Online, "unauthorized adb 기기 구분");
        Check(parsed[2].Serial == "ABC123" && parsed[2].Online, "일반 adb 기기 파싱");
        Check(!AdbHelper.ParseDevices("List of devices attached\r\n").Any(), "기기 없음 파싱");

        var adb = AdbHelper.FindAdb();
        Check(adb is null || File.Exists(adb), "adb 경로 탐색 결과는 존재하는 파일");
    }

    private static void VerifyLayoutGridEditing()
    {
        var one = new DeckTile("가", "copy", "key", "Ctrl+C", 1);
        var three = new DeckTile("나", "volume", "volume", "", 3);
        var two = new DeckTile("다", "media", "media", "", 2);
        var tiles = new[] { one, three, two };
        var rects = DeckGridLayout.Arrange(tiles, 74, 74, 8);
        Check(rects[0] == new Rectangle(0, 0, 74, 74), "1칸 배치");
        Check(rects[1].X == 82 && rects[1].Width == 3 * 74 + 2 * 8, "3칸 너비와 위치");
        Check(rects[2].X == 328 && rects[2].Width == 2 * 74 + 8 && rects[2].Y == 0, "2칸이 같은 행에 배치");
        Check(rects[2].Right == 6 * 74 + 5 * 8, "6열 오른쪽 끝");

        var wrapped = DeckGridLayout.Arrange(new[] { one, three, two, new DeckTile("라", "copy", "key", "Ctrl+V", 1) }, 74, 74, 8);
        Check(wrapped[3].Y == 82 && wrapped[3].X == 0, "6열 초과 시 다음 행으로 줄바꿈");
        var wrapped2 = DeckGridLayout.Arrange(new[] { one, three, one, two }, 74, 74, 8);
        Check(wrapped2[3].Y == 82 && wrapped2[3].X == 0, "줄바꿈 시 남은 칸 버림");
        var wideNext = DeckGridLayout.Arrange(new[] { new DeckTile("가", "volume", "volume", "", 4), new DeckTile("나", "volume", "volume", "", 3) }, 74, 74, 8);
        Check(wideNext[1].Y == 82 && wideNext[1].X == 0, "남은 칸 부족 시 다음 행");

        var single = new[] { one with { Name = "A" }, one with { Name = "B" }, one with { Name = "C" } };
        var singleRects = DeckGridLayout.Arrange(single, 74, 74, 8);
        Check(DeckGridLayout.InsertIndex(single, singleRects, new Point(5, 10), -1) == 0, "맨 앞 삽입 위치");
        Check(DeckGridLayout.InsertIndex(single, singleRects, new Point(120, 10), -1) == 2, "가운데 삽입 위치");
        Check(DeckGridLayout.InsertIndex(single, singleRects, new Point(400, 10), -1) == 3, "맨 뒤 삽입 위치");
        Check(DeckGridLayout.InsertIndex(single, singleRects, new Point(120, 10), 1) == 1, "끄는 타일 제외 삽입 위치");
        Check(DeckGridLayout.SpanFromDrag(0, 70, 74, 8, 1) == 1, "가장자리 드래그 1칸");
        Check(DeckGridLayout.SpanFromDrag(0, 160, 74, 8, 1) == 2, "가장자리 드래그 2칸");
        Check(DeckGridLayout.SpanFromDrag(0, 900, 74, 8, 1) == 6, "너비 최대 6칸");
        Check(DeckGridLayout.SpanFromDrag(0, 20, 74, 8, 2) == 2, "미디어·볼륨 최소 2칸");
        Check(DeckGridLayout.MinimumSpan(tiles[1]) == 2 && DeckGridLayout.MinimumSpan(tiles[0]) == 1, "종류별 최소 너비");
    }

    private static void VerifyCanvasEditing()
    {
        using var canvas = new DeckLayoutCanvas();
        var tiles = new List<DeckTile>
        {
            new("가", "copy", "key", "Ctrl+C", 1),
            new("나", "paste", "key", "Ctrl+V", 1),
            new("다", "save", "key", "Ctrl+S", 1),
        };
        canvas.SetTiles(tiles, 0);
        Action<MouseEventArgs> down = args => CallMouse(canvas, "OnMouseDown", args);
        Action<MouseEventArgs> move = args => CallMouse(canvas, "OnMouseMove", args);
        Action<MouseEventArgs> up = args => CallMouse(canvas, "OnMouseUp", args);

        Check(canvas.FirstTileRect.X == DeckLayoutCanvas.CanvasPadding
            && canvas.FirstTileRect.Y == DeckLayoutCanvas.CanvasPadding, "캔버스 타일이 6열 그리드 원점과 정렬");

        // 첫 타일(20,20)을 마지막 뒤로 드래그
        down(new MouseEventArgs(MouseButtons.Left, 1, 63, 63, 0));
        move(new MouseEventArgs(MouseButtons.Left, 0, 330, 63, 0));
        up(new MouseEventArgs(MouseButtons.Left, 1, 330, 63, 0));
        Check(tiles.Select(t => t.Name).SequenceEqual(new[] { "나", "다", "가" }), "캔버스 드래그로 순서 변경");
        Check(canvas.SelectedIndex == 2, "이동한 타일 선택 유지");

        // 첫 타일 오른쪽 가장자리를 끌어 3칸으로 확장 (20 + 3*(86+10) = 308)
        down(new MouseEventArgs(MouseButtons.Left, 1, 100, 63, 0));
        move(new MouseEventArgs(MouseButtons.Left, 0, 308, 63, 0));
        up(new MouseEventArgs(MouseButtons.Left, 1, 308, 63, 0));
        Check(tiles[0].Span == 3, "캔버스 가장자리 드래그로 너비 확장");
        Check(tiles.Select(t => t.Name).SequenceEqual(new[] { "나", "다", "가" }), "너비 조절 중 순서 유지");

        // 미디어·볼륨은 2칸 아래로 줄지 않는다
        var media = new DeckTile("재생", "media", "media", "", 3);
        var mediaList = new List<DeckTile> { media };
        canvas.SetTiles(mediaList, 0);
        down(new MouseEventArgs(MouseButtons.Left, 1, 294, 63, 0));
        move(new MouseEventArgs(MouseButtons.Left, 0, 20, 63, 0));
        up(new MouseEventArgs(MouseButtons.Left, 1, 20, 63, 0));
        Check(mediaList[0].Span == 2, "미디어 위젯 최소 2칸 유지");

        // 복제·삭제
        canvas.SetTiles(tiles, 1);
        canvas.DuplicateSelected();
        Check(tiles.Count == 4 && tiles[2].Name == "다", "타일 복제");
        canvas.DeleteSelected();
        Check(tiles.Count == 3, "타일 삭제");
        canvas.MoveSelected(-1);
        Check(canvas.SelectedIndex == 1, "인접 타일과 순서 교환");
    }

    private static void CallMouse(Control control, string method, MouseEventArgs args)
    {
        var info = control.GetType().GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        info.Invoke(control, new object[] { args });
    }

    private static void VerifyQr()
    {
        var pin = new string('a', 64);
        var token = new string('b', 64);
        var payload = FlowDeckQr.CreatePayload("192.168.1.17:8765", pin, token);
        Check(payload == "flowdeck://connect?v=1&address=192.168.1.17:8765&pin=" + pin + "&token=" + token, "QR 페이로드 형식");
        var png = FlowDeckQr.CreatePng(payload, 4);
        Check(png.Length > 100 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47, "QR PNG 생성");
        using (var image = Image.FromStream(new MemoryStream(png)))
            Check(image.Width >= 200 && image.Width == image.Height, "QR 이미지 정사각형");
        Check(!TryQr("192.168.1.17", pin, token), "포트 없는 주소 QR 거부");
        Check(!TryQr("192.168.1.17:8765", "abc", token), "잘못된 지문 QR 거부");
        Check(!TryQr("192.168.1.17:8765", pin, "short"), "잘못된 토큰 QR 거부");
        Check(FlowDeckQr.AndroidInstallUrl == "https://github.com/murse2000/Android_streamdeck/releases/latest",
            "Android 앱 설치 QR 링크");
        var installPng = FlowDeckQr.CreatePng(FlowDeckQr.AndroidInstallUrl, 6);
        Check(installPng.Length > 100 && installPng[0] == 0x89 && installPng[1] == 0x50, "Android 앱 설치 QR PNG 생성");
    }

    private static bool TryQr(string address, string pin, string token)
    {
        try { FlowDeckQr.CreatePayload(address, pin, token); return true; }
        catch (ArgumentException) { return false; }
    }

    private static void VerifyMaterialIcons()
    {
        foreach (var icon in DeckProtocol.Icons)
        {
            if (icon is "chrome" or "code" or "term") continue;
            Check(MaterialIcons.TryGetGlyph(icon, out _), "Material 아이콘 매핑: " + icon);
            using var bitmap = new Bitmap(32, 32);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                Check(MaterialIcons.DrawGlyph(graphics, icon, 16, 16, 27f, Color.Black), "Material 아이콘 그리기: " + icon);
            }
            var colored = 0;
            for (var y = 0; y < bitmap.Height; y++)
                for (var x = 0; x < bitmap.Width; x++)
                    if (bitmap.GetPixel(x, y).A > 0) colored++;
            Check(colored > 20, "Material 아이콘 픽셀 표시: " + icon);
        }
        Check(MaterialIcons.Tint("folder") == Color.FromArgb(0xff, 0xbb, 0x06)
            && MaterialIcons.Tint("note") == Color.FromArgb(0x08, 0x7c, 0xff)
            && MaterialIcons.Tint("moon") == Color.FromArgb(0x88, 0x53, 0xff)
            && MaterialIcons.Tint("mic") == Color.FromArgb(0xe7, 0x4e, 0x59)
            && MaterialIcons.Tint("copy") == Color.FromArgb(0x3a, 0x45, 0x59), "Android와 같은 아이콘 색상");
    }

    private static void VerifyIconImages()
    {
        using var source = new Bitmap(120, 60);
        using (var graphics = Graphics.FromImage(source))
        {
            graphics.Clear(Color.Transparent);
            using var brush = new LinearGradientBrush(new Point(0, 0), new Point(120, 60), Color.OrangeRed, Color.RoyalBlue);
            graphics.FillEllipse(brush, 10, 5, 100, 50);
        }
        Check(FlowDeckIconImage.TryFromImage(source, out var encoded, out var error), "이미지 아이콘 변환: " + error);
        Check(encoded.Length <= DeckProtocol.MaxIconImageLength, "이미지 아이콘 8KB 이하");
        Check(DeckProtocol.TryValidateImage(encoded, out _), "변환된 이미지 아이콘 검증");
        using (var decoded = FlowDeckIconImage.TryDecode(encoded))
        {
            Check(decoded is not null && decoded.Width == decoded.Height && decoded.Width <= 48, "이미지 아이콘 정사각형 48px 이하");
            var bitmap = (Bitmap)decoded!;
            var corner = bitmap.GetPixel(0, 0);
            var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            Check(corner.A == 0, "투명 PNG 아이콘 알파 유지");
            Check(center.A > 200, "이미지 아이콘 불투명 부분 유지");
        }

        var tileWithImage = new DeckTile("로고", "star", "launch", "chrome", 1, encoded);
        Check(DeckProtocol.TryValidateTile(tileWithImage, out _), "이미지 아이콘 타일 검증");
        Check(DeckProtocol.TryValidateOffer(0, new[] { tileWithImage }, out _), "이미지 아이콘 offer 검증");
        var offer = DeckProtocol.SerializeOffer(0, new[] { tileWithImage });
        Check(offer.Contains("\"image\":\"", StringComparison.Ordinal), "offer에 이미지 아이콘 포함");
        Check(DeckProtocol.TryParse(DeckProtocol.SerializeLayout(0, new[] { tileWithImage }), out var parsed,
            out _) && parsed.Tiles[0].Image == encoded && parsed.Tiles[0].Icon == "star", "이미지 아이콘 layout 왕복");
        Check(!DeckProtocol.TryParse(
            """{"v":1,"type":"layout","profile":0,"tiles":[{"name":"로고","icon":"star","kind":"launch","value":"chrome","span":1,"image":123}]}""",
            out _, out _), "숫자 이미지 필드 거부");

        Check(!DeckProtocol.TryValidateImage("AAAA", out _), "PNG가 아닌 이미지 거부");
        Check(!DeckProtocol.TryValidateImage("not base64!!", out _), "잘못된 base64 이미지 거부");
        Check(!DeckProtocol.TryValidateImage(new string('A', DeckProtocol.MaxIconImageLength + 4), out _), "이미지 길이 제한");

        var root = TempDirectory();
        try
        {
            var store = new FlowDeckStore(root);
            var layouts = new LayoutStore(store);
            Check(layouts.SaveFromTablet(0, new[] { tileWithImage }), "이미지 아이콘 layout 저장");
            var saved = layouts.Load(0);
            Check(saved is not null && saved[0].Image == encoded, "이미지 아이콘 layout 불러오기");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }

        // SVG 아이콘도 PNG로 변환해 등록할 수 있다.
        var svgRoot = TempDirectory();
        try
        {
            var svgPath = Path.Combine(svgRoot, "icon.svg");
            File.WriteAllText(svgPath,
                "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><circle cx=\"12\" cy=\"12\" r=\"11\" fill=\"#ff5500\"/></svg>");
            Check(FlowDeckIconImage.TryFromFile(svgPath, out var svgEncoded, out var svgError), "SVG 아이콘 변환: " + svgError);
            Check(DeckProtocol.TryValidateImage(svgEncoded, out _), "SVG 변환 이미지 검증");
            using (var svgBitmap = FlowDeckIconImage.TryDecode(svgEncoded))
            {
                Check(svgBitmap is not null && svgBitmap.Width == svgBitmap.Height && svgBitmap.Width <= 48,
                    "SVG 아이콘 정사각형 변환");
                var svgPixels = (Bitmap)svgBitmap!;
                var center = svgPixels.GetPixel(svgPixels.Width / 2, svgPixels.Height / 2);
                Check(center.A == 255 && center.R > 200 && center.G < 130 && center.B < 60, "SVG 색상 유지");
                Check(svgPixels.GetPixel(0, 0).A == 0, "SVG 투명 배경 유지");
            }
            var scriptPath = Path.Combine(svgRoot, "bad.svg");
            File.WriteAllText(scriptPath,
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script><rect width=\"10\" height=\"10\"/></svg>");
            Check(!FlowDeckIconImage.TryFromFile(scriptPath, out _, out _), "스크립트 SVG 거부");
            var brokenPath = Path.Combine(svgRoot, "broken.svg");
            File.WriteAllText(brokenPath, "<svg><circle></svg>");
            Check(!FlowDeckIconImage.TryFromFile(brokenPath, out _, out _), "손상된 SVG 거부");

            // WebP도 투명 배경을 유지한 PNG 아이콘으로 변환된다.
            var webpPng = Path.Combine(svgRoot, "source.png");
            var webpPath = Path.Combine(svgRoot, "icon.webp");
            using (var webpSource = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(webpSource))
                {
                    g.Clear(Color.Transparent);
                    using var brush = new SolidBrush(Color.FromArgb(0x11, 0x88, 0xee));
                    g.FillEllipse(brush, 6, 6, 52, 52);
                }
                webpSource.Save(webpPng, System.Drawing.Imaging.ImageFormat.Png);
            }
            using (var skBitmap = SkiaSharp.SKBitmap.Decode(webpPng))
            using (var skImage = SkiaSharp.SKImage.FromBitmap(skBitmap))
            using (var skData = skImage.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 100))
                File.WriteAllBytes(webpPath, skData.ToArray());
            Check(FlowDeckIconImage.TryFromFile(webpPath, out var webpEncoded, out var webpError), "WebP 아이콘 변환: " + webpError);
            Check(DeckProtocol.TryValidateImage(webpEncoded, out _), "WebP 변환 이미지 검증");
            using (var webpDecoded = FlowDeckIconImage.TryDecode(webpEncoded))
            {
                var webpPixels = (Bitmap)webpDecoded!;
                Check(webpPixels.GetPixel(0, 0).A == 0, "WebP 투명 배경 유지");
                Check(webpPixels.GetPixel(webpPixels.Width / 2, webpPixels.Height / 2).A > 200, "WebP 이미지 내용 유지");
            }
            var corruptWebp = Path.Combine(svgRoot, "broken.webp");
            File.WriteAllBytes(corruptWebp, new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0 });
            Check(!FlowDeckIconImage.TryFromFile(corruptWebp, out _, out _), "손상된 WebP 거부");
        }
        finally
        {
            try { Directory.Delete(svgRoot, true); } catch { }
        }

        // 64KiB 메시지 제한: 큰 이미지 아이콘을 여러 개 넣은 제안은 거부한다.
        var bigBytes = new byte[6000];
        bigBytes[0] = 0x89; bigBytes[1] = 0x50; bigBytes[2] = 0x4E; bigBytes[3] = 0x47;
        var bigImage = Convert.ToBase64String(bigBytes);
        Check(bigImage.Length <= DeckProtocol.MaxIconImageLength, "테스트 이미지 길이");
        var bigTiles = Enumerable.Range(0, 10)
            .Select(_ => new DeckTile("로고", "star", "launch", "chrome", 1, bigImage)).ToArray();
        Check(!DeckProtocol.TryValidateOffer(0, bigTiles, out var sizeError) && sizeError.Contains("64KB"),
            "이미지 아이콘으로 64KiB 초과 제안 거부");
    }

    private static void VerifyFormsSmoke()
    {
        var root = TempDirectory();
        try
        {
            var store = new FlowDeckStore(root);
            var settings = new FlowDeckSettings();
            var service = new FlowDeckService(() => settings, store, new ProgramRegistry(Path.Combine(root, "programs.json")),
                applyAdbReverse: false);
            using (service)
            {
                using var settingsForm = new FlowDeckForm(service, settings, () => true, () => Task.CompletedTask);
                using var advancedForm = new FlowDeckAdvancedForm(service, settings, () => true, () => Task.CompletedTask);
                using var programsForm = new ProgramIdsForm(service.Programs);
                using var layoutForm = new FlowDeckLayoutForm(service);
                using var editor = new TileEditorForm(null, service.Programs);
                Check(settingsForm.Text == "Flow Deck 연결 설정", "연결 설정 폼 생성");
                Check(settingsForm.Controls.Count <= 12, "연결 설정은 QR 중심의 간결한 화면");
                Check(advancedForm.Text == "Flow Deck 고급 설정", "고급 설정 폼 생성");
                Check(programsForm.Text == "Flow Deck 프로그램 관리", "프로그램 관리 폼 생성");
                Check(layoutForm.Text == "Flow Deck 버튼 편집", "버튼 편집 GUI 폼 생성");
                Check(layoutForm.AllActionButtonsAttached, "버튼 편집 작업대 컨트롤 연결");
                layoutForm.StartPosition = FormStartPosition.Manual;
                layoutForm.Location = new Point(20, 20);
                layoutForm.Show();
                Application.DoEvents();
                Check(layoutForm.IsWorkbenchVisible, "버튼 편집 작업대 표시");
                Check(layoutForm.Controls.Count >= 3 && layoutForm.MinimumSize.Width >= 900, "버튼 편집 반응형 크기");
                layoutForm.Close();
                Check(editor.Text == "버튼 추가", "버튼 편집 대화상자 생성");
                using var launchEditor = new TileEditorForm(new DeckTile("탐색기", "folder", "launch", "folder", 1), service.Programs);
                Check(launchEditor.ProgramIds.Contains("folder") && launchEditor.ProgramIds.Contains("chrome"),
                    "launch 편집기 프로그램 목록 선택");

                store.IssueToken();
                var qrSettings = new FlowDeckSettings { Mode = FlowDeckMode.UsbDebugging, Enabled = false };
                using var secondService = new FlowDeckService(() => qrSettings, store,
                    new ProgramRegistry(Path.Combine(root, "programs.json")), applyAdbReverse: false);
                using var qrForm = new FlowDeckForm(secondService, qrSettings, () => true, () => Task.CompletedTask);
                qrForm.StartPosition = FormStartPosition.Manual;
                qrForm.Location = new Point(40, 40);
                qrForm.Show();
                var deadline = Environment.TickCount64 + 4000;
                while (!qrForm.HasQrImage && Environment.TickCount64 < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(20);
                }
                Check(qrForm.HasQrImage, "연결 설정 창 QR 이미지 표시");
                Check(qrForm.HasInstallQrImage, "연결 설정 창 Android 앱 설치 QR 이미지 표시");
                qrForm.Close();
            }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void CheckProtocolRejected(TestDeck deck, string text, byte opcode, bool hello = true)
    {
        using var client = deck.Connect();
        client.Request("/deck", deck.Token);
        if (hello)
        {
            client.SendText("""{"v":1,"type":"hello","client":"android"}""");
            client.ReadJson();
        }
        if (opcode == 0x1) client.SendText(text);
        else client.SendRawFrame(opcode, Array.Empty<byte>());
        Check(client.ExpectClosed(), "프로토콜 오류 연결 종료: " + text[..Math.Min(24, text.Length)]);
    }

    private static void WaitUntil(Func<bool> condition, string name)
    {
        var deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return;
            Thread.Sleep(20);
        }
        throw new InvalidOperationException("대기 실패: " + name);
    }

    private static void VerifySettingsDefaults()
    {
        var settings = new FlowDeckSettings();
        Check(!settings.Enabled, "Flow Deck 기본 꺼짐");
        Check(settings.Port == 8765, "기본 포트 8765");
        Check(settings.Mode == FlowDeckMode.WiFi, "기본 연결 방식 Wi-Fi");
    }
}
