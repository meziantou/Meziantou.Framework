using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the incremental styles and layouts of the documents with query containers, scoped anchor names, shadow trees and
/// <c>:has()</c> with sibling combinators, an element of the top layer and a label, whose invalidations read only a part of the document (see
/// <c>StyleEngine.InvalidateQueryContainerDescendants</c>, <c>AnchorQuery</c>, <c>BoxTreeBuilder.TryPatch</c> and the scopes of <c>InvalidationWork</c>). Each group
/// of 2 characters of the input changes an element, then updates the layout with its verification
/// (<see cref="StyleEngine.VerifyInvalidations"/> and <see cref="LayoutEngine.VerifyIncrementalLayout"/>), leaves the change to the
/// next update, or interrupts the update (see <see cref="RunningScript"/>). At the end, the styles and the layout are compared with
/// the ones of another document that has the same changes, and that is laid out once.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int IncrementalContainersMaxLength = 60;
    private const int IncrementalContainersElementCount = 20;

    // (no scrollbars: they are the first guess of the next layout, so a page that fits only without them can keep them)
    private const string IncrementalContainersPage = """
        <!DOCTYPE html><style>
        html { scrollbar-width: none } body { margin: 4px } p { margin: 4px 0 } .a { container-type: inline-size } @container (width > 100px) { b { color: green; font-size: 20px } p::before { content: 'x' } } @container (width > 60px) { .b { padding-left: 3px } }
        .b { width: 70px } .c { anchor-scope: --a } .d { anchor-name: --a } .e { position: absolute; position-anchor: --a; top: anchor(bottom, 2px); left: anchor(right, 5px) } .f { position: relative }
        .g { height: 30px } .h { display: none } .i { display: flex } .a:has(+ .b) { color: red } p:has(~ .g) b { width: 50px; display: inline-block } .d + .g, .h ~ .f { margin-top: 9px } .j { anchor-scope: all; container-type: size; height: 90px }
        </style><body id=e0><div id=e1 class="a c"><p id=e2>a <b id=e3 class=d>b</b></p><i id=e4 class=e>c</i></div><div id=e5 class="a c"><p id=e6>d <b id=e7 class=d>e</b></p><i id=e8 class=e>f</i></div>
        <div id=e9><p id=e10>g <b id=e11>h</b></p><i id=e12>i</i></div><section id=e13><p id=e14 class=d>j</p><b id=e15 class=e>k</b></section>
        <dialog id=e16>l <p id=e17>m</p></dialog><label id=e18>n <input id=e19></label></body>
        """;

    private static readonly string[] IncrementalContainersClasses = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];

    private static readonly string[] IncrementalContainersShadowTrees =
    [
        "<style>:host { color: blue } ::slotted(.d) { anchor-name: --a } p::before { content: 'y' }</style><p><slot></slot></p>",
        "<style>div { container-type: inline-size } @container (width > 50px) { ::slotted(*) { padding-top: 5px } i { height: 8px; display: block } }</style><div><slot></slot><i></i></div>",
    ];

    // The classes, the shadow trees, the new parents, the removal, the text, the top layer
    private static int IncrementalContainersOperationCount => IncrementalContainersClasses.Length + IncrementalContainersShadowTrees.Length + IncrementalContainersElementCount + 3;

    private static string[] IncrementalContainersTokens => [.. Enumerable.Range(0, IncrementalContainersOperationCount).Select(static i => ((char)('A' + i)).ToString())];

    [FuzzTarget("webplatform-incremental-containers")]
    [FuzzSeedSource(nameof(GetIncrementalContainersSeeds))]
    [FuzzDictionary(nameof(IncrementalContainersTokens))]
    public static void IncrementalContainers(string input)
    {
        if (input.Length > IncrementalContainersMaxLength)
        {
            input = input[..IncrementalContainersMaxLength];
        }

        var previousStyles = StyleEngine.VerifyInvalidations;
        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        try
        {
            using var context = CreateContext();
            using var expectedContext = CreateContext();
            var document = context.Navigate("https://example.com/", static _ => IncrementalContainersPage);
            var expected = expectedContext.Navigate("https://example.com/", static _ => IncrementalContainersPage);
            var elements = GetElements(document);
            var expectedElements = GetElements(expected);
            var layoutEngine = document.GetLayoutEngine();
            StyleEngine.VerifyInvalidations = true;
            LayoutEngine.VerifyIncrementalLayout = true;
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 1 < input.Length; i += 2)
            {
                // (the first character selects the element, and how the layout is updated after the change)
                var selector = Index(input[i], IncrementalContainersElementCount * 4);
                var operation = Index(input[i + 1], IncrementalContainersOperationCount);
                Change(elements, selector % IncrementalContainersElementCount, operation);
                Change(expectedElements, selector % IncrementalContainersElementCount, operation);
                switch (selector / IncrementalContainersElementCount)
                {
                    // (the changes are updated together)
                    case 1:
                        break;

                    case 2:
                        Interrupt(i);
                        break;

                    case 3:
                        Interrupt(i);
                        layoutEngine.EnsureLayout();
                        break;

                    default:
                        layoutEngine.EnsureLayout();
                        break;
                }
            }

            StyleEngine.VerifyInvalidations = false;
            LayoutEngine.VerifyIncrementalLayout = false;
            FuzzAssert.Equal(expected.GetLayoutEngine().Dump(), layoutEngine.Dump(), "The layout is not the layout of a document with the same changes");
            for (var i = 0; i < elements.Length; i++)
            {
                foreach (var property in (ReadOnlySpan<string>)["color", "font-size", "padding-left", "padding-top", "margin-top", "width"])
                {
                    FuzzAssert.Equal(GetValue(expectedElements[i], property), GetValue(elements[i], property), "The style is not the style of a document with the same changes");
                }
            }

            // The update is canceled at its first check after a number of styles
            void Interrupt(int styleCount)
            {
                document.GetStyleEngine().StylesBeforeInterruptCheck = styleCount;
                using var source = new CancellationTokenSource();
                using (RunningScript.EnterHostOperation(source.Token))
                {
                    source.Cancel();
                    try
                    {
                        layoutEngine.EnsureLayout();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousStyles;
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static BrowsingContext CreateContext() => new(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 200, Height = 300 } });

        static Element[] GetElements(Document document) => [.. Enumerable.Range(0, IncrementalContainersElementCount).Select(i => document.GetElementById("e" + i.ToString(CultureInfo.InvariantCulture))!)];

        static string? GetValue(Element element, string property) => element.IsConnected ? element.NodeDocument.DefaultView!.GetComputedStyle(element).GetPropertyValue(property) : null;

        static int Index(char value, int count) => (int)((uint)(value - 'A') % (uint)count);

        static void Change(Element[] elements, int index, int operation)
        {
            var element = elements[index];
            if (operation < IncrementalContainersClasses.Length)
            {
                element.ClassList.Toggle(IncrementalContainersClasses[operation]);
                return;
            }

            operation -= IncrementalContainersClasses.Length;
            if (operation < IncrementalContainersShadowTrees.Length)
            {
                // (the inline elements cannot have a shadow tree; the second time, the tree is replaced)
                if (element is HtmlDivElement or HtmlParagraphElement || element.LocalName == "section")
                {
                    (element.AttachedShadowRoot ?? element.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open })).InnerHtml = IncrementalContainersShadowTrees[operation];
                }

                return;
            }

            operation -= IncrementalContainersShadowTrees.Length;
            if (operation == IncrementalContainersElementCount + 1)
            {
                if (element.FirstChild is Text text)
                {
                    text.Data += " z";
                }

                return;
            }

            if (operation == IncrementalContainersElementCount + 2)
            {
                if (elements[16] is HtmlDialogElement { IsConnected: true } dialog)
                {
                    if (dialog.Open)
                    {
                        dialog.Close();
                    }
                    else
                    {
                        dialog.ShowModal();
                    }
                }

                return;
            }

            // (the body element stays in the document)
            if (index == 0)
                return;

            if (operation == IncrementalContainersElementCount)
            {
                element.Remove();
            }
            else if (elements[operation] is var parent && !element.Contains(parent))
            {
                parent.InsertBefore(element, element.ParentNode == parent ? parent.FirstChild : null);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIncrementalContainersSeeds()
    {
        const int Together = IncrementalContainersElementCount;
        const int Interrupted = 2 * IncrementalContainersElementCount;
        const int InterruptedThenUpdated = 3 * IncrementalContainersElementCount;
        const int Move = 12;
        const int Remove = Move + IncrementalContainersElementCount;
        const int Text = Remove + 1;
        const int TopLayer = Remove + 2;
        (int Element, int Operation)[][] values =
        [
            // The size containers, their sizes and their contents
            [(1, 1), (5, 0), (5, 0), (9, 0), (9, 1), (7, Move + 9), (13, 0), (1, 1), (13, 9), (2, Remove), (2, Move + 9)],

            // The scopes of the anchor names, and the containing blocks
            [(1, 2), (5, 5), (1, 5), (13, 2), (14, 3), (13, 5), (3, Move + 13), (11, 3), (9, 9), (12, 4), (0, 2), (5, 2), (8, Move + 1)],

            // The shadow trees
            [(1, 10), (5, 11), (9, 10), (9, 11), (1, 11), (3, 3), (5, Remove), (5, Move), (13, 11), (13, 0), (10, 10), (2, Move + 13)],

            // The siblings
            [(5, 1), (9, 6), (10, 6), (14, 6), (4, 6), (4, Move + 1), (6, 7), (8, 5), (2, 3), (4, Remove), (12, 6), (12, 6)],

            // The top layer and the label
            [(16, TopLayer), (2, Text), (17, Text), (17, 1), (16, 6), (2, 1), (9, Move + 16), (10, Text), (16, TopLayer), (18, Text), (18, 6), (18, Move + 9), (18, Text), (16, TopLayer), (16, Move + 13), (14, Text)],

            // The changes updated together, and the interrupted updates
            [(1 + Together, 1), (5 + Together, 10), (9, 0), (9 + Interrupted, 1), (5 + Interrupted, 11), (3, 4), (1 + InterruptedThenUpdated, 0), (13 + InterruptedThenUpdated, 10), (2 + Interrupted, 6), (14 + InterruptedThenUpdated, Remove)],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, operation) in values[i])
            {
                text.Append((char)('A' + element)).Append((char)('A' + operation));
            }

            yield return ("incremental-containers-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
