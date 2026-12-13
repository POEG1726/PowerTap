using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerTap.Device;

namespace PowerTap.Service;

/// <summary>The bound device. Stored in %ProgramData%\PowerTap\device.json (the console mode uses %LocalAppData%).</summary>
public sealed record DeviceRecord(string? Host, string? Ip, string? Mac, ulong? BleAddress)
{
    public static readonly DeviceRecord Empty = new(null, null, null, null);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(DeviceRecord))]
internal sealed partial class ServiceJsonContext : JsonSerializerContext;

public sealed class DeviceStore(string directory)
{
    public const string DefaultHost = "powertap";

    private readonly object gate = new();
    private readonly string path = Path.Combine(directory, "device.json");

    public DeviceRecord Load()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(path)) return DeviceRecord.Empty;
                return JsonSerializer.Deserialize(File.ReadAllBytes(path), ServiceJsonContext.Default.DeviceRecord) ?? DeviceRecord.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return DeviceRecord.Empty;
            }
        }
    }

    public void Save(DeviceRecord record)
    {
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(record, ServiceJsonContext.Default.DeviceRecord));
            File.Move(temp, path, overwrite: true);
        }
    }

    public void Forget()
    {
        lock (gate)
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>Fills in what the device reported about itself (/api/info or the BLE Info characteristic).</summary>
    public DeviceRecord Merge(DeviceInfo info)
    {
        lock (gate)
        {
            var old = Load();
            var merged = old with
            {
                Host = old.Host ?? NullIfEmpty(info.Host),
                Ip = NullIfEmpty(info.Ip) ?? old.Ip,
                Mac = NullIfEmpty(info.Mac) ?? old.Mac,
                BleAddress = DeviceInfo.ParseAddress(info.Ble) ?? old.BleAddress,
            };
            if (merged != old) Save(merged);
            return merged;
        }
    }

    /// <summary>LAN targets in order: the host name (with ".local" added to a bare name), then the last known IP.</summary>
    public static IReadOnlyList<string> LanTargets(DeviceRecord record)
    {
        var host = NullIfEmpty(record.Host?.Trim()) ?? DefaultHost;
        if (!host.Contains('.', StringComparison.Ordinal) && !IPAddress.TryParse(host, out _)) host += ".local";
        var list = new List<string> { host };
        if (NullIfEmpty(record.Ip) is { } ip && !string.Equals(ip, host, StringComparison.OrdinalIgnoreCase)) list.Add(ip);
        return list;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
