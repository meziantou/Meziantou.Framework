using Meziantou.Framework.Markdown.Parsing;

namespace Meziantou.Framework.Markdown.Tests;

/// <summary>
/// Renders a document with every implementation of the HTML renderer, and asserts that they write the same HTML:
/// <see cref="MarkdownGreenHtmlRenderer"/>, which <see cref="MarkdownHtmlRenderer"/> uses, without a node renderer and with one that
/// writes no node, and <see cref="MarkdownDirectHtmlRenderer"/>, which <see cref="MarkdownConverter"/> uses when it can. The tests render with this class instead of calling the renderers, except
/// the ones that measure the time, the memory or the stack of a rendering.
/// </summary>
internal static class AllHtmlRenderers
{
    private static readonly MarkdownParseOptions[] ParseOptions =
    [
        MarkdownParseOptions.Default,
        MarkdownParseOptions.GitHubFlavored,
        new() { Extensions = MarkdownExtensions.Advanced },
        new() { Extensions = MarkdownExtensions.Advanced | MarkdownExtensions.Emoji | MarkdownExtensions.SmartyPants | MarkdownExtensions.MediaLinks | MarkdownExtensions.HardLineBreaks | MarkdownExtensions.TagFilter | MarkdownExtensions.YamlFrontMatter, DisableHtml = true },
        new()
        {
            Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.TaskLists | MarkdownExtensions.EmphasisExtras,
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false, UseHeaderForColumnCount = true, InferColumnWidthsFromSeparator = true },
            AutoIdentifierOptions = MarkdownAutoIdentifierOptions.GitHub | MarkdownAutoIdentifierOptions.AutoLink,
        },
    ];

    private static readonly MarkdownHtmlRendererOptions[] RendererOptions =
    [
        MarkdownHtmlRendererOptions.Default,
        new() { BaseUrl = new Uri("https://example.com/a/"), LinkRewriter = static url => url + "#x", LinkRel = "nofollow", IdPrefix = "u-", EscapeNonAsciiUrlCharacters = false },
        new() { AllowedUrlSchemes = ["https", "mailto"] },
    ];

    /// <summary>Returns the HTML of a tree. The tree can be an edited one.</summary>
    public static string ToHtml(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions? options = null)
    {
        var html = MarkdownHtmlRenderer.ToHtml(tree, options);

        // A node renderer can count its calls
        if (options is null || options.NodeRenderers.IsEmpty)
        {
            Assert.Equal(ToHtmlWithNodeRenderer(tree, options), html, "A node renderer that writes no node changes the HTML");
            Assert.Equal(MarkdownPlainTextRenderer.ToPlainText(tree, WithNodeRenderer(options)), MarkdownPlainTextRenderer.ToPlainText(tree, options), "A node renderer that writes no node changes the plain text");

            // The converter reads a text, and the tree of an edit can differ from the tree of its text
            _ = ToHtml(tree.GetRoot().ToFullString(), tree.Options, options);
        }

        return html;
    }

    /// <summary>Returns the HTML of a text.</summary>
    public static string ToHtml(string markdown, MarkdownParseOptions? parseOptions = null, MarkdownHtmlRendererOptions? options = null)
    {
        var html = MarkdownConverter.ToHtml(markdown, parseOptions, options);
        if (options is null || options.NodeRenderers.IsEmpty)
        {
            var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
            Assert.Equal(MarkdownHtmlRenderer.ToHtml(tree, options), html, "The direct renderer differs from the renderer of the green nodes");
            Assert.Equal(ToHtmlWithNodeRenderer(tree, options), html, "A node renderer that writes no node changes the HTML");
        }

        return html;
    }

    /// <summary>Asserts that the renderers write the same HTML for a text, with sets of extensions and of options other than the ones the text is written for.</summary>
    public static void AssertSameHtmlWithOtherOptions(string markdown)
    {
        foreach (var parseOptions in ParseOptions)
        {
            foreach (var options in RendererOptions)
            {
                _ = ToHtml(markdown, parseOptions, options);
            }
        }
    }

    /// <summary>Asserts that the direct renderer writes a text, instead of falling back to the renderer of the green nodes.</summary>
    public static void AssertUsesTheDirectRenderer(string markdown, MarkdownParseOptions parseOptions) => Assert.True(UsesTheDirectRenderer(markdown, parseOptions));

    /// <summary>Returns whether the direct renderer writes a text, instead of falling back to the renderer of the green nodes.</summary>
    public static bool UsesTheDirectRenderer(string markdown, MarkdownParseOptions parseOptions)
    {
        var options = MarkdownHtmlRendererOptions.Default;
        if (!MarkdownDirectHtmlRenderer.CanAttempt(parseOptions, options))
        {
            return false;
        }

        using var elements = new TreeBuffer(256);
        BlockParser.Parse(markdown, parseOptions, elements);
        return MarkdownDirectHtmlRenderer.CanRender(elements, options);
    }

    /// <summary>Returns the HTML of a tree, whose nodes are offered to a node renderer that writes none of them.</summary>
    public static string ToHtmlWithNodeRenderer(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions? options = null) => MarkdownHtmlRenderer.ToHtml(tree, WithNodeRenderer(options));

    private static MarkdownHtmlRendererOptions WithNodeRenderer(MarkdownHtmlRendererOptions? options) => (options ?? MarkdownHtmlRendererOptions.Default) with { NodeRenderers = [new DecliningNodeRenderer()] };

    private sealed class DecliningNodeRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer) => false;
    }
}
