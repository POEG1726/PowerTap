using System.Buffers.Binary;
using PowerTap.Contracts;

namespace PowerTap.Device;

/// <summary>
/// Decodes the 56-byte BLE Sample characteristic, version 1 (design spec section 7.2), packed little-endian:
/// u8 ver, u8 flags, u16 rsv, u32 seq, u32 uptime_s, f32 V, I, I_fast, P, S, PF, Hz, f64 Wh, f32 temp, i8 rssi,
/// u8 status_lo, u16 rsv.
/// </summary>
public static class BleSampleDecoder
{
    public const int Length = 56;
    public const byte Version = 1;

    // Bits of the flags byte, as PT_SF_* in firmware/main/sample_codec.h. They mirror the JSON booleans.
    public const byte FlagValid = 1 << 0;
    public const byte FlagRelay = 1 << 1;
    public const byte FlagOvercurrent = 1 << 2;
    public const byte FlagCreep = 1 << 3;
    public const byte FlagReverse = 1 << 4;

    public static DeviceSample Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length != Length) throw new FormatException($"BLE sample must be {Length} bytes, got {b.Length}.");
        if (b[0] != Version) throw new FormatException($"Unsupported BLE sample version {b[0]}.");
        var flags = b[1];
        return new DeviceSample(
            Seq: BinaryPrimitives.ReadUInt32LittleEndian(b[4..]),
            UptimeMs: BinaryPrimitives.ReadUInt32LittleEndian(b[8..]) * 1000UL,
            V: BinaryPrimitives.ReadSingleLittleEndian(b[12..]),
            I: BinaryPrimitives.ReadSingleLittleEndian(b[16..]),
            IFast: BinaryPrimitives.ReadSingleLittleEndian(b[20..]),
            P: BinaryPrimitives.ReadSingleLittleEndian(b[24..]),
            S: BinaryPrimitives.ReadSingleLittleEndian(b[28..]),
            Pf: BinaryPrimitives.ReadSingleLittleEndian(b[32..]),
            Hz: BinaryPrimitives.ReadSingleLittleEndian(b[36..]),
            TempC: BinaryPrimitives.ReadSingleLittleEndian(b[48..]),
            Wh: BinaryPrimitives.ReadDoubleLittleEndian(b[40..]),
            RelayOn: (flags & FlagRelay) != 0,
            Overcurrent: (flags & FlagOvercurrent) != 0,
            Creep: (flags & FlagCreep) != 0,
            Reverse: (flags & FlagReverse) != 0,
            Status: b[53],
            Link: LinkKind.Ble,
            Rssi: (sbyte)b[52],
            Valid: (flags & FlagValid) != 0);
    }
}
