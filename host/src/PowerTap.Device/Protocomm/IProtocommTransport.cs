namespace PowerTap.Device.Protocomm;

/// <summary>
/// One protocomm request/response exchange on a named endpoint ("prov-session", "prov-scan", "prov-config", ...).
/// Over BLE this is a write with response followed by a read of the same characteristic.
/// </summary>
public interface IProtocommTransport
{
    Task<byte[]> SendAsync(string endpoint, byte[] data, CancellationToken ct);
}

/// <summary>The device answered, but with an error status or an unexpected message.</summary>
public sealed class ProvisioningException(string message, Exception? inner = null) : Exception(message, inner);
