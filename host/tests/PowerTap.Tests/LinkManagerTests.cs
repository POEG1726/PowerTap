using Microsoft.Extensions.Time.Testing;
using PowerTap.Contracts;
using PowerTap.Service;

namespace PowerTap.Tests;

internal sealed class FakeSource(LinkKind kind) : ISampleSource
{
    public LinkKind Kind { get; } = kind;
    public bool Disposed { get; private set; }
    public event Action<DeviceSample>? Sample;
    public event Action? Lost;
    public void Emit(DeviceSample s) => Sample?.Invoke(s);
    public void Lose() => Lost?.Invoke();
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

internal sealed class FakeFactory : ISourceFactory
{
    public bool LanUp { get; set; }
    public bool BleUp { get; set; }
    public int LanTries { get; private set; }
    public int BleTries { get; private set; }
    public List<FakeSource> Created { get; } = [];

    public Task<ISampleSource?> TryLanAsync(CancellationToken ct)
    {
        LanTries++;
        return Task.FromResult(LanUp ? Make(LinkKind.Lan) : null);
    }

    public Task<ISampleSource?> TryBleAsync(CancellationToken ct)
    {
        BleTries++;
        return Task.FromResult(BleUp ? Make(LinkKind.Ble) : null);
    }

    private ISampleSource Make(LinkKind kind)
    {
        var s = new FakeSource(kind);
        Created.Add(s);
        return s;
    }
}

public sealed class LinkManagerTests : IAsyncLifetime
{
    private readonly FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private readonly FakeFactory factory = new();
    private readonly CancellationTokenSource stop = new();
    private LinkManager manager = null!;
    private Task run = Task.CompletedTask;

    public Task InitializeAsync()
    {
        manager = new LinkManager(factory, time);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await stop.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Dispose();
    }

    private void Start() => run = Task.Run(() => manager.RunAsync(stop.Token));

    /// <summary>Lets the manager's continuations run on the thread pool before the fake clock moves on.</summary>
    private static async Task Settle() => await Task.Delay(10);

    private async Task Advance(TimeSpan total, double stepSeconds = 0.5)
    {
        var step = TimeSpan.FromSeconds(stepSeconds);
        for (var t = TimeSpan.Zero; t < total; t += step)
        {
            await Settle();
            time.Advance(step);
        }
        await Settle();
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task Uses_lan_when_available()
    {
        factory.LanUp = true;
        factory.BleUp = true;
        Start();
        await Until(() => manager.Current == LinkKind.Lan);

        var got = new List<DeviceSample>();
        manager.Sample += got.Add;
        factory.Created[0].Emit(TestSamples.Make(LinkKind.Lan));
        Assert.Single(got);

        await Advance(TimeSpan.FromSeconds(40));
        Assert.Equal(LinkKind.Lan, manager.Current);
        Assert.Equal(0, factory.BleTries);
        Assert.Equal(1, factory.LanTries);
    }

    [Fact]
    public async Task Falls_back_to_ble_after_10s_of_lan_failure()
    {
        factory.BleUp = true;
        Start();
        await Advance(TimeSpan.FromSeconds(9));
        Assert.Null(manager.Current);
        Assert.Equal(0, factory.BleTries);
        Assert.True(factory.LanTries >= 4, $"LAN tried {factory.LanTries} times in 9 s");

        await Advance(TimeSpan.FromSeconds(2));
        await Until(() => manager.Current == LinkKind.Ble);
        Assert.Equal(1, factory.BleTries);
    }

    [Fact]
    public async Task Returns_to_lan_when_it_recovers()
    {
        factory.BleUp = true;
        Start();
        await Advance(TimeSpan.FromSeconds(11));
        await Until(() => manager.Current == LinkKind.Ble);
        var ble = factory.Created.Single();

        factory.LanUp = true;
        await Advance(TimeSpan.FromSeconds(31));
        await Until(() => manager.Current == LinkKind.Lan);
        Assert.True(ble.Disposed);

        // Samples from the old BLE source no longer reach subscribers.
        var got = new List<DeviceSample>();
        manager.Sample += got.Add;
        ble.Emit(TestSamples.Make(LinkKind.Ble));
        Assert.Empty(got);
    }

    [Fact]
    public async Task Lost_lan_is_retried_then_falls_back()
    {
        factory.LanUp = true;
        factory.BleUp = true;
        Start();
        await Until(() => manager.Current == LinkKind.Lan);
        var lan = factory.Created.Single();

        factory.LanUp = false;
        lan.Lose();
        await Until(() => manager.Current is null);
        await Until(() => lan.Disposed);

        await Advance(TimeSpan.FromSeconds(13));
        await Until(() => manager.Current == LinkKind.Ble);
    }

    [Fact]
    public async Task Ble_release_blocks_ble_for_5_minutes()
    {
        factory.BleUp = true;
        Start();
        await Advance(TimeSpan.FromSeconds(11));
        await Until(() => manager.Current == LinkKind.Ble);
        var ble = factory.Created.Single();

        manager.ReleaseBle();
        await Until(() => manager.Current is null);
        Assert.True(ble.Disposed);
        var tries = factory.BleTries;

        await Advance(TimeSpan.FromMinutes(4.5), stepSeconds: 2);
        Assert.Equal(tries, factory.BleTries);
        Assert.Null(manager.Current);

        await Advance(TimeSpan.FromSeconds(45));
        await Until(() => manager.Current == LinkKind.Ble);
    }
}

internal static class TestSamples
{
    public static DeviceSample Make(LinkKind link, double volts = 230.1, bool valid = true) =>
        new(Seq: 1, UptimeMs: 456_000, V: volts, I: 0.52, IFast: 0.53, P: 110.2, S: 119.6, Pf: 0.92, Hz: 50, TempC: 41.2,
            Wh: 1234.5, RelayOn: true, Overcurrent: false, Creep: false, Reverse: false, Status: 0, Link: link, Rssi: -55,
            Valid: valid);
}
