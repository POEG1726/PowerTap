using System.Runtime.InteropServices;
using PowerTap.Contracts;

namespace PowerTap.Tests;

public sealed class ShmTests
{
    private static string NewName() => $@"Local\PowerTapTest-{Guid.NewGuid():N}";

    private static unsafe ShmData Sample(double volts, string fw = "0.1.0")
    {
        var d = new ShmData
        {
            PcTimeUnixMs = 1_700_000_000_000,
            DeviceUptimeMs = 456_000,
            DeviceSeq = 123,
            Flags = (uint)(ShmFlags.Online | ShmFlags.LinkLan | ShmFlags.RelayOn),
            VoltageV = volts,
            CurrentA = 0.52,
            CurrentFastA = 0.53,
            PowerW = 110.2,
            ApparentVa = 119.6,
            PowerFactor = 0.92,
            FrequencyHz = 50,
            EnergyWh = 1234.5,
            ChipTempC = 41.2,
            RssiDbm = -55,
            StatusRaw = 7,
        };
        ShmText.Set(new Span<byte>(d.FwVersion, 32), fw);
        ShmText.Set(new Span<byte>(d.Ip, 16), "192.168.1.50");
        d.Mac[0] = 0xAA; d.Mac[5] = 0x55;
        d.BleAddr[0] = 0xAB; d.BleAddr[5] = 0x57;
        return d;
    }

    [Fact]
    public unsafe void Layout_offsets_match_c_header()
    {
        Assert.Equal(24, sizeof(ShmHeader));
        Assert.Equal(24, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.VoltageV)));
        Assert.Equal(168, sizeof(ShmData));
        Assert.Equal(12, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.Seq)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ShmHeader>(nameof(ShmHeader.UpdateCount)));
        Assert.Equal(96, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.RssiDbm)));
        Assert.Equal(104, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.FwVersion)));
        Assert.Equal(136, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.Ip)));
        Assert.Equal(152, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.Mac)));
        Assert.Equal(158, (int)Marshal.OffsetOf<ShmData>(nameof(ShmData.BleAddr)));
    }

    [Fact]
    public unsafe void Write_then_read_roundtrip()
    {
        var name = NewName();
        using var writer = new ShmWriter(name, restrictToSystemWrite: false);
        var written = Sample(230.1);
        writer.Write(written);

        using var reader = ShmReader.TryOpen(name);
        Assert.NotNull(reader);
        Assert.True(reader.TryRead(out var read));
        Assert.Equal(230.1, read.VoltageV);
        Assert.Equal(-55, read.RssiDbm);
        Assert.Equal("0.1.0", ShmText.Get(new ReadOnlySpan<byte>(read.FwVersion, 32)));
        Assert.Equal("192.168.1.50", ShmText.Get(new ReadOnlySpan<byte>(read.Ip, 16)));
        Assert.Equal(0x57, read.BleAddr[5]);
        Assert.Equal(1UL, reader.Header.UpdateCount);
        Assert.Equal(0u, reader.Header.Seq % 2);
    }

    [Fact]
    public void Reader_retries_when_seq_odd()
    {
        var name = NewName();
        using var writer = new ShmWriter(name, restrictToSystemWrite: false);
        writer.Write(Sample(230));
        using var reader = ShmReader.TryOpen(name)!;

        var even = writer.Seq;
        writer.Seq = even + 1;
        Assert.False(reader.TryRead(out _));

        writer.Seq = even;
        Assert.True(reader.TryRead(out var d));
        Assert.Equal(230, d.VoltageV);
    }

    [Fact]
    public void Reader_detects_torn_write()
    {
        var name = NewName();
        using var writer = new ShmWriter(name, restrictToSystemWrite: false);
        writer.Write(Sample(100));
        using var reader = ShmReader.TryOpen(name)!;

        var copies = 0;
        reader.AfterCopy = () =>
        {
            // A write lands between the copy and the second seq read: the first copy must be thrown away.
            if (++copies == 1) writer.Write(Sample(200));
        };
        Assert.True(reader.TryRead(out var d));
        Assert.Equal(2, copies);
        Assert.Equal(200, d.VoltageV);
    }

    [Fact]
    public void Reader_gives_up_after_max_retries()
    {
        var name = NewName();
        using var writer = new ShmWriter(name, restrictToSystemWrite: false);
        writer.Write(Sample(100));
        using var reader = ShmReader.TryOpen(name)!;
        reader.AfterCopy = () => writer.Write(Sample(200));
        Assert.False(reader.TryRead(out _, maxRetries: 3));
    }

    [Fact]
    public void Header_magic_and_version()
    {
        var name = NewName();
        using var writer = new ShmWriter(name, restrictToSystemWrite: false);
        using var reader = ShmReader.TryOpen(name)!;
        var h = reader.Header;
        Assert.Equal(0x50415450u, h.Magic);
        Assert.Equal(ShmNames.Magic, h.Magic);
        Assert.Equal((ushort)1, h.Version);
        Assert.Equal((ushort)24, h.HeaderSize);
        Assert.Equal(4096u, h.TotalSize);
        Assert.Equal(0UL, h.UpdateCount);
        // Nothing written yet: there is no sample to return.
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void Restricted_section_grants_write_only_to_system()
    {
        // Run as a normal user: the section is created with the SDDL, and only SYSTEM may then map it for writing.
        if (System.Security.Principal.WindowsIdentity.GetCurrent().IsSystem) return;
        Assert.Throws<UnauthorizedAccessException>(() => new ShmWriter(NewName(), restrictToSystemWrite: true));
    }

    [Fact]
    public void TryOpen_returns_null_when_missing()
    {
        Assert.Null(ShmReader.TryOpen(NewName()));
    }
}
