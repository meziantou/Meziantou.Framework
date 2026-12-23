using Meziantou.Framework.WebPlatform.Dom;
using Range = Meziantou.Framework.WebPlatform.Dom.Range;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class SelectionTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var document = _contexts.Create().Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static Text GetText(Document document, string id) => (Text)document.GetElementById(id)!.FirstChild!;

    private static List<string> RecordSelectionChangeEvents(EventTarget target)
    {
        var events = new List<string>();
        target.AddEventListener("selectionchange", e => events.Add($"{e.Type} bubbles={e.Bubbles}"));
        return events;
    }

    [Fact]
    public void WindowFind_SelectsTheNextMatch()
    {
#pragma warning disable WEBPLATEXP0028 // window.find() is not specified
        var document = Load("<p id=a>Find me, then find ME</p><p id=b>a<b>bc</b>d</p><div inert>me inert</div><p id=c>wordy word</p>");
        var window = document.DefaultView!;
        var selection = document.GetSelection()!;

        Assert.True(window.Find("me"));
        Assert.Equal(("Find me, then find ME", 5u, 7u), (selection.AnchorNode!.TextContent, selection.AnchorOffset, selection.FocusOffset));

        // The next search starts after the selection; the case is ignored unless the search is case-sensitive
        Assert.True(window.Find("me"));
        Assert.Equal(19u, selection.AnchorOffset);
        Assert.False(window.Find("me"));
        Assert.True(window.Find("me", wrapAround: true));
        Assert.Equal(5u, selection.AnchorOffset);
        Assert.False(window.Find("ME", caseSensitive: true, backwards: true));
        Assert.True(window.Find("ME", caseSensitive: true));
        Assert.Equal(19u, selection.AnchorOffset);

        // A match spans the inline elements, not the blocks; the inert nodes are not searched
        selection.RemoveAllRanges();
        Assert.True(window.Find("abcd"));
        Assert.Equal("abcd", selection.ToString());
        Assert.False(window.Find("inert"));
        Assert.False(window.Find(""));

        Assert.True(window.Find("word", wholeWord: true));
        Assert.Equal(6u, selection.AnchorOffset);
        Assert.True(window.Find("word", backwards: true));
        Assert.Equal(0u, selection.AnchorOffset);
#pragma warning restore WEBPLATEXP0028
    }

    [Fact]
    public void WindowFind_InShadowTree_ContinuesAfterTheMatch()
    {
#pragma warning disable WEBPLATEXP0028 // window.find() is not specified
        var document = Load("<div id=host></div><p>shadow</p>");
        var root = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        root.AppendChild(document.CreateTextNode("shadow"));
        var window = document.DefaultView!;

        // The selection does not hold a range of a shadow tree: the next search starts after the match anyway
        Assert.True(window.Find("shadow"));
        Assert.Equal(0u, document.GetSelection()!.RangeCount);
        Assert.True(window.Find("shadow"));
        Assert.Equal(1u, document.GetSelection()!.RangeCount);
        Assert.False(window.Find("shadow"));
#pragma warning restore WEBPLATEXP0028
    }

    [Fact]
    public void RenderedBoundaryPoints_AcrossShadowTrees()
    {
        // The anchor and the focus of setBaseAndExtent() in different trees are kept for the rendering, in shadow-including
        // tree order; the live range of the selection is collapsed at the focus
        var document = Load("<p id=a>outer</p><div id=host1></div><div id=host2></div>");
        Node outer = GetText(document, "a");
        var root1 = document.GetElementById("host1")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var root2 = document.GetElementById("host2")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        Node inner1 = root1.AppendChild(document.CreateTextNode("inner1"));
        Node inner2 = root2.AppendChild(document.CreateTextNode("inner2"));
        var selection = document.GetSelection()!;

        selection.SetBaseAndExtent(inner2, 3, inner1, 2);
        Assert.Equal((inner1, 2u, inner2, 3u), selection.GetRenderedBoundaryPoints());

        selection.SetBaseAndExtent(outer, 1, root2, 1);
        Assert.Equal((outer, 1u, (Node)root2, 1u), selection.GetRenderedBoundaryPoints());

        // The points are compared in shadow-including tree order: a shadow tree is before the children of its host
        Assert.Equal(AbstractRange.BoundaryPointPosition.Before, AbstractRange.CompareComposedPoints(outer, 5, inner1, 0));
        Assert.Equal(AbstractRange.BoundaryPointPosition.After, AbstractRange.CompareComposedPoints(inner2, 0, inner1, 6));
        Assert.Equal(AbstractRange.BoundaryPointPosition.Before, AbstractRange.CompareComposedPoints(inner1, 0, document.GetElementById("host1")!, 0));
        Assert.Equal(AbstractRange.BoundaryPointPosition.After, AbstractRange.CompareComposedPoints(document.Body!, 3, inner2, 0));

        // The points are forgotten when the selection changes
        selection.Collapse(outer, 2);
        Assert.Equal((outer, 2u, outer, 2u), selection.GetRenderedBoundaryPoints());
        selection.RemoveAllRanges();
        Assert.Null(selection.GetRenderedBoundaryPoints());
    }

    [Fact]
    public void Range_CloneAndExtractContents_UpdateTheAttributesOfTheProcessingInstructions()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var div = document.QuerySelector("div")!;
        var instruction = document.CreateProcessingInstruction("pi", "a=\"1\" x=\"2\"");
        div.AppendChild(instruction);
        div.AppendChild(document.CreateElement("span"));

        var range = document.CreateRange();
        range.SetStart(instruction, 0);
        range.SetEnd(instruction, 5);
        var clone = Assert.IsType<ProcessingInstruction>(range.CloneContents().FirstChild);
        Assert.Equal("a=\"1\"", clone.Data);
        Assert.Equal(["a"], clone.GetAttributeNames());

        range.SetStart(instruction, 6);
        range.SetEnd(div, 2);
        var extracted = Assert.IsType<ProcessingInstruction>(range.ExtractContents().FirstChild);
        Assert.Equal(["x"], extracted.GetAttributeNames());
        Assert.Equal(["a"], instruction.GetAttributeNames());
    }

    [Fact]
    public void Range_Contents_FollowTheStepsOfTheSpecification()
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        for (var seed = 0; seed < 1500; seed++)
        {
            var (range, root) = CreateRandomRange(seed);
            var (expectedRange, expectedRoot) = CreateRandomRange(seed);
            var text = "";
            if (ReferenceEquals(range.StartContainer, range.EndContainer) && range.StartContainer is Text)
            {
                text = ((Text)range.StartContainer).Data.Substring((int)range.StartOffset, (int)(range.EndOffset - range.StartOffset));
            }
            else
            {
                text += range.StartContainer is Text start ? start.Data.Substring((int)range.StartOffset) : "";
                text += string.Concat(Descendants(root).Where(node => IsContained(range, node)).OfType<Text>().Select(node => node.Data));
                text += range.EndContainer is Text end ? end.Data.Substring(0, (int)range.EndOffset) : "";
            }

            Assert.Equal(text, range.ToString());

            var clone = Describe(range.CloneContents());
            Assert.Equal(Describe(expectedRoot), Describe(root));
            var expected = Describe(ExtractBySteps(expectedRange));
            Assert.Equal(expected, clone);
            if (seed % 2 == 0)
            {
                Assert.Equal(expected, Describe(range.ExtractContents()));
            }
            else
            {
                range.DeleteContents();
            }

            Assert.Equal(Describe(expectedRoot), Describe(root));
            Assert.Equal(DescribeBoundary(expectedRange), DescribeBoundary(range));
        }

        static (Range Range, Element Root) CreateRandomRange(int seed)
        {
            var random = new Random(seed);
            var document = HtmlDocumentParser.ParseDocument("");
            var root = document.CreateElement("root");
            var nodes = new List<Node> { root };
            for (var i = random.Next(1, 40); i > 0; i--)
            {
                Node node = random.Next(6) switch
                {
                    0 or 1 => document.CreateTextNode(new string((char)('a' + (i % 26)), random.Next(4))),
                    2 => document.CreateComment("c" + i),
                    _ => document.CreateElement("e" + i),
                };
                var parents = nodes.Where(parent => parent is Element).ToArray();
                var target = parents[random.Next(2) == 0 ? ^1 : random.Next(parents.Length)];
                target.InsertBefore(node, target.ChildNodes.ElementAtOrDefault(random.Next(5)));
                nodes.Add(node);
            }

            var range = document.CreateRange();
            var first = nodes[random.Next(nodes.Count)];
            var second = nodes[random.Next(nodes.Count)];
            range.SetStart(first, (uint)random.Next((int)GetNodeLength(first) + 1));
            var other = document.CreateRange();
            other.SetStart(second, (uint)random.Next((int)GetNodeLength(second) + 1));
            if (range.CompareBoundaryPoints(Range.StartToStart, other) <= 0)
            {
                range.SetEnd(other.StartContainer, other.StartOffset);
            }
            else
            {
                range.SetStart(other.StartContainer, other.StartOffset);
            }

            return (range, root);
        }

        // https://dom.spec.whatwg.org/#concept-range-extract, step by step
        static DocumentFragment ExtractBySteps(Range range)
        {
            var document = range.StartContainer.OwnerDocument!;
            var fragment = document.CreateDocumentFragment();
            if (range.Collapsed)
                return fragment;

            var (startNode, startOffset, endNode, endOffset) = (range.StartContainer, range.StartOffset, range.EndContainer, range.EndOffset);
            if (ReferenceEquals(startNode, endNode) && startNode is CharacterData)
            {
                fragment.AppendChild(ExtractData(startNode, startOffset, endOffset - startOffset));
                return fragment;
            }

            var commonAncestor = startNode;
            while (!commonAncestor.Contains(endNode))
            {
                commonAncestor = commonAncestor.ParentNode!;
            }

            var children = commonAncestor.ChildNodes.ToArray();
            var first = startNode.Contains(endNode) ? null : children.First(child => child.Contains(startNode));
            var last = endNode.Contains(startNode) ? null : children.Last(child => child.Contains(endNode));
            var contained = children.Where(child => IsContained(range, child)).ToArray();
            var (newNode, newOffset) = (startNode, startOffset);
            if (!startNode.Contains(endNode))
            {
                var reference = startNode;
                while (!reference.ParentNode!.Contains(endNode))
                {
                    reference = reference.ParentNode;
                }

                (newNode, newOffset) = (reference.ParentNode, (uint)Array.IndexOf(reference.ParentNode.ChildNodes.ToArray(), reference) + 1);
            }

            if (first is CharacterData)
            {
                fragment.AppendChild(ExtractData(startNode, startOffset, GetNodeLength(startNode) - startOffset));
            }
            else if (first is not null)
            {
                ExtractSubrange(first, (startNode, startOffset), (first, GetNodeLength(first)));
            }

            foreach (var child in contained)
            {
                fragment.AppendChild(child);
            }

            if (last is CharacterData)
            {
                fragment.AppendChild(ExtractData(endNode, 0, endOffset));
            }
            else if (last is not null)
            {
                ExtractSubrange(last, (last, 0), (endNode, endOffset));
            }

            range.SetStart(newNode, newOffset);
            range.SetEnd(newNode, newOffset);
            return fragment;

            void ExtractSubrange(Node child, (Node Node, uint Offset) start, (Node Node, uint Offset) end)
            {
                var clone = fragment.AppendChild(child.CloneNode());
                var subrange = document.CreateRange();
                subrange.SetStart(start.Node, start.Offset);
                subrange.SetEnd(end.Node, end.Offset);
                clone.AppendChild(ExtractBySteps(subrange));
            }

            static Node ExtractData(Node node, uint offset, uint count)
            {
                var clone = (CharacterData)node.CloneNode();
                clone.Data = ((CharacterData)node).SubstringData(offset, count);
                ((CharacterData)node).ReplaceData(offset, count, "");
                return clone;
            }
        }

        static uint GetNodeLength(Node node) => node is CharacterData data ? data.Length : (uint)node.ChildNodes.Length;

        static bool IsContained(Range range, Node node) => range.ComparePoint(node, 0) == 0 && range.ComparePoint(node, GetNodeLength(node)) == 0
            && !ReferenceEquals(node, range.StartContainer) && !ReferenceEquals(node, range.EndContainer);

        static IEnumerable<Node> Descendants(Node node) => node.ChildNodes.SelectMany(child => Descendants(child).Prepend(child));

        static string Describe(Node node) => node is CharacterData data ? $"'{data.Data}'" : $"{node.NodeName}({string.Join(",", node.ChildNodes.Select(Describe))})";

        static string DescribeBoundary(Range range) => $"{range.StartContainer.NodeName} {range.StartOffset} {range.EndContainer.NodeName} {range.EndOffset}";
