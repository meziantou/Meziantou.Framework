using System.Text;
using System.Xml;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>The scanner of the XMP packets reads what the XML reader of .NET reads.</summary>
public sealed class XmlScannerTests
{
    [Fact]
    public void TheCharactersOfTheNamesAreTheOnesOfXmlReader()
    {
        for (var i = 0; i <= char.MaxValue; i++)
        {
            Assert.Equal(XmlConvert.IsStartNCNameChar((char)i), XmlNameCharacters.IsNameStart((char)i));
            Assert.Equal(XmlConvert.IsNCNameChar((char)i), XmlNameCharacters.IsName((char)i));
        }
    }

    [Theory]
    [InlineData("<a/>")]
    [InlineData("<a></a>")]
    [InlineData("<a  ></a \r\n>\r\n")]
    [InlineData("<a b='1' c = \"2\"\t/>")]
    [InlineData("<a b='\"' c=\"'\" d='>/>'>></a>")]
    [InlineData("<\u00E9l\u00E9ment \u4E00='\U0001F600'>\U0001F600</\u00E9l\u00E9ment>")]
    // Values: references, line breaks, sections
    [InlineData("<a b='&lt;&gt;&amp;&apos;&quot;&#65;&#x42;&#x1F600;&#x0000043;'>&lt;&gt;&amp;&apos;&quot;&#65;&#x42;&#x1F600;&#x1f600;</a>")]
    [InlineData("<a b=' 1\t2\n3\r4\r\n5&#9;&#10;&#13;'> 1\t2\n3\r4\r\n5&#9;&#10;&#13;\r</a>")]
    [InlineData("<a>1<b/> \r\n<b/>&#32;<b/>&#32;2<![CDATA[]]><![CDATA[ ]]><![CDATA[&lt;<c>]]]]>]]&gt;</a>")]
    [InlineData("<a>1<!-- - -> <b> & -->2<?p <b> ? > & ?>3<?p?><!----></a>")]
    // Namespaces
    [InlineData("<a xmlns='u' b='1'><b xmlns=''><c/></b><b xmlns='v'/><b/></a>")]
    [InlineData("<p:a p:b='1' b='2' xmlns:p='u' xmlns:q='v' q:b='3'><p:b xmlns:p='v' p:c='1'><p:c/></p:b><p:b xmlns:p='w'/><p:b/></p:a>")]
    [InlineData("<a xmlns:p='&#117;&amp;\t&lt;'><p:b/></a>")]
    [InlineData("<a xml:lang='fr' xml:space=' preserve ' xmlns:xml='http://www.w3.org/XML/1998/namespace'> <b xml:space='default'> </b></a>")]
    [InlineData("<xml:a xmlns:b='u'><xmlns:c/></xml:a>")]
    [InlineData("<a b1='' b2='' b3='' b4='' b5='' b6='' b7='' b8='' b9='' b10='' p:b1='' xmlns:p='u'/>")]
    // Prolog
    [InlineData("<?xml version='1.0'?><a/>")]
    [InlineData("<?xml version = \"1.0\" encoding='iso-8859-1'\r\nstandalone='yes' ?>\n<!-- --><?p v?><a/><!-- --><?p?>\n")]
    [InlineData("<?xml version='1.0' standalone='no'?><a/>")]
    [InlineData("<?xml version='1.0' encoding=''?><a/>")]
    [InlineData("<?xmlp?><a/>")]
    [InlineData("<?xml-stylesheet href='a'?><a/>")]
    public void WellFormedDocumentsAreReadAsXmlReaderDoes(string document)
    {
        var nodes = ReadWithXmlReader(document);
        Assert.NotNull(nodes);
        Assert.Equal(nodes, ReadWithScanner(document));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData("<")]
    [InlineData("<!-- -->")]
    [InlineData("\uFEFF<a/>")]
    // Elements
    [InlineData("<a>")]
    [InlineData("<a")]
    [InlineData("<a/")]
    [InlineData("<a/ >")]
    [InlineData("< a/>")]
    [InlineData("<1/>")]
    [InlineData("<a></b>")]
    [InlineData("<a></aa>")]
    [InlineData("<a></a:a>")]
    [InlineData("<a></a")]
    [InlineData("<a></ a>")]
    [InlineData("<a><b></a></b>")]
    [InlineData("<a/><b/>")]
    [InlineData("<a/></a>")]
    [InlineData("</a>")]
    [InlineData("<a/>b")]
    [InlineData("<a/>&#32;")]
    [InlineData("<a/><![CDATA[]]>")]
    [InlineData("<\U00010000/>")]
    // Attributes
    [InlineData("<a b/>")]
    [InlineData("<a b=1/>")]
    [InlineData("<a b='1/>")]
    [InlineData("<a b='1\"/>")]
    [InlineData("<a b='<'/>")]
    [InlineData("<a b='1'c='2'/>")]
    [InlineData("<a b='1' b='1'/>")]
    [InlineData("<a xmlns:p='u' xmlns:q='u' p:b='1' q:b='1'/>")]
    [InlineData("<a xmlns:p='u' xmlns:q='&#117;' b1='' b2='' b3='' b4='' b5='' b6='' b7='' p:b='1' q:b='1'/>")]
    // Names and namespaces
    [InlineData("<:a/>")]
    [InlineData("<a:/>")]
    [InlineData("<a:b:c xmlns:a='u'/>")]
    [InlineData("<p:a/>")]
    [InlineData("<a p:b=''/>")]
    [InlineData("<a><b xmlns:p='u'/><p:b/></a>")]
    [InlineData("<a><b xmlns:p='u'></b><p:b/></a>")]
    [InlineData("<a xmlns:p=''/>")]
    [InlineData("<a xmlns:p='u' xmlns:p='u'/>")]
    [InlineData("<a xmlns:xml='u'/>")]
    [InlineData("<a xmlns:xmlns='u'/>")]
    [InlineData("<a xmlns:p='http://www.w3.org/XML/1998/namespace'/>")]
    [InlineData("<a xmlns='http://www.w3.org/2000/xmlns/'/>")]
    [InlineData("<a xml:space='other'/>")]
    // Texts and references
    [InlineData("<a>]]></a>")]
    [InlineData("<a>&</a>")]
    [InlineData("<a>&;</a>")]
    [InlineData("<a>&amp</a>")]
    [InlineData("<a>&Amp;</a>")]
    [InlineData("<a>&nbsp;</a>")]
    [InlineData("<a>&#;</a>")]
    [InlineData("<a>&#x;</a>")]
    [InlineData("<a>&#X41;</a>")]
    [InlineData("<a>&#6A;</a>")]
    [InlineData("<a>&#0;</a>")]
    [InlineData("<a>&#xD800;</a>")]
    [InlineData("<a>&#xFFFE;</a>")]
    [InlineData("<a>&#x110000;</a>")]
    [InlineData("<a>&#99999999999999999999;</a>")]
    [InlineData("<a b='&#1;'/>")]
    [InlineData("<a>\u0001</a>")]
    [InlineData("<a b='\uFFFF'/>")]
    [InlineData("<a><!--\0--></a>")]
    // Comments, processing instructions, sections and DTDs
    [InlineData("<a><!-- -- --></a>")]
    [InlineData("<a><!-- ---></a>")]
    [InlineData("<a><!--></a>")]
    [InlineData("<a><!- --></a>")]
    [InlineData("<a><? p?></a>")]
    [InlineData("<a><?p</a>")]
    [InlineData("<a><?p:q v?></a>")]
    [InlineData("<a><?p+?></a>")]
    [InlineData("<a><?XML v?></a>")]
    [InlineData("<a><![CDATA[</a>")]
    [InlineData("<a><![cdata[]]></a>")]
    [InlineData("<!DOCTYPE a><a/>")]
    [InlineData("<!DOCTYPE a [<!ENTITY b 'c'>]><a>&b;</a>")]
    [InlineData("<a><!DOCTYPE a></a>")]
    // Declarations
    [InlineData(" <?xml version='1.0'?><a/>")]
    [InlineData("<?xml?><a/>")]
    [InlineData("<?xml version='1.1'?><a/>")]
    [InlineData("<?xml encoding='utf-8'?><a/>")]
    [InlineData("<?xml version='1.0'encoding='utf-8'?><a/>")]
    [InlineData("<?xml version='1.0' standalone='yes' encoding='utf-8'?><a/>")]
    [InlineData("<?xml version='1.0' standalone='maybe'?><a/>")]
    [InlineData("<?xml version='1.0' version='1.0'?><a/>")]
    [InlineData("<?xml version='1.0' other='1.0'?><a/>")]
    [InlineData("<?xml version='1.0'><a/>")]
    public void MalformedDocumentsAreRejectedAsXmlReaderDoes(string document)
    {
        Assert.Null(ReadWithXmlReader(document));
        Assert.Null(ReadWithScanner(document));
    }

