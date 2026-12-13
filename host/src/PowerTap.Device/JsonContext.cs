using System.Text.Json.Serialization;

namespace PowerTap.Device;

/// <summary>WebSocket and /api/state JSON (design spec section 7.3).</summary>
internal sealed class SampleDto
{
    [JsonPropertyName("seq")] public uint Seq { get; set; }
    [JsonPropertyName("uptime_ms")] public ulong UptimeMs { get; set; }
    /// <summary>Sent by the firmware next to the spec fields; absent means valid.</summary>
    [JsonPropertyName("valid")] public bool Valid { get; set; } = true;
    [JsonPropertyName("v")] public double V { get; set; }
    [JsonPropertyName("i")] public double I { get; set; }
    [JsonPropertyName("i_fast")] public double IFast { get; set; }
    [JsonPropertyName("p")] public double P { get; set; }
    [JsonPropertyName("s")] public double S { get; set; }
    [JsonPropertyName("pf")] public double Pf { get; set; }
    [JsonPropertyName("hz")] public double Hz { get; set; }
    [JsonPropertyName("wh")] public double Wh { get; set; }
    [JsonPropertyName("temp")] public double Temp { get; set; }
    [JsonPropertyName("rssi")] public int Rssi { get; set; }
    [JsonPropertyName("relay")] public bool Relay { get; set; }
    [JsonPropertyName("oc")] public bool Oc { get; set; }
    [JsonPropertyName("creep")] public bool Creep { get; set; }
    [JsonPropertyName("rev")] public bool Rev { get; set; }
    [JsonPropertyName("status")] public ushort Status { get; set; }
}

/// <summary>/api/info, the BLE Info characteristic and the powertap-info provisioning endpoint.</summary>
internal sealed class DeviceInfoDto
{
    [JsonPropertyName("fw")] public string? Fw { get; set; }
    [JsonPropertyName("mac")] public string? Mac { get; set; }
    [JsonPropertyName("ble")] public string? Ble { get; set; }
    [JsonPropertyName("host")] public string? Host { get; set; }
    [JsonPropertyName("ip")] public string? Ip { get; set; }
    [JsonPropertyName("uptime_ms")] public long UptimeMs { get; set; }
    [JsonPropertyName("reset_reason")] public string? ResetReason { get; set; }
    [JsonPropertyName("ota_state")] public string? OtaState { get; set; }
}

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(SampleDto))]
[JsonSerializable(typeof(DeviceInfoDto))]
internal sealed partial class DeviceJsonContext : JsonSerializerContext;
