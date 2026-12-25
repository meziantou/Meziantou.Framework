using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The labels of the controls (https://html.spec.whatwg.org/multipage/forms.html#dom-lfe-labels).</summary>
public sealed class LabelTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html) => _contexts.Create().Navigate(_ => html);

    private static IEnumerable<Node> Descendants(Node root)
    {
        for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
        {
            yield return node;
        }
    }

    private static string[] GetLabels(Node root, string id)
    {
        var control = (HtmlElement)Descendants(root).First(node => node is Element element && element.Id == id);
        return [.. control.GetLabels()!.Cast<Element>().Select(label => label.Id)];
    }

    [Theory]
    [InlineData("<label id=1 for=c></label><label id=2><input id=c><input id=d></label><label id=3 for=c></label>", "1,2,3", "")]
    [InlineData("<label id=1><label id=2><b><input id=c></b></label><input id=d></label>", "1,2", "")]
    [InlineData("<label id=1><label id=2>x</label><input id=c></label><input id=d>", "1", "")]
    [InlineData("<label id=1 for=c><input id=d></label><input id=c><p id=c></p>", "1", "")]
    [InlineData("<label id=1 for=c></label><p id=c></p><input id=c><label id=2><input id=d></label>", "", "2")]
    [InlineData("<label id=1 for=missing><input id=c></label><label id=2 for=d></label><button id=d></button>", "", "2")]
    [InlineData("<label id=1 for><input id=c></label><label id=2><input type=hidden><input id=d></label>", "", "2")]
    public void Labels(string html, string labelsOfC, string labelsOfD)
    {
        var document = Load("<body>" + html);
        Assert.Equal(labelsOfC, GetLabelsOrEmpty("c"));
        Assert.Equal(labelsOfD, GetLabelsOrEmpty("d"));

        string GetLabelsOrEmpty(string id) => string.Join(',', Descendants(document).OfType<HtmlElement>().Where(element => element.Id == id).SelectMany(element => element.GetLabels()?.Cast<Element>() ?? []).Select(label => label.Id));
    }

    [Fact]
    public void Labels_FollowTheChangesOfTheTree()
    {
        var document = Load("<label id=a for=control>x</label><div><input id=control></div><label id=b>y</label>");
        var control = (HtmlInputElement)document.GetElementById("control")!;
        var label = (HtmlLabelElement)document.GetElementById("b")!;
        var labels = control.Labels!;
        Assert.Equal(["a"], GetLabels(document, "control"));

        label.HtmlFor = "control";
        Assert.Equal(2u, labels.Length);
        Assert.Same(label, labels[1]);

        control.Type = "hidden";
        Assert.Null(control.Labels);
        control.Type = "text";
        Assert.Equal(["a", "b"], GetLabels(document, "control"));

        control.Id = "other";
        Assert.Equal(0u, labels.Length);

        label.RemoveAttribute("for");
        label.AppendChild(control);
        Assert.Same(label, labels[0]);
        Assert.Equal(1u, labels.Length);
    }

    [Fact]
    public void Labels_OfTheTreeOfTheControl()
    {
        // A disconnected tree whose root is a label, and a shadow tree
        var document = Load("<label for=control></label><div id=host></div>");
        var root = (HtmlLabelElement)document.CreateElement("label");
        root.Id = "root";
        root.InnerHtml = "<label id=inner for=control></label><input id=control>";
        Assert.Equal(["root", "inner"], GetLabels(root, "control"));

        var shadow = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHtml = "<label id=shadow for=control></label><input id=control>";
        Assert.Equal(["shadow"], GetLabels(shadow, "control"));

        // The labels are the ones of the new tree
        var control = (HtmlInputElement)root.LastChild!;
        var labels = control.Labels!;
        Assert.Equal(2u, labels.Length);
        shadow.InnerHtml = "<label id=shadow for=control></label>";
        shadow.AppendChild(control);
        Assert.Equal("shadow", ((Element)Assert.Single(labels.Cast<Node>())).Id);
        control.Remove();
        Assert.Equal(0u, labels.Length);
    }

    [Fact]
    public void Labels_AreTheLabelsWhoseControlIsTheElement()
    {
#pragma warning disable CA5394 // The insecure random number generator gives the same trees in each run
        var random = new Random(42);
        for (var i = 0; i < 200; i++)
        {
            var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
            var nodes = new List<Element> { document.CreateElement("div") };
            for (var j = 0; j < 30; j++)
            {
                var element = document.CreateElement(random.Next(5) switch { 0 or 1 => "label", 2 => "input", 3 => "button", _ => "span" });
                if (random.Next(3) == 0)
                {
                    element.Id = "id" + random.Next(4);
                }

                if (element is HtmlLabelElement label && random.Next(2) == 0)
                {
                    label.HtmlFor = "id" + random.Next(5);
                }

                nodes[random.Next(nodes.Count)].AppendChild(element);
                nodes.Add(element);
            }

            var labels = Descendants(nodes[0]).OfType<HtmlLabelElement>().ToList();
            foreach (var control in nodes.OfType<HtmlElement>())
            {
                if (control.GetLabels() is { } actual)
                {
                    Assert.Equal(labels.Where(label => ReferenceEquals(label.Control, control)), actual.Cast<HtmlLabelElement>());
                }
            }
        }
#pragma warning restore CA5394
    }

    [Fact]
    public void Labels_OfAllTheControlsInLinearTime()
    {
        // The labels of each control, or the control of each label, would visit the whole document: 10^9 nodes
        const int Count = 20_000;
        var builder = new System.Text.StringBuilder("<b id=text>x</b>");
        for (var i = 0; i < Count; i++)
        {
            builder.Append("<p><button>Edit</button><label for=i").Append(i).Append(">Name").Append(i).Append("</label><input id=i").Append(i).Append("></p>");
        }

        var document = Load(builder.ToString());
        for (var i = 0; i < 2; i++)
        {
            document.GetElementById("text")!.TextContent = "changed";
            var names = Descendants(document).OfType<HtmlElement>().Where(element => element is HtmlInputElement or HtmlButtonElement).Select(element => element.ComputedName).ToList();
            Assert.Equal(2 * Count, names.Count);
            Assert.Equal(["Edit", "Name0", "Edit", "Name1"], names[..4]);
            Assert.Equal("Name" + (Count - 1), names[^1]);
        }
    }
}
