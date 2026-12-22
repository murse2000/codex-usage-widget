using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;

namespace CodexUsageWidget;

internal sealed class DeckServerOptions
{
    internal IPAddress BindAddress { get; init; } = IPAddress.Loopback;
    internal int Port { get; init; } = 8765;
    internal required X509Certificate2 Certificate { get; init; }
    internal required Func<string?> TokenProvider { get; init; }
    internal required ActionDispatcher Dispatcher { get; init; }
    internal required LayoutStore Layouts { get; init; }
    internal Func<DeckState>? StateReader { get; init; }
}

/// <summary>
/// Flow Deck WSS 서버. TcpListener + SslStream 위에 RFC6455 WebSocket을 직접 구현해
/// 추가 런타임 없이 Windows Desktop Runtime만으로 동작한다.
/// </summary>
internal sealed class DeckServer : IAsyncDisposable
{
    private const int MaxHttpHeaderBytes = 16 * 1024;
    private const int MaxDedupeIds = 1024;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly DeckServerOptions options;
    private readonly object gate = new();
    private readonly object stateLock = new();
    private readonly List<ClientConnection> clients = new();
    private TcpListener? listener;
    private CancellationTokenSource? stopping;
    private Task? acceptTask;
    private DeckState baseState = new(0, false, false, false, null);
    private DeckUsageSnapshot usage = DeckUsageSnapshot.Empty;
    private bool started;

    internal DeckServer(DeckServerOptions options) => this.options = options;

    internal int Port { get; private set; }
    internal int ConnectedClients
    {
        get
        {
            lock (gate) return clients.Count(client => client.Handshaked);
        }
    }

    internal event Action? ClientsChanged;

