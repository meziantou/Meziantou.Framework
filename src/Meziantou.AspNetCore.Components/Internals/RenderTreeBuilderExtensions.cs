using Microsoft.AspNetCore.Components.Rendering;

namespace Meziantou.AspNetCore.Components.Internals;

internal static class RenderTreeBuilderExtensions
{
    // A browser does not send an input without a name, so a statically rendered form loses its value. The inputs only have
    // a name with static rendering: NameAttributeValue is empty when the component is interactive.
    public static void AddNameAttribute(this RenderTreeBuilder builder, int sequence, string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            builder.AddAttribute(sequence, "name", name);
        }
    }
}
