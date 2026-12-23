using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Meziantou.AspNetCore.Components.Tests.TestComponents;
using Meziantou.AspNetCore.Testing;
using Meziantou.AspNetCore.Testing.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Meziantou.AspNetCore.Components.Tests;

public sealed class GenericFormTests
{
    // Field validation is enabled by default and ValidationMessage needs an EditContext,
    // so the form is rendered the way it is meant to be used
    private static Task<string> RenderAsync<TModel>(TModel model)
        => BlazorTestRenderer.RenderAsync<FormHost<TModel>>((nameof(FormHost<TModel>.Model), model));

    internal sealed class FormHost<TModel> : ComponentBase
    {
        [Parameter] public TModel? Model { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<EditForm>(0);
            builder.AddComponentParameter(1, nameof(EditForm.Model), Model);
            builder.AddComponentParameter(2, nameof(EditForm.ChildContent), (RenderFragment<EditContext>)(_ => inner =>
            {
                inner.OpenComponent<GenericForm<TModel>>(0);
                inner.AddComponentParameter(1, nameof(GenericForm<TModel>.Model), Model);
                inner.CloseComponent();
            }));
            builder.CloseComponent();
        }
    }

    // Every type here has no dedicated editor and used to fall back to InputText, which is an InputBase<string>.
    // The value, the change callback and the value expression are built from the property type, so binding them
    // to InputText threw an InvalidCastException and took the whole form down.
    public sealed class UnmappedTypesModel
    {
        public TimeSpan Duration { get; set; }
        public char Initial { get; set; }
        public uint Count { get; set; }
        public byte Level { get; set; }
        public DateOnly Day { get; set; }
        public TimeOnly Time { get; set; }
    }

    [Fact]
    public async Task PropertiesWithoutADedicatedEditorRenderATextInput()
    {
        var html = await RenderAsync(new UnmappedTypesModel { Duration = TimeSpan.FromMinutes(90), Initial = 'a', Count = 3 });

        Assert.Contains("<label for=\"", html);
        Assert.Equal(6, html.Split("type=\"text\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("value=\"01:30:00\"", html);
        Assert.Contains("value=\"a\"", html);
        Assert.Contains("value=\"3\"", html);
    }

    public sealed class NullableEnumModel
    {
        public DayOfWeek? Day { get; set; }
    }

    [Fact]
    public async Task NullableEnumUsesTheEnumSelect()
    {
        var html = await RenderAsync(new NullableEnumModel());

        Assert.Contains("<select", html);
        Assert.Contains("<option value=\"Monday\">Monday</option>", html);
        Assert.Contains("<option value=\"\">", html);
    }

    public sealed class FlagsModel
    {
        public FileAccess Access { get; set; }
    }

    [Fact]
    public async Task FlagsEnumRendersATextInput()
    {
        // A select cannot represent a combination of flags, so these keep using a text editor
        var html = await RenderAsync(new FlagsModel { Access = FileAccess.ReadWrite });

        Assert.Contains("type=\"text\"", html);
        Assert.Contains("value=\"ReadWrite\"", html);
        Assert.DoesNotContain("<select", html);
    }

    public sealed class MappedTypesModel
    {
        public string? Name { get; set; }
        public bool Enabled { get; set; }
        public int Count { get; set; }
        public Guid Id { get; set; }
        public DayOfWeek Day { get; set; }
    }

    [Fact]
    public async Task MappedTypesKeepTheirDedicatedEditors()
    {
        var html = await RenderAsync(new MappedTypesModel());

        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("type=\"number\"", html);
        Assert.Contains("<select", html);
    }

    public static class LocalizedLabels
    {
        public static string Name => IsFrench ? "Nom" : "Name";

        public static string NamePrompt => IsFrench ? "Votre nom" : "Your name";

        // CI also runs these tests in invariant globalization mode, where named cultures such as fr-FR do not exist.
        // A clone of the invariant culture is a distinct UI culture in every mode, and is recognized by reference.
        internal static CultureInfo French { get; } = (CultureInfo)CultureInfo.InvariantCulture.Clone();

        internal static bool IsFrench => ReferenceEquals(CultureInfo.CurrentUICulture, French);
    }

    [AttributeUsage(AttributeTargets.Property)]
    public sealed class LocalizedDisplayNameAttribute(string english, string french) : System.ComponentModel.DisplayNameAttribute
    {
        public string English { get; } = english;

        public string French { get; } = french;

        public override string DisplayName => LocalizedLabels.IsFrench ? French : English;
    }

    public sealed class LocalizedModel
    {
        [Display(Name = nameof(LocalizedLabels.Name), Prompt = nameof(LocalizedLabels.NamePrompt), ResourceType = typeof(LocalizedLabels))]
        public string? Name { get; set; }

        [LocalizedDisplayName("City", "Ville")]
        public string? City { get; set; }
    }

    [Fact]
    public async Task LabelsAndPromptsFollowTheCurrentUICulture()
    {
        // The attributes are read once per model type, but the localized texts must be resolved on every render
        var previousUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            var html = await RenderAsync(new LocalizedModel());
            Assert.Contains(">Name</label>", html);
            Assert.Contains(">City</label>", html);
            Assert.Contains("placeholder=\"Your name\"", html);

            CultureInfo.CurrentUICulture = LocalizedLabels.French;
            html = await RenderAsync(new LocalizedModel());
            Assert.Contains(">Nom</label>", html);
            Assert.Contains(">Ville</label>", html);
            Assert.Contains("placeholder=\"Votre nom\"", html);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
        }
    }

