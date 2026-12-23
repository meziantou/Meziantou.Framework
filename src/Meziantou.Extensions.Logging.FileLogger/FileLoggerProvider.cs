using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meziantou.Extensions.Logging;

/// <summary>
/// A logger provider that writes all log messages to a file on disk.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Extensions.Logging.FileLogger.Samples/Examples.cs" ref:region="FileLoggerProvider_Create" ref:dedent="true">
/// using var provider = new FileLoggerProvider(new FileLoggerOptions
/// {
///     Directory = "logs",
///     RollInterval = RollInterval.Daily,
///     MaxRetainedFiles = 7,
/// });
///
/// using var loggerFactory = LoggerFactory.Create(builder =&gt; builder.AddProvider(provider));
/// </code>
/// </example>
[ProviderAlias("File")]
public sealed class FileLoggerProvider : ILoggerProvider, ISupportExternalScope, IAsyncDisposable
{
    private readonly IDisposable? _optionsReloadToken;
    private readonly LogFileWriter? _fileWriter;
    private readonly LogMessageQueue? _queue;
    private readonly Thread? _writerThread;
    private readonly TaskCompletionSource? _writerCompletion;

    private readonly MutableExternalScopeProvider _scopeProvider = new(new LoggerExternalScopeProvider());

    private FileLoggerOptions _options;
    private int _disposed;

    // Only used by the writer thread, and by the disposal once this thread ended
    private bool _writeFailed;

    /// <summary>Gets the path of the file the messages are currently written to, or <see langword="null" /> when the log file could not be created.</summary>
    /// <remarks>The value changes when the log file is rolled.</remarks>
    public string? LogFilePath => _fileWriter?.CurrentFilePath;

    internal TimeProvider TimeProvider { get; }

    internal FileLoggerOptions CurrentOptions => Volatile.Read(ref _options);

    internal IExternalScopeProvider ScopeProvider => _scopeProvider;

    /// <summary>Gets a value indicating whether the messages can be written. When it is <see langword="false" />, they are dropped, so there is no need to format them.</summary>
    internal bool AcceptsMessages => _queue is not null && Volatile.Read(ref _disposed) is 0;

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class that writes to the specified directory.</summary>
    /// <param name="logsDirectory">The directory where log files will be written.</param>
    public FileLoggerProvider(string logsDirectory)
        : this(logsDirectory, TimeProvider.System)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class that writes to the specified directory.</summary>
    /// <param name="logsDirectory">The directory where log files will be written.</param>
    /// <param name="timeProvider">The time provider used to generate the timestamps.</param>
    public FileLoggerProvider(string logsDirectory, TimeProvider timeProvider)
        : this(new FileLoggerOptions { Directory = logsDirectory }, timeProvider)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class with the specified options.</summary>
    /// <param name="options">The options of the provider.</param>
    public FileLoggerProvider(FileLoggerOptions options)
        : this(options, TimeProvider.System)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class with the specified options.</summary>
    /// <param name="options">The options of the provider.</param>
    /// <param name="timeProvider">The time provider used to generate the timestamps.</param>
    public FileLoggerProvider(FileLoggerOptions options, TimeProvider timeProvider)
        : this(options, optionsMonitor: null, timeProvider, wrapStream: null)
    {
    }

