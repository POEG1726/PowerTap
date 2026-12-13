using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using PowerTap.Contracts;
using PowerTap.Service;

namespace PowerTap.Tests;

public sealed class LanClientTests
{
    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Receives_samples_and_reports_loss()
    {
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var serverSocket = new TaskCompletionSource<WebSocket>();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                var ctx = await listener.GetContextAsync();
                if (ctx.Request.Url!.AbsolutePath == "/ws" && ctx.Request.IsWebSocketRequest)
                    serverSocket.TrySetResult((await ctx.AcceptWebSocketAsync(null)).WebSocket);
                else if (ctx.Request.Url.AbsolutePath == "/api/info")
                {
                    var body = """{"fw":"0.1.0","mac":"AA:BB:CC:DD:EE:FF","ble":"AA:BB:CC:DD:EE:01","host":"powertap","ip":"192.168.1.50"}"""u8.ToArray();
                    await ctx.Response.OutputStream.WriteAsync(body);
                    ctx.Response.Close();
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            }
        });

        // The first target does not answer; the client moves on to the second.
        var lan = await LanClient.TryConnectAsync([$"localhost:{FreePort()}", $"localhost:{port}"], null, CancellationToken.None);
        Assert.NotNull(lan);
        await using var client = lan;
        Assert.Equal($"localhost:{port}", lan.Target);

        var samples = new TaskCompletionSource<DeviceSample>();
        var lost = new TaskCompletionSource();
        lan.Sample += s => samples.TrySetResult(s);
        lan.Lost += () => lost.TrySetResult();

        var ws = await serverSocket.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var json = Encoding.UTF8.GetBytes("""{"seq":7,"uptime_ms":1000,"v":230.1,"i":0.5,"relay":true,"rssi":-60}""");
        // Split over two frames to check reassembly.
        await ws.SendAsync(json.AsMemory(0, 10), WebSocketMessageType.Text, false, CancellationToken.None);
        await ws.SendAsync(json.AsMemory(10), WebSocketMessageType.Text, true, CancellationToken.None);
        var s = await samples.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(7u, s.Seq);
        Assert.Equal(230.1, s.V);
        Assert.Equal(LinkKind.Lan, s.Link);

        var info = await lan.GetInfoAsync(CancellationToken.None);
        Assert.Equal("AA:BB:CC:DD:EE:01", info?.Ble);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // A handler added after the loss still hears about it.
        var late = false;
        lan.Lost += () => late = true;
        Assert.True(late);
        listener.Stop();
    }

    [Fact]
    public void Lan_targets_add_local_suffix_and_ip()
    {
        Assert.Equal(["powertap.local"], DeviceStore.LanTargets(DeviceRecord.Empty));
        Assert.Equal(["powertap.local", "192.168.1.50"], DeviceStore.LanTargets(new DeviceRecord("powertap", "192.168.1.50", null, null)));
        Assert.Equal(["192.168.1.9"], DeviceStore.LanTargets(new DeviceRecord("192.168.1.9", "192.168.1.9", null, null)));
    }

    [Fact]
    public void Store_merges_device_info()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PowerTapTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DeviceStore(dir);
            Assert.Equal(DeviceRecord.Empty, store.Load());
            store.Save(new DeviceRecord("powertap", null, null, null));
            var merged = store.Merge(new Device.DeviceInfo("0.1.0", "AA:BB:CC:DD:EE:FF", "AA:BB:CC:DD:EE:01", "other", "192.168.1.50", 0, "", ""));
            Assert.Equal(new DeviceRecord("powertap", "192.168.1.50", "AA:BB:CC:DD:EE:FF", 0xAABBCCDDEE01UL), merged);
            Assert.Equal(merged, new DeviceStore(dir).Load());
            store.Forget();
            Assert.Equal(DeviceRecord.Empty, store.Load());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
