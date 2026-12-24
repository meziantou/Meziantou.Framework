using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

/// <summary>Renders a form with new elements each time its version changes.</summary>
internal sealed class NewFormComponent : ComponentBase
{
    [Parameter]
    public FormModel Model { get; set; } = default!;

    [Parameter]
    public int Version { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<FormComponent>(0);
        builder.SetKey(Version);
        builder.AddComponentParameter(1, nameof(FormComponent.Model), Model);
        builder.CloseComponent();
    }
}
