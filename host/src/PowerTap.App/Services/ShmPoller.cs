using Microsoft.UI.Dispatching;
using PowerTap.Contracts;

namespace PowerTap.App.Services;

public enum ShmState
{
    /// <summary>Neither Global\PowerTap nor Local\PowerTap exists: the service is not running.</summary>
    NoService,
    /// <summary>The block exists but holds no sample yet.</summary>
    NoData,
    Ok,
}

/// <summary>
/// Reads the shared memory every 250 ms on the UI thread, through the same public interface every other reader uses.
/// Tries Global\PowerTap (the Windows service) first, then Local\PowerTap (the service in a console).
/// </summary>
public sealed class ShmPoller : IDisposable
{
    private static readonly TimeSpan ReopenEvery = TimeSpan.FromSeconds(2);
    private readonly DispatcherQueueTimer timer;
    private ShmReader? reader;
    private DateTime lastOpenTry = DateTime.MinValue;

    public ShmPoller(DispatcherQueue queue)
    {
        timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += (_, _) => Poll();
    }

    public event Action<ShmState, ShmData>? Updated;
    public string? MapName { get; private set; }

    public void Start()
    {
        timer.Start();
        Poll();
    }

    public void Stop() => timer.Stop();

    private void Poll()
    {
        if (reader is null && DateTime.UtcNow - lastOpenTry >= ReopenEvery)
        {
            lastOpenTry = DateTime.UtcNow;
            foreach (var name in new[] { ShmNames.Map, ShmNames.LocalMap })
            {
                reader = ShmReader.TryOpen(name);
                if (reader is null) continue;
                MapName = name;
                break;
            }
        }
        if (reader is null)
        {
            Updated?.Invoke(ShmState.NoService, default);
            return;
        }
        if (reader.TryRead(out var d)) Updated?.Invoke(ShmState.Ok, d);
        else if (reader.Header.UpdateCount == 0) Updated?.Invoke(ShmState.NoData, default);
        // Otherwise the writer was busy for every retry; the next tick reads again.
    }

    public void Dispose()
    {
        timer.Stop();
        reader?.Dispose();
        reader = null;
    }
}
