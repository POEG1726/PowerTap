using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

[assembly: SupportedOSPlatform("windows")]

namespace PowerTap.Contracts;

/// <summary>Names and sizes of the shared memory block. The C mirror is host/include/powertap_shm.h.</summary>
public static class ShmNames
{
    /// <summary>Created by the Windows service. Readable by every session, user and low-integrity process.</summary>
    public const string Map = @"Global\PowerTap";
    /// <summary>Used by the service when it runs in a console for development.</summary>
    public const string LocalMap = @"Local\PowerTap";
    public const int Size = 4096;
    public const uint Magic = 0x50415450;   // 'PTAP' in a little-endian dump reads "PTAP"
    public const ushort Version = 1;
}

/// <summary>24 bytes at offset 0. <see cref="Seq"/> is odd while the writer is in the middle of an update.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct ShmHeader
{
    public uint Magic;
    public ushort Version;
    public ushort HeaderSize;
    public uint TotalSize;
    public uint Seq;
    public ulong UpdateCount;
}

/// <summary>168 bytes at offset <see cref="ShmHeader.HeaderSize"/>. All values are little-endian and naturally aligned.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct ShmData
{
    public long PcTimeUnixMs;
    public ulong DeviceUptimeMs;
    public uint DeviceSeq;
    public uint Flags;
    public double VoltageV;
    public double CurrentA;
    public double CurrentFastA;
    public double PowerW;
    public double ApparentVa;
    public double PowerFactor;
    public double FrequencyHz;
    public double EnergyWh;
    public double ChipTempC;
    public int RssiDbm;
    public uint StatusRaw;
    public fixed byte FwVersion[32];
    public fixed byte Ip[16];
    public fixed byte Mac[6];
    public fixed byte BleAddr[6];
}

[Flags]
public enum ShmFlags : uint
{
    None = 0,
    Online = 1,
    LinkLan = 2,
    LinkBle = 4,
    RelayOn = 8,
    Overcurrent = 16,
    NoLoad = 32,
    Reverse = 64,
    Stale = 128,
}

/// <summary>NUL-terminated UTF-8 strings in fixed-size fields.</summary>
public static class ShmText
{
    public static void Set(Span<byte> field, string? value)
    {
        field.Clear();
        if (string.IsNullOrEmpty(value)) return;
        // Keep one byte for the terminator and never cut a UTF-8 sequence in half.
        var max = field.Length - 1;
        var bytes = Encoding.UTF8.GetBytes(value);
        var n = Math.Min(bytes.Length, max);
        while (n > 0 && n < bytes.Length && (bytes[n] & 0xC0) == 0x80) n--;
        bytes.AsSpan(0, n).CopyTo(field);
    }

    public static string Get(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }
}
