using System.Globalization;
using System.Text.Json;

namespace PowerTap.Device;

/// <summary>Device identity from /api/info, the BLE Info characteristic or the powertap-info endpoint. Missing text is "".</summary>
public sealed record DeviceInfo(string Fw, string Mac, string Ble, string Host, string Ip, long UptimeMs, string ResetReason, string OtaState)
{
    public static DeviceInfo Parse(ReadOnlySpan<byte> utf8)
    {
        DeviceInfoDto? d;
        try { d = JsonSerializer.Deserialize(utf8, DeviceJsonContext.Default.DeviceInfoDto); }
        catch (JsonException ex) { throw new FormatException("Invalid device info JSON.", ex); }
        if (d is null) throw new FormatException("Empty device info JSON.");
        return new DeviceInfo(d.Fw ?? "", d.Mac ?? "", d.Ble ?? "", d.Host ?? "", d.Ip ?? "", d.UptimeMs,
            d.ResetReason ?? "", d.OtaState ?? "");
    }

    /// <summary>Parses "AA:BB:CC:DD:EE:FF", "AA-BB-..." or 12 hex digits into the 48-bit value WinRT uses.</summary>
    public static ulong? ParseAddress(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = text.Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
        return hex.Length == 12 && ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? value : null;
    }

    public static string FormatAddress(ulong address)
    {
        Span<byte> b = stackalloc byte[6];
        for (var i = 0; i < 6; i++) b[i] = (byte)(address >> (8 * (5 - i)));
        return string.Join(':', b.ToArray().Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));
    }

    /// <summary>Six bytes, most significant first (the order the address is written in). Zeros when unparsable.</summary>
    public static byte[] AddressBytes(string? text)
    {
        var b = new byte[6];
        if (ParseAddress(text) is { } value)
            for (var i = 0; i < 6; i++) b[i] = (byte)(value >> (8 * (5 - i)));
        return b;
    }
}
