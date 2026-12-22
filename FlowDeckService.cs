using System.Net.Sockets;
using System.Security.Cryptography;

namespace CodexUsageWidget;

/// <summary>
/// Flow Deck 수명주기 조합. 서버·상태 감시·ADB 역방향 터널을 관리하고 UI에는 비차단 async API만 노출한다.
/// </summary>
internal sealed class FlowDeckService : IDisposable
{
    private readonly FlowDeckStore store;
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private readonly Func<FlowDeckSettings> settingsProvider;
    private readonly bool applyAdbReverse;
    private readonly object textGate = new();
    private readonly WindowsActionExecutor executor = new();
    private readonly ActionDispatcher dispatcher;
    private readonly SystemStateMonitor monitor;
    private DeckServer? server;
    private DeckIdentity? identity;
    private volatile string? token;
    private volatile DeckUsageSnapshot latestUsage = DeckUsageSnapshot.Empty;
    private string statusBase = "꺼짐";
    private string statusDetail = "";
    private string? reverseAdb;
    private string? reverseSerial;
    private int reversePort;
    private bool disposed;

    internal FlowDeckService(Func<FlowDeckSettings> settingsProvider, FlowDeckStore? store = null,
        ProgramRegistry? programs = null, bool applyAdbReverse = true)
    {
        this.settingsProvider = settingsProvider;
        this.store = store ?? new FlowDeckStore();
        this.applyAdbReverse = applyAdbReverse;
        Layouts = new LayoutStore(this.store);
        Programs = programs ?? new ProgramRegistry();
        dispatcher = new ActionDispatcher(Programs, () => settingsProvider().FocusProgramId,
            () => settingsProvider().FocusShortcut, executor);
        monitor = new SystemStateMonitor(() => dispatcher.FocusActive);
        monitor.StateChanged += OnStateChanged;
    }

    internal FlowDeckStore Store => store;
    internal LayoutStore Layouts { get; }
    internal ProgramRegistry Programs { get; }
    internal ActionDispatcher Dispatcher => dispatcher;

    internal event Action? StatusChanged;

    internal bool Running => server is not null;
    internal int ConnectedClients => server?.ConnectedClients ?? 0;

    internal string StatusText
    {
        get
        {
            lock (textGate)
            {
                var text = statusBase;
                if (statusDetail.Length > 0) text += " · " + statusDetail;
                if (server is { } running) text += $" · 연결 {running.ConnectedClients}대";
                return text;
            }
        }
    }

    internal void UpdateUsage(UsageAdapterInput input)
    {
        DeckUsageSnapshot snapshot;
        try { snapshot = UsageAdapter.Build(input); }
        catch (Exception) { return; }
        latestUsage = snapshot;
        server?.UpdateUsage(snapshot);
    }

