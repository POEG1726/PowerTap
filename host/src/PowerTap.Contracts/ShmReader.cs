using System.IO.MemoryMappedFiles;

namespace PowerTap.Contracts;

/// <summary>Read-only view of the shared memory block with sequence-lock reads. Poll it; there is no event object.</summary>
public sealed unsafe class ShmReader : IDisposable
{
    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly byte* basePtr;
    private bool disposed;

    private ShmReader(MemoryMappedFile file, MemoryMappedViewAccessor view)
    {
        this.file = file;
        this.view = view;
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        basePtr = p + view.PointerOffset;
    }

    /// <summary>Opens the block for reading. Null when it does not exist (the service is not running) or access is denied.</summary>
    public static ShmReader? TryOpen(string mapName)
    {
        MemoryMappedFile? file = null;
        try
        {
            file = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.Read);
            var view = file.CreateViewAccessor(0, ShmNames.Size, MemoryMappedFileAccess.Read);
            return new ShmReader(file, view);
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or IOException)
        {
            file?.Dispose();
            return null;
        }
    }

    /// <summary>Test hook: runs after the data copy and before seq is read the second time.</summary>
    internal Action? AfterCopy { get; set; }

    private ShmHeader* HeaderPtr => (ShmHeader*)basePtr;

    /// <summary>A copy of the header. Seq and UpdateCount may change at any time; use <see cref="TryRead"/> for data.</summary>
    public ShmHeader Header
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return *HeaderPtr;
        }
    }

    /// <summary>
    /// Copies the data block. False when the block has another format, nothing has been written yet,
    /// or the writer kept changing it for <paramref name="maxRetries"/> attempts.
    /// </summary>
    public bool TryRead(out ShmData d, int maxRetries = 8)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        d = default;
        var h = HeaderPtr;
        if (Volatile.Read(ref h->Magic) != ShmNames.Magic || h->Version != ShmNames.Version) return false;
        if (h->HeaderSize < sizeof(ShmHeader) || h->HeaderSize + sizeof(ShmData) > ShmNames.Size) return false;
        var data = (ShmData*)(basePtr + h->HeaderSize);
        for (var attempt = 0; attempt < maxRetries; attempt++)
        {
            var before = Volatile.Read(ref h->Seq);
            if ((before & 1) != 0)
            {
                Thread.SpinWait(64);
                continue;
            }
            Interlocked.MemoryBarrier();
            var count = h->UpdateCount;
            var copy = *data;
            Interlocked.MemoryBarrier();
            AfterCopy?.Invoke();
            var after = Volatile.Read(ref h->Seq);
            if (before != after) continue;
            if (count == 0) return false;
            d = copy;
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
    }
}
