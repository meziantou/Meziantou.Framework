using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Templating;

/// <summary>Represents a block in a template.</summary>
public abstract class TemplateBlock
{
    /// <summary>Initializes a new instance of the <see cref="TemplateBlock"/> class.</summary>
    /// <param name="template">The template that contains this block.</param>
    /// <param name="text">The text content of the block.</param>
    /// <param name="index">The index of this block in the template.</param>
    protected TemplateBlock(Template template, string text, int index)
    {
        Template = template ?? throw new ArgumentNullException(nameof(template));
        Text = text ?? throw new ArgumentNullException(nameof(text));
        Index = index;
    }

    /// <summary>Gets the template that contains this block.</summary>
    public Template Template { get; }

    /// <summary>Gets the text content of the block.</summary>
    public string Text { get; }

    /// <summary>Gets the index of this block in the template.</summary>
    public int Index { get; }

    /// <summary>Gets the position where the block starts in the source template.</summary>
    public TextPosition Start => Span.Start;

    /// <summary>Gets the position where the block ends in the source template.</summary>
    public TextPosition End => Span.End;

    /// <summary>Gets or sets the source span of the block in the source template.</summary>
    public TextSpan Span { get; internal set; }

    /// <summary>Builds the C# code for this block.</summary>
    /// <returns>The generated C# code.</returns>
    public abstract string BuildCode();

    /// <summary>Gets a value indicating whether this block writes something to the output. A block that writes nothing removes the line break that follows it when it is alone on its line.</summary>
    public virtual bool WritesOutput => true;

    /// <summary>Gets the part of <see cref="Text"/> that the generated code comes from. By default, <see cref="Text"/> as a whole when the code contains it; otherwise, the code is mapped to the start of the block.</summary>
    /// <param name="code">The code returned by <see cref="BuildCode"/>.</param>
    /// <returns>The mapping, or <see langword="null"/> when the errors of the code cannot come from the template.</returns>
    protected internal virtual CodeMapping? GetCodeMapping(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        // The text is written last, after whatever prefix BuildCode adds (for an expression block, "<output>.Write("). Search
        // backwards so a prefix that happens to contain the text ("<%=__output__%>", say) does not win over the real occurrence.
        var codeOffset = Text.Length is 0 ? -1 : code.LastIndexOf(Text, StringComparison.Ordinal);
        return new CodeMapping(TextOffset: 0, CodeOffset: Math.Max(codeOffset, 0), Text.Length);
    }

    /// <summary>Gets what follows an expression that ends a call. An expression can end with a <c>//</c> comment, which would hide it.</summary>
    /// <param name="expression">The expression, as written in the template.</param>
    protected static string GetEndOfCall(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        return HidesTheEndOfTheLine(expression) ? Environment.NewLine + ");" : ");";
    }

    // The compiler reports a missing token at the end of the call: a useless line break would move the error to the next line
    private static bool HidesTheEndOfTheLine(string expression)
    {
        // Most expressions have no comment, and a URL in a string is not one
        if (!expression.Contains("//", StringComparison.Ordinal))
            return false;

        // Comments are not the only code that ends with the line: directives do too. When nothing hides the parenthesis, it is a token.
        return !SyntaxFactory.ParseTokens("(" + expression + ")")
            .Any(token => token.Kind() is SyntaxKind.CloseParenToken && token.SpanStart == expression.Length + 1);
    }

    protected static string? EscapeVerbatimString(string? s)
    {
        return s?.Replace("\"", "\"\"", StringComparison.Ordinal);
    }
}
