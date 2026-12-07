namespace Meziantou.Framework.Yaml;

/// <summary>Exception that is thrown when a syntax error is detected on a YAML stream.</summary>
public class SyntaxErrorException : YamlException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SyntaxErrorException"/> class.
    /// </summary>
    public SyntaxErrorException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SyntaxErrorException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    public SyntaxErrorException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SyntaxErrorException"/> class.
    /// </summary>
    public SyntaxErrorException(Mark start, Mark end, string message)
        : base(start, end, message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SyntaxErrorException"/> class.
    /// </summary>
    /// <param name="sourceName">The name of the source of the YAML payload (for example, a file path), or <see langword="null"/>.</param>
    /// <param name="start">The position where the error starts.</param>
    /// <param name="end">The position where the error ends.</param>
    /// <param name="message">The message, without the source name and the position.</param>
    /// <param name="innerException">The exception that caused this exception, or <see langword="null"/>.</param>
    public SyntaxErrorException(string? sourceName, Mark start, Mark end, string message, Exception? innerException)
        : base(sourceName, start, end, message, innerException)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SyntaxErrorException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="inner">The inner.</param>
    public SyntaxErrorException(string message, Exception inner)
        : base(message, inner)
    {
    }

    internal SyntaxErrorException(string? sourceName, string message, Exception? innerException)
        : base(sourceName, message, innerException)
    {
    }
}