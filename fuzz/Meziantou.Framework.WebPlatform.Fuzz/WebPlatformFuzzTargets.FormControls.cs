using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the relations between the form controls that are kept up to date when the tree changes, instead of being
/// computed from the tree: each group of 3 characters of the input inserts, moves or removes a node, or changes an attribute or
/// the state of a control. After each one, the radio button groups, the selected options of the selects and the labels of the
/// controls are compared with the ones computed from the whole tree.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int FormControlsMaxLength = 192;

    private static string[] FormControlsTokens => ["aaa", "bab", "cba", "daa", "eab", "fac", "gba", "hac", "iaa", "jab"];

    [FuzzTarget("webplatform-form-controls", MaxLength = FormControlsMaxLength)]
    [FuzzSeedSource(nameof(GetFormControlsSeeds))]
    [FuzzDictionary(nameof(FormControlsTokens))]
    internal static void WebplatformFormControls(string text)
    {
        // The parser associates the controls with a form that is not their ancestor
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><table><form><tr><td><input type=radio name=a><input type=radio name=a></table>");
        string[] names = ["form", "form", "select", "select", "optgroup", "optgroup", "option", "option", "option", "option", "input", "input", "input", "input", "label", "label", "div", "div"];
        Element[] nodes = [.. names.Select(name => document.CreateElement(name)), .. document.QuerySelectorAll<Element>("form, input")];
        foreach (var input in nodes.OfType<HtmlInputElement>())
        {
            input.Type = "radio";
            input.Name = "a";
        }

        Node[] parents = [document.Body!, document.CreateDocumentFragment(), .. nodes];
        for (var i = 0; i + 2 < text.Length; i += 3)
        {
            var node = nodes[Index(text[i + 1], nodes.Length)];
            var parent = parents[Index(text[i + 2], parents.Length)];
            switch (Index(text[i], 10))
            {
                case 0 or 1 or 2 when !node.Contains(parent):
                    parent.InsertBefore(node, text[i] % 2 == 0 || ReferenceEquals(parent.FirstChild, node) ? null : parent.FirstChild);
                    break;

                case 3:
                    node.Remove();
                    break;

                case 4 when !node.Contains(parent) && node.IsConnected == parent.IsConnected && ReferenceEquals(node.GetRootNode(), parent.GetRootNode()):
                    MoveBefore(parent, node);
                    break;

                case 5:
                    node.ToggleAttribute(((string[])["disabled", "selected", "checked", "required", "multiple"])[Index(text[i + 2], 5)]);
                    break;

                case 6:
                    node.SetAttribute(((string[])["id", "form", "for", "name"])[Index(text[i + 2], 4)], text[i + 2] % 3 == 0 ? "a" : "b");
                    break;

                case 7:
                    (node as HtmlInputElement)?.Checked = text[i + 2] % 4 != 0;
                    (node as HtmlOptionElement)?.Selected = text[i + 2] % 4 != 0;
                    (node as HtmlSelectElement)?.SelectedIndex = Index(text[i + 2], 5) - 1;
                    break;

                case 8:
                    (node as HtmlInputElement)?.Type = text[i + 2] % 3 == 0 ? "checkbox" : "radio";
                    (node as HtmlFormElement)?.Reset();
                    break;

                case 9 when !node.Contains(parent):
                    // The children of a node are inserted at once
                    var fragment = document.CreateDocumentFragment();
                    while (node.FirstChild is { } child)
                    {
                        fragment.AppendChild(child);
                    }

                    parent.AppendChild(fragment);
                    break;
            }

            Check();
        }

        void Check()
        {
            var controls = nodes.OfType<HtmlElement>().ToArray();
            foreach (var radio in nodes.OfType<HtmlInputElement>().Where(input => input.Type == "radio"))
            {
                var group = radio.Name.Length == 0 ? [] : nodes.OfType<HtmlInputElement>().Where(other => other.Type == "radio" && other.Name == radio.Name && ReferenceEquals(other.Form, radio.Form) && ReferenceEquals(other.GetRootNode(), radio.GetRootNode())).ToArray();
                var isChecked = radio.Checked || Array.Exists(group, other => other.Checked);
                FuzzAssert.Equal(!isChecked, radio.Matches(":indeterminate"), "A radio button is indeterminate when no radio button of its group is checked");
                FuzzAssert.Equal(!isChecked && Array.Exists(group, other => other.Required), radio.Validity.ValueMissing, "A radio button is missing when its group is required, and none is checked");
            }

            foreach (var select in nodes.OfType<HtmlSelectElement>())
            {
                var options = select.Options.Cast<HtmlOptionElement>().ToArray();
                var selected = Array.FindAll(options, option => option.Selected);
                FuzzAssert.True(select.Multiple || selected.Length <= 1, "A select has several selected options");
                FuzzAssert.True(selected.SequenceEqual(select.SelectedOptions.Cast<HtmlOptionElement>()), "The selected options are not the options that are selected");
                FuzzAssert.Equal(Array.FindIndex(options, option => option.Selected), select.SelectedIndex, "The selected index is not the index of the first selected option");
                FuzzAssert.Equal(selected.FirstOrDefault()?.Value ?? "", select.Value, "The value is not the value of the first selected option");
                for (var i = 0; i < options.Length; i++)
                {
                    FuzzAssert.Equal(i, options[i].Index, "The index of an option is not its position");
                }
            }

            foreach (var control in controls)
            {
                var labels = control switch { HtmlInputElement input => input.Labels, HtmlSelectElement select => select.Labels, _ => null };
                if (labels is null)
                    continue;

                var expected = nodes.OfType<HtmlLabelElement>().Where(label => ReferenceEquals(label.Control, control) && ReferenceEquals(label.GetRootNode(), control.GetRootNode())).ToHashSet<Node>();
                FuzzAssert.True(expected.SetEquals(labels) && expected.Count == labels.Count, "The labels of a control are not the labels whose control is this element");
            }
        }

        static void MoveBefore(Node parent, Element node)
        {
            switch (parent)
            {
                case Element element:
                    element.MoveBefore(node, child: null);
                    break;
                case DocumentFragment fragment:
                    fragment.MoveBefore(node, child: null);
                    break;
            }
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormControlsSeeds()
    {
        string[] values =
        [
            // Checked radio buttons in the body, then in a form, removed, and inserted with their parent
            "aka" + "ala" + "hkb" + "hlb" + "aaa" + "akc" + "hkb" + "dka" + "aqb" + "aks" + "als" + "hkb" + "hlb" + "aqa",

            // The options of a select, in a disabled group, moved to another select
            "aca" + "age" + "ahe" + "hhb" + "aee" + "aig" + "fea" + "dga" + "dha" + "fea" + "ada" + "aef" + "hcc" + "feb" + "eef",

            // The labels of a control: an ancestor, and a for attribute
            "aoa" + "akq" + "apa" + "gpc" + "gka" + "dka" + "aka" + "ako" + "ika" + "acq",

            // A form attribute, and the ID of a form that changes
            "aaa" + "aba" + "akc" + "ala" + "hkb" + "hlb" + "glb" + "gaa" + "gba" + "dla" + "gla",

            // The controls that the parser associated with a form: checked, then in another form, moved, and the form is removed
            "hsb" + "htb" + "aaa" + "akc" + "hkb" + "asc" + "ata" + "hsb" + "dra" + "hkb" + "hsb",
            "aka" + "hkb" + "hsb" + "hta" + "gsd" + "gsb" + "esa" + "dta" + "ata" + "grb" + "dra" + "ara",

            // Several selected options, and a select that is not multiple any more
            "aca" + "fce" + "age" + "ahe" + "aie" + "hgb" + "hhb" + "hib" + "fce" + "fgb" + "jca" + "ice",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("form-controls-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
