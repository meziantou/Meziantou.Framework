using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Meziantou.AspNetCore.Mvc.TagHelpers;

/// <summary>A TagHelper that defers rendering of content until after the page has loaded, improving perceived performance.</summary>
/// <example>
/// <code language="razor" xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../samples/Meziantou.AspNetCore.Mvc.Samples/Views/Examples/RenderOnPageLoad.cshtml">
/// @* Defer loading of non-critical stylesheet *@
/// &lt;render-on-page-load&gt;
///     &lt;link rel="stylesheet" href="/css/non-critical.css" /&gt;
/// &lt;/render-on-page-load&gt;
///
/// @* Defer loading with custom ID *@
/// &lt;render-on-page-load id="analytics-scripts"&gt;
///     &lt;script src="/js/analytics.js"&gt;&lt;/script&gt;
/// &lt;/render-on-page-load&gt;
/// </code>
/// </example>
/// <remarks>
/// This TagHelper wraps content in a &lt;noscript&gt; element and injects JavaScript that renders
/// the content after the page loads. This technique is particularly useful for non-critical resources
/// like analytics scripts or supplementary stylesheets that shouldn't block initial page rendering.
/// The scripts of the content run after the page loads, in the order of the document: a script waits for the external scripts
/// that precede it, unless they have the <c>async</c> attribute.
/// For more details, see <see href="https://www.meziantou.net/loading-stylesheets-asynchronously-using-a-taghelper-in-asp-net-core.htm"/>.
/// </remarks>
[HtmlTargetElement("render-on-page-load")]
public sealed class RenderOnPageLoadTagHelper : TagHelper
{
    // The script locates its own element through document.currentScript instead of an id, so no value is
    // ever interpolated into it. Interpolating the id allowed script injection when it came from user data.
    // The work is scheduled on the load event rather than requestAnimationFrame: rAF callbacks do not run
    // while the document is hidden, so a page opened in a background tab never rendered its deferred content.
    // The parser never runs the scripts of innerHTML, so each one is replaced with a new element, one after the other. The script
    // elements that do not run (data blocks, nomodule) have no load event: waiting for it would block the next scripts.
    private const string Script =
        "(function(){" +
        "var e=document.currentScript.previousElementSibling;" +
        "function r(){" +
        "var n=document.createElement('div');n.innerHTML=e.textContent;document.body.appendChild(n);e.parentElement.removeChild(e);" +
        "var s=Array.from(n.querySelectorAll('script'));" +
        "function x(){" +
        "var o;while(o=s.shift()){" +
        "if(!n.contains(o)||!(o instanceof HTMLScriptElement))continue;" +
        "var c=document.createElement('script'),l=o.getAttribute('language'),t=o.getAttribute('type');" +
        "for(var a of o.attributes)c.setAttribute(a.name,a.value);" +
        // The browsers hide the nonce attribute of the elements of the document
        "if(o.nonce)c.nonce=o.nonce;" +
        "c.text=o.text;" +
        "var w=false;" +
        "if(!o.hasAttribute('async')){" +
        "c.async=false;" +
        "if(t===null)t=l?'text/'+l:'';" +
        "w=o.hasAttribute('src')&&!o.noModule&&/^$|^\\s*(module|(text|application)\\/(x-)?(java|ecma)script)\\s*$/i.test(t);" +
        "}" +
        "if(w){c.addEventListener('load',x);c.addEventListener('error',x);}" +
        "o.replaceWith(c);" +
        "if(w)return;" +
        "}}" +
        "x();" +
        "}" +
        "if(document.readyState==='complete'){r();}else{window.addEventListener('load',r);}" +
        "})();";


    /// <summary>Gets or sets an optional identifier for the noscript element. No identifier is emitted when not specified.</summary>
    [HtmlAttributeName("id")]
    public string? Id { get; set; }

    /// <summary>
    /// Gets or sets an optional nonce for the generated script, for the pages whose Content Security Policy requires one.
    /// It does not apply to the scripts of the content, which need their own <c>nonce</c> attribute.
    /// </summary>
    [HtmlAttributeName("nonce")]
    public string? Nonce { get; set; }

    /// <summary>Processes the tag helper by wrapping content in a noscript element and adding deferred rendering script.</summary>
    /// <param name="context">Contains information about the current tag.</param>
    /// <param name="output">A stateful HTML element used to generate an HTML tag.</param>
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "noscript";

        if (!string.IsNullOrEmpty(Id))
        {
            output.Attributes.SetAttribute("id", Id);
        }

        output.PostElement.AppendHtml("<script");
        if (!string.IsNullOrEmpty(Nonce))
        {
            output.PostElement.AppendHtml(" nonce=\"").Append(Nonce).AppendHtml("\"");
        }

        output.PostElement.AppendHtml(">").AppendHtml(Script).AppendHtml("</script>");
    }
}
