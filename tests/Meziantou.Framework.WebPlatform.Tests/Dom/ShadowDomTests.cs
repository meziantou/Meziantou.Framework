using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>The shadow trees: the slots (https://dom.spec.whatwg.org/#shadow-tree-slots) and the declarative shadow roots.</summary>
public sealed class ShadowDomTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var document = _contexts.Create().Navigate("https://example.com/", _ => "<!DOCTYPE html>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static HtmlSlotElement AttachManualSlot(Element host)
    {
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, SlotAssignment = SlotAssignmentMode.Manual });
        return (HtmlSlotElement)shadowRoot.AppendChild(host.NodeDocument.CreateElement("slot"));
    }

    [Fact]
    public void SlotAssign_SignalsASlotChangeToThePreviousSlotOfAnotherTree()
    {
        var document = Load("<div id=host1><div id=node></div></div><div id=host2></div>");
        var node = document.GetElementById("node")!;
        var slot1 = AttachManualSlot(document.GetElementById("host1")!);
        var slot2 = AttachManualSlot(document.GetElementById("host2")!);
        var events = new List<string>();
        slot1.AddEventListener("slotchange", _ => events.Add("slot1"));
        slot2.AddEventListener("slotchange", _ => events.Add("slot2"));

        slot1.Assign(node);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["slot1"], events);
        Assert.Same(slot1, node.AssignedSlot);

        // The node is not a child of the host of the other slot: it is not assigned to it, but the other slot is signaled too, as
        // in the browsers
        events.Clear();
        slot2.Assign(node);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["slot1", "slot2"], events);
        Assert.Empty(slot1.AssignedNodes());
        Assert.Empty(slot2.AssignedNodes());
        Assert.Null(node.AssignedSlot);
    }

    [Fact]
    public void SlotAssign_DisconnectedSlotTakesTheNodeOfAConnectedSlot()
    {
        var document = Load("<div id=host><div id=node></div></div>");
        var node = document.GetElementById("node")!;
        var slot = AttachManualSlot(document.GetElementById("host")!);
        slot.Assign(node);
        _contexts.EventLoop.RunUntilIdle();

        var count = 0;
        slot.AddEventListener("slotchange", _ => count++);
        ((HtmlSlotElement)document.CreateElement("slot")).Assign(node);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(1, count);
        Assert.Empty(slot.AssignedNodes());
        Assert.Null(node.AssignedSlot);
    }

    [Fact]
    public void AssignedNodesFlatten_NestedSlotsInTreeOrder()
    {
        var document = Load("<div id=outer>a<span slot=other>b</span><i>c</i>d</div>");
        var outer = document.GetElementById("outer")!;

        // The inner host is in the outer shadow tree: its slot gets a slot of the outer shadow tree, whose fallback content has
        // nested slots
        var outerRoot = outer.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        outerRoot.SetHtmlUnsafe("<div id=inner>q<slot id=s1>x<slot id=s2>y<slot id=s3>z</slot></slot>w</slot>r</div>");
        var inner = outerRoot.GetElementById("inner")!;
        var innerRoot = inner.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        innerRoot.SetHtmlUnsafe("<slot id=t1>v</slot>");

        static string Describe(Node node) => node switch { Text text => text.Data, Element element => element.LocalName, _ => "?" };
        var s1 = (HtmlSlotElement)outerRoot.GetElementById("s1")!;
        var s3 = (HtmlSlotElement)outerRoot.GetElementById("s3")!;
        var t1 = (HtmlSlotElement)innerRoot.GetElementById("t1")!;
        Assert.Equal(["a", "i", "d"], s1.AssignedNodes(new AssignedNodesOptions { Flatten = true }).Select(Describe));
        Assert.Equal(["z"], s3.AssignedNodes(new AssignedNodesOptions { Flatten = true }).Select(Describe));
        Assert.Equal(["q", "a", "i", "d", "r"], t1.AssignedNodes(new AssignedNodesOptions { Flatten = true }).Select(Describe));

        // Without the light children of the outer host, the fallback content of the nested slots is used in tree order
        outer.ReplaceChildren();
        Assert.Equal(["x", "y", "z", "w"], s1.AssignedNodes(new AssignedNodesOptions { Flatten = true }).Select(Describe));
        Assert.Equal(["q", "x", "y", "z", "w", "r"], t1.AssignedNodes(new AssignedNodesOptions { Flatten = true }).Select(Describe));
    }

    [Fact]
    public void AssignedNodesFlatten_DeeplyNestedShadowHosts_DoesNotOverflowTheStack()
    {
        // Each shadow tree has a host whose child is the slot of the shadow tree: the slot of the innermost shadow tree gets the
        // slot of the enclosing shadow tree, and so on up to the light child of the outermost host
        var document = Load("<div id=host>leaf</div>");
        var host = document.GetElementById("host")!;
        HtmlSlotElement? last = null;
        for (var i = 0; i < 10_000; i++)
        {
            var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
            var nestedHost = shadowRoot.AppendChild(document.CreateElement("div"));
            last = (HtmlSlotElement)nestedHost.AppendChild(document.CreateElement("slot"));
            host = (Element)nestedHost;
        }

        var slot = last!;
        IReadOnlyList<Node>? nodes = null;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                nodes = slot.AssignedNodes(new AssignedNodesOptions { Flatten = true });
            }
