using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Meziantou.AspNetCore.Mvc.TagHelpers;

/// <summary>A TagHelper that conditionally renders elements based on a boolean expression.</summary>
/// <example>
/// <code language="razor" xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../samples/Meziantou.AspNetCore.Mvc.Samples/Views/Examples/ShowIf.cshtml">
/// @model FormModel
///
/// @* Show content only if user is authenticated *@
/// &lt;div show-if="@(User.Identity?.IsAuthenticated == true)"&gt;
///     Welcome back, @User.Identity?.Name!
/// &lt;/div&gt;
///
/// @* Show error message conditionally *@
/// &lt;div class="alert alert-danger" show-if="@Model.HasErrors"&gt;
///     Please correct the errors below.
/// &lt;/div&gt;
/// </code>
/// </example>
/// <remarks>
/// The children of a hidden element are not executed. The other tag helpers of the element itself still are, because Razor
/// runs all of them: <c>&lt;partial name="..." show-if="false" /&gt;</c> renders nothing, but executes the partial view. Use
/// <c>@if</c>, or hide a parent element, to not execute it.
/// </remarks>
[HtmlTargetElement(Attributes = "show-if")]
public sealed class ShowIfTagHelper : TagHelper
{
    /// <summary>Runs after the other tag helpers of the element, as they can set the content of the element even if it is hidden.</summary>
    public override int Order => int.MaxValue;

    /// <summary>Gets or sets the condition that determines whether the element should be rendered.</summary>
    /// <value>When <see langword="true"/>, the element is rendered; when <see langword="false"/>, it is suppressed.</value>
    [HtmlAttributeName("show-if")]
    public bool Value { get; set; }

    /// <summary>Processes the tag helper by either rendering or suppressing the element based on the condition.</summary>
    /// <param name="context">Contains information about the current tag.</param>
    /// <param name="output">A stateful HTML element used to generate an HTML tag.</param>
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!Value)
        {
            output.SuppressOutput();
            return;
        }

        output.Attributes.RemoveAll("show-if");
    }
}
