namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>The entries of a directory, kept while the module lists it. The entries are null once they are released.</summary>
internal sealed class WasiDirectorySnapshot(WasiDirectorySnapshots owner, List<WasiDirectoryEntry> entries, long size)
{
    public IReadOnlyList<WasiDirectoryEntry>? Entries { get; private set; } = entries;

    /// <summary>The approximate number of bytes of the entries.</summary>
    public long Size { get; } = size;

    public void Release() => owner.Remove(this);

    internal void Clear() => Entries = null;
}

/// <summary>
/// The snapshots of the directories that the descriptors of a module list. Their total size is limited: the oldest
/// snapshots are released when a new one needs their space, and the last one is always kept.
/// </summary>
internal sealed class WasiDirectorySnapshots
{
    /// <summary>The limit of the total size of the snapshots of a module, unless a single snapshot is larger.</summary>
    internal const long MaxSize = 64L * 1024 * 1024;

    // A WasiDirectoryEntry and the header of its string
    private const int EntrySize = 48;

    private readonly LinkedList<WasiDirectorySnapshot> _snapshots = [];

    /// <summary>The approximate number of bytes of the snapshots.</summary>
    public long Size { get; private set; }

    public WasiDirectorySnapshot Add(List<WasiDirectoryEntry> entries)
    {
        var snapshot = new WasiDirectorySnapshot(this, entries, GetSize(entries));
        while (_snapshots.First is { } oldest && Size + snapshot.Size > MaxSize)
        {
            Remove(oldest.Value);
        }

        _snapshots.AddLast(snapshot);
        Size += snapshot.Size;
        return snapshot;
    }

    public void Remove(WasiDirectorySnapshot? snapshot)
    {
        if (snapshot?.Entries is null)
            return;

        _snapshots.Remove(snapshot);
        Size -= snapshot.Size;
        snapshot.Clear();
    }

    /// <summary>Returns the approximate number of bytes that a list of entries uses.</summary>
    public static long GetSize(IReadOnlyList<WasiDirectoryEntry> entries)
    {
        var size = 0L;
        foreach (var entry in entries)
        {
            size += EntrySize + (entry.Name.Length * (long)sizeof(char));
        }

        return size;
    }
}
