using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Range = Meziantou.Framework.WebPlatform.Dom.Range;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the state that the DOM keeps up to date when the tree changes, instead of computing it from the tree: each
/// group of 3 characters of the input inserts or removes a node, or changes the name of a slot or of a slottable. After each
/// one, the assigned nodes of the slots, the positions of the children and the contents of a live range are compared with the
/// ones computed from the whole tree, as the specification does.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int DomMutationsMaxLength = 193;

    private static readonly string[] DomMutationsSlotNames = ["", "a", "b"];

    private static string[] DomMutationsTokens => ["n", "m", "aaa", "bab", "cba", "daa", "eab", "fac", "gba", "hac"];

    [FuzzTarget("webplatform-dom-mutations", MaxLength = DomMutationsMaxLength)]
    [FuzzSeedSource(nameof(GetDomMutationsSeeds))]
    [FuzzDictionary(nameof(DomMutationsTokens))]
    internal static void WebplatformDomMutations(string text)
    {
        if (text.Length == 0)
            return;

        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div></div><p></p>");
        var host = document.QuerySelector("div")!;
        var other = document.QuerySelector("p")!;
        var mode = text[0] == 'm' ? SlotAssignmentMode.Manual : SlotAssignmentMode.Named;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, SlotAssignment = mode });

        // Slots and other elements that contain them, then children of the host
        var slots = Enumerable.Range(0, 5).Select(_ => (HtmlSlotElement)document.CreateElement("slot")).ToArray();
        Node[] shadowNodes = [.. slots, document.CreateElement("section"), document.CreateElement("section")];
        Node[] children = [document.CreateElement("i"), document.CreateTextNode("t"), document.CreateElement("b"), document.CreateElement("u"), document.CreateTextNode("s"), document.CreateComment("c")];
        Node[] parents = [host, shadowRoot, other, .. shadowNodes, children[0]];
        Node[] nodes = [.. shadowNodes, .. children];
        var range = document.CreateRange();
        range.SelectNodeContents(host);
        for (var i = 1; i + 2 < text.Length; i += 3)
        {
            var node = nodes[Index(text[i + 1], nodes.Length)];
            switch (Index(text[i], 8))
            {
                case 0 or 1 or 2:
                    var parent = parents[Index(text[i + 2], parents.Length)];
                    if (!node.Contains(parent) && !(node.Contains(host) && ReferenceEquals(parent.GetRootNode(), shadowRoot)))
                    {
                        parent.InsertBefore(node, parent.ChildNodes.Where(child => !ReferenceEquals(child, node)).ElementAtOrDefault(text[i + 2] / parents.Length % 4));
                    }

                    break;

                case 3:
                    node.ParentNode?.RemoveChild(node);
                    break;

                case 4:
                    slots[Index(text[i + 1], slots.Length)].SetAttribute("name", DomMutationsSlotNames[Index(text[i + 2], DomMutationsSlotNames.Length)]);
                    break;

                case 5:
                    (node as Element)?.SetAttribute("slot", DomMutationsSlotNames[Index(text[i + 2], DomMutationsSlotNames.Length)]);
                    break;

                case 6 when mode is SlotAssignmentMode.Manual:
                    slots[Index(text[i + 1], slots.Length)].Assign(children.Where((child, index) => child is Element or Text && ((text[i + 2] >> index) & 1) != 0).ToArray());
                    break;

                default:
                    CheckRange(range, document, parents[Index(text[i + 1], parents.Length)], parents[Index(text[i + 2], parents.Length)]);
                    break;
            }

            CheckTree();
        }

        void CheckTree()
        {
            var treeSlots = Descendants(shadowRoot).OfType<HtmlSlotElement>().ToArray();
            foreach (var slot in slots)
            {
                IEnumerable<Node> expected = [];
                if (treeSlots.Contains(slot))
                {
                    expected = mode is SlotAssignmentMode.Manual
                        ? slot.ManuallyAssignedNodes.Where(child => ReferenceEquals(child.ParentNode, host))
                        : host.ChildNodes.Where(child => child is Element or Text && ReferenceEquals(slot, treeSlots.FirstOrDefault(s => s.Name == ((child as Element)?.GetAttribute("slot") ?? ""))));
                }

                FuzzAssert.True(expected.SequenceEqual(slot.AssignedNodes()), "The assigned nodes of a slot are not the slottables of the host that have its name");
            }

            foreach (var parent in parents)
            {
                var position = 0;
                foreach (var child in parent.ChildNodes)
                {
                    FuzzAssert.Equal(position, child.GetIndex(), "The index of a child is not its position");
                    FuzzAssert.True(ReferenceEquals(child, parent.GetChildAt((uint)position)), "The child at a position is another one");
                    position++;
                }
            }

            FuzzAssert.True(range.StartOffset <= range.StartContainer.ChildNodes.Length || range.StartContainer is CharacterData, "The start of the live range is outside of its container");
            FuzzAssert.True(range.EndOffset <= range.EndContainer.ChildNodes.Length || range.EndContainer is CharacterData, "The end of the live range is outside of its container");
            FuzzAssert.True(ReferenceEquals(range.StartContainer.GetRootNode(), range.EndContainer.GetRootNode()), "The ends of the live range are in two trees");
        }

        // The contents of the range are the text of the nodes between its ends, whatever the operation that reads them
        static void CheckRange(Range range, Document document, Node start, Node end)
        {
            range.SetStart(start, 0);
            range.SetEnd(end, (uint)end.ChildNodes.Length);
            var root = range.StartContainer.GetRootNode();
            var expected = string.Concat(Descendants(root).OfType<Text>().Where(node => range.ComparePoint(node, 0) == 0 && range.ComparePoint(node, node.Length) == 0).Select(node => node.Data));
            FuzzAssert.Equal(expected, range.ToString(), "The text of the range is not the text of its nodes");
            var clone = document.CreateElement("div");
            clone.AppendChild(range.CloneContents());
            FuzzAssert.Equal(expected, clone.TextContent, "The text of the clone of the contents is not the text of the range");
        }

        static IEnumerable<Node> Descendants(Node node) => node.ChildNodes.SelectMany(child => Descendants(child).Prepend(child));

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDomMutationsSeeds()
    {
        string[] values =
        [
            // Slots inserted before and after the children of the host, renamed, and removed
            "n" + "aab" + "aha" + "aia" + "abb" + "eab" + "fhb" + "daa" + "ebb" + "dha",

            // A subtree with slots of the same name
            "n" + "aha" + "aja" + "aaf" + "abf" + "afb" + "acb" + "eba" + "dfa" + "afb" + "daa",

            // The slottables are assigned manually, in another order than the tree order
            "m" + "aab" + "abb" + "gao" + "aha" + "aja" + "aia" + "gbn" + "daa" + "aab" + "dia" + "aka",

            // Ranges whose ends are in different subtrees
            "n" + "aab" + "afb" + "abf" + "aha" + "aia" + "hba" + "haa" + "hbf" + "hai" + "dfa" + "hbb",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("dom-mutations-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
