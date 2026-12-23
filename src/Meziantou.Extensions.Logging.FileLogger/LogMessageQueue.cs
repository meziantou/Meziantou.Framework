namespace Meziantou.Extensions.Logging;

/// <summary>The bounded queue between the threads that log and the thread that writes the log file.</summary>
/// <remarks>
/// The reader is a dedicated thread, so it can block. The flush requests are not stored with the messages, so they
/// never take the place of a message, whatever the <see cref="FileLoggerQueueFullMode"/>.
/// </remarks>
internal sealed class LogMessageQueue(int capacity, FileLoggerQueueFullMode fullMode)
{
    // The writers wait on this object while the queue is full, and the reader while it is empty. The reader never waits
    // while a message is queued, so a Pulse sent when a message is removed can only wake up a writer
    private readonly object _lock = new();
    private readonly Queue<LogMessage> _messages = new();
    private readonly Queue<FlushRequest> _flushRequests = new();
    private int _waitingWriters;
    private bool _readerIsWaiting;
    private bool _completed;
    private bool _stopped;

    // Number of messages that left the queue, because they were read or dropped
    private long _removedCount;
    private long _droppedCount;

    /// <summary>Gets the number of messages dropped since the queue was created because it was full.</summary>
    public long DroppedCount
    {
        get
        {
            lock (_lock)
            {
                return _droppedCount;
            }
        }
    }

    /// <summary>Adds a message. When the queue is full, waits for room or drops a message, according to the <see cref="FileLoggerQueueFullMode"/>.</summary>
    public void Add(LogMessage message)
    {
        lock (_lock)
        {
            while (!_completed && _messages.Count >= capacity)
            {
                if (fullMode is FileLoggerQueueFullMode.DropWrite)
                {
                    _droppedCount++;
                    return;
                }

                if (fullMode is FileLoggerQueueFullMode.DropOldest)
                {
                    _messages.Dequeue();
                    _removedCount++;
                    _droppedCount++;
                }
                else
                {
                    _waitingWriters++;
                    Monitor.Wait(_lock);
                    _waitingWriters--;
                }
            }

            if (_completed)
                return;

            _messages.Enqueue(message);
            WakeUpReader();
        }
    }

    /// <summary>Requests a flush of the messages added so far.</summary>
    /// <returns>A task that completes once <see cref="Take"/> returned the request and the reader completed it.</returns>
    public Task RequestFlush()
    {
        lock (_lock)
        {
            // The messages added so far are already written, and nothing reads the requests anymore
            if (_stopped)
                return Task.CompletedTask;

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _flushRequests.Enqueue(new FlushRequest(completion, _removedCount + _messages.Count));
            WakeUpReader();
            return completion.Task;
        }
    }

    /// <summary>Takes the next item, waiting for it for at most <paramref name="timeout"/>.</summary>
    /// <remarks>
    /// A flush request is returned once the messages added before it left the queue. The reader must complete it.
    /// The messages and the requests added before <see cref="Complete"/> are returned before <see cref="LogQueueItem.Completed"/>.
    /// </remarks>
    public LogQueueItem Take(TimeSpan timeout, out LogMessage message, out TaskCompletionSource? flushRequest)
    {
        message = default;
        flushRequest = null;
        lock (_lock)
        {
            while (true)
            {
                if (_flushRequests.TryPeek(out var request) && request.Position <= _removedCount)
                {
                    _flushRequests.Dequeue();
                    flushRequest = request.Completion;
                    return LogQueueItem.FlushRequest;
                }

                if (_messages.TryDequeue(out message))
                {
                    _removedCount++;
                    if (_waitingWriters > 0)
                    {
                        Monitor.Pulse(_lock);
                    }

                    return LogQueueItem.Message;
                }

                if (_completed)
                {
                    _stopped = true;
                    return LogQueueItem.Completed;
                }

                if (timeout == TimeSpan.Zero)
                    return LogQueueItem.None;

                _readerIsWaiting = true;
                if (!Monitor.Wait(_lock, timeout))
                {
                    // Check the queue one last time, as an item can be added between the timeout and the end of the wait
                    timeout = TimeSpan.Zero;
                }

                _readerIsWaiting = false;
            }
        }
    }

    /// <summary>Rejects the new messages, and stops the threads that wait for room.</summary>
    public void Complete()
    {
        lock (_lock)
        {
            _completed = true;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Completes the queue when its reader stops, and releases the flush requests that it did not take.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _completed = true;
            _stopped = true;
            Monitor.PulseAll(_lock);
            while (_flushRequests.TryDequeue(out var request))
            {
                request.Completion.TrySetResult();
            }
        }
    }

    private void WakeUpReader()
    {
        // Pulse could wake up a writer instead of the reader. The queue was empty when the reader started to wait, so the
        // writers that did not wake up yet have room too
        if (_readerIsWaiting)
        {
            Monitor.PulseAll(_lock);
        }
    }

    private readonly record struct FlushRequest(TaskCompletionSource Completion, long Position);
}
