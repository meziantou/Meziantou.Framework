using System.Net;

namespace Meziantou.Framework.Templating;

/// <summary>Represents a code block in an HTML email template that supports HTML encoding, URL encoding, sections, and content identifiers.</summary>
/// <example>
/// <code>
/// // HTML encoding: {{#html value}}
/// // URL encoding: {{#url value}}
/// // Attribute encoding: {{#attr value}}
/// // Complete URL in an attribute: {{#href value}}
/// // Content identifier: {{cid image.png}}
/// </code>
/// </example>
public class HtmlEmailCodeBlock : CodeBlock
{
    private const string HtmlEncodePrefixString = "#html ";
    private const string HtmlAttributeEncodePrefixString = "#attr ";
    private const string UrlEncodePrefixString = "#url ";
    private const string HrefPrefixString = "#href ";
    private const string HtmlEncodedCodePrefixString = "html ";
    private const string CidPrefixString = "cid ";

    public HtmlEmailCodeBlock(Template template, string text, int index)
        : base(template, text, index)
    {
    }

    /// <summary>Decodes HTML-encoded text.</summary>
    [return: NotNullIfNotNull(parameterName: nameof(html))]
    protected virtual string? HtmlDecode(string? html)
    {
        if (html is null)
            return null;

        return WebUtility.HtmlDecode(html);
    }

    /// <inheritdoc/>
    /// <remarks><see langword="true"/> for the <c>#html</c>, <c>#attr</c>, <c>#url</c>, <c>#href</c>, <c>#</c> and <c>cid</c> blocks, which write a value.</remarks>
    public override bool WritesOutput => ParseSyntax().Kind is SyntaxKind.Expression or SyntaxKind.ContentIdentifier || base.WritesOutput;

    /// <summary>Builds the C# code for this code block by parsing HTML-specific directives.</summary>
    public override string BuildCode()
    {
        var syntax = ParseSyntax();
        var content = Text.Substring(syntax.Offset, syntax.Length);
        return syntax.Kind switch
        {
            SyntaxKind.EncodedStatement => HtmlDecode(content),
            SyntaxKind.ContentIdentifier => GetCall(syntax.MethodName) + "@\"" + EscapeVerbatimString(content) + "\");",
            SyntaxKind.Expression => GetCall(syntax.MethodName) + content + GetEndOfCall(content),
            _ => base.BuildCode(),
        };
    }

    protected override CodeMapping? GetCodeMapping(string code)
    {
        var syntax = ParseSyntax();
        return syntax.Kind switch
        {
            SyntaxKind.Expression => new CodeMapping(syntax.Offset, GetCall(syntax.MethodName).Length, syntax.Length),

            // The code is not a copy of the template: the columns after the first decoded character are approximate
            SyntaxKind.EncodedStatement or SyntaxKind.ContentIdentifier => new CodeMapping(syntax.Offset, CodeOffset: 0, syntax.Length),
            _ => base.GetCodeMapping(code),
        };
    }

    private string GetCall(string methodName) => Template.OutputParameterName + "." + methodName + "(";

    private Syntax ParseSyntax()
    {
        var end = Text.AsSpan().TrimEnd().Length;
        var start = end - Text.AsSpan(0, end).TrimStart().Length;
        return TryParse(HtmlEncodedCodePrefixString, SyntaxKind.EncodedStatement)
            ?? TryParse(HtmlEncodePrefixString, SyntaxKind.Expression, nameof(HtmlEmailOutput.WriteHtmlEncode))
            ?? TryParse(HtmlAttributeEncodePrefixString, SyntaxKind.Expression, nameof(HtmlEmailOutput.WriteHtmlAttributeEncode))
            ?? TryParse(UrlEncodePrefixString, SyntaxKind.Expression, nameof(HtmlEmailOutput.WriteUrlEncode))
            ?? TryParse(HrefPrefixString, SyntaxKind.Expression, nameof(HtmlEmailOutput.WriteHref))
            ?? TryParse(CidPrefixString, SyntaxKind.ContentIdentifier, nameof(HtmlEmailOutput.WriteContentIdentifier))
            ?? TryParse("#", SyntaxKind.Expression, nameof(HtmlEmailOutput.Write))
            ?? new Syntax(SyntaxKind.Statement, 0, Text.Length, MethodName: "");

        Syntax? TryParse(string prefix, SyntaxKind kind, string methodName = "")
        {
            if (!Text.AsSpan(start..end).StartsWith(prefix, StringComparison.Ordinal))
                return null;

            var length = Text.AsSpan((start + prefix.Length)..end).TrimStart().Length;
            return new Syntax(kind, end - length, length, methodName);
        }
    }

    private enum SyntaxKind
    {
        Statement,
        EncodedStatement,
        Expression,
        ContentIdentifier,
    }

    /// <summary>The kind of the block, and the position in its text of what follows the keyword.</summary>
    private readonly record struct Syntax(SyntaxKind Kind, int Offset, int Length, string MethodName);
}
