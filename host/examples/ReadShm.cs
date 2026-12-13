// Read the PowerTap shared memory (v1) from C#. Self-contained: copy this file into any project.
// Run it directly with the .NET 10 SDK:   dotnet run ReadShm.cs [-- --local]
// Layout: host/include/powertap_shm.h, fields: docs/shared-memory.md.
#:property TargetFramework=net10.0-windows
#:property AllowUnsafeBlocks=true
#:property PublishAot=false

using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

var names = args.Contains("--local") ? new[] { @"Local\PowerTap" } : new[] { @"Global\PowerTap", @"Local\PowerTap" };
MemoryMappedFile? file = null;
foreach (var name in names)
{
    try
    {
        // OpenExisting with Read rights is all Everyone may do on Global\PowerTap.
        file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        Console.WriteLine($"opened {name}");
        break;
    }
    catch (FileNotFoundException) { }
}
if (file is null)
{
    Console.WriteLine("PowerTap service is not running (no shared memory found).");
    return 1;
}

using (file)
using (var view = file.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.Read))
{
    ulong last = ulong.MaxValue;
    while (true)
    {
        if (!PowerTapShm.TryRead(view, out var h, out var d)) Console.WriteLine("no sample yet");
        else if (h.UpdateCount != last)
        {
            last = h.UpdateCount;
            Console.WriteLine($"{d.PowerW,8:F1} W  {d.VoltageV,6:F1} V  {d.CurrentA,6:F3} A  PF {d.PowerFactor:F2}  {d.FrequencyHz:F2} Hz  "
                + $"{d.EnergyWh,10:F1} Wh  flags 0x{d.Flags:X2}  seq {d.DeviceSeq}  fw {PowerTapShm.FwVersion(d)}");
        }
        if (args.Contains("--once")) return 0;
        Thread.Sleep(1000);
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
struct ShmHeader
{
    public uint Magic; public ushort Version; public ushort HeaderSize; public uint TotalSize; public uint Seq; public ulong UpdateCount;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
unsafe struct ShmData
{
    public long PcTimeUnixMs; public ulong DeviceUptimeMs; public uint DeviceSeq; public uint Flags;
    public double VoltageV, CurrentA, CurrentFastA, PowerW, ApparentVa, PowerFactor, FrequencyHz, EnergyWh, ChipTempC;
    public int RssiDbm; public uint StatusRaw;
    public fixed byte FwVersion[32]; public fixed byte Ip[16]; public fixed byte Mac[6]; public fixed byte BleAddr[6];
}

static unsafe class PowerTapShm
{
    public const uint Magic = 0x50415450;

    /// <summary>Sequence lock: seq odd = writer busy; seq must be the same before and after the copy.</summary>
    public static bool TryRead(MemoryMappedViewAccessor view, out ShmHeader header, out ShmData data)
    {
        header = default;
        data = default;
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        try
        {
            p += view.PointerOffset;
            var h = (ShmHeader*)p;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var s1 = Volatile.Read(ref h->Seq);
                if ((s1 & 1) != 0) { Thread.SpinWait(64); continue; }
                Interlocked.MemoryBarrier();
                var copyHeader = *h;
                var copyData = *(ShmData*)(p + copyHeader.HeaderSize);
                Interlocked.MemoryBarrier();
                if (Volatile.Read(ref h->Seq) != s1) continue;
                if (copyHeader.Magic != Magic || copyHeader.Version != 1 || copyHeader.UpdateCount == 0) return false;
                header = copyHeader;
                data = copyData;
                return true;
            }
            return false;
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    public static string FwVersion(ShmData d) => Text(d.FwVersion, 32);

    public static string Text(byte* field, int size)
    {
        var span = new ReadOnlySpan<byte>(field, size);
        var end = span.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? span : span[..end]);
    }
}
