using PowerTap.Contracts;

namespace PowerTap.Service;

public interface ISampleSource : IAsyncDisposable
{
    event Action<DeviceSample>? Sample;
    event Action? Lost;
    LinkKind Kind { get; }
}

public interface ISourceFactory
{
    /// <summary>Null when the LAN link cannot be opened right now.</summary>
    Task<ISampleSource?> TryLanAsync(CancellationToken ct);
    /// <summary>Null when the BLE link cannot be opened right now.</summary>
    Task<ISampleSource?> TryBleAsync(CancellationToken ct);
}

/// <summary>
/// Picks the data link. LAN first; while it fails, retry every 2 s, and after 10 s of failure also try BLE (at most
/// every 10 s). While on BLE, probe the LAN every 30 s and switch back when it answers. ble_release keeps the
/// manager off BLE for 5 minutes so the App can use the device's single BLE connection.
/// </summary>
public sealed class LinkManager(ISourceFactory f, TimeProvider time)
{
    public static readonly TimeSpan LanRetry = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan BleAfter = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LanProbeOnBle = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BleRelease = TimeSpan.FromMinutes(5);

    private readonly object gate = new();
    private ISampleSource? current;
    private TaskCompletionSource wake = NewWake();
    private DateTimeOffset bleBlockedUntil = DateTimeOffset.MinValue;

    public event Action<DeviceSample>? Sample;
    /// <summary>Raised with the new link kind, or null when the link is down.</summary>
    public event Action<LinkKind?>? LinkChanged;
    public Action<string>? Log { get; set; }

    public LinkKind? Current
    {
        get { lock (gate) return current?.Kind; }
    }

    public DateTimeOffset? BleReleasedUntil
    {
        get
        {
            lock (gate) return bleBlockedUntil > time.GetUtcNow() ? bleBlockedUntil : null;
        }
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task RunAsync(CancellationToken ct)
    {
        DateTimeOffset? lanDownSince = null;
        var lastBleTry = DateTimeOffset.MinValue;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Task woken;
                ISampleSource? src;
                lock (gate)
                {
                    if (wake.Task.IsCompleted) wake = NewWake();
                    woken = wake.Task;
                    src = current;
                }

                if (src is null)
                {
                    if (await TryAsync(f.TryLanAsync, "LAN", ct).ConfigureAwait(false) is { } lan)
                    {
                        Attach(lan);
                        lanDownSince = null;
                        continue;
                    }
                    var now = time.GetUtcNow();
                    lanDownSince ??= now;
                    bool bleAllowed;
                    lock (gate) bleAllowed = now >= bleBlockedUntil;
                    if (bleAllowed && now - lanDownSince >= BleAfter && now - lastBleTry >= BleAfter)
                    {
                        lastBleTry = now;
                        if (await TryAsync(f.TryBleAsync, "BLE", ct).ConfigureAwait(false) is { } ble)
                        {
                            Attach(ble);
                            continue;
                        }
                    }
                    await WaitAsync(LanRetry, woken, ct).ConfigureAwait(false);
                }
                else if (src.Kind == LinkKind.Lan)
                {
                    // Nothing to do until the link is lost, or a command asks for a reconnect.
                    await woken.WaitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    if (await WaitAsync(LanProbeOnBle, woken, ct).ConfigureAwait(false)) continue;
                    if (await TryAsync(f.TryLanAsync, "LAN", ct).ConfigureAwait(false) is not { } lan) continue;
                    Detach(src);   // false when BLE went away during the probe; the LAN is used either way
                    Attach(lan);
                    lanDownSince = null;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            ISampleSource? last;
            lock (gate)
            {
                last = current;
                current = null;
            }
            if (last is not null) await DisposeQuietly(last).ConfigureAwait(false);
        }
    }

    /// <summary>Drops the current link and connects again (after bind or forget).</summary>
    public void Reconnect()
    {
        ISampleSource? old;
        lock (gate) old = current;
        if (old is not null) Detach(old);
        Wake();
    }

    /// <summary>Stays off BLE for <see cref="BleRelease"/> and lets go of a BLE link that is up now.</summary>
    public void ReleaseBle()
    {
        ISampleSource? old;
        lock (gate)
        {
            bleBlockedUntil = time.GetUtcNow() + BleRelease;
            old = current is { Kind: LinkKind.Ble } ? current : null;
        }
        if (old is not null) Detach(old);
        Wake();
    }

    private void Wake()
    {
        lock (gate) wake.TrySetResult();
    }

    /// <summary>Waits for <paramref name="span"/> on the clock. True when woken early.</summary>
    private async Task<bool> WaitAsync(TimeSpan span, Task woken, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delay = Task.Delay(span, time, cancel.Token);
        var first = await Task.WhenAny(delay, woken).ConfigureAwait(false);
        await cancel.CancelAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return first == woken;
    }

    private async Task<ISampleSource?> TryAsync(Func<CancellationToken, Task<ISampleSource?>> open, string what, CancellationToken ct)
    {
        try { return await open(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log?.Invoke($"{what} 连接失败：{ex.Message}");
            return null;
        }
    }

    private void Attach(ISampleSource src)
    {
        src.Sample += s =>
        {
            bool live;
            lock (gate) live = ReferenceEquals(current, src);
            if (live) Sample?.Invoke(s);
        };
        src.Lost += () =>
        {
            if (Detach(src)) Wake();
        };
        lock (gate) current = src;
        Log?.Invoke($"链路：{src.Kind}");
        LinkChanged?.Invoke(src.Kind);
    }

    /// <summary>Makes <paramref name="src"/> no longer current and disposes it. False when it was not current.</summary>
    private bool Detach(ISampleSource src)
    {
        lock (gate)
        {
            if (!ReferenceEquals(current, src)) return false;
            current = null;
        }
        Log?.Invoke($"链路断开：{src.Kind}");
        LinkChanged?.Invoke(null);
        _ = DisposeQuietly(src);
        return true;
    }

    private async Task DisposeQuietly(ISampleSource src)
    {
        try { await src.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log?.Invoke($"关闭 {src.Kind} 链路出错：{ex.Message}"); }
    }
}
