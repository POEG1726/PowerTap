using System.Text.Json;
using PowerTap.Contracts;

namespace PowerTap.Device;

/// <summary>Parses one WebSocket message or the /api/state body.</summary>
public static class SampleJson
{
    public static DeviceSample Parse(ReadOnlySpan<byte> utf8)
    {
        SampleDto? d;
        try { d = JsonSerializer.Deserialize(utf8, DeviceJsonContext.Default.SampleDto); }
        catch (JsonException ex) { throw new FormatException("Invalid sample JSON.", ex); }
        if (d is null) throw new FormatException("Empty sample JSON.");
        return new DeviceSample(d.Seq, d.UptimeMs, d.V, d.I, d.IFast, d.P, d.S, d.Pf, d.Hz, d.Temp, d.Wh,
            d.Relay, d.Oc, d.Creep, d.Rev, d.Status, LinkKind.Lan, d.Rssi, d.Valid);
    }
}
