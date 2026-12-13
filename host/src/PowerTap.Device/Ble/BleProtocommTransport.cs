using PowerTap.Device.Protocomm;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace PowerTap.Device.Ble;

/// <summary>
/// protocomm over BLE, as tools/esp_prov/transport/ble_cli.py: the provisioning service is the advertised one
/// (else the esp_prov default UUID); endpoints are found by the 0x2901 user description of each characteristic;
/// every exchange is a write with response followed by a read of the same characteristic.
/// </summary>
public sealed partial class BleProtocommTransport : IProtocommTransport, IAsyncDisposable
{
    private readonly BluetoothLEDevice device;
    private readonly GattSession session;
    private readonly IReadOnlyList<GattDeviceService> services;
    private readonly Dictionary<string, GattCharacteristic> endpoints;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool disposed;

    private BleProtocommTransport(BluetoothLEDevice device, GattSession session, IReadOnlyList<GattDeviceService> services,
        Dictionary<string, GattCharacteristic> endpoints)
    {
        this.device = device;
        this.session = session;
        this.services = services;
        this.endpoints = endpoints;
    }

    public IReadOnlyCollection<string> Endpoints => endpoints.Keys;

    public static async Task<BleProtocommTransport> ConnectAsync(ulong addr, CancellationToken ct)
    {
        var (device, session) = await Gatt.OpenAsync(addr, ct).ConfigureAwait(false);
        IReadOnlyList<GattDeviceService> services = [];
        try
        {
            services = await Gatt.ServicesAsync(device, ct).ConfigureAwait(false);
            var preferred = new List<Guid>();
            if (BleScanner.AdvertisedServices.TryGetValue(addr, out var advertised)) preferred.AddRange(advertised);
            preferred.Add(PowerTapUuids.ProvisioningFallback);
            // Advertised UUID first, then the default, then any other service that carries the endpoints.
            var ordered = services
                .OrderBy(s => preferred.IndexOf(s.Uuid) is var i && i >= 0 ? i : int.MaxValue)
                .ToList();
            foreach (var service in ordered)
            {
                var map = await EndpointsAsync(service, ct).ConfigureAwait(false);
                if (map.ContainsKey(ProvisioningClient.SessionEndpoint))
                    return new BleProtocommTransport(device, session, services, map);
            }
            throw new IOException("设备上没有找到配网服务（prov-session）。它可能不在配网模式。");
        }
        catch
        {
            Gatt.DisposeAll(services, session, device);
            throw;
        }
    }

    private static async Task<Dictionary<string, GattCharacteristic>> EndpointsAsync(GattDeviceService service, CancellationToken ct)
    {
        var map = new Dictionary<string, GattCharacteristic>(StringComparer.Ordinal);
        IReadOnlyList<GattCharacteristic> characteristics;
        try { characteristics = await Gatt.CharacteristicsAsync(service, ct).ConfigureAwait(false); }
        catch (IOException) { return map; }   // a service we may not open (e.g. HID) is simply not ours
        foreach (var ch in characteristics)
            if (await Gatt.UserDescriptionAsync(ch, ct).ConfigureAwait(false) is { Length: > 0 } name)
                map[name] = ch;
        return map;
    }

    public async Task<byte[]> SendAsync(string endpoint, byte[] data, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!endpoints.TryGetValue(endpoint, out var ch))
            throw new ProvisioningException($"设备不支持端点 {endpoint}。");
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Gatt.WriteAsync(ch, data, ct).ConfigureAwait(false);
            return await Gatt.ReadAsync(ch, ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public ValueTask DisposeAsync()
    {
        if (disposed) return ValueTask.CompletedTask;
        disposed = true;
        Gatt.DisposeAll(services, session, device);
        gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
