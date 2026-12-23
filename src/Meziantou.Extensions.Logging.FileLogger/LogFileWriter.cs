using System.IO.Compression;

namespace Meziantou.Extensions.Logging;

/// <summary>Writes the log messages to a file and handles the log file rolling and retention.</summary>
internal sealed class LogFileWriter : IDisposable
{
    private const int MaxFileNameAttempts = 1000;

    // Do not try to create a new file for every message when the directory stays unavailable
    private static readonly TimeSpan ReopenInterval = TimeSpan.FromSeconds(5);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly FileLoggerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Exception> _reportWriteFailure;
    private readonly Func<Stream, Stream>? _wrapStream;
    private readonly LogFileNames _fileNames;
    private readonly int _newLineByteCount;

    // When the files are compressed once they are rolled, the extension added to the name of the compressed file
    private readonly string? _compressOnRollExtension;

    // Null once a write to a compressed file or a roll failed. WriteLine then tries to create a new file, so a
    // transient failure does not stop the logging for the lifetime of the process
    private FileStream? _fileStream;
    private StreamWriter? _writer;
    private long? _lastFailureTimestamp;
    private bool _canAppend;
    private string? _currentFilePath;
    private DateTime _currentPeriod;

    // The size of the file at the last flush, and an estimate that includes the messages written since then
    private long _flushedFileSize;
    private long _currentFileSize;

    // The rolled file to compress once the next file is created
    private string? _rolledFilePath;

    /// <summary>Gets the path of the file the messages are currently written to.</summary>
    public string? CurrentFilePath => Volatile.Read(ref _currentFilePath);

    /// <summary>Gets a value indicating whether the messages are compressed as they are written. Each flush then ends a compressed block, which makes the file bigger.</summary>
    public bool CompressWhileWriting { get; }

    /// <param name="directory">The directory of the log files.</param>
    /// <param name="options">The options of the provider.</param>
    /// <param name="timeProvider">The clock used to name the first file, and to space out the attempts to create a file.</param>
    /// <param name="reportWriteFailure">Called when messages are lost because a file cannot be closed. The other methods throw.</param>
    /// <param name="wrapStream">Wraps the streams of the files, so the tests can make the writes fail.</param>
    public LogFileWriter(string directory, FileLoggerOptions options, TimeProvider timeProvider, Action<Exception> reportWriteFailure, Func<Stream, Stream>? wrapStream)
    {
        _options = options;
        _timeProvider = timeProvider;
        _reportWriteFailure = reportWriteFailure;
        _wrapStream = wrapStream;
        _newLineByteCount = Environment.NewLine.Length;

        // When the messages are compressed as they are written, the compression extension is part of the file name
        var compressionExtension = GetCompressionExtension(options.Compression);
        CompressWhileWriting = options.Compression is not LogFileCompression.None && options.CompressionMode is LogFileCompressionMode.Continuous;
        _compressOnRollExtension = options.Compression is not LogFileCompression.None && options.CompressionMode is LogFileCompressionMode.OnRoll ? compressionExtension : null;
        _fileNames = new LogFileNames(directory, options, CompressWhileWriting ? compressionExtension : "");

        // Appending to a compressed file would create a file that most tools cannot read entirely
        _canAppend = options.Append && !CompressWhileWriting;
        Open(timeProvider.GetUtcNow());
    }

    /// <summary>Writes a message to the log file.</summary>
    /// <param name="message">The message to write.</param>
    /// <param name="timestamp">The UTC time at which the message was logged. The file is rolled using this time, and not
    /// the current time, so the delay between the moment a message is logged and the moment it is written does not matter.
    /// A message logged before the period of the current file is written to the current file: going back to the previous
    /// period would create a new file for each message that the threads queued out of order.</param>
    /// <returns><see langword="false" /> when the message is dropped because there is no file.</returns>
    public bool WriteLine(string message, DateTimeOffset timestamp)
    {
        var byteCount = Utf8NoBom.GetByteCount(message) + _newLineByteCount;

        if (_writer is not null)
        {
            RollIfNeeded(timestamp, byteCount);
        }
        else
        {
            // A previous write or roll failed. Wait before trying again, so an unavailable directory
            // does not make every message pay for a failed file creation
            if (_lastFailureTimestamp is { } lastFailure && _timeProvider.GetElapsedTime(lastFailure) < ReopenInterval)
                return false;

            OpenNextFile(timestamp);
        }

        // Null when the roll could not create the next file
        if (_writer is not { } writer)
            return false;

        try
        {
            writer.WriteLine(message);
        }
        catch (Exception)
        {
            DiscardCorruptedFile();
            throw;
        }

        // When the messages are compressed, this is an upper bound of the size of the file. The exact size is known when the data is flushed
        _currentFileSize += byteCount;
        return true;
    }

