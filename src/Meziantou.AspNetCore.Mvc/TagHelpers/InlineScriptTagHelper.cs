using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Mvc.TagHelpers;

/// <summary>
/// A TagHelper that inlines JavaScript files into &lt;script&gt; elements to reduce HTTP requests.
/// </summary>
/// <example>
/// <code language="razor" xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../samples/Meziantou.AspNetCore.Mvc.Samples/Views/Examples/InlineScript.cshtml">
/// &lt;inline-script src="app.js" /&gt;
/// @* Rendered as &lt;script&gt;/* content of wwwroot/app.js */&lt;/script&gt; *@
/// </code>
/// </example>
/// <remarks>
/// This TagHelper is useful for embedding small, critical JavaScript files directly in HTML
/// to eliminate additional HTTP requests and improve initial page load performance.
/// The script content is cached in memory and automatically invalidated when the source file changes.
/// The sequences of the file that would prevent the element from closing at its end are escaped.
/// </remarks>
public sealed class InlineScriptTagHelper : InlineTagHelper
{
    /// <summary>Gets or sets the path to the JavaScript file relative to the web root. It can start with <c>~/</c>.</summary>
    [HtmlAttributeName("src")]
    public string? Src { get; set; }

    /// <summary>Initializes a new instance of the <see cref="InlineScriptTagHelper"/> class.</summary>
    /// <param name="webHostEnvironment">The web host environment for accessing web root files.</param>
    /// <param name="cache">The memory cache for storing file contents.</param>
    /// <param name="logger">The logger used to report missing files.</param>
    public InlineScriptTagHelper(IWebHostEnvironment webHostEnvironment, IMemoryCache cache, ILogger<InlineScriptTagHelper> logger)
        : base(webHostEnvironment, cache, logger)
    {
    }

    /// <summary>Processes the tag helper by converting the external script reference to an inline &lt;script&gt; element.</summary>
    /// <param name="context">Contains information about the current tag.</param>
    /// <param name="output">A stateful HTML element used to generate an HTML tag.</param>
    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var fileContent = await GetFileContentAsync(Src);
        if (fileContent is null)
        {
            output.SuppressOutput();
            return;
        }

        output.TagName = "script";
        output.Attributes.RemoveAll("src");
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Content.AppendHtml(EscapeScript(fileContent));
    }
}
