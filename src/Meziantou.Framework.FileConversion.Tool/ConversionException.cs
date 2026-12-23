namespace Meziantou.Framework.FileConversionTool;

/// <summary>An error of the conversion, reported to the user without a stack trace.</summary>
internal sealed class ConversionException : Exception
{
    public ConversionException()
    {
    }

    public ConversionException(string message)
        : base(message)
    {
    }

    public ConversionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets a value indicating whether the error is one of the command line, rather than one of an input: the next inputs are not converted.</summary>
    public bool IsFatal { get; init; }

    /// <summary>Gets a value indicating whether the message names the input the error comes from.</summary>
    public bool NamesInput { get; init; }
}
