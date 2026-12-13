using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using PowerTap.Contracts;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace PowerTap.Device.Ble;

/// <summary>
/// Normal-mode GATT client: Sample notifications, the Info characteristic and the Command characteristic.
/// The firmware allows a single BLE connection, so only one client (the service, or the App while the service has
/// released BLE) may be connected at a time.
/// </summary>
public sealed partial class BleDataClient : IAsyncDisposable
{
    /// <summary>A notification carries at most MaxPduSize - 3 bytes.</summary>
    public const int MinPduSize = BleSampleDecoder.Length + 3;

    private readonly BluetoothLEDevice device;
    private readonly GattSession session;
    private readonly IReadOnlyList<GattDeviceService> services;
    private readonly GattCharacteristic sample;
    private readonly GattCharacteristic command;
    private readonly GattCharacteristic info;
    private readonly Action<string>? log;
    private int disconnected;
    private bool disposed;

    private BleDataClient(BluetoothLEDevice device, GattSession session, IReadOnlyList<GattDeviceService> services,
        GattCharacteristic sample, GattCharacteristic command, GattCharacteristic info, Action<string>? log)
    {
        this.device = device;
        this.session = session;
        this.services = services;
        this.sample = sample;
        this.command = command;
        this.info = info;
        this.log = log;
    }

    public event Action<DeviceSample>? Sample;
    public event Action? Disconnected;

    public ulong Address => device.BluetoothAddress;
    public int MaxPduSize => session.MaxPduSize;

    public static async Task<BleDataClient> ConnectAsync(ulong addr, CancellationToken ct, Action<string>? log = null)
    {
        var (device, session) = await Gatt.OpenAsync(addr, ct).ConfigureAwait(false);
        IReadOnlyList<GattDeviceService> services = [];
        try
        {
            var found = await device.GetGattServicesForUuidAsync(PowerTapUuids.Service, BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
            Gatt.Check(found.Status, found.ProtocolError, "读取 PowerTap 服务");
            services = found.Services;
            var service = services.FirstOrDefault() ?? throw new IOException("设备上没有 PowerTap 服务。它可能在配网模式。");
            var characteristics = await Gatt.CharacteristicsAsync(service, ct).ConfigureAwait(false);
            GattCharacteristic Find(Guid uuid) => characteristics.FirstOrDefault(c => c.Uuid == uuid)
                ?? throw new IOException($"PowerTap 服务缺少特征 {uuid}。");
            var client = new BleDataClient(device, session, services, Find(PowerTapUuids.Sample), Find(PowerTapUuids.Command),
                Find(PowerTapUuids.Info), log);
            await client.StartAsync(ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            Gatt.DisposeAll(services, session, device);
            throw;
        }
    }

    private async Task StartAsync(CancellationToken ct)
    {
        // WinRT cannot request an MTU; the firmware prefers 256. Below 59 the 56-byte notification gets truncated.
        if (session.MaxPduSize < MinPduSize)
            log?.Invoke($"BLE MaxPduSize 只有 {session.MaxPduSize}，小于 {MinPduSize}，样本通知会被截断。");
        device.ConnectionStatusChanged += OnConnectionStatusChanged;
        sample.ValueChanged += OnSampleChanged;
        var result = await sample.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(ct).ConfigureAwait(false);
        Gatt.Check(result.Status, result.ProtocolError, "订阅样本通知");
    }

    private void OnSampleChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        DeviceSample s;
        try { s = BleSampleDecoder.Decode(args.CharacteristicValue.ToArray()); }
        catch (FormatException ex)
        {
            log?.Invoke($"BLE 样本无法解析：{ex.Message}");
            return;
        }
        Sample?.Invoke(s);
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        // Without bonding the device forgets the notification subscription on reconnect, so report the loss and
        // let the owner connect again from scratch.
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && Interlocked.Exchange(ref disconnected, 1) == 0)
            Disconnected?.Invoke();
    }

    /// <summary>Command 1: the device sets its provisioning flag and restarts into provisioning mode.</summary>
    public Task RequestProvisioningAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return Gatt.WriteAsync(command, [PowerTapUuids.CommandEnterProvisioning], ct);
    }

    public async Task<DeviceInfo> ReadInfoAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return DeviceInfo.Parse(await Gatt.ReadAsync(info, ct).ConfigureAwait(false));
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        sample.ValueChanged -= OnSampleChanged;
        if (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await sample.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None).AsTask(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is COMException or OperationCanceledException or ObjectDisposedException) { }
        }
        Gatt.DisposeAll(services, session, device);
    }
}
