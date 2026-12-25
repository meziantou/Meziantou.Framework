using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the invalidation of the styles after the changes of the states of the form controls, of the attributes that change
/// states, of the children, of the styles that are not inherited, and of the elements of a document with shadow trees. The first
/// characters of the input select the document (with or without shadow trees, with or without transitions) and the rules of its
/// style sheets, and each group of 3 characters changes an element, then may lay out the document. The kept styles and the patched box trees are verified
/// (<see cref="StyleEngine.VerifyInvalidations"/>, <see cref="LayoutEngine.VerifyIncrementalLayout"/>), and at the end the computed
/// styles and the layout are compared with the ones computed after an invalidation of all the styles.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int StateInvalidationMaxLength = 160;

    private static readonly string[] StateInvalidationStyleSheetRules =
    [
        ":checked + .n { color: green }",
        "form:invalid > .n { outline: 1px solid red }",
        "fieldset:valid .n { padding-top: 3px }",
        ":disabled ~ .n { margin-left: 4px }",
        "div:has(:checked) { border-top: 2px solid }",
        "input:placeholder-shown { width: 50px }",
        ".a { color: blue }",
        ".a .n { font-size: 20px }",
        "[hidden] + .n { display: block }",
        "a:any-link { color: teal }",
        "a:any-link > .n { padding-left: 5px }",
        ":indeterminate { height: 21px }",
        ":read-only.n { z-index: 1 }",
        "button:default { left: 3px }",
        ":nth-child(2 of .a) { right: 7px }",
        ".n:last-child { bottom: 2px }",
        ":empty { min-width: 6px }",
        ".i > .n { width: inherit; opacity: inherit; left: inherit }",
        "x-a.a::part(p) { color: olive }",
        ".a x-a::part(p) { top: 1px }",
        "x-a:has(.n) { height: 40px }",
        "x-a::part(p) { bottom: attr(title type(<length>), 1px) }",
        ":required { max-width: 90px }",
        ":dir(rtl) { max-height: 80px }",
    ];

    // The values that depend on the element, on another declaration or on the container, which the text of the declarations does not
    // show. They make the invalidation check more elements, which hides what it misses: each input uses one of them, without the other rules.
    private static readonly string[] StateInvalidationDependentRules =
    [
        "@keyframes k { from, to { z-index: sibling-index() } } .n::after { content: 'x'; animation: k 1s paused }",
        "@mixin --m(--w <length>: attr(title type(<length>), 1px)) { bottom: var(--w) } .n { @apply --m() }",
        "@layer x { .n { opacity: inherit } } @layer y { .n { opacity: env(none, revert-layer) } }",
        "div { container-name: c; --x: 1 } @container c style(--x: 1) { .n { left: 5px } } @container c style(opacity: .3) { .a { right: 5px } }",
    ];

    private static readonly string[] StateInvalidationShadowStyleSheetRules =
    [
        "slot:has-slotted { z-index: 8 }",
        "x-b::part(p) { top: attr(title type(<length>), 2px) }",
        ":host(.a) .s { color: green }",
        ":host(:hover) { color: red }",
        "::slotted(.a) { font-size: 21px }",
        ".a ::slotted(.n) { left: 6px }",
        ".a::slotted(*) { top: 6px }",
        ":host-context(.a) .s { padding-left: 7px }",
        "::slotted(:first-child) { right: 8px }",
        ".s:empty { min-width: 9px }",
        ":host-context(:disabled) ::slotted(*) { bottom: 9px }",
        ".s + .s { margin-top: 2px }",
        ":host:has(.a) { width: 60px }",
        ":host(:has(:checked)) .s { z-index: 3 }",
        "slot { opacity: .5; color: navy }",
        ":has(> .a) { max-width: 77px }",
    ];

    private const string StateInvalidationBody = """
        <div id=e0 class=n><form id=e1><input id=e2 placeholder=p><span id=e3 class=n>a</span><fieldset id=e4><legend>l</legend><input id=e5 type=checkbox><b id=e6 class=n>b</b><button id=e7>c</button></fieldset><input id=e23 type=file></form>
        <x-a id=e8><i id=e9 class=n>d</i><u id=e10 slot=o>e</u>f</x-a><a id=e11 href=x><span id=e12 class=n>g</span></a><input id=e13 type=radio name=r><input id=e14 type=radio name=r><textarea id=e15></textarea><p id=e16 dir=auto>h</p><fieldset id=e17><input id=e18 type=radio name=r><s class=n>i</s></fieldset></div>
        """;

    private const string StateInvalidationShadowTree = "<div class=s part=p>1</div><div class=s><slot></slot></div><x-b><slot name=o></slot></x-b><p class=s dir=auto><slot dir=auto name=q>2</slot></p>";

    // (the id of the file input is greater, so that the letters of the elements without an id do not change)
    private const int StateInvalidationElementCount = 19;

    /// <summary>The second character of the inputs that use the first of the <see cref="StateInvalidationDependentRules"/> (the next ones use the next rules).</summary>
    private const char StateInvalidationDependentRulesOption = 'w';

    private static readonly string[] StateInvalidationAttributes = ["hidden", "disabled", "required", "readonly", "placeholder", "checked", "value", "href", "class", "style", "title"];

    private static readonly string[] StateInvalidationStyles = ["left:9px", "opacity:.3", "width:44px", "transform:rotate(3deg)", "position:relative;z-index:4", "color:purple", "width:22px;left:5px", "display:none"];

    private static readonly string[] StateInvalidationMarkups = ["<button class=n>x</button>", "<input required>", "<input type=radio name=r checked>", "<b class='n a'>y</b>", "\u05D0", "z", "<fieldset><input type=checkbox class=n></fieldset>"];

    private static readonly string[] StateInvalidationProperties =
    [
        "color", "font-size", "display", "width", "height", "opacity", "transform", "left", "top", "right", "bottom", "z-index", "padding-top", "padding-left", "margin-left", "margin-top", "border-top-width",
        "outline-style", "min-width", "max-width", "max-height", "direction",
    ];

    private static string[] StateInvalidationTokens => [.. Enumerable.Range(0, 26).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-state-invalidation")]
    [FuzzSeedSource(nameof(GetStateInvalidationSeeds))]
    [FuzzDictionary(nameof(StateInvalidationTokens))]
    public static void StateInvalidation(string input)
    {
        if (input.Length > StateInvalidationMaxLength)
        {
            input = input[..StateInvalidationMaxLength];
        }

        if (input.Length < 3)
            return;

        var previousStyles = StyleEngine.VerifyInvalidations;
        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        StyleEngine.VerifyInvalidations = true;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var kind = Index(input[0], 4);
            var dependentRule = input[1] - StateInvalidationDependentRulesOption;
            var usesDependentRules = dependentRule >= 0 && dependentRule < StateInvalidationDependentRules.Length;
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });

            // (the duration of the transitions is zero: the styles after the changes are the ones of a new computation)
            var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>" + (usesDependentRules ? StateInvalidationDependentRules[dependentRule] : GetRules(StateInvalidationStyleSheetRules, input[1])) + (kind >= 2 ? "* { transition: left 0s }" : "") + "</style>" + StateInvalidationBody);
            if (kind % 2 == 1)
            {
                var shadowStyleSheet = GetRules(StateInvalidationShadowStyleSheetRules, input[2]);
                var shadow = document.GetElementById("e8")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
                shadow.InnerHtml = "<style>" + shadowStyleSheet + "</style>" + StateInvalidationShadowTree;
                var nested = shadow.QuerySelector("x-b")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
                nested.InnerHtml = "<style>" + shadowStyleSheet + "</style><em class=s part=p>3</em><slot></slot>";
            }

            var layoutEngine = document.GetLayoutEngine();
            EnsureLayout();
            var removed = new List<Element>();
            for (var i = 3; i + 2 < input.Length; i += 3)
            {
                // (the letters after the ones of the elements with an id are the other elements: the ones of the shadow trees, the inserted ones)
                var index = Index(input[i], 64);
                if (document.GetElementById("e" + index.ToString(CultureInfo.InvariantCulture)) is not { } element)
                {
                    var elements = GetElements(document).FindAll(static element => element.Id.Length == 0 && element.LocalName != "body");
                    if (elements.Count == 0)
                        continue;

                    element = elements[Math.Max(index - StateInvalidationElementCount, 0) % elements.Count];
                }

                Change(document, removed, element, Index(input[i + 1], 20), Index(input[i + 2], 64));

                // (several changes may be updated together)
                if (input[i + 2] % 3 != 0)
                {
                    EnsureLayout();
                }
            }

            void EnsureLayout()
            {
                layoutEngine.EnsureLayout();

                // (the layout does not compute all the values: a value that is not computed yet cannot be out of date)
                if (usesDependentRules)
                {
                    _ = Describe(document, usesDependentRules);
                }
            }

            var actual = Describe(document, usesDependentRules);
            var layout = layoutEngine.Dump();
            document.IncrementElementStateVersion();
            FuzzAssert.Equal(Describe(document, usesDependentRules), actual, "The styles are not the ones of a new computation");
            FuzzAssert.Equal(layoutEngine.Dump(), layout, "The layout is not the one of a new computation");
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousStyles;
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);

        // All the rules, or one rule out of 8: an element that the invalidation misses may be collected for another rule
        static string GetRules(string[] rules, char value)
            => string.Concat(Index(value, 27) is var index && index == 0 ? rules : rules.Where((_, i) => i % 8 == index % 8));

        // (the elements of the body and of the shadow trees)
        static List<Element> GetElements(Document document)
            => [.. document.Body!.ShadowIncludingInclusiveDescendants().OfType<Element>().Where(static element => element.LocalName != "style")];

        static void Change(Document document, List<Element> removed, Element element, int change, int value)
        {
            switch (change)
            {
                case < 11:
                    var name = StateInvalidationAttributes[change];
                    if (value % 3 == 0)
                    {
                        element.RemoveAttribute(name);
                    }
                    else
                    {
                        element.SetAttribute(name, name switch
                        {
                            "class" => (string[])["a", "n", "a n", "i", "a i", "s", "a s"] is var classes ? classes[value % classes.Length] : "",
                            "style" => StateInvalidationStyles[value % StateInvalidationStyles.Length],
                            "title" => value % 2 == 0 ? "3px" : "9px",
                            _ => value % 2 == 0 ? "" : "x",
                        });
                    }

                    break;

                case 11 or 12 when element is HtmlInputElement { Type: "file" } fileInput:
                    switch (value % 4)
                    {
                        case 0:
                            fileInput.Value = "";
                            break;
                        case 1:
                            fileInput.Files = new FileList([new Dom.FileApi.File(["a"], "a.txt")]);
                            break;
                        case 2:
                            fileInput.SelectFilesFromUser([new Dom.FileApi.File(["b"], "b.txt")], []);
                            break;
                        default:
                            fileInput.SelectFilesFromUser([], []);
                            break;
                    }

                    break;

                case 11 or 12 when element is HtmlInputElement input:
                    input.Value = value % 2 == 0 ? "" : "\u05D0";
                    break;

                case 11 or 12 when element is HtmlTextAreaElement textArea:
                    textArea.Value = value % 2 == 0 ? "" : "y";
                    break;

                case 13 when element is HtmlInputElement checkedInput:
                    checkedInput.Checked = value % 2 == 0;
                    break;

                case 14 when element is HtmlInputElement validityInput:
                    validityInput.SetCustomValidity(value % 2 == 0 ? "" : "invalid");
                    break;

                case 15 when element is HtmlInputElement indeterminateInput:
                    indeterminateInput.Indeterminate = value % 2 == 0;
                    break;

                case 16 when !ReferenceEquals(element, document.Body):
                    // (a removed element may be changed, then inserted again)
                    element.Remove();
                    removed.Add(element);
                    break;

                case 18 when removed.Count > 0 && value % 2 == 0:
                    if (removed[^1] is var last && !last.Contains(element))
                    {
                        element.AppendChild(last);
                        removed.RemoveAt(removed.Count - 1);
                    }

                    break;

                case 18 when removed.Count > 0 && removed[^1].FirstElementChild is { } removedChild:
                    removedChild.Remove();
                    break;

                case 17:
                    if (element.FirstChild is Text text)
                    {
                        text.Data = value % 2 == 0 ? "" : "\u05D0";
                    }

                    break;

                default:
                    var container = document.CreateElement("div");
                    container.InnerHtml = StateInvalidationMarkups[value % StateInvalidationMarkups.Length];
                    var parent = value % 2 == 0 && element.ParentNode is { } parentNode && !ReferenceEquals(element, document.Body) ? parentNode : element;
                    parent.InsertBefore(container.FirstChild!, ReferenceEquals(parent, element) ? element.FirstChild : element);
                    break;
            }
        }

        static string Describe(Document document, bool describesPseudoElements)
        {
            var result = new StringBuilder();
            var engine = document.GetStyleEngine();
            foreach (var element in GetElements(document))
            {
                var style = engine.GetStyle(element);
                result.Append(element.LocalName).Append('#').Append(element.Id).Append(':');
                foreach (var property in StateInvalidationProperties)
                {
                    result.Append(' ').Append(style.GetComputedValue(property));
                }

                if (describesPseudoElements)
                {
                    result.Append(" ::after ").Append(document.DefaultView!.GetComputedStyle(element, "::after").GetPropertyValue("z-index"));
                }

                result.Append('\n');
            }

            return result.ToString();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStateInvalidationSeeds()
    {
        string[] values =
        [
            // The states and the attributes of the controls: :placeholder-shown, :valid, :checked, :disabled, :default
            "aaaccblncbblibcoh",
            "aaacfnbfncceaebeaebbhbbhbalhbla",
            "acafobfocabb",
            "aaanncnpcopeonb",

            // The files of a file input: :invalid, :valid
            "aaaxcbxlbxlaxmbxlixlhxmc",

            // The insertion and the removal of controls, the texts and the directionality
            "aaacsbhsdfqacsahqrhqrccqb",
            "aaaeqbesdjsceqbbsc",

            // The properties that are not inherited, and the children that inherit them
            "aaabifajbajeajhbje",
            "caabijajbljhljk",

            // The radio buttons of a group in several fieldsets: a required one, then the checked one
            "aaancbsnasnbonancd",
            "acancbsnasnbonancd",

            // The values that depend on the element, on another declaration or on the container: a sibling inserted before, the title
            // that the argument of a mixin reads, the opacity inherited by a substitution, the opacity of a container
            "awadtadkbdkedtk",
            "axadkbdkedtkdkd",
            "ayaejbejeejd",
            "azaajbmtkajdjtk",
            "cwadtadtkdqa",
            "cxadkbdkedtk",
            "cyaejbejeejd",
            "czaajbjtk",
            "bxaitaikbike",

            // A document with shadow trees: :host(), :host-context(), ::part(), ::slotted(), a class of the shadow tree, the children of the host
            "baaiihaihiiaaia",
            "baatihtiauihuiawihyihzih",
            "daajihsihsiatjbvjb",
            "baaisbjqbtshteatrhqrhfbb",

            // One rule out of 8: each kind of relation between the trees
            "bbbiihaihtihuihsihjihkih",
            "bcciihaihtihuihsihjihkih",
            "bddiihaihtihuihsihjihkih",
            "beeiihaihtihuihsihjihkih",
            "bffiihaihtihuihsihjihkih",
            "bggiihaihtihuihsihjihkih",
            "bhhiihaihtihuihsihjihkih",
            "bbiiihaihtihuihsihjihkih",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("state-invalidation-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
