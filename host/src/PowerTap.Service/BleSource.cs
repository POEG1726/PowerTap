using PowerTap.Contracts;
using PowerTap.Device.Ble;

namespace PowerTap.Service;

/// <summary>BLE fallback link: Sample notifications from the normal-mode GATT service.</summary>
internal sealed class BleSource : ISampleSource
{
    private readonly object gate = new();
    private Action? lost;
    private bool ended;

    public BleSource(BleDataClient client)
    {
        Client = client;
        client.Sample += s => Sample?.Invoke(s);
        client.Disconnected += OnDisconnected;
    }

    public BleDataClient Client { get; }
    public LinkKind Kind => LinkKind.Ble;
    public event Action<DeviceSample>? Sample;

    /// <summary>A handler added after the link already ended is called at once, so the loss is never missed.</summary>
    public event Action? Lost
    {
        add
        {
            bool call;
            lock (gate)
            {
                lost += value;
                call = ended;
            }
            if (call) value?.Invoke();
        }
        remove { lock (gate) lost -= value; }
    }

    private void OnDisconnected()
    {
        Action? handlers;
        lock (gate)
        {
            if (ended) return;
            ended = true;
            handlers = lost;
        }
        handlers?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) ended = true;
        return Client.DisposeAsync();
    }
}
