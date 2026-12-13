using System.Text;
using Google.Protobuf;
using PowerTap.Device.Protocomm.Proto;

namespace PowerTap.Device.Protocomm;

public sealed record WifiNetwork(string Ssid, int Rssi, int AuthMode, byte[] Bssid, int Channel);

public enum ProvState { Connecting, Connected, Disconnected, ConnectionFailed }

/// <summary>FailReason is the protocomm enum name ("AuthError", "NetworkNotFound"); Ip is set once connected.</summary>
public sealed record ProvStatus(ProvState State, string? FailReason, string? Ip);

/// <summary>
/// ESP-IDF wifi_provisioning client with protocomm security 0 (plain text). The message sequences follow
/// tools/esp_prov in ESP-IDF v5.5.4 byte for byte.
/// </summary>
public sealed class ProvisioningClient(IProtocommTransport t)
{
    public const string SessionEndpoint = "prov-session";
    public const string ScanEndpoint = "prov-scan";
    public const string ConfigEndpoint = "prov-config";
    public const string InfoEndpoint = "powertap-info";

    /// <summary>protocomm_ble limits a characteristic value to 256 bytes, so esp_prov reads at most 4 entries per page.</summary>
    public const int ScanPageSize = 4;

    private async Task<T> ExchangeAsync<T>(string endpoint, IMessage request, MessageParser<T> parser, CancellationToken ct)
        where T : IMessage<T>
    {
        var reply = await t.SendAsync(endpoint, request.ToByteArray(), ct).ConfigureAwait(false);
        try { return parser.ParseFrom(reply); }
        catch (InvalidProtocolBufferException ex) { throw new ProvisioningException($"{endpoint}: invalid response.", ex); }
    }

    /// <summary>Security 0 handshake: one S0SessionCmd, and the reply must report scheme 0.</summary>
    public async Task EstablishSessionAsync(CancellationToken ct)
    {
        var request = new SessionData
        {
            SecVer = SecSchemeVersion.SecScheme0,
            Sec0 = new Sec0Payload { Sc = new S0SessionCmd() },
        };
        var reply = await ExchangeAsync(SessionEndpoint, request, SessionData.Parser, ct).ConfigureAwait(false);
        if (reply.SecVer != SecSchemeVersion.SecScheme0)
            throw new ProvisioningException($"设备使用的安全方案是 {reply.SecVer}，本程序只支持 security 0。");
    }

    /// <summary>Blocking scan start, then status, then the results in pages of <see cref="ScanPageSize"/>.</summary>
    public async Task<IReadOnlyList<WifiNetwork>> ScanAsync(CancellationToken ct)
    {
        var start = new WiFiScanPayload
        {
            Msg = WiFiScanMsgType.TypeCmdScanStart,
            CmdScanStart = new CmdScanStart { Blocking = true, Passive = false, GroupChannels = 0, PeriodMs = 120 },
        };
        CheckScan(await ExchangeAsync(ScanEndpoint, start, WiFiScanPayload.Parser, ct).ConfigureAwait(false), "start");

        // esp_prov sets only the message type here, without the empty CmdScanStatus.
        var statusRequest = new WiFiScanPayload { Msg = WiFiScanMsgType.TypeCmdScanStatus };
        var status = await ExchangeAsync(ScanEndpoint, statusRequest, WiFiScanPayload.Parser, ct).ConfigureAwait(false);
        CheckScan(status, "status");

        var list = new List<WifiNetwork>();
        var remaining = (int)(status.RespScanStatus?.ResultCount ?? 0);
        var index = 0;
        while (remaining > 0)
        {
            var count = Math.Min(remaining, ScanPageSize);
            var page = new WiFiScanPayload
            {
                Msg = WiFiScanMsgType.TypeCmdScanResult,
                CmdScanResult = new CmdScanResult { StartIndex = (uint)index, Count = (uint)count },
            };
            var reply = await ExchangeAsync(ScanEndpoint, page, WiFiScanPayload.Parser, ct).ConfigureAwait(false);
            CheckScan(reply, "result");
            if (reply.RespScanResult is { } result)
                foreach (var e in result.Entries)
                    list.Add(new WifiNetwork(SsidText(e.Ssid), e.Rssi, (int)e.Auth, e.Bssid.ToByteArray(), (int)e.Channel));
            remaining -= count;
            index += count;
        }
        return list;
    }

