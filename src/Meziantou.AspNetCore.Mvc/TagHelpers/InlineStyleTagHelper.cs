using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Mvc.TagHelpers;

/// <summary>
/// A TagHelper that inlines CSS files into &lt;style&gt; elements to reduce HTTP requests.
/// </summary>
/// <example>
/// <code language="razor" xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../samples/Meziantou.AspNetCore.Mvc.Samples/Views/Examples/InlineStyle.cshtml">
/// &lt;inline-style href="site.css" /&gt;
/// @* Rendered as &lt;style&gt;/* content of wwwroot/site.css */&lt;/style&gt; *@
/// </code>
/// </example>
/// <remarks>
/// This TagHelper is particularly useful for critical CSS optimization, where you want to inline
/// above-the-fold styles to improve initial page render performance. The CSS content is cached
/// in memory and automatically invalidated when the source file changes.
/// The URLs of the file are not modified, so the browser resolves the relative ones against the address of the page and not
/// of the file: use absolute paths, such as <c>url(/css/images/logo.png)</c>, in the files to inline.
/// </remarks>
public sealed class InlineStyleTagHelper : InlineTagHelper
{
    /// <summary>Gets or sets the path to the CSS file relative to the web root. It can start with <c>~/</c>.</summary>
    [HtmlAttributeName("href")]
    public string? Href { get; set; }

    /// <summary>Initializes a new instance of the <see cref="InlineStyleTagHelper"/> class.</summary>
    /// <param name="webHostEnvironment">The web host environment for accessing web root files.</param>
    /// <param name="cache">The memory cache for storing file contents.</param>
    /// <param name="logger">The logger used to report missing files.</param>
    public InlineStyleTagHelper(IWebHostEnvironment webHostEnvironment, IMemoryCache cache, ILogger<InlineStyleTagHelper> logger)
        : base(webHostEnvironment, cache, logger)
    {
    }

    /// <summary>Processes the tag helper by converting the external CSS reference to an inline &lt;style&gt; element.</summary>
    /// <param name="context">Contains information about the current tag.</param>
    /// <param name="output">A stateful HTML element used to generate an HTML tag.</param>
    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var fileContent = await GetFileContentAsync(Href);
        if (fileContent is null)
        {
            output.SuppressOutput();
            return;
        }

        output.TagName = "style";
        output.Attributes.RemoveAll("href");
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Content.AppendHtml(EscapeClosingTag(fileContent, "style"));
    }
}
