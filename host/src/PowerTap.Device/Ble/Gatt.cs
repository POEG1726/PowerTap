using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace PowerTap.Device.Ble;

/// <summary>Shared WinRT GATT plumbing for the provisioning transport and the data client.</summary>
internal static class Gatt
{
    public static async Task<(BluetoothLEDevice Device, GattSession Session)> OpenAsync(ulong address, CancellationToken ct)
    {
        BluetoothLEDevice? device;
        try { device = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            throw new BleUnavailableException("无法打开蓝牙设备。请确认电脑有蓝牙并且已打开。", ex);
        }
        if (device is null) throw new BleUnavailableException($"找不到蓝牙设备 {DeviceInfo.FormatAddress(address)}。");
        try
        {
            var session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId).AsTask(ct).ConfigureAwait(false);
            session.MaintainConnection = true;
            return (device, session);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public static async Task<IReadOnlyList<GattDeviceService>> ServicesAsync(BluetoothLEDevice device, CancellationToken ct)
    {
        var result = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        Check(result.Status, result.ProtocolError, "读取 GATT 服务");
        return result.Services;
    }

    public static async Task<IReadOnlyList<GattCharacteristic>> CharacteristicsAsync(GattDeviceService service, CancellationToken ct)
    {
        var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        Check(result.Status, result.ProtocolError, "读取 GATT 特征");
        return result.Characteristics;
    }

    /// <summary>Reads the 0x2901 Characteristic User Description, as esp_prov does: bytes as Latin-1, lower case.</summary>
    public static async Task<string?> UserDescriptionAsync(GattCharacteristic ch, CancellationToken ct)
    {
        var descriptors = await ch.GetDescriptorsForUuidAsync(GattDescriptorUuids.CharacteristicUserDescription,
            BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        if (descriptors.Status != GattCommunicationStatus.Success) return null;
        foreach (var descriptor in descriptors.Descriptors)
        {
            var read = await descriptor.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
            if (read.Status == GattCommunicationStatus.Success)
                return Encoding.Latin1.GetString(read.Value.ToArray()).TrimEnd('\0').ToLowerInvariant();
        }
        return null;
    }

    public static async Task WriteAsync(GattCharacteristic ch, byte[] data, CancellationToken ct)
    {
        var result = await ch.WriteValueWithResultAsync(data.AsBuffer(), GattWriteOption.WriteWithResponse).AsTask(ct).ConfigureAwait(false);
        Check(result.Status, result.ProtocolError, "写入特征");
    }

    public static async Task<byte[]> ReadAsync(GattCharacteristic ch, CancellationToken ct)
    {
        var result = await ch.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(ct).ConfigureAwait(false);
        Check(result.Status, result.ProtocolError, "读取特征");
        return result.Value.ToArray();
    }

    public static void Check(GattCommunicationStatus status, byte? protocolError, string what)
    {
        switch (status)
        {
            case GattCommunicationStatus.Success: return;
            case GattCommunicationStatus.Unreachable: throw new BleUnavailableException($"{what}失败：设备不可达。");
            case GattCommunicationStatus.ProtocolError: throw new IOException($"{what}失败：协议错误 0x{protocolError ?? 0:X2}。");
            case GattCommunicationStatus.AccessDenied: throw new IOException($"{what}失败：访问被拒绝。");
            default: throw new IOException($"{what}失败：{status}。");
        }
    }

    public static void DisposeAll(IEnumerable<GattDeviceService> services, GattSession? session, BluetoothLEDevice? device)
    {
        foreach (var s in services)
        {
            try { s.Dispose(); } catch (COMException) { }
        }
        if (session is not null)
        {
            try { session.MaintainConnection = false; session.Dispose(); } catch (COMException) { }
        }
        try { device?.Dispose(); } catch (COMException) { }
    }
}