    /// <summary>Initializes a new instance whose file streams are wrapped, so the tests can make the writes fail.</summary>
    internal FileLoggerProvider(FileLoggerOptions options, TimeProvider timeProvider, Func<Stream, Stream> wrapStream)
        : this(options, optionsMonitor: null, timeProvider, wrapStream)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class with the specified options.</summary>
    /// <param name="options">The options of the provider.</param>
    public FileLoggerProvider(IOptionsMonitor<FileLoggerOptions> options)
        : this(options, TimeProvider.System)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="FileLoggerProvider"/> class with the specified options.</summary>
    /// <param name="options">The options of the provider.</param>
    /// <param name="timeProvider">The time provider used to generate the timestamps.</param>
    public FileLoggerProvider(IOptionsMonitor<FileLoggerOptions> options, TimeProvider timeProvider)
        : this(GetCurrentValue(options), options, timeProvider, wrapStream: null)
    {
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The application must keep running when the log file cannot be created")]
    private FileLoggerProvider(FileLoggerOptions options, IOptionsMonitor<FileLoggerOptions>? optionsMonitor, TimeProvider timeProvider, Func<Stream, Stream>? wrapStream)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (string.IsNullOrEmpty(options.Directory))
            throw new InvalidOperationException($"The '{nameof(FileLoggerOptions)}.{nameof(FileLoggerOptions.Directory)}' option must be set");
        if (options.GetFormatError() is { } formatError)
            throw new InvalidOperationException(formatError);

        _options = options;
        TimeProvider = timeProvider;
        _optionsReloadToken = optionsMonitor?.OnChange(UpdateOptions);

        try
        {
            _fileWriter = new LogFileWriter(options.Directory, options, timeProvider, ReportWriteFailure, wrapStream);
        }
        catch (Exception ex)
        {
            // If we can't create the log file, warn on stderr and continue without file logging
            FileLoggerWarning.Write($"Could not create a log file in '{options.Directory}': {ex.Message}");
            return;
        }

        _queue = new LogMessageQueue(options.MaxQueueLength, options.QueueFullMode);

        // The messages are written synchronously and the loop blocks while the queue is empty, so it needs a thread of
        // its own: on the thread pool, the loggers blocking in QueueFullMode.Wait could starve it
        _writerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _writerThread = new Thread(ProcessLogQueue)
        {
            IsBackground = true,
            Name = "Meziantou.Extensions.Logging.FileLogger",
        };

        // The thread must not keep the ambient state of the caller, such as Activity.Current
        _writerThread.UnsafeStart();
    }

    private static FileLoggerOptions GetCurrentValue(IOptionsMonitor<FileLoggerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.CurrentValue;
    }

    private void UpdateOptions(FileLoggerOptions options, string? name)
    {
        // The callback is called for the named options too, which configure something else
        if (!string.IsNullOrEmpty(name))
            return;

        // Each message would throw in the application
        if (options.GetFormatError() is { } formatError)
        {
            FileLoggerWarning.Write($"The new options of the file logger are ignored: {formatError}");
            return;
        }

        // The options related to the file itself (directory, file name, rolling) are only read when the provider is created
        Volatile.Write(ref _options, options);
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName)
    {
        return new FileLogger(this, categoryName);
    }

