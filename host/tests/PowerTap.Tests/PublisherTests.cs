using Microsoft.Extensions.Time.Testing;
using PowerTap.Contracts;
using PowerTap.Device;
using PowerTap.Service;

namespace PowerTap.Tests;

public sealed class PublisherTests : IDisposable
{
    private readonly string name = $@"Local\PowerTapTest-{Guid.NewGuid():N}";
    private readonly FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
    private readonly ShmWriter writer;
    private readonly ShmReader reader;
    private readonly ShmPublisher publisher;

    private static readonly DeviceInfo Info = new("0.1.0", "AA:BB:CC:DD:EE:FF", "AA:BB:CC:DD:EE:01", "powertap", "192.168.1.50",
        1000, "poweron", "valid");

    public PublisherTests()
    {
        writer = new ShmWriter(name, restrictToSystemWrite: false);
        reader = ShmReader.TryOpen(name)!;
        publisher = new ShmPublisher(writer, time);
    }

    public void Dispose()
    {
        reader.Dispose();
        writer.Dispose();
    }

    private ShmData Read()
    {
        Assert.True(reader.TryRead(out var d));
        return d;
    }

    [Fact]
    public unsafe void Publisher_sets_link_flags()
    {
        publisher.OnSample(TestSamples.Make(LinkKind.Lan) with { Overcurrent = true, Creep = true, Reverse = true }, Info);
        var d = Read();
        var f = (ShmFlags)d.Flags;
        Assert.Equal(ShmFlags.Online | ShmFlags.LinkLan | ShmFlags.RelayOn | ShmFlags.Overcurrent | ShmFlags.NoLoad | ShmFlags.Reverse, f);
        Assert.Equal(230.1, d.VoltageV);
        Assert.Equal(1234.5, d.EnergyWh);
        Assert.Equal(456_000UL, d.DeviceUptimeMs);
        Assert.Equal(-55, d.RssiDbm);
        Assert.Equal(1_800_000_000_000, d.PcTimeUnixMs);
        Assert.Equal("0.1.0", ShmText.Get(new ReadOnlySpan<byte>(d.FwVersion, 32)));
        Assert.Equal("192.168.1.50", ShmText.Get(new ReadOnlySpan<byte>(d.Ip, 16)));
        Assert.Equal(0xFF, d.Mac[5]);
        Assert.Equal(0x01, d.BleAddr[5]);

        publisher.OnSample(TestSamples.Make(LinkKind.Ble) with { RelayOn = false }, info: null);
        f = (ShmFlags)Read().Flags;
        Assert.Equal(ShmFlags.Online | ShmFlags.LinkBle, f);
        // Device info is kept from before when a sample comes without it.
        d = Read();
        Assert.Equal("0.1.0", ShmText.Get(new ReadOnlySpan<byte>(d.FwVersion, 32)));
    }

    [Fact]
    public void Stale_flag_set_after_3s_without_samples()
    {
        publisher.OnSample(TestSamples.Make(LinkKind.Lan), Info);
        time.Advance(TimeSpan.FromSeconds(2));
        publisher.Tick();
        Assert.Equal(ShmFlags.Online | ShmFlags.LinkLan | ShmFlags.RelayOn, (ShmFlags)Read().Flags);

        time.Advance(TimeSpan.FromSeconds(1.5));
        publisher.Tick();
        var d = Read();
        var f = (ShmFlags)d.Flags;
        Assert.True(f.HasFlag(ShmFlags.Stale));
        Assert.False(f.HasFlag(ShmFlags.Online));
        Assert.False(f.HasFlag(ShmFlags.LinkLan));
        // The last readings stay; nothing is zeroed.
        Assert.Equal(230.1, d.VoltageV);
        Assert.Equal(110.2, d.PowerW);
        Assert.Equal(1234.5, d.EnergyWh);
        Assert.True(f.HasFlag(ShmFlags.RelayOn));

        // A new sample clears Stale again.
        publisher.OnSample(TestSamples.Make(LinkKind.Ble, volts: 229), info: null);
        f = (ShmFlags)Read().Flags;
        Assert.False(f.HasFlag(ShmFlags.Stale));
        Assert.True(f.HasFlag(ShmFlags.Online | ShmFlags.LinkBle));
    }

    [Fact]
    public void Tick_before_any_sample_writes_nothing()
    {
        time.Advance(TimeSpan.FromSeconds(10));
        publisher.Tick();
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void Invalid_sample_keeps_last_readings()
    {
        publisher.OnSample(TestSamples.Make(LinkKind.Lan), Info);
        publisher.OnSample(TestSamples.Make(LinkKind.Lan, volts: 0, valid: false) with { Seq = 2, RelayOn = false }, null);
        var d = Read();
        Assert.Equal(230.1, d.VoltageV);
        Assert.Equal(2u, d.DeviceSeq);
        Assert.False(((ShmFlags)d.Flags).HasFlag(ShmFlags.RelayOn));
        Assert.True(((ShmFlags)d.Flags).HasFlag(ShmFlags.Online));
    }
}
