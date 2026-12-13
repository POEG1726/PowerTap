using System.Net.WebSockets;
using PowerTap.Contracts;
using PowerTap.Device;

namespace PowerTap.Service;

/// <summary>
/// WebSocket link to ws://{target}/ws. Each text message is one sample (design spec section 7.3). The link counts as
/// lost when the socket closes or nothing arrives for 5 s (the device pushes every 400 ms).
/// </summary>
internal sealed class LanClient : ISampleSource
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private readonly ClientWebSocket socket;
    private readonly CancellationTokenSource stop = new();
    private readonly Action<string>? log;
    private readonly object gate = new();
    private readonly Task loop;
    private Action? lost;
    private bool ended;
    private int disposed;

    private LanClient(ClientWebSocket socket, string target, Action<string>? log)
    {
        this.socket = socket;
        this.log = log;
        Target = target;
        loop = Task.Run(ReceiveLoopAsync);
    }

    public LinkKind Kind => LinkKind.Lan;
    public string Target { get; }
    public event Action<DeviceSample>? Sample;

    /// <summary>A handler added after the link already ended is called at once, so the loss is never missed.</summary>
    public event Action? Lost
    {
        add
        {
            bool call;
            lock (gate)
            {
                lost += value;
                call = ended;
            }
            if (call) value?.Invoke();
        }
        remove { lock (gate) lost -= value; }
    }

    public static async Task<LanClient?> TryConnectAsync(IReadOnlyList<string> targets, Action<string>? log, CancellationToken ct)
    {
        foreach (var target in targets)
        {
            var socket = new ClientWebSocket();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ConnectTimeout);
                await socket.ConnectAsync(new Uri($"ws://{target}/ws"), timeout.Token).ConfigureAwait(false);
                return new LanClient(socket, target, log);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpRequestException
                or UriFormatException or IOException)
            {
                socket.Dispose();
                ct.ThrowIfCancellationRequested();
            }
        }
        return null;
    }

    /// <summary>GET /api/info once. Null when it fails.</summary>
    public async Task<DeviceInfo?> GetInfoAsync(CancellationToken ct)
    {
        try
        {
            var body = await Http.GetByteArrayAsync(new Uri($"http://{Target}/api/info"), ct).ConfigureAwait(false);
            return DeviceInfo.Parse(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException)
        {
            log?.Invoke($"读取 /api/info 失败：{ex.Message}");
            return null;
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[4096];
        var message = new MemoryStream();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                silence.CancelAfter(SilenceTimeout);
                var r = await socket.ReceiveAsync(buffer, silence.Token).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    // Complete the close handshake so the device can release the socket at once.
                    using var bye = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    bye.CancelAfter(TimeSpan.FromSeconds(1));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, bye.Token).ConfigureAwait(false);
                    break;
                }
                message.Write(buffer, 0, r.Count);
                if (message.Length > 64 * 1024) throw new WebSocketException("WebSocket message too large.");
                if (!r.EndOfMessage) continue;
                if (r.MessageType == WebSocketMessageType.Text)
                {
                    try { Sample?.Invoke(SampleJson.Parse(message.GetBuffer().AsSpan(0, (int)message.Length))); }
                    catch (FormatException ex) { log?.Invoke($"WebSocket 消息无法解析：{ex.Message}"); }
                }
                message.SetLength(0);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            if (!stop.IsCancellationRequested) log?.Invoke($"WebSocket 断开：{ex.Message}");
        }
        finally
        {
            Action? handlers;
            lock (gate)
            {
                ended = true;
                handlers = lost;
            }
            if (!stop.IsCancellationRequested) handlers?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync().ConfigureAwait(false);
        socket.Abort();
        try { await loop.ConfigureAwait(false); } catch (Exception) { /* the loop reports its own errors */ }
        socket.Dispose();
        stop.Dispose();
    }
}
