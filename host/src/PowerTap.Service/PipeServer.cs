using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PowerTap.Contracts;

namespace PowerTap.Service;

/// <summary>\\.\pipe\PowerTap: one JSON line in, one JSON line out. Several clients may be connected at once.</summary>
internal sealed class PipeServer(string pipeName, Func<PipeRequest, PipeResponse> handle, Action<string>? log)
{
    private const int MaxLine = 4096;
    private readonly PipeSecurity security = MakeSecurity();

    // Administrators, SYSTEM, the account running this process and any signed-in user can use the pipe.
    private static PipeSecurity MakeSecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        SecurityIdentifier[] owners = [identity.User!, new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null)];
        foreach (var sid in owners)
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
                0, 0, security);
            try { await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                break;
            }
            catch (IOException ex)
            {
                log?.Invoke($"Pipe 连接失败：{ex.Message}");
                await pipe.DisposeAsync().ConfigureAwait(false);
                continue;
            }
            _ = ServeAsync(pipe, ct);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe.ConfigureAwait(false);
        try
        {
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, MaxLine, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), MaxLine, leaveOpen: true) { AutoFlush = true };
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.Length > MaxLine) break;
                PipeResponse response;
                try
                {
                    var request = JsonSerializer.Deserialize(line, PipeJsonContext.Default.PipeRequest);
                    response = request is null ? Error("请求为空。") : Handle(request);
                }
                catch (JsonException) { response = Error("请求不是有效的 JSON。"); }
                await writer.WriteLineAsync(JsonSerializer.Serialize(response, PipeJsonContext.Default.PipeResponse).AsMemory(), ct)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private PipeResponse Handle(PipeRequest request)
    {
        try { return handle(request); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Error(ex.Message);
        }
    }

    private static PipeResponse Error(string message) => new() { Ok = false, Error = message };
}