    /// <summary>Writes the buffered messages to the file.</summary>
    /// <returns><see langword="true" /> when data was written to the file.</returns>
    public bool Flush()
    {
        if (_writer is null || _fileStream is null)
            return false;

        try
        {
            _writer.Flush();
        }
        catch (Exception)
        {
            DiscardCorruptedFile();
            throw;
        }

        var previousSize = _flushedFileSize;
        _flushedFileSize = _fileStream.Position;
        _currentFileSize = _flushedFileSize;
        return _flushedFileSize > previousSize;
    }

    public void Dispose()
    {
        // Keep CurrentFilePath, so the path of the last log file can be read after the provider is disposed
        CloseCurrentFile();
    }

    /// <summary>When a write to a compressed file fails, the compressed data has a hole, and nothing can be read after it. The next messages must go to a new file.</summary>
    private void DiscardCorruptedFile()
    {
        // The stream of a text file keeps the data it could not write, and writes it once it is possible
        if (!CompressWhileWriting)
            return;

        // Creating a file can succeed on a full disk, so wait before trying again, as when the file cannot be created
        _lastFailureTimestamp = _timeProvider.GetTimestamp();
        CloseStreams(isCorrupted: true);
    }

    private void CloseCurrentFile()
    {
        try
        {
            Flush();
        }
        catch (Exception ex)
        {
            _reportWriteFailure(ex);
        }

        if (CloseStreams(isCorrupted: false) is { } exception)
        {
            _reportWriteFailure(exception);
        }
    }