    /// <summary>Sets the external scope provider supplied by the logger factory.</summary>
    /// <param name="scopeProvider">The scope provider the factory uses to track scopes.</param>
    /// <remarks>
    /// Implementing <see cref="ISupportExternalScope"/> is what makes the factory route its scopes
    /// through this provider, including the ones it synthesises from the current activity when
    /// <c>LoggerFactoryOptions.ActivityTrackingOptions</c> is set.
    /// </remarks>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        _scopeProvider.Current = scopeProvider;
    }

    internal void WriteLog(string message, DateTimeOffset timestamp) => _queue?.Add(new LogMessage(message, timestamp));

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "The application must keep running when the log file cannot be written")]
    private void ProcessLogQueue()
    {
        var queue = _queue!;
        var fileWriter = _fileWriter!;
        var lastFlush = TimeProvider.GetTimestamp();
        var pendingFlush = false;
        var reportedDroppedCount = 0L;

        try
        {
            // The files of the previous runs count too. This can be slow, so the application does not wait for it to start
            fileWriter.ApplyRetentionPolicy();

            while (true)
            {
                switch (queue.Take(GetTimeUntilFlush(), out var message, out var flushRequest))
                {
                    case LogQueueItem.Message:
                        // A failure on a single message must not stop the writer. The log file can become writable
                        // again, and the loop still has to drain the queue and complete the flush requests
                        try
                        {
                            pendingFlush |= fileWriter.WriteLine(message.Text, message.Timestamp);

                            // Ensure the messages reach the disk even when the queue is never empty
                            if (pendingFlush && TimeProvider.GetElapsedTime(lastFlush) >= CurrentOptions.FlushInterval)
                            {
                                Flush();
                            }
                        }
                        catch (Exception ex)
                        {
                            // The data of the failed write is lost, do not try to flush it again
                            pendingFlush = false;
                            ReportWriteFailure(ex);
                        }

                        break;

                    case LogQueueItem.FlushRequest:
                        TryFlush();
                        flushRequest!.TrySetResult();
                        break;

                    case LogQueueItem.None:
                        TryFlush();
                        break;

                    case LogQueueItem.Completed:
                        TryFlush();
                        return;
                }
            }
        }
        catch (Exception ex)
        {
            FileLoggerWarning.Write($"Stopped writing to the log file '{fileWriter.CurrentFilePath}': {ex.Message}");
        }
        finally
        {
            // Nothing reads the queue anymore, so release the loggers that wait for room and the pending FlushAsync calls
            queue.Stop();
            _writerCompletion!.TrySetResult();
        }

        TimeSpan GetTimeUntilFlush()
        {
            if (!pendingFlush)
                return Timeout.InfiniteTimeSpan;

            // Make the messages visible to the other processes as soon as the queue is empty. When the messages are
            // compressed, each flush makes the file bigger, so keep the messages for a while to compress them together
            if (!fileWriter.CompressWhileWriting)
                return TimeSpan.Zero;

            var remaining = CurrentOptions.FlushInterval - TimeProvider.GetElapsedTime(lastFlush);
            if (remaining <= TimeSpan.Zero)
                return TimeSpan.Zero;

            return remaining.TotalMilliseconds > int.MaxValue ? TimeSpan.FromMilliseconds(int.MaxValue) : remaining;
        }

        void TryFlush()
        {
            try
            {
                Flush();
            }
            catch (Exception ex)
            {
                pendingFlush = false;
                ReportWriteFailure(ex);
            }
        }

        void Flush()
        {
            // Not for each dropped message, as writing more lines while the queue is full would drop more messages
            var droppedCount = queue.DroppedCount;
            if (droppedCount != reportedDroppedCount && WriteDroppedCount(droppedCount - reportedDroppedCount))
            {
                // When the count cannot be written, it is kept for the next flush
                reportedDroppedCount = droppedCount;
            }

            // The stream buffers the data, so only a flush tells that the file can be written again
            if (fileWriter.Flush())
            {
                _writeFailed = false;
            }

            pendingFlush = false;
            lastFlush = TimeProvider.GetTimestamp();
        }
    }

    /// <summary>Writes an entry that tells that messages are missing.</summary>
    /// <returns><see langword="false" /> when there is no file.</returns>
    private bool WriteDroppedCount(long count)
    {
        var options = CurrentOptions;
        var utcNow = TimeProvider.GetUtcNow();
        KeyValuePair<string, object?>[] state =
        [
            new("DroppedMessageCount", count),
            new("{OriginalFormat}", "{DroppedMessageCount} message(s) dropped because the queue of the file logger was full"),
        ];
        var logEntry = new LogEntry<KeyValuePair<string, object?>[]>(
            LogLevel.Warning,
            options.UseShortCategoryName ? "FileLogger" : "Meziantou.Extensions.Logging.FileLogger",
            eventId: default,
            state,
            exception: null,
            static (state, _) => string.Create(CultureInfo.InvariantCulture, $"{state[0].Value} message(s) dropped because the queue of the file logger was full"));

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            options.GetFormatter().Write(in logEntry, FileLogger.GetEntryTimestamp(utcNow, options, TimeProvider), options, scopeProvider: null, writer);
        }
        catch (Exception ex)
        {
            // A custom formatter failed. The messages that are already written must be flushed anyway
            ReportWriteFailure(ex);
            return true;
        }

        var text = writer.ToString();

        // A custom formatter can skip the entry. The queue can contain messages of the period of the current file, so this
        // entry must not start the next period: the writer never goes back to a previous one
        return text.Length is 0 || _fileWriter!.WriteLine(text, DateTimeOffset.MinValue);
    }

    private void ReportWriteFailure(Exception exception)
    {
        // Report the first failure and the failures that follow a successful write, so a log file
        // that stays unavailable does not flood the standard error stream
        if (!_writeFailed)
        {
            _writeFailed = true;
            FileLoggerWarning.Write($"Could not write to the log file '{_fileWriter?.CurrentFilePath}': {exception.Message}");
        }
    }

    /// <summary>Waits for the pending messages to be written to the log file.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        return _queue is null ? Task.CompletedTask : _queue.RequestFlush().WaitAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is 1)
            return;

        _optionsReloadToken?.Dispose();

        // Signal the writer thread to finish. It writes the messages that are already in the queue
        _queue?.Complete();

        // Wait for the writer thread to finish processing ALL remaining messages
        _writerThread?.Join();

        // This does not throw: a file that cannot be closed properly is reported as a failed write
        _fileWriter?.Dispose();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is 1)
            return;

        _optionsReloadToken?.Dispose();
        _queue?.Complete();

        if (_writerCompletion is not null)
        {
            // Wait for the writer thread to finish processing ALL remaining messages, without blocking
            await _writerCompletion.Task.ConfigureAwait(false);
        }

        _fileWriter?.Dispose();
    }
}