    [Theory]
    // XmlReader keeps the low bits of the surrogates: it reads U+10000
    [InlineData("<a>&#x4010000;</a>")]
    // XmlReader ignores what follows the number
    [InlineData("<?xml version='1.0.1'?><a/>")]
    public void SomeMalformedDocumentsThatXmlReaderAcceptsAreRejected(string document)
    {
        Assert.NotNull(ReadWithXmlReader(document));
        Assert.Null(ReadWithScanner(document));
    }

    [Fact]
    public void NodesAndAttributesHaveTheirPositions()
    {
        const string Text = "\uFEFF<!-- --> <a b = '1&#50;'\n>x<c/></a >";
        var scanner = new XmlScanner(Text, start: 1);
        Assert.True(scanner.Read());
        Assert.Equal("<a b = '1&#50;'\n>", Text[scanner.Start..scanner.End]);
        var attribute = scanner.Attributes[0];
        Assert.Equal("b = '", Text[attribute.Start..attribute.ValueStart]);
        Assert.Equal("1&#50;", Text[attribute.ValueStart..attribute.ValueEnd]);
        Assert.Equal("12", scanner.GetValue(attribute));
        Assert.True(scanner.Read());
        Assert.Equal("x", Text[scanner.Start..scanner.End]);
        Assert.True(scanner.Read());
        Assert.Equal("<c/>", Text[scanner.Start..scanner.End]);
        Assert.True(scanner.Read());
        Assert.Equal(XmlScannerNodeType.EndElement, scanner.NodeType);
        Assert.Equal("</a >", Text[scanner.Start..scanner.End]);
        Assert.False(scanner.Read());
        Assert.False(scanner.IsMalformed);
        Assert.False(scanner.Read());
    }

