using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

/// <summary>Renders the form elements of a <see cref="FormModel"/>.</summary>
internal sealed class FormComponent : ComponentBase
{
    [Parameter]
    public FormModel Model { get; set; } = default!;

    public void Refresh() => StateHasChanged();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "div");
        if (Model.HasHandler)
        {
            builder.AddAttribute(1, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, () => Model.Events.Add("form")));
        }

        foreach (var field in Model.Fields)
        {
            RenderField(builder, field);
        }

        builder.CloseElement();
    }

    private void RenderField(RenderTreeBuilder builder, FormField field)
    {
        var id = "field-" + field.Id.ToString(CultureInfo.InvariantCulture);
        if (field.Kind is FormFieldKind.ForeignObject)
        {
            builder.OpenElement(10, "svg");
            builder.SetKey(field.Id);
            builder.OpenElement(11, "foreignObject");
            builder.AddMarkupContent(12, "<p>text<br></p>" + field.Value);
            builder.OpenElement(13, "input");
            AddAttributes();
            builder.CloseElement();
            builder.CloseElement();
            builder.CloseElement();
            return;
        }

        builder.OpenElement(20, field.Kind switch { FormFieldKind.TextArea => "textarea", FormFieldKind.Select => "select", _ => "input" });
        builder.SetKey(field.Id);
        AddAttributes();
        foreach (var option in field.Options)
        {
            builder.OpenElement(30, "option");
            builder.SetKey(option);
            builder.AddAttribute(31, "value", option);
            builder.AddContent(32, "Option " + option);
            builder.CloseElement();
        }

        builder.CloseElement();

        void AddAttributes()
        {
            builder.AddAttribute(21, "id", id);
            switch (field.Kind)
            {
                case FormFieldKind.Checkbox:
                    builder.AddAttribute(22, "type", "checkbox");
                    builder.AddAttribute(23, "checked", field.Checked);
                    break;

                case FormFieldKind.Range:
                    // The value is out of the default range of the element: it must be set after the maximum. It is never omitted:
                    // the element computes its default value when its type is set, so the result depends on the previous renders
                    builder.AddAttribute(22, "value", field.Value ?? "");
                    builder.AddAttribute(23, "type", "range");
                    builder.AddAttribute(24, "max", "1000");
                    break;

                case FormFieldKind.TextArea or FormFieldKind.Select:
                    builder.AddAttribute(22, "value", field.Value);
                    break;

                default:
                    builder.AddAttribute(22, "type", field.Kind switch { FormFieldKind.Number => "number", FormFieldKind.Time => "time", _ => "text" });
                    builder.AddAttribute(23, "value", field.Value);
                    break;
            }

            if (field.HasHandler)
            {
                builder.AddAttribute(25, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, () =>
                {
                    Model.Events.Add(id);
                    if (field.IsRemovedByHandler)
                    {
                        Model.Fields.Remove(field);
                    }
                }));
            }
        }
    }
}
