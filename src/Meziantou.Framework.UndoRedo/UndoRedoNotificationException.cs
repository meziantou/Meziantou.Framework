namespace Meziantou.Framework.UndoRedo;

/// <summary>
/// Thrown when a <see cref="UndoRedoManager.HistoryChanged"/> or <see cref="UndoRedoManager.PropertyChanged"/> handler
/// fails. The operation that raised the notification (recording, undoing, redoing, clearing, committing or rolling back)
/// has already completed successfully, so the caller must not retry it; only the notification failed.
/// </summary>
/// <remarks>
/// <see cref="UndoRedoManager.CreateTransaction"/> is the exception: the transaction is not opened, as the caller does not
/// receive it. When several handlers fail during an operation, the inner exception is the first failure.
/// </remarks>
public sealed class UndoRedoNotificationException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="UndoRedoNotificationException"/> class.</summary>
    public UndoRedoNotificationException()
        : base("A HistoryChanged or PropertyChanged handler threw an exception. The undo/redo operation itself completed successfully.")
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UndoRedoNotificationException"/> class.</summary>
    /// <param name="message">The message that describes the error.</param>
    public UndoRedoNotificationException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="UndoRedoNotificationException"/> class.</summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception thrown by the handler.</param>
    public UndoRedoNotificationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
