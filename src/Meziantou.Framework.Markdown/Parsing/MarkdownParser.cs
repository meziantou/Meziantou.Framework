using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Markdown.Parsing;

internal static class MarkdownParser
{
    public static GreenNode Parse(string text, MarkdownParseOptions options, CellContext? cell = null, DocumentDefinitions? definitions = null)
    {
        using var elements = new TreeBuffer(Math.Max(256, text.Length / 8));
        BlockParser.Parse(text, options, elements, cell, definitions);
        return GreenBuilder.Build(text, elements, options.SyntaxExtensionSet?.Extensions);
    }
}
