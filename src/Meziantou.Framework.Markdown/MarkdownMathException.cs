namespace Meziantou.Framework.Markdown;

/// <summary>The exception thrown when a formula has LaTeX that is not supported, with <see cref="MarkdownMathRendering.MathMLStrict"/>.</summary>
public sealed class MarkdownMathException : FormatException
{
    /// <summary>Initializes a new instance of the <see cref="MarkdownMathException"/> class.</summary>
    public MarkdownMathException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MarkdownMathException"/> class with a message.</summary>
    public MarkdownMathException(string? message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MarkdownMathException"/> class with a message and the exception that caused it.</summary>
    public MarkdownMathException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal MarkdownMathException(string message, string math, int mathPosition, TextSpan formulaSpan, Exception? innerException = null)
        : base(message, innerException)
    {
        Math = math;
        MathPosition = mathPosition;
        FormulaSpan = formulaSpan;
    }

    /// <summary>Gets the LaTeX of the formula.</summary>
    public string? Math { get; }

    /// <summary>Gets the position in <see cref="Math"/> of the LaTeX that is not supported.</summary>
    public int MathPosition { get; }

    /// <summary>Gets the span of the formula in the text of the document.</summary>
    public TextSpan FormulaSpan { get; }
}
