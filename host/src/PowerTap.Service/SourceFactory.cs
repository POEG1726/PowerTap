using PowerTap.Device;
using PowerTap.Device.Ble;

namespace PowerTap.Service;

/// <summary>Opens the real links from what <see cref="DeviceStore"/> knows about the bound device.</summary>
internal sealed class SourceFactory(DeviceStore store, Action<DeviceInfo> onInfo, Action<string> log) : ISourceFactory
{
    public static readonly TimeSpan BleScanTime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan BleConnectTimeout = TimeSpan.FromSeconds(20);

    public async Task<ISampleSource?> TryLanAsync(CancellationToken ct)
    {
        var lan = await LanClient.TryConnectAsync(DeviceStore.LanTargets(store.Load()), log, ct).ConfigureAwait(false);
        if (lan is null) return null;
        // A device provisioned from a phone is found by host name; /api/info then fills in its BLE address.
        _ = Task.Run(async () =>
        {
            if (await lan.GetInfoAsync(ct).ConfigureAwait(false) is { } info) onInfo(info);
        }, CancellationToken.None);
        return lan;
    }

    public async Task<ISampleSource?> TryBleAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(BleConnectTimeout);
        var address = store.Load().BleAddress;
        if (address is null)
        {
            var found = await BleScanner.ScanAsync(BleScanTime, timeout.Token).ConfigureAwait(false);
            address = found.FirstOrDefault(c => !c.Provisioning)?.Address;
            if (address is null) return null;
        }
        var client = await BleDataClient.ConnectAsync(address.Value, timeout.Token, log).ConfigureAwait(false);
        var source = new BleSource(client);
        _ = Task.Run(async () =>
        {
            try { onInfo(await client.ReadInfoAsync(ct).ConfigureAwait(false)); }
            catch (Exception ex) when (ex is IOException or FormatException or ObjectDisposedException or OperationCanceledException
                or System.Runtime.InteropServices.COMException or BleUnavailableException)
            {
                log($"读取 BLE Info 失败：{ex.Message}");
            }
        }, CancellationToken.None);
        return source;
    }
}
