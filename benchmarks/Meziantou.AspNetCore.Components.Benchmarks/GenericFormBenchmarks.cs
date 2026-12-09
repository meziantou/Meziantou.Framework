using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using BenchmarkDotNet.Attributes;
using Meziantou.AspNetCore.Testing.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;

namespace Meziantou.AspNetCore.Components.Benchmarks;

/// <summary>Renders a generated form of 10 fields again, as each change of a field does, and reads the metadata of its fields.</summary>
[MemoryDiagnoser]
public class GenericFormBenchmarks : IDisposable
{
    private ComponentTestHost _host = null!;
    private RenderedComponent<FormHost> _form = null!;
    private GenericFormField<ContactModel>[] _fields = null!;
    private RenderTreeBuilder _builder = null!;
    private int _generation;

    [GlobalSetup]
    public void Setup()
    {
        _host = new ComponentTestHost();
        _form = _host.RenderAsync<FormHost>(parameters => parameters.Add(host => host.Model, new ContactModel())).GetAwaiter().GetResult();
        _fields = [.. _form.Instance.Fields];
        if (_fields.Length != 10)
            throw new InvalidOperationException("The form must have 10 fields");

        _builder = new RenderTreeBuilder();
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _builder.Dispose();
        _host.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Renders the whole form again, as <c>StateHasChanged</c> does after each change of a field.</summary>
    [Benchmark]
    public async Task Rerender()
    {
        _generation++;
        await _form.SetParametersAsync(parameters => parameters.Add(host => host.Generation, _generation));
    }

    /// <summary>Reads what a render of the default template reads from each field, and builds its editor.</summary>
    [Benchmark]
    public int FieldAccessors()
    {
        var result = 0;
        foreach (var field in _fields)
        {
            result += field.DisplayOrder;
            result += field.DisplayName.Length;
            result += field.Prompt?.Length ?? 0;
            field.EditorTemplate(_builder);
            _builder.Clear();
        }

        return result;
    }

    public sealed class FormHost : ComponentBase
    {
        [Parameter]
        public ContactModel? Model { get; set; }

        [Parameter]
        public int Generation { get; set; }

        internal List<GenericFormField<ContactModel>> Fields { get; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<EditForm>(0);
            builder.AddComponentParameter(1, nameof(EditForm.Model), Model);
            builder.AddComponentParameter(2, nameof(EditForm.ChildContent), (RenderFragment<EditContext>)(_ => inner =>
            {
                inner.OpenComponent<GenericForm<ContactModel>>(0);
                inner.AddComponentParameter(1, nameof(GenericForm<ContactModel>.Model), Model);
                inner.AddComponentParameter(2, nameof(GenericForm<ContactModel>.EditorClass), "form-control");
                inner.AddComponentParameter(3, nameof(GenericForm<ContactModel>.FieldTemplate), (RenderFragment<GenericFormField<ContactModel>>)(field => fieldBuilder =>
                {
                    if (!Fields.Contains(field))
                    {
                        Fields.Add(field);
                    }

                    fieldBuilder.OpenElement(0, "div");
                    fieldBuilder.OpenElement(1, "label");
                    fieldBuilder.AddAttribute(2, "for", field.EditorId);
                    fieldBuilder.AddContent(3, field.DisplayName);
                    fieldBuilder.CloseElement();
                    fieldBuilder.AddContent(4, field.EditorTemplate);
                    fieldBuilder.AddContent(5, field.FieldValidationTemplate);
                    fieldBuilder.CloseElement();
                }));
                inner.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    public sealed class ContactModel
    {
        [Required]
        [Display(Name = "Full name", Order = 1, Prompt = "Jane Doe")]
        public string? Name { get; set; }

        [DataType(DataType.EmailAddress)]
        [Display(Order = 2, Prompt = "jane@example.com")]
        public string? Email { get; set; }

        [DataType(DataType.Password)]
        [DisplayName("Password")]
        public string? Password { get; set; }

        [Range(1, 120)]
        [Display(Name = "Age", Order = 3)]
        public int Age { get; set; }

        [Display(Name = "Subscribe to the newsletter")]
        public bool Subscribed { get; set; }

        [DataType(DataType.Date)]
        [Display(Name = "Birth date")]
        public DateTime? BirthDate { get; set; }

        public DayOfWeek Day { get; set; }

        [Description("Amount of the order")]
        public decimal Amount { get; set; }

        public Guid Id { get; set; }

        [DataType(DataType.MultilineText)]
        [Display(Order = 4)]
        public string? Notes { get; set; }
    }
}
