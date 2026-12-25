using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Writes the content of entries to folders, one entry at a time: an entry is appended to the current (solid) folder, or
/// starts a new one when the folder is full or uses other filters. Packed folders of another archive can be copied as-is.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "Abandon releases the output")]
internal sealed class SevenZipFolderWriter
{
    private const int CopyBufferSize = 81920;

    private readonly SevenZipWriterSettings _settings;
    private readonly List<SevenZipFileItem> _currentFiles = [];
    private ISevenZipFolderEncoder? _encoder;
    private SevenZipFilter[] _currentFilters = [];
    private bool _aborted;

    public SevenZipFolderWriter(SevenZipOutputStream output, SevenZipWriterSettings settings)
    {
        Output = output;
        _settings = settings;
    }

    public SevenZipOutputStream Output { get; }

    /// <summary>Gets the folders written so far, in order.</summary>
    public List<SevenZipFolder> Folders { get; } = [];

    /// <summary>Gets the files with content written so far, in the order of the folders.</summary>
    public List<SevenZipFileItem> StreamFiles { get; } = [];

    /// <summary>Gets or sets the length of the content of all the entries when it is known: the length of a solid folder is at most this one.</summary>
    public long? TotalLength { get; set; }

    /// <summary>Gets a value indicating whether the writer is neither aborted nor failed.</summary>
    public bool IsUsable => !_aborted && Output.Failure is null;

    public void ThrowIfUnusable()
    {
        if (_aborted)
            throw new InvalidOperationException("The 7z archive is aborted.");

        if (Output.Failure is { } failure)
            throw new IOException("The 7z archive cannot be written: a previous write failed.", failure);
    }

    /// <summary>Throws the exception of the first failure again.</summary>
    public void ThrowFailure()
    {
        if (Output.Failure is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>Records that the folders cannot be completed, and releases the encoders.</summary>
    public void Fail(Exception exception)
    {
        Output.Fail(exception);
        Abandon();
    }

    public void Abort()
    {
        _aborted = true;
        Fail(new InvalidOperationException("The 7z archive is aborted."));
    }

    /// <summary>Releases the encoders and the output without completing the current folder.</summary>
    public void Abandon()
    {
        if (_encoder is not null)
        {
            // The encoders stop at their first write
            Output.Fail(new InvalidOperationException("The folder is abandoned."));
            _encoder.Abandon();
            _encoder = null;
        }

        Output.Dispose();
    }

    public SevenZipEntryWriteStream OpenEntry(SevenZipFileItem item, long? expectedLength)
    {
        return new SevenZipEntryWriteStream(this, item, expectedLength);
    }

    /// <summary>Called on the first byte of an entry: continues the current folder or starts a new one.</summary>
    internal Stream BeginContent(SevenZipFileItem item, long? expectedLength)
    {
        var filters = _settings.ResolveFilters(item.Name);
        if (_encoder is not null && filters != _currentFilters)
        {
            CloseFolder();
        }

        if (_encoder is null)
        {
            var options = _settings.Options;
            var folderLength = options.Solid && options.SolidFileCount is not 1 ? TotalLength : expectedLength;
            _encoder = _settings.CreateFolderEncoder(Output, filters, folderLength);
            _currentFilters = filters;
        }

        return _encoder.Input;
    }

    /// <summary>Called when an entry is complete.</summary>
    internal async ValueTask EndEntryAsync(SevenZipFileItem item, long length, uint crc, bool async)
    {
        item.Size = length;
        if (length is 0)
        {
            item.HasStream = false;
            item.Crc = null;
            return;
        }

        item.HasStream = true;
        item.Crc = crc;
        _currentFiles.Add(item);

        var options = _settings.Options;
        if (!options.Solid
            || (options.SolidFileCount > 0 && _currentFiles.Count >= options.SolidFileCount)
            || (options.SolidBlockSize > 0 && _encoder!.UnpackedLength >= options.SolidBlockSize))
        {
            await CloseFolderAsync(async).ConfigureAwait(false);
        }
    }

    /// <summary>Flushes the current folder.</summary>
    public async ValueTask CloseFolderAsync(bool async)
    {
        if (_encoder is null)
            return;

        try
        {
            Output.IsDeferred = async;
            try
            {
                CloseFolder();
            }
            finally
            {
                Output.IsDeferred = false;
            }

            await Output.CopyPendingAsync(async, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    private void CloseFolder()
    {
        var encoder = _encoder!;
        _encoder = null;
        AddFolder(encoder.Complete(), _currentFiles);
        _currentFiles.Clear();
    }

    /// <summary>Copies the packed streams of a folder of another archive, whose files are <paramref name="files"/>.</summary>
    public async ValueTask CopyFolderAsync(Stream source, SevenZipFolder folder, IReadOnlyList<SevenZipFileItem> files, bool async)
    {
        await CloseFolderAsync(async).ConfigureAwait(false);
        var offsets = new long[folder.PackSizes.Length];
        var buffer = new byte[CopyBufferSize];
        for (var i = 0; i < offsets.Length; i++)
        {
            offsets[i] = Output.Position;
            source.Position = folder.PackOffsets[i];
            var remaining = folder.PackSizes[i];
            while (remaining > 0)
            {
                var chunk = buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining));
                var read = async ? await source.ReadAsync(chunk).ConfigureAwait(false) : source.Read(chunk.Span);
                if (read is 0)
                    throw new InvalidDataException("The 7z archive is truncated.");

                Output.IsDeferred = async;
                Output.Write(chunk.Span[..read]);
                Output.IsDeferred = false;
                await Output.CopyPendingAsync(async, CancellationToken.None).ConfigureAwait(false);
                remaining -= read;
            }
        }

        var copy = new SevenZipFolder
        {
            Coders = folder.Coders,
            BindPairs = folder.BindPairs,
            PackedStreams = folder.PackedStreams,
            UnpackSizes = folder.UnpackSizes,
            UnpackCrc = folder.UnpackCrc,
            PackOffsets = offsets,
            PackSizes = [.. folder.PackSizes],
        };
        AddFolder(copy, files);
    }

    private void AddFolder(SevenZipFolder folder, IReadOnlyList<SevenZipFileItem> files)
    {
        folder.UnpackStreamCount = files.Count;
        long offset = 0;
        foreach (var file in files)
        {
            file.Folder = folder;
            file.FolderIndex = Folders.Count;
            file.OffsetInFolder = offset;
            offset += file.Size;
            StreamFiles.Add(file);
        }

        Folders.Add(folder);
    }
}