    internal Task StartAsync()
    {
        if (started) throw new InvalidOperationException("서버가 이미 시작되었습니다.");
        started = true;
        listener = new TcpListener(options.BindAddress, options.Port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        stopping = new CancellationTokenSource();
        acceptTask = Task.Run(() => AcceptLoopAsync(stopping.Token));
        return Task.CompletedTask;
    }

    internal void UpdateState(DeckState state)
    {
        lock (stateLock)
        {
            baseState = new DeckState(Math.Clamp(state.Volume, 0, 100), state.MicMuted, state.Playing, state.Focus, null);
        }
        Broadcast(DeckProtocol.SerializeState(new DeckState(
            Math.Clamp(state.Volume, 0, 100), state.MicMuted, state.Playing, state.Focus, null)));
    }

    internal void UpdateUsage(DeckUsageSnapshot snapshot)
    {
        lock (stateLock) usage = snapshot;
        Broadcast(DeckProtocol.SerializeState(BuildFullState()));
    }

    internal void DisconnectAll()
    {
        List<ClientConnection> snapshot;
        lock (gate) snapshot = clients.ToList();
        foreach (var client in snapshot)
        {
            client.SendClose(1001);
            client.Close();
        }
    }

    private DeckState BuildFullState()
    {
        lock (stateLock)
            return baseState with { Usage = usage };
    }

    private string FullStateJson() => DeckProtocol.SerializeState(BuildFullState());

    internal bool SendOffer(int profile, IReadOnlyList<DeckTile> tiles, out string error)
    {
        if (!DeckProtocol.TryValidateOffer(profile, tiles, out error)) return false;
        List<ClientConnection> targets;
        lock (gate) targets = clients.Where(client => client.Handshaked).ToList();
        if (targets.Count == 0)
        {
            error = "연결된 태블릿이 없습니다.";
            return false;
        }
        var bytes = EncodeFrame(0x1, Encoding.UTF8.GetBytes(DeckProtocol.SerializeOffer(profile, tiles)));
        var sent = false;
        foreach (var client in targets) sent |= client.TryEnqueue(bytes);
        if (!sent) error = "연결된 태블릿에 전송하지 못했습니다.";
        return sent;
    }

    private void Broadcast(string text)
    {
        var bytes = EncodeFrame(0x1, Encoding.UTF8.GetBytes(text));
        List<ClientConnection> targets;
        lock (gate) targets = clients.Where(client => client.Handshaked).ToList();
        foreach (var client in targets) client.TryEnqueue(bytes);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken serverToken)
    {
        using (tcp)
        {
            tcp.NoDelay = true;
            SslStream? ssl = null;
            ClientConnection? connection = null;
            try
            {
                ssl = new SslStream(tcp.GetStream(), false);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
                {
                    timeout.CancelAfter(HandshakeTimeout);
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = options.Certificate,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        AllowRenegotiation = false,
                    }, timeout.Token).ConfigureAwait(false);
                    var request = await ReadHttpRequestAsync(ssl, timeout.Token).ConfigureAwait(false);
                    if (request is null)
                    {
                        await WriteHttpErrorAsync(ssl, 400, "Bad Request", serverToken).ConfigureAwait(false);
                        return;
                    }
                    var rejection = ValidateRequest(request, out var authorize);
                    if (rejection != 0)
                    {
                        var reason = rejection switch { 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", _ => "Bad Request" };
                        await WriteHttpErrorAsync(ssl, rejection, reason, serverToken).ConfigureAwait(false);
                        return;
                    }
                    var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(
                        request.Headers["sec-websocket-key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                        "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
                    await ssl.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token).ConfigureAwait(false);
                    await ssl.FlushAsync(timeout.Token).ConfigureAwait(false);
                    _ = authorize;
                }

                connection = new ClientConnection(ssl, serverToken);
                lock (gate) clients.Add(connection);
                var writerTask = connection.RunWriterAsync();
                await ReceiveLoopAsync(connection, serverToken).ConfigureAwait(false);
                connection.Close();
                await Task.WhenAny(writerTask, Task.Delay(1000)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or AuthenticationException or OperationCanceledException
                or ObjectDisposedException or SocketException or CryptographicException)
            {
                connection?.Close();
            }
            finally
            {
                if (connection is not null)
                {
                    var wasHandshaked = connection.Handshaked;
                    lock (gate) clients.Remove(connection);
                    connection.Close();
                    if (wasHandshaked) ClientsChanged?.Invoke();
                }
                try { ssl?.Dispose(); } catch { }
            }
        }
    }

    private int ValidateRequest(HttpRequestData request, out bool authorized)
    {
        authorized = false;
        if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)) return 400;
        if (request.Path != "/deck") return 404;
        if (!request.Headers.TryGetValue("upgrade", out var upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase))
            return 400;
        if (!request.Headers.TryGetValue("connection", out var connection)
            || !connection.Split(',').Any(part => part.Trim().Equals("upgrade", StringComparison.OrdinalIgnoreCase)))
            return 400;
        if (!request.Headers.TryGetValue("sec-websocket-version", out var version) || version.Trim() != "13") return 400;
        if (!request.Headers.TryGetValue("sec-websocket-key", out var key) || !IsValidWebSocketKey(key)) return 400;

        var token = options.TokenProvider();
        if (string.IsNullOrEmpty(token)) return 403;
        request.Headers.TryGetValue("authorization", out var authorization);
        if (!FlowDeckStore.FixedTimeEquals(authorization, "Bearer " + token)) return 401;
        authorized = true;
        return 0;
    }

    private static bool IsValidWebSocketKey(string key)
    {
        try { return Convert.FromBase64String(key.Trim()).Length == 16; }
        catch (FormatException) { return false; }
    }

