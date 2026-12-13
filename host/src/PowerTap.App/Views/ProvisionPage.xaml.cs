using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerTap.App.Services;
using PowerTap.Device;
using PowerTap.Device.Ble;
using PowerTap.Device.Protocomm;

namespace PowerTap.App.Views;

/// <summary>
/// Provisioning wizard: find the device over BLE, ask a normal-mode device to enter provisioning mode, scan Wi-Fi on
/// the device, send SSID and password, poll the status, then bind the device to the service.
/// </summary>
public sealed partial class ProvisionPage : UserControl
{
    private static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    private readonly List<BleCandidate> candidates = [];
    private readonly List<WifiNetwork> networks = [];
    private BleCandidate? selected;
    private BleProtocommTransport? transport;
    private ProvisioningClient? client;
    private string? infoJson;
    private bool busy;

    public ProvisionPage()
    {
        InitializeComponent();
    }

    /// <summary>Lets go of the BLE connection (the window is closing).</summary>
    public Task CloseAsync() => CloseTransportAsync();

    private void Show(InfoBarSeverity severity, string message)
    {
        MessageBar.Severity = severity;
        MessageBar.Message = message;
        MessageBar.IsOpen = true;
    }

    private static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "操作超时。",
        BleUnavailableException or ProvisioningException or IOException => ex.Message,
        COMException => $"蓝牙操作失败（0x{ex.HResult:X8}）：{ex.Message}",
        _ => $"{ex.GetType().Name}：{ex.Message}",
    };

    /// <summary>Runs one step with the busy indicator; errors go to the message bar.</summary>
    private async Task RunAsync(string what, Func<CancellationToken, Task> work, TimeSpan timeout)
    {
        if (busy) return;
        busy = true;
        Busy.IsActive = true;
        BusyText.Text = what;
        UpdateButtons();
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            await work(cts.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Show(InfoBarSeverity.Error, Describe(ex));
        }
        finally
        {
            busy = false;
            Busy.IsActive = false;
            BusyText.Text = "";
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        ScanButton.IsEnabled = !busy;
        ConnectButton.IsEnabled = !busy && selected is { Provisioning: true };
        EnterProvisioningButton.IsEnabled = !busy && selected is { Provisioning: false };
        SendButton.IsEnabled = !busy && client is not null;
        RescanWifiButton.IsEnabled = !busy && client is not null;
    }

    private async Task CloseTransportAsync()
    {
        client = null;
        var t = transport;
        transport = null;
        if (t is not null) await t.DisposeAsync();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await ScanDevicesAsync();

    private Task ScanDevicesAsync() => RunAsync("正在扫描…", async ct =>
    {
        MessageBar.IsOpen = false;
        await CloseTransportAsync();
        // The device allows one BLE connection. If the service holds it (BLE fallback), it lets go for 5 minutes.
        try { await ServicePipe.BleReleaseAsync(ct); }
        catch (IOException) { /* service not running: nothing to release */ }
        var found = await BleScanner.ScanAsync(ScanTime, ct);
        candidates.Clear();
        candidates.AddRange(found);
        selected = null;
        DevicesList.Items.Clear();
        foreach (var c in candidates)
            DevicesList.Items.Add($"{c.Name}　{DeviceInfo.FormatAddress(c.Address)}　{(c.Provisioning ? "配网模式" : "已配网（正常模式）")}");
        SelectedText.Text = "请先在上面选择一个设备。";
        if (candidates.Count == 0)
            Show(InfoBarSeverity.Warning, "没有找到 PowerTap 设备。请确认设备已通电、在附近，然后再扫描。");
    }, TimeSpan.FromSeconds(20));

    private void OnDeviceSelected(object sender, SelectionChangedEventArgs e)
    {
        var i = DevicesList.SelectedIndex;
        selected = i >= 0 && i < candidates.Count ? candidates[i] : null;
        SelectedText.Text = selected switch
        {
            null => "请先在上面选择一个设备。",
            { Provisioning: true } => $"{selected.Name} 处于配网模式，可以直接连接。",
            _ => $"{selected.Name} 已经配过网。要改 WiFi，先让它进入配网模式（设备会重启，广播名变为 PowerTap-XXXX）。",
        };
        UpdateButtons();
    }

    private async void OnEnterProvisioning(object sender, RoutedEventArgs e)
    {
        if (selected is not { Provisioning: false } device) return;
        await RunAsync("正在发送命令…", async ct =>
        {
            await using (var data = await BleDataClient.ConnectAsync(device.Address, ct))
                await data.RequestProvisioningAsync(ct);
            Show(InfoBarSeverity.Informational, "命令已发送，设备正在重启进入配网模式。几秒后自动重新扫描。");
            await Task.Delay(TimeSpan.FromSeconds(6), ct);
        }, TimeSpan.FromSeconds(40));
        await ScanDevicesAsync();
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (selected is not { Provisioning: true } device) return;
        await RunAsync("正在连接设备…", async ct =>
        {
            MessageBar.IsOpen = false;
            await CloseTransportAsync();
            transport = await BleProtocommTransport.ConnectAsync(device.Address, ct);
            var c = new ProvisioningClient(transport);
            await c.EstablishSessionAsync(ct);
            try { infoJson = await c.GetDeviceInfoJsonAsync(ct); }
            catch (ProvisioningException) { infoJson = null; }   // older firmware without the custom endpoint
            client = c;
            await ScanWifiAsync(c, ct);
        }, TimeSpan.FromSeconds(60));
    }

    private async void OnRescanWifi(object sender, RoutedEventArgs e)
    {
        if (client is not { } c) return;
        await RunAsync("设备正在扫描 WiFi…", ct => ScanWifiAsync(c, ct), TimeSpan.FromSeconds(30));
    }

    private async Task ScanWifiAsync(ProvisioningClient c, CancellationToken ct)
    {
        BusyText.Text = "设备正在扫描 WiFi…";
        var list = await c.ScanAsync(ct);
        networks.Clear();
        // One row per SSID, strongest first.
        networks.AddRange(list.Where(n => n.Ssid.Length > 0).GroupBy(n => n.Ssid).Select(g => g.MaxBy(n => n.Rssi)!)
            .OrderByDescending(n => n.Rssi));
        NetworksList.Items.Clear();
        foreach (var n in networks)
            NetworksList.Items.Add($"{n.Ssid}　{n.Rssi} dBm　{(n.AuthMode == 0 ? "开放" : "加密")}　信道 {n.Channel}");
        if (networks.Count == 0) Show(InfoBarSeverity.Warning, "设备没有扫描到 WiFi。可以直接填写 WiFi 名称。");
    }

    private void OnNetworkSelected(object sender, SelectionChangedEventArgs e)
    {
        var i = NetworksList.SelectedIndex;
        if (i >= 0 && i < networks.Count) SsidBox.Text = networks[i].Ssid;
    }

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        if (client is not { } c) return;
        var ssid = SsidBox.Text;
        var pass = PassBox.Password;
        if (string.IsNullOrEmpty(ssid))
        {
            Show(InfoBarSeverity.Warning, "请选择或填写 WiFi 名称。");
            return;
        }
        Progress.Visibility = Visibility.Visible;
        ResultText.Text = $"正在把配置发给设备，设备连接 {ssid}…";
        await RunAsync("正在配网…", async ct =>
        {
            MessageBar.IsOpen = false;
            await c.SendConfigAsync(ssid, pass, ct);
            var status = await WaitForResultAsync(c, ct);
            if (status.State == ProvState.Connected)
            {
                ResultText.Text = $"配网成功。设备 IP：{status.Ip ?? "未知"}。设备会自动重启并连接 WiFi。";
                await BindAsync(ct);
                await CloseTransportAsync();
            }
            else
            {
                ResultText.Text = "配网失败：" + status.FailReason switch
                {
                    "AuthError" => "WiFi 密码错误。",
                    "NetworkNotFound" => "找不到这个 WiFi。",
                    { } other => other,
                    null => "设备连不上这个 WiFi。",
                } + "可以修改后重新发送。";
            }
        }, ConnectTimeout + TimeSpan.FromSeconds(15));
        Progress.Visibility = Visibility.Collapsed;
    }

    /// <summary>Polls every 2 s until connected or failed (esp_prov polls the same way), within the timeout.</summary>
    private static async Task<ProvStatus> WaitForResultAsync(ProvisioningClient c, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + ConnectTimeout;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            var status = await c.GetStatusAsync(ct);
            if (status.State is ProvState.Connected or ProvState.ConnectionFailed) return status;
            if (DateTime.UtcNow > deadline) return new ProvStatus(ProvState.ConnectionFailed, "等待超时：设备一直没有连上 WiFi。", null);
        }
    }

    private async Task BindAsync(CancellationToken ct)
    {
        DeviceInfo? info = null;
        if (infoJson is not null)
        {
            try { info = DeviceInfo.Parse(System.Text.Encoding.UTF8.GetBytes(infoJson)); }
            catch (FormatException) { }
        }
        try
        {
            await ServicePipe.BindAsync(info?.Host, info?.Mac, info?.Ble, ct);
            Show(InfoBarSeverity.Success, "已把设备交给后台服务。回到“首页”即可看到读数（设备重启并连上 WiFi 需要十几秒）。");
        }
        catch (IOException ex)
        {
            Show(InfoBarSeverity.Warning, $"配网成功，但没能通知后台服务：{ex.Message} 服务启动后会按主机名 powertap.local 自动连接。");
        }
    }
}
