namespace PowerTap.Device.Ble;

/// <summary>
/// GATT UUIDs. The normal-mode service and its characteristics differ only in the 16-bit field "8f1a000N"
/// (firmware Task F7). The provisioning service UUID is the esp_prov default; the advertised UUID takes precedence.
/// </summary>
public static class PowerTapUuids
{
    private static Guid Make(ushort n) => new($"8f1a{n:x4}-5f5e-4c2a-9b1e-50574e544150");

    public static readonly Guid Service = Make(1);
    /// <summary>read, notify: 56-byte sample v1 every 400 ms.</summary>
    public static readonly Guid Sample = Make(2);
    /// <summary>read, write, notify: 1 byte, 0 open, 1 closed.</summary>
    public static readonly Guid Relay = Make(3);
    /// <summary>write: 1 enter provisioning, 2 reset energy, 3 + policy byte set the power-on policy.</summary>
    public static readonly Guid Command = Make(4);
    /// <summary>read: JSON, the same as /api/info.</summary>
    public static readonly Guid Info = Make(5);

    public static readonly Guid ProvisioningFallback = new("021a9004-0382-4aea-bff4-6b3f1c5adfb4");

    public const byte CommandEnterProvisioning = 1;
    public const byte CommandResetEnergy = 2;
    public const byte CommandSetPowerOn = 3;

    /// <summary>Advertised name in normal mode.</summary>
    public const string NormalName = "PowerTap";
    /// <summary>Advertised name prefix in provisioning mode ("PowerTap-XXXX").</summary>
    public const string ProvisioningPrefix = "PowerTap-";
}
