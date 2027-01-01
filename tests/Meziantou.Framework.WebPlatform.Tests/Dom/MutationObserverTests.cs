using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class MutationObserverTests
{
    [Fact]
    public void AttributeFilter_IsCopiedByObserve()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var div = document.QuerySelector("div")!;
        var observer = new MutationObserver((_, _) => { });
        string[] filter = ["title"];
        var options = new MutationObserverInit { AttributeFilter = filter };
        observer.Observe(div, options);

        filter[0] = "lang";
        div.SetAttribute("title", "a");
        div.SetAttribute("lang", "a");
        Assert.Equal(["title"], observer.TakeRecords().Select(record => record.AttributeName));

        observer.Observe(div, options);
        div.SetAttribute("title", "b");
        div.SetAttribute("lang", "b");
        Assert.Equal(["lang"], observer.TakeRecords().Select(record => record.AttributeName));
    }

    [Fact]
    public void ActiveTemplateAttributeFilter_IsCopiedByObserve()
    {
        string[] filter = ["data-a"];
        var records = StreamPatch("<template for='x' data-a='1' data-b='2'><b></b></template>", new MutationObserverInit { ActiveTemplateAttributeFilter = filter, Subtree = true }, afterObserve: () => filter[0] = "data-b");
        Assert.Equal(["data-a"], records[0].Attributes!.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdoptNode_AttachedAttributeQueuesOneRecord(bool sameDocument)
    {
        var document = HtmlDocumentParser.ParseDocument("<div title=a></div>");
        var div = document.QuerySelector("div")!;
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(div, new MutationObserverInit { Attributes = true, AttributeOldValue = true });
        (sameDocument ? document : HtmlDocumentParser.ParseDocument("")).AdoptNode(div.GetAttributeNode("title")!);
        Assert.Equal([("title", "a")], observer.TakeRecords().Select(record => (record.AttributeName, record.OldValue)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObservedNode_AdoptedIntoADocumentWithoutObservers_QueuesRecords(bool explicitAdoption)
    {
        var source = HtmlDocumentParser.ParseDocument("<div></div>");
        var root = source.QuerySelector("div")!;
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(root, new MutationObserverInit { ChildList = true, Subtree = true, Attributes = true });

        var destination = HtmlDocumentParser.ParseDocument("");
        if (explicitAdoption)
        {
            destination.AdoptNode(root);
        }
        else
        {
            destination.Body!.AppendChild(root);
        }

        var child = destination.CreateElement("p");
        root.AppendChild(child);
        child.SetAttribute("id", "a");
        Assert.Equal(["childList", "attributes"], observer.TakeRecords().Select(record => record.Type));
    }

    [Fact]
    public void Normalize_AppendsAndRemovesTheSiblingsOneByOne()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var root = document.QuerySelector("div")!;
        foreach (var data in (string[])["", "a", "", "b", "c"])
        {
            root.AppendChild(document.CreateTextNode(data));
        }

        var last = root.LastChild!;
        var range = document.CreateRange();
        range.SetStart(last, 1);
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(root, new MutationObserverInit { ChildList = true, CharacterData = true, CharacterDataOldValue = true, Subtree = true });
        root.Normalize();

        Assert.Equal("abc", Assert.Single(root.ChildNodes).TextContent);
        Assert.Equal(["childList:", "childList:", "characterData:a", "childList:", "characterData:ab", "childList:"], observer.TakeRecords().Select(record => record.Type + ":" + record.OldValue));
        Assert.Same(root.FirstChild, range.StartContainer);
        Assert.Equal(3u, range.StartOffset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Normalize_UpdatesTheRangesWithOrWithoutObserver(bool observe)
    {
        // Without observer, the data of the siblings is appended at once
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var root = document.QuerySelector("div")!;
        foreach (var data in (string[])["x", "", "a", "", "bc", "d"])
        {
            root.AppendChild(document.CreateTextNode(data));
        }

        var start = document.CreateRange();
        start.SetStart(root.ChildNodes[4], 1);
        var empty = document.CreateRange();
        empty.SetStart(root.ChildNodes[3], 0);
        var parent = document.CreateRange();
        parent.SetStart(root, 5);
        var end = document.CreateRange();
        end.SetStart(root.ChildNodes[0], 1);
        if (observe)
        {
            new MutationObserver((_, _) => { }).Observe(root, new MutationObserverInit { CharacterData = true, Subtree = true });
        }

        root.Normalize();

        var text = Assert.Single(root.ChildNodes);
        Assert.Equal("xabcd", text.TextContent);
        Assert.Equal((text, 3u), (start.StartContainer, start.StartOffset));
        Assert.Equal((text, 2u), (empty.StartContainer, empty.StartOffset)); // In the parent, then before "bc"
        Assert.Equal((text, 4u), (parent.StartContainer, parent.StartOffset));
        Assert.Equal((text, 1u), (end.StartContainer, end.StartOffset));
    }

    [Fact]
    public void Normalize_NestedElements()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var root = document.QuerySelector("div")!;
        var parent = root;
        for (var i = 0; i < 10; i++)
        {
            foreach (var data in (string[])["", "a", "", "b"])
            {
                parent.AppendChild(document.CreateTextNode(data));
            }

            var child = document.CreateElement("p");
            parent.AppendChild(child);
            parent.AppendChild(document.CreateTextNode("c"));
            parent.AppendChild(document.CreateTextNode(""));
            parent = child;
        }

        root.Normalize();
        for (var element = root; element.FirstElementChild is { } child; element = child)
        {
            Assert.Equal(["ab", "P", "c"], element.ChildNodes.Select(node => node is Element ? node.NodeName : node.TextContent));
        }

        Assert.Null(parent.FirstChild);
    }

    [Fact]
    public void Disconnect_ForgetsTheObservedNodes()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var div = document.QuerySelector("div")!;
        var observer = new MutationObserver((_, _) => { });
        var options = new MutationObserverInit { ChildList = true };
        observer.Observe(div, options);
        observer.Disconnect();

        // The list of the observed nodes does not grow: 100,000 nodes would be copied for each call
        const int Count = 100_000;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
        {
            observer.Observe(div, options);
            observer.Disconnect();
        }

        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - allocated) / Count, 0, 1000);
        div.AppendChild(document.CreateElement("p"));
        Assert.Empty(observer.TakeRecords());
        observer.Observe(div, options);
        div.AppendChild(document.CreateElement("p"));
        Assert.Single(observer.TakeRecords());
    }

    [Fact]
    public void ObserverOfAnotherDocument_DoesNotObserveTheDocument()
    {
        var observed = HtmlDocumentParser.ParseDocument("<div></div>");
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(observed, new MutationObserverInit { ChildList = true, Subtree = true });

        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        document.Body!.AppendChild(document.CreateElement("p"));
        Assert.Empty(observer.TakeRecords());

        observed.Body!.AppendChild(observed.CreateElement("p"));
        Assert.Single(observer.TakeRecords());
    }

    private static (string? Status, int Added, int Removed, IReadOnlyDictionary<string, string>? Attributes)[] StreamPatch(string html, MutationObserverInit options, string markers = "<?start name='x'>old<?end>", Action? afterObserve = null)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div>" + markers + "</div>");
        var target = document.QuerySelector("div")!;
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(target, options);
        afterObserve?.Invoke();
        var writer = target.StreamAppendHtmlUnsafe();
        writer.Write(html);
        writer.Close();
        return observer.TakeRecords().Select(record => (record.ActiveTemplateStatus, (int)record.AddedNodes.Length, (int)record.RemovedNodes.Length, record.ActiveTemplateAttributes)).ToArray();
    }

    [Fact]
    public void ActiveTemplate_RecordsExposeTheStatusAndTheFilteredAttributes()
    {
        var records = StreamPatch("<template for='x' data-a='1' data-b='2'><b></b><i></i></template>", new MutationObserverInit { ActiveTemplateAttributeFilter = ["data-a"], Subtree = true });

        Assert.Equal(["start", "update", "update", "end", "end"], records.Select(record => record.Status));
        Assert.Equal((0, 1), (records[0].Added, records[0].Removed));
        Assert.Equal((1, 0), (records[1].Added, records[1].Removed));
        var attributes = records[0].Attributes!;
        Assert.Equal("data-a=1", string.Join(' ', attributes.Select(attribute => attribute.Key + "=" + attribute.Value)));
        Assert.All(records, record => Assert.Same(attributes, record.Attributes));
    }

    [Fact]
    public void ActiveTemplate_EmptyPatch_QueuesARecordWithoutNodes()
    {
        var records = StreamPatch("<template for='x'></template>", new MutationObserverInit { ActiveTemplateAttributeFilter = [] }, "<?marker name='x'>");
        Assert.Equal(["start", "end"], records.Select(record => record.Status));
        Assert.Equal((0, 0), (records[0].Added, records[0].Removed));
        Assert.Empty(records[0].Attributes!);
    }

    [Fact]
    public void ActiveTemplate_ObserverWithoutFilter_HasNoTemplateRecords()
    {
        var records = StreamPatch("<template for='x'></template>", new MutationObserverInit { ChildList = true }, "<?marker name='x'>");
        var record = Assert.Single(records);
        Assert.Null(record.Status);
        Assert.Null(record.Attributes);
        Assert.Equal((0, 1), (record.Added, record.Removed));
    }

    [Fact]
    public void ActiveTemplate_FilterWithoutChildList_Throws()
    {
        var document = HtmlDocumentParser.ParseDocument("<div></div>");
        var observer = new MutationObserver((_, _) => { });
        Assert.Throws<TypeErrorException>(() => observer.Observe(document, new MutationObserverInit { ChildList = false, Attributes = true, ActiveTemplateAttributeFilter = [] }));
    }
}
