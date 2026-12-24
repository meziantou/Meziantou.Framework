using Meziantou.AspNetCore.Testing.Components;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.AspNetCore.Testing.Fuzz.Components;

/// <summary>
/// The input is a program that edits a tree of elements, texts, markup blocks, child components and regions (insertions,
/// removals, moves of keyed and unkeyed nodes, attributes, texts), rendered by a component. After each render, the DOM
/// built by the test host from the render batches (the diffs) must be the DOM of the HTML that the static renderer of
/// Blazor (<see cref="HtmlRenderer"/>) produces for the same tree.
/// </summary>
public static class ComponentFuzzTargets
{
    private const int MaxOperations = 48;
    private const int MaxNodes = 80;

    private static readonly string[] HtmlTags = ["div", "span", "section", "em", "strong"];
    private static readonly string[] SvgTags = ["g", "circle", "rect"];
    private static readonly string[] AttributeNames = ["class", "id", "title", "data-x"];
    private static readonly string[] Values = ["", "a", "b c", "<&>\"'", "é", "x"];
    private static readonly string[] Markups = ["<b>bold</b>", "text &amp; more", "<i>a</i><u>b</u>", "", "<span class=\"m\">m</span> tail"];

    private static readonly string[] RenderBatchesTokens = ["\u0000\u0000\u0000", "\u0001\u0000", "\u0002\u0000\u0000\u0001", "\u0006\u0000", "\u0007"];

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // Insert keyed elements, a component, a region and markup, render, then move and remove them
        yield return ("insertions", [0, 0, 0, 0x10, 0, 0, 1, 0x11, 0, 0, 2, 0x13, 0, 0, 3, 0x14, 0, 0, 4, 0x12, 7]);
        yield return ("moves", [0, 0, 0, 0x10, 0, 0, 1, 0x10, 0, 0, 2, 0x10, 0, 0, 3, 0x13, 7, 6, 0, 7, 2, 0, 0, 3, 7, 1, 0, 1, 7]);
        yield return ("attributes-and-texts", [0, 0, 0, 0x10, 0, 0, 1, 0x11, 7, 3, 0, 0, 1, 2, 7, 4, 0, 1, 3, 7, 5, 0, 0, 1, 7]);
        yield return ("svg", [0, 0, 0, 0x15, 0, 1, 0, 0x10, 0, 1, 1, 0x11, 7, 6, 1, 7]);
    }

    [FuzzTarget("components-render-batches")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(RenderBatchesTokens))]
    internal static void RenderBatches(ReadOnlySpan<byte> data)
    {
        var root = new ModelContainer(inSvg: false);
        var nextKey = 0;
        using var host = new ComponentTestHost(new ComponentTestHostOptions { DefaultTimeout = TimeSpan.FromSeconds(30) });
        var component = host.RenderAsync<ModelComponent>(parameters => parameters.Add(c => c.Nodes, root.Children)).GetAwaiter().GetResult();
        var rendered = false;
        for (var operation = 0; operation < MaxOperations && !data.IsEmpty; operation++)
        {
            var opCode = FuzzReader.ReadByte(ref data) % 8;
            var containers = new List<ModelContainer>();
            root.CollectContainers(containers);
            var container = FuzzReader.Pick(containers, FuzzReader.ReadByte(ref data));
            var children = container.Children;
            switch (opCode)
            {
                case 0 when CountNodes(root) < MaxNodes:
                    children.Insert(FuzzReader.ReadByte(ref data) % (children.Count + 1), CreateNode(container.InSvg, FuzzReader.ReadByte(ref data), ref nextKey));
                    break;

                case 1 when children.Count > 0:
                    children.RemoveAt(FuzzReader.ReadByte(ref data) % children.Count);
                    break;

                case 2 when children.Count > 0:
                    var from = FuzzReader.ReadByte(ref data) % children.Count;
                    var node = children[from];
                    children.RemoveAt(from);
                    children.Insert(FuzzReader.ReadByte(ref data) % (children.Count + 1), node);
                    break;

                case 3 when children.Count > 0:
                    if (children[FuzzReader.ReadByte(ref data) % children.Count] is ModelElement element)
                    {
                        var name = FuzzReader.Pick(AttributeNames, FuzzReader.ReadByte(ref data));
                        var value = FuzzReader.ReadByte(ref data);
                        if (value % (Values.Length + 1) == Values.Length)
                        {
                            element.Attributes.Remove(name);
                        }
                        else
                        {
                            element.Attributes[name] = FuzzReader.Pick(Values, value);
                        }
                    }

                    break;

                case 4 when children.Count > 0:
                    if (children[FuzzReader.ReadByte(ref data) % children.Count] is ModelText text)
                    {
                        text.Text = FuzzReader.Pick(Values, FuzzReader.ReadByte(ref data));
                    }

                    break;

                case 5 when children.Count > 0:
                    if (children[FuzzReader.ReadByte(ref data) % children.Count] is ModelMarkup markup)
                    {
                        markup.Html = FuzzReader.Pick(Markups, FuzzReader.ReadByte(ref data));
                    }

                    break;

                case 6:
                    children.Reverse();
                    break;

                case 7:
                    Render(host, component, root);
                    rendered = true;
                    continue;
            }

            rendered = false;
        }

        if (!rendered)
        {
            Render(host, component, root);
        }
    }

    private static void Render(ComponentTestHost host, RenderedComponent<ModelComponent> component, ModelContainer root)
    {
        host.InvokeAsync(component.Instance.Refresh).GetAwaiter().GetResult();
        // The HTML of the static renderer and the DOM of the test host, parsed and serialized by the same HTML serializer. The
        // attributes are in the order of their names: as in a browser, the diffs set an attribute that is added again after the
        // others (setAttribute), while the static renderer writes them in the order of the render tree
        var actual = Normalize(host.Document, component.GetMarkup(new MarkupOptions { Indent = false, IncludeFormState = false }));
        var expected = Normalize(host.Document, RenderStatic(root));
        FuzzAssert.Equal(expected, actual, "The DOM of the test host differs from the output of HtmlRenderer");
    }

    private static string Normalize(Document document, string html)
    {
        var template = (HtmlTemplateElement)document.CreateElement("template");
        template.InnerHtml = html;
        SortAttributes(template.Content);
        return HtmlFormatter.Default.Format(template.Content).Trim();
    }

    private static void SortAttributes(Node node)
    {
        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                var attributes = element.GetAttributeNames().Select(name => (Name: name, Value: element.GetAttribute(name)!)).ToList();
                foreach (var (name, _) in attributes)
                {
                    element.RemoveAttribute(name);
                }

                foreach (var (name, value) in attributes.OrderBy(attribute => attribute.Name, StringComparer.Ordinal))
                {
                    element.SetAttribute(name, value);
                }
            }

            SortAttributes(child);
        }
    }

    private static readonly string[] FieldValues = ["", "a", "12", "500", "10:30", "x\ny", "<&>\"'", "é"];
    private static readonly string[] OptionValues = ["", "a", "b", "c", "d"];

    private static readonly string[] FormsTokens = ["\u0000\u0006\u0000", "\u0002\u0000\u0001", "\u0003\u0000\u0001\u0000", "\u0005\u0000", "\u0007\u0000", "\u0008"];

    private static IEnumerable<(string Name, byte[] Data)> GetFormSeeds()
    {
        // Each kind of element with a value, then other values
        yield return ("values", [0, 0, 0, 0, 1, 1, 0, 2, 2, 0, 3, 3, 0, 4, 4, 0, 5, 5, 0, 7, 6, 2, 0, 1, 2, 1, 2, 2, 2, 4, 2, 3, 3, 4, 4, 2, 5, 6, 8]);
        yield return ("select-options", [0, 6, 0, 3, 0, 1, 0, 3, 0, 2, 0, 3, 0, 3, 0, 8, 2, 0, 1, 8, 3, 0, 1, 8, 3, 0, 4, 0, 2, 0, 2, 8, 9, 0, 8]);
        yield return ("events", [0, 0, 0, 0, 6, 0, 5, 0, 1, 6, 7, 0, 5, 1, 3, 7, 1, 8, 7, 0]);
        yield return ("moves", [0, 0, 0, 0, 6, 0, 0, 7, 0, 3, 1, 1, 3, 1, 2, 8, 1, 2, 0, 8, 1, 1, 9, 1, 0, 8]);
    }

    /// <summary>
    /// The input is a program that edits the elements of a form (insertions, removals, moves, values, options, event handlers).
    /// After each render, the DOM and the state of the elements must be the ones of a new render of the same form, and a
    /// <c>input</c> event must run the handlers of the element, then the ones of its ancestors, even when a handler removes the
    /// element.
    /// </summary>
    [FuzzTarget("components-forms")]
    [FuzzSeedSource(nameof(GetFormSeeds))]
    [FuzzDictionary(nameof(FormsTokens))]
    internal static void Forms(ReadOnlySpan<byte> data)
    {
        var model = new FormModel();
        var nextId = 0;
        using var host = new ComponentTestHost(new ComponentTestHostOptions { DefaultTimeout = TimeSpan.FromSeconds(30) });
        var component = host.RenderAsync<FormComponent>(parameters => parameters.Add(c => c.Model, model)).GetAwaiter().GetResult();
        var newComponent = host.RenderAsync<NewFormComponent>(parameters => parameters.Add(c => c.Model, model)).GetAwaiter().GetResult();
        var version = 0;
        var operations = 0;
        while (!data.IsEmpty && operations++ < MaxOperations)
        {
            var opCode = FuzzReader.ReadByte(ref data) % 9;
            if (opCode is 0)
            {
                var kind = (FormFieldKind)(FuzzReader.ReadByte(ref data) % 8);
                var position = FuzzReader.ReadByte(ref data);
                if (model.Fields.Count < 12)
                {
                    model.Fields.Insert(position % (model.Fields.Count + 1), new FormField(nextId++, kind));
                }

                continue;
            }

            if (opCode is 6)
            {
                model.HasHandler = !model.HasHandler;
                continue;
            }

            if (opCode is 8)
            {
                CompareWithNewRender(host, component, newComponent, model, ++version);
                continue;
            }

            var index = FuzzReader.ReadByte(ref data);
            if (model.Fields.Count == 0)
                continue;

            index = (byte)(index % model.Fields.Count);
            var field = model.Fields[index];
            switch (opCode)
            {
                case 1:
                    model.Fields.RemoveAt(index);
                    var destination = FuzzReader.ReadByte(ref data);
                    if (destination % 4 != 0)
                    {
                        model.Fields.Insert(destination % (model.Fields.Count + 1), field);
                    }

                    break;

                case 2:
                    var value = FuzzReader.ReadByte(ref data);
                    field.Checked = value % 2 == 0;
                    field.Value = field.Kind is FormFieldKind.Select
                        ? field.Options.Count == 0 ? null : field.Options[value % field.Options.Count]
                        : value == byte.MaxValue ? null : FuzzReader.Pick(FieldValues, value);
                    break;

                case 3 when field.Kind is FormFieldKind.Select:
                    // Add, move or remove an option. The keys keep the elements of the other options, so the selection of the user agent
                    // is the value of the model as long as its option exists
                    var option = FuzzReader.Pick(OptionValues, FuzzReader.ReadByte(ref data));
                    var isRemoved = field.Options.Remove(option);
                    if (!isRemoved)
                    {
                        field.Options.Insert(FuzzReader.ReadByte(ref data) % (field.Options.Count + 1), option);
                    }

                    if (field.Value is null || !field.Options.Contains(field.Value, StringComparer.Ordinal))
                    {
                        field.Value = field.Options.FirstOrDefault();
                    }

                    // A browser does not select an option again when it comes back: the value must change in between
                    CompareWithNewRender(host, component, newComponent, model, ++version);
                    break;

                case 5:
                    var handler = FuzzReader.ReadByte(ref data);
                    field.HasHandler = handler % 2 != 0;
                    field.IsRemovedByHandler = handler % 4 == 3;
                    break;

                case 7:
                    CompareWithNewRender(host, component, newComponent, model, ++version);
                    ChangeField(host, component, model, field);
                    break;
            }
        }

        CompareWithNewRender(host, component, newComponent, model, ++version);
    }

    private static void ChangeField(ComponentTestHost host, RenderedComponent<FormComponent> component, FormModel model, FormField field)
    {
        var id = "field-" + field.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var expected = new List<string>();
        if (field.HasHandler)
        {
            expected.Add(id);
        }

        if (model.HasHandler)
        {
            expected.Add("form");
        }

        model.Events.Clear();
        var element = component.Find("#" + id);
        host.InvokeAsync(() => { element.DispatchEvent(new Event("input", new EventInit { Bubbles = true })); }).GetAwaiter().GetResult();
        FuzzAssert.Equal(string.Join(',', expected), string.Join(',', model.Events), "The event does not run the handlers of the element and of its ancestors");
    }

    private static void CompareWithNewRender(ComponentTestHost host, RenderedComponent<FormComponent> component, RenderedComponent<NewFormComponent> newComponent, FormModel model, int version)
    {
        host.InvokeAsync(component.Instance.Refresh).GetAwaiter().GetResult();
        newComponent.SetParametersAsync(parameters => parameters.Add(c => c.Model, model).Add(c => c.Version, version)).GetAwaiter().GetResult();
        var options = new MarkupOptions { Indent = false, IncludeFormState = true };
        FuzzAssert.Equal(Normalize(host.Document, newComponent.GetMarkup(options)), Normalize(host.Document, component.GetMarkup(options)), "The DOM differs from the DOM of a new render");
        FuzzAssert.Equal(GetState(newComponent), GetState(component), "The state of the form differs from the state of a new render");

        static string GetState<TComponent>(RenderedComponent<TComponent> component)
            where TComponent : IComponent
            => string.Join('\n', component.FindAll("input, select, textarea").Select(element => element switch
        {
            HtmlInputElement input => $"{input.Id}|{input.NamespaceUri}|{input.Value}|{input.Checked}",
            HtmlSelectElement select => $"{select.Id}|{select.SelectedIndex}|{select.Value}",
            HtmlTextAreaElement textArea => $"{textArea.Id}|{textArea.Value}",
            _ => element.ToString(),
        }));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetVirtualizeSeeds()
    {
        yield return ("scroll", [100, 20, 0, 128, 0, 255, 0, 10, 0, 0]);
        yield return ("items", [200, 30, 0, 128, 1, 50, 2, 100, 0, 255, 2, 250, 1, 255, 0, 255]);
        yield return ("empty", [0, 1, 0, 0, 1, 20, 2, 255, 1, 1]);
    }

    /// <summary>
    /// The input is a list of scrolls and of changes of the items of a <c>Virtualize</c> component. Afterwards, the viewport must
    /// show consecutive items without a hole, up to the end of the list.
    /// </summary>
    [FuzzTarget("components-virtualize")]
    [FuzzSeedSource(nameof(GetVirtualizeSeeds))]
    internal static void Virtualize(ReadOnlySpan<byte> data)
    {
        const int ViewportHeight = 200;
        var items = Enumerable.Range(0, FuzzReader.ReadByte(ref data)).ToList();
        var itemHeight = 10 + (FuzzReader.ReadByte(ref data) % 40);
        using var host = new ComponentTestHost(new ComponentTestHostOptions
        {
            DefaultTimeout = TimeSpan.FromSeconds(30),
            Viewport = new ViewportOptions { Width = 300, Height = ViewportHeight },
            HostPage = "<!DOCTYPE html><html><body style='margin: 0'></body></html>",
        });
        var component = host.RenderAsync<Microsoft.AspNetCore.Components.Web.Virtualization.Virtualize<int>>(parameters =>
        {
            parameters.Add(c => c.Items, items);
            parameters.Add(c => c.ItemSize, itemHeight);
            parameters.Add(c => c.ItemContent, item => builder => builder.AddMarkupContent(0, $"<div class='item' style='height: {itemHeight}px'>{item}</div>"));
        }).GetAwaiter().GetResult();
        var viewport = (HtmlElement)host.Document.DocumentElement!;
        Check();
        for (var operation = 0; operation < 12 && !data.IsEmpty; operation++)
        {
            var opCode = FuzzReader.ReadByte(ref data) % 3;
            var value = FuzzReader.ReadByte(ref data);
            switch (opCode)
            {
                case 0:
                    host.InvokeAsync(() => viewport.ScrollTop = viewport.ScrollHeight * (value / 255d)).GetAwaiter().GetResult();
                    break;

                case 1:
                    items.AddRange(Enumerable.Range(items.Count, value));
                    component.SetParametersAsync(parameters => parameters.Add(c => c.Items, items)).GetAwaiter().GetResult();
                    break;

                case 2:
                    items.RemoveRange(items.Count - Math.Min(items.Count, value), Math.Min(items.Count, value));
                    component.SetParametersAsync(parameters => parameters.Add(c => c.Items, items)).GetAwaiter().GetResult();
                    break;
            }

            Check();
        }

        // The component renders the items of a new position in the next frames
        void Check()
        {
            string? defect = null;
            try
            {
                host.WaitForAsync(() => (defect = FindDefect()) is null, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                FuzzAssert.Fail(defect ?? "The page is not idle");
            }
        }

        string? FindDefect()
        {
            var elements = component.FindAll(".item");
            var indexes = elements.Select(element => int.Parse(element.TextContent!, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            for (var i = 1; i < indexes.Length; i++)
            {
                if (indexes[i] != indexes[i - 1] + 1)
                    return $"The items are not consecutive: {indexes[i]} is after {indexes[i - 1]}";
            }

            if (items.Count == 0)
                return indexes.Length == 0 ? null : "Items are rendered for an empty list";

            if (indexes.Length == 0)
                return "No item is rendered";

            var top = elements[0].GetBoundingClientRect().Top;
            if (top > 0.5 && indexes[0] != 0)
                return $"The viewport starts with a hole: the first item {indexes[0]} is at {top}";

            var bottom = elements[^1].GetBoundingClientRect().Bottom;
            if (bottom < ViewportHeight - 0.5 && indexes[^1] != items.Count - 1)
                return $"The viewport ends with a hole: the last item {indexes[^1]} ends at {bottom}";

            return null;
        }
    }

    private static string RenderStatic(ModelContainer root)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<ModelComponent>(ParameterView.FromDictionary(new Dictionary<string, object?>(StringComparer.Ordinal) { [nameof(ModelComponent.Nodes)] = root.Children }));
            return output.ToHtmlString();
        }).GetAwaiter().GetResult();
    }

    private static ModelNode CreateNode(bool inSvg, byte kind, ref int nextKey)
    {
        var hasKey = (kind & 0x08) != 0;
        int? key = hasKey ? nextKey++ : null;
        switch (kind % 8)
        {
            case 0:
                return new ModelElement(FuzzReader.Pick(inSvg ? SvgTags : HtmlTags, (byte)(kind >> 4)), key, inSvg);
            case 1:
                return new ModelText(FuzzReader.Pick(Values, (byte)(kind >> 4)));
            case 2 when !inSvg:
                return new ModelMarkup(FuzzReader.Pick(Markups, (byte)(kind >> 4)));
            case 3:
                return new ModelComponentNode(key, inSvg);
            case 4:
                return new ModelRegion(inSvg);
            case 5 when !inSvg:
                return new ModelElement("svg", key, inSvg: true);
            default:
                return new ModelText("t");
        }
    }

    private static int CountNodes(ModelContainer container)
    {
        var count = 0;
        foreach (var child in container.Children)
        {
            count++;
            if (child is ModelContainer childContainer)
            {
                count += CountNodes(childContainer);
            }
        }

        return count;
    }
}
