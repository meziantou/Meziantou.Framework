using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// The bytes and the entries that the modules add to the directory of a <see cref="WasiHostFileSystem"/>, with their limits
/// (<see cref="WasiHostFileSystem.MaxSize"/>, <see cref="WasiHostFileSystem.MaxEntryCount"/>). The numbers are negative when
/// the modules deleted more than they added.
/// </summary>
internal sealed class HostQuota(long maxSize, int maxEntryCount)
{
    private readonly Dictionary<ulong, OpenFileState> _openFiles = [];
    private long _size;
    private long _entryCount;

    /// <summary>Held while the size of a file is read and changed, so that two streams of a file do not count the same bytes twice.</summary>
    public Lock Lock { get; } = new();

    public long Size
    {
        get
        {
            lock (Lock)
            {
                return _size;
            }
        }
    }

    public long EntryCount
    {
        get
        {
            lock (Lock)
            {
                return _entryCount;
            }
        }
    }

    /// <summary>Counts a new entry and its bytes, or fails with <see cref="WasiErrno.NoSpace"/>.</summary>
    public void AddEntry(long bytes)
    {
        lock (Lock)
        {
            if (_entryCount >= maxEntryCount)
                throw new WasiException(WasiErrno.NoSpace);

            AddBytes(bytes);
            _entryCount++;
        }
    }

    /// <summary>Gives back an entry and its bytes.</summary>
    public void RemoveEntry(long bytes)
    {
        lock (Lock)
        {
            _entryCount--;
            _size -= bytes;
        }
    }

    /// <summary>Counts the bytes that a file gains, or gives back those that it loses when the number is negative.</summary>
    public void AddBytes(long bytes)
    {
        lock (Lock)
        {
            if (bytes > 0 && bytes > maxSize - _size)
                throw new WasiException(WasiErrno.NoSpace);

            _size += bytes;
        }
    }

    /// <summary>
    /// Gives back an entry that was deleted or replaced, and the bytes of its file when it was the last hard link: at once,
    /// or when the last stream of the file is closed, as the file uses the disk until then.
    /// </summary>
    /// <param name="stat">The status of the entry before it was deleted.</param>
    /// <param name="reportsLinks">Whether the number of links of the status is known: else the bytes are never given back, as another link can use them.</param>
    public void RemoveDeletedFile(WasiFileStat? stat, bool reportsLinks)
    {
        lock (Lock)
        {
            _entryCount--;
            if (stat is not { LinkCount: <= 1, Type: not WasiFileType.Directory } file || !reportsLinks)
                return;

            ref var open = ref CollectionsMarshal.GetValueRefOrNullRef(_openFiles, file.Inode);
            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref open))
            {
                _size -= (long)file.Size;
            }
            else
            {
                open.IsDeleted = true;
            }
        }
    }

    /// <summary>Opens a file, whose stream counts the bytes that it adds.</summary>
    public QuotaFileStream OpenFile(HostFileSystemBackend backend, HostDirectory directory, string name, FileMode mode, FileAccess access)
    {
        lock (Lock)
        {
            var existing = backend.GetStat(directory, name);
            var creates = existing is null && mode is not (FileMode.Open or FileMode.Truncate);
            if (creates)
            {
                AddEntry(0);
            }

            FileStream stream;
            try
            {
                stream = (FileStream)backend.OpenFile(directory, name, mode, access);
            }
            catch
            {
                if (creates)
                {
                    RemoveEntry(0);
                }

                throw;
            }

            try
            {
                if (mode is FileMode.Create or FileMode.Truncate && existing is { } truncated)
                {
                    AddBytes(-(long)truncated.Size);
                }

                var inode = (backend.GetStat(stream) ?? backend.GetStat(directory, name))?.Inode ?? 0;
                CollectionsMarshal.GetValueRefOrAddDefault(_openFiles, inode, out _).Count++;
                return new QuotaFileStream(stream, this, inode);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }

    /// <summary>Closes a file that <see cref="OpenFile"/> opened, and gives back its bytes when it was deleted.</summary>
    public void CloseFile(FileStream stream, ulong inode)
    {
        lock (Lock)
        {
            try
            {
                ref var open = ref CollectionsMarshal.GetValueRefOrNullRef(_openFiles, inode);
                if (--open.Count > 0)
                    return;

                if (open.IsDeleted)
                {
                    _size -= stream.Length;
                }

                _openFiles.Remove(inode);
            }
            finally
            {
                stream.Dispose();
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct OpenFileState
    {
        /// <summary>The number of streams of the file.</summary>
        public int Count;

        /// <summary>Whether the last link of the file was deleted.</summary>
        public bool IsDeleted;
    }
}

/// <summary>A file of the disk whose growth counts in a <see cref="HostQuota"/>.</summary>
internal sealed class QuotaFileStream(FileStream stream, HostQuota quota, ulong inode) : Stream
{
    private bool _disposed;

    public FileStream InnerStream => stream;

    public override bool CanRead => stream.CanRead;

    public override bool CanSeek => stream.CanSeek;

    public override bool CanWrite => stream.CanWrite;

    public override long Length => stream.Length;

    public override long Position
    {
        get => stream.Position;
        set => stream.Position = value;
    }

    public override void Flush() => stream.Flush();

    public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) => stream.Read(buffer);

    public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.IsEmpty)
            return;

        lock (quota.Lock)
        {
            var length = stream.Length;
            var position = stream.Position;
            if (position > long.MaxValue - buffer.Length)
                throw new WasiException(WasiErrno.FileTooLarge);

            var growth = Math.Max(0, position + buffer.Length - length);
            quota.AddBytes(growth);
            try
            {
                stream.Write(buffer);
            }
            catch
            {
                // The file can hold a part of the bytes
                quota.AddBytes(stream.Length - length - growth);
                throw;
            }
        }
    }

    public override void SetLength(long value)
    {
        lock (quota.Lock)
        {
            var growth = value - stream.Length;
            if (growth > 0)
            {
                quota.AddBytes(growth);
            }

            try
            {
                stream.SetLength(value);
            }
            catch when (growth > 0)
            {
                quota.AddBytes(-growth);
                throw;
            }

            if (growth < 0)
            {
                quota.AddBytes(growth);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            quota.CloseFile(stream, inode);
        }

        base.Dispose(disposing);
    }
}
