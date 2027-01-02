using System.Globalization;
using System.Text;
using System.Xml.XPath;
using System.Xml.Xsl;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.XPath;
using Meziantou.Framework.WebPlatform.Xslt;

namespace Meziantou.Framework.WebPlatform.Tests.XPath;

public sealed class XPathTests
{
    private static List<Node> Snapshot(Document document, string expression, Node? context = null, IXPathNSResolver? resolver = null)
    {
        var result = document.Evaluate(expression, context ?? document, resolver, XPathResult.OrderedNodeSnapshotType);
        return Enumerable.Range(0, (int)result.SnapshotLength).Select(i => result.SnapshotItem((uint)i)!).ToList();
    }

    [Fact]
    public void HtmlDocument_UsesTheHtmlNamespaceAndCaseInsensitiveNames()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=a title=x><span></span></div><svg><path refX=1 /></svg>");
        Assert.Single(Snapshot(document, "//DIV"));
        Assert.Empty(Snapshot(document, "//path"));
        Assert.Single(Snapshot(document, "//div[@ID='a']"));
        Assert.Single(Snapshot(document, "//*[@refX]"));
        Assert.Empty(Snapshot(document, "//*[@refx]"));
        Assert.Equal(2, Snapshot(document, "//div/span | //div").Count);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//svg:path", document)).Name);
    }

    [Fact]
    public void XmlDocument_NamesAreCaseSensitive()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns:p='urn:p'><Item/><p:item a='1'/></root>");
        Assert.Single(Snapshot(document, "//Item"));
        Assert.Empty(Snapshot(document, "//item"));
        Assert.Single(Snapshot(document, "//p:item", resolver: document.DocumentElement));
    }

    [Theory]
    [InlineData("1 + 1", 2)]
    [InlineData("count(//li)", 3)]
    [InlineData("sum(//li)", 6)]
    [InlineData("string-length('abc')", 3)]
    public void NumberResults(string expression, double expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>1<li>2<li>3</ul>");
        var result = document.Evaluate(expression, document);
        Assert.Equal(XPathResult.NumberType, result.ResultType);
        Assert.Equal(expected, result.NumberValue);
    }

    [Fact]
    public void Conversions()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a<b>b</b>c</p>");
        Assert.Equal("abc", document.Evaluate("//p", document, type: XPathResult.StringType).StringValue);
        Assert.True(document.Evaluate("//p", document, type: XPathResult.BooleanType).BooleanValue);
        Assert.Equal("0.5", document.Evaluate("1 div 2", document, type: XPathResult.StringType).StringValue);
        Assert.Equal("100000000000000000000", document.Evaluate("100000000000000000000", document, type: XPathResult.StringType).StringValue);
        Assert.Throws<TypeErrorException>(() => document.Evaluate("1", document, type: XPathResult.OrderedNodeSnapshotType));
        Assert.Throws<TypeErrorException>(() => document.Evaluate("1", document).StringValue);

        // A path from a value that is not a node-set (found by fuzzing): the error is reported when the nodes are collected
        Assert.Throws<TypeErrorException>(() => document.Evaluate("0/p", document));
        Assert.Throws<TypeErrorException>(() => document.Evaluate("string(.)/p", document, type: XPathResult.OrderedNodeSnapshotType));

        // The error is the one of the expression, not the one of the function that replaces the last step
        Assert.Equal("Expression must evaluate to a node-set.", Assert.Throws<TypeErrorException>(() => document.Evaluate("//p[z > translate('a','b','c')//b]/following-sibling::p[1]", document)).Message);
    }

    [Fact]
    public void Iterator_IsInvalidatedByMutations()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p><p>b</p>");
        var result = document.Evaluate("//p", document, type: XPathResult.OrderedNodeIteratorType);
        Assert.NotNull(result.IterateNext());
        document.Body!.Append("x");
        Assert.True(result.InvalidIteratorState);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => result.IterateNext()).Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(2048)]
    [InlineData(5000)]
    public void NodeSetResults_KeepAllNodesInDocumentOrder(int count)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<li id={i}></li>")) + "</ul>");

        var snapshot = document.Evaluate("//li", document, type: XPathResult.OrderedNodeSnapshotType);
        var iterator = document.Evaluate("//li", document, type: XPathResult.OrderedNodeIteratorType);
        var first = document.Evaluate("//li", document, type: XPathResult.FirstOrderedNodeType);
        Assert.Equal((uint)count, snapshot.SnapshotLength);
        for (var i = 0; i < count; i++)
        {
            var expectedId = i.ToString(CultureInfo.InvariantCulture);
            Assert.Equal(expectedId, ((Element)snapshot.SnapshotItem((uint)i)!).Id);
            Assert.Equal(expectedId, ((Element)iterator.IterateNext()!).Id);
        }

        Assert.Null(snapshot.SnapshotItem((uint)count));
        Assert.Null(snapshot.SnapshotItem(uint.MaxValue));
        Assert.Null(iterator.IterateNext());
        Assert.Null(iterator.IterateNext());
        Assert.Equal(count is 0 ? null : "0", ((Element?)first.SingleNodeValue)?.Id);
    }

    [Fact]
    public void NodeSetResults_AfterTheDocumentChanges()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul>" + string.Concat(Enumerable.Repeat("<li></li>", 1500)) + "</ul>");
        var snapshot = document.Evaluate("//li", document, type: XPathResult.OrderedNodeSnapshotType);
        var iterator = document.Evaluate("//li", document, type: XPathResult.OrderedNodeIteratorType);
        var last = (Element)snapshot.SnapshotItem(1499)!;
        Assert.NotNull(iterator.IterateNext());

        last.Remove();

        Assert.Equal(1500u, snapshot.SnapshotLength);
        Assert.Same(last, snapshot.SnapshotItem(1499));
        Assert.Null(last.ParentNode);
        Assert.True(iterator.InvalidIteratorState);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => iterator.IterateNext()).Name);
    }

    [Fact]
    public void TextNodesAreMerged()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p>");
        var p = document.QuerySelector("p")!;
        p.AppendChild(document.CreateTextNode("b"));
        p.AppendChild(document.CreateTextNode(""));
        var texts = Snapshot(document, "//p/text()");
        Assert.Single(texts);
        Assert.Equal("ab", document.Evaluate("string(//p/text())", document).StringValue);
    }

    [Fact]
    public void Union_OfNodesOfDifferentTrees()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=target></div>");
        var target = document.GetElementById("target")!;
        var attribute = document.CreateAttribute("data-test");
        attribute.Value = "hello";

        var nodes = Snapshot(document, "(id('target') | .)", attribute);
        Assert.Equal(2, nodes.Count);
        Assert.Contains(target, nodes);
        Assert.Contains(attribute, nodes);
        Assert.Equal([attribute], Snapshot(document, "(. | .)", attribute));
        Assert.Equal("hello", document.Evaluate("string((. | .))", attribute, type: XPathResult.StringType).StringValue);
        foreach (var expression in (string[])["parent::*", "parent::node()", "ancestor::*", "ancestor-or-self::*", "following::*", "following::node()", "preceding::*", "/"])
        {
            Assert.Empty(Snapshot(document, expression, attribute));
        }

        Assert.Equal([attribute], Snapshot(document, "ancestor-or-self::node()", attribute));

        var parent = document.CreateElement("div");
        parent.SetAttribute("data-test", "val");
        parent.Append(document.CreateElement("span"), document.CreateElement("p"));
        Assert.Equal(5, Snapshot(document, "(id('target') | . | @* | ./*)", parent).Count);
    }

    [Fact]
    public void SyntaxError()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => document.CreateExpression("//[")).Name);
    }

    [Fact]
    public void Navigator_CanBeUsedWithXslt()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>a<li>b</ul>");
        var xslt = new XslCompiledTransform();
        using (var reader = System.Xml.XmlReader.Create(new StringReader("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:h="http://www.w3.org/1999/xhtml">
              <xsl:output method="text"/>
              <xsl:template match="/"><xsl:for-each select="//h:li"><xsl:value-of select="."/>;</xsl:for-each></xsl:template>
            </xsl:stylesheet>
            """)))
        {
            xslt.Load(reader);
        }

        using var writer = new StringWriter();
        xslt.Transform(document.CreateNavigator(), null, writer);
        Assert.Equal("a;b;", writer.ToString());
    }

    private static string Ids(IEnumerable<Node> nodes) => string.Join(",", nodes.Select(node => node switch
    {
        Element element => element.GetAttribute("id") ?? element.LocalName,
        Attr attribute => "@" + attribute.Name,
        Text text => "'" + text.Data + "'",
        Comment comment => "<!--" + comment.Data + "-->",
        ProcessingInstruction pi => "<?" + pi.Target + "?>",
        Document => "#document",
        _ => node.NodeName,
    }));

    private const string AxesHtml = "<!DOCTYPE html><div id=r><p id=p1><b id=b1></b></p><p id=p2><b id=b2></b><i id=i2></i></p><p id=p3></p></div>";

    [Theory]
    [InlineData("//*[@id='p2']/child::*", "b2,i2")]
    [InlineData("//*[@id='p2']/*", "b2,i2")]
    [InlineData("//*[@id='r']/descendant::b", "b1,b2")]
    [InlineData("/html/body/div/descendant-or-self::*[@id][position() < 3]", "r,p1")]
    [InlineData("//*[@id='r']/descendant-or-self::*[position() < 3]", "r,p1")]
    [InlineData("//*[@id='b2']/parent::*", "p2")]
    [InlineData("//*[@id='b2']/..", "p2")]
    [InlineData("//*[@id='b2']/ancestor::*", "html,body,r,p2")]
    [InlineData("//*[@id='b2']/ancestor-or-self::*[@id]", "r,p2,b2")]
    [InlineData("//*[@id='p2']/following-sibling::*", "p3")]
    [InlineData("//*[@id='p2']/preceding-sibling::*", "p1")]
    [InlineData("//*[@id='b2']/following::*", "i2,p3")]
    [InlineData("//*[@id='b2']/preceding::*", "head,p1,b1")]
    [InlineData("//*[@id='b2']/self::*", "b2")]
    [InlineData("//*[@id='b2']/self::b", "b2")]
    [InlineData("//*[@id='b2']/self::i", "")]
    [InlineData("//*[@id='r']/attribute::*", "@id")]
    [InlineData("//p/@id", "@id,@id,@id")]
    [InlineData("//p[2]", "p2")]
    [InlineData("//p[last()]", "p3")]
    [InlineData("//p[position() > 1]", "p2,p3")]
    [InlineData("//p[b][i]", "p2")]
    [InlineData("//p[not(*)]", "p3")]
    [InlineData("//p[count(*) = 1]", "p1")]
    [InlineData("(//b)[2]", "b2")]
    [InlineData("(//b | //i)[last()]", "i2")]
    [InlineData("//p/*[1]", "b1,b2")]
    [InlineData("(//p/*)[1]", "b1")]
    [InlineData("//*[@id='p3']/preceding-sibling::*[1]", "p2")]
    [InlineData("//*[@id='p3']/preceding::*[1]", "i2")]
    [InlineData("//*[@id='p3']/ancestor::*[1]", "r")]
    [InlineData("//*[@id='p3']/ancestor::*[last()]", "html")]
    [InlineData("//i | //b | //p[1]", "p1,b1,b2,i2")]
    [InlineData("//*[starts-with(@id, 'b')]", "b1,b2")]
    [InlineData("//*[contains(@id, '2')]", "p2,b2,i2")]
    [InlineData("//*[@id = 'p1' or @id = 'p3']", "p1,p3")]
    [InlineData("//*[@id != 'r' and parent::*[@id = 'r']]", "p1,p2,p3")]
    [InlineData("//body//*[string-length(@id) = 1]", "r")]
    [InlineData("id('p1 i2')", "p1,i2")]
    [InlineData("id('missing')", "")]
    [InlineData("id(//*[@id='r']/@id)", "r")]
    public void Axes(string expression, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument(AxesHtml);
        Assert.Equal(expected, Ids(Snapshot(document, expression)));
    }

    [Theory]
    [InlineData("b", "b2")]
    [InlineData("*", "b2,i2")]
    [InlineData(".", "p2")]
    [InlineData("..", "r")]
    [InlineData("../*", "p1,p2,p3")]
    [InlineData("/html", "html")]
    [InlineData("//b", "b1,b2")]
    [InlineData(".//b", "b2")]
    [InlineData("preceding::*", "head,p1,b1")]
    public void ElementContextNode(string expression, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument(AxesHtml);
        var context = document.GetElementById("p2")!;
        Assert.Equal(expected, Ids(Snapshot(document, expression, context)));
    }

    [Fact]
    public void AttributeContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument(AxesHtml);
        var attribute = document.GetElementById("p2")!.GetAttributeNode("id")!;
        Assert.Equal("@id", Ids(Snapshot(document, ".", attribute)));
        Assert.Equal("@id", Ids(Snapshot(document, "self::node()", attribute)));
        Assert.Equal("p2", Ids(Snapshot(document, "..", attribute)));
        Assert.Equal("", Ids(Snapshot(document, "*", attribute)));
        Assert.Equal("", Ids(Snapshot(document, "following-sibling::node()", attribute)));
        Assert.Equal("b2,i2,p3", Ids(Snapshot(document, "following::*", attribute)));
        Assert.Equal("html,body,r,p2", Ids(Snapshot(document, "ancestor::*", attribute)));
        Assert.Equal("p2", document.Evaluate("string(.)", attribute).StringValue);
    }

    [Fact]
    public void DetachedAttributeContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var attribute = document.CreateAttribute("a");
        attribute.Value = "v";
        Assert.Equal("@a", Ids(Snapshot(document, ".", attribute)));
        Assert.Equal("@a", Ids(Snapshot(document, "self::node()", attribute)));
        Assert.Equal("", Ids(Snapshot(document, "..", attribute)));
        Assert.Equal("v", document.Evaluate("string(.)", attribute).StringValue);
        Assert.Equal("a", document.Evaluate("name(.)", attribute).StringValue);
    }

    [Fact]
    public void TextContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p id=a>x<b>y</b>z</p>");
        var x = (Text)document.GetElementById("a")!.FirstChild!;
        Assert.Equal("'x'", Ids(Snapshot(document, ".", x)));
        Assert.Equal("a", Ids(Snapshot(document, "..", x)));
        Assert.Equal("b,'z'", Ids(Snapshot(document, "following-sibling::node()", x)));
        Assert.Equal("'y','z'", Ids(Snapshot(document, "following::text()", x)));
    }

    [Fact]
    public void DetachedSubtreeContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><span id=attached></span>");
        var div = document.CreateElement("div");
        div.InnerHtml = "<span id=s1></span><p><span id=s2></span></p>";
        Assert.Equal("s1,s2", Ids(Snapshot(document, ".//span", div)));
        Assert.Equal("s1,s2", Ids(Snapshot(document, "descendant::span", div)));
        Assert.Equal("s1,s2", Ids(Snapshot(document, "//span", div)));
        Assert.Equal("", Ids(Snapshot(document, "..", div)));
        Assert.Equal(2d, document.Evaluate("count(//span)", div.QuerySelector("p")!).NumberValue);
    }

    [Fact]
    public void DocumentFragmentContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><span id=attached></span>");
        var fragment = document.CreateDocumentFragment();
        var p = document.CreateElement("p");
        p.SetAttribute("id", "p");
        p.AppendChild(document.CreateElement("span"));
        fragment.Append(p, "text");
        Assert.Equal("p,'text'", Ids(Snapshot(document, "node()", fragment)));
        Assert.Equal("span", Ids(Snapshot(document, "//span", fragment)));
        Assert.Equal("span", Ids(Snapshot(document, "/p/span", p)));
        Assert.Equal(XPathResult.StringType, document.Evaluate("string(.)", fragment).ResultType);
        Assert.Equal("text", document.Evaluate("string(.)", fragment).StringValue);
    }

    [Fact]
    public void ShadowTreesAreNotTraversed()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=host><span id=light></span></div>");
        var shadow = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHtml = "<span id=shadow></span>";
        Assert.Equal("light", Ids(Snapshot(document, "//span")));
        Assert.Equal("shadow", Ids(Snapshot(document, "//span", shadow)));
        Assert.Equal("shadow", Ids(Snapshot(document, "span", shadow)));
    }

    [Fact]
    public void NodeTypeTests()
    {
        var document = XmlDocumentParser.ParseDocument("<?pi1 a?><!--c0--><root>t1<![CDATA[t2]]>t3<?pi2 b?><!--c1--><e/>t4</root>");
        Assert.Equal("<?pi1?>,<!--c0-->,root", Ids(Snapshot(document, "/node()")));
        Assert.Equal("'t1','t4'", Ids(Snapshot(document, "//text()")));
        Assert.Equal("<!--c0-->,<!--c1-->", Ids(Snapshot(document, "//comment()")));
        Assert.Equal("<?pi1?>,<?pi2?>", Ids(Snapshot(document, "//processing-instruction()")));
        Assert.Equal("<?pi2?>", Ids(Snapshot(document, "//processing-instruction('pi2')")));
        Assert.Equal("'t1',<?pi2?>,<!--c1-->,e,'t4'", Ids(Snapshot(document, "/root/node()")));
        Assert.Equal("t1t2t3", document.Evaluate("string(/root/text()[1])", document).StringValue);
        Assert.Equal(2d, document.Evaluate("count(/root/text())", document).NumberValue);
        Assert.Equal("b", document.Evaluate("string(//processing-instruction('pi2'))", document).StringValue);
        Assert.Equal("pi2", document.Evaluate("name(//processing-instruction('pi2'))", document).StringValue);
    }

    [Fact]
    public void DoctypeIsNotInTheDataModel()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><!--c--><html></html>");
        Assert.Equal("<!--c-->,html", Ids(Snapshot(document, "/node()")));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => document.Evaluate(".", document.Doctype!)).Name);
    }

    [Theory]
    [InlineData("string(//p)", "Hello World")]
    [InlineData("normalize-space('  a  b  ')", "a b")]
    [InlineData("concat('a', 'b', 'c')", "abc")]
    [InlineData("substring('12345', 2, 3)", "234")]
    [InlineData("substring('12345', 1.5, 2.6)", "234")]
    [InlineData("substring('12345', 0, 3)", "12")]
    [InlineData("substring('12345', 0 div 0, 3)", "")]
    [InlineData("substring-before('1999/04/01', '/')", "1999")]
    [InlineData("substring-after('1999/04/01', '/')", "04/01")]
    [InlineData("translate('bar', 'abc', 'ABC')", "BAr")]
    [InlineData("translate('--aaa--', 'abc-', 'ABC')", "AAA")]
    [InlineData("local-name(//p)", "p")]
    [InlineData("namespace-uri(//p)", "http://www.w3.org/1999/xhtml")]
    [InlineData("local-name(//*[@viewBox])", "svg")]
    [InlineData("namespace-uri(//*[@viewBox])", "http://www.w3.org/2000/svg")]
    [InlineData("local-name(//@viewBox)", "viewBox")]
    [InlineData("local-name(//*[@xlink:href])", "use")]
    [InlineData("string(//@xlink:href)", "#a")]
    [InlineData("namespace-uri(//@xlink:href)", "http://www.w3.org/1999/xlink")]
    [InlineData("name(//@xlink:href)", "xlink:href")]
    [InlineData("string(1 div 3)", "0.3333333333333333")]
    [InlineData("string(-0.5)", "-0.5")]
    [InlineData("string(1 = 1)", "true")]
    [InlineData("string(//missing)", "")]
    [InlineData("string(//li)", "1")]
    public void StringFunctions(string expression, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>Hello <b>World</b></p><ul><li>1</li><li>2</li></ul><svg viewBox='0 0 1 1'><use xlink:href='#a'/></svg>");
        var result = document.Evaluate(expression, document, new Resolver(("xlink", "http://www.w3.org/1999/xlink")));
        Assert.Equal(XPathResult.StringType, result.ResultType);
        Assert.Equal(expected, result.StringValue);
    }

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("7 mod 3", 1)]
    [InlineData("-7 mod 3", -1)]
    [InlineData("7 div 2", 3.5)]
    [InlineData("- - 1", 1)]
    [InlineData("floor(1.5)", 1)]
    [InlineData("floor(-1.5)", -2)]
    [InlineData("ceiling(1.2)", 2)]
    [InlineData("round(2.5)", 3)]
    [InlineData("round(-2.5)", -2)]
    [InlineData("number('  42  ')", 42)]
    [InlineData("number(true())", 1)]
    [InlineData("count(//li)", 2)]
    [InlineData("sum(//li)", 30)]
    [InlineData("number(//li[2])", 20)]
    [InlineData("count(//li[. > 15])", 1)]
    [InlineData("string-length()", 4)]
    [InlineData("last()", 1)]
    [InlineData("position()", 1)]
    public void NumberFunctions(string expression, double expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>10</li><li>20</li></ul>");
        var result = document.Evaluate(expression, document);
        Assert.Equal(XPathResult.NumberType, result.ResultType);
        Assert.Equal(expected, result.NumberValue);
    }

    [Theory]
    [InlineData("0 div 0", double.NaN)]
    [InlineData("1 div 0", double.PositiveInfinity)]
    [InlineData("-1 div 0", double.NegativeInfinity)]
    [InlineData("number('abc')", double.NaN)]
    [InlineData("sum(//li) + number('x')", double.NaN)]
    public void NumberFunctions_SpecialValues(string expression, double expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>10</li></ul>");
        Assert.Equal(expected, document.Evaluate(expression, document).NumberValue);
    }

    [Theory]
    [InlineData("true()", true)]
    [InlineData("false()", false)]
    [InlineData("not(false())", true)]
    [InlineData("boolean(//li)", true)]
    [InlineData("boolean(//missing)", false)]
    [InlineData("boolean('')", false)]
    [InlineData("boolean('false')", true)]
    [InlineData("boolean(0)", false)]
    [InlineData("boolean(0 div 0)", false)]
    [InlineData("boolean(-1)", true)]
    [InlineData("1 < 2", true)]
    [InlineData("2 <= 1", false)]
    [InlineData("'2' > 1", true)]
    [InlineData("1 = 1.0", true)]
    [InlineData("'a' = 'a'", true)]
    [InlineData("'a' != 'b'", true)]
    [InlineData("//li = '20'", true)]
    [InlineData("//li = '30'", false)]
    [InlineData("//li != '10'", true)]
    [InlineData("//li = 20", true)]
    [InlineData("//li > 15", true)]
    [InlineData("//li = //li", true)]
    [InlineData("//li = //missing", false)]
    [InlineData("//missing != 'x'", false)]
    [InlineData("//li = true()", true)]
    [InlineData("//missing = false()", true)]
    [InlineData("true() and false()", false)]
    [InlineData("true() or false()", true)]
    [InlineData("lang('en')", false)]
    [InlineData("starts-with('abc', 'ab')", true)]
    [InlineData("contains('abc', 'd')", false)]
    public void BooleanFunctions(string expression, bool expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>10</li><li>20</li></ul>");
        var result = document.Evaluate(expression, document);
        Assert.Equal(XPathResult.BooleanType, result.ResultType);
        Assert.Equal(expected, result.BooleanValue);
    }

    [Theory]
    [InlineData("//*[lang('en')]", "html,a,b")]
    [InlineData("//*[lang('EN')]", "html,a,b")]
    [InlineData("//*[lang('en-US')]", "b")]
    [InlineData("//*[lang('fr')]", "c")]
    [InlineData("//*[lang('de')]", "")]
    public void Lang(string expression, string expected)
    {
        var document = XmlDocumentParser.ParseDocument("<html xml:lang='en'><a id='a'><b id='b' xml:lang='en-US'/><c id='c' xml:lang='fr'/></a></html>");
        Assert.Equal(expected, Ids(Snapshot(document, expression)));
    }

    [Fact]
    public void HtmlDocument_ElementNameTestsOnlyMatchHtmlElements()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=html></div><svg id=svg><a id=svga></a></svg><math id=math></math>");
        var body = document.Body!;
        var nullNs = document.CreateElementNS(null, "div");
        nullNs.SetAttribute("id", "nullns");
        body.AppendChild(nullNs);
        var upper = document.CreateElementNS("http://www.w3.org/1999/xhtml", "DIV");
        upper.SetAttribute("id", "upper");
        body.AppendChild(upper);

        Assert.Equal("html", Ids(Snapshot(document, "//div")));
        Assert.Equal("html", Ids(Snapshot(document, "//DiV")));
        Assert.Equal("", Ids(Snapshot(document, "//svg")));
        Assert.Equal("", Ids(Snapshot(document, "//math")));
        Assert.Equal("svg,svga,math,nullns,upper", Ids(Snapshot(document, "//body//*[not(self::div)]")));

        var resolver = new Resolver(("s", "http://www.w3.org/2000/svg"), ("m", "http://www.w3.org/1998/Math/MathML"), ("h", "http://www.w3.org/1999/xhtml"));
        Assert.Equal("svg", Ids(Snapshot(document, "//s:svg", resolver: resolver)));
        Assert.Equal("svga", Ids(Snapshot(document, "//s:a", resolver: resolver)));
        Assert.Equal("", Ids(Snapshot(document, "//a")));
        Assert.Equal("math", Ids(Snapshot(document, "//m:math", resolver: resolver)));
        Assert.Equal("html", Ids(Snapshot(document, "//h:div", resolver: resolver)));
        Assert.Equal("upper", Ids(Snapshot(document, "//h:DIV", resolver: resolver)));
        Assert.Equal("svg,svga", Ids(Snapshot(document, "//s:*", resolver: resolver)));
        Assert.Equal("nullns", Ids(Snapshot(document, "//*[local-name() = 'div' and namespace-uri() = '']")));
    }

    [Fact]
    public void HtmlDocument_AttributeNameTests()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=d DATA-X=1 title=t></div><svg id=s viewBox='0 0 1 1'><foreignObject id=f></foreignObject></svg>");
        var div = document.GetElementById("d")!;
        div.SetAttributeNS("urn:ns", "ns:title", "namespaced");

        Assert.Equal("d", Ids(Snapshot(document, "//*[@data-x]")));
        Assert.Equal("d", Ids(Snapshot(document, "//*[@DATA-X]")));
        Assert.Equal("d", Ids(Snapshot(document, "//*[@Data-X='1']")));
        Assert.Equal("t", document.Evaluate("string(//div/@TITLE)", document).StringValue);
        Assert.Equal("s", Ids(Snapshot(document, "//*[@viewBox]")));
        Assert.Equal("", Ids(Snapshot(document, "//*[@viewbox]")));
        Assert.Equal("", Ids(Snapshot(document, "//*[@VIEWBOX]")));
        Assert.Equal("s", Ids(Snapshot(document, "//*[attribute::viewBox]")));
        Assert.Equal(4d, document.Evaluate("count(//div/@*)", document).NumberValue);

        // Unprefixed attribute name tests only match attributes in no namespace
        Assert.Equal("@title", Ids(Snapshot(document, "//div/@Title")));
        Assert.Equal("@ns:title", Ids(Snapshot(document, "//div/@n:title", resolver: new Resolver(("n", "urn:ns")))));
    }

    [Theory]
    [InlineData("_html-default-element-ns")]
    [InlineData("_html-xpath-fn")]
    public void Resolver_CanUseFormerHtmlHelperPrefixesInHtml(string prefix)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var item = document.CreateElementNS("urn:test", prefix + ":item");
        document.Body!.AppendChild(item);

        Assert.Same(item, Assert.Single(Snapshot(document, "//" + prefix + ":item", resolver: new Resolver((prefix, "urn:test")))));
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => Snapshot(document, "//" + prefix + ":item")).Name);
    }

    [Theory]
    [InlineData("_html-default-element-ns")]
    [InlineData("_html-xpath-fn")]
    public void Resolver_CanUseFormerHtmlHelperPrefixesInXml(string prefix)
    {
        var document = XmlDocumentParser.ParseDocument($"<root xmlns:{prefix}='urn:test'><{prefix}:item/></root>");

        Assert.Single(Snapshot(document, "//" + prefix + ":item", resolver: new Resolver((prefix, "urn:test"))));
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => Snapshot(document, "//" + prefix + ":item")).Name);
    }

    [Fact]
    public void XmlDocument_NoRewriting()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns='http://www.w3.org/1999/xhtml'><DIV Id='a'/></root>");
        Assert.Empty(Snapshot(document, "//DIV"));
        Assert.Single(Snapshot(document, "//h:DIV", resolver: new Resolver(("h", "http://www.w3.org/1999/xhtml"))));
        Assert.Empty(Snapshot(document, "//h:div", resolver: new Resolver(("h", "http://www.w3.org/1999/xhtml"))));
        Assert.Single(Snapshot(document, "//*[@Id]"));
        Assert.Empty(Snapshot(document, "//*[@id]"));
    }

    [Fact]
    public void XmlDocument_NamespaceAxisAndXmlPrefix()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns:a='urn:a' xml:lang='en' b='1'/>");
        Assert.Equal(2d, document.Evaluate("count(/root/namespace::*)", document).NumberValue); // a and xml
        Assert.Equal("urn:a", document.Evaluate("string(/root/namespace::a)", document).StringValue);
        Assert.Equal("en", document.Evaluate("string(/root/@xml:lang)", document).StringValue);
        Assert.Equal(2d, document.Evaluate("count(/root/@*)", document).NumberValue); // xmlns attributes are not attributes

        // Namespace nodes are not DOM nodes
        Assert.Equal(0u, document.Evaluate("/root/namespace::*", document, type: XPathResult.OrderedNodeSnapshotType).SnapshotLength);
        Assert.Equal("@b", Ids(Snapshot(document, "/root/namespace::* | /root/@b")));
    }

    [Fact]
    public void Resolver_CustomImplementation()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns:p='urn:p'><p:item/><p:item/></root>");
        var resolver = new Resolver(("q", "urn:p"));
        Assert.Equal(2, Snapshot(document, "//q:item", resolver: resolver).Count);
        Assert.Equal(new string?[] { "q" }, resolver.Lookups.Distinct());
    }

    [Fact]
    public void Resolver_NodeResolver()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns:p='urn:p'><child xmlns:c='urn:c'><c:x/></child><p:item/></root>");
        var child = document.DocumentElement!.FirstElementChild!;
        Assert.Same(child, document.CreateNSResolver(child));
        Assert.Same(child, new XPathEvaluator().CreateNSResolver(child));
        Assert.Single(Snapshot(document, "//c:x", resolver: child));
        Assert.Single(Snapshot(document, "//p:item", resolver: child));
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//c:x", document, document.DocumentElement)).Name);
    }

    [Fact]
    public void Resolver_UnresolvedPrefix()
    {
        var document = XmlDocumentParser.ParseDocument("<root/>");
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//p:item", document)).Name);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//p:item", document, new Resolver())).Name);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//@p:a", document, new Resolver())).Name);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//p:*", document, new Resolver())).Name);
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("//p:item", document, new ThrowingResolver())).Name);

        // The expression can be created: the prefixes are resolved on evaluation
        var expression = document.CreateExpression("//p:item");
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => expression.Evaluate(document)).Name);
    }

    [Fact]
    public void Resolver_ResolvesPrefixesOnEachEvaluation()
    {
        var document = XmlDocumentParser.ParseDocument("<root xmlns:a='urn:a' xmlns:b='urn:b'><a:x/><b:x/><b:x/></root>");
        var resolver = new Resolver(("p", "urn:a"));
        var expression = document.CreateExpression("count(//p:x)", resolver);
        Assert.Equal(1d, expression.Evaluate(document).NumberValue);
        resolver.Namespaces["p"] = "urn:b";
        Assert.Equal(2d, expression.Evaluate(document).NumberValue);
    }

    [Theory]
    [InlineData("//[")]
    [InlineData("")]
    [InlineData("1 +")]
    [InlineData("//a[")]
    [InlineData("//a]")]
    [InlineData("'unterminated")]
    [InlineData("//a::b")]
    [InlineData("unknown::a")]
    [InlineData("@")]
    [InlineData("1 2")]
    public void SyntaxErrors(string expression)
    {
        var html = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var xml = XmlDocumentParser.ParseDocument("<root/>");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => html.CreateExpression(expression)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => html.Evaluate(expression, html)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => xml.Evaluate(expression, xml)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => new XPathEvaluator().CreateExpression(expression)).Name);
    }

    [Fact]
    public void UnknownFunction()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => document.Evaluate("unknown()", document)).Name);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => document.Evaluate("p:unknown()", document, new Resolver(("p", "urn:p")))).Name);
    }

    [Fact]
    public void Variables_AreNotSupported()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Equal("NamespaceError", Assert.Throws<DomException>(() => document.Evaluate("$x", document)).Name);
    }

    [Fact]
    public void ArgumentValidation()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Throws<ArgumentNullException>(() => document.Evaluate(null!, document));
        Assert.Throws<ArgumentNullException>(() => document.Evaluate("/", null!));
        Assert.Throws<ArgumentNullException>(() => document.CreateExpression(null!));
        Assert.Throws<ArgumentNullException>(() => document.CreateExpression("/").Evaluate(null!));
        Assert.Throws<ArgumentNullException>(() => document.CreateNSResolver(null!));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => document.Evaluate("/", document, type: 10)).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => document.Evaluate("/", document, type: ushort.MaxValue)).Name);
    }

    [Fact]
    public void AnyType_ResultTypes()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p><p>b</p>");
        Assert.Equal(XPathResult.NumberType, document.Evaluate("1", document).ResultType);
        Assert.Equal(XPathResult.StringType, document.Evaluate("'1'", document).ResultType);
        Assert.Equal(XPathResult.BooleanType, document.Evaluate("true()", document).ResultType);

        var nodes = document.Evaluate("//p", document);
        Assert.Equal(XPathResult.UnorderedNodeIteratorType, nodes.ResultType);
        Assert.Equal("a", nodes.IterateNext()!.TextContent);
        Assert.Equal("b", nodes.IterateNext()!.TextContent);
        Assert.Null(nodes.IterateNext());
        Assert.Null(nodes.IterateNext());
    }

    [Theory]
    [InlineData(XPathResult.UnorderedNodeIteratorType)]
    [InlineData(XPathResult.OrderedNodeIteratorType)]
    [InlineData(XPathResult.UnorderedNodeSnapshotType)]
    [InlineData(XPathResult.OrderedNodeSnapshotType)]
    [InlineData(XPathResult.AnyUnorderedNodeType)]
    [InlineData(XPathResult.FirstOrderedNodeType)]
    public void NodeSetResultTypes(ushort type)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p id=a><b id=b></b></p><i id=c></i>");
        var result = document.Evaluate("//i | //b | //p", document, type: type);
        Assert.Equal(type, result.ResultType);
        Assert.Throws<TypeErrorException>(() => result.NumberValue);
        Assert.Throws<TypeErrorException>(() => result.StringValue);
        Assert.Throws<TypeErrorException>(() => result.BooleanValue);

        var isIterator = type is XPathResult.UnorderedNodeIteratorType or XPathResult.OrderedNodeIteratorType;
        var isSnapshot = type is XPathResult.UnorderedNodeSnapshotType or XPathResult.OrderedNodeSnapshotType;
        var isSingle = type is XPathResult.AnyUnorderedNodeType or XPathResult.FirstOrderedNodeType;

        if (isIterator)
        {
            Assert.Equal("a", ((Element)result.IterateNext()!).Id);
            Assert.Equal("b", ((Element)result.IterateNext()!).Id);
            Assert.Equal("c", ((Element)result.IterateNext()!).Id);
            Assert.Null(result.IterateNext());
            Assert.False(result.InvalidIteratorState);
        }
        else
        {
            Assert.Throws<TypeErrorException>(() => result.IterateNext());
            Assert.False(result.InvalidIteratorState);
        }

        if (isSnapshot)
        {
            Assert.Equal(3u, result.SnapshotLength);
            Assert.Equal("a", ((Element)result.SnapshotItem(0)!).Id);
            Assert.Equal("b", ((Element)result.SnapshotItem(1)!).Id);
            Assert.Equal("c", ((Element)result.SnapshotItem(2)!).Id);
            Assert.Null(result.SnapshotItem(3));
            Assert.Null(result.SnapshotItem(uint.MaxValue));
        }
        else
        {
            Assert.Throws<TypeErrorException>(() => result.SnapshotLength);
            Assert.Throws<TypeErrorException>(() => result.SnapshotItem(0));
        }

        if (isSingle)
        {
            Assert.Equal("a", ((Element)result.SingleNodeValue!).Id);
        }
        else
        {
            Assert.Throws<TypeErrorException>(() => result.SingleNodeValue);
        }
    }

    [Theory]
    [InlineData(XPathResult.UnorderedNodeIteratorType)]
    [InlineData(XPathResult.OrderedNodeIteratorType)]
    [InlineData(XPathResult.UnorderedNodeSnapshotType)]
    [InlineData(XPathResult.OrderedNodeSnapshotType)]
    [InlineData(XPathResult.AnyUnorderedNodeType)]
    [InlineData(XPathResult.FirstOrderedNodeType)]
    public void NodeSetResultTypes_EmptyNodeSet(ushort type)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var result = document.Evaluate("//missing", document, type: type);
        switch (type)
        {
            case XPathResult.UnorderedNodeIteratorType or XPathResult.OrderedNodeIteratorType:
                Assert.Null(result.IterateNext());
                break;
            case XPathResult.UnorderedNodeSnapshotType or XPathResult.OrderedNodeSnapshotType:
                Assert.Equal(0u, result.SnapshotLength);
                Assert.Null(result.SnapshotItem(0));
                break;
            default:
                Assert.Null(result.SingleNodeValue);
                break;
        }
    }

    [Theory]
    [InlineData("1", XPathResult.NumberType)]
    [InlineData("'a'", XPathResult.StringType)]
    [InlineData("true()", XPathResult.BooleanType)]
    public void ScalarResultTypes_AccessorsOfOtherTypesThrow(string expression, ushort type)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var result = document.Evaluate(expression, document);
        Assert.Equal(type, result.ResultType);
        if (type != XPathResult.NumberType)
            Assert.Throws<TypeErrorException>(() => result.NumberValue);

        if (type != XPathResult.StringType)
            Assert.Throws<TypeErrorException>(() => result.StringValue);

        if (type != XPathResult.BooleanType)
            Assert.Throws<TypeErrorException>(() => result.BooleanValue);

        Assert.Throws<TypeErrorException>(() => result.SingleNodeValue);
        Assert.Throws<TypeErrorException>(() => result.SnapshotLength);
        Assert.Throws<TypeErrorException>(() => result.SnapshotItem(0));
        Assert.Throws<TypeErrorException>(() => result.IterateNext());
        Assert.False(result.InvalidIteratorState);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("'a'")]
    [InlineData("true()")]
    public void ScalarExpressions_CannotBeConvertedToNodeSets(string expression)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        for (var type = XPathResult.UnorderedNodeIteratorType; type <= XPathResult.FirstOrderedNodeType; type++)
        {
            Assert.Throws<TypeErrorException>(() => document.Evaluate(expression, document, type: type));
        }
    }

    [Theory]
    // Strings to numbers use the XPath Number production (no exponent, no leading '+', no thousands separator)
    [InlineData("'  12 '", 12)]
    [InlineData("'-1.5'", -1.5)]
    [InlineData("'.5'", 0.5)]
    [InlineData("'5.'", 5)]
    [InlineData("'\t\r\n7\n'", 7)]
    [InlineData("''", double.NaN)]
    [InlineData("'   '", double.NaN)]
    [InlineData("'abc'", double.NaN)]
    [InlineData("'.'", double.NaN)]
    [InlineData("'-'", double.NaN)]
    [InlineData("'1.2.3'", double.NaN)]
    [InlineData("'+1'", double.NaN)]
    [InlineData("'1e3'", double.NaN)]
    [InlineData("'1,000'", double.NaN)]
    [InlineData("'Infinity'", double.NaN)]
    [InlineData("'- 1'", double.NaN)]
    [InlineData("true()", 1)]
    [InlineData("false()", 0)]
    [InlineData("//li", 3)]
    [InlineData("//li[2]", double.NaN)]
    [InlineData("//li | //p", 3)]
    [InlineData("//missing", double.NaN)]
    public void Conversions_ToNumber(string expression, double expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li> 3 </li><li>x</li></ul><p>4</p>");
        Assert.Equal(expected, document.Evaluate(expression, document, type: XPathResult.NumberType).NumberValue);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("1", "1")]
    [InlineData("-1", "-1")]
    [InlineData("1.5", "1.5")]
    [InlineData("0.1 + 0.2", "0.30000000000000004")]
    [InlineData("0.0000001", "0.0000001")]
    [InlineData("1 div 3", "0.3333333333333333")]
    [InlineData("12345678901234567", "12345678901234568")]
    [InlineData("100000000000000000000", "100000000000000000000")]
    [InlineData("100000000000000000000000", "100000000000000000000000")]
    [InlineData("-1000000000000000000000.5", "-1000000000000000000000")]
    [InlineData("123456789012345.6", "123456789012345.6")]
    [InlineData("0.00000000012345678901234567", "0.00000000012345678901234568")]
    [InlineData("-0.000001", "-0.000001")]
    [InlineData("0 div 0", "NaN")]
    [InlineData("1 div 0", "Infinity")]
    [InlineData("-1 div 0", "-Infinity")]
    [InlineData("true()", "true")]
    [InlineData("false()", "false")]
    [InlineData("//li", "a")]
    [InlineData("//p | //li", "a")]
    [InlineData("//missing", "")]
    public void Conversions_ToString(string expression, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li>a</li><li>b</li></ul><p>c</p>");
        Assert.Equal(expected, document.Evaluate(expression, document, type: XPathResult.StringType).StringValue);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-0", false)]
    [InlineData("0 div 0", false)]
    [InlineData("0.5", true)]
    [InlineData("1 div 0", true)]
    [InlineData("''", false)]
    [InlineData("' '", true)]
    [InlineData("'0'", true)]
    [InlineData("//li", true)]
    [InlineData("//missing", false)]
    [InlineData("//li[. = '']", true)]
    public void Conversions_ToBoolean(string expression, bool expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul><li></li></ul>");
        Assert.Equal(expected, document.Evaluate(expression, document, type: XPathResult.BooleanType).BooleanValue);
    }

    [Fact]
    public void Results_AreInDocumentOrder()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div id=a title=t><span id=b></span><span id=c></span></div><span id=d></span>");
        Assert.Equal("a,@title,b,c,d", Ids(Snapshot(document, "//span | //@title | //div")));
        Assert.Equal("a,@id,@title", Ids(Snapshot(document, "//div/@* | //div")));
        Assert.Equal("a", ((Element)document.Evaluate("//span | //div", document, type: XPathResult.FirstOrderedNodeType).SingleNodeValue!).Id);
        Assert.Equal("b", ((Element)document.Evaluate("//span[@id='d']/preceding::span", document, type: XPathResult.FirstOrderedNodeType).SingleNodeValue!).Id);
        Assert.Equal("a", document.Evaluate("string(//span[@id='d']/preceding::*/@id)", document).StringValue);
        Assert.Equal("b,c", Ids(Snapshot(document, "//span[@id='d']/preceding::span")));
    }

    [Fact]
    public void Results_NodeSetsDoNotContainDuplicates()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p id=a><b id=b></b></p>");
        Assert.Equal("a,b", Ids(Snapshot(document, "//p | //* [@id] | //b | //b/..")));
    }

    [Fact]
    public void Iterator_IsInvalidatedByAttributeAndTextMutations()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p><p>b</p>");
        var result = document.Evaluate("//p", document, type: XPathResult.UnorderedNodeIteratorType);
        document.QuerySelector("p")!.SetAttribute("x", "1");
        Assert.True(result.InvalidIteratorState);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => result.IterateNext()).Name);

        result = document.Evaluate("//p", document, type: XPathResult.OrderedNodeIteratorType);
        ((Text)document.QuerySelector("p")!.FirstChild!).Data = "changed";
        Assert.True(result.InvalidIteratorState);
    }

    [Fact]
    public void Iterator_IsNotInvalidatedByMutationsOfAnotherDocument()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p>");
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p>");
        var result = document.Evaluate("//p", document, type: XPathResult.OrderedNodeIteratorType);
        other.Body!.Append("x");
        Assert.False(result.InvalidIteratorState);
        Assert.NotNull(result.IterateNext());
    }

    [Fact]
    public void Snapshot_IsNotInvalidatedByMutations()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p>a</p><p>b</p>");
        var result = document.Evaluate("//p", document, type: XPathResult.OrderedNodeSnapshotType);
        var first = result.SnapshotItem(0)!;
        first.ParentNode!.RemoveChild(first);
        Assert.False(result.InvalidIteratorState);
        Assert.Equal(2u, result.SnapshotLength);
        Assert.Same(first, result.SnapshotItem(0));
    }

    [Fact]
    public void Expression_CanBeEvaluatedAgainstSeveralDocuments()
    {
        var expression = new XPathEvaluator().CreateExpression("count(//item)");
        var html = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><item></item><ITEM></ITEM>");
        var xml = XmlDocumentParser.ParseDocument("<root><item/><ITEM/><item/></root>");
        Assert.Equal(2d, expression.Evaluate(html).NumberValue);
        Assert.Equal(2d, expression.Evaluate(xml).NumberValue);
        Assert.Equal(2d, expression.Evaluate(html.Body!).NumberValue);

        // The result argument is ignored: a new result is returned
        var previous = expression.Evaluate(html);
        Assert.NotSame(previous, expression.Evaluate(html, XPathResult.AnyType, previous));
    }

    [Fact]
    public void Expression_IsEvaluatedRelativeToTheContextNode()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul id=a><li>1<li>2</ul><ul id=b><li>3</ul>");
        var expression = document.CreateExpression("count(li)");
        Assert.Equal(2d, expression.Evaluate(document.GetElementById("a")!).NumberValue);
        Assert.Equal(1d, expression.Evaluate(document.GetElementById("b")!).NumberValue);
        Assert.Equal(0d, expression.Evaluate(document).NumberValue);
    }

    [Fact]
    public void XPathEvaluator_Evaluate()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p id=x></p>");
        var evaluator = new XPathEvaluator();
        var result = evaluator.Evaluate("//P[@ID='x']", document, type: XPathResult.FirstOrderedNodeType);
        Assert.Same(document.GetElementById("x"), result.SingleNodeValue);
    }

    [Fact]
    public void CreatedDocuments()
    {
        var html = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>").Implementation.CreateHtmlDocument("t");
        html.Body!.AppendChild(html.CreateElement("p"));
        Assert.Single(Snapshot(html, "//P"));

        var xml = html.Implementation.CreateDocument("http://www.w3.org/1999/xhtml", "html");
        xml.DocumentElement!.AppendChild(xml.CreateElementNS("http://www.w3.org/1999/xhtml", "p"));
        Assert.Empty(Snapshot(xml, "//p"));
        Assert.Single(Snapshot(xml, "//h:p", resolver: new Resolver(("h", "http://www.w3.org/1999/xhtml"))));
    }

    [Fact]
    public void LargeDocument()
    {
        var builder = new System.Text.StringBuilder("<!DOCTYPE html><ul>");
        for (var i = 0; i < 2000; i++)
        {
            builder.Append("<li data-i=").Append(i).Append('>').Append(i).Append("</li>");
        }

        var document = HtmlDocumentParser.ParseDocument(builder.Append("</ul>").ToString());
        Assert.Equal(2000d, document.Evaluate("count(//li)", document).NumberValue);
        Assert.Equal(1999000d, document.Evaluate("sum(//li)", document).NumberValue);
        Assert.Equal("1500", document.Evaluate("string(//li[@data-i = 1500])", document).StringValue);
        Assert.Equal("1999", document.Evaluate("string(//li[last()])", document).StringValue);
        var snapshot = document.Evaluate("//li[position() mod 2 = 0]", document, type: XPathResult.OrderedNodeSnapshotType);
        Assert.Equal(1000u, snapshot.SnapshotLength);
        Assert.Equal("999", snapshot.SnapshotItem(499)!.TextContent);
    }

    // The steps with a position and the string functions are replaced before System.Xml.XPath evaluates an expression: the
    // results are the ones of the original expression
    [Theory]
    [InlineData("//b/following-sibling::a[1]")]
    [InlineData("//b/following-sibling::a[2]")]
    [InlineData("//b/following-sibling::a[0]")]
    [InlineData("//b/following-sibling::a[1000]")]
    [InlineData("//b/preceding-sibling::a[1]")]
    [InlineData("//b/preceding-sibling::a[3]")]
    [InlineData("//a/preceding-sibling::a[1]")]
    [InlineData("//a/following-sibling::a[1]")]
    [InlineData("//node()/following-sibling::node()[1]")]
    [InlineData("//node()/preceding-sibling::node()[2]")]
    [InlineData("//*/following-sibling::*[1][self::a]")]
    [InlineData("//*/following-sibling::*[1][self::a][1]/@id")]
    [InlineData("//*/preceding-sibling::*[2][position() = 1][last() = 1]")]
    [InlineData("//text()/following-sibling::text()[1]")]
    [InlineData("//*/following-sibling::comment()[1]")]
    [InlineData("//*/preceding-sibling::processing-instruction()[1]")]
    [InlineData("//@id/following-sibling::a[1]")]
    [InlineData("/following-sibling::a[1]")]
    [InlineData("//following-sibling::a[1]")]
    [InlineData("//c//preceding-sibling::*[1]")]
    [InlineData("//*[following-sibling::a[1]]")]
    [InlineData("//*[following-sibling::*[1][self::b]/following-sibling::a[1]/@id = 'a4']")]
    [InlineData("(//b)[2]/preceding-sibling::*[1]/following-sibling::*[2]/following-sibling::a[1]")]
    [InlineData("//a[1] | //b/following-sibling::a[1] | //c")]
    [InlineData("id('b2')/following-sibling::a[1]")]
    [InlineData("(//b/following-sibling::a[1])[2]")]
    [InlineData("//c/a[1]/following-sibling::a[1]/..")]
    [InlineData("count(//b/following-sibling::a[1]) + count(//b/following-sibling::a)")]
    [InlineData("string(//b/following-sibling::a[1])")]
    [InlineData("//*[contains(concat(' ', @id, ' '), ' a4 ')]")]
    [InlineData("//*[contains(@id, 'a')][2]")]
    [InlineData("//*[contains(@id, 'a')][last()]")]
    [InlineData("//*[contains(@id, '')]")]
    [InlineData("//*[substring-before(@id, '4')]")]
    [InlineData("//*[substring-after(@id, 'a') > 3]")]
    [InlineData("//*[translate(@id, 'ab', '') = 2]")]
    [InlineData("//*[concat(@id, '')]")]
    [InlineData("concat(1 div 3, true(), //b, ' ', 0 div 0, 1000000 * 1000000 * 1000000 * 1000000)")]
    [InlineData("concat(//none, .)")]
    [InlineData("contains(//b, 'b')")]
    [InlineData("contains('', '')")]
    [InlineData("contains(12345, 34)")]
    [InlineData("substring-before('a=b=c', '=')")]
    [InlineData("substring-before('a=b=c', 'd')")]
    [InlineData("substring-before('a=b=c', '')")]
    [InlineData("substring-after('a=b=c', '=')")]
    [InlineData("substring-after('a=b=c', 'd')")]
    [InlineData("substring-after('a=b=c', '')")]
    [InlineData("translate('bar', 'abc', 'AB')")]
    [InlineData("translate('bar', 'aabr', 'xyz')")]
    [InlineData("translate('The quick brown fox', 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz', 'abcdefghijklmnopqrstuvwxyz')")]
    [InlineData("string-length(translate(//c, ' ', ''))")]
    [InlineData("//b\0/following-sibling::a[1]")]
    [InlineData("//a[//b]")]
    [InlineData("//a[//zz]")]
    [InlineData("//a[//b and @id]")]
    [InlineData("//a[@id or //b]")]
    [InlineData("//a[@id='a2' or //b = 'b2']")]
    [InlineData("//a[//b[. = 'b2']]")]
    [InlineData("//a[//b[. = 'zz']]")]
    [InlineData("//*[/root/b[last()]]")]
    [InlineData("//*[. = /root/b[last()]]")]
    [InlineData("//*[/root/b[last()] = .]")]
    [InlineData("//*[/root/b[last()]/preceding-sibling::a[1] = .]")]
    [InlineData("//a[count(//b) = 6]")]
    [InlineData("//a[count(//b)]")]
    [InlineData("//a[count(//b) - 4]")]
    [InlineData("//a[count(b | //b) > 5]")]
    [InlineData("//a[count( //b[position() < 3] ) = 2]")]
    [InlineData("//a[position() = count(//b[position() < 3])]")]
    [InlineData("//a[not(//b)]")]
    [InlineData("//a[not(//zz) and not(//yy)]")]
    [InlineData("//a[contains(//b, 'b0')]")]
    [InlineData("//a[contains(concat(//b, ., //c), 'a1')]")]
    [InlineData("//a[starts-with(.,//a)]")]
    [InlineData("//a[contains(b | //a, 'a1')]")]
    [InlineData("//a[substring(//b, 1, count(//c)) = 'b']")]
    [InlineData("//a[string-length(//b) = 2]")]
    [InlineData("//a[string(//b)]")]
    [InlineData("//a[/]")]
    [InlineData("//a[/ = 'x']")]
    [InlineData("//a[/*]")]
    [InlineData("//a[/*/b|//c]")]
    [InlineData("//a[(//b)[2] = 'b2']")]
    [InlineData("//a[(//b[last()])[1]]")]
    [InlineData("//a[//b[//c[//a[last()]]]]")]
    [InlineData("//a[//b[count(//c) = 1][2]]")]
    [InlineData("//a[count(//*[not(//a[@id = 'zz'])]) > 3]")]
    [InlineData("//a[-//b]")]
    [InlineData("//a[//b * 2 = 3 or //c]")]
    [InlineData("//a[//* * 2 = 3 or 1]")]
    [InlineData("//a[number(//b) != number(//b)]")]
    [InlineData("//a[sum(//b/@id) = 1 or sum(/zz) = 0]")]
    [InlineData("//a[name(//*) = 'root'][local-name(//c)='c']")]
    [InlineData("//a[id('b0')]")]
    [InlineData("//a[id(//b)]")]
    [InlineData("//b[//a/ancestor::*[last()]]")]
    [InlineData("count(//a[/root])")]
    [InlineData("(//a | //b)[//c][2]")]
    [InlineData("//a[ancestor::*[//b]][@id = //a[last()]/@id]")]
    [InlineData("//*//a")]
    [InlineData("//*//a[@id]")]
    [InlineData("//*//a[not(preceding-sibling::b)][@id = 'a2']")]
    [InlineData("//*//a[1]")]
    [InlineData("//*//a[last()]/@id")]
    [InlineData("//*//@id")]
    [InlineData("//*//@id/..")]
    [InlineData("//*//..")]
    [InlineData("//@id//.")]
    [InlineData("//*//text()")]
    [InlineData("//*//node()//comment()")]
    [InlineData("(//a | //*)//b")]
    [InlineData("//a/ancestor::*[1]//b")]
    [InlineData("//a/ancestor-or-self::*[position() < 3]//node()")]
    [InlineData("//a/preceding::node()[2]//node()")]
    [InlineData("//*[//root//a]")]
    [InlineData("count(//*//a) * 2 + 1")]
    [InlineData("//following-sibling::node()[.//ancestor-or-self::node()//b]")]
    [InlineData("//following-sibling::node()[count(following-sibling::*)][@id]")]
    [InlineData("//a[count(preceding-sibling::a) = 1]")]
    [InlineData("//node()[count(preceding-sibling::node()) mod 2 = 0]")]
    [InlineData("//node()[count(following-sibling::text()) = 2]")]
    [InlineData("//a[count(preceding-sibling::a)]")]
    [InlineData("//a[count(following-sibling::*) > count(preceding-sibling::*)]")]
    [InlineData("//@id[count(preceding-sibling::node()) = 0]")]
    [InlineData("//namespace::*[count(following-sibling::*) = 0]")]
    [InlineData("count(following-sibling::*)")]
    [InlineData("//*//ancestor :: *")]
    [InlineData("//* // namespace\n::*")]
    [InlineData("//a[count ( preceding-sibling\t:: a ) = 1] // b [ @id ]")]
    public void RewrittenExpressions_ReturnTheResultsOfTheOriginalOnes(string expression)
    {
        var document = XmlDocumentParser.ParseDocument("""
            <root><b id="b0">b0</b><a id="a1">a1</a>text<b id="b2">b2</b><!--1--><c id="c"><a id="a2"/> <a id="a3"/><b/><?pi 1?><a id="a5"/></c><a id="a4"/><![CDATA[x]]>y<?pi 2?><b id="b5"/><a id="a6">a6</a><b id="b6"/>end<b/></root>
            """);
        var original = System.Xml.XPath.XPathExpression.Compile(expression);
        original.SetContext(new DomXsltContext(resolver: null, htmlPrefix: null, functionPrefix: null));
        foreach (var context in new Node[] { document, document.DocumentElement!, document.GetElementsByTagName("c")[0]! })
        {
            var expected = new DomXPathNavigator(context).Evaluate(original);
            var actual = document.Evaluate(expression, context);
            switch (expected)
            {
                case string text:
                    Assert.Equal(text, actual.StringValue);
                    break;
                case double number:
                    Assert.Equal(number, actual.NumberValue);
                    break;
                case bool boolean:
                    Assert.Equal(boolean, actual.BooleanValue);
                    break;
                default:
                    foreach (XPathNavigator node in (XPathNodeIterator)expected)
                    {
                        Assert.Same(node.UnderlyingObject, actual.IterateNext());
                    }

                    Assert.Null(actual.IterateNext());
                    break;
            }
        }
    }

    // The siblings of a node are not visited for each node of the step
    [Theory(DisableParallelization = true)]
    [InlineData("//h2|//p", 160_000)]
    [InlineData("//h2/following-sibling::p[1]", 80_000)]
    [InlineData("//h2/preceding-sibling::p[1]", 79_999)]
    [InlineData("//h2/following-sibling::*[2][self::h2]", 79_999)]
    [InlineData("//h2/following-sibling::h3[1]", 0)]
    public void Siblings_OfManyNodes_AreFoundInLinearTime(string expression, int expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<h2>a</h2><p>b</p>", 80_000)));
        var result = CpuTimeBudget.Run("Evaluating " + expression, TimeSpan.FromSeconds(10), () => document.Evaluate(expression, document, type: XPathResult.OrderedNodeSnapshotType));
        Assert.Equal((uint)expected, result.SnapshotLength);
    }

    // The siblings are counted together when the parent has many children
    [Theory(DisableParallelization = true)]
    [InlineData("//h2[count(preceding-sibling::h2) < 10]", 10)]
    [InlineData("//h2[count(following-sibling::h2) < 10]", 10)]
    [InlineData("//p[count(preceding-sibling::*) mod 2 = 1]", 80_000)]
    public void SiblingCounts_OfManyNodes_TakeALinearTime(string expression, int expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<h2>a</h2> text <p>b</p>", 80_000)));
        var result = CpuTimeBudget.Run("Evaluating " + expression, TimeSpan.FromSeconds(10), () => document.Evaluate(expression, document, type: XPathResult.OrderedNodeSnapshotType));
        Assert.Equal((uint)expected, result.SnapshotLength);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(100)]
    public void SiblingCounts_FollowTheNodesOfTheDocument(int count)
    {
        var document = XmlDocumentParser.ParseDocument("<r/>");
        var root = document.DocumentElement!;
        for (var i = 0; i < count; i++)
        {
            // A run of text nodes is a single node, and an empty one is not a node
            root.Append("x", "y");
            root.Append(document.CreateElement("a"), document.CreateTextNode(""), document.CreateElement("b"), document.CreateComment("c"));
        }

        var last = root.LastElementChild!;
        Assert.Equal(count, Count("count(preceding-sibling::a)", last));
        Assert.Equal(count - 1, Count("count(preceding-sibling::b)", last));
        Assert.Equal((count * 4) - 2, Count("count(preceding-sibling::node())", last));
        Assert.Equal(count, Count("count(preceding-sibling::text())", last));
        Assert.Equal(1, Count("count(following-sibling::node())", last));
        Assert.Equal(count - 1, Count("count(following-sibling::text())", root.FirstChild!));
        Assert.Equal(count, Count("count(following-sibling::a)", root.ChildNodes[1]!));
        Assert.Equal(0, Count("count(preceding-sibling::node())", root.ChildNodes[1]!));
        root.FirstElementChild!.Remove();
        Assert.Equal(count - 1, Count("count(preceding-sibling::a)", last));

        // The same number as the axis, which selects all the children for an empty text node
        var empty = root.InsertBefore(document.CreateTextNode(""), root.FirstElementChild);
        Assert.Equal(Count("count(preceding-sibling::*[true()])", empty), Count("count(preceding-sibling::*)", empty));

        double Count(string expression, Node node) => document.Evaluate(expression, node).NumberValue;
    }

    // The nodes selected twice by a step are returned once, in the tree order
    [Theory]
    [InlineData("a")]
    [InlineData("node()")]
    public void NestedDescendants_AreInTreeOrder(string nodeTest)
    {
        var random = new Random(42);
        var document = XmlDocumentParser.ParseDocument("<a/>");
        List<Element> elements = [document.DocumentElement!];
#pragma warning disable CA5394 // The tree is reproducible (seeded), not secret
        for (var i = 0; i < 400; i++)
        {
            var element = document.CreateElement(random.Next(3) == 0 ? "b" : "a");
            elements[random.Next(2) == 0 ? ^1 : random.Next(elements.Count)].Append(element);
            elements.Add(element);
        }
#pragma warning restore CA5394

        var expected = document.Descendants().Where(node => node.ParentNode is not Document && (nodeTest is "node()" || node is Element { LocalName: "a" }));
        var result = document.Evaluate("//*//" + nodeTest, document, type: XPathResult.OrderedNodeSnapshotType);
        Assert.Equal(expected, Enumerable.Range(0, (int)result.SnapshotLength).Select(i => result.SnapshotItem((uint)i)!));
    }

    // The result of a subtraction or of a negation is a position, not a condition
    [Theory]
    [InlineData("//*//*[.-1]", "b c d")]
    [InlineData("//*//*[--1]", "b e")]
    [InlineData("//*//*[-@n]", "c e")]
    public void NestedDescendants_WithAPositionComputedFromANode(string expression, string expected)
    {
        var document = XmlDocumentParser.ParseDocument("<a><b n='1'>2</b><c n='-2'>3</c><d><e n='-1'>4</e></d></a>");
        var result = document.Evaluate(expression, document, type: XPathResult.OrderedNodeSnapshotType);
        Assert.Equal(expected, string.Join(' ', Enumerable.Range(0, (int)result.SnapshotLength).Select(i => result.SnapshotItem((uint)i)!.NodeName)));
    }

    [Theory(DisableParallelization = true)]
    [InlineData("count(//div//div)", 29_999)]
    [InlineData("count(//div//div//div[@id])", 1)]
    [InlineData("count(//div//div[1])", 29_999)]
    [InlineData("count(//div//@id/..)", 1)]
    public void DescendantsOfDeepElements_AreSelectedInLinearTime(string expression, int expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<div>", 29_999)) + "<div id=a>");
        var result = CpuTimeBudget.Run("Evaluating " + expression, TimeSpan.FromSeconds(12), () => document.Evaluate(expression, document, type: XPathResult.NumberType));
        Assert.Equal(expected, result.NumberValue);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("count(//div//div)", 2_999)]
    [InlineData("count(//div/descendant::div)", 2_999)]
    [InlineData("count(//div/ancestor::div)", 2_999)]
    [InlineData("count(//div//@id)", 1)]
    public void DeepElements_AreSortedInAReasonableTime(string expression, int expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<div>", 2_999)) + "<div id=a>");
        var result = CpuTimeBudget.Run("Evaluating " + expression, TimeSpan.FromSeconds(12), () => document.Evaluate(expression, document, type: XPathResult.NumberType));
        Assert.Equal(expected, result.NumberValue);
    }

    // The nodes of a deep tree are numbered after many comparisons: the order is the same before and after, and follows the changes of the tree
    [Theory]
    [InlineData(0, false)]
    [InlineData(10, false)]
    [InlineData(60, true)]
    public void DocumentOrder_IsTheTreeOrder(int depth, bool isNumbered)
    {
        var document = XmlDocumentParser.ParseDocument("<a>" + string.Concat(Enumerable.Repeat("<n>", depth)) + "<b><c>1</c>2<d><e/></d></b><f/><?g h?><i><j><k/></j></i>" + string.Concat(Enumerable.Repeat("</n>", depth)) + "</a>");
        var order = new DocumentOrder();
        Check();
        document.DocumentElement!.InsertBefore(document.QuerySelector("i")!, document.DocumentElement.FirstChild);
        Check();

        void Check()
        {
            List<Node> nodes = [document, .. document.Descendants()];
            for (var round = 0; round < 20; round++)
            {
                for (var i = 0; i < nodes.Count; i++)
                {
                    for (var j = 0; j < nodes.Count; j++)
                    {
                        if (i != j)
                        {
                            Assert.Equal(i < j, order.IsBefore(document, nodes[i], nodes[j]));
                        }
                    }
                }
            }

            Assert.Equal(isNumbered, order.IsNumbered);
        }
    }

    // Numbering the nodes of a shallow tree takes more time than its comparisons
    [Fact]
    public void DocumentOrder_WideTree_IsNotNumbered()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul>" + string.Concat(Enumerable.Repeat("<li>x<b>y</b></li>", 1_000)) + "</ul>");
        var order = new DocumentOrder();
        List<Node> nodes = [.. document.Descendants()];
        for (var i = 1; i < nodes.Count; i++)
        {
            Assert.True(order.IsBefore(document, nodes[i - 1], nodes[i]));
            Assert.False(order.IsBefore(document, nodes[i], nodes[i / 2]));
        }

        Assert.False(order.IsNumbered);
    }

    // Two node-sets that are lists of nodes are compared without a move
    [Fact]
    public void Comparison_OfTwoNodeSets_ChecksTheLimits()
    {
        const int Count = 2_000;
        var document = XmlDocumentParser.ParseDocument("<root>" + string.Concat(Enumerable.Repeat("<p/><q/>", Count)) + string.Concat(Enumerable.Repeat("<r/><s/>", Count)) + "</root>");
        var checks = 0;
        Assert.Equal(false, Evaluate(document, "//p/following-sibling::q[1] != //r/following-sibling::s[1]", new XPathNavigationCounter(() => checks++, static _ => { })));
        Assert.InRange(checks, Count * Count / XPathNavigationCounter.Interval, int.MaxValue);
    }

    // The text nodes of a run are visited once, and they are counted
    [Theory(DisableParallelization = true)]
    [InlineData("")]
    [InlineData(" ")]
    public void AdjacentTextNodes_AreSkippedInLinearTime(string data)
    {
        const int Count = 50_000;
        var document = XmlDocumentParser.ParseDocument("<root><a/><b/></root>");
        var root = document.DocumentElement!;
        var last = root.LastChild!;
        for (var i = 0; i < Count; i++)
        {
            root.InsertBefore(document.CreateTextNode(data), last);
        }

        var checks = 0;
        var counter = new XPathNavigationCounter(() => checks++, static _ => { });
        var result = CpuTimeBudget.Run("Navigating many adjacent text nodes", TimeSpan.FromSeconds(2), () => (
            Evaluate(document, "count(/root/node())", counter, new StripAllWhitespace()),
            Evaluate(document, "string(/root/b/preceding-sibling::node())", counter, new StripAllWhitespace()),
            Evaluate(document, "string(/root)", counter, new StripAllWhitespace())));
        Assert.Equal((2d, "", ""), result);
        Assert.InRange(checks, Count / XPathNavigationCounter.Interval, 20 * Count / XPathNavigationCounter.Interval);
    }

    private sealed class StripAllWhitespace : IXPathWhitespaceStripper
    {
        public bool IsStripped(Text firstOfRun)
        {
            for (Node? node = firstOfRun; node is Text text; node = node.NextSibling)
            {
                if (!string.IsNullOrWhiteSpace(text.Data))
                    return false;
            }

            return true;
        }
    }

    private static object Evaluate(Document document, string expression, XPathNavigationCounter counter, IXPathWhitespaceStripper? stripper = null)
    {
        var rewritten = XPathExpressionRewriter.RewriteWithNamespaces(expression, isHtml: false);
        var compiled = System.Xml.XPath.XPathExpression.Compile(rewritten.Expression);
        compiled.SetContext(new DomXsltContext(resolver: null, rewritten.HtmlPrefix, rewritten.FunctionPrefix));
        return new DomXPathNavigator(document, stripper, counter).Evaluate(compiled);
    }

    [Theory]
    [InlineData("//li[//li[. = 'zz']]", 0)]
    [InlineData("//li[/html/body//li[last()]]", 1000)]
    [InlineData("//li[count(//li[position() < 3]) = 2]", 1000)]
    [InlineData("//li[. = /html/body/ul/li[last()]]", 1)]
    [InlineData("//li[@id and not(/html/body/ul/li[last()])]", 0)]
    public void AbsolutePathsInPredicates_AreEvaluatedOnce(string expression, int expectedCount)
    {
        const int Count = 1000;
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><ul>" + string.Concat(Enumerable.Range(0, Count).Select(i => $"<li id=i{i.ToString(CultureInfo.InvariantCulture)}>x{i.ToString(CultureInfo.InvariantCulture)}</li>")) + "</ul>");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var result = document.Evaluate(expression, document, type: XPathResult.OrderedNodeSnapshotType);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 5_000_000);
        Assert.Equal((uint)expectedCount, result.SnapshotLength);
    }

    [Fact(DisableParallelization = true)]
    public void Translate_LongArguments_InLinearTime()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var expression = "translate('" + new string('a', 2_000_000) + "c','" + new string('b', 2_000_000) + "ca','xy')";
        Assert.Equal("", CpuTimeBudget.Run("Evaluating translate()", TimeSpan.FromSeconds(10), () => document.Evaluate(expression, document).StringValue));
    }

    // The cache of the compiled expressions is shared by all the documents
    [Fact(DisableParallelization = true)]
    public void LongExpressions_AreNotKeptInMemory()
    {
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < 50; i++)
        {
            var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
            var expression = document.CreateExpression("string-length('" + i.ToString(CultureInfo.InvariantCulture) + new string('a', 1_000_000) + "')");
            Assert.True(expression.Evaluate(document).NumberValue > 1_000_000);
            Assert.Equal(expression.Evaluate(document).NumberValue, expression.Evaluate(document.Body!).NumberValue);
        }

        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 40_000_000);
    }

    private sealed class Resolver(params (string Prefix, string Namespace)[] namespaces) : IXPathNSResolver
    {
        public Dictionary<string, string> Namespaces { get; } = namespaces.ToDictionary(item => item.Prefix, item => item.Namespace, StringComparer.Ordinal);

        public List<string?> Lookups { get; } = [];

        public string? LookupNamespaceUri(string? prefix)
        {
            Lookups.Add(prefix);
            return prefix is not null && Namespaces.TryGetValue(prefix, out var ns) ? ns : null;
        }
    }

    private sealed class ThrowingResolver : IXPathNSResolver
    {
        public string? LookupNamespaceUri(string? prefix) => throw new InvalidOperationException("resolver error");
    }

    [Fact]
    public void Documentation_XPathSnapshot()
    {
        #region WebPlatform_XPath
        var document = HtmlDocumentParser.ParseDocument("""
            <ul>
              <li data-price="12">Pen</li>
              <li data-price="45">Bag</li>
              <li data-price="30">Book</li>
            </ul>
            """);

        // A snapshot of the matching nodes, in document order
        var result = document.Evaluate("//li[@data-price > 20]", document, type: XPathResult.OrderedNodeSnapshotType);
        var names = new List<string>();
        for (var i = 0u; i < result.SnapshotLength; i++)
        {
            names.Add(result.SnapshotItem(i)!.TextContent!);
        }

        Assert.Equal(["Bag", "Book"], names);

        // The other result types: numbers, strings and booleans
        var total = document.Evaluate("sum(//li/@data-price)", document, type: XPathResult.NumberType).NumberValue;
        Assert.Equal(87, total);
        #endregion
    }

    private const string XslNamespace = "http://www.w3.org/1999/XSL/Transform";

    private static XsltProcessor CreateProcessor(string stylesheet)
    {
        var processor = new XsltProcessor();
        processor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
        return processor;
    }

    private static string Stylesheet(string content, string attributes = "") => $"""<xsl:stylesheet version="1.0" xmlns:xsl="{XslNamespace}"{attributes}>{content}</xsl:stylesheet>""";

    /// <summary>Transforms a source document and returns the XML serialization of the result document.</summary>
    private static string TransformToXml(string stylesheet, string source)
    {
        var result = CreateProcessor(stylesheet).TransformToDocument(XmlDocumentParser.ParseDocument(source));
        return new XmlSerializer().SerializeToString(result.DocumentElement!);
    }

    // The whitespace nodes are stripped from the source document only: the nodes of the expressions are not in the tree of the context node
    [Fact]
    public void Xslt_NestedDescendantsOfAnotherTree()
    {
        var stylesheet = Stylesheet("""
            <xsl:strip-space elements="*"/><xsl:output method="text"/>
            <xsl:variable name="f"><a><xsl:text> </xsl:text><a>1<b/><xsl:text> </xsl:text><b/></a></a></xsl:variable>
            <xsl:template match="/">
              <xsl:value-of select="count(exsl:node-set($f)//a//text())"/>,<xsl:value-of select="count(//a//text())"/>,<xsl:value-of select="count((exsl:node-set($f)//a | //a)//b)"/>
              <xsl:for-each select="exsl:node-set($f)//a">,<xsl:value-of select="count($s//a//text())"/>,<xsl:value-of select="count(.//b[count(preceding-sibling::node()) = 3])"/></xsl:for-each>
            </xsl:template><xsl:variable name="s" select="/"/>
            """, """ xmlns:exsl="http://exslt.org/common" """);
        var fragment = CreateProcessor(stylesheet).TransformToFragment(XmlDocumentParser.ParseDocument("<a> <a>1<b/> <b/></a></a>"), HtmlDocumentParser.ParseDocument("<!DOCTYPE html>"));
        Assert.Equal("3,1,4,1,1,1,1", fragment.TextContent!.Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal));
    }

    /// <summary>Transforms a source document with the text output method and returns the text.</summary>
    private static string TransformToText(string templates, string source)
    {
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var fragment = CreateProcessor(Stylesheet("""<xsl:output method="text"/>""" + templates)).TransformToFragment(XmlDocumentParser.ParseDocument(source), page);
        return fragment.TextContent ?? "";
    }

    [Fact]
    public void Documentation_XsltTransformToFragment()
    {
        #region WebPlatform_XsltTransformToFragment
        var stylesheet = XmlDocumentParser.ParseDocument("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/">
                <ul>
                  <xsl:for-each select="catalog/book">
                    <xsl:sort select="@year" data-type="number"/>
                    <li><xsl:value-of select="title"/></li>
                  </xsl:for-each>
                </ul>
              </xsl:template>
            </xsl:stylesheet>
            """);
        var source = XmlDocumentParser.ParseDocument("""
            <catalog>
              <book year="2004"><title>Second</title></book>
              <book year="1999"><title>First</title></book>
            </catalog>
            """);
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><body></body>");

        var processor = new XsltProcessor();
        processor.ImportStylesheet(stylesheet);

        // The elements in no namespace are HTML elements of the output document
        var fragment = processor.TransformToFragment(source, page);
        page.Body!.AppendChild(fragment);
        Assert.Equal("<ul><li>First</li><li>Second</li></ul>", page.Body.InnerHtml);
        #endregion
    }

    [Fact]
    public void Documentation_XsltParameters()
    {
        #region WebPlatform_XsltParameters
        var processor = new XsltProcessor();
        processor.ImportStylesheet(XmlDocumentParser.ParseDocument("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:output method="xml"/>
              <xsl:param name="greeting" select="'Hello'"/>
              <xsl:template match="/">
                <message><xsl:value-of select="concat($greeting, ', ', name)"/></message>
              </xsl:template>
            </xsl:stylesheet>
            """));
        processor.SetParameter("", "greeting", "Bonjour");

        // The result is a new XML document: its scripts never run
        var result = processor.TransformToDocument(XmlDocumentParser.ParseDocument("<name>Alice</name>"));
        Assert.Equal("application/xml", result.ContentType);
        Assert.Equal("Bonjour, Alice", result.DocumentElement!.TextContent);
        #endregion
    }

    [Fact]
    public void Xslt_OutputMethods()
    {
        var source = XmlDocumentParser.ParseDocument("<root/>");

        // The html method is detected from the html element in no namespace
        var html = CreateProcessor(Stylesheet("""<xsl:template match="/"><HTML><body><p>a</p></body></HTML></xsl:template>""")).TransformToDocument(source);
        Assert.Equal("text/html", html.ContentType);
        Assert.Equal("BackCompat", html.CompatMode);
        Assert.Equal("a", html.QuerySelector("p")!.TextContent);

        var htmlWithDoctype = CreateProcessor(Stylesheet("""<xsl:output method="html" doctype-system="about:legacy-compat"/><xsl:template match="/"><p>a</p></xsl:template>""")).TransformToDocument(source);
        Assert.Equal("CSS1Compat", htmlWithDoctype.CompatMode);
        Assert.Equal("a", htmlWithDoctype.Body!.TextContent);

        var xml = CreateProcessor(Stylesheet("""<xsl:template match="/"><r xmlns="urn:r"><p/></r></xsl:template>""")).TransformToDocument(source);
        Assert.Equal("application/xml", xml.ContentType);
        Assert.Equal("urn:r", xml.DocumentElement!.NamespaceUri);

        // A result that is not a well-formed document is wrapped, as in Firefox
        var wrapped = CreateProcessor(Stylesheet("""<xsl:template match="/"><a/><b/></xsl:template>""")).TransformToDocument(source);
        Assert.Equal("result", wrapped.DocumentElement!.LocalName);
        Assert.Equal(2u, wrapped.DocumentElement.ChildElementCount);

        var text = CreateProcessor(Stylesheet("""<xsl:output method="text"/><xsl:template match="/">a &lt; b</xsl:template>""")).TransformToDocument(source);
        Assert.Equal("a < b", text.QuerySelector("pre")!.TextContent);

        // A fragment of an XML document keeps the elements in no namespace
        var fragment = CreateProcessor(Stylesheet("""<xsl:template match="/"><p>a</p></xsl:template>""")).TransformToFragment(source, XmlDocumentParser.ParseDocument("<x/>"));
        Assert.Null(((Element)fragment.FirstChild!).NamespaceUri);
    }

    [Fact]
    public void Xslt_TemplateRules_Priorities()
    {
        const string Templates = """
            <xsl:template match="/"><xsl:apply-templates select="//b"/></xsl:template>
            <xsl:template match="*">*</xsl:template>
            <xsl:template match="b">b</xsl:template>
            <xsl:template match="a/b">a/b</xsl:template>
            <xsl:template match="b[@k]" priority="-1">low</xsl:template>
            """;
        Assert.Equal("a/bbb", TransformToText(Templates, "<root><a><b/></a><b/><b k='1'/></root>"));
    }

    [Fact]
    public void Xslt_ModesParametersAndBuiltInRules()
    {
        const string Templates = """
            <xsl:template match="/">
              <xsl:apply-templates/>
              <xsl:text>|</xsl:text>
              <xsl:apply-templates select="//b" mode="m"><xsl:with-param name="suffix" select="'!'"/></xsl:apply-templates>
            </xsl:template>
            <xsl:template match="b" mode="m"><xsl:param name="suffix"/><xsl:param name="default" select="'?'"/><xsl:value-of select="concat(., $suffix, $default)"/></xsl:template>
            <xsl:template match="c"/>
            """;
        Assert.Equal("xy|x!?y!?", TransformToText(Templates, "<root><a><b>x</b></a><b>y</b><c>skipped</c></root>"));
    }

    [Fact]
    public void Xslt_NamedTemplatesVariablesAndRecursion()
    {
        const string Templates = """
            <xsl:variable name="separator" select="','"/>
            <xsl:template match="/"><xsl:call-template name="count"><xsl:with-param name="n" select="3"/></xsl:call-template></xsl:template>
            <xsl:template name="count">
              <xsl:param name="n"/>
              <xsl:if test="$n &gt; 0">
                <xsl:variable name="next" select="$n - 1"/>
                <xsl:value-of select="$n"/>
                <xsl:if test="$next &gt; 0"><xsl:value-of select="$separator"/></xsl:if>
                <xsl:call-template name="count"><xsl:with-param name="n" select="$next"/></xsl:call-template>
              </xsl:if>
            </xsl:template>
            """;
        Assert.Equal("3,2,1", TransformToText(Templates, "<root/>"));
    }

    [Fact]
    public void Xslt_TemplateAndForEach_WithOnlyParametersOrSorts()
    {
        // A template whose children are all xsl:param elements, and a for-each whose children are all xsl:sort elements, have
        // an empty body
        const string Templates = """
            <xsl:template match="/">[<xsl:apply-templates select="root/item"/>][<xsl:for-each select="root/item"> <xsl:sort select="."/> </xsl:for-each>][<xsl:apply-templates select="root/item" mode="content"/>]</xsl:template>
            <xsl:template match="item"> <xsl:param name="p"/> <xsl:param name="q" select="1"/> </xsl:template>
            <xsl:template match="item" mode="content"><xsl:param name="p" select="'-'"/><xsl:for-each select="."><xsl:sort select="."/><xsl:value-of select="concat(., $p)"/></xsl:for-each></xsl:template>
            """;
        Assert.Equal("[][][b-a-]", TransformToText(Templates, "<root><item>b</item><item>a</item></root>"));
    }

    [Fact]
    public void Xslt_AttributeSets_UsedSetsAndCycles()
    {
        // The attributes of the used sets, in order, then the attributes of the set; a set may be used twice, but not by itself
        const string Sets = """
            <xsl:attribute-set name="x" use-attribute-sets="y z"><xsl:attribute name="v">x</xsl:attribute></xsl:attribute-set>
            <xsl:attribute-set name="y"><xsl:attribute name="v">y</xsl:attribute><xsl:attribute name="y">1</xsl:attribute></xsl:attribute-set>
            <xsl:attribute-set name="z" use-attribute-sets="y"><xsl:attribute name="z"><xsl:value-of select="count(/root/*)"/></xsl:attribute></xsl:attribute-set>
            """;
        Assert.Equal("""<r v="x" y="1" z="2" w="r"/>""", TransformToXml(Stylesheet(Sets + """<xsl:template match="/"><r xsl:use-attribute-sets="x" w="r"/></xsl:template>"""), "<root><a/><b/></root>"));

        foreach (var cycle in new[]
        {
            """<xsl:attribute-set name="a" use-attribute-sets="a"/>""",
            """<xsl:attribute-set name="a" use-attribute-sets="b"/><xsl:attribute-set name="b" use-attribute-sets="c"/><xsl:attribute-set name="c" use-attribute-sets="a"/>""",
            """<xsl:attribute-set name="a"><xsl:attribute name="v"><e xsl:use-attribute-sets="a"/></xsl:attribute></xsl:attribute-set>""",
            """<xsl:attribute-set name="a" use-attribute-sets="undeclared"/>""",
        })
        {
            var processor = CreateProcessor(Stylesheet(cycle + """<xsl:template match="/"><r xsl:use-attribute-sets="a"/></xsl:template>"""));
            Assert.Equal("OperationError", Assert.Throws<DomException>(() => processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);
        }
    }

    [Fact]
    public void Xslt_AttributeSets_LongChain_DoesNotOverflowTheStack()
    {
        // Each set uses the next one: the sets are walked without recursion
        const int Count = 100_000;
        var sets = new StringBuilder();
        for (var i = 0; i < Count; i++)
        {
            sets.Append(CultureInfo.InvariantCulture, $"""<xsl:attribute-set name="s{i}" use-attribute-sets="s{i + 1}"><xsl:attribute name="a">{i}</xsl:attribute></xsl:attribute-set>""");
        }

        sets.Append(CultureInfo.InvariantCulture, $"""<xsl:attribute-set name="s{Count}"><xsl:attribute name="a">last</xsl:attribute><xsl:attribute name="b">last</xsl:attribute></xsl:attribute-set>""");
        var template = """<xsl:template match="/"><r xsl:use-attribute-sets="s0"/></xsl:template>""";

        // (the default limits, without the timeout: the long chain takes seconds on a slow machine)
        var chainProcessor = new XsltProcessor { Limits = new XsltLimits { Timeout = null } };
        chainProcessor.ImportStylesheet(XmlDocumentParser.ParseDocument(Stylesheet(sets + template)));
        var result = chainProcessor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"));
        Assert.Equal("""<r a="0" b="last"/>""", new XmlSerializer().SerializeToString(result.DocumentElement!));

        // The same chain closed into a cycle is an error
        var cycle = sets.ToString().Replace($"""name="s{Count}">""", $"""name="s{Count}" use-attribute-sets="s0">""", StringComparison.Ordinal);
        var cycleProcessor = new XsltProcessor { Limits = new XsltLimits { Timeout = null } };
        cycleProcessor.ImportStylesheet(XmlDocumentParser.ParseDocument(Stylesheet(cycle + template)));
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => cycleProcessor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);

        // Each use of a set is a step of the transformation: the sets used an exponential number of times stop at the limit
        var exponential = new StringBuilder();
        for (var i = 0; i < 64; i++)
        {
            exponential.Append(CultureInfo.InvariantCulture, $"""<xsl:attribute-set name="s{i}" use-attribute-sets="s{i + 1} s{i + 1}"/>""");
        }

        exponential.Append("""<xsl:attribute-set name="s64"><xsl:attribute name="a">1</xsl:attribute></xsl:attribute-set>""");
        var processor = new XsltProcessor { Limits = new XsltLimits { MaxSteps = 100_000 } };
        processor.ImportStylesheet(XmlDocumentParser.ParseDocument(Stylesheet(exponential + template)));
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);
    }

    // Two recursive calls with a counter of 40: about 10^12 calls
    private const string ExponentialTemplates = """
        <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="n" select="40"/></xsl:call-template></xsl:template>
        <xsl:template name="t">
          <xsl:param name="n"/>
          <xsl:if test="$n &gt; 0">
            <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
            <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
          </xsl:if>
        </xsl:template>
        """;

    [Fact]
    public void Xslt_Limits_StopTheTransformations()
    {
        static void AssertOperationError(string stylesheet, XsltLimits limits)
        {
            var processor = new XsltProcessor { Limits = limits };
            processor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
            var source = XmlDocumentParser.ParseDocument("<root><a/><b/></root>");
            Assert.Equal("OperationError", Assert.Throws<DomException>(() => processor.TransformToDocument(source)).Name);
            Assert.Equal("OperationError", Assert.Throws<DomException>(() => processor.TransformToFragment(source, HtmlDocumentParser.ParseDocument("<!DOCTYPE html>"))).Name);
        }

        // The number of steps, and the duration
        AssertOperationError(Stylesheet(ExponentialTemplates), new XsltLimits { MaxSteps = 100_000, Timeout = null });
        AssertOperationError(Stylesheet(ExponentialTemplates), new XsltLimits { MaxSteps = long.MaxValue, Timeout = TimeSpan.Zero });

        // The number of nodes: a fragment copied over and over
        const string Copies = """
            <xsl:variable name="f"><e><xsl:copy-of select="/root/*"/></e></xsl:variable>
            <xsl:template match="/"><r><xsl:call-template name="t"><xsl:with-param name="n" select="40"/></xsl:call-template></r></xsl:template>
            <xsl:template name="t">
              <xsl:param name="n"/>
              <xsl:if test="$n &gt; 0"><xsl:copy-of select="$f"/><xsl:copy-of select="$f"/><xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template><xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template></xsl:if>
            </xsl:template>
            """;
        AssertOperationError(Stylesheet(Copies), new XsltLimits { MaxSteps = long.MaxValue, MaxOutputNodes = 10_000, Timeout = null });

        // The defaults are finite, and the options are validated
        Assert.True(XsltOptions.Default.MaxSteps < long.MaxValue);
        Assert.True(XsltOptions.Default.MaxOutputNodes < long.MaxValue);
        Assert.NotNull(XsltOptions.Default.Timeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => new XsltOptions { MaxSteps = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XsltOptions { Timeout = TimeSpan.FromSeconds(-1) });
    }

    [Fact]
    public void Xslt_Limits_StopTheStringsAndTheTextThatGrow()
    {
        static string Transform(string content, int n, long maxCharacters)
        {
            var processor = new XsltProcessor { Limits = new XsltLimits { MaxCharacters = maxCharacters, Timeout = null } };
            processor.ImportStylesheet(XmlDocumentParser.ParseDocument(Stylesheet("""<xsl:output method="text"/>""" + content, """ xmlns:exsl="http://exslt.org/common" """)));
            processor.SetParameter("", "n", n);
            var source = XmlDocumentParser.ParseDocument("<root>" + new string('a', 1000) + "</root>");
            return processor.TransformToFragment(source, HtmlDocumentParser.ParseDocument("<!DOCTYPE html>")).TextContent ?? "";
        }

        static void AssertOperationError(string content, int n)
        {
            Assert.Equal("OperationError", Assert.Throws<DomException>(() => Transform(content, n, maxCharacters: 1_000_000)).Name);
        }

        // A parameter that doubles a string at each call: 2^n characters
        const string Doubling = """
            <xsl:param name="n"/>
            <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="s" select="'a'"/><xsl:with-param name="n" select="$n"/></xsl:call-template></xsl:template>
            <xsl:template name="t">
              <xsl:param name="s"/>
              <xsl:param name="n"/>
              <xsl:choose>
                <xsl:when test="$n &gt; 0"><xsl:call-template name="t"><xsl:with-param name="s" select="concat($s, $s)"/><xsl:with-param name="n" select="$n - 1"/></xsl:call-template></xsl:when>
                <xsl:otherwise><xsl:value-of select="string-length($s)"/></xsl:otherwise>
              </xsl:choose>
            </xsl:template>
            """;
        Assert.Equal("1024", Transform(Doubling, 10, maxCharacters: 1_000_000));
        AssertOperationError(Doubling, 24);

        // The same with the text nodes of exsl:node-set()
        const string NodeSetDoubling = """
            <xsl:param name="n"/>
            <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="s" select="exsl:node-set('a')"/><xsl:with-param name="n" select="$n"/></xsl:call-template></xsl:template>
            <xsl:template name="t">
              <xsl:param name="s"/>
              <xsl:param name="n"/>
              <xsl:choose>
                <xsl:when test="$n &gt; 0"><xsl:call-template name="t"><xsl:with-param name="s" select="exsl:node-set(concat($s, $s))"/><xsl:with-param name="n" select="$n - 1"/></xsl:call-template></xsl:when>
                <xsl:otherwise><xsl:value-of select="string-length($s)"/></xsl:otherwise>
              </xsl:choose>
            </xsl:template>
            """;
        Assert.Equal("1024", Transform(NodeSetDoubling, 10, maxCharacters: 1_000_000));
        AssertOperationError(NodeSetDoubling, 24);

        // The text of the result: a text of the source copied 2^n times, in a text node, an attribute or a comment
        foreach (var copy in new[] { """<xsl:value-of select="/root"/>""", """<e a="{/root}"/>""", """<xsl:comment><xsl:value-of select="/root"/></xsl:comment>""" })
        {
            var copies = $"""
                <xsl:param name="n"/>
                <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="n" select="$n"/></xsl:call-template></xsl:template>
                <xsl:template name="t">
                  <xsl:param name="n"/>
                  <xsl:choose>
                    <xsl:when test="$n &gt; 0"><xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template><xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template></xsl:when>
                    <xsl:otherwise>{copy}</xsl:otherwise>
                  </xsl:choose>
                </xsl:template>
                """;
            Transform(copies, 4, maxCharacters: 1_000_000);
            AssertOperationError(copies, 12);
        }

        // A single attribute value template whose parts are node-sets: each part is counted before it is appended
        var manyParts = $"""<xsl:template match="/"><e a="{string.Concat(Enumerable.Repeat("{/root}", 2_000))}"/></xsl:template>""";
        Transform(manyParts, 0, maxCharacters: 20_000_000);
        AssertOperationError(manyParts, 0);

        Assert.True(XsltOptions.Default.MaxCharacters < long.MaxValue);
        Assert.Throws<ArgumentOutOfRangeException>(() => new XsltOptions { MaxCharacters = -1 });
    }

    [Fact]
    public void Xslt_Limits_StopTheEvaluationOfAnExpression()
    {
        // A single expression with nested predicates visits the nodes a cubic number of times: the duration is checked
        // while the expression navigates the trees (the source tree and the trees of the parameters)
        const string Nested = "count(//*[count(//*[count(//*) &gt; 0]) &gt; 0])";
        var stylesheet = Stylesheet($"""
            <xsl:output method="text"/>
            <xsl:param name="p" select="/.."/>
            <xsl:template match="/"><xsl:value-of select="{Nested}"/>|<xsl:value-of select="count($p/descendant-or-self::*[count($p//*[count($p//*) &gt; 0]) &gt; 0])"/></xsl:template>
            """);
        var content = "<root>" + string.Concat(Enumerable.Repeat("<a/>", 50)) + "</root>";
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");

        var processor = CreateProcessor(stylesheet);
        processor.SetParameter("", "p", XmlDocumentParser.ParseDocument(content).DocumentElement);
        Assert.Equal("51|51", processor.TransformToFragment(XmlDocumentParser.ParseDocument(content), page).TextContent);

        var timeout = new XsltLimits { MaxSteps = long.MaxValue, Timeout = TimeSpan.Zero };
        var sourceProcessor = new XsltProcessor { Limits = timeout };
        sourceProcessor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => sourceProcessor.TransformToFragment(XmlDocumentParser.ParseDocument(content), page)).Name);

        var parameterProcessor = new XsltProcessor { Limits = timeout };
        parameterProcessor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
        parameterProcessor.SetParameter("", "p", XmlDocumentParser.ParseDocument(content).DocumentElement);
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => parameterProcessor.TransformToFragment(XmlDocumentParser.ParseDocument("<root/>"), page)).Name);
    }

    // The strings built inside an expression are not values of the transformation, but their length is limited too
    [Theory]
    [InlineData(500, 100_000_000, "")]
    [InlineData(1500, 100_000_000, "")]
    [InlineData(1500, long.MaxValue, "")]
    [InlineData(1500, 100_000_000, "_html-xpath-fn")]
    [InlineData(1500, 100_000_000, "_html-xpath-fn-1 _html-xpath-fn")]
    public void Xslt_Limits_StopTheStringsBuiltInsideAnExpression(int count, long maxCharacters, string literal)
    {
        var stylesheet = Stylesheet($"""
            <xsl:param name="a"/>
            <xsl:template match="/"><xsl:value-of select="string-length(concat({string.Join(", ", Enumerable.Repeat("$a", count))}, '{literal}'))"/></xsl:template>
            """);
        var processor = new XsltProcessor { Limits = new XsltLimits { MaxCharacters = maxCharacters } };
        processor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
        var source = XmlDocumentParser.ParseDocument("<root/>");
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        processor.SetParameter("", "a", "ab");
        Assert.Equal((2 * count + literal.Length).ToString(CultureInfo.InvariantCulture), processor.TransformToFragment(source, page).TextContent);

        processor.SetParameter("", "a", new string('a', 1_000_000));
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => processor.TransformToFragment(source, page)).Name);
    }

    // The prefix of the functions that replace the ones of an expression is not reserved: a stylesheet can use it
    [Fact]
    public void Xslt_PrefixOfTheRewrittenFunctions()
    {
        const string Templates = """
            <xsl:output method="xml"/>
            <xsl:template match="/"><r a="{concat('_html-xpath-fn', 'a')}{concat('b', 'c')}{contains('_html-xpath-fn-1 _html-xpath-fn', 'fn-1')}"><xsl:apply-templates select="//i"/></r></xsl:template>
            <xsl:template match="i[contains(@c, '_html-xpath-fn')]|i[contains(@c, 'x')]|_html-xpath-fn:contains">!</xsl:template>
            """;
        var processor = CreateProcessor(Stylesheet(Templates, " xmlns:_html-xpath-fn='urn:a' exclude-result-prefixes='_html-xpath-fn'"));
        var result = processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root><i c='_html-xpath-fn'/><i c='x'/><i c='y'>?</i></root>")).DocumentElement!;
        Assert.Equal("_html-xpath-fnabctrue", result.GetAttribute("a"));
        Assert.Equal("!!?", result.TextContent);

        // A function that the stylesheet calls with this prefix is unknown
        foreach (var attributes in new[] { "", " xmlns:_html-xpath-fn='urn:a'" })
        {
            var unknown = CreateProcessor(Stylesheet("""<xsl:template match="/"><xsl:value-of select="_html-xpath-fn:contains('a', 'a')"/></xsl:template>""", attributes));
            Assert.Equal("OperationError", Assert.Throws<DomException>(() => unknown.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);
        }
    }

    // The exception that interrupts the script is not an error of the pattern, which the script could catch
    [Fact]
    public void Xslt_Interruption_InAFunctionOfAPattern()
    {
        var stylesheet = XsltCompiler.Compile(XmlDocumentParser.ParseDocument(Stylesheet("<xsl:template match=\"root[contains(., '" + new string('a', 1000) + "b')]\"/>")), loader: null);
        var source = XmlDocumentParser.ParseDocument("<root>" + new string('a', 1_000_000) + "</root>");
        Assert.Throws<OperationCanceledException>(() => XsltExecution.Transform(stylesheet, source, new Dictionary<XsltQName, object>(), loader: null, documentFunctionEnabled: false, interrupt: static () => throw new OperationCanceledException()));
    }

    // Each element that adds a declaration or an exclusion copies the ones in scope
    [Theory]
    [InlineData("<a xmlns:z='urn:z'/>", "")]
    [InlineData("<xsl:text xmlns:z='urn:z'/>", "")]
    [InlineData("<a xsl:exclude-result-prefixes='p0'/>", "")]
    [InlineData("<xsl:text/><a xsl:extension-element-prefixes='p0'/>", "all")]
    public void Xslt_Limits_StopTheCopiesOfTheNamespaceDeclarations(string element, string excluded)
    {
        var result = Transform(namespaceCount: 100, elementCount: 1_000);
        Assert.Equal(element.Contains("<a", StringComparison.Ordinal) ? 1_000u : 0u, result.DocumentElement!.ChildElementCount);
        Assert.Equal("OperationError", Assert.Throws<DomException>(() => Transform(namespaceCount: 2_000, elementCount: 3_000)).Name);

        Document Transform(int namespaceCount, int elementCount)
        {
            var prefixes = Enumerable.Range(0, namespaceCount).Select(static i => "p" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
            var attributes = string.Concat(prefixes.Select(static prefix => " xmlns:" + prefix + "='urn:" + prefix + "'")) + (excluded == "all" ? " exclude-result-prefixes='" + string.Join(' ', prefixes) + "'" : "");
            var processor = new XsltProcessor { Limits = new XsltLimits { Timeout = null } };
            processor.ImportStylesheet(XmlDocumentParser.ParseDocument(Stylesheet("<xsl:output method='xml'/><xsl:template match='/'><r>" + string.Concat(Enumerable.Repeat(element, elementCount)) + "</r></xsl:template>", attributes)));
            return processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"));
        }
    }

    // The nodes of a key are added once, not once per node of the second argument that has its value
    [Fact]
    public void Xslt_Key_ManyNodesWithTheSameValue()
    {
        const int Count = 3_000;
        var processor = CreateProcessor(Stylesheet("""
            <xsl:output method="text"/>
            <xsl:key name="k" match="i" use="@c"/>
            <xsl:template match="/"><xsl:value-of select="count(key('k', //i/@c))"/></xsl:template>
            """));
        var source = XmlDocumentParser.ParseDocument("<root>" + string.Concat(Enumerable.Repeat("<i c='a'/><i c='b'/>", Count)) + "</root>");
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal((2 * Count).ToString(CultureInfo.InvariantCulture), processor.TransformToFragment(source, page).TextContent);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 50_000_000);
    }

    // The name of the function that replaces the last step is not in the stylesheet
    [Fact]
    public void Xslt_ErrorOfARewrittenFunction()
    {
        var processor = CreateProcessor(Stylesheet("""<xsl:template match="/"><xsl:value-of select="//p[z > translate('a', 'b', 'c')//b]/following-sibling::p[1]"/></xsl:template>"""));
        var exception = Assert.Throws<DomException>(() => processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root><p><z/></p><p/></root>")));
        Assert.EndsWith(": Expression must evaluate to a node-set.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Xslt_SiblingPositionsAndStringFunctions()
    {
        var processor = CreateProcessor(Stylesheet("""
            <xsl:output method="text"/>
            <xsl:strip-space elements="*"/>
            <xsl:key name="k" match="i[contains(@c, 'x')]" use="substring-before(@c, '-')"/>
            <xsl:template match="/">
              <xsl:for-each select="//i"><xsl:value-of select="concat(@c, ':', preceding-sibling::*[1]/@c, ':', following-sibling::node()[1]/@c, ';')"/></xsl:for-each>
              <xsl:value-of select="count(key('k', 'b'))"/>
              <xsl:apply-templates select="//i"/>
            </xsl:template>
            <xsl:template match="i[contains(@c, 'x')][preceding-sibling::i[1]/@c = 'a']">!<xsl:value-of select="translate(@c, 'b-', 'B')"/></xsl:template>
            """));
        var source = XmlDocumentParser.ParseDocument("<root> <i c='a'/> <i c='b-x'/> <i c='c-x'/> </root>");
        Assert.Equal("a::b-x;b-x:a:c-x;c-x:b-x:;1!Bx", processor.TransformToFragment(source, HtmlDocumentParser.ParseDocument("<!DOCTYPE html>")).TextContent);
    }

    [Fact]
    public void Xslt_InfiniteRecursion_IsAnError()
    {
        var processor = CreateProcessor(Stylesheet("""<xsl:template match="/"><xsl:apply-templates select="."/></xsl:template>"""));
        var exception = Assert.Throws<DomException>(() => processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>")));
        Assert.Equal("OperationError", exception.Name);
    }

    [Fact]
    public void Xslt_Errors()
    {
        var processor = new XsltProcessor();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => processor.TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => processor.ImportStylesheet(XmlDocumentParser.ParseDocument("<root/>").CreateComment("c"))).Name);

        // A static error, an undeclared variable, an unknown function and xsl:message terminate="yes"
        foreach (var content in new[]
        {
            """<xsl:template match="/"><xsl:template match="x"/></xsl:template>""",
            """<xsl:template match="/"><xsl:value-of select="$undeclared"/></xsl:template>""",
            """<xsl:template match="/"><xsl:value-of select="unknown()"/></xsl:template>""",
            """<xsl:template match="/"><xsl:message terminate="yes">stop</xsl:message></xsl:template>""",
            """<xsl:template match="child::*/parent::*"/>""",
            """<xsl:import/>""",
        })
        {
            var exception = Assert.Throws<DomException>(() => CreateProcessor(Stylesheet(content)).TransformToDocument(XmlDocumentParser.ParseDocument("<root/>")));
            Assert.Equal("OperationError", exception.Name);
        }

        Assert.Equal("OperationError", Assert.Throws<DomException>(() => CreateProcessor("<root/>").TransformToDocument(XmlDocumentParser.ParseDocument("<root/>"))).Name);
    }

    [Fact]
    public void Xslt_CreatingNodes()
    {
        const string Stylesheet1 = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:p="urn:p" exclude-result-prefixes="p">
              <xsl:attribute-set name="base"><xsl:attribute name="class">c</xsl:attribute></xsl:attribute-set>
              <xsl:template match="/">
                <r xsl:use-attribute-sets="base" id="{root/@id}-{{x}}">
                  <xsl:element name="p:e" namespace="urn:e"><xsl:attribute name="a">1</xsl:attribute></xsl:element>
                  <xsl:copy-of select="root/item"/>
                  <xsl:for-each select="root/item"><xsl:copy><xsl:value-of select="@n"/></xsl:copy></xsl:for-each>
                  <xsl:comment>c</xsl:comment>
                  <xsl:processing-instruction name="pi">d</xsl:processing-instruction>
                </r>
              </xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Equal("""<r class="c" id="a-{x}"><p:e xmlns:p="urn:e" a="1"/><item n="1">x</item><item>1</item><!--c--><?pi d?></r>""", TransformToXml(Stylesheet1, "<root id='a'><item n='1'>x</item></root>"));
    }

    [Fact]
    public void Xslt_LiteralResultElements_NamespaceNodesOfEachScope()
    {
        const string Stylesheet = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:a="urn:a" xmlns:b="urn:b" xmlns:c="urn:c" xmlns:out="urn:out" exclude-result-prefixes="a">
              <xsl:namespace-alias stylesheet-prefix="out" result-prefix="b"/>
              <xsl:template match="/">
                <r><x/><y xmlns:d="urn:d"><z/><x xsl:exclude-result-prefixes="d"/></y><xsl:call-template name="t"/><out:w/></r>
              </xsl:template>
              <xsl:template name="t"><t xsl:exclude-result-prefixes="b" xmlns:e="urn:e"><u/></t></xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Equal("""<r xmlns:b="urn:b" xmlns:c="urn:c"><x/><y xmlns:d="urn:d"><z/><x/></y><t xmlns:e="urn:e"><u/></t><b:w/></r>""", TransformToXml(Stylesheet, "<a/>"));
    }

    // The literal result elements that declare no namespace share the namespace nodes of their parent
    [Theory]
    [InlineData("<b/>")]
    [InlineData("<b>\n</b>")]
    public void Xslt_LiteralResultElements_UnderManyNamespaceDeclarations_ShareTheNamespaceNodes(string element)
    {
        const int Count = 5_000;
        var stylesheet = new StringBuilder("""<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" """);
        for (var i = 0; i < Count; i++)
        {
            stylesheet.Append(CultureInfo.InvariantCulture, $" xmlns:p{i}='urn:{i}'");
        }

        stylesheet.Append("""><xsl:template match="/"><r>""").Insert(stylesheet.Length, element, Count).Append("</r></xsl:template></xsl:stylesheet>");
        var document = XmlDocumentParser.ParseDocument(stylesheet.ToString());
        var processor = new XsltProcessor { Limits = new XsltLimits { Timeout = null } };
        processor.ImportStylesheet(document);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var result = processor.TransformToDocument(XmlDocumentParser.ParseDocument("<a/>"));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 100_000_000);
        Assert.Equal((uint)Count, result.DocumentElement!.ChildElementCount);
        Assert.Equal((uint)Count, result.DocumentElement.Attributes.Length);
        Assert.Equal(0u, result.DocumentElement.LastElementChild!.Attributes.Length);
    }

    [Fact]
    public void Xslt_CopyingElements_UnderManyNamespaceDeclarations()
    {
        const string CopyOf = """<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:template match="/"><xsl:copy-of select="/"/></xsl:template></xsl:stylesheet>""";
        const string Copy = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="@*|node()"><xsl:copy><xsl:apply-templates select="@*|node()"/></xsl:copy></xsl:template>
            </xsl:stylesheet>
            """;

        // The declarations that are already in scope in the result are not repeated, and the ones that change are
        const string Source = """<a xmlns="urn:d" xmlns:p="urn:p"><b xmlns:p="urn:q" p:x="1"><p:c xmlns=""><d/></p:c></b><p:c/><e xmlns:p="urn:p"/></a>""";
        const string Expected = """<a xmlns="urn:d" xmlns:p="urn:p"><b xmlns:p="urn:q" p:x="1"><p:c><d xmlns=""/></p:c></b><p:c/><e/></a>""";
        Assert.Equal(Expected, TransformToXml(CopyOf, Source));
        Assert.Equal(Expected, TransformToXml(Copy, Source));

        // A namespace node with a prefix that the element already declares replaces the declaration
        const string NamespaceNodes = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><r><xsl:copy-of select="a/namespace::p"/><xsl:copy-of select="a/b/namespace::p"/><c/></r></xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Equal("""<r xmlns:p="urn:q"><c/></r>""", TransformToXml(NamespaceNodes, """<a xmlns:p="urn:p"><b xmlns:p="urn:q"/></a>"""));

        // The copied element has all the namespaces in scope of the source, and its descendants inherit them
        const string CopyOfElement = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><r xmlns:p="urn:other"><xsl:copy-of select="a/b"/></r></xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Equal("""<r xmlns:p="urn:other"><b xmlns:p="urn:p" xmlns:q="urn:q"><p:c q:x="1"><p:d/></p:c></b></r>""", TransformToXml(CopyOfElement, """<a xmlns:p="urn:p" xmlns:q="urn:q"><b><p:c q:x="1"><p:d/></p:c></b></a>"""));

        // The namespaces in scope of a copied element are looked up in a constant time: the copy of 200 children of an element
        // with 10,000 namespace declarations takes a linear time for each child, not a quadratic one (the quadratic version took
        // 24 to 29 s of CPU time for each stylesheet in Release, the linear one 0.1 to 0.9 s in Release and Debug). The time
        // limit of the transformation is disabled: it is wall-clock time, which a loaded CI runner exceeds
        const int NamespaceCount = 10_000;
        const int ChildCount = 200;
        var source = new StringBuilder("<root");
        for (var i = 0; i < NamespaceCount; i++)
        {
            source.Append(CultureInfo.InvariantCulture, $" xmlns:p{i}='urn:{i}'");
        }

        source.Append('>').Insert(source.Length, "<c/>", ChildCount).Append("</root>");
        var document = XmlDocumentParser.ParseDocument(source.ToString());
        foreach (var stylesheet in new[] { CopyOf, Copy })
        {
            var processor = new XsltProcessor { Limits = new XsltLimits { Timeout = null } };
            processor.ImportStylesheet(XmlDocumentParser.ParseDocument(stylesheet));
            var result = CpuTimeBudget.Run("Copying elements under many namespace declarations", TimeSpan.FromSeconds(5), () => processor.TransformToDocument(document));
            var root = result.DocumentElement!;
            Assert.Equal((uint)NamespaceCount, root.Attributes.Length);
            Assert.Equal("urn:4999", root.LookupNamespaceUri("p4999"));
            Assert.Equal((uint)ChildCount, root.ChildElementCount);
            for (var child = root.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                Assert.Equal(0u, child.Attributes.Length);
            }
        }
    }

    [Fact]
    public void Xslt_FunctionsAndNumbering()
    {
        const string Templates = """
            <xsl:key name="k" match="item" use="@type"/>
            <xsl:decimal-format name="fr" decimal-separator="," grouping-separator=" "/>
            <xsl:template match="/">
              <xsl:value-of select="count(key('k', 'a'))"/>|<xsl:value-of select="key('k', 'b')"/>|<xsl:value-of select="format-number(1234.5, '#,##0.00')"/>|<xsl:value-of select="format-number(1234.5, '# ##0,0', 'fr')"/>|<xsl:value-of select="format-number(0.25, '0%')"/>|<xsl:value-of select="generate-id(root) = generate-id(root)"/>|<xsl:value-of select="system-property('xsl:version')"/>|<xsl:value-of select="function-available('document')"/><xsl:value-of select="function-available('abs')"/>|<xsl:value-of select="count(document('other.xml'))"/>|<xsl:for-each select="root/item"><xsl:number format="i. "/></xsl:for-each>|<xsl:number value="28" format="A"/>|<xsl:number value="1234567" grouping-separator="," grouping-size="3"/>
            </xsl:template>
            """;
        Assert.Equal("2|y|1,234.50|1 234,5|25%|true|1|truefalse|0|i. ii. iii. |AB|1,234,567", TransformToText(Templates, "<root><item type='a'>x</item><item type='b'>y</item><item type='a'>z</item></root>"));
    }

    [Fact]
    public void Xslt_SortAndNodeSetExtension()
    {
        const string Templates = """
            <xsl:template match="/">
              <xsl:for-each select="root/i"><xsl:sort select="." order="descending"/><xsl:value-of select="."/></xsl:for-each>|<xsl:for-each select="root/i"><xsl:sort select="." data-type="number"/><xsl:value-of select="."/></xsl:for-each>
              <xsl:variable name="fragment"><a>1</a><a>2</a></xsl:variable>|<xsl:value-of select="count(exsl:node-set($fragment)/a)"/>|<xsl:value-of select="exsl:object-type($fragment)"/>
            </xsl:template>
            """;
        var processor = CreateProcessor(Stylesheet("""<xsl:output method="text"/>""" + Templates, """ xmlns:exsl="http://exslt.org/common" """));
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Equal("93101|13910|2|RTF", processor.TransformToFragment(XmlDocumentParser.ParseDocument("<root><i>10</i><i>9</i><i>3</i><i>1</i></root>"), page).TextContent);
    }

    [Fact]
    public void Xslt_StripSpace()
    {
        const string Templates = """
            <xsl:strip-space elements="*"/>
            <xsl:preserve-space elements="keep"/>
            <xsl:template match="/"><xsl:value-of select="count(//text())"/></xsl:template>
            """;
        Assert.Equal("2", TransformToText(Templates, "<root> <a> </a> <keep> </keep> <b>x</b></root>"));
    }

    [Fact]
    public void Xslt_Parameters()
    {
        var processor = CreateProcessor(Stylesheet("""
            <xsl:output method="text"/>
            <xsl:param name="text"/><xsl:param name="number"/><xsl:param name="boolean"/><xsl:param name="nodes" select="/.."/><xsl:param name="p:n" xmlns:p="urn:p"/>
            <xsl:template match="/"><xsl:value-of select="concat($text, '|', $number + 1, '|', $boolean, '|', count($nodes), '|', $p:n)" xmlns:p="urn:p"/></xsl:template>
            """));
        var source = XmlDocumentParser.ParseDocument("<root><a/><b/></root>");
        processor.SetParameter("", "text", "t");
        processor.SetParameter("", "number", 41d);
        processor.SetParameter("", "boolean", true);
        processor.SetParameter("", "nodes", source.DocumentElement!.ChildNodes.ToList());
        processor.SetParameter("urn:p", "n", "ns");
        Assert.Equal("t", processor.GetParameter("", "text"));
        var page = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        Assert.Equal("t|42|true|2|ns", processor.TransformToFragment(source, page).TextContent);

        processor.RemoveParameter("", "text");
        Assert.Null(processor.GetParameter("", "text"));
        processor.ClearParameters();
        Assert.Equal("|NaN||0|", processor.TransformToFragment(source, page).TextContent);

        processor.Reset();
        Assert.Throws<DomException>(() => processor.TransformToFragment(source, page));
    }

    [Fact]
    public void Xslt_TransformToDocument_ScriptsAreAlreadyStarted()
    {
        var processor = CreateProcessor(Stylesheet("""<xsl:template match="/"><xsl:copy-of select="*"/></xsl:template>"""));
        var result = processor.TransformToDocument(XmlDocumentParser.ParseDocument("<html xmlns='http://www.w3.org/1999/xhtml'><script>run()</script></html>"));
        var script = Assert.IsType<HtmlScriptElement>(result.QuerySelector("script"));
        Assert.True(script.AlreadyStarted);
        Assert.True(((HtmlScriptElement)script.CloneNode()).AlreadyStarted);
    }
}