    private static void CheckScan(WiFiScanPayload reply, string step)
    {
        if (reply.Status != Status.Success) throw new ProvisioningException($"WiFi 扫描失败（{step}：{reply.Status}）。");
    }

    /// <summary>SSIDs are raw bytes; most routers use UTF-8 (Chinese names included). Trailing NULs are dropped.</summary>
    internal static string SsidText(ByteString ssid) => Encoding.UTF8.GetString(ssid.Span).TrimEnd('\0');

    /// <summary>SetConfig, then ApplyConfig. Each must answer with status Success.</summary>
    public async Task SendConfigAsync(string ssid, string pass, CancellationToken ct)
    {
        var set = new WiFiConfigPayload
        {
            Msg = WiFiConfigMsgType.TypeCmdSetConfig,
            CmdSetConfig = new CmdSetConfig { Ssid = ByteString.CopyFromUtf8(ssid), Passphrase = ByteString.CopyFromUtf8(pass) },
        };
        var setReply = await ExchangeAsync(ConfigEndpoint, set, WiFiConfigPayload.Parser, ct).ConfigureAwait(false);
        var setStatus = setReply.RespSetConfig?.Status ?? Status.InvalidProto;
        if (setStatus != Status.Success) throw new ProvisioningException($"设备拒绝了 WiFi 配置（{setStatus}）。");

        // esp_prov sends only the message type for ApplyConfig.
        var apply = new WiFiConfigPayload { Msg = WiFiConfigMsgType.TypeCmdApplyConfig };
        var applyReply = await ExchangeAsync(ConfigEndpoint, apply, WiFiConfigPayload.Parser, ct).ConfigureAwait(false);
        var applyStatus = applyReply.RespApplyConfig?.Status ?? Status.InvalidProto;
        if (applyStatus != Status.Success) throw new ProvisioningException($"设备未能应用 WiFi 配置（{applyStatus}）。");
    }

    public async Task<ProvStatus> GetStatusAsync(CancellationToken ct)
    {
        var request = new WiFiConfigPayload { Msg = WiFiConfigMsgType.TypeCmdGetStatus, CmdGetStatus = new CmdGetStatus() };
        var reply = await ExchangeAsync(ConfigEndpoint, request, WiFiConfigPayload.Parser, ct).ConfigureAwait(false);
        var s = reply.RespGetStatus ?? throw new ProvisioningException("设备没有返回 WiFi 状态。");
        return s.StaState switch
        {
            WifiStationState.Connected => new ProvStatus(ProvState.Connected, null, NullIfEmpty(s.Connected?.Ip4Addr)),
            WifiStationState.Connecting => new ProvStatus(ProvState.Connecting, null, null),
            WifiStationState.Disconnected => new ProvStatus(ProvState.Disconnected, null, null),
            WifiStationState.ConnectionFailed => new ProvStatus(ProvState.ConnectionFailed,
                s.StateCase == RespGetStatus.StateOneofCase.FailReason ? s.FailReason.ToString() : null, null),
            _ => throw new ProvisioningException($"未知的 WiFi 状态 {s.StaState}。"),
        };
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// <summary>The custom endpoint ignores what it receives and answers with JSON {mac, ble, host, fw}.</summary>
    public async Task<string> GetDeviceInfoJsonAsync(CancellationToken ct)
    {
        var reply = await t.SendAsync(InfoEndpoint, "{}"u8.ToArray(), ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(reply).TrimEnd('\0');
    }
}
