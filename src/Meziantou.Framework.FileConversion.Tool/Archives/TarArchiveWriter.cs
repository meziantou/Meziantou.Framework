using System.Buffers;
using System.Formats.Tar;
using System.IO.Compression;
using Meziantou.Framework.Compression;

namespace Meziantou.Framework.FileConversionTool.Archives;

internal sealed class TarArchiveWriter : ArchiveWriter
{
    // The content of an entry whose stream is not seekable is buffered: in memory up to this length, in a temporary file above
    private const int MaxMemoryBufferLength = 16 * 1024 * 1024;

    private readonly Stream? _compressionStream;
    private readonly TarWriter _writer;

    public TarArchiveWriter(Stream stream, ArchiveType archiveType, ConversionSettings settings)
    {
        var level = settings.ArchiveCompressionLevel ?? CompressionLevel.Optimal;
        _compressionStream = archiveType switch
        {
            ArchiveType.Tar => null,
            ArchiveType.TarGzip => new GZipStream(stream, level, leaveOpen: true),
            ArchiveType.TarBzip2 => new BZip2Stream(stream, level, leaveOpen: true),
            ArchiveType.TarXz => new XzStream(stream, level, leaveOpen: true),
            ArchiveType.TarLzma => new LzmaStream(stream, level, leaveOpen: true),
            ArchiveType.TarLzip => new LZipStream(stream, level, leaveOpen: true),
            _ => throw new ArgumentOutOfRangeException(nameof(archiveType), archiveType, "The archive format cannot be written"),
        };

        _writer = new TarWriter(_compressionStream ?? stream, TarEntryFormat.Pax, leaveOpen: true);
    }

    public override void AddDirectory(string name, DateTimeOffset? lastWriteTime, UnixFileMode? unixFileMode)
    {
        var entry = CreateEntry(TarEntryType.Directory, name + "/", lastWriteTime);
        if (unixFileMode is { } mode)
        {
            entry.Mode = mode;
        }

        _writer.WriteEntry(entry);
    }

    protected override void AddFile(string name, Stream content, DateTimeOffset? lastWriteTime, UnixFileMode? unixFileMode)
    {
        var entry = CreateEntry(TarEntryType.RegularFile, name, lastWriteTime);
        if (unixFileMode is { } mode)
        {
            entry.Mode = mode;
        }

        // The header of an entry holds the length of its content, so the content must be seekable
        if (content.CanSeek)
        {
            entry.DataStream = content;
            _writer.WriteEntry(entry);
            return;
        }

        using var memory = new MemoryStream();
        if (TryCopyToMemory(content, memory))
        {
            memory.Position = 0;
            entry.DataStream = memory;
            _writer.WriteEntry(entry);
            return;
        }

        // The content is too long to be kept in memory: the part that is already read, then the rest
        var temporaryPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var file = TemporaryFiles.Create(temporaryPath, () => new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete, bufferSize: 81920, FileOptions.DeleteOnClose));
            memory.WriteTo(file);
            memory.SetLength(0);
            memory.Capacity = 0;
            content.CopyTo(file);
            file.Position = 0;
            entry.DataStream = file;
            _writer.WriteEntry(entry);
        }
        finally
        {
            TemporaryFiles.Remove(temporaryPath);
        }
    }

    /// <summary>Copies a stream to memory, and returns false when it is longer than <see cref="MaxMemoryBufferLength"/>: the start of the content is copied then. The length an archive declares is not trusted.</summary>
    private static bool TryCopyToMemory(Stream content, MemoryStream memory)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = content.Read(buffer)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > MaxMemoryBufferLength)
                    return false;
            }

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public override bool AddSymbolicLink(string name, string target, DateTimeOffset? lastWriteTime)
    {
        if (!CanStore(target))
            return false;

        var entry = CreateEntry(TarEntryType.SymbolicLink, name, lastWriteTime);
        entry.LinkName = target;
        _writer.WriteEntry(entry);
        return true;
    }

    public override bool AddHardLink(string name, string target, DateTimeOffset? lastWriteTime)
    {
        if (!CanStore(target))
            return false;

        var entry = CreateEntry(TarEntryType.HardLink, name, lastWriteTime);
        entry.LinkName = target;
        _writer.WriteEntry(entry);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _writer.Dispose();
            _compressionStream?.Dispose();
        }
    }

    private static PaxTarEntry CreateEntry(TarEntryType entryType, string name, DateTimeOffset? lastWriteTime)
    {
        if (!CanStore(name))
            throw new ArgumentException($"The name '{name.Replace('\0', '\uFFFD').Replace('\n', '\uFFFD')}' cannot be stored in a tar archive: it contains a null character or a line feed", nameof(name));

        var entry = new PaxTarEntry(entryType, name);
        if (lastWriteTime is { } time)
        {
            entry.ModificationTime = time;
        }

        return entry;
    }

    /// <summary>
    /// Gets whether a name or a link target can be stored in the records of a pax header: the readers reject a null
    /// character, and a line feed, which ends a record for .NET (fuzz regression: a file name with a line feed).
    /// </summary>
    private static bool CanStore(string value) => value.AsSpan().IndexOfAny('\0', '\n') < 0;
}