    /// <summary>Closes the current file. The fields are always null and the handle is always released afterwards.</summary>
    private Exception? CloseStreams(bool isCorrupted)
    {
        var writer = _writer;
        var fileStream = _fileStream;
        _writer = null;
        _fileStream = null;
        if (writer is null || fileStream is null)
            return null;

        Exception? exception = null;
        try
        {
            // This also writes the end of the compressed data, so it can fail even when the flush succeeded
            writer.Dispose();
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        isCorrupted |= CompressWhileWriting && exception is not null;
        try
        {
            if (isCorrupted)
            {
                // Remove what follows the last successful flush, so everything the file contains can be read
                fileStream.SetLength(_flushedFileSize);
            }
        }
        catch (Exception ex)
        {
            exception ??= ex;
        }

        try
        {
            fileStream.Dispose();

            // Do not leave an empty file for each attempt to write to a full disk
            if (isCorrupted && _flushedFileSize is 0 && _currentFilePath is not null)
            {
                File.Delete(_currentFilePath);
            }
        }
        catch (Exception ex)
        {
            exception ??= ex;
        }

        return exception;
    }

    private void RollIfNeeded(DateTimeOffset timestamp, int byteCount)
    {
        var rollPeriod = _options.RollInterval is not RollInterval.None && _fileNames.GetPeriod(timestamp) > _currentPeriod;
        if (!rollPeriod && !MustRollOnSize(byteCount))
            return;

        // A failure to close the file is reported, and the messages go to the next file anyway
        CloseCurrentFile();
        if (_compressOnRollExtension is not null)
        {
            _rolledFilePath = _currentFilePath;
        }

        OpenNextFile(timestamp);
    }

    private bool MustRollOnSize(int byteCount)
    {
        if (_options.MaxFileSizeInBytes is not { } maxSize)
            return false;

        if (!IsFull())
            return false;

        // The estimate counts the uncompressed size of the messages written since the last flush
        if (CompressWhileWriting && _currentFileSize != _flushedFileSize)
        {
            Flush();
            return IsFull();
        }

        return true;

        // Never roll an empty file, otherwise a message bigger than the limit would roll indefinitely
        bool IsFull() => _currentFileSize > 0 && (_currentFileSize + byteCount) > maxSize;
    }

    /// <summary>Creates the file that follows the previous one, then compresses the previous one and applies the retention policy.</summary>
    private void OpenNextFile(DateTimeOffset timestamp)
    {
        try
        {
            Open(timestamp);
            _lastFailureTimestamp = null;
        }
        catch (Exception)
        {
            // The caller reports the error. Remember when it happened to space out the next attempts
            _lastFailureTimestamp = _timeProvider.GetTimestamp();
            throw;
        }

        if (_rolledFilePath is { } rolledFilePath)
        {
            _rolledFilePath = null;
            Compress(rolledFilePath, rolledFilePath + _compressOnRollExtension);
        }

        ApplyRetentionPolicy();
    }

    private void Open(DateTimeOffset timestamp)
    {
        // When the clock goes back, stay in the period of the previous file, so ordering the files by name orders them chronologically
        var period = _fileNames.GetPeriod(timestamp);
        if (period < _currentPeriod)
        {
            period = _currentPeriod;
        }

        Directory.CreateDirectory(_fileNames.Directory);

        // Start after the last file of the period. A name before it can be free because the retention policy deleted the
        // file, but reusing the name would make the new file look older than the other ones.
        // The compressed files count, as compressing a file on roll frees its name
        var lastIndex = -1;
        var lastFileIsCompressed = false;
        foreach (var file in _fileNames.EnumerateFiles())
        {
            if (file.Period != period || file.Index < lastIndex)
                continue;

            lastFileIsCompressed = file.IsCompressed || (file.Index == lastIndex && lastFileIsCompressed);
            lastIndex = file.Index;
        }

        // Only the first file can be appended to, the next ones are created by a roll and must be new
        var append = _canAppend && lastIndex >= 0 && !lastFileIsCompressed;
        _canAppend = false;
        if (append && TryAppendToFile(_fileNames.GetPath(period, lastIndex), period))
            return;

        Exception? lastException = null;
        for (var index = lastIndex + 1; index <= lastIndex + MaxFileNameAttempts; index++)
        {
            var path = _fileNames.GetPath(period, index);
            if (_compressOnRollExtension is not null && File.Exists(path + _compressOnRollExtension))
                continue;

            try
            {
                SetCurrentFile(new FileStream(path, CreateStreamOptions(FileMode.CreateNew, FileShare.Read | FileShare.Delete)), path, period);
                return;
            }
            catch (Exception ex) when (ex is IOException || (ex is UnauthorizedAccessException && Path.Exists(path)))
            {
                // Another provider created the file, try the next name
                lastException = ex;
            }
        }

        throw lastException ?? new IOException("Cannot create a log file in " + _fileNames.Directory);
    }

    private bool TryAppendToFile(string path, DateTime period)
    {
        FileStream? stream = null;
        try
        {
            if (_options.MaxFileSizeInBytes is { } maxSize && new FileInfo(path).Length >= maxSize)
                return false;

            // On Windows, FileShare.Read prevents 2 providers from writing to the same file
            stream = new FileStream(path, CreateStreamOptions(FileMode.Append, FileShare.Read | FileShare.Delete));
            if (!OperatingSystem.IsWindows() && !UnixFileLock.TryLock(stream.SafeFileHandle))
            {
                stream.Dispose();
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is used by another process, or is read-only
            stream?.Dispose();
            return false;
        }

        SetCurrentFile(stream, path, period);
        if (!EndsWithLineBreak(path))
        {
            // The last message was cut, for instance by a crash. Keep the first new message out of its line
            _writer.WriteLine();
            _currentFileSize += _newLineByteCount;
        }

        return true;
    }

    private static bool EndsWithLineBreak(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            if (stream.Length is 0)
                return true;

            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() is '\n';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may only be writable
            return true;
        }
    }

    [MemberNotNull(nameof(_writer), nameof(_fileStream))]
    private void SetCurrentFile(FileStream stream, string path, DateTime period)
    {
        var target = WrapStream(stream);
        _writer = new StreamWriter(CompressWhileWriting ? CreateCompressionStream(target) : target, Utf8NoBom) { AutoFlush = false };
        _fileStream = stream;
        _flushedFileSize = stream.Length;
        _currentFileSize = _flushedFileSize;
        _currentPeriod = period;
        Volatile.Write(ref _currentFilePath, path);
    }

    private FileStreamOptions CreateStreamOptions(FileMode mode, FileShare share)
    {
        var streamOptions = new FileStreamOptions
        {
            Mode = mode,
            Access = FileAccess.Write,
            Share = share,
        };

        if (CompressWhileWriting)
        {
            // The compression stream has its own buffer. Without a second one, closing the file cannot write corrupted data
            streamOptions.BufferSize = 0;
        }

        // Setting UnixCreateMode throws on Windows, where the value has no meaning
        if (!OperatingSystem.IsWindows() && _options.UnixCreateMode is { } unixCreateMode)
        {
            streamOptions.UnixCreateMode = unixCreateMode;
        }

        return streamOptions;
    }

    private Stream WrapStream(FileStream stream) => _wrapStream?.Invoke(stream) ?? stream;

    private Stream CreateCompressionStream(Stream stream) => _options.Compression switch
    {
        LogFileCompression.GZip => new GZipStream(stream, _options.CompressionLevel, leaveOpen: true),
        LogFileCompression.Brotli => new BrotliStream(stream, _options.CompressionLevel, leaveOpen: true),
#if NET11_0_OR_GREATER
        LogFileCompression.Zstandard => new ZstandardStream(stream, _options.CompressionLevel, leaveOpen: true),
#endif
        _ => stream,
    };

    private static string GetCompressionExtension(LogFileCompression compression) => compression switch
    {
        LogFileCompression.GZip => ".gz",
        LogFileCompression.Brotli => ".br",
#if NET11_0_OR_GREATER
        LogFileCompression.Zstandard => ".zst",
#endif
        _ => "",
    };

    private void Compress(string path, string compressedPath)
    {
        var isPartial = false;
        try
        {
            // CreateNew never overwrites an existing compressed file, for instance one created by another process
            // after the name of the current file was chosen. The uncompressed file is kept instead
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var destination = new FileStream(compressedPath, CreateStreamOptions(FileMode.CreateNew, FileShare.None)))
            {
                isPartial = true;
                using var compressedStream = CreateCompressionStream(WrapStream(destination));
                source.CopyTo(compressedStream);
            }

            isPartial = false;
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the uncompressed file when it cannot be compressed. The start of a compressed file can be read without
            // an error, so a partial one would look complete
            if (isPartial)
            {
                TryDelete(compressedPath);
            }

            FileLoggerWarning.Write($"Could not compress the log file '{path}': {ex.Message}");
        }

        static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Deletes the oldest files, so that at most <see cref="FileLoggerOptions.MaxRetainedFiles"/> files remain.</summary>
    public void ApplyRetentionPolicy()
    {
        if (_options.MaxRetainedFiles is not { } maxRetainedFiles)
            return;

        try
        {
            var files = _fileNames.EnumerateFiles()
                .OrderByDescending(file => file.Period)
                .ThenByDescending(file => file.Index)
                .ThenByDescending(file => file.Path, StringComparer.Ordinal)
                .Skip(maxRetainedFiles);

            foreach (var file in files)
            {
                if (!string.Equals(file.Path, _currentFilePath, StringComparison.Ordinal))
                {
                    DeleteIfUnused(file.Path);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes a file, unless a provider is writing it.</summary>
    private static void DeleteIfUnused(string path)
    {
        try
        {
            // The log files are opened with FileShare.Delete, and Unix deletes the files in use, so File.Delete would delete
            // the current file of another provider. Opening a file fails while it is used in a way that FileShare denies:
            // - On Windows, FileShare.Read denies the other writers.
            // - On Unix, only FileShare.None denies them: it takes an exclusive lock, and .NET keeps a shared lock on the
            //   files it writes. The files that a .NET application is reading are thus kept too.
            // The file is deleted before the handle is released, so nobody can open it in between
            var share = OperatingSystem.IsWindows() ? FileShare.Read | FileShare.Delete : FileShare.None;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, share, bufferSize: 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is in use, or cannot be deleted
        }
    }
}
