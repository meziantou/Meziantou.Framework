namespace Meziantou.AspNetCore.Testing;

/// <summary>
/// The request of a navigation got no response: the server refused the connection, or the application threw an exception that
/// no middleware handled (<see cref="Exception.InnerException"/>).
/// </summary>
public sealed class PageNavigationException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="PageNavigationException"/> class.</summary>
    public PageNavigationException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PageNavigationException"/> class.</summary>
    /// <param name="message">The message.</param>
    public PageNavigationException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PageNavigationException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The inner exception.</param>
    public PageNavigationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
