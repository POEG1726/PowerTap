using System.Text.Json.Serialization;

namespace PowerTap.Contracts;

/// <summary>
/// Named pipe \\.\pipe\PowerTap. Each message is one line of UTF-8 JSON and gets one line back.
/// {"cmd":"status"} | {"cmd":"bind","host":..,"mac":..,"ble":..} | {"cmd":"forget"} | {"cmd":"ble_release"}
/// </summary>
public static class PipeNames
{
    public const string Pipe = "PowerTap";
    public const string Status = "status";
    public const string Bind = "bind";
    public const string Forget = "forget";
    public const string BleRelease = "ble_release";
}

public sealed class PipeRequest
{
    [JsonPropertyName("cmd")] public string? Cmd { get; set; }
    [JsonPropertyName("host")] public string? Host { get; set; }
    [JsonPropertyName("mac")] public string? Mac { get; set; }
    /// <summary>BLE address as text, "AA:BB:CC:DD:EE:FF".</summary>
    [JsonPropertyName("ble")] public string? Ble { get; set; }
}

public sealed class PipeResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("status")] public ServiceStatus? Status { get; set; }
}

public sealed class ServiceStatus
{
    /// <summary>"lan", "ble" or null when no link is up.</summary>
    [JsonPropertyName("link")] public string? Link { get; set; }
    [JsonPropertyName("shm")] public string? Shm { get; set; }
    [JsonPropertyName("host")] public string? Host { get; set; }
    [JsonPropertyName("ip")] public string? Ip { get; set; }
    [JsonPropertyName("mac")] public string? Mac { get; set; }
    [JsonPropertyName("ble")] public string? Ble { get; set; }
    /// <summary>Unix ms until which the service stays off BLE after ble_release; null when not released.</summary>
    [JsonPropertyName("ble_released_until")] public long? BleReleasedUntil { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PipeRequest))]
[JsonSerializable(typeof(PipeResponse))]
public sealed partial class PipeJsonContext : JsonSerializerContext;