#pragma warning restore CA5394
    }

    [Fact]
    public void Range_ManySiblings()
    {
        // Comparing the position of each sibling with the boundary points would take tens of minutes
        const int Count = 200_000;
        var document = Load("<body>" + string.Concat(Enumerable.Repeat("a<br>", Count / 2)));
        var body = document.Body!;
        var range = document.CreateRange();
        range.SetStart(body.FirstChild!, 1);
        range.SetEnd(body, Count - 1);
        Assert.Equal((Count / 2) - 1, range.ToString().Length);
        Assert.Equal((uint)(Count - 1), range.CloneContents().ChildNodes.Length);

        document.GetSelection()!.AddRange(range);
        Assert.Equal((Count / 2) - 1, document.GetSelection()!.ToString().Count(c => c == 'a'));

        range.DeleteContents();
        Assert.Equal(2u, body.ChildNodes.Length);
    }

    [Fact]
    public void Range_DeepTree()
    {
        const int Depth = 20_000;
        var document = HtmlDocumentParser.ParseDocument("");
        var node = document.CreateElement("i");
        var innermost = node;
        for (var i = 0; ; i++)
        {
            innermost.AppendChild(document.CreateTextNode("x"));
            if (i == Depth - 1)
                break;

            var child = document.CreateElement("i");
            innermost.AppendChild(child);
            innermost.AppendChild(document.CreateTextNode("y"));
            innermost = child;
        }

        var text = document.CreateTextNode("ab");
        innermost.AppendChild(text);
        innermost.AppendChild(document.CreateTextNode("y"));

        var range = document.CreateRange();
        range.SetStart(node, 0);
        range.SetEnd(text, 1);
        Assert.Equal(new string('x', Depth) + "a", range.ToString());
        Assert.Equal(range.ToString(), range.CloneContents().TextContent);
        range.DeleteContents();
        Assert.Equal("b" + new string('y', Depth), node.TextContent);

        range.SetStart(text, 0);
        range.SetEnd(node, (uint)node.ChildNodes.Length);
        Assert.Equal("b" + new string('y', Depth), range.ExtractContents().TextContent);
        Assert.Equal("", node.TextContent);
    }

    [Fact]
    public void ChildPositions_FollowTheMutations()
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        var random = new Random(1);
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var div = document.QuerySelector("div")!;
        var expected = new List<Node>();
        for (var step = 0; step < 400; step++)
        {
            for (var i = random.Next(4); i >= 0; i--)
            {
                if (expected.Count > 0 && random.Next(4) == 0)
                {
                    var index = random.Next(expected.Count);
                    div.RemoveChild(expected[index]);
                    expected.RemoveAt(index);
                }
                else
                {
                    var index = random.Next(expected.Count + 1);
                    var child = document.CreateElement("i");
                    div.InsertBefore(child, index == expected.Count ? null : expected[index]);
                    expected.Insert(index, child);
                }
            }

            // The positions are requested once, or often enough to be kept
            for (var i = random.Next(2) * random.Next(200); i >= 0 && expected.Count > 0; i--)
            {
                var a = random.Next(expected.Count);
                var b = random.Next(expected.Count);
                Assert.Equal(a, expected[a].GetIndex());
                Assert.Same(expected[b], div.GetChildAt((uint)b));
                var expectedPosition = a == b ? 0 : a < b ? Node.DocumentPositionFollowing : Node.DocumentPositionPreceding;
                Assert.Equal((ushort)expectedPosition, expected[a].CompareDocumentPosition(expected[b]));
            }

            Assert.Null(div.GetChildAt((uint)expected.Count));
        }
