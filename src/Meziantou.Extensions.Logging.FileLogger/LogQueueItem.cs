namespace Meziantou.Extensions.Logging;

/// <summary>The kind of item returned by <see cref="LogMessageQueue.Take"/>.</summary>
internal enum LogQueueItem
{
    /// <summary>The queue stayed empty until the timeout.</summary>
    None,

    /// <summary>A message to write.</summary>
    Message,

    /// <summary>A flush request to complete.</summary>
    FlushRequest,

    /// <summary>The queue is completed, and every item was returned.</summary>
    Completed,
}
