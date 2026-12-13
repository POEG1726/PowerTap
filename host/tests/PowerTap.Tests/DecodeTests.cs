using System.Buffers.Binary;
using System.Text;
using PowerTap.Contracts;
using PowerTap.Device;

namespace PowerTap.Tests;

public sealed class DecodeTests
{
    // Design spec section 7.3, verbatim.
    private const string SpecExample =
        """
        {"seq":123,"uptime_ms":456000,"v":230.1,"i":0.52,"i_fast":0.53,"p":110.2,"s":119.6,
         "pf":0.92,"hz":50.0,"wh":1234.5,"temp":41.2,"rssi":-55,"relay":true,
         "oc":false,"creep":false,"rev":false,"status":0}
        """;

    [Fact]
    public void Json_parses_spec_example()
    {
        var s = SampleJson.Parse(Encoding.UTF8.GetBytes(SpecExample));
        Assert.Equal(123u, s.Seq);
        Assert.Equal(456000UL, s.UptimeMs);
        Assert.Equal(230.1, s.V);
        Assert.Equal(0.52, s.I);
        Assert.Equal(0.53, s.IFast);
        Assert.Equal(110.2, s.P);
        Assert.Equal(119.6, s.S);
        Assert.Equal(0.92, s.Pf);
        Assert.Equal(50.0, s.Hz);
        Assert.Equal(1234.5, s.Wh);
        Assert.Equal(41.2, s.TempC);
        Assert.Equal(-55, s.Rssi);
        Assert.True(s.RelayOn);
        Assert.False(s.Overcurrent);
        Assert.False(s.Creep);
        Assert.False(s.Reverse);
        Assert.Equal((ushort)0, s.Status);
        Assert.Equal(LinkKind.Lan, s.Link);
    }

    [Fact]
    public void Json_rejects_garbage()
    {
        Assert.Throws<FormatException>(() => SampleJson.Parse("not json"u8));
        Assert.Throws<FormatException>(() => SampleJson.Parse("null"u8));
    }

    private static byte[] BleBuffer()
    {
        // Offsets from plan Task F6: ver 0, flags 1, rsv 2, seq 4, uptime_s 8, V 12, I 16, I_fast 20, P 24, S 28,
        // PF 32, Hz 36, Wh 40, temp 48, rssi 52, status_lo 53, rsv 54.
        var b = new byte[56];
        b[0] = 1;
        b[1] = 0x01 | 0x02 | 0x10;   // valid, relay, reverse (PT_SF_* in firmware/main/sample_codec.h)
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 0x01020304);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 456);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(12), 230.5f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(16), 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(20), 0.75f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(24), 103.5f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(28), 115.25f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(32), 0.875f);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(36), 50f);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(40), 1234.5);
        BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(48), 41.25f);
        b[52] = unchecked((byte)(sbyte)-61);
        b[53] = 0x21;
        return b;
    }

    [Fact]
    public void Ble_decodes_layout()
    {
        var s = BleSampleDecoder.Decode(BleBuffer());
        Assert.Equal(0x01020304u, s.Seq);
        Assert.Equal(456_000UL, s.UptimeMs);
        Assert.Equal(230.5, s.V);
        Assert.Equal(0.5, s.I);
        Assert.Equal(0.75, s.IFast);
        Assert.Equal(103.5, s.P);
        Assert.Equal(115.25, s.S);
        Assert.Equal(0.875, s.Pf);
        Assert.Equal(50, s.Hz);
        Assert.Equal(1234.5, s.Wh);
        Assert.Equal(41.25, s.TempC);
        Assert.Equal(-61, s.Rssi);
        Assert.Equal((ushort)0x21, s.Status);
        Assert.True(s.RelayOn);
        Assert.False(s.Overcurrent);
        Assert.False(s.Creep);
        Assert.True(s.Reverse);
        Assert.True(s.Valid);
        Assert.Equal(LinkKind.Ble, s.Link);

        var invalid = BleBuffer();
        invalid[1] = 0x04 | 0x08;   // overcurrent, creep, not valid
        var t = BleSampleDecoder.Decode(invalid);
        Assert.False(t.Valid);
        Assert.False(t.RelayOn);
        Assert.True(t.Overcurrent);
        Assert.True(t.Creep);
    }

    [Fact]
    public void Json_reads_firmware_valid_field()
    {
        Assert.True(SampleJson.Parse(Encoding.UTF8.GetBytes(SpecExample)).Valid);
        Assert.False(SampleJson.Parse("""{"seq":1,"valid":false,"v":0}"""u8).Valid);
    }

    [Fact]
    public void Ble_rejects_wrong_length_or_version()
    {
        var good = BleBuffer();
        Assert.Throws<FormatException>(() => BleSampleDecoder.Decode(good.AsSpan(0, 55)));
        Assert.Throws<FormatException>(() => BleSampleDecoder.Decode(new byte[57]));
        var badVersion = BleBuffer();
        badVersion[0] = 2;
        Assert.Throws<FormatException>(() => BleSampleDecoder.Decode(badVersion));
    }

    [Fact]
    public void DeviceInfo_parses_and_tolerates_missing_fields()
    {
        var info = DeviceInfo.Parse(
            """{"fw":"0.1.0","mac":"AA:BB:CC:DD:EE:FF","ble":"AA:BB:CC:DD:EE:01","host":"powertap","ip":"192.168.1.50","uptime_ms":1000,"reset_reason":"poweron","ota_state":"valid"}"""u8);
        Assert.Equal("0.1.0", info.Fw);
        Assert.Equal("AA:BB:CC:DD:EE:01", info.Ble);
        Assert.Equal(1000, info.UptimeMs);
        Assert.Equal("valid", info.OtaState);

        // The provisioning endpoint powertap-info returns only mac, ble, host and fw.
        var partial = DeviceInfo.Parse("""{"mac":"AA:BB:CC:DD:EE:FF","ble":"AA:BB:CC:DD:EE:01","host":"powertap","fw":"0.1.0"}"""u8);
        Assert.Equal("powertap", partial.Host);
        Assert.Equal("", partial.Ip);
        Assert.Equal(0, partial.UptimeMs);
    }

    [Fact]
    public void Address_text_roundtrips()
    {
        Assert.Equal(0xAABBCCDDEE01UL, DeviceInfo.ParseAddress("AA:BB:CC:DD:EE:01"));
        Assert.Equal(0xAABBCCDDEE01UL, DeviceInfo.ParseAddress("aabbccddee01"));
        Assert.Null(DeviceInfo.ParseAddress("nope"));
        Assert.Equal("AA:BB:CC:DD:EE:01", DeviceInfo.FormatAddress(0xAABBCCDDEE01UL));
        Assert.Equal([0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0x01], DeviceInfo.AddressBytes("AA:BB:CC:DD:EE:01"));
    }
}
