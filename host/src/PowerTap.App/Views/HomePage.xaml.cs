using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using PowerTap.App.Services;
using PowerTap.Contracts;

namespace PowerTap.App.Views;

public sealed partial class HomePage : UserControl, IDisposable
{
    private readonly ShmPoller poller;

    public HomePage()
    {
        InitializeComponent();
        poller = new ShmPoller(DispatcherQueue);
        poller.Updated += OnUpdated;
        poller.Start();
    }

    private static string F(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private void ShowStatus(InfoBarSeverity severity, string? message)
    {
        StatusBar.IsOpen = message is not null;
        if (message is null) return;
        StatusBar.Severity = severity;
        StatusBar.Message = message;
    }

    private unsafe void OnUpdated(ShmState state, ShmData d)
    {
        switch (state)
        {
            case ShmState.NoService:
                ShowStatus(InfoBarSeverity.Error, "后台服务未运行。请安装并启动 PowerTap 服务（PowerTap.Service.exe --install）。");
                return;
            case ShmState.NoData:
                ShowStatus(InfoBarSeverity.Informational, "后台服务已运行，正在等待设备数据。还没有配网的话，请先到“配网”页。");
                return;
        }

        var flags = (ShmFlags)d.Flags;
        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(d.PcTimeUnixMs);
        var stale = flags.HasFlag(ShmFlags.Stale) || age > TimeSpan.FromSeconds(3);
        if (stale) ShowStatus(InfoBarSeverity.Warning, $"设备离线，下面是 {Ago(age)} 的最后读数。");
        else if (flags.HasFlag(ShmFlags.Overcurrent)) ShowStatus(InfoBarSeverity.Error, "过流跳闸：继电器已断开。请在设备上手动合闸。");
        else ShowStatus(InfoBarSeverity.Informational, null);

        PowerText.Text = F(d.PowerW, "0.0");
        UpdatedText.Text = $"更新于 {DateTimeOffset.FromUnixTimeMilliseconds(d.PcTimeUnixMs).ToLocalTime():HH:mm:ss}　视在功率 {F(d.ApparentVa, "0.0")} VA"
            + (flags.HasFlag(ShmFlags.Reverse) ? "　功率反向" : "")
            + (flags.HasFlag(ShmFlags.NoLoad) ? "　空载" : "");
        VoltageText.Text = $"{F(d.VoltageV, "0.0")} V";
        CurrentText.Text = $"{F(d.CurrentA, "0.000")} A";
        PfText.Text = F(d.PowerFactor, "0.00");
        FrequencyText.Text = $"{F(d.FrequencyHz, "0.00")} Hz";
        EnergyText.Text = d.EnergyWh >= 10_000 ? $"{F(d.EnergyWh / 1000, "0.00")} kWh" : $"{F(d.EnergyWh, "0.0")} Wh";
        RelayText.Text = flags.HasFlag(ShmFlags.RelayOn) ? "闭合" : "断开";
        LinkText.Text = !flags.HasFlag(ShmFlags.Online) ? "离线"
            : flags.HasFlag(ShmFlags.LinkLan) ? "局域网"
            : flags.HasFlag(ShmFlags.LinkBle) ? "BLE" : "离线";
        RssiText.Text = d.RssiDbm == 0 ? "未连接" : $"{d.RssiDbm} dBm";
        var fw = ShmText.Get(new ReadOnlySpan<byte>(d.FwVersion, 32));
        FirmwareText.Text = fw.Length == 0 ? "--" : fw;
    }

    private static string Ago(TimeSpan age) =>
        age.TotalSeconds < 90 ? $"{Math.Max(0, (int)age.TotalSeconds)} 秒前"
        : age.TotalMinutes < 90 ? $"{(int)age.TotalMinutes} 分钟前"
        : $"{(int)age.TotalHours} 小时前";

    public void Dispose() => poller.Dispose();
}
