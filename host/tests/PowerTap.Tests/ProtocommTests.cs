using System.Text.Json;
using Google.Protobuf;
using PowerTap.Device.Protocomm;
using PowerTap.Device.Protocomm.Proto;

namespace PowerTap.Tests;

public sealed class ProtocommTests
{
    private static readonly Dictionary<string, string> Golden = JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden", "golden.json")))!;

    private static string Hex(byte[] b) => Convert.ToHexStringLower(b);

    /// <summary>Records every request and answers from a queue of canned responses.</summary>
    private sealed class FakeTransport : IProtocommTransport
    {
        public List<(string Endpoint, byte[] Data)> Sent { get; } = [];
        public Queue<byte[]> Replies { get; } = new();

        public Task<byte[]> SendAsync(string endpoint, byte[] data, CancellationToken ct)
        {
            Sent.Add((endpoint, data));
            return Task.FromResult(Replies.Count > 0 ? Replies.Dequeue() : []);
        }

        public void Reply(IMessage message) => Replies.Enqueue(message.ToByteArray());
    }

    [Fact]
    public async Task Session_request_matches_golden()
    {
        var t = new FakeTransport();
        t.Reply(new SessionData
        {
            SecVer = SecSchemeVersion.SecScheme0,
            Sec0 = new Sec0Payload { Msg = Sec0MsgType.S0SessionResponse, Sr = new S0SessionResp { Status = Status.Success } },
        });
        await new ProvisioningClient(t).EstablishSessionAsync(CancellationToken.None);
        var (endpoint, data) = Assert.Single(t.Sent);
        Assert.Equal("prov-session", endpoint);
        Assert.Equal(Golden["session_command"], Hex(data));
    }

    [Fact]
    public async Task Session_rejects_other_security_scheme()
    {
        var t = new FakeTransport();
        t.Reply(new SessionData { SecVer = SecSchemeVersion.SecScheme2 });
        await Assert.ThrowsAsync<ProvisioningException>(() => new ProvisioningClient(t).EstablishSessionAsync(CancellationToken.None));
    }

