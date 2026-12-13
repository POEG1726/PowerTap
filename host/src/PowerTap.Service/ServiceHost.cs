using System.Reflection;
using PowerTap.Contracts;
using PowerTap.Device;

namespace PowerTap.Service;

/// <summary>Wires the device links, the shared memory publisher and the pipe together.</summary>
internal sealed class ServiceHost : IDisposable
{
    private readonly ServiceOptions options;
    private readonly Logger log;
    private readonly DeviceStore store;
    private readonly ShmWriter writer;
    private readonly ShmPublisher publisher;
    private readonly LinkManager links;
    private readonly PipeServer pipe;
    private readonly TimeProvider time = TimeProvider.System;
    private readonly CancellationTokenSource stop = new();

    public ServiceHost(ServiceOptions options)
    {
        this.options = options;
        log = new Logger(options.WindowsService ? Path.Combine(options.DataDirectory, "service.log") : null);
        store = new DeviceStore(options.DataDirectory);
        writer = new ShmWriter(options.ShmName, restrictToSystemWrite: options.WindowsService);
        publisher = new ShmPublisher(writer, time);
        var factory = new SourceFactory(store, OnInfo, log.Write);
        links = new LinkManager(factory, time) { Log = log.Write };
        links.Sample += s => publisher.OnSample(s, null);
        pipe = new PipeServer(PipeNames.Pipe, Handle, log.Write);

        var record = store.Load();
        if (record != DeviceRecord.Empty)
            publisher.SetInfo(new DeviceInfo("", record.Mac ?? "", record.BleAddress is { } b ? DeviceInfo.FormatAddress(b) : "",
                record.Host ?? "", record.Ip ?? "", 0, "", ""));
        log.Write($"PowerTap 服务启动，共享内存 {options.ShmName}，数据目录 {options.DataDirectory}");
    }

    private static string Version =>
        typeof(ServiceHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    private void OnInfo(DeviceInfo info)
    {
        store.Merge(info);
        publisher.SetInfo(info);
    }

    public async Task RunAsync()
    {
        var ct = stop.Token;
        var tick = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) publisher.Tick();
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        var pipeTask = Task.Run(() => pipe.RunAsync(ct), CancellationToken.None);
        try { await links.RunAsync(ct).ConfigureAwait(false); }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(tick, pipeTask).ConfigureAwait(false);
        }
    }

    public void Stop() => stop.Cancel();

    private PipeResponse Handle(PipeRequest request)
    {
        switch (request.Cmd)
        {
            case PipeNames.Status:
                return new PipeResponse { Ok = true, Status = Status() };
            case PipeNames.Bind:
            {
                var ble = DeviceInfo.ParseAddress(request.Ble);
                if (request.Ble is { Length: > 0 } && ble is null) return new PipeResponse { Ok = false, Error = "BLE 地址格式不对。" };
                var old = store.Load();
                // A new device: keep nothing of the old one except what the request does not say.
                store.Save(new DeviceRecord(
                    string.IsNullOrWhiteSpace(request.Host) ? old.Host : request.Host.Trim(),
                    null,
                    string.IsNullOrWhiteSpace(request.Mac) ? old.Mac : request.Mac.Trim(),
                    ble ?? old.BleAddress));
                log.Write($"绑定设备：host={request.Host} mac={request.Mac} ble={request.Ble}");
                links.Reconnect();
                return new PipeResponse { Ok = true, Status = Status() };
            }
            case PipeNames.Forget:
                store.Forget();
                log.Write("忘记设备");
                links.Reconnect();
                return new PipeResponse { Ok = true, Status = Status() };
            case PipeNames.BleRelease:
                links.ReleaseBle();
                log.Write("暂停使用 BLE 5 分钟");
                return new PipeResponse { Ok = true, Status = Status() };
            default:
                return new PipeResponse { Ok = false, Error = $"未知命令：{request.Cmd}" };
        }
    }

    private ServiceStatus Status()
    {
        var record = store.Load();
        return new ServiceStatus
        {
            Link = links.Current switch { LinkKind.Lan => "lan", LinkKind.Ble => "ble", _ => null },
            Shm = options.ShmName,
            Host = record.Host,
            Ip = record.Ip,
            Mac = record.Mac,
            Ble = record.BleAddress is { } b ? DeviceInfo.FormatAddress(b) : null,
            BleReleasedUntil = links.BleReleasedUntil?.ToUnixTimeMilliseconds(),
            Version = Version,
        };
    }

    public void Dispose()
    {
        stop.Dispose();
        writer.Dispose();
        log.Dispose();
    }
}

/// <summary>Console output, plus a size-capped file in service mode.</summary>
internal sealed class Logger(string? file) : IDisposable
{
    private const long MaxBytes = 1024 * 1024;
    private readonly object gate = new();

    public void Write(string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";
        lock (gate)
        {
            Console.WriteLine(line);
            if (file is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes) File.Move(file, file + ".1", overwrite: true);
                File.AppendAllText(file, line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() { }
}
