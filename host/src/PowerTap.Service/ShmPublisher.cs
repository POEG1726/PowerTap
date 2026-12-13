using PowerTap.Contracts;
using PowerTap.Device;

namespace PowerTap.Service;

/// <summary>
/// Turns device samples into the shared memory block. <see cref="Tick"/> runs once a second: after 3 s without a
/// sample the block is marked stale and offline, and the last readings stay in place.
/// </summary>
public sealed class ShmPublisher(ShmWriter w, TimeProvider time)
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(3);

    private readonly object gate = new();
    private ShmData data;
    private bool haveData;
    private bool stale;
    private DateTimeOffset lastSample;
    private DeviceInfo? info;

    /// <summary>Called with each sample; <paramref name="info"/> replaces the stored device info when not null.</summary>
    public void OnSample(DeviceSample s, DeviceInfo? info)
    {
        lock (gate)
        {
            if (info is not null) this.info = info;
            var now = time.GetUtcNow();
            data.PcTimeUnixMs = now.ToUnixTimeMilliseconds();
            data.DeviceUptimeMs = s.UptimeMs;
            data.DeviceSeq = s.Seq;
            if (s.Valid)
            {
                // A sample the device could not measure keeps the previous readings.
                data.VoltageV = s.V;
                data.CurrentA = s.I;
                data.CurrentFastA = s.IFast;
                data.PowerW = s.P;
                data.ApparentVa = s.S;
                data.PowerFactor = s.Pf;
                data.FrequencyHz = s.Hz;
                data.EnergyWh = s.Wh;
                data.ChipTempC = s.TempC;
                data.StatusRaw = s.Status;
            }
            data.RssiDbm = s.Rssi;
            var flags = ShmFlags.Online | (s.Link == LinkKind.Lan ? ShmFlags.LinkLan : ShmFlags.LinkBle);
            if (s.RelayOn) flags |= ShmFlags.RelayOn;
            if (s.Overcurrent) flags |= ShmFlags.Overcurrent;
            if (s.Creep) flags |= ShmFlags.NoLoad;
            if (s.Reverse) flags |= ShmFlags.Reverse;
            data.Flags = (uint)flags;
            ApplyInfo();
            lastSample = now;
            haveData = true;
            stale = false;
            w.Write(data);
        }
    }

    /// <summary>Updates the device info fields without a new sample (for example after /api/info).</summary>
    public void SetInfo(DeviceInfo info)
    {
        lock (gate)
        {
            this.info = info;
            if (!haveData) return;
            ApplyInfo();
            w.Write(data);
        }
    }

    public void Tick()
    {
        lock (gate)
        {
            if (!haveData || stale || time.GetUtcNow() - lastSample <= StaleAfter) return;
            stale = true;
            var flags = (ShmFlags)data.Flags;
            flags &= ~(ShmFlags.Online | ShmFlags.LinkLan | ShmFlags.LinkBle);
            flags |= ShmFlags.Stale;
            data.Flags = (uint)flags;
            w.Write(data);
        }
    }

    private unsafe void ApplyInfo()
    {
        if (info is null) return;
        fixed (ShmData* d = &data)
        {
            ShmText.Set(new Span<byte>(d->FwVersion, 32), info.Fw);
            ShmText.Set(new Span<byte>(d->Ip, 16), info.Ip);
            DeviceInfo.AddressBytes(info.Mac).CopyTo(new Span<byte>(d->Mac, 6));
            DeviceInfo.AddressBytes(info.Ble).CopyTo(new Span<byte>(d->BleAddr, 6));
        }
    }
}
