using System.Xml.Linq;
using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadable.Tests;

public sealed class HttpXmlSerializerTests : SerializerTestsBase
{
    private static readonly HumanReadableSerializerOptions IndentedAndOrderedOptions = new HumanReadableSerializerOptions()
        .AddXmlFormatter(new XmlFormatterOptions
        {
            WriteIndented = true,
            OrderAttributes = true,
        });

    private static readonly HumanReadableSerializerOptions IndentedAndNonOrderedOptions = new HumanReadableSerializerOptions()
        .AddXmlFormatter(new XmlFormatterOptions
        {
            WriteIndented = true,
            OrderAttributes = false,
        });

    private static readonly HumanReadableSerializerOptions NonIndentedAndOrderedOptions = new HumanReadableSerializerOptions()
        .AddXmlFormatter(new XmlFormatterOptions
        {
            WriteIndented = false,
            OrderAttributes = true,
        });

    [Fact]
    public void Indented_Ordered_FormatXml_InvalidXml()
    {
        using var httpContent = new StringContent("""dummy""", encoding: null, "application/xml");

        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/xml; charset=utf-8
            Value: dummy
            """);
    }

    [Fact]
    public void Indented_Ordered_FormatXml()
    {
        using var httpContent = new StringContent("""<root value="42" foo="bar"><subitem>Sample</subitem></root>""", encoding: null, "application/xml");

        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/xml; charset=utf-8
            Value:
              <root foo="bar" value="42">
                <subitem>Sample</subitem>
              </root>
            """);
    }

    [Fact]
    public void NonIndented_Ordered_FormatXml()
    {
        using var httpContent = new StringContent("""<root value="42" foo="bar"><subitem>Sample</subitem></root>""", encoding: null, "application/xml");

        AssertSerialization(httpContent, NonIndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/xml; charset=utf-8
            Value: <root foo="bar" value="42"><subitem>Sample</subitem></root>
            """);
    }

    [Fact]
    public void Indented_NonOrdered_FormatXml()
    {
        using var httpContent = new StringContent("""<root value="42" foo="bar"><subitem>Sample</subitem></root>""", encoding: null, "application/xml");

        AssertSerialization(httpContent, IndentedAndNonOrderedOptions, """
            Headers:
              Content-Type: application/xml; charset=utf-8
            Value:
              <root value="42" foo="bar">
                <subitem>Sample</subitem>
              </root>
            """);
    }

    private static string FormatXml(string value, HumanReadableSerializerOptions options)
    {
        using var httpContent = new StringContent(value, encoding: null, "application/xml");
        httpContent.Headers.Clear();
        httpContent.Headers.TryAddWithoutValidation("Content-Type", "application/xml");

        const string Prefix = "Headers:\n  Content-Type: application/xml\nValue:";
        var text = HumanReadableSerializer.Serialize(httpContent, options);
        Assert.StartsWith(Prefix, text);
        return text[Prefix.Length..].Replace("\n  ", "\n", StringComparison.Ordinal).TrimStart(' ', '\n');
    }

    [Theory]
    [InlineData("<a> </a>", "<a> </a>")]
    [InlineData("<a></a>", "<a></a>")]
    [InlineData("<a/>", "<a />")]
    [InlineData("<p>Hello <b>a</b> <i>b</i></p>", "<p>Hello <b>a</b> <i>b</i></p>")]
    [InlineData("<p>Hello <b>a</b><i>b</i></p>", "<p>Hello <b>a</b><i>b</i></p>")]
    [InlineData("<p><b>a</b>Hello</p>", "<p><b>a</b>Hello</p>")]
    [InlineData("<p><b>a</b> Hello</p>", "<p><b>a</b> Hello</p>")]
    [InlineData("<p>a<b> <i/> </b></p>", "<p>a<b> <i /> </b></p>")]
    [InlineData("<p>a<b><i/></b></p>", "<p>a<b><i /></b></p>")]
    [InlineData("<a> <![CDATA[ ]]> </a>", "<a> <![CDATA[ ]]> </a>")]
    [InlineData("<a><b/><![CDATA[ ]]></a>", "<a><b /><![CDATA[ ]]></a>")]
    [InlineData("<a><!--c--></a>", "<a><!--c--></a>")]
    [InlineData("<a> <!--c--></a>", "<a> <!--c--></a>")]
    [InlineData("<a><b/>\u00A0<b/></a>", "<a><b />\u00A0<b /></a>")]
    [InlineData("<a xml:space='preserve'> <b/> </a>", "<a xml:space=\"preserve\"> <b /> </a>")]
    [InlineData("<a xml:space=' preserve '> <b/> </a>", "<a xml:space=\"preserve\"> <b /> </a>")]
    [InlineData("<a xml:space='preserve'><b/></a>", "<a xml:space=\"preserve\"><b /></a>")]
    [InlineData("<a xml:space='preserve'> <b xml:space='default'> <c/> </b></a>", "<a xml:space=\"preserve\"> <b xml:space=\"default\"><c /></b></a>")]
    [InlineData("<a b='1&#10;2&#9;3'>4&#13;5</a>", "<a b=\"1&#xA;2&#x9;3\">4&#xD;5</a>")]
    public void Indented_KeepsSignificantWhitespace(string value, string expected)
    {
        Assert.Equal(expected, FormatXml(value, IndentedAndNonOrderedOptions));
        Assert.Equal(expected, FormatXml(expected, IndentedAndNonOrderedOptions));
    }

    [Theory]
    [InlineData("<a><b><c>1</c><c/></b><!--d--></a>")]
    [InlineData("<a>\n    <b>\n        <c>1</c>\n        <c/>\n    </b>\n    <!--d-->\n</a>")]
    [InlineData("\n<a> <b><c>1</c>\t<c/> </b><!--d--></a>\n")]
    public void Indented_IgnoresIndentation(string value)
    {
        Assert.Equal("""
            <a>
            <b>
            <c>1</c>
            <c />
            </b>
            <!--d-->
            </a>
            """, string.Join('\n', FormatXml(value, IndentedAndNonOrderedOptions).Split('\n').Select(line => line.Trim())), ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void XElement_KeepsSignificantWhitespace()
    {
        var a = XElement.Parse("<p><b>a</b> <i>b</i> c</p>", LoadOptions.PreserveWhitespace);
        var b = XElement.Parse("<p><b>a</b><i>b</i> c</p>", LoadOptions.PreserveWhitespace);
        AssertSerialization(a, IndentedAndNonOrderedOptions, "<p><b>a</b> <i>b</i> c</p>");
        AssertSerialization(b, IndentedAndNonOrderedOptions, "<p><b>a</b><i>b</i> c</p>");
        AssertSerialization(new XDocument(new XElement("a", new XElement("b"))), IndentedAndNonOrderedOptions, "<a>\n  <b />\n</a>");

        // Without a formatter, the value is written by XNode.ToString()
        AssertSerialization(new XElement("a", new XElement("b")), "<a>\n  <b />\n</a>");
        AssertSerialization(new XElement("a", new XElement("b")), NonIndentedAndOrderedOptions, "<a><b /></a>");
    }

    [Fact]
    public void XNode_KeepsIndentationWhenTheFormatterDoesNotIndent()
    {
        var options = new HumanReadableSerializerOptions();
        options.AddFormatter(ValueFormatter.XmlMediaTypeName, new UpperCaseFormatter());
        AssertSerialization(new XElement("a", new XElement("b", "c")), options, "<A>\n  <B>C</B>\n</A>");

        // XML documents without a root element cannot be parsed
        AssertSerialization(new XDocument(new XComment("a"), new XComment("b")), IndentedAndNonOrderedOptions, "<!--a-->\n<!--b-->");
        AssertSerialization(new XComment("a"), IndentedAndNonOrderedOptions, "<!--a-->");
    }

    // A converter writes these characters as line breaks, and an XML parser does not read them as line feeds
    [Theory]
    [InlineData("<a>x&#x85;y&#x2028;z&#x2029;</a>", "<a>x&#x85;y&#x2028;z&#x2029;</a>")]
    [InlineData("<a>x\u0085y\u2028z\u2029</a>", "<a>x&#x85;y&#x2028;z&#x2029;</a>")]
    [InlineData("<a b='>\u0085&lt;!--\u2028' c='\u2029'/>", """<a b="&gt;&#x85;&lt;!--&#x2028;" c="&#x2029;" />""")]
    [InlineData("<a xmlns='u\u2028'>\u2028</a>", """<a xmlns="u&#x2028;">&#x2028;</a>""")]
    [InlineData("<a>\u2028<!--\u2028>--><![CDATA[\u2028>]]>\u2028<?p \u2028>?>\u2028</a>", "<a>&#x2028;<!--\n>--><![CDATA[\n>]]>&#x2028;<?p \n>?>&#x2028;</a>")]
    [InlineData("<!DOCTYPE a [<!ENTITY e '>\"\u2028'><!--'>\u2028--><?p '>\u2028?>]><a>\u2028</a>", "<!DOCTYPE a [<!ENTITY e '>\"\n'><!--'>\n--><?p '>\n?>]><a>&#x2028;</a>")]
    [InlineData("<!DOCTYPE a SYSTEM '>\u2028'><a>\u2028</a>", "<!DOCTYPE a SYSTEM \">\n\"[]><a>&#x2028;</a>")]
    public void UnicodeLineBreaks_AreWrittenAsCharacterReferences(string xml, string expected)
    {
        Assert.Equal(expected, Format(NonIndentedAndOrderedOptions).TrimEnd('\n'));
        Assert.Equal(expected, Format(IndentedAndOrderedOptions).Replace("]>\n<a", "]><a", StringComparison.Ordinal).TrimEnd('\n'));

        string Format(HumanReadableSerializerOptions options)
        {
            using var writer = new HumanReadableTextWriter(options);
            writer.WriteFormattedValue("application/xml", xml);
            return writer.ToString();
        }
    }

    [Fact]
    public void UnicodeLineBreaks_Indented()
    {
        var value = new { Xml = XElement.Parse("<a><b c='1\u20282'>x\u0085y</b><!--c--><b>x\ny</b></a>") };
        AssertSerialization(value, IndentedAndNonOrderedOptions, """
            Xml:
              <a>
                <b c="1&#x2028;2">x&#x85;y</b>
                <!--c-->
                <b>x
              y</b>
              </a>
            """);
    }

    private sealed class UpperCaseFormatter : ValueFormatter
    {
        public override void Format(HumanReadableTextWriter writer, string? value, HumanReadableSerializerOptions options) => writer.WriteValue(value!.ToUpperInvariant());
    }

    // Each white space was looked for from the first node: 1,000,000 characters took more than a minute of CPU time
    [Fact]
    public void Indented_ManyElementsSeparatedByWhitespace()
    {
        const int Count = 200_000;
        using var writer = new HumanReadableTextWriter(IndentedAndNonOrderedOptions);
        var xml = "<r>" + string.Concat(Enumerable.Repeat("\n<a/>", Count)) + "\n</r>";
        var stopwatch = ThreadCpuStopwatch.StartNew();
        writer.WriteFormattedValue("application/xml", xml);
        var elapsed = stopwatch.Elapsed;
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"Formatting {xml.Length} characters took {elapsed} of CPU time");
        Assert.Equal("<r>\n" + string.Concat(Enumerable.Repeat("  <a />\n", Count)) + "</r>", writer.ToString()!.ReplaceLineEndings("\n"));
    }
}
