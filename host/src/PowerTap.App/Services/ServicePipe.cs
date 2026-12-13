using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using PowerTap.Contracts;

namespace PowerTap.App.Services;

/// <summary>One request per connection to \\.\pipe\PowerTap.</summary>
public static class ServicePipe
{
    public static async Task<PipeResponse> SendAsync(PipeRequest request, CancellationToken ct)
    {
        using var pipe = new NamedPipeClientStream(".", PipeNames.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(1500, ct).ConfigureAwait(false); }
        catch (TimeoutException ex) { throw new IOException("后台服务未运行（连不上 \\\\.\\pipe\\PowerTap）。", ex); }
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, PipeJsonContext.Default.PipeRequest).AsMemory(), ct).ConfigureAwait(false);
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false) ?? throw new IOException("后台服务没有回复。");
        var response = JsonSerializer.Deserialize(line, PipeJsonContext.Default.PipeResponse) ?? throw new IOException("后台服务回复为空。");
        if (!response.Ok) throw new IOException(response.Error ?? "后台服务返回错误。");
        return response;
    }

    public static Task<PipeResponse> StatusAsync(CancellationToken ct) =>
        SendAsync(new PipeRequest { Cmd = PipeNames.Status }, ct);

    public static Task<PipeResponse> BindAsync(string? host, string? mac, string? ble, CancellationToken ct) =>
        SendAsync(new PipeRequest { Cmd = PipeNames.Bind, Host = host, Mac = mac, Ble = ble }, ct);

    public static Task<PipeResponse> BleReleaseAsync(CancellationToken ct) =>
        SendAsync(new PipeRequest { Cmd = PipeNames.BleRelease }, ct);
}