#pragma warning disable CA1031 // The exception is rethrown by the test thread
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ex;
            }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(exception);
        Assert.Equal("leaf", Assert.IsType<Text>(Assert.Single(nodes!)).Data);
    }

    [Fact]
    public void SetHtmlUnsafe_DeclarativeShadowRootIsNotAttachedToTheContextElement()
    {
        var document = Load("<div id=container></div>");
        var container = document.GetElementById("container")!;

        // The template is a child of the element that precedes it in the markup
        container.SetHtmlUnsafe("<div id=host><template shadowrootmode=open><slot></slot></template>light</div>");
        var host = container.FirstElementChild!;
        Assert.NotNull(host.ShadowRoot);
        Assert.Null(host.QuerySelector("template"));

        // The template is a child of the context element (a void element has no children): the template is kept
        container.SetHtmlUnsafe("<br><template shadowrootmode=open><slot></slot></template>");
        Assert.Null(container.ShadowRoot);
        Assert.Equal("open", container.QuerySelector("template")!.GetAttribute("shadowrootmode"));
    }

    [Theory]
    [InlineData(SlotAssignmentMode.Named)]
    [InlineData(SlotAssignmentMode.Manual)]
    public void AssignedNodes_FollowTheMutations(SlotAssignmentMode mode)
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        for (var seed = 0; seed < 30; seed++)
        {
            var random = new Random(seed);
            var document = Load("<div id=host></div><div id=other></div>");
            var host = document.GetElementById("host")!;
            var other = document.GetElementById("other")!;
            var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, SlotAssignment = mode });
            string[] names = ["", "a", "b"];
            var children = Enumerable.Range(0, 12).Select(i => i % 5 == 4 ? (Node)document.CreateTextNode("t") : document.CreateElement("i")).ToArray();
            var slots = Enumerable.Range(0, 8).Select(_ => (HtmlSlotElement)document.CreateElement("slot")).ToArray();
            var shadowNodes = slots.Concat(Enumerable.Range(0, 4).Select(_ => document.CreateElement("section"))).ToArray();
            var signaled = new HashSet<HtmlSlotElement>();
            foreach (var slot in slots)
            {
                slot.AddEventListener("slotchange", e =>
                {
                    if (ReferenceEquals(e.Target, slot))
                    {
                        signaled.Add(slot);
                    }
                });
            }

            for (var step = 0; step < 150; step++)
            {
                var previous = slots.Select(slot => slot.AssignedNodes()).ToArray();
                signaled.Clear();
                switch (random.Next(8))
                {
                    case 0 or 1:
                        InsertAtRandom(random.Next(6) == 0 ? other : host, children[random.Next(children.Length)]);
                        break;

                    case 2:
                        var removed = children[random.Next(children.Length)];
                        removed.ParentNode?.RemoveChild(removed);
                        break;

                    case 3 or 4:
                        var node = shadowNodes[random.Next(shadowNodes.Length)];
                        var parent = random.Next(3) == 0 ? shadowNodes[random.Next(shadowNodes.Length)] : random.Next(8) == 0 ? other : (Node)shadowRoot;
                        if (!node.Contains(parent))
                        {
                            InsertAtRandom(parent, node);
                        }

                        break;

                    case 5:
                        shadowNodes[random.Next(shadowNodes.Length)].Remove();
                        break;

                    case 6 when mode is SlotAssignmentMode.Manual:
                        slots[random.Next(slots.Length)].Assign(children.Where(_ => random.Next(3) == 0).OrderBy(_ => random.Next()).ToArray());
                        break;

                    case 6:
                        slots[random.Next(slots.Length)].SetAttribute("name", names[random.Next(names.Length)]);
                        break;

                    default:
                        (children[random.Next(children.Length)] as Element)?.SetAttribute("slot", names[random.Next(names.Length)]);
                        break;
                }

                var treeSlots = shadowRoot.Descendants().OfType<HtmlSlotElement>().ToArray();
                for (var i = 0; i < slots.Length; i++)
                {
                    var slot = slots[i];
                    var expected = !treeSlots.Contains(slot)
                        ? []
                        : mode is SlotAssignmentMode.Manual
                        ? slot.ManuallyAssignedNodes.Where(child => ReferenceEquals(child.ParentNode, host)).ToArray()
                        : host.ChildNodes.Where(child => ReferenceEquals(treeSlots.FirstOrDefault(s => s.Name == ((child as Element)?.GetAttribute("slot") ?? "")), slot)).ToArray();
                    Assert.Equal(expected, slot.AssignedNodes());
                    foreach (var child in expected)
                    {
                        Assert.Same(slot, child is Element element ? element.AssignedSlot : ((Text)child).AssignedSlot);
                        Assert.Same(slot, child.Slottable?.AssignedSlot);
                    }
                }

                Assert.All(children, child => Assert.Equal(child.Slottable?.AssignedSlot is { } slot && slot.AssignedNodes().Contains(child), child.Slottable?.AssignedSlot is not null));
                _contexts.EventLoop.RunUntilIdle();
                for (var i = 0; i < slots.Length; i++)
                {
                    if (!previous[i].SequenceEqual(slots[i].AssignedNodes()))
                    {
                        Assert.Contains(slots[i], signaled);
                    }
                }

                void InsertAtRandom(Node target, Node inserted)
                {
                    var reference = target.ChildNodes.Where(child => !ReferenceEquals(child, inserted)).ElementAtOrDefault(random.Next(target.ChildCount + 1));
                    if (random.Next(4) == 0 && ReferenceEquals(inserted.GetRootNode(), target.GetRootNode()))
                    {
                        ((IParentNode)target).MoveBefore(inserted, reference);
                    }
                    else
                    {
                        target.InsertBefore(inserted, reference);
                    }
                }
            }
        }