    [Fact]
    public void DeepNestingAndManyNamesAreReadInLinearTime()
    {
        // Quadratic work or a recursion would take minutes, or overflow the stack
        const int Count = 200_000;
        var builder = new StringBuilder("<r");
        for (var i = 0; i < Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $" xmlns:p{i}='u{i}' p{i}:a=''");
        }

        builder.Append('>');
        for (var i = 0; i < Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"<p{i}:e xmlns:p0='{i}'>");
        }

        for (var i = Count - 1; i >= 0; i--)
        {
            builder.Append(CultureInfo.InvariantCulture, $"</p{i}:e>");
        }

        var scanner = new XmlScanner(builder.Append("</r>").ToString(), start: 0);
        var depth = 0;
        while (scanner.Read())
        {
            depth = Math.Max(depth, scanner.Depth);
        }

        Assert.False(scanner.IsMalformed);
        Assert.Equal(Count, depth);
    }

    private static List<string>? ReadWithScanner(string document)
    {
        var nodes = new List<string>();
        var scanner = new XmlScanner(document, start: 0);
        while (scanner.Read())
        {
            if (scanner.NodeType is XmlScannerNodeType.Element)
            {
                nodes.Add($"{scanner.Depth} <{{{scanner.NamespaceUri}}}{scanner.LocalName} {scanner.IsEmptyElement}");
                foreach (var attribute in scanner.Attributes)
                {
                    nodes.Add($"{{{scanner.GetNamespaceUri(attribute)}}}{scanner.GetLocalName(attribute)}={scanner.GetValue(attribute)}");
                }
            }
            else
            {
                nodes.Add(scanner.NodeType is XmlScannerNodeType.EndElement ? $"{scanner.Depth} >" : scanner.GetValue());
            }
        }

        return scanner.IsMalformed ? null : nodes;
    }

    private static List<string>? ReadWithXmlReader(string document)
    {
        var nodes = new List<string>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(document), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
            {
                if (reader.NodeType is XmlNodeType.Element)
                {
                    nodes.Add($"{reader.Depth} <{{{reader.NamespaceURI}}}{reader.LocalName} {reader.IsEmptyElement}");
                    while (reader.MoveToNextAttribute())
                    {
                        nodes.Add($"{{{reader.NamespaceURI}}}{reader.LocalName}={reader.Value}");
                    }
                }
                else if (reader.NodeType is XmlNodeType.EndElement)
                {
                    nodes.Add($"{reader.Depth} >");
                }
                else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                {
                    nodes.Add(reader.Value);
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return nodes;
    }
}
