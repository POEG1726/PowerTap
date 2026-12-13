using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace PowerTap.Device.Ble;

/// <summary>A name starting with "PowerTap-" means provisioning mode; exactly "PowerTap" means normal mode.</summary>
public sealed record BleCandidate(ulong Address, string Name, bool Provisioning);

public sealed class BleUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public static class BleScanner
{
    /// <summary>Service UUIDs seen in the advertisements of PowerTap devices, by address. Used by the provisioning transport.</summary>
    internal static readonly ConcurrentDictionary<ulong, Guid[]> AdvertisedServices = new();

    public static bool IsPowerTapName(string? name) =>
        name is not null && (name == PowerTapUuids.NormalName || name.StartsWith(PowerTapUuids.ProvisioningPrefix, StringComparison.Ordinal));

    /// <summary>Active scan for <paramref name="d"/>. Throws <see cref="BleUnavailableException"/> when there is no usable radio.</summary>
    public static async Task<IReadOnlyList<BleCandidate>> ScanAsync(TimeSpan d, CancellationToken ct)
    {
        var found = new ConcurrentDictionary<ulong, BleCandidate>();
        // The name may arrive in the scan response and the service UUID in the advertisement, so keep both by address.
        var uuids = new ConcurrentDictionary<ulong, Guid[]>();
        var stopped = new TaskCompletionSource<BluetoothError>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs e)
        {
            var services = e.Advertisement.ServiceUuids;
            if (services.Count > 0) uuids[e.BluetoothAddress] = [.. services];
            var name = e.Advertisement.LocalName;
            if (IsPowerTapName(name))
                found[e.BluetoothAddress] = new BleCandidate(e.BluetoothAddress, name,
                    name.StartsWith(PowerTapUuids.ProvisioningPrefix, StringComparison.Ordinal));
        }

        void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs e) =>
            stopped.TrySetResult(e.Error);

        watcher.Received += OnReceived;
        watcher.Stopped += OnStopped;
        try
        {
            watcher.Start();
            var finished = await Task.WhenAny(Task.Delay(d, ct), stopped.Task).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (finished == stopped.Task && stopped.Task.Result != BluetoothError.Success)
                throw new BleUnavailableException($"蓝牙扫描停止：{stopped.Task.Result}。请确认电脑有蓝牙并且已打开。");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            throw new BleUnavailableException("无法启动蓝牙扫描。请确认电脑有蓝牙并且已打开。", ex);
        }
        finally
        {
            if (watcher.Status is BluetoothLEAdvertisementWatcherStatus.Started or BluetoothLEAdvertisementWatcherStatus.Created)
            {
                try { watcher.Stop(); } catch (COMException) { }
            }
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
        }

        foreach (var address in found.Keys)
            if (uuids.TryGetValue(address, out var list)) AdvertisedServices[address] = list;
        return [.. found.Values.OrderBy(c => c.Provisioning ? 0 : 1).ThenBy(c => c.Name, StringComparer.Ordinal)];
    }
}
