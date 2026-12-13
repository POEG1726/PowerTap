using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerTap.Contracts;

/// <summary>
/// Owns the shared memory block and publishes samples with a sequence lock: seq becomes odd, the data is written,
/// seq becomes even again. Only one writer may exist; calls to <see cref="Write"/> must not overlap.
/// </summary>
public sealed unsafe partial class ShmWriter : IDisposable
{
    /// <summary>SYSTEM full control, Everyone read, low mandatory label (no write up) so low-integrity readers can open it.</summary>
    internal const string RestrictedSddl = "D:(A;;GA;;;SY)(A;;GR;;;WD)S:(ML;;NW;;;LW)";

    private readonly SafeFileHandle? ownedSection;
    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly byte* basePtr;
    private bool disposed;

    public ShmWriter(string mapName, bool restrictToSystemWrite)
    {
        ArgumentException.ThrowIfNullOrEmpty(mapName);
        try
        {
            if (restrictToSystemWrite)
            {
                // MemoryMappedFile cannot take a security descriptor, so the section is created here with the SDDL above.
                // Holding this handle keeps the object alive; the managed wrapper then opens the same object by name.
                ownedSection = CreateRestrictedSection(mapName);
                file = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.ReadWrite);
            }
            else
            {
                file = MemoryMappedFile.CreateOrOpen(mapName, ShmNames.Size, MemoryMappedFileAccess.ReadWrite);
            }
            view = file.CreateViewAccessor(0, ShmNames.Size, MemoryMappedFileAccess.ReadWrite);
            byte* p = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            basePtr = p + view.PointerOffset;
        }
        catch
        {
            view?.Dispose();
            file?.Dispose();
            ownedSection?.Dispose();
            throw;
        }
        InitializeHeader();
    }

    private ShmHeader* Header => (ShmHeader*)basePtr;
    private ShmData* Data => (ShmData*)(basePtr + sizeof(ShmHeader));

    /// <summary>Raw sequence value. Internal so tests can simulate a writer stopped half way.</summary>
    internal uint Seq
    {
        get => Volatile.Read(ref Header->Seq);
        set => Volatile.Write(ref Header->Seq, value);
    }

    private void InitializeHeader()
    {
        var h = Header;
        if (h->Magic == ShmNames.Magic && h->Version == ShmNames.Version)
        {
            // Reopened while a reader still held the old block: keep the counters, but never leave seq odd.
            if ((Seq & 1) != 0) Seq = Seq + 1;
            return;
        }
        new Span<byte>(basePtr, ShmNames.Size).Clear();
        h->Version = ShmNames.Version;
        h->HeaderSize = (ushort)sizeof(ShmHeader);
        h->TotalSize = ShmNames.Size;
        h->UpdateCount = 0;
        Interlocked.MemoryBarrier();
        // Magic last: a reader that sees it also sees a complete header.
        Volatile.Write(ref h->Magic, ShmNames.Magic);
    }

    public void Write(in ShmData d)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var h = Header;
        var seq = Volatile.Read(ref h->Seq);
        if ((seq & 1) != 0) seq++;
        Volatile.Write(ref h->Seq, seq + 1);
        Interlocked.MemoryBarrier();
        *Data = d;
        h->UpdateCount++;
        Interlocked.MemoryBarrier();
        Volatile.Write(ref h->Seq, seq + 2);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
        ownedSection?.Dispose();
    }

    private static SafeFileHandle CreateRestrictedSection(string name)
    {
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(RestrictedSddl, 1, out var descriptor, 0) == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = sizeof(SecurityAttributes),
                SecurityDescriptor = descriptor,
                InheritHandle = 0,
            };
            var handle = CreateFileMappingW(new nint(-1), ref attributes, PageReadWrite, 0, ShmNames.Size, name);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                handle.Dispose();
                throw new Win32Exception(error, $"CreateFileMapping({name}) failed.");
            }
            return handle;
        }
        finally { LocalFree(descriptor); }
    }

    private const uint PageReadWrite = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision,
        out nint descriptor, nint size);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileMappingW(nint file, ref SecurityAttributes attributes, uint protect,
        uint maxSizeHigh, uint maxSizeLow, string name);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
