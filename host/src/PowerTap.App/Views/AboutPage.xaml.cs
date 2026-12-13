using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PowerTap.App.Services;
using PowerTap.Contracts;

namespace PowerTap.App.Views;

public sealed partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        var version = typeof(AboutPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        VersionText.Text = $"版本 {version}";
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        ShmInUseText.Text = ShmReader.TryOpen(ShmNames.Map) is { } global ? Use(global, ShmNames.Map)
            : ShmReader.TryOpen(ShmNames.LocalMap) is { } local ? Use(local, ShmNames.LocalMap)
            : "当前没有找到共享内存。";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var s = (await ServicePipe.StatusAsync(cts.Token)).Status;
            if (s is null)
            {
                ServiceText.Text = "服务已运行，但没有返回状态。";
                return;
            }
            var link = s.Link switch { "lan" => "局域网", "ble" => "BLE", _ => "未连接" };
            var released = s.BleReleasedUntil is { } until
                ? $"\n已暂停使用 BLE，直到 {DateTimeOffset.FromUnixTimeMilliseconds(until).ToLocalTime():HH:mm:ss}" : "";
            ServiceText.Text = $"服务版本 {s.Version}，链路：{link}\n共享内存：{s.Shm}\n"
                + $"绑定的设备：主机名 {s.Host ?? "（默认 powertap）"}，IP {s.Ip ?? "未知"}，MAC {s.Mac ?? "未知"}，BLE {s.Ble ?? "未知"}"
                + released;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            ServiceText.Text = $"连不上后台服务：{ex.Message}";
        }
    }

    private static string Use(ShmReader reader, string name)
    {
        using (reader) return $"正在使用：{name}，已写入 {reader.Header.UpdateCount} 次。";
    }
}
