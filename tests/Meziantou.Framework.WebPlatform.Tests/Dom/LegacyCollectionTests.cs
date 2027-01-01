using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

public sealed class LegacyCollectionTests
{
    [Fact]
    public void DocumentAll()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><a name=foo></a><div name=foo></div><p id=foo></p><img name=bar>");
        var all = document.All;
        Assert.Same(all, document.All);
        Assert.Equal(7u, all.Length); // html, head, body, a, div, p, img
        Assert.Equal("HTML", all[0u]!.TagName);

        // a and p match "foo", div is not an all-named element
        var foo = all.NamedItem("foo")!.Value.HtmlCollection!;
        Assert.Equal(2u, foo.Length);
        Assert.Equal("IMG", all["bar"]!.Value.Element!.TagName);
        Assert.Equal("HTML", all.Item("0")!.Value.Element!.TagName);
        Assert.Null(all.Item());
        Assert.Null(all.Item("100"));
        Assert.Null(all.NamedItem(""));
        Assert.Equal(["foo", "bar"], all.GetSupportedPropertyNames());
    }

    [Fact]
    public void DocumentAll_SupportedPropertyNames_FollowTheChanges()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><a id=x name=y></a><div id=y name=z></div><img id=x name=w>");
        var names = (ISupportedPropertyNames)document.All;
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(["x", "y", "w"], document.All.GetSupportedPropertyNames());
            Assert.True(names.IsSupportedPropertyName("y"));
            Assert.False(names.IsSupportedPropertyName("z"));
            Assert.Equal(2u, document.All.NamedItem("y")!.Value.HtmlCollection!.Length);
        }

        document.QuerySelector("div")!.Id = "z";
        Assert.Equal(["x", "y", "z", "w"], document.All.GetSupportedPropertyNames());
        document.QuerySelector("a")!.Remove();
        Assert.Equal(["z", "x", "w"], document.All.GetSupportedPropertyNames());
        Assert.False(names.IsSupportedPropertyName("y"));
        Assert.Null(document.All.NamedItem("y"));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(40)]
    public void Attributes_SupportedPropertyNames(int count)
    {
        var document = HtmlDocumentParser.ParseDocument("<p></p>");
        var element = document.QuerySelector("p")!;
        for (var i = 0; i < count; i++)
        {
            element.SetAttribute("a" + i, "");
        }

        // An attribute with an uppercase letter is not a supported name of an HTML element
        element.SetAttributeNS("urn:x", "Upper", "");
        element.SetAttributeNS("urn:x", "a1", "");
        var names = (ISupportedPropertyNames)element.Attributes;
        var expected = Enumerable.Range(0, count).Select(i => "a" + i).ToArray();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(expected, element.Attributes.GetSupportedPropertyNames());
            Assert.True(names.IsSupportedPropertyName("a1"));
            Assert.False(names.IsSupportedPropertyName("Upper"));
            Assert.False(names.IsSupportedPropertyName("b"));
        }

        element.RemoveAttribute("a0");
        element.SetAttribute("b", "");
        Assert.False(names.IsSupportedPropertyName("a0"));
        Assert.True(names.IsSupportedPropertyName("b"));
        element.SetAttributeNodeNS(document.CreateAttribute("c"));
        Assert.True(names.IsSupportedPropertyName("c"));
    }

    [Fact]
    public void Form_ManyControls()
    {
        // Each name was looked up in the whole document
        const int Count = 40_000;
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><form id=f>" + string.Concat(Enumerable.Range(0, Count).Select(i => $"<input name=n{i}>")) + "</form>" + string.Concat(Enumerable.Repeat("<p></p>", Count)));
        var form = (HtmlFormElement)document.GetElementById("f")!;
        var names = (ISupportedPropertyNames)form;
        Assert.Equal(Enumerable.Range(0, Count).Select(i => "n" + i), form.GetSupportedPropertyNames());
        for (var i = 0; i < Count; i++)
        {
            var name = "n" + i;
            Assert.True(names.IsSupportedPropertyName(name));
            Assert.Same(form.Elements[(uint)i], form.Elements.NamedItem(name)!.Value.Element);
            Assert.True(((ISupportedPropertyNames)document.All).IsSupportedPropertyName(name));
        }
    }

    [Fact]
    public void Form_AssociatedElements_FollowTheChanges()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><input id=before name=before form=f><form id=f><div><input name=a><input type=image name=i></div><img name=pic></form><form id=g></form><input id=after name=after>");
        var f = (HtmlFormElement)document.GetElementById("f")!;
        var g = (HtmlFormElement)document.GetElementById("g")!;
        Check(["before", "a"], []);
        Assert.Equal(["before", "a", "pic"], f.GetSupportedPropertyNames());

        var after = document.GetElementById("after")!;
        after.SetAttribute("form", "f");
        Check(["before", "a", "after"], []);
        after.SetAttribute("form", "g");
        Check(["before", "a"], ["after"]);
        document.GetElementById("before")!.RemoveAttribute("form");
        Check(["a"], ["after"]);

        // The input is an element of the form again once it is not an image
        var image = document.QuerySelector("[name=i]")!;
        image.SetAttribute("type", "text");
        Check(["a", "i"], ["after"]);
        image.SetAttribute("type", "image");
        Check(["a"], ["after"]);

        // The form with an identifier changes
        g.Id = "h";
        Check(["a"], []);
        g.Id = "g";
        Check(["a"], ["after"]);
        g.Prepend(document.QuerySelector("[name=a]")!);
        Check([], ["a", "after"]);

        // A past name still gives the element
        var a = g["a"]!.Value.Element!;
        a.SetAttribute("name", "renamed");
        Assert.Same(a, g["a"]!.Value.Element);
        Assert.Same(a, g["renamed"]!.Value.Element);
        Assert.Contains("a", g.GetSupportedPropertyNames());
        a.Remove();
        Assert.Null(g["a"]);
        Assert.Equal(["after"], g.GetSupportedPropertyNames());

        void Check(string[] expectedOfF, string[] expectedOfG)
        {
            for (var i = 0; i < 4; i++)
            {
                Assert.Equal(expectedOfF, f.Elements.Select(element => element.GetAttribute("name")!));
                Assert.Equal(expectedOfG, g.Elements.Select(element => element.GetAttribute("name")!));
                Assert.All(expectedOfF, name => Assert.NotNull(f[name]));
                Assert.All(expectedOfG, name => Assert.NotNull(g[name]));
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(500)]
    public void DomTokenList_IgnoresDuplicatesAndKeepsOrder(int count)
    {
        var tokens = Enumerable.Range(0, count).Select(i => "t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p></p>");
        var element = document.QuerySelector("p")!;
        element.ClassName = string.Join(" \t", tokens.Concat(tokens.Reverse()).Append("T0"));

        Assert.Equal([.. tokens, "T0"], element.ClassList);
        Assert.Same(element, document.GetElementsByClassName(element.ClassName)[0u]);
    }

    [Fact]
    public void HtmlCollection_Live()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li class=a>1</li><li>2</li></ul><table><tr><td>x</td></tr></table>");
        var ul = document.QuerySelector("ul")!;
        var children = ul.Children;
        var items = document.GetElementsByTagName("li");
        var byClass = document.GetElementsByClassName("a");
        var rows = ((HtmlTableElement)document.QuerySelector("table")!).Rows;
        Assert.Equal(2u, children.Length);
        Assert.Equal(2u, items.Length);
        Assert.Equal(1u, byClass.Length);
        Assert.Equal(1u, rows.Length);

        // The changes of the attributes and of the texts only update the collections that depend on them
        children[1u]!.ClassName = "a";
        children[0u]!.TextContent = "one";
        Assert.Equal(2u, byClass.Length);
        Assert.Equal(["one", "2"], items.Select(item => item.TextContent));

        // The insertions and the removals update all of them
        ul.AppendChild(document.CreateElement("li"));
        Assert.Equal(3u, children.Length);
        Assert.Equal(3u, items.Length);
        ul.FirstElementChild!.Remove();
        Assert.Equal(["2", ""], children.Select(item => item.TextContent));
        Assert.Equal(["2", ""], items.Select(item => item.TextContent));
        Assert.Equal(1u, byClass.Length);
        document.QuerySelector("tbody")!.AppendChild(document.CreateElement("tr"));
        Assert.Equal(2u, rows.Length);
        ul.AppendChild(document.CreateTextNode("text"));
        Assert.Equal(2u, children.Length);

        // An element of another document
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        other.Body!.AppendChild(ul);
        Assert.Equal(2u, children.Length);
        Assert.Equal(0u, items.Length);
        ul.AppendChild(other.CreateElement("li"));
        Assert.Equal(3u, children.Length);
    }

    [Fact]
    public void HtmlCollection_AdoptedByAnotherDocumentAndBack()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var div = document.CreateElement("div");
        var items = div.GetElementsByTagName("li");
        Assert.Equal(0u, items.Length);

        // The element changes in the other document, then comes back in its document, whose tree did not change
        other.AdoptNode(div);
        div.AppendChild(other.CreateElement("li"));
        document.AdoptNode(div);
        Assert.Equal(1u, items.Length);
    }

    [Fact]
    public void Collections_OfAttributes_AdoptedByAnotherDocumentAndBack()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var div = document.CreateElement("div");
        div.InnerHtml = "<p></p>";
        for (var i = 0; i < 20; i++)
        {
            div.SetAttribute("data-" + i.ToString(CultureInfo.InvariantCulture), "");
        }

        var byClass = div.GetElementsByClassName("a");
        var names = (ISupportedPropertyNames)div.Attributes;
        Assert.Equal(0u, byClass.Length);
        for (var i = 0; i < 10; i++)
        {
            // (the names are collected after a few lookups)
            Assert.False(names.IsSupportedPropertyName("title"));
        }

        other.AdoptNode(div);
        div.SetAttribute("title", "");
        div.FirstElementChild!.ClassName = "a";
        document.AdoptNode(div);
        Assert.Equal(1u, byClass.Length);
        Assert.True(names.IsSupportedPropertyName("title"));
    }

    [Theory]
    [InlineData("children", "<p id=a></p>")]
    [InlineData("tBodies", "<table><tbody id=a></table>")]
    [InlineData("rows", "<table><tbody><tr id=a></table>")]
    [InlineData("cells", "<table><tr><td id=a></table>")]
    public void Collections_OfChildren_AdoptedByAnotherDocumentAndBack(string kind, string html)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var div = document.CreateElement("div");
        div.InnerHtml = html;
        var items = kind switch
        {
            "children" => div.Children,
            "tBodies" => ((HtmlTableElement)div.FirstElementChild!).TBodies,
            "rows" => ((HtmlTableSectionElement)div.QuerySelector("tbody")!).Rows,
            _ => ((HtmlTableRowElement)div.QuerySelector("tr")!).Cells,
        };
        var item = div.QuerySelector("#a")!;
        for (var i = 0; i < 10; i++)
        {
            // (the names are collected after a few lookups)
            Assert.Same(item, items.NamedItem("a"));
        }

        other.AdoptNode(div);
        item.Id = "b";
        document.AdoptNode(div);
        Assert.Null(items.NamedItem("a"));
        Assert.Same(item, items.NamedItem("b"));
    }

    [Fact]
    public void HtmlCollection_NamedItems_FollowTheChanges()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div><p name=a></p><p id=a></p><p id=b name=c></p><svg name=d></svg></div>");
        var div = document.QuerySelector("div")!;
        var children = div.Children;
        var names = (ISupportedPropertyNames)children;
        var first = children[0];

        // The first lookups scan the elements, the next ones use a map: each assertion runs both
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(first, children.NamedItem("a"));
            Assert.Same(children[2], children.NamedItem("c"));
            Assert.True(names.IsSupportedPropertyName("b"));
            Assert.False(names.IsSupportedPropertyName("d"));
            Assert.False(names.IsSupportedPropertyName(""));
            Assert.Null(children.NamedItem(""));
            Assert.Null(children.NamedItem("e"));
        }

        first.SetAttribute("name", "e");
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(children[1], children.NamedItem("a"));
            Assert.Same(first, children.NamedItem("e"));
        }

        children[2].Id = "f";
        var span = document.CreateElement("span");
        span.Id = "a";
        div.InsertBefore(span, first);
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(span, children.NamedItem("a"));
            Assert.False(names.IsSupportedPropertyName("b"));
            Assert.True(names.IsSupportedPropertyName("f"));
        }

        span.Remove();
        first.RemoveAttribute("name");
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal("a", children.NamedItem("a")!.Id);
            Assert.False(names.IsSupportedPropertyName("e"));
        }

        // The changes of the other attributes keep the map, the changes of the id and name attributes update it (a name
        // attribute in a namespace is not a name of the element)
        for (var i = 0; i < 5; i++)
        {
            children[1].SetAttribute("class", "c" + i);
            Assert.Same(children[1], children.NamedItem("a"));
        }

        children[1].Id = "g";
        first.SetAttributeNS("urn:other", "name", "h");
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(children.NamedItem("a"));
            Assert.Same(children[1], children.NamedItem("g"));
            Assert.Null(children.NamedItem("h"));
            Assert.False(names.IsSupportedPropertyName("h"));
        }

        first.RemoveAttributeNS("urn:other", "name");
        first.SetAttribute("name", "h");
        for (var i = 0; i < 5; i++)
        {
            Assert.Same(first, children.NamedItem("h"));
            Assert.True(names.IsSupportedPropertyName("h"));
        }
    }

    [Fact]
    public void DomStringMap_NamedProperties()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div data-cp=A1 data-foo-bar=1 data-=3 data-a-=4 data-x></div>");
        var div = (HtmlElement)document.QuerySelector("div")!;
        div.SetAttributeNS("urn:other", "data-ns", "5");
        div.SetAttributeNS(@namespace: null, "data-up-Per", "6");
        var dataset = div.Dataset;
        Assert.Equal("A1", dataset["cp"]);
        Assert.Equal("1", dataset["fooBar"]);
        Assert.Null(dataset["foo-bar"]);
        Assert.Null(dataset["upPer"]);
        Assert.Equal("3", dataset[""]);
        Assert.Equal("4", dataset["a-"]);
        Assert.Equal("", dataset["x"]);
        Assert.Null(dataset["ns"]);
        Assert.Null(dataset["c"]);
        Assert.Null(dataset["cpx"]);
        Assert.Null(dataset["fooBarX"]);
        Assert.Null(dataset["foo"]);

        var names = (ISupportedPropertyNames)dataset;
        Assert.True(names.IsSupportedPropertyName("fooBar"));
        Assert.True(names.IsSupportedPropertyName(""));
        Assert.False(names.IsSupportedPropertyName("foo-bar"));
        Assert.False(names.IsSupportedPropertyName("ns"));
        Assert.Equal(["cp", "fooBar", "", "a-", "x"], dataset.Select(pair => pair.Key));

        // A name with a '-' followed by a lowercase letter is not the name of a pair
        dataset.Remove("foo-bar");
        Assert.Equal("1", div.GetAttribute("data-foo-bar"));
        dataset["-"] = "7";
        Assert.Equal("7", dataset["-"]);
        dataset.Remove("-");
        Assert.Null(div.GetAttribute("data--"));
        dataset.Remove("a-");
        dataset.Remove("fooBar");
        Assert.Null(div.GetAttribute("data-foo-bar"));
        Assert.Equal(["cp", "", "x"], dataset.Select(pair => pair.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AdoptNode_AttachedAttributeIsRemovedFromItsElement(bool sameDocument)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div title=a lang=b></div>");
        var destination = sameDocument ? document : HtmlDocumentParser.ParseDocument("");
        var div = document.QuerySelector("div")!;
        var attribute = div.GetAttributeNode("title")!;

        Assert.Same(attribute, destination.AdoptNode(attribute));
        Assert.Null(attribute.OwnerElement);
        Assert.Equal("a", attribute.Value);
        Assert.Same(destination, attribute.OwnerDocument);
        Assert.Equal(["lang"], div.GetAttributeNames());

        // The attribute can be used by another element
        var other = destination.CreateElement("p");
        Assert.Null(other.SetAttributeNode(attribute));
        Assert.Equal("a", other.GetAttribute("title"));

        // An attribute without element
        var detached = document.CreateAttribute("id");
        Assert.Same(detached, destination.AdoptNode(detached));
        Assert.Same(destination, detached.OwnerDocument);
    }

    [Fact]
    public void CompareDocumentPosition_DisconnectedNodesWithTheSameHashCode()
    {
        // The identity hash codes have 26 bits: a collision is found in some thousands of nodes
        var document = HtmlDocumentParser.ParseDocument("");
        var nodes = new Dictionary<int, Node>();
        (Node First, Node Second)? collision = null;
        for (var i = 0; i < 200_000 && collision is null; i++)
        {
            var node = document.CreateTextNode("");
            var hashCode = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node);
            if (!nodes.TryAdd(hashCode, node))
            {
                collision = (nodes[hashCode], node);
            }
        }

        var (first, second) = collision ?? throw new InvalidOperationException("No collision");
        var position = first.CompareDocumentPosition(second);
        const ushort Direction = Node.DocumentPositionPreceding | Node.DocumentPositionFollowing;
        Assert.Equal(Node.DocumentPositionDisconnected | Node.DocumentPositionImplementationSpecific, position & ~Direction);
        Assert.Equal(Direction, (position ^ second.CompareDocumentPosition(first)) & Direction);
        Assert.Equal(position, first.CompareDocumentPosition(second));
    }

    [Fact]
    public void IsBeforeInArbitraryOrder_SameHashCode()
    {
        var document = HtmlDocumentParser.ParseDocument("");
        Node[] nodes = [document.CreateTextNode(""), document.CreateElement("p"), document.CreateAttribute("a"), document];
        foreach (var first in nodes)
        {
            foreach (var second in nodes)
            {
                Assert.True(Node.IsBeforeInArbitraryOrder(first, 1, second, 2));
                Assert.False(Node.IsBeforeInArbitraryOrder(first, 2, second, 1));
                if (!ReferenceEquals(first, second))
                {
                    var isBefore = Node.IsBeforeInArbitraryOrder(first, 1, second, 1);
                    Assert.Equal(!isBefore, Node.IsBeforeInArbitraryOrder(second, 1, first, 1));
                    Assert.Equal(isBefore, Node.IsBeforeInArbitraryOrder(first, 1, second, 1));
                }
            }
        }
    }

    [Fact]
    public void DomStringList()
    {
        var list = new DomStringList(["a", "b"]);
        Assert.Equal(2u, list.Length);
        Assert.Equal("b", list.Item(1));
        Assert.Null(list[2u]);
        Assert.True(list.Contains("a"));
        Assert.False(list.Contains("c"));
    }

    [Fact]
    public void DomRectList()
    {
        var rect = new DomRect(1, 2, 3, 4);
        var list = new DomRectList([rect]);
        Assert.Equal(1u, list.Length);
        Assert.Same(rect, list.Item(0));
        Assert.Null(list[1u]);
    }

    [Fact]
    public void DomQuad_GetBounds()
    {
        var quad = DomQuad.FromRect(new DomRectInit { X = 10, Y = 20, Width = -5, Height = 8 });
        var bounds = quad.GetBounds();
        Assert.Equal(5, bounds.X);
        Assert.Equal(20, bounds.Y);
        Assert.Equal(5, bounds.Width);
        Assert.Equal(8, bounds.Height);

        var copy = DomQuad.FromQuad(quad.ToJson());
        Assert.Equal(quad.P3.X, copy.P3.X);
        Assert.Equal(quad.P3.Y, copy.P3.Y);
    }

    [Fact]
    public void ChildNodes_EnumerationWhileMutating()
    {
        var document = HtmlDocumentParser.ParseDocument("<div><p>1</p><p>2</p><p>3</p></div><section><b></b></section>");
        var div = document.QuerySelector("div")!;
        var section = document.QuerySelector("section")!;
        var moved = new List<string>();
        foreach (var child in div.ChildNodes)
        {
            moved.Add(child.TextContent!);
            section.InsertBefore(child, section.FirstChild);
        }

        Assert.Equal(["1", "2", "3"], moved);
        Assert.Equal(0u, div.ChildNodes.Length);

        var count = 0;
        foreach (var child in section.ChildNodes)
        {
            count++;
            section.RemoveChild(child);
        }

        Assert.Equal(4, count);
        Assert.Null(section.FirstChild);
    }

    [Fact]
    public void GetElementsByClassName_UsesTheModeOfTheCurrentDocument()
    {
        var quirks = HtmlDocumentParser.ParseDocument("<div><p class=Foo></p></div>");
        var noQuirks = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var div = quirks.QuerySelector("div")!;
        var list = div.GetElementsByClassName("foo");
        Assert.Equal(1u, list.Length);
        noQuirks.AdoptNode(div);
        Assert.Equal(0u, list.Length);
        quirks.AdoptNode(div);
        Assert.Equal(1u, list.Length);
    }

    [Fact]
    public void GetElementsBy_ReturnsTheSameCollection()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p class=a></p>");
        var byName = document.GetElementsByTagName("p");
        Assert.Same(byName, document.GetElementsByTagName("p"));
        Assert.Same(document.GetElementsByTagNameNS(null, "p"), document.GetElementsByTagNameNS("", "p"));
        Assert.Same(document.Body!.GetElementsByClassName("a"), document.Body.GetElementsByClassName("a"));
        Assert.NotSame(byName, document.Body.GetElementsByTagName("p"));
        Assert.NotSame(byName, document.GetElementsByClassName("p"));

        // The entries of the collected collections are removed, not the ones of the collections that are alive
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(0u, document.GetElementsByTagName("x" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Length);
        }

        Assert.Same(byName, document.GetElementsByTagName("p"));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(1000)]
    public void DomTokenList_AddAndRemoveSeveralTokens(int count)
    {
        var tokens = Enumerable.Range(0, count).Select(i => "t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p class='first t1'></p>");
        var list = document.QuerySelector("p")!.ClassList;

        // The tokens are added at the end, once, in the order of the arguments
        list.Add([.. tokens, .. tokens, "T1"]);
        Assert.Equal(["first", "t1", .. tokens.Where(token => token is not "t1"), "T1"], list);

        list.Remove([.. tokens.Skip(2), "unknown", "t2"]);
        Assert.Equal(["first", "t1", "t0", "T1"], list);

        // The list does not change when a token is invalid
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => list.Add([.. tokens, ""])).Name);
        Assert.Equal("InvalidCharacterError", Assert.Throws<DomException>(() => list.Remove([.. tokens, "a b"])).Name);
        Assert.Equal(["first", "t1", "t0", "T1"], list);
    }

    [Fact]
    public void RadioNodeList_IsLiveAndEnumeratedOnce()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><form id=f><input type=radio name=a value=1><input type=radio name=a value=2><input name=b></form>");
        var form = (HtmlFormElement)document.GetElementById("f")!;
        var list = form.Elements.NamedItem("a")!.Value.RadioNodeList!;
        Assert.Equal(["1", "2"], list.Cast<HtmlInputElement>().Select(input => input.Value));

        ((Element)document.GetElementsByName("b")[0]!).SetAttribute("name", "a");
        Assert.Equal(3u, list.Length);
        ((Element)list[0]!).Id = "a";
        ((Element)list[0]!).RemoveAttribute("name");
        Assert.Equal(3u, list.Length);
        ((Element)list[0]!).RemoveAttribute("id");
        Assert.Equal(2u, list.Length);
        list[0]!.ParentNode!.RemoveChild(list[0]!);
        Assert.Single(list);

        // The memory is proportional to the number of controls
        form.InnerHtml = string.Concat(Enumerable.Repeat("<input name=a>", 2000));
        Assert.Equal(2000u, list.Length);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        foreach (var node in list)
        {
            Assert.Same(form, node.ParentNode);
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 1_000_000);
    }

    [Fact]
    public void FormOwner_OfAParserAssociatedControlIsResetWhenTheFormMoves()
    {
        var document = HtmlDocumentParser.ParseDocument("<table><form id=f><tr><td><input id=i></td></tr></table></form><div id=destination></div>");
        var form = (HtmlFormElement)document.GetElementById("f")!;
        var input = (HtmlInputElement)document.GetElementById("i")!;
        Assert.Same(form, input.Form);

        document.GetElementById("destination")!.AppendChild(form);
        Assert.Null(input.Form);
        Assert.Equal(0u, form.Elements.Length);
    }
}