#pragma warning restore CA5394
    }

    [Fact]
    public void SlotChange_OrderOfTheSignaledSlots()
    {
        var document = Load("<div id=host><i slot=a></i><i slot=b></i></div>");
        var host = document.GetElementById("host")!;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var events = new List<string>();
        shadowRoot.AddEventListener("slotchange", e => events.Add(((Element)e.Target!).Id));

        // The slots of an inserted subtree are signaled in tree order, whatever the order of their slottables
        shadowRoot.InnerHtml = "<p><slot id=b1 name=b></slot><slot id=a1 name=a></slot></p>";
        RunAndCheck("b1", "a1");

        // The first slot of a name takes the nodes of the next one
        shadowRoot.FirstChild!.InsertBefore(CreateSlot("a0", "a"), shadowRoot.FirstChild.FirstChild);
        RunAndCheck("a0", "a1");
        shadowRoot.QuerySelector("#a0")!.Remove();
        Assert.Equal(["a1"], TakeEvents());

        // A renamed slot, between the slot that it replaces and the one that replaces it
        shadowRoot.FirstChild!.AppendChild(CreateSlot("b2", "b"));
        Assert.Empty(TakeEvents());
        shadowRoot.QuerySelector("#b1")!.SetAttribute("name", "a");
        RunAndCheck("b1", "a1", "b2");

        List<string> TakeEvents()
        {
            _contexts.EventLoop.RunUntilIdle();
            var result = events.ToList();
            events.Clear();
            return result;
        }

        void RunAndCheck(params string[] expected) => Assert.Equal(expected, TakeEvents());

        Element CreateSlot(string id, string name)
        {
            var slot = document.CreateElement("slot");
            slot.Id = id;
            slot.SetAttribute("name", name);
            return slot;
        }
    }

    [Theory]
    [InlineData(SlotAssignmentMode.Named)]
    [InlineData(SlotAssignmentMode.Manual)]
    public void Slots_HostWithManyChildren(SlotAssignmentMode mode)
    {
        // Each insertion and removal only updates the slot of the node: assigning all the nodes again would take hours
        const int Count = 50_000;
        var document = Load("<div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, SlotAssignment = mode });
        var slot = (HtmlSlotElement)shadowRoot.AppendChild(document.CreateElement("slot"));
        var html = string.Concat(Enumerable.Repeat("<p></p>", Count));
        host.InnerHtml = html;
        if (mode is SlotAssignmentMode.Manual)
        {
            slot.Assign([.. host.ChildNodes]);
        }

        Assert.Equal(host.ChildNodes, slot.AssignedNodes());
        host.Prepend(document.CreateElement("b"));
        host.TextContent = "";
        Assert.Empty(slot.AssignedNodes());
    }

    [Fact]
    public void Slots_InsertionsOutsideOfTheShadowTrees()
    {
        // The tree is not visited to look for the slots
        const int Count = 200_000;
        var document = Load("<slot></slot><div id=host></div><main></main>");
        document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }).AppendChild(document.CreateElement("slot"));
        var main = document.QuerySelector("main")!;
        for (var i = 0; i < Count; i++)
        {
            main.AppendChild(document.CreateElement("p"));
        }

        Assert.Equal(Count, main.ChildNodes.Count);
    }

    [Fact]
    public void ComposedPath_EventDispatchedByAListener()
    {
        var document = Load("<div id=host></div><p id=other></p>");
        var host = document.GetElementById("host")!;
        var other = document.GetElementById("other")!;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var inner = shadowRoot.AppendChild(document.CreateElement("span"));
        var outer = new Event("outer", new EventInit { Bubbles = true, Composed = true });
        var nested = new Event("nested", new EventInit { Bubbles = true });
        var paths = new List<string>();
        string Describe(Event e) => string.Join(",", e.ComposedPath().Select(target => target switch { Element element => element.LocalName, ShadowRoot => "#shadow-root", Document => "#document", _ => "window" }));
        other.AddEventListener("nested", e => paths.Add("nested " + Describe(e) + " target " + ((Element)e.Target!).LocalName));
        host.AddEventListener("outer", e =>
        {
            paths.Add("before " + Describe(e) + " target " + ((Element)e.Target!).LocalName);
            other.DispatchEvent(nested);
            paths.Add("after " + Describe(e) + " target " + ((Element)e.Target!).LocalName);
        });

        inner.DispatchEvent(outer);
        Assert.Equal(
            [
                "before span,#shadow-root,div,body,html,#document,window target div",
                "nested p,body,html,#document,window target p",
                "after span,#shadow-root,div,body,html,#document,window target div",
            ],
            paths);
        Assert.Empty(outer.ComposedPath());
        Assert.Empty(nested.ComposedPath());
        Assert.Same(host, outer.Target);
    }
}
