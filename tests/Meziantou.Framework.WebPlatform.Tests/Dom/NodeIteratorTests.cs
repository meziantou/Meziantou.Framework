using Meziantou.Framework.WebPlatform.Dom;
using Range = Meziantou.Framework.WebPlatform.Dom.Range;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class NodeIteratorTests
{
    private sealed class DelegateFilter(Func<Node, ushort> filter) : INodeFilter
    {
        public ushort AcceptNode(Node node) => filter(node);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Filter_CatchesTheExceptionOfANestedTraversal(bool previous)
    {
        var document = HtmlDocumentParser.ParseDocument("<div><i></i><b></b></div>");
        var root = document.QuerySelector("div")!;
        NodeIterator? iterator = null;
        var exceptions = new List<string>();
        iterator = document.CreateNodeIterator(root, NodeFilter.ShowAll, new DelegateFilter(_ =>
        {
            // (at the start, previousNode() ends the traversal without running the filter)
            try
            {
                if (previous)
                {
                    iterator!.PreviousNode();
                }
                else
                {
                    iterator!.NextNode();
                }
            }
            catch (DomException exception)
            {
                exceptions.Add(exception.Name);
            }

            return NodeFilter.FilterAccept;
        }));

        Assert.Same(root, iterator.NextNode());
        Assert.Same(root, iterator.ReferenceNode);
        Assert.False(iterator.PointerBeforeReferenceNode);
        Assert.Equal(["I", "B", null], [iterator.NextNode()?.NodeName, iterator.NextNode()?.NodeName, iterator.NextNode()?.NodeName]);
        Assert.Equal(["B", "I", "DIV", null], [iterator.PreviousNode()?.NodeName, iterator.PreviousNode()?.NodeName, iterator.PreviousNode()?.NodeName, iterator.PreviousNode()?.NodeName]);
        Assert.NotEmpty(exceptions);
        Assert.All(exceptions, name => Assert.Equal("InvalidStateError", name));
    }

    [Fact]
    public void Filter_NestedTraversalThenRemovalOfTheCandidate()
    {
        var document = HtmlDocumentParser.ParseDocument("<div><i></i><b></b></div>");
        var root = document.QuerySelector("div")!;
        NodeIterator? iterator = null;
        iterator = document.CreateNodeIterator(root, NodeFilter.ShowAll, new DelegateFilter(node =>
        {
            Assert.Throws<DomException>(() => iterator!.NextNode());
            if (node.NodeName == "I")
            {
                ((Element)node).Remove();
            }

            return NodeFilter.FilterAccept;
        }));

        Assert.Same(root, iterator.NextNode());
        Assert.Equal("I", iterator.NextNode()?.NodeName);
        Assert.Same(root, iterator.ReferenceNode);
        Assert.Equal("B", iterator.NextNode()?.NodeName);
    }

    [Fact]
    public void Filter_ThatThrowsDoesNotMoveTheIterator()
    {
        var document = HtmlDocumentParser.ParseDocument("<div><i></i></div>");
        var root = document.QuerySelector("div")!;
        var throws = true;
        var iterator = document.CreateNodeIterator(root, NodeFilter.ShowAll, new DelegateFilter(_ => throws ? throw new InvalidOperationException("filter") : NodeFilter.FilterAccept));
        Assert.Equal("filter", Assert.Throws<InvalidOperationException>(() => iterator.NextNode()).Message);
        Assert.True(iterator.PointerBeforeReferenceNode);
        throws = false;
        Assert.Same(root, iterator.NextNode());
        Assert.Equal("I", iterator.NextNode()?.NodeName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreRemovingSteps_AfterTheRootIsAdopted(bool explicitAdoption)
    {
        var source = HtmlDocumentParser.ParseDocument("<div><i></i><b></b></div>");
        var root = source.QuerySelector("div")!;
        var iterator = source.CreateNodeIterator(root);
        Assert.Same(root, iterator.NextNode());
        var removed = (Element)iterator.NextNode()!;
        Assert.Equal("I", removed.NodeName);

        var destination = HtmlDocumentParser.ParseDocument("");
        if (explicitAdoption)
        {
            destination.AdoptNode(root);
            Assert.Same(destination, root.OwnerDocument);
        }
        else
        {
            destination.Body!.AppendChild(root);
        }

        removed.Remove();
        Assert.Same(root, iterator.ReferenceNode);
        Assert.Equal("B", iterator.NextNode()?.NodeName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveRanges_FollowTheAdoptedNodes(bool explicitAdoption)
    {
        var source = HtmlDocumentParser.ParseDocument("<div><p>abc</p><b></b></div><i>x</i>");
        var div = source.QuerySelector("div")!;
        var otherRange = source.CreateRange();
        otherRange.SelectNodeContents(source.QuerySelector("i")!);

        // The boundary points of a range leave a node that is removed from its parent: the adopted node has no parent
        div.Remove();
        var range = source.CreateRange();
        range.SetStart(div.FirstChild!.FirstChild!, 2);
        range.SetEnd(div, 2);

        // The other range stays in the source document
        var destination = HtmlDocumentParser.ParseDocument("");
        if (explicitAdoption)
        {
            destination.AdoptNode(div);
        }
        else
        {
            destination.Body!.AppendChild(div);
        }

        Assert.Same(destination, div.OwnerDocument);
        ((Text)div.FirstChild!.FirstChild!).DeleteData(0, 1);
        Assert.Equal(1u, range.StartOffset);
        div.InsertBefore(destination.CreateElement("u"), div.FirstChild);
        Assert.Equal(3u, range.EndOffset);
        div.QuerySelector("p")!.Remove();
        Assert.Same(div, range.StartContainer);
        Assert.Equal(1u, range.StartOffset);
        Assert.Equal(2u, range.EndOffset);

        source.QuerySelector("i")!.AppendChild(source.CreateElement("s"));
        ((Text)source.QuerySelector("i")!.FirstChild!).Remove();
        Assert.Equal(0u, otherRange.EndOffset);
    }

    [Fact]
    public void LiveRangesAndNodeIterators_UpdatedOnAnotherThread()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<body><div id=h><i>1</i><i>2</i><i>3</i></div>");
        var h = document.GetElementById("h")!;
        Range range = null!;
        Range selectionRange = null!;
        NodeIterator iterator = null!;
        RunOnNewThread(() =>
        {
            range = document.CreateRange();
            range.SetStart(h, 1);
            range.SetEnd(h, 3);
            selectionRange = document.CreateRange();
            selectionRange.SelectNode(h.LastChild!);
            context.Window.GetSelection()!.AddRange(selectionRange);
            iterator = document.CreateNodeIterator(h);
            iterator.NextNode();
            iterator.NextNode();
        });

        for (var i = 1u; i <= 3; i++)
        {
            RunOnNewThread(() => context.Window.SetTimeout(() => h.InsertBefore(document.CreateElement("b"), h.FirstChild), 0));
            RunOnNewThread(() => context.EventLoop.WaitForNextTimerAsync().GetAwaiter().GetResult());
            RunOnNewThread(() => context.EventLoop.RunUntilIdle());
            Assert.Equal((1 + i, 3 + i), (range.StartOffset, range.EndOffset));
            Assert.Equal((2 + i, 3 + i), (selectionRange.StartOffset, selectionRange.EndOffset));
            Assert.Equal(2 + i, context.Window.GetSelection()!.AnchorOffset);
        }

        var reference = (Element)iterator.ReferenceNode;
        Assert.Equal("1", reference.TextContent);
        RunOnNewThread(reference.Remove);
        Assert.Equal("B", iterator.ReferenceNode.NodeName);
        Assert.Equal((3u, 5u), (range.StartOffset, range.EndOffset));

        static void RunOnNewThread(Action action)
        {
            Exception? exception = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
            });
            thread.Start();
            thread.Join();
            Assert.Null(exception);
        }
    }

    [Fact]
    public void LiveRanges_UpdatedAfterAnUnaffectedRange()
    {
        // The range of another document is registered first: the mutations do not change it, and the index of the child is
        // computed for the second range only
        var other = HtmlDocumentParser.ParseDocument("<p></p>");
        var otherRange = other.CreateRange();
        otherRange.SetStart(other.Body!, 0);

        var document = HtmlDocumentParser.ParseDocument("<div><i></i><b></b><u></u></div>");
        var div = document.QuerySelector("div")!;
        var range = document.CreateRange();
        range.SetStart(div, 2);
        range.SetEnd(div, 3);

        div.InsertBefore(document.CreateElement("s"), div.FirstChild);
        Assert.Equal(3u, range.StartOffset);
        Assert.Equal(4u, range.EndOffset);

        div.QuerySelector("b")!.Remove();
        Assert.Same(div, range.StartContainer);
        Assert.Equal(2u, range.StartOffset);
        Assert.Equal(3u, range.EndOffset);

        var u = div.QuerySelector("u")!;
        range.SetStart(u, 0);
        u.Remove();
        Assert.Same(div, range.StartContainer);
        Assert.Equal(2u, range.StartOffset);
        Assert.Equal(2u, range.EndOffset);

        Assert.Same(other.Body, otherRange.StartContainer);
        Assert.Equal(0u, otherRange.StartOffset);
    }
}