    public sealed class OrderedModel
    {
        public string? Unordered1 { get; set; }

        [Display(Order = 20_000)]
        public string? Last { get; set; }

        [Display(Order = 2)]
        public string? Second { get; set; }

        public string? Unordered2 { get; set; }

        [Display(Order = 1)]
        public string? First { get; set; }

        [Display(Order = 2)]
        public string? SecondTie { get; set; }
    }

    [Fact]
    public async Task FieldsAreSortedByDisplayOrderThenByDeclarationOrder()
    {
        // Rendered twice: the order is computed on the first render, then reused
        for (var i = 0; i < 2; i++)
        {
            var html = await RenderAsync(new OrderedModel());
            var labels = html.Split("</label>", StringSplitOptions.None)[..^1].Select(part => part[(part.LastIndexOf(">", StringComparison.Ordinal) + 1)..]);
            Assert.Equal(["First", "Second", "SecondTie", "Unordered1", "Unordered2", "Last"], labels);
        }
    }

    public sealed class UnknownEditorModel
    {
        [System.ComponentModel.Editor("Meziantou.AspNetCore.Components.Tests.UnknownEditor, Meziantou.AspNetCore.Components.Tests", typeof(InputBase<>))]
        public string? Name { get; set; }
    }

    [Fact]
    public async Task UnknownEditorTypeFailsOnEveryRender()
    {
        // A failed editor lookup is not cached: each render reports it again
        await Assert.ThrowsAsync<TypeLoadException>(() => RenderAsync(new UnknownEditorModel()));
        await Assert.ThrowsAsync<TypeLoadException>(() => RenderAsync(new UnknownEditorModel()));
    }

    [Fact]
    public async Task NoModelRendersNothing()
    {
        var html = await BlazorTestRenderer.RenderAsync<GenericForm<MappedTypesModel?>>(
            (nameof(GenericForm<MappedTypesModel?>.Model), null));

        Assert.Empty(html.Trim());
    }

    [Fact]
    public async Task Interactive_EditsTheModelAndValidatesIt()
    {
        await using var host = new ComponentTestHost();
        var model = new FormModel();
        var page = await host.RenderAsync<GenericFormPage>(parameters => parameters.Add(c => c.Model, model));

        // The editors are inferred from the property types, with the labels of the display names, in display order
        Assert.Equal(["Full name", "Age", "Subscribe to the newsletter", "Day", "Comment"], page.FindAll("label").Select(label => label.TextContent));
        Assert.IsType<Meziantou.Framework.WebPlatform.Dom.HtmlTextAreaElement>(page.GetByLabel("Comment").GetElement());
        Assert.Equal("checkbox", page.GetByLabel("Subscribe to the newsletter").GetAttribute("type"));

        await page.GetByRole("button", "Save").ClickAsync();
        Assert.Equal(0, page.Instance.SubmitCount);
        Assert.Equal(["The Full name field is required.", "The field Age must be between 1 and 120."], GetValidationMessages(page));

        await page.GetByLabel("Full name").FillAsync("Ada Lovelace");
        await page.GetByLabel("Age").FillAsync("36");
        await page.GetByLabel("Subscribe to the newsletter").CheckAsync();
        await page.GetByLabel("Day").SelectOptionAsync("Friday");
        await page.GetByLabel("Comment").FillAsync("First programmer");
        await page.GetByRole("button", "Save").ClickAsync();

        Assert.Equal(1, page.Instance.SubmitCount);
        Assert.True(page.Instance.ChangeCount >= 5);
        Assert.Empty(GetValidationMessages(page));
        Assert.Equal("Ada Lovelace", model.Name);
        Assert.Equal(36, model.Age);
        Assert.True(model.Subscribe);
        Assert.Equal(DayOfWeek.Friday, model.Day);
        Assert.Equal("First programmer", model.Comment);
    }

    // Since .NET 11, ValidationMessage also renders an empty message element when the field is valid
    private static string?[] GetValidationMessages<TComponent>(RenderedComponent<TComponent> component)
        where TComponent : IComponent
        => [.. component.FindAll(".validation-message").Select(message => message.TextContent).Where(text => !string.IsNullOrEmpty(text))];

#pragma warning disable CA1819 // Properties should not return arrays
    public sealed class RestrictedModel
    {
        private readonly string?[] _values = new string?[1];

        public string? Name { get; set; }
        public string Role { get; private set; } = "user";
        public string Owner { get; internal set; } = "user";
        public string Code { get; init; } = "code";
        public string? this[int index] { get => _values[index]; set => _values[index] = value; }
        public string? this[string key] { get => key; set => _values[0] = value; }
    }
#pragma warning restore CA1819

    [Fact]
    public async Task OnlyThePropertiesThatCallersCanSetAreFields()
    {
        var html = await RenderAsync(new RestrictedModel());

        Assert.Equal(1, html.Split("<label", StringSplitOptions.None).Length - 1);
        Assert.Contains(">Name</label>", html);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interactive_ExceptionsOfModelChangedReachTheErrorBoundary(bool asynchronous)
    {
        await using var host = new ComponentTestHost();
        host.Services.AddSingleton<IErrorBoundaryLogger, NullErrorBoundaryLogger>();
        var page = await host.RenderAsync<GenericFormErrorPage>(parameters => parameters.Add(c => c.Asynchronous, asynchronous));

        await page.GetByLabel("Full name").FillAsync("Ada");

        await host.WaitForAssertionAsync(() => Assert.Equal("Cannot save", page.Find("#boundary").TextContent));
    }
}