#pragma warning restore CA5394
    }

    [Fact]
    public void GetSelection_RequiresBrowsingContext()
    {
        var document = Load("<p>text</p>");
        var selection = document.GetSelection();
        Assert.NotNull(selection);
        Assert.Same(selection, document.GetSelection());
        Assert.Same(selection, document.DefaultView!.GetSelection());
        Assert.Equal(0u, selection.RangeCount);
        Assert.Equal("None", selection.Type);
        Assert.Equal("none", selection.Direction);
        Assert.True(selection.IsCollapsed);

        Assert.Null(HtmlDocumentParser.ParseDocument("<p>text</p>").GetSelection());
    }

    [Fact]
    public void AddRange_KeepsReference()
    {
        var document = Load("<p id=p>hello world</p>");
        var selection = document.GetSelection()!;
        var text = GetText(document, "p");
        var range = document.CreateRange();
        range.SetStart(text, 0);
        range.SetEnd(text, 5);

        selection.AddRange(range);
        Assert.Same(range, selection.GetRangeAt(0));
        Assert.Equal("hello", selection.ToString());
        Assert.Equal("Range", selection.Type);
        Assert.Equal("forward", selection.Direction);
        Assert.Same(text, selection.AnchorNode);
        Assert.Equal(0u, selection.AnchorOffset);
        Assert.Equal(5u, selection.FocusOffset);

        // The range is not replaced: modifying it modifies the selection
        range.SetStart(text, 6);
        range.SetEnd(text, 11);
        Assert.Equal("world", selection.ToString());

        // A second range is ignored
        selection.AddRange(document.CreateRange());
        Assert.Same(range, selection.GetRangeAt(0));
        Assert.Throws<DomException>(() => selection.GetRangeAt(1));

        Assert.Throws<DomException>(() => selection.RemoveRange(document.CreateRange()));
        selection.RemoveRange(range);
        Assert.Equal(0u, selection.RangeCount);
    }

    [Fact]
    public void AddRange_IgnoresRangesOutsideTheDocument()
    {
        var document = Load("<p>text</p>");
        var selection = document.GetSelection()!;
        var range = document.CreateRange();
        range.SelectNodeContents(document.CreateElement("div"));

        selection.AddRange(range);
        Assert.Equal(0u, selection.RangeCount);
    }

    [Fact]
    public void SetBaseAndExtent_Backwards()
    {
        var document = Load("<p id=p>hello world</p>");
        var selection = document.GetSelection()!;
        var text = GetText(document, "p");

        selection.SetBaseAndExtent(text, 5, text, 0);
        Assert.Equal("backward", selection.Direction);
        Assert.Equal(5u, selection.AnchorOffset);
        Assert.Equal(0u, selection.FocusOffset);
        Assert.Equal(0u, selection.GetRangeAt(0).StartOffset);
        Assert.Equal(5u, selection.GetRangeAt(0).EndOffset);
        Assert.Equal("hello", selection.ToString());

        Assert.Throws<DomException>(() => selection.SetBaseAndExtent(text, 100, text, 0));
    }

    [Fact]
    public void CollapseAndExtend()
    {
        var document = Load("<p id=p>hello world</p>");
        var selection = document.GetSelection()!;
        var text = GetText(document, "p");

        Assert.Throws<DomException>(() => selection.Extend(text, 1));

        selection.Collapse(text, 8);
        Assert.Equal("Caret", selection.Type);
        Assert.True(selection.IsCollapsed);
        var collapsedRange = selection.GetRangeAt(0);

        selection.Extend(text, 2);
        Assert.NotSame(collapsedRange, selection.GetRangeAt(0));
        Assert.Equal("backward", selection.Direction);
        Assert.Equal(8u, selection.AnchorOffset);
        Assert.Equal(2u, selection.FocusOffset);
        Assert.Equal("llo wo", selection.ToString());

        selection.CollapseToStart();
        Assert.Equal(2u, selection.AnchorOffset);
        Assert.True(selection.IsCollapsed);

        selection.Collapse(null);
        Assert.Equal(0u, selection.RangeCount);
        Assert.Throws<DomException>(selection.CollapseToEnd);
    }

    [Fact]
    public void SelectAllChildren_ContainsNodeAndDeleteFromDocument()
    {
        var document = Load("<div id=d><b>a</b><i>b</i></div><p id=outside>c</p>");
        var selection = document.GetSelection()!;
        var div = document.GetElementById("d")!;

        selection.SelectAllChildren(div);
        Assert.Equal(0u, selection.GetRangeAt(0).StartOffset);
        Assert.Equal(2u, selection.GetRangeAt(0).EndOffset);
        Assert.True(selection.ContainsNode(div.FirstChild!));
        Assert.False(selection.ContainsNode(document.GetElementById("outside")!, allowPartialContainment: true));

        selection.SetBaseAndExtent(div.LastChild!.FirstChild!, 0, div.LastChild!.FirstChild!, 1);
        Assert.True(selection.ContainsNode(div.LastChild!.FirstChild!));
        Assert.False(selection.ContainsNode(div.LastChild!));
        Assert.True(selection.ContainsNode(div.LastChild!, allowPartialContainment: true));
        Assert.False(selection.ContainsNode(div.FirstChild!, allowPartialContainment: true));

        selection.SelectAllChildren(div);

        selection.DeleteFromDocument();
        Assert.Equal(0u, div.ChildNodes.Length);
        Assert.True(selection.IsCollapsed);
    }

    [Fact]
    public void SelectionRange_IsLive()
    {
        var document = Load("<p id=p><b>a</b><i>b</i><u>c</u></p>");
        var selection = document.GetSelection()!;
        var p = document.GetElementById("p")!;

        selection.SetBaseAndExtent(p, 1, p, 3);
        ((Element)p.FirstChild!).Remove();
        Assert.Equal(0u, selection.AnchorOffset);
        Assert.Equal(2u, selection.FocusOffset);

        // The selection is not in the document tree anymore
        selection.GetRangeAt(0).SelectNodeContents(document.CreateElement("div"));
        Assert.Equal(0u, selection.RangeCount);
        Assert.Null(selection.AnchorNode);
        Assert.Equal("None", selection.Type);
    }

    [Fact]
    public void GetComposedRanges_RescopesShadowTrees()
    {
        var document = Load("<div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadowRoot.AppendChild(document.CreateTextNode("hello"));
        var selection = document.GetSelection()!;

        selection.SetBaseAndExtent(shadowRoot.FirstChild!, 1, shadowRoot.FirstChild!, 3);

        // As in Chrome and Firefox, the anchor and the focus in a shadow tree are exposed
        Assert.Equal(1u, selection.RangeCount);
        Assert.Same(shadowRoot.FirstChild, selection.AnchorNode);
        Assert.Same(selection, shadowRoot.GetSelection());

        var range = Assert.Single(selection.GetComposedRanges());
        Assert.Same(document.Body, range.StartContainer);
        Assert.Equal(0u, range.StartOffset);
        Assert.Same(document.Body, range.EndContainer);
        Assert.Equal(1u, range.EndOffset);

        range = Assert.Single(selection.GetComposedRanges(new GetComposedRangesOptions { ShadowRoots = [shadowRoot] }));
        Assert.Same(shadowRoot.FirstChild, range.StartContainer);
        Assert.Equal(1u, range.StartOffset);
        Assert.Equal(3u, range.EndOffset);
    }

    [Fact]
    public void SelectionChange_IsCoalescedAndOnlyFiredOnChange()
    {
        var document = Load("<p id=p>hello</p>");
        var selection = document.GetSelection()!;
        var text = GetText(document, "p");
        var events = RecordSelectionChangeEvents(document);

        selection.SetBaseAndExtent(text, 0, text, 1);
        selection.SetBaseAndExtent(text, 0, text, 2);
        Assert.Empty(events);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["selectionchange bubbles=False"], events);

        // Same selection
        selection.SetBaseAndExtent(text, 0, text, 2);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Single(events);

        // Mutation of the range by a Range method or by the DOM
        selection.GetRangeAt(0).SetEnd(text, 3);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(2, events.Count);

        text.Data = "";
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(3, events.Count);

        selection.RemoveAllRanges();
        selection.RemoveAllRanges();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(4, events.Count);
    }

    [Fact]
    public void SelectionChange_FiredOnTextControls()
    {
        var document = Load("<input id=i value=hello><textarea id=t>hello</textarea>");
        var input = (HtmlInputElement)document.GetElementById("i")!;
        var textArea = (HtmlTextAreaElement)document.GetElementById("t")!;
        var events = RecordSelectionChangeEvents(document.Body!);

        input.SetSelectionRange(1, 2);
        input.SetSelectionRange(1, 3);
        textArea.Select();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["selectionchange bubbles=True", "selectionchange bubbles=True"], events);

        input.SetSelectionRange(1, 3);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void ToString_ExcludesTheTextThatCannotBeSelected()
    {
        var document = Load("""
            <div id=basic>a<span style="user-select: none">b</span>c</div>
            <div id=nested>start <span style="user-select: none">unselectable <b>nested</b> text</span> end</div>
            <div id=container style="user-select: none"><span style="user-select: text">selectable</span> unselectable <span style="user-select: text">text</span></div>
            """);
        var selection = document.GetSelection()!;

        selection.SelectAllChildren(document.GetElementById("basic")!);
        Assert.Equal("ac", selection.ToString());

        selection.SelectAllChildren(document.GetElementById("nested")!);
        Assert.Equal("start  end", selection.ToString());

        selection.SelectAllChildren(document.GetElementById("container")!);
        Assert.Equal("selectabletext", selection.ToString());
        Assert.Equal("selectable unselectable text", ((HtmlElement)document.GetElementById("container")!).InnerText);
    }

    [Fact]
    public void Collapse_FocusesTheEditingHost()
    {
        var document = Load("<button id=button></button><div contenteditable id=host1>a</div><div contenteditable id=host2>b<span contenteditable=false>c</span></div>");
        var button = (HtmlElement)document.GetElementById("button")!;
        var host1 = document.GetElementById("host1")!;
        var host2 = document.GetElementById("host2")!;
        var selection = document.GetSelection()!;
        button.Focus();

        selection.Collapse(host1, 0);
        Assert.Same(host1, document.ActiveElement);

        selection.SetBaseAndExtent(host2.FirstChild!, 0, host2.FirstChild!, 1);
        Assert.Same(host2, document.ActiveElement);

        // The selection that is not in an editing host does not move the focus
        button.Focus();
        selection.Collapse(document.Body, 0);
        Assert.Same(button, document.ActiveElement);
        selection.Collapse(host2.LastChild!, 0);
        Assert.Same(button, document.ActiveElement);
    }
}