    private sealed class HttpRequestData
    {
        internal string Method = "";
        internal string Path = "";
        internal Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<HttpRequestData?> ReadHttpRequestAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHttpHeaderBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, 1), cancellationToken).ConfigureAwait(false);
            if (read <= 0) return null;
            length++;
            if (length >= 4 && buffer[length - 4] == '\r' && buffer[length - 3] == '\n'
                && buffer[length - 2] == '\r' && buffer[length - 1] == '\n') break;
        }
        if (length < 4) return null;
        var text = Encoding.ASCII.GetString(buffer, 0, length - 4);
        var lines = text.Split("\r\n");
        if (lines.Length == 0) return null;
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.1", StringComparison.Ordinal)) return null;
        var data = new HttpRequestData { Method = requestLine[0], Path = requestLine[1] };
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) return null;
            var name = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            if (data.Headers.TryGetValue(name, out var existing)) data.Headers[name] = existing + ", " + value;
            else data.Headers[name] = value;
        }
        return data;
    }

    private static async Task WriteHttpErrorAsync(Stream stream, int status, string reason, CancellationToken cancellationToken)
    {
        var response = $"HTTP/1.1 {status} {reason}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(ClientConnection connection, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var frame = await ReadFrameAsync(connection.Stream, cancellationToken).ConfigureAwait(false);
            if (frame is null) return;
            var (fin, opcode, payload) = frame.Value;

            if ((opcode & 0x08) != 0)
            {
                // 제어 프레임
                if (!fin || payload.Length > 125)
                {
                    connection.SendClose(1002);
                    return;
                }
                if (opcode == 0x8)
                {
                    connection.EnqueueRaw(EncodeFrame(0x8, payload));
                    return;
                }
                if (opcode == 0x9)
                {
                    connection.EnqueueRaw(EncodeFrame(0xA, payload));
                    continue;
                }
                if (opcode == 0xA) continue;
                connection.SendClose(1002);
                return;
            }

            if (opcode == 0x2)
            {
                connection.SendClose(1003);
                return;
            }
            if (opcode != 0x1 || !fin)
            {
                connection.SendClose(1003);
                return;
            }
            if (payload.Length > DeckProtocol.MaxMessageBytes)
            {
                connection.SendClose(1009);
                return;
            }

            string text;
            try { text = StrictUtf8.GetString(payload); }
            catch (DecoderFallbackException)
            {
                connection.SendClose(1007);
                return;
            }

            if (!DeckProtocol.TryParse(text, out var message, out _))
            {
                connection.SendClose(1008);
                return;
            }

            if (!connection.Handshaked)
            {
                if (message.Kind != ClientMessageKind.Hello)
                {
                    connection.SendClose(1008);
                    return;
                }
                connection.Handshaked = true;
                connection.EnqueueRaw(EncodeFrame(0x1, Encoding.UTF8.GetBytes(FullStateJson())));
                ClientsChanged?.Invoke();
                continue;
            }

            switch (message.Kind)
            {
                case ClientMessageKind.Hello:
                    break;

                case ClientMessageKind.Action:
                    HandleAction(connection, message);
                    break;

                case ClientMessageKind.Layout:
                    options.Layouts.SaveFromTablet(message.Profile, message.Tiles);
                    // layout에는 ack가 없다. Android가 승인/취소 시 layout을 다시 보낸다.
                    break;
            }
        }
    }

    private void HandleAction(ClientConnection connection, ClientMessage message)
    {
        if (connection.TryGetAck(message.ActionId, out var cached))
        {
            connection.EnqueueRaw(EncodeFrame(0x1, Encoding.UTF8.GetBytes(cached)));
            connection.EnqueueRaw(EncodeFrame(0x1, Encoding.UTF8.GetBytes(CurrentStateWithoutUsage())));
            return;
        }

        DeckAck ack;
        try { ack = options.Dispatcher.Dispatch(message.Action, message.Value); }
        catch (Exception)
        {
            ack = new DeckAck(false, "명령을 실행하지 못했습니다.");
        }
        var ackJson = DeckProtocol.SerializeAck(message.ActionId, ack.Ok, ack.Error);
        connection.RememberAck(message.ActionId, ackJson);
        connection.EnqueueRaw(EncodeFrame(0x1, Encoding.UTF8.GetBytes(ackJson)));

        if (options.StateReader is { } reader)
        {
            DeckState current;
            try { current = reader(); }
            catch (Exception) { current = baseState with { Usage = null }; }
            UpdateState(current);
        }
        else
        {
            connection.EnqueueRaw(EncodeFrame(0x1, Encoding.UTF8.GetBytes(CurrentStateWithoutUsage())));
        }
    }

    private string CurrentStateWithoutUsage()
    {
        lock (stateLock)
            return DeckProtocol.SerializeState(new DeckState(baseState.Volume, baseState.MicMuted, baseState.Playing,
                baseState.Focus, null));
    }

    private async Task<(bool Fin, byte Opcode, byte[] Payload)?> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[2];
        if (!await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false)) return null;
        var fin = (header[0] & 0x80) != 0;
        var rsv = header[0] & 0x70;
        var opcode = (byte)(header[0] & 0x0F);
        var masked = (header[1] & 0x80) != 0;
        if (rsv != 0 || !masked) return null;
        long length = header[1] & 0x7F;
        if (length == 126)
        {
            var extended = new byte[2];
            if (!await ReadExactlyAsync(stream, extended, cancellationToken).ConfigureAwait(false)) return null;
            length = BinaryPrimitives.ReadUInt16BigEndian(extended);
        }
        else if (length == 127)
        {
            var extended = new byte[8];
            if (!await ReadExactlyAsync(stream, extended, cancellationToken).ConfigureAwait(false)) return null;
            var value = BinaryPrimitives.ReadUInt64BigEndian(extended);
            if (value > int.MaxValue) return null;
            length = (long)value;
        }
        var mask = new byte[4];
        if (!await ReadExactlyAsync(stream, mask, cancellationToken).ConfigureAwait(false)) return null;
        if (length > DeckProtocol.MaxMessageBytes) return null;
        var payload = new byte[length];
        if (length > 0 && !await ReadExactlyAsync(stream, payload, cancellationToken).ConfigureAwait(false)) return null;
        for (var i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
        return (fin, opcode, payload);
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private static byte[] EncodeFrame(byte opcode, byte[] payload)
    {
        using var stream = new MemoryStream(payload.Length + 10);
        stream.WriteByte((byte)(0x80 | opcode));
        if (payload.Length < 126) stream.WriteByte((byte)payload.Length);
        else if (payload.Length <= 65535)
        {
            stream.WriteByte(126);
            stream.WriteByte((byte)(payload.Length >> 8));
            stream.WriteByte((byte)payload.Length);
        }
        else
        {
            stream.WriteByte(127);
            var length = (ulong)payload.Length;
            for (var shift = 56; shift >= 0; shift -= 8) stream.WriteByte((byte)(length >> shift));
        }
        stream.Write(payload);
        return stream.ToArray();
    }

    private sealed class ClientConnection
    {
        private readonly SslStream stream;
        private readonly CancellationTokenSource lifetime;
        private readonly Channel<byte[]> outgoing = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        private readonly object ackGate = new();
        private readonly Dictionary<long, string> acks = new();
        private readonly Queue<long> ackOrder = new();
        private volatile bool handshaked;
        private volatile bool closed;

        internal ClientConnection(SslStream stream, CancellationToken serverToken)
        {
            this.stream = stream;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        }

        internal Stream Stream => stream;
        internal bool Handshaked { get => handshaked; set => handshaked = value; }

        internal bool TryEnqueue(byte[] frame)
        {
            if (closed) return false;
            if (outgoing.Writer.TryWrite(frame)) return true;
            Close();
            return false;
        }

        internal void EnqueueRaw(byte[] frame) => TryEnqueue(frame);

        internal void SendClose(ushort code)
        {
            var payload = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(payload, code);
            EnqueueRaw(EncodeFrame(0x8, payload));
            closed = true;
        }

        internal bool TryGetAck(long id, out string ack)
        {
            lock (ackGate) return acks.TryGetValue(id, out ack!);
        }

        internal void RememberAck(long id, string ack)
        {
            lock (ackGate)
            {
                if (acks.ContainsKey(id)) return;
                acks[id] = ack;
                ackOrder.Enqueue(id);
                while (ackOrder.Count > MaxDedupeIds) acks.Remove(ackOrder.Dequeue());
            }
        }

        internal async Task RunWriterAsync()
        {
            try
            {
                await foreach (var frame in outgoing.Reader.ReadAllAsync(lifetime.Token).ConfigureAwait(false))
                {
                    await stream.WriteAsync(frame, lifetime.Token).ConfigureAwait(false);
                    await stream.FlushAsync(lifetime.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
            {
                Close();
            }
        }

        internal void Close()
        {
            if (closed && outgoing.Reader.Completion.IsCompleted) return;
            closed = true;
            outgoing.Writer.TryComplete();
            try { lifetime.CancelAfter(1500); } catch { }
        }
    }

    internal async Task StopAsync()
    {
        if (!started) return;
        started = false;
        try { stopping?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        List<ClientConnection> snapshot;
        lock (gate) snapshot = clients.ToList();
        foreach (var client in snapshot) client.Close();
        if (acceptTask is not null)
        {
            try { await Task.WhenAny(acceptTask, Task.Delay(1500)).ConfigureAwait(false); } catch { }
            acceptTask = null;
        }
        await Task.Delay(100).ConfigureAwait(false);
        stopping?.Dispose();
        stopping = null;
        listener = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        lock (gate) clients.Clear();
    }
}