    internal async Task RestartAsync()
    {
        await operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            if (disposed) return;
            if (!settingsProvider().Enabled)
            {
                SetStatus("꺼짐", "");
                return;
            }
            await StartCoreAsync().ConfigureAwait(false);
        }
        finally { operationGate.Release(); }
    }

    internal async Task StopAsync()
    {
        await operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            SetStatus("꺼짐", "");
        }
        finally { operationGate.Release(); }
    }

    private async Task StartCoreAsync()
    {
        var settings = settingsProvider();
        settings.Normalize();
        if (!DeckNetwork.TryResolveBindAddress(settings, out var bindAddress, out var interfaceLabel, out var networkError))
        {
            SetStatus("시작 실패", networkError);
            return;
        }

        var port = settings.Port;
        DeckIdentity loadedIdentity;
        string? loadedToken;
        try
        {
            (loadedIdentity, loadedToken) = await Task.Run(() =>
            {
                var cert = store.LoadOrCreateIdentity();
                // 처음 켤 때는 토큰을 자동 발급하지만, 사용자가 폐기한 토큰은 재시작해도 자동으로 되살리지 않는다.
                var issued = store.LoadToken();
                if (issued is null && !store.WasTokenRevoked) issued = store.IssueToken();
                return (cert, issued);
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            SetStatus("시작 실패", "인증서 또는 토큰을 준비하지 못했습니다.");
            return;
        }
        identity = loadedIdentity;
        token = loadedToken;

        var newServer = new DeckServer(new DeckServerOptions
        {
            BindAddress = bindAddress,
            Port = port,
            Certificate = identity.Certificate,
            TokenProvider = () => token,
            Dispatcher = dispatcher,
            // token이 null이면 모든 연결이 403으로 거절된다.
            Layouts = Layouts,
            StateReader = ReadStateFresh,
        });
        try
        {
            await newServer.StartAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is SocketException or InvalidOperationException or IOException)
        {
            await newServer.DisposeAsync().ConfigureAwait(false);
            DisposeIdentity();
            token = null;
            var reason = error is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }
                ? $"포트 {port}을(를) 이미 사용 중입니다."
                : "서버를 시작하지 못했습니다.";
            SetStatus("시작 실패", reason);
            return;
        }

        server = newServer;
        newServer.ClientsChanged += OnClientsChanged;
        monitor.Start();
        newServer.UpdateState(ReadStateFresh());
        newServer.UpdateUsage(latestUsage);

        var detail = loadedToken is null ? "토큰 없음 · 연결 설정에서 새 토큰을 발급하세요" : "";
        var baseText = interfaceLabel + ":" + port;
        if (settings.Mode == FlowDeckMode.UsbDebugging && applyAdbReverse)
        {
            var adb = AdbHelper.FindAdb();
            if (adb is null)
            {
                detail = AppendDetail(detail, "adb를 찾을 수 없습니다");
            }
            else
            {
                var serial = settings.AdbSerial;
                var applied = await Task.Run(() =>
                {
                    var ok = AdbHelper.ApplyReverse(adb, serial, port, out var adbError);
                    return (ok, adbError);
                }).ConfigureAwait(false);
                if (applied.ok)
                {
                    reverseAdb = adb;
                    reverseSerial = serial;
                    reversePort = port;
                    if (string.IsNullOrWhiteSpace(serial))
                    {
                        try
                        {
                            var connected = AdbHelper.ListDevices(adb).FirstOrDefault(device => device.Online);
                            if (connected is not null) reverseSerial = connected.Serial;
                        }
                        catch (Exception) { }
                    }
                    detail = AppendDetail(detail, "adb reverse 적용됨");
                }
                else
                {
                    detail = AppendDetail(detail, "adb reverse 실패: " + applied.adbError);
                }
            }
        }
        SetStatus("실행 중 · " + interfaceLabel + ":" + port, detail);
    }

    private static string AppendDetail(string current, string extra)
        => current.Length == 0 ? extra : current + " / " + extra;

    private async Task StopCoreAsync()
    {
        monitor.Stop();
        var running = server;
        server = null;
        if (running is not null)
        {
            running.ClientsChanged -= OnClientsChanged;
            try { await running.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        if (reverseAdb is { } adb)
        {
            var serial = reverseSerial;
            var port = reversePort;
            reverseAdb = null;
            reverseSerial = null;
            await Task.Run(() => AdbHelper.RemoveReverse(adb, serial, port)).ConfigureAwait(false);
        }
        DisposeIdentity();
        token = null;
    }

    private void DisposeIdentity()
    {
        identity?.Dispose();
        identity = null;
    }

    private void OnStateChanged(DeckState state) => server?.UpdateState(state);

    private void OnClientsChanged()
    {
        RaiseStatusChanged();
    }

    private DeckState ReadStateFresh()
    {
        // 명령 처리 뒤 DeckServer가 ack와 state를 한 번씩 보내므로 여기서는 중복 방송하지 않는다.
        var state = monitor.Refresh(notify: false);
        return new DeckState(state.Volume, state.MicMuted, state.Playing, dispatcher.FocusActive, null);
    }

    private void SetStatus(string text, string detail)
    {
        lock (textGate)
        {
            statusBase = text;
            statusDetail = detail;
        }
        RaiseStatusChanged();
    }

    private void RaiseStatusChanged()
    {
        try { StatusChanged?.Invoke(); }
        catch (Exception) { }
    }

    internal bool SendOffer(int profile, IReadOnlyList<DeckTile> tiles, out string error)
    {
        var running = server;
        if (running is null)
        {
            error = "서버가 꺼져 있습니다. Flow Deck을 켠 뒤 다시 시도하세요.";
            return false;
        }
        return running.SendOffer(profile, tiles, out error);
    }

    internal async Task<string> IssueTokenAsync()
    {
        var issued = await Task.Run(() => store.IssueToken()).ConfigureAwait(false);
        token = issued;
        UpdateTokenStatus(hasToken: true);
        server?.DisconnectAll();
        RaiseStatusChanged();
        return issued;
    }

    internal async Task RevokeTokenAsync()
    {
        await Task.Run(() => store.RevokeToken()).ConfigureAwait(false);
        token = null;
        UpdateTokenStatus(hasToken: false);
        server?.DisconnectAll();
        RaiseStatusChanged();
    }

    private void UpdateTokenStatus(bool hasToken)
    {
        lock (textGate)
        {
            if (statusBase == "꺼짐" || statusBase.StartsWith("시작 실패", StringComparison.Ordinal)) return;
            const string missing = "토큰 없음 · 연결 설정에서 새 토큰을 발급하세요";
            if (!hasToken)
            {
                statusDetail = AppendDetail(statusDetail, missing);
            }
            else if (statusDetail.Contains(missing, StringComparison.Ordinal))
            {
                statusDetail = statusDetail.Replace(missing, "", StringComparison.Ordinal).Trim(' ', '/');
            }
        }
        RaiseStatusChanged();
    }

    internal async Task<string> GetFingerprintAsync()
    {
        if (identity is { } current) return current.Fingerprint;
        var fingerprint = await Task.Run(() =>
        {
            using var loaded = store.LoadOrCreateIdentity();
            return loaded.Fingerprint;
        }).ConfigureAwait(false);
        RaiseStatusChanged();
        return fingerprint;
    }

    internal async Task<string> RegenerateIdentityAsync()
    {
        await operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var fingerprint = await Task.Run(() =>
            {
                using var regenerated = store.RegenerateIdentity();
                return regenerated.Fingerprint;
            }).ConfigureAwait(false);
            // 실행 중이면 새 인증서로 다시 바인딩하고, 꺼져 있으면 다음 시작 때 새 인증서를 쓴다.
            await StopCoreAsync().ConfigureAwait(false);
            if (settingsProvider().Enabled) await StartCoreAsync().ConfigureAwait(false);
            else SetStatus("꺼짐", "");
            return fingerprint;
        }
        finally { operationGate.Release(); }
    }

    internal bool HasToken => store.LoadToken() is not null;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        operationGate.Wait();
        try
        {
            monitor.StateChanged -= OnStateChanged;
            monitor.Dispose();
            var running = server;
            server = null;
            if (running is not null)
            {
                running.ClientsChanged -= OnClientsChanged;
                try { running.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            }
            if (reverseAdb is { } adb)
            {
                try { AdbHelper.RemoveReverse(adb, reverseSerial, reversePort); } catch { }
            }
            DisposeIdentity();
            operationGate.Dispose();
        }
        finally
        {
            // operationGate가 이미 해제되었으므로 Release하지 않는다.
        }
    }
}
