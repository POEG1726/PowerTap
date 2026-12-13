using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using PowerTap.Contracts;

[assembly: SupportedOSPlatform("windows10.0.17763.0")]

namespace PowerTap.Service;

internal static class Program
{
    public const string ServiceName = "PowerTap";

    public static async Task<int> Main(string[] args)
    {
        ServiceOptions options;
        try { options = ServiceOptions.Parse(args); }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        if (options.Help)
        {
            Console.WriteLine("PowerTap.Service [--service | --install | --uninstall]");
            Console.WriteLine("  不带参数：控制台模式，共享内存用 Local\\PowerTap，便于调试。");
            Console.WriteLine("  --service：由 Windows 服务管理器启动，共享内存用 Global\\PowerTap。");
            Console.WriteLine("  --install / --uninstall：安装为自动启动的服务 / 卸载服务（需要管理员权限）。");
            return 0;
        }
        if (options.Install) return ServiceInstaller.Install();
        if (options.Uninstall) return ServiceInstaller.Uninstall();
        return options.WindowsService ? RunService(options) : await RunConsoleAsync(options).ConfigureAwait(false);
    }

    private static int RunService(ServiceOptions options)
    {
        using var service = new WindowsService(options);
        ServiceBase.Run(service);
        return service.ExitCode;
    }

    private static async Task<int> RunConsoleAsync(ServiceOptions options)
    {
        using var host = new ServiceHost(options);
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; host.Stop(); };
        Console.CancelKeyPress += cancel;
        try { await host.RunAsync().ConfigureAwait(false); }
        finally { Console.CancelKeyPress -= cancel; }
        return 0;
    }

    private sealed class WindowsService : ServiceBase
    {
        private readonly ServiceOptions options;
        private ServiceHost? host;
        private Task? run;

        public WindowsService(ServiceOptions options)
        {
            this.options = options;
            ServiceName = Program.ServiceName;
            CanStop = true;
            CanShutdown = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            try
            {
                host = new ServiceHost(options);
                run = Task.Run(host.RunAsync);
                _ = ObserveAsync(run);
            }
            catch (Exception ex)
            {
                ReportError(ex);
                ExitCode = 1;
                host?.Dispose();
                host = null;
                throw;
            }
        }

        private async Task ObserveAsync(Task running)
        {
            try { await running.ConfigureAwait(false); }
            catch (Exception ex)
            {
                ReportError(ex);
                ExitCode = 1;
                Stop();
            }
        }

        protected override void OnStop() => Close();
        protected override void OnShutdown() => Close();

        private void Close()
        {
            var current = Interlocked.Exchange(ref host, null);
            if (current is null) return;
            current.Stop();
            try { run?.Wait(TimeSpan.FromSeconds(10)); }
            catch (AggregateException ex) { ReportError(ex); }
            current.Dispose();
        }

        private void ReportError(Exception error)
        {
            try
            {
                Directory.CreateDirectory(options.DataDirectory);
                File.AppendAllText(Path.Combine(options.DataDirectory, "service-error.log"),
                    $"{DateTimeOffset.Now:O}{Environment.NewLine}{error}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

internal sealed record ServiceOptions(bool WindowsService, bool Install, bool Uninstall, bool Help, string DataDirectory)
{
    public string ShmName => WindowsService ? ShmNames.Map : ShmNames.LocalMap;

    public static ServiceOptions Parse(string[] args)
    {
        bool service = false, install = false, uninstall = false, help = false;
        foreach (var a in args)
        {
            switch (a)
            {
                case "--service": service = true; break;
                case "--install": install = true; break;
                case "--uninstall": uninstall = true; break;
                case "--help" or "-h" or "/?": help = true; break;
                default: throw new ArgumentException($"未知参数：{a}");
            }
        }
        if ((service ? 1 : 0) + (install ? 1 : 0) + (uninstall ? 1 : 0) > 1)
            throw new ArgumentException("--service、--install、--uninstall 只能选一个。");
        var folder = service ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData;
        return new ServiceOptions(service, install, uninstall, help, Path.Combine(Environment.GetFolderPath(folder), "PowerTap"));
    }
}

/// <summary>Registers the service with sc.exe: automatic start, LocalSystem, restart on failure.</summary>
internal static class ServiceInstaller
{
    public static int Install()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
        var code = Sc("create", Program.ServiceName, "binPath=", $"\"{exe}\" --service", "start=", "auto", "DisplayName=", "PowerTap");
        if (code != 0) return code;
        Sc("description", Program.ServiceName, "PowerTap 插座数据服务：连接设备，把读数写入共享内存 Global\\PowerTap。");
        Sc("failure", Program.ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/5000/restart/60000");
        return Sc("start", Program.ServiceName);
    }

    public static int Uninstall()
    {
        Sc("stop", Program.ServiceName);
        return Sc("delete", Program.ServiceName);
    }

    private static int Sc(params string[] args)
    {
        var start = new ProcessStartInfo("sc.exe") { UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("sc.exe did not start.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
