using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    /// <summary>The maximum length of the documents of the layout style groups target.</summary>
    private const int LayoutStyleGroupsMaxLength = 2048;

    /// <summary>The maximum number of elements whose groups of layout properties the target checks.</summary>
    private const int LayoutStyleGroupsMaxElements = 48;

    private static string[] LayoutStyleGroupsTokens =>
    [
        "<div>", "<p>", "<span>", "<ol>", "<li>", "<section>", "<b>", " style='", "'", ";", ":", "<style>", "</style>", "{", "}", "*", "::before", "content:",
        "font-size:", "zoom:", "letter-spacing:", "word-spacing:", "text-indent:", "text-align:", "text-box-trim:", "text-box:", "vertical-align:", "white-space-trim:",
        "text-emphasis-style:", "writing-mode: vertical-rl", "direction: rtl", "unicode-bidi:", "orphans:", "widows:", "break-inside:", "columns:", "column-span:",
        "box-decoration-break:", "margin:", "margin-inline-start:", "padding-block:", "border:", "border-inline:", "inline-size:", "min-block-size:", "max-width:",
        "width:", "height:", "aspect-ratio:", "contain-intrinsic-size:", "interpolate-size:", "allow-keywords", "counter-reset:", "counter-increment:",
        "counter-set:", "counter(c)", "display:", "list-item", "contents", "all:", "inherit", "initial", "unset", "var(--x)", "--x:", "10px", "1em", "10%", "2", "auto",
        "none", "c", "trim-both", "avoid", "clone", "dot", "x", " ", "grid", "grid-lanes", "subgrid", "grid-template-columns:",
        "grid-template-rows:", "grid-column:", "grid-row: 1", "1 / -1", "max-content", "gap:", "column-rule:", "row-rule-width:", "4px, 12px", "solid",
        "column-rule-inset-junction-end:", "overlap-join", "align-self: start", "justify-self: start", "100%", "flex:", "order:", "-webkit-box-direction: reverse", "justify-items: legacy center", "scroll-margin-inline:", "scroll-padding:",
        "text-overflow: ellipsis", "block-ellipsis:", "opacity: 0", "filter: blur(1px)", "border-start-start-radius:", "perspective:", "will-change:", "transition: all 1s",
    ];

    /// <summary>
    /// Checks the shortcuts of the groups of layout properties against the full computation: the text, fragmentation and box model
    /// groups of each element (the group of the parent or the initial box model, when the element declares none of their properties),
    /// and the flex, alignment and overflow groups (the initial ones), are equal to the groups built from the computed values; and the layout of the document after a change, which uses the
    /// results of the previous layout (the changes of the block formatting contexts recorded by the boxes), is the layout of a new
    /// box tree.
    /// </summary>
    public static void LayoutStyleGroups(string input)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
        var document = context.Navigate("https://example.com/", _ => input);
        var engine = document.GetStyleEngine();

        // In tree order: the groups of the parent are computed before the ones of its children (the groups are read before the
        // values they are built from are computed: the shortcuts do not compute them)
        foreach (var element in document.QuerySelectorAll("*").Cast<Element>().Take(LayoutStyleGroupsMaxElements))
        {
            var style = engine.GetStyle(element);
            var layout = style.Layout;
            var text = layout.Text;
            var fragmentation = layout.Fragmentation;
            var box = layout.Box;
            var flex = layout.Flex;
            var alignment = layout.Alignment;
            var overflow = layout.Overflow;
            _ = layout.Grid;
            FuzzAssert.Equal(new TextLayoutStyle(style, layout.EffectiveZoom, layout.FontSize), text, $"The text style of <{element.LocalName}> is not the one of its computed values");
            FuzzAssert.Equal(new FragmentationStyle(style, layout.EffectiveZoom), fragmentation, $"The fragmentation style of <{element.LocalName}> is not the one of its computed values");
            FuzzAssert.Equal(new BoxModelStyle(style, layout.EffectiveZoom), box, $"The box model of <{element.LocalName}> is not the one of its computed values");
            FuzzAssert.Equal(new FlexLayoutStyle(style, layout.EffectiveZoom), flex, $"The flex style of <{element.LocalName}> is not the one of its computed values");
            FuzzAssert.Equal(new AlignmentStyle(style, layout.EffectiveZoom), alignment, $"The alignment style of <{element.LocalName}> is not the one of its computed values");
            FuzzAssert.Equal(new OverflowStyle(style, layout.EffectiveZoom), overflow, $"The overflow style of <{element.LocalName}> is not the one of its computed values");

            // The properties that the layout and the painting do not compute have their initial values
            foreach (var properties in (ReadOnlySpan<NonInheritedProperties>)[GridLayoutStyle.Properties, LayoutStyle.StackingContextProperties, LayoutStyle.ContainingBlockProperties, BorderRadii.Properties])
            {
                if (!properties.AreInitial(style))
                    continue;

                foreach (var name in properties.Names)
                {
                    FuzzAssert.Equal(CssValueComputer.ComputeInitialValue(style, CssPropertyRegistry.Get(name)!), style.GetComputedValue(name), $"{name} of <{element.LocalName}> is not its initial value");
                }
            }
        }

        // A change of the size of the first element: the other boxes use their previous results
        var layoutEngine = document.GetLayoutEngine();
        layoutEngine.EnsureLayout();
        if (document.Body?.FirstElementChild is HtmlElement first)
        {
            first.Style.SetProperty("padding-top", "3px");
            var incremental = layoutEngine.Dump();
            layoutEngine.SetNeedsLayout(rebuildBoxTree: true);
            FuzzAssert.Equal(layoutEngine.Dump(), incremental, "The layout that uses the results of the previous layout is not the layout of a new box tree");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLayoutStyleGroupsSeeds() => GetSeeds("layout-style-groups");
}