    [Fact]
    public async Task SetConfig_and_apply_match_golden()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiConfigPayload { Msg = WiFiConfigMsgType.TypeRespSetConfig, RespSetConfig = new RespSetConfig { Status = Status.Success } });
        t.Reply(new WiFiConfigPayload { Msg = WiFiConfigMsgType.TypeRespApplyConfig, RespApplyConfig = new RespApplyConfig { Status = Status.Success } });
        await new ProvisioningClient(t).SendConfigAsync("TestAP", "password123", CancellationToken.None);
        Assert.Equal(2, t.Sent.Count);
        Assert.All(t.Sent, s => Assert.Equal("prov-config", s.Endpoint));
        Assert.Equal(Golden["set_config"], Hex(t.Sent[0].Data));
        Assert.Equal(Golden["apply_config"], Hex(t.Sent[1].Data));
    }

    [Fact]
    public async Task SetConfig_failure_status_throws()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiConfigPayload { Msg = WiFiConfigMsgType.TypeRespSetConfig, RespSetConfig = new RespSetConfig { Status = Status.InvalidArgument } });
        await Assert.ThrowsAsync<ProvisioningException>(() => new ProvisioningClient(t).SendConfigAsync("TestAP", "x", CancellationToken.None));
        Assert.Single(t.Sent);
    }

    [Fact]
    public async Task Status_request_matches_golden()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiConfigPayload
        {
            Msg = WiFiConfigMsgType.TypeRespGetStatus,
            RespGetStatus = new RespGetStatus
            {
                StaState = WifiStationState.Connected,
                Connected = new WifiConnectedState { Ip4Addr = "192.168.1.50" },
            },
        });
        var status = await new ProvisioningClient(t).GetStatusAsync(CancellationToken.None);
        Assert.Equal(Golden["get_status"], Hex(t.Sent[0].Data));
        Assert.Equal("prov-config", t.Sent[0].Endpoint);
        Assert.Equal(new ProvStatus(ProvState.Connected, null, "192.168.1.50"), status);
    }

    [Fact]
    public async Task Status_failed_auth_maps_reason()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiConfigPayload
        {
            Msg = WiFiConfigMsgType.TypeRespGetStatus,
            RespGetStatus = new RespGetStatus { StaState = WifiStationState.ConnectionFailed, FailReason = WifiConnectFailedReason.AuthError },
        });
        var status = await new ProvisioningClient(t).GetStatusAsync(CancellationToken.None);
        Assert.Equal(ProvState.ConnectionFailed, status.State);
        Assert.Equal("AuthError", status.FailReason);
        Assert.Null(status.Ip);
    }

    private static WiFiScanResult Ap(int n) => new()
    {
        Ssid = ByteString.CopyFromUtf8($"AP{n}"),
        Rssi = -40 - n,
        Channel = (uint)n,
        Auth = WifiAuthMode.Wpa2Psk,
        Bssid = ByteString.CopyFrom(1, 2, 3, 4, 5, (byte)n),
    };

    [Fact]
    public async Task Scan_pages_results()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanStart, RespScanStart = new RespScanStart() });
        t.Reply(new WiFiScanPayload
        {
            Msg = WiFiScanMsgType.TypeRespScanStatus,
            RespScanStatus = new RespScanStatus { ScanFinished = true, ResultCount = 6 },
        });
        var first = new RespScanResult();
        first.Entries.Add([Ap(0), Ap(1), Ap(2), Ap(3)]);
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanResult, RespScanResult = first });
        var second = new RespScanResult();
        second.Entries.Add([Ap(4), Ap(5)]);
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanResult, RespScanResult = second });

        var list = await new ProvisioningClient(t).ScanAsync(CancellationToken.None);

        Assert.All(t.Sent, s => Assert.Equal("prov-scan", s.Endpoint));
        Assert.Equal(
            [Golden["scan_start"], Golden["scan_status"], Golden["scan_result_0_4"], Golden["scan_result_4_2"]],
            t.Sent.Select(s => Hex(s.Data)).ToArray());
        Assert.Equal(6, list.Count);
        Assert.Equal("AP5", list[5].Ssid);
        Assert.Equal(-45, list[5].Rssi);
        Assert.Equal((int)WifiAuthMode.Wpa2Psk, list[5].AuthMode);
        Assert.Equal(5, list[5].Channel);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 5 }, list[5].Bssid);
    }

    [Fact]
    public async Task Scan_with_no_results_sends_no_result_request()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanStart, RespScanStart = new RespScanStart() });
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanStatus, RespScanStatus = new RespScanStatus { ScanFinished = true } });
        var list = await new ProvisioningClient(t).ScanAsync(CancellationToken.None);
        Assert.Empty(list);
        Assert.Equal(2, t.Sent.Count);
    }

    [Fact]
    public async Task Scan_error_status_throws()
    {
        var t = new FakeTransport();
        t.Reply(new WiFiScanPayload { Msg = WiFiScanMsgType.TypeRespScanStart, Status = Status.InternalError });
        await Assert.ThrowsAsync<ProvisioningException>(() => new ProvisioningClient(t).ScanAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Device_info_uses_custom_endpoint()
    {
        var t = new FakeTransport();
        t.Replies.Enqueue("""{"mac":"AA:BB:CC:DD:EE:FF","ble":"AA:BB:CC:DD:EE:01","host":"powertap","fw":"0.1.0"}"""u8.ToArray());
        var json = await new ProvisioningClient(t).GetDeviceInfoJsonAsync(CancellationToken.None);
        Assert.Equal("powertap-info", t.Sent[0].Endpoint);
        Assert.NotEmpty(t.Sent[0].Data);
        Assert.Contains("\"host\":\"powertap\"", json);
    }
}
