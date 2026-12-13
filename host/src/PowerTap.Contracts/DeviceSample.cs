namespace PowerTap.Contracts;

public enum LinkKind { Lan, Ble }

/// <summary>
/// One measurement from the device. Fields follow the firmware's pt_sample_t, plus the link it arrived on and the
/// device's Wi-Fi RSSI (0 when the device has no Wi-Fi connection). <see cref="Valid"/> is false when the device could
/// not read the BL0942 for this sample; its measurement values are then meaningless.
/// </summary>
public sealed record DeviceSample(
    uint Seq,
    ulong UptimeMs,
    double V,
    double I,
    double IFast,
    double P,
    double S,
    double Pf,
    double Hz,
    double TempC,
    double Wh,
    bool RelayOn,
    bool Overcurrent,
    bool Creep,
    bool Reverse,
    ushort Status,
    LinkKind Link,
    int Rssi,
    bool Valid = true);
