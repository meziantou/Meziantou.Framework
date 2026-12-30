using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the <c>select</c> elements of the options and of the <c>selectedcontent</c> elements in deeply nested elements,
/// whose ancestors are not visited for each element (see <c>SelectAncestorCache</c>): they are compared with the ones found by
/// visiting all the ancestors.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SelectAncestorsMaxLength = 192;
    private const int NestedOptionsMaxLength = 2048;

    private static string[] SelectAncestorsTokens => ["aaa", "bab", "cba", "daa", "eab", "fac", "gba", "hac"];

    private static string[] NestedOptionsTokens =>
    [
        "<option>", "<option selected>", "<option disabled>", "</option>", "<optgroup>", "<optgroup disabled>", "</optgroup>", "<select>", "<select multiple>", "</select>", "<datalist>", "</datalist>", "<hr>",
        "<selectedcontent>", "</selectedcontent>", "<a>", "<a href=x>", "</a>", "<b>", "</b>", "<nobr>", "<p>", "</p>", "<table>", "<tr><td>", "</table>", "<template>", "</template>", "<form>", "</form>", "<button>", "</button>",
    ];

    /// <summary>
    /// Each group of 3 characters inserts, moves or removes a node. Each other node is a chain of elements: its first element is
    /// inserted, and its last one contains the other nodes. One of the parents is in another document.
    /// </summary>
    [FuzzTarget("webplatform-select-ancestors", MaxLength = SelectAncestorsMaxLength)]
    [FuzzSeedSource(nameof(GetSelectAncestorsSeeds))]
    [FuzzDictionary(nameof(SelectAncestorsTokens))]
    internal static void WebplatformSelectAncestors(string text)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div></div>");
        var shadowRoot = document.QuerySelector("div")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var otherDocument = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p></p>");
        string[] names = ["select", "select", "optgroup", "optgroup", "datalist", "hr", "selectedcontent", "div", "div", "div", "div", "div", "option", "option", "option", "option"];
        var chains = names.Select((name, index) => CreateChain(name, name is "option" ? 0 : index % 2 == 0 ? 40 : 10)).ToArray();
        Node[] parents = [document.Body!, document.CreateDocumentFragment(), shadowRoot, otherDocument.Body!, .. chains.Select(chain => chain.Last)];
        for (var i = 0; i + 2 < text.Length; i += 3)
        {
            var (first, last) = chains[Index(text[i + 1], chains.Length)];
            var parent = parents[Index(text[i + 2], parents.Length)];
            switch (Index(text[i], 8))
            {
                case 0 or 1 or 2 when !first.Contains(parent):
                    parent.InsertBefore(first, text[i] % 2 == 0 || ReferenceEquals(parent.FirstChild, first) ? null : parent.FirstChild);
                    break;

                case 3:
                    first.Remove();
                    break;

                case 4 when !first.Contains(parent) && first.IsConnected == parent.IsConnected && ReferenceEquals(first.GetRootNode(), parent.GetRootNode()) && parent is Element element:
                    element.MoveBefore(first, child: null);
                    break;

                case 5:
                    last.ToggleAttribute(((string[])["disabled", "selected", "multiple"])[Index(text[i + 2], 3)]);
                    break;

                case 6:
                    // The parser inserts the elements in the chain
                    last.AppendChild(new HtmlDocumentParser().ParseFragment("<span><option>a</option></span><option>b</option>", last));
                    if (last.ChildNodes.Length > 20)
                    {
                        last.ReplaceChildren();
                    }

                    break;

                case 7 when !first.Contains(parent):
                    // The children of a node are inserted at once
                    var fragment = last.NodeDocument.CreateDocumentFragment();
                    while (last.FirstChild is { } child)
                    {
                        fragment.AppendChild(child);
                    }

                    if (!fragment.Contains(parent))
                    {
                        parent.AppendChild(fragment);
                    }

                    break;
            }

            foreach (var root in parents.Concat(chains.Select(chain => chain.First)).Select(node => node.GetRootNode()).Distinct())
            {
                CheckSelectAncestors(root);
                CheckSelectedContents(root);
            }
        }

        (Element First, Element Last) CreateChain(string name, int wrapperCount)
        {
            var last = document.CreateElement(name);
            var first = last;
            for (var i = 0; i < wrapperCount; i++)
            {
                var wrapper = document.CreateElement("span");
                if (i % 2 == 0)
                {
                    wrapper.AppendChild(first);
                    first = wrapper;
                }
                else
                {
                    last.AppendChild(wrapper);
                    last = wrapper;
                }
            }

            return (first, last);
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    /// <summary>The markup is parsed in nested elements, as a document and as a fragment.</summary>
    [FuzzTarget("webplatform-nested-options", MaxLength = NestedOptionsMaxLength)]
    [FuzzSeedSource(nameof(GetNestedOptionsSeeds))]
    [FuzzDictionary(nameof(NestedOptionsTokens))]
    [FuzzDictionary(nameof(HtmlTokens))]
    public static void NestedOptions(string input)
    {
        var html = string.Concat(Enumerable.Repeat("<div>", 40)) + input;
        var document = HtmlDocumentParser.ParseDocument(html);
        CheckSelectAncestors(document);
        CheckSelectedContents(document);

        var fragment = new HtmlDocumentParser().ParseFragment(html, document.Body!);
        CheckSelectAncestors(fragment);
        document.Body!.AppendChild(fragment);
        CheckSelectAncestors(document);
        CheckSelectedContents(document);
    }

    /// <summary>
    /// The enabled <c>selectedcontent</c> elements are the ones found by visiting all the ancestors, and an update of a select
    /// gives all its elements the children of the selected option.
    /// </summary>
    private static void CheckSelectedContents(Node root)
    {
        var selectedContents = new List<HtmlSelectedContentElement>();
        for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (node is HtmlSelectedContentElement selectedContent)
            {
                selectedContents.Add(selectedContent);
            }
        }

        foreach (var selectedContent in selectedContents)
        {
            HtmlSelectElement? select = null;
            var disabled = false;
            for (var ancestor = selectedContent.ParentElement; ancestor is not null && !disabled; ancestor = ancestor.ParentElement)
            {
                if (ancestor is HtmlOptionElement or HtmlSelectedContentElement || (select is not null && ancestor is HtmlSelectElement))
                {
                    disabled = true;
                }
                else if (ancestor is HtmlSelectElement ancestorSelect)
                {
                    select = ancestorSelect;
                }
            }

            FuzzAssert.Equal(disabled, selectedContent.Disabled, "A selectedcontent element is disabled in an option, a selectedcontent or nested selects");
            FuzzAssert.True(ReferenceEquals(select, selectedContent.NearestSelectAncestor), "The select of a selectedcontent element is not its nearest select ancestor");
        }

        foreach (var group in selectedContents.GroupBy(selectedContent => selectedContent.NearestSelectAncestor).ToArray())
        {
            if (group.Key is not { IsMultiple: false } select)
                continue;

            FuzzAssert.Equal(group.Count(), select.SelectedContentCount, "A selectedcontent element is missing in the list of its select");
            select.UpdateDescendantSelectedContentElements();
            var option = select.GetSelectedOption();
            var childCount = 0u;
            for (var child = option?.FirstChild; child is not null; child = child.NextSibling)
            {
                childCount += HtmlSelectedContentElement.IsExcludedFromSelectedContent(child) ? 0u : 1u;
            }

            foreach (var selectedContent in group)
            {
                if (!selectedContent.Disabled && ReferenceEquals(selectedContent.GetRootNode(), root) && select.SelectedContentCopyBudget is null)
                {
                    FuzzAssert.Equal(childCount, selectedContent.ChildNodes.Length, "A selectedcontent element does not contain the children of the selected option");
                }
            }
        }
    }

    private static void CheckSelectAncestors(Node root)
    {
        for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (node is HtmlTemplateElement template)
            {
                CheckSelectAncestors(template.Content);
            }

            if (node is not HtmlOptionElement option)
                continue;

            FuzzAssert.True(ReferenceEquals(GetNearestAncestorSelect(option), option.CachedNearestAncestorSelect), "The select of an option is not its nearest ancestor select");
            FuzzAssert.Equal(IsDisabled(option), option.IsDisabled, "An option is disabled when its nearest optgroup is disabled");
        }

        static HtmlSelectElement? GetNearestAncestorSelect(HtmlOptionElement option)
        {
            var optgroupCount = 0;
            for (var ancestor = option.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                if (ancestor is HtmlSelectElement select)
                    return select;

                if (ancestor is HtmlDataListElement or HtmlHRElement or HtmlOptionElement or HtmlSelectedContentElement || (ancestor is HtmlOptGroupElement && ++optgroupCount == 2))
                    return null;
            }

            return null;
        }

        static bool IsDisabled(HtmlOptionElement option)
        {
            if (option.HasAttribute("disabled"))
                return true;

            for (var ancestor = option.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                if (ancestor is HtmlOptGroupElement)
                    return ancestor.HasAttribute("disabled");

                if (ancestor is HtmlSelectElement or HtmlDataListElement or HtmlHRElement or HtmlOptionElement)
                    return false;
            }

            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSelectAncestorsSeeds()
    {
        string[] values =
        [
            // Options in a chain, which is inserted in a select, moved to another one, and removed
            "aha" + "aml" + "anl" + "aaa" + "ahe" + "aba" + "ehf" + "dha" + "aol" + "aha",

            // Nested chains built from the innermost one, then an ancestor in the middle is removed
            "amm" + "aim" + "ajn" + "akn" + "anm" + "aae" + "ake" + "dja" + "aom" + "ajg",

            // Optgroups in optgroups, a datalist, an hr and a selectedcontent
            "aaa" + "ace" + "amg" + "fca" + "adg" + "anh" + "fda" + "aei" + "aoi" + "afa" + "apj" + "aga" + "amk" + "dda",

            // A chain adopted by another document, changed there, and adopted again
            "aha" + "aml" + "aad" + "ahe" + "ail" + "anm" + "ahd" + "dia" + "aha" + "aol",

            // A shadow tree, a fragment, and the parser
            "aac" + "ahe" + "ghl" + "amc" + "ahb" + "ghl" + "hha" + "gha" + "aha" + "dha",

            // A selectedcontent in a datalist of a select, whose options are selected, moved into it, and removed
            "aaa" + "aee" + "agi" + "ame" + "ane" + "fmb" + "fnb" + "eng" + "emk" + "eme" + "dma" + "eha" + "ege" + "dea",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("select-ancestors-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedOptionsSeeds()
    {
        string[] values =
        [
            "x<option>a<option>b<optgroup><option>c",
            "<select><option>a<optgroup disabled><option selected>b</select><option>c",
            "<select><div><span><option>a</span><option>b</div><datalist><option>c</datalist><option>d</select>",
            "<table><option>a<tr><td><select><table><option>b</table></select><option>c",
            "<b><p><option>a</option></b><option>b</p><select><b><p><option>c</b><option>d",
            "<template><select><option>a</template><option>b",
            "<select><button><selectedcontent></selectedcontent></button><option>a<option selected>b</select>",
            "x<a>a<a>b<p><a>c</p><a href=x>d<div></a>e</div><nobr>f<nobr>g",
            "<form><option>a</form><button><option>b<button><option>c",
            "<select><datalist><selectedcontent>x</selectedcontent><datalist><selectedcontent></selectedcontent></datalist></datalist><option selected>a<option selected>",
            "<select><option>a</option><table><tr><td><selectedcontent>x</selectedcontent></td><selectedcontent>y</selectedcontent></table><option selected><script></script></option>",
            "<select><selectedcontent>x</selectedcontent><option selected></option><b><p><selectedcontent>y</b>z<option selected>b<i>c</i>",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("nested-options-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
