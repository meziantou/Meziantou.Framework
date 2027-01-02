using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Tests.Formatting;

public sealed class SvgMinifyFormatterTests
{
    private const string Ns = "xmlns=\"http://www.w3.org/2000/svg\"";

    private static Document Parse(string svg) => new DomParser().ParseFromString(svg, DomParserSupportedType.ImageSvgXml);

    private static string Minify(string svg, SvgMinifyFormatter? formatter = null) => Parse(svg).ToXml(formatter ?? new SvgMinifyFormatter());

    [Theory]
    // Comments, document type, processing instructions
    [InlineData($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><!-- Generator --><svg {Ns}><!-- a --><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg {Ns}/>", $"<svg {Ns}/>")]
    [InlineData($"<?xml-stylesheet href=\"a.css\" ?><svg {Ns}/>", $"<?xml-stylesheet href=\"a.css\" ?><svg {Ns}/>")]
    // Whitespace
    [InlineData($"<svg {Ns}>\n  <g fill=\"red\">\n    <rect width=\"1\" height=\"1\"/>\n  </g>\n</svg>", $"<svg {Ns}><g fill=\"red\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    [InlineData($"<svg {Ns}><text> a  <tspan> b </tspan> </text></svg>", $"<svg {Ns}><text> a  <tspan> b </tspan> </text></svg>")]
    [InlineData($"<svg {Ns}><title> a </title><desc>\n</desc></svg>", $"<svg {Ns}><title> a </title><desc>\n</desc></svg>")]
    [InlineData($"<svg {Ns}><rect class=\"  a \n b \" width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect class=\"a b\" width=\"1\" height=\"1\"/></svg>")]
    // Metadata and editors
    [InlineData($"<svg {Ns} xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><metadata><rdf:RDF/></metadata><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata><style>rect{{fill:red}}</style></metadata><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><metadata><style>rect{{fill:red}}</style></metadata><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} xml:space=\"preserve\"><metadata><text>a  b</text></metadata><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    // The content of the metadata can be referenced, and the references resolve to the first element that has the identifier
    [InlineData($"<svg {Ns}><metadata><linearGradient id=\"a\"/></metadata><rect width=\"1\" height=\"1\" fill=\"url(#a)\"/></svg>", $"<svg {Ns}><metadata><linearGradient id=\"a\"/></metadata><rect width=\"1\" height=\"1\" fill=\"url(#a)\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata id=\"a\"/><rect id=\"a\" width=\"1\" height=\"1\"/><use href=\"#a\"/></svg>", $"<svg {Ns}><metadata id=\"a\"/><rect id=\"a\" width=\"1\" height=\"1\"/><use href=\"#a\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata id=\"a\"/><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata><metadata id=\"a\"/></metadata><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata><metadata id=\"a\"/></metadata><rect id=\"a\" width=\"1\" height=\"1\"/><use href=\"#a\"/></svg>", $"<svg {Ns}><metadata><metadata id=\"a\"/></metadata><rect id=\"a\" width=\"1\" height=\"1\"/><use href=\"#a\"/></svg>")]
    [InlineData($"<svg {Ns}><metadata><metadata><linearGradient id=\"a\"/></metadata></metadata><rect width=\"1\" height=\"1\" fill=\"url(#a)\"/></svg>", $"<svg {Ns}><metadata><metadata><linearGradient id=\"a\"/></metadata></metadata><rect width=\"1\" height=\"1\" fill=\"url(#a)\"/></svg>")]
    [InlineData($"<svg {Ns}><g/><metadata><style>g:first-child{{fill:red}}</style></metadata></svg>", $"<svg {Ns}><g/><metadata><style>g:first-child{{fill:red}}</style></metadata></svg>")]
    [InlineData($"<svg {Ns}><style>rect:nth-child(3){{fill:red}}</style><metadata/><rect width=\"10\" height=\"10\"/></svg>", $"<svg {Ns}><style>rect:nth-child(3){{fill:red}}</style><metadata/><rect width=\"10\" height=\"10\"/></svg>")]
    [InlineData($"<svg {Ns} xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\"><sodipodi:namedview/><rect width=\"1\" height=\"1\"/><style>rect:nth-child(2){{fill:red}}</style></svg>", $"<svg {Ns} xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\"><sodipodi:namedview/><rect width=\"1\" height=\"1\"/><style>rect:nth-child(2){{fill:red}}</style></svg>")]
    [InlineData($"<?xml-stylesheet href=\"a.css\" ?><svg {Ns}><metadata/><g/><rect width=\"1.0\" height=\"1\" fill=\"#ff0000\"/></svg>", $"<?xml-stylesheet href=\"a.css\" ?><svg {Ns}><metadata/><g/><rect width=\"1.0\" height=\"1\" fill=\"#ff0000\"/></svg>")]
    [InlineData($"<svg {Ns}>\n<style>g:empty+rect{{fill:red}}</style>\n<g> </g>\n<rect width=\"1\" height=\"1\"/>\n</svg>", $"<svg {Ns}><style>g:empty+rect{{fill:red}}</style><g> </g><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\" inkscape:version=\"1.0\"><sodipodi:namedview pagecolor=\"#fff\"/><g inkscape:label=\"Layer 1\" inkscape:groupmode=\"layer\"><rect width=\"1\" height=\"1\"/></g></svg>", $"<svg {Ns}><g><rect width=\"1\" height=\"1\"/></g></svg>")]
    // Namespaces
    [InlineData($"<svg {Ns} xmlns:xlink=\"http://www.w3.org/1999/xlink\"><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} xmlns:xlink=\"http://www.w3.org/1999/xlink\"><use xlink:href=\"#a\"/></svg>", $"<svg {Ns} xmlns:xlink=\"http://www.w3.org/1999/xlink\"><use xlink:href=\"#a\"/></svg>")]
    // Empty containers
    [InlineData($"<svg {Ns}><defs/><g>\n</g><g><g/></g><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><g id=\"a\"/><switch><g/></switch></svg>", $"<svg {Ns}><g id=\"a\"/><switch><g/></switch></svg>")]
    [InlineData($"<svg {Ns}><style>g:first-child{{fill:red}}</style><g/></svg>", $"<svg {Ns}><style>g:first-child{{fill:red}}</style><g/></svg>")]
    // Path data
    [InlineData($"<svg {Ns}><path d=\"M 10 10 L 20 10 L 20 20 Z\"/></svg>", $"<svg {Ns}><path d=\"M10 10H20V20z\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 100.50 200.25 L 101.5 201.25 L 102.5 202.25\"/></svg>", $"<svg {Ns}><path d=\"M100.5 200.25l2 2\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 C 10 10 20 10 30 0 C 40 -10 50 -10 60 0\"/></svg>", $"<svg {Ns}><path d=\"M0 0Q15 15 30 0T60 0\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 C 0 0 10 0 10 0 L 20 0\"/><marker id=\"m\"/></svg>", $"<svg {Ns}><path d=\"M0 0H10 20\"/><marker id=\"m\"/></svg>")]
    [InlineData($"<svg {Ns}><path id=\"p\" d=\"M 0 0 L 10 0 L 20 0\"/><circle r=\"1\"><animateMotion dur=\"1s\"><mpath href=\"#p\"/></animateMotion></circle></svg>", $"<svg {Ns}><path id=\"p\" d=\"M0 0H10 20\"/><circle r=\"1\"><animateMotion dur=\"1s\"><mpath href=\"#p\"/></animateMotion></circle></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\" dur=\"1s\"/></path></svg>", $"<svg {Ns}><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\" dur=\"1s\"/></path></svg>")]
    [InlineData($"<svg {Ns}><style>path:hover{{d:path(\"M0 0L20 0\")}}</style><path d=\"M 0 0 L 10 0\"/></svg>", $"<svg {Ns}><style>path:hover{{d:path(\"M0 0L20 0\")}}</style><path d=\"M 0 0 L 10 0\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0.5 0.5 L -0.5 -0.5\"/></svg>", $"<svg {Ns}><path d=\"m.5.5-1-1\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 A 10 10 0 0 1 20 0\"/></svg>", $"<svg {Ns}><path d=\"M0 0A10 10 0 0 1 20 0\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 L 10 10 L\"/></svg>", $"<svg {Ns}><path d=\"M 0 0 L 10 10 L\"/></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 0 0 L 10 10,\"/></svg>", $"<svg {Ns}><path d=\"M 0 0 L 10 10,\"/></svg>")]
    // Transforms
    [InlineData($"<svg {Ns}><g transform=\"translate(10, 0) scale(2, 2)\"><rect width=\"1\" height=\"1\"/></g></svg>", $"<svg {Ns}><g transform=\"translate(10)scale(2)\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    [InlineData($"<svg {Ns}><g transform=\"matrix(1 0 0 1 10 20)\"><rect width=\"1\" height=\"1\"/></g></svg>", $"<svg {Ns}><g transform=\"translate(10 20)\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    [InlineData($"<svg {Ns}><g transform=\"rotate(45 0 0)\"><rect width=\"1\" height=\"1\"/></g></svg>", $"<svg {Ns}><g transform=\"rotate(45)\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    // Numbers
    [InlineData($"<svg {Ns} viewBox=\"0.0, 0.0, 100.0, 100.0\"><rect x=\"0.50\" y=\"10.0\" width=\"1000\" height=\"0.001\"/></svg>", $"<svg {Ns} viewBox=\"0 0 100 100\"><rect x=\".5\" y=\"10\" width=\"1e3\" height=\".001\"/></svg>")]
    [InlineData($"<svg {Ns}><polygon points=\"0.0,0.0 10,0 10,10\"/></svg>", $"<svg {Ns}><polygon points=\"0 0 10 0 10 10\"/></svg>")]
    [InlineData($"<svg {Ns}><rect width=\"10.0px\" height=\"50.0%\" stroke-dasharray=\"1.0, 2.0\"/></svg>", $"<svg {Ns}><rect width=\"10px\" height=\"50%\" stroke-dasharray=\"1,2\"/></svg>")]
    // Colors
    [InlineData($"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"#ff0000\" stroke=\"#FFFFFF\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"red\" stroke=\"#fff\"/></svg>")]
    [InlineData($"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"rgb(0, 0, 255)\" stroke=\"url(#a)\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"#00f\" stroke=\"url(#a)\"/></svg>")]
    // Default attributes
    [InlineData($"<svg {Ns}><rect x=\"0\" y=\"0\" width=\"1\" height=\"1\" opacity=\"1.0\" fill-opacity=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\" fill-opacity=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} fill-opacity=\"1\"><rect width=\"1\" height=\"1\" fill-opacity=\"1\" stroke-opacity=\"1.0\"/></svg>", $"<svg {Ns} fill-opacity=\"1\"><rect width=\"1\" height=\"1\" stroke-opacity=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} preserveAspectRatio=\"xMidYMid meet\"><line x1=\"0\" y1=\"0\" x2=\"10\" y2=\"0\" stroke=\"red\"/></svg>", $"<svg {Ns}><line x2=\"10\" stroke=\"red\"/></svg>")]
    [InlineData($"<svg {Ns}><linearGradient id=\"a\" gradientUnits=\"objectBoundingBox\" x1=\"0\" x2=\"100%\" spreadMethod=\"pad\"/></svg>", $"<svg {Ns}><linearGradient id=\"a\"/></svg>")]
    [InlineData($"<svg {Ns}><linearGradient id=\"b\" href=\"#a\" x1=\"0\"/></svg>", $"<svg {Ns}><linearGradient id=\"b\" href=\"#a\" x1=\"0\"/></svg>")]
    [InlineData($"<svg {Ns}><g fill=\"red\"><rect width=\"1\" height=\"1\" fill=\"red\"/><rect width=\"1\" height=\"1\" fill=\"blue\"/></g></svg>", $"<svg {Ns}><g fill=\"red\"><rect width=\"1\" height=\"1\"/><rect width=\"1\" height=\"1\" fill=\"blue\"/></g></svg>")]
    [InlineData($"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"black\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\" fill=\"#000\"/></svg>")]
    [InlineData($"<svg {Ns}><g fill=\"red\" id=\"a\"><rect width=\"1\" height=\"1\" fill=\"red\"/></g></svg>", $"<svg {Ns}><g fill=\"red\" id=\"a\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    [InlineData($"<svg {Ns}><g fill=\"red\"><g id=\"a\"><rect id=\"b\" width=\"1\" height=\"1\" fill=\"red\"/></g><rect id=\"c\" width=\"1\" height=\"1\" fill=\"red\"/></g></svg>", $"<svg {Ns}><g fill=\"red\"><g id=\"a\"><rect id=\"b\" width=\"1\" height=\"1\" fill=\"red\"/></g><rect id=\"c\" width=\"1\" height=\"1\" fill=\"red\"/></g></svg>")]
    [InlineData($"<svg {Ns}><style>.a{{fill:blue}}</style><g fill=\"red\"><rect class=\"a\" width=\"1\" height=\"1\" fill=\"red\"/></g></svg>", $"<svg {Ns}><style>.a{{fill:blue}}</style><g fill=\"red\"><rect class=\"a\" width=\"1\" height=\"1\" fill=\"red\"/></g></svg>")]
    [InlineData($"<svg {Ns}><style>[opacity]{{fill:blue}}</style><rect width=\"1\" height=\"1\" opacity=\"1\"/></svg>", $"<svg {Ns}><style>[opacity]{{fill:blue}}</style><rect width=\"1\" height=\"1\" opacity=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><style>[fill=\"#ff0000\"]{{stroke:blue}}</style><rect width=\"10.0\" height=\"10\" fill=\"#ff0000\"/></svg>", $"<svg {Ns}><style>[fill=\"#ff0000\"]{{stroke:blue}}</style><rect width=\"10\" height=\"10\" fill=\"#ff0000\"/></svg>")]
    [InlineData($"<svg {Ns}><style>text::after{{content:attr(x)}}</style><text x=\"1.0\" fill=\"#ff0000\">a</text></svg>", $"<svg {Ns}><style>text::after{{content:attr(x)}}</style><text x=\"1.0\" fill=\"#ff0000\">a</text></svg>")]
    [InlineData($"<svg {Ns} xml:space=\"preserve\"><rect width=\"1\" height=\"1\"/></svg>", $"<svg {Ns}><rect width=\"1\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns} xml:space=\"preserve\"><text>a  b</text></svg>", $"<svg {Ns} xml:space=\"preserve\"><text>a  b</text></svg>")]
    // Escaping
    [InlineData($"<svg {Ns}><text font-family='\"A B\", serif'>a &amp; b &lt; c &gt; d</text></svg>", $"<svg {Ns}><text font-family='\"A B\", serif'>a &amp; b &lt; c > d</text></svg>")]
    [InlineData($"<svg {Ns}><style><![CDATA[a>b{{fill:red}}]]></style></svg>", $"<svg {Ns}><style>a>b{{fill:red}}</style></svg>")]
    [InlineData($"<svg {Ns}><style><![CDATA[a{{content:\"<<<<<\"}}]]></style></svg>", $"<svg {Ns}><style><![CDATA[a{{content:\"<<<<<\"}}]]></style></svg>")]
    // The text nodes around a removed comment are merged when the markup is parsed again: "]]>" is escaped across them (fuzz regression)
    [InlineData($"<svg {Ns}><text>a<!-- c -->]>b</text></svg>", $"<svg {Ns}><text>a]>b</text></svg>")]
    [InlineData($"<svg {Ns}><text>a]<!-- c -->]>b</text></svg>", $"<svg {Ns}><text>a]]&gt;b</text></svg>")]
    [InlineData($"<svg {Ns}><text>]<!-- c -->]<!-- d -->>b</text></svg>", $"<svg {Ns}><text>]]&gt;b</text></svg>")]
    [InlineData($"<svg {Ns}><text>]]<!-- c -->>b</text></svg>", $"<svg {Ns}><text>]]&gt;b</text></svg>")]
    // Foreign content
    [InlineData($"<svg {Ns}><foreignObject width=\"1\" height=\"1\"><div xmlns=\"http://www.w3.org/1999/xhtml\"> a <!-- b --> </div></foreignObject></svg>", $"<svg {Ns}><foreignObject width=\"1\" height=\"1\"><div xmlns=\"http://www.w3.org/1999/xhtml\"> a  </div></foreignObject></svg>")]
    // xml:space sets the white-space-collapse property, which the HTML content of a foreignObject inherits
    [InlineData($"<svg {Ns} xml:space=\"preserve\"><foreignObject width=\"1\" height=\"1\"><div xmlns=\"http://www.w3.org/1999/xhtml\"> a  b </div></foreignObject></svg>", $"<svg {Ns} xml:space=\"preserve\"><foreignObject width=\"1\" height=\"1\"><div xmlns=\"http://www.w3.org/1999/xhtml\"> a  b </div></foreignObject></svg>")]
    // The computed values of the content of a template are not known
    [InlineData($"<svg {Ns}><foreignObject width=\"1\" height=\"1\"><template xmlns=\"http://www.w3.org/1999/xhtml\"><svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"1\" opacity=\"1\"/><linearGradient gradientUnits=\"objectBoundingBox\"/></svg></template></foreignObject></svg>", $"<svg {Ns}><foreignObject width=\"1\" height=\"1\"><template xmlns=\"http://www.w3.org/1999/xhtml\"><svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"1\" opacity=\"1\"/><linearGradient/></svg></template></foreignObject></svg>")]
    public void Minify_Default(string svg, string expected)
    {
        Assert.Equal(expected, Minify(svg));
    }

    // The adjacent text nodes are a single text when the markup is parsed again: they are escaped as one
    [Theory]
    [InlineData("<![CDATA[a<<<<<]]>b&lt;c", "<![CDATA[a<<<<<b<c]]>")]
    [InlineData("<![CDATA[a<]]>b&lt;<!-- c --><![CDATA[<<<]]>", "<![CDATA[a<b<<<<]]>")]
    [InlineData("<![CDATA[]]>le><![CDATA[a>b>]]>", "le>a>b>")]
    [InlineData("<![CDATA[a<]]>b", "a&lt;b")]
    [InlineData("<![CDATA[]]]]><![CDATA[>]]>", "]]&gt;")]
    public void Minify_AdjacentTexts(string content, string expected)
    {
        expected = $"<svg {Ns}><style>{expected}</style></svg>";
        Assert.Equal(expected, Minify($"<svg {Ns}><style>{content}</style></svg>"));
        Assert.Equal(expected, Minify(expected));
    }

    [Theory]
    [InlineData("M 10,10 l 5,5 5,5", "M10 10l5 5 5 5")]
    [InlineData("M0 0L10 10", null)]
    [InlineData("m 10 10 20 0 0 20 z m 5 5 h 10", "m10 10H30V30zm5 5h10")]
    [InlineData("M 0 0 L 10 0 L 10 10 Z L 20 20", "M0 0H10V10zL20 20")]
    [InlineData("M 0 0 Q 10 10 20 0 Q 30 -10 40 0", "M0 0Q10 10 20 0T40 0")]
    [InlineData("M 0 0 Q 10 10 20 0 T 40 0 T 60 0", "M0 0Q10 10 20 0T40 0 60 0")]
    [InlineData("M 0 0 C 10 0 20 10 20 20 S 30 40 40 40", "M0 0C10 0 20 10 20 20S30 40 40 40")]
    [InlineData("M 0 0 S 10 10 20 0", "M0 0S10 10 20 0")]
    [InlineData("M 0 0 a 1 1 0 0 0 10 10", "M0 0a1 1 0 0 0 10 10")]
    [InlineData("M0 0a1 1 0 0010 10", null)]
    [InlineData("M 0.5 0.5 L 0.6 0.5", "M.5.5H.6")]
    [InlineData("M 1E+02 0.0 L 2.50e1 -3", "M100 0 25-3")]
    [InlineData("M 0.1234567890123456789012345678901234567890123 0 L 1 1", "M.1234567890123456789012345678901234567890123 0 1 1")]
    [InlineData("M 1e100 0 L 2e100 0", null)]
    [InlineData("M 0.1 0.2 L 0.30000000000000004 0.2", "M.1.2H.30000000000000004")]
    [InlineData("M 0 0 L 10 10 X", null)]
    [InlineData("L 0 0", null)]
    [InlineData("M 0 0 L", null)]
    [InlineData("M 0 0, L 10 10", null)]
    [InlineData("", null)]
    public void MinifyPathData(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyPathData(value));
    }

    [Theory]
    // Curves that are straight lines
    [InlineData("M 0 0 C 2 0 8 0 10 0", "M0 0H10")]
    [InlineData("M 0 0 C 6 0 4 0 10 0", "M0 0H10")]
    [InlineData("M 0 0 C 15 0 -5 0 10 0", "M0 0C15 0-5 0 10 0")]
    [InlineData("M 0 0 C 10 0 -5 0 10 0", "M0 0C10 0-5 0 10 0")]
    [InlineData("M 0 0 C 5 1 5 0 10 0", "M0 0C5 1 5 0 10 0")]
    [InlineData("M 0 0 Q 5 5 10 10", "M0 0 10 10")]
    [InlineData("M 0 0 Q 20 0 10 0", "M0 0Q20 0 10 0")]
    [InlineData("M 0 0 C 0 0 0 0 0 0 L 10 0", "M0 0H10")]
    // Cubic curves that are quadratic curves
    [InlineData("M 0 0 C 10 10 20 10 30 0", "M0 0Q15 15 30 0")]
    [InlineData("M 0 0 C 1 1 2 1 3 0", "M0 0C1 1 2 1 3 0")]
    // Arcs
    [InlineData("M 0 0 A 0 5 0 0 1 10 0", "M0 0H10")]
    [InlineData("M 0 0 L 10 0 A 5 5 0 0 1 10 0", "M0 0H10")]
    [InlineData("M 0 0 A 0 5 0 0 1 0 0", "M0 0A0 5 0 0 1 0 0")]
    // Lines in the same direction
    [InlineData("M 0 0 L 5 0 L 10 0 l 5 0", "M0 0H15")]
    [InlineData("M 0 0 L 10 0 L 5 0", "M0 0H10 5")]
    [InlineData("M 0 0 L 10 10 L 20 0", "M0 0 10 10 20 0")]
    // Segments of zero length
    [InlineData("M 0 0 L 0 0 L 10 0", "M0 0H10")]
    [InlineData("M 0 0 L 0 0", "M0 0H0")]
    [InlineData("M 0 0 L 0 0 Z M 5 5 L 10 10", "M0 0H0zM5 5l5 5")]
    // Closepath
    [InlineData("M 0 0 L 10 0 L 10 10 L 0 0 Z", "M0 0H10V10z")]
    [InlineData("M 0 0 L 0 0 Z", "M0 0H0z")]
    [InlineData("M 0 0 L 10 0 L 10 10 Z M 0 0 L -10 0", "M0 0H10V10zH-10")]
    [InlineData("M 0 0 L 10 0 Z M 0 0 Z", "M0 0H10zM0 0z")]
    // Movetos
    [InlineData("M 0 0 M 10 10 L 20 20", "M10 10 20 20")]
    [InlineData("M 0 0 L 10 10 M 20 20", "M0 0 10 10")]
    [InlineData("M 5 5", "M5 5")]
    // Relative segments after a simplified one, and shorthands that follow a simplified curve
    [InlineData("M 0 0 L 5 0 l 5 0 l 0 10", "M0 0H10V10")]
    [InlineData("M 0 0 C 2 0 8 0 10 0 S 20 10 20 20", "M0 0H10c2 0 10 10 10 20")]
    // Numbers too large to be simplified
    [InlineData("M 0 0 L 3e38 0 l 3e38 0", "M0 0H3e38h3e38")]
    public void SimplifyPathData(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyPathData(value, PathSimplification.All));
    }

    [Theory]
    [InlineData("M 0 0 C 2 0 8 0 10 0 L 20 0", "M0 0H10 20")]
    [InlineData("M 0 0 C 10 10 20 10 30 0", "M0 0Q15 15 30 0")]
    [InlineData("M 0 0 L 0 0 L 10 0", "M0 0H0 10")]
    [InlineData("M 0 0 L 10 0 L 10 10 L 0 0 Z", "M0 0H10V10L0 0z")]
    [InlineData("M 0 0 M 10 10", "M0 0M10 10")]
    public void SimplifyPathData_KeepVertices(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyPathData(value, PathSimplification.KeepVertices));
    }

    [Theory]
    [InlineData("M 0.123456 0.654321 L 10.987654 20.123456", 2, "M.12.65 10.99 20.12")]
    [InlineData("M 0.4 0.4 L 10.6 20.5", 0, "M0 0 11 21")]
    [InlineData("M 1.25 1.35 L 2 3", 1, "M1.3 1.4 2 3")]
    [InlineData("M 10 10 L 20 20", 2, "M10 10 20 20")]
    [InlineData("M10 10 20 20", 2, null)]
    // The absolute coordinates are rounded: the errors of the relative segments are not added
    [InlineData("M 0 0 l 0.333333 1 l 0.333333 1 l 0.333334 1", 1, "M0 0 .7 2 1 3")]
    // The numbers are rounded up when two values are as close, whatever their sign: the relative coordinates are the same
    [InlineData("M -0.25 0 h 1 h 1", 1, "M-.2 0h2")]
    // A smooth curve is still one
    [InlineData("M 0 0 C 1.111 2.222 3.333 4.444 5.555 5.555 S 7.777 8.888 9.999 9.999", 1, "M0 0C1.1 2.2 3.3 4.4 5.6 5.6S7.8 8.9 10 10")]
    [InlineData("M 0 0 Q 1.111 2.222 3.333 3.333 T 6.666 6.666", 1, "M0 0Q1.1 2.2 3.3 3.3T6.7 6.7")]
    // The rounded segments are simplified
    [InlineData("M 0 0 L 5 0.001 L 10 0", 2, "M0 0H10")]
    // An ellipse that ends close to its start, whose end would be its start
    [InlineData("M 10 5 A 5 5 0 1 1 9.999 4.9 Z", 1, "M10 5a5 5 0 1 1 0-.1z")]
    [InlineData("M 10 5 A 5 5 0 1 1 10 4.9999 Z", 2, "M10 5a5 5 0 1 1 0-1e-4z")]
    // Half an ellipse: a radius that is too small is scaled up
    [InlineData("M 0.123456 0 A 5.123456 5.123456 0 0 1 10.370368 0", 2, "M.12 0A5.12 5.12 0 0 1 10.37 0")]
    // The center of an arc that is almost half an ellipse would move by more than one unit: the arc needs more digits
    [InlineData("M 0 0 A 100.004 100.004 0 0 1 199.996 0", 2, "M0 0A100.004 100.004 0 0 1 199.996 0")]
    [InlineData("M 0 0 A 100.5 100.5 0 0 1 200 0", 0, "M0 0A100.5 100.5 0 0 1 200 0")]
    // A thin half ellipse: its radii are scaled up in proportion to the distance between its ends, which the rounding keeps
    [InlineData("M 99.256 4 A 083E-10 004 0 0 1 99.996 4", 2, "M99.26 4A83e-10 4 0 0 1 100 4")]
    // Only the ends of this arc have more digits
    [InlineData("M 0.123456 0 L 1.123456 0 V 5 H 0 V 0 A 100.004 100.004 0 0 1 199.996 0 L 200.123456 10.123456", 2, "M.12 0h1V5H0V0A100.004 100.004 0 0 1 199.996 0l.124 10.12")]
    // An arc whose radius is zero is a line
    [InlineData("M 0 0 A 0 5 0 0 1 10.04 0", 1, "M0 0H10")]
    [InlineData("M 0 0 L 3e38 0.001", 2, "M0 0H3e38")]
    public void MinifyPathData_Precision(string value, int precision, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyPathData(value, PathSimplification.All, precision));
    }

    [Theory]
    [InlineData("matrix(0.70710678 0.70710678 -0.70710678 0.70710678 10.123456 0)", 3, "matrix(.707.707-.707.707 10.123 0)")]
    [InlineData("matrix(1.00001 0 0 0.99999 10 20)", 3, "translate(10 20)")]
    [InlineData("rotate(45.00001 0.00001 0)", 3, "rotate(45)")]
    [InlineData("scale(0.0001)", 3, "scale(1e-4)")]
    [InlineData("matrix(0.0001 0 0 0.0001 1.23456 0)", 3, "matrix(1e-4 0 0 1e-4 1.23456 0)")]
    [InlineData("translate(1.5)", 3, null)]
    public void MinifyTransform_Precision(string value, int precision, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyTransform(value, precision));
    }

    [Theory]
    [InlineData("1.23456", 2, "1.23")]
    [InlineData("1.23456px", 2, "1.23px")]
    [InlineData("1.235, -1.235", 2, "1.24,-1.23")]
    [InlineData("0.001", 2, ".001")]
    [InlineData("1.23456em", 2, null)]
    [InlineData("33.3333%", 2, null)]
    public void MinifyLengths_Precision(string value, int precision, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyLengths(value, precision, keepNonZero: true));
    }

    [Theory]
    [InlineData(new[] { "M0 0H10", "m20 0 10 10" }, "M0 0H10M20 0l10 10")]
    [InlineData(new[] { "M0 0H10V10z", "M20 0V10" }, "M0 0H10V10zM20 0V10")]
    [InlineData(new[] { "M0 0H10", "M0 0 X" }, null)]
    public void MergePathData(string[] values, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MergePathData(values, PathSimplification.All, precision: null));
    }

    [Theory]
    [InlineData("translate(10 20) , scale(2)", "translate(10 20)scale(2)")]
    [InlineData("matrix(2 0 0 2 0 0)", "scale(2)")]
    [InlineData("matrix(1,0,0,1,0,0)", "translate(0)")]
    [InlineData("matrix(1 0 0 2 0 0)", "scale(1 2)")]
    [InlineData("matrix(1 0.5 0 1 0 0)", "matrix(1 .5 0 1 0 0)")]
    [InlineData("skewX(10.0) rotate(30, 1, 2)", "skewX(10)rotate(30 1 2)")]
    [InlineData("translate(-1 -2)", "translate(-1-2)")]
    [InlineData("translate(1)", null)]
    [InlineData("translate(10", null)]
    [InlineData("foo(1)", null)]
    public void MinifyTransform(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyTransform(value));
    }

    [Theory]
    [InlineData("0, 0, 100, 100", "0 0 100 100")]
    [InlineData("0,0,100,100", null)]
    [InlineData(" 1  2 ", "1 2")]
    [InlineData("0.50 1.0", ".5 1")]
    [InlineData("1,,2", null)]
    [InlineData("1 2,", null)]
    [InlineData("1-2", null)]
    [InlineData("a", null)]
    public void MinifyNumberList(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyNumberList(value));
    }

    [Theory]
    [InlineData("10.0px", "10px")]
    [InlineData("1.50em", "1.5em")]
    [InlineData("50.0%", "50%")]
    [InlineData("1000.0", "1e3")]
    [InlineData("0.00012", "12e-5")]
    [InlineData("-0.0", "0")]
    [InlineData("1.0, 2.0", "1,2")]
    [InlineData("1.0  2.0", "1 2")]
    [InlineData("1e3", null)]
    [InlineData(" 1.0", null)]
    [InlineData("1.0,", null)]
    [InlineData("auto", null)]
    public void MinifyLengths(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyLengths(value));
    }

    [Theory]
    [InlineData("#FF0000", "red")]
    [InlineData("#aabbcc", "#abc")]
    [InlineData("#d2b48c", "tan")]
    [InlineData("WHITE", "#fff")]
    [InlineData("rgb(255,255,255)", "#fff")]
    [InlineData("rgb(0 0 255)", "#00f")]
    [InlineData("#FFF", null)]
    [InlineData("rgb(255, 255 255)", null)]
    [InlineData("rgb(256,0,0)", null)]
    [InlineData("rgb(10%,0,0)", null)]
    [InlineData("#ff0000ff", null)]
    [InlineData("#0FF00\0", null)]
    [InlineData("transparent", null)]
    [InlineData("currentColor", null)]
    [InlineData("url(#a) red", null)]
    public void MinifyColor(string value, string? expected)
    {
        Assert.Equal(expected, SvgValueMinifier.MinifyColor(value));
    }

    [Fact]
    public void Minify_Documentation()
    {
        #region WebPlatform_MinifySvg
        var document = new DomParser().ParseFromString("""
            <?xml version="1.0" encoding="UTF-8"?>
            <!-- Created with Inkscape -->
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape"
                 width="24" height="24" viewBox="0 0 24.0 24.0" inkscape:version="1.3">
              <metadata>Icon</metadata>
              <g fill="#FF0000" inkscape:label="Layer 1">
                <path d="M 2.0 2.0 L 22.0 2.0 L 22.0 22.0 Z" fill="#ff0000" opacity="1" />
              </g>
            </svg>
            """, DomParserSupportedType.ImageSvgXml);

        var minified = document.ToXml(new SvgMinifyFormatter());
        Assert.Equal("""<svg xmlns="http://www.w3.org/2000/svg" width="24" height="24" viewBox="0 0 24 24"><g fill="red"><path d="M2 2H22V22z"/></g></svg>""", minified);
        #endregion
    }

    [Fact]
    public void Minify_DocumentElementInTheNamespaceOfAnEditor()
    {
        Assert.Equal("<svg xmlns=\"http://ns.adobe.com/SaveForWeb/1.0/\"/>", Minify("<svg xmlns=\"http://ns.adobe.com/SaveForWeb/1.0/\"><marker id=\"m\"/></svg>"));
    }

    [Fact]
    public void MinifyInlineSvg_KeepsTheXmlSpaceOfTheHtmlContent()
    {
        // The HTML content of the desc element inherits the white-space-collapse property that xml:space sets
        var document = HtmlDocumentParser.ParseDocument("<svg><g xml:space=\"preserve\"><desc><p>a</p>\n</desc></g></svg>");
        var formatter = new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter() };
        var minified = document.ToHtml(formatter);

        Assert.Equal("<svg><g xml:space=preserve><desc><p>a</p>\n</desc></g></svg>", minified);
        Assert.Equal(minified, HtmlDocumentParser.ParseDocument(minified).ToHtml(formatter));
    }

    [Fact]
    public void MinifyInlineSvg_IgnoresTheMarkersOfTheTemplatesOfARemovedSubtree()
    {
        // The content of the template is in the removed metadata element: its marker is not written, so the rectangle is
        // converted, as it is when the output is minified again
        var document = HtmlDocumentParser.ParseDocument("<svg><metadata><foreignObject><template><svg><marker></marker></svg></template></foreignObject></metadata><rect width=\"10\" height=\"10\"></rect></svg>");
        var formatter = new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter { ConvertShapesToPaths = true } };
        var minified = document.ToHtml(formatter);

        Assert.Equal("<svg><path d=\"M0 0h10v10H0z\"/></svg>", minified);
        Assert.Equal(minified, HtmlDocumentParser.ParseDocument(minified).ToHtml(formatter));
    }

    [Fact]
    public void MinifyInlineSvg_Documentation()
    {
        #region WebPlatform_MinifyInlineSvg
        var document = HtmlDocumentParser.ParseDocument("""
            <p>
              Icon:
              <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24.0 24.0">
                <!-- Layer 1 -->
                <path d="M 2.0 2.0 L 22.0 2.0 L 22.0 22.0 Z" fill="#ff0000"></path>
              </svg>
            </p>
            """);

        var minified = document.ToHtml(new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter() });
        Assert.Equal("""<p>Icon: <svg viewBox="0 0 24 24"><path d="M2 2H22V22z" fill=red /></svg>""", minified);
        #endregion
    }

    [Fact]
    public void ToXml_Documentation()
    {
        #region WebPlatform_WriteXml
        var document = new DomParser().ParseFromString("<note xmlns='urn:notes'><to>Alice &amp; Bob</to><body/></note>", DomParserSupportedType.ApplicationXml);

        var xml = document.ToXml();
        Assert.Equal("""<note xmlns="urn:notes"><to>Alice &amp; Bob</to><body/></note>""", xml);

        using var writer = new StringWriter();
        document.DocumentElement!.FirstElementChild!.ToXml(writer);
        Assert.Equal("""<to xmlns="urn:notes">Alice &amp; Bob</to>""", writer.ToString());
        #endregion
    }

    [Fact]
    public void Minify_IsStable()
    {
        const string Svg = $"<svg {Ns} viewBox=\"0 0 24 24\"><path d=\"M 12 2 C 6.48 2 2 6.48 2 12 S 6.48 22 12 22 S 22 17.52 22 12 S 17.52 2 12 2 Z\" fill=\"#000000\"/></svg>";
        var minified = Minify(Svg);
        Assert.Equal(minified, Minify(minified));
        Assert.Equal($"<svg {Ns} viewBox=\"0 0 24 24\"><path d=\"M12 2C6.48 2 2 6.48 2 12S6.48 22 12 22s10-4.48 10-10S17.52 2 12 2z\" fill=\"#000\"/></svg>", minified);
    }

    [Fact]
    public void Minify_Options()
    {
        const string Svg = $"<!DOCTYPE svg><svg {Ns} xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" inkscape:version=\"1\"><!-- a --><metadata>m</metadata><g/><rect x=\"0\" width=\"1.0\" height=\"1\" fill=\"#ff0000\" transform=\"translate(1, 0)\"/><path d=\"M 0 0 L 1 1\"/></svg>";
        var formatter = new SvgMinifyFormatter
        {
            RemoveComments = false,
            RemoveDocumentType = false,
            RemoveMetadata = false,
            RemoveEditorData = false,
            RemoveUnusedNamespaces = false,
            RemoveDefaultAttributes = false,
            RemoveEmptyContainers = false,
            ShortenPathData = false,
            SimplifyPathData = false,
            ShortenTransforms = false,
            ShortenNumbers = false,
            ShortenColors = false,
        };

        Assert.Equal($"<!DOCTYPE svg><svg {Ns} xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" inkscape:version=\"1\"><!-- a --><metadata>m</metadata><g/><rect x=\"0\" width=\"1.0\" height=\"1\" fill=\"#ff0000\" transform=\"translate(1, 0)\"/><path d=\"M 0 0 L 1 1\"/></svg>", Minify(Svg, formatter));
    }

    [Fact]
    public void Minify_SimplifyPathData()
    {
        const string Svg = $"<svg {Ns}><path d=\"M 0 0 L 5 0 L 10 0\"/></svg>";
        Assert.Equal($"<svg {Ns}><path d=\"M0 0H10\"/></svg>", Minify(Svg));
        Assert.Equal($"<svg {Ns}><path d=\"M0 0H5h5\"/></svg>", Minify(Svg, new SvgMinifyFormatter { SimplifyPathData = false }));
    }

    [Theory]
    [InlineData($"<svg {Ns}><rect x=\"1.23456\" y=\"0.001\" width=\"10.999\" height=\"0.001\" stroke-width=\"1.004\"/></svg>", $"<svg {Ns}><rect x=\"1.23\" width=\"11\" height=\".001\" stroke-width=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><circle cx=\"1.23456\" r=\"4.5678px\"/><polygon points=\"0.001,0 1.23456,0 1,1\"/><text x=\"1.234 5.678\">a</text></svg>", $"<svg {Ns}><circle cx=\"1.23\" r=\"4.57px\"/><polygon points=\"0 0 1.23 0 1 1\"/><text x=\"1.23 5.68\">a</text></svg>")]
    [InlineData($"<svg {Ns}><path d=\"M 1.23456 0 L 10 10\"/></svg>", $"<svg {Ns}><path d=\"M1.23 0 10 10\"/></svg>")]
    // The numbers that are not rounded
    [InlineData($"<svg {Ns} width=\"1.23456\" viewBox=\"0 0 1.23456 1.23456\"><rect width=\"1.23456em\" height=\"33.3333%\" opacity=\".12345\" stroke-dasharray=\"1.23456\"/></svg>", $"<svg {Ns} width=\"1.23456\" viewBox=\"0 0 1.23456 1.23456\"><rect width=\"1.23456em\" height=\"33.3333%\" opacity=\".12345\" stroke-dasharray=\"1.23456\"/></svg>")]
    [InlineData($"<svg {Ns}><linearGradient x2=\"0.12345\"/><linearGradient gradientUnits=\"userSpaceOnUse\" x2=\"10.12345\"/></svg>", $"<svg {Ns}><linearGradient x2=\".12345\"/><linearGradient gradientUnits=\"userSpaceOnUse\" x2=\"10.12\"/></svg>")]
    [InlineData($"<svg {Ns}><clipPath clipPathUnits=\"objectBoundingBox\"><path d=\"M.12345 0H1V1z\"/><rect width=\".12345\" height=\"1\"/></clipPath><rect width=\"1.23456\" height=\"1\"/></svg>", $"<svg {Ns}><clipPath clipPathUnits=\"objectBoundingBox\"><path d=\"M.12345 0H1V1z\"/><rect width=\".12345\" height=\"1\"/></clipPath><rect width=\"1.23\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><clipPath clipPathUnits=\"objectBoundingBox\"><use href=\"#a\"/></clipPath><rect id=\"a\" width=\".12345\" height=\"1\"/></svg>", $"<svg {Ns}><clipPath clipPathUnits=\"objectBoundingBox\"><use href=\"#a\"/></clipPath><rect id=\"a\" width=\".12345\" height=\"1\"/></svg>")]
    [InlineData($"<svg {Ns}><style>[x]{{fill:red}}</style><rect x=\"1.23456\" width=\"1.23456\" height=\"1\"/></svg>", $"<svg {Ns}><style>[x]{{fill:red}}</style><rect x=\"1.23456\" width=\"1.23\" height=\"1\"/></svg>")]
    // An attribute is removed when its rounded value does not change the rendering
    [InlineData($"<svg {Ns} stroke-width=\"2\"><rect width=\"1\" height=\"1\" stroke-width=\"2.001\"/></svg>", $"<svg {Ns} stroke-width=\"2\"><rect width=\"1\" height=\"1\"/></svg>")]
    // The transforms have their own precision
    [InlineData($"<svg {Ns}><g transform=\"scale(1.234567)\"><rect width=\"1\" height=\"1\"/></g></svg>", $"<svg {Ns}><g transform=\"scale(1.2346)\"><rect width=\"1\" height=\"1\"/></g></svg>")]
    public void Minify_Precision(string svg, string expected)
    {
        var formatter = new SvgMinifyFormatter { Precision = 2, TransformPrecision = 4 };
        Assert.Equal(expected, Minify(svg, formatter));
        Assert.Equal(expected, Minify(expected, formatter));
    }

    [Fact]
    public void Precision_LargerThanTheNumbers()
    {
        const string Svg = $"<svg {Ns}><g transform=\"scale(1.23456)\"><path d=\"M1.23456 0A10 10 0 0 1 20.98765 0\"/><rect width=\"1.23456\" height=\"1\"/></g></svg>";
        Assert.Equal(Svg, Minify(Svg, new SvgMinifyFormatter { Precision = int.MaxValue, TransformPrecision = int.MaxValue }));
    }

    [Fact]
    public void Precision_Negative()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SvgMinifyFormatter { Precision = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SvgMinifyFormatter { TransformPrecision = -1 });
    }

    [Theory]
    [InlineData("<rect x=\"1\" y=\"2\" width=\"3\" height=\"4\" fill=\"red\"/>", "<path d=\"M1 2h3v4H1z\" fill=\"red\"/>")]
    [InlineData("<rect width=\"10px\" height=\"10\" rx=\"0\"><title>a</title></rect>", "<path d=\"M0 0h10v10H0z\"><title>a</title></path>")]
    [InlineData("<line x1=\"5\" y1=\"6\" x2=\"10\" y2=\"6\" stroke=\"red\"/>", "<path d=\"M5 6h5\" stroke=\"red\"/>")]
    // An attribute that is not written has the default value, whatever its unit
    [InlineData("<rect x=\"7\" y=\"0em\" width=\"10\" height=\"10\" rx=\"auto\"/>", "<path d=\"M7 0h10v10H7z\"/>")]
    [InlineData("<line x1=\"40\" x2=\"20\" y2=\"0%\"/>", "<path d=\"M40 0H20\"/>")]
    // The path would be longer
    [InlineData("<line x2=\"10\" stroke=\"red\"/>", null)]
    [InlineData("<polyline points=\"0,0 10,10 20,0\"/>", "<path d=\"M0 0 10 10 20 0\"/>")]
    [InlineData("<polygon fill=\"red\" points=\"0,0 10,10 20,0\" id=\"a\"/>", "<path fill=\"red\" d=\"M0 0 10 10 20 0z\" id=\"a\"/>")]
    // The shapes that are not rendered, with rounded corners, with another unit or with an error
    [InlineData("<rect width=\"10\"/>", null)]
    [InlineData("<rect width=\"-10\" height=\"10\"/>", "<rect height=\"10\"/>")]
    [InlineData("<rect width=\"10\" height=\"10\" rx=\"1\"/>", null)]
    [InlineData("<rect width=\"10em\" height=\"10\"/>", null)]
    [InlineData("<rect width=\"10%\" height=\"10\"/>", null)]
    [InlineData("<rect width=\"10\" height=\"10\" style=\"width:5px\"/>", "<rect height=\"10\" style=\"width:5px\"/>")]
    [InlineData("<rect width=\"10\" height=\"10\" d=\"M0 0\"/>", null)]
    [InlineData("<polygon points=\"0 0 10\"/>", null)]
    [InlineData("<polygon points=\"0 0\"/>", null)]
    [InlineData("<circle r=\"10\"/>", null)]
    [InlineData("<rect x=\"249984853913\" width=\"4\" height=\"4\"/>", null)]
    [InlineData("<rect x=\"999999986.87654321\" width=\"33.12345679\" height=\"4\"/>", null)]
    // The document depends on the type of the element or on its attributes
    [InlineData("<style>rect{fill:red}</style><rect width=\"10\" height=\"10\"/>", null)]
    [InlineData("<style>path{fill:red}</style><rect width=\"10\" height=\"10\"/>", null)]
    [InlineData("<style>[width]{fill:red}</style><rect width=\"10\" height=\"10\"/>", null)]
    [InlineData("<style>.a{width:5px}</style><rect class=\"a\" width=\"10\" height=\"10\"/>", null)]
    [InlineData("<style>:first-child{fill:red}</style><rect width=\"10\" height=\"10\"/>", null)]
    [InlineData("<rect width=\"10\" height=\"10\"><animate attributeName=\"width\" to=\"20\"/></rect>", null)]
    [InlineData("<rect id=\"a\" width=\"10\" height=\"10\"/><text><textPath href=\"#a\">a</textPath></text>", null)]
    [InlineData("<rect id=\"a\" width=\"10\" height=\"10\"/><script>a</script>", null)]
    [InlineData("<marker id=\"m\"/><g marker-mid=\"url(#m)\"><rect width=\"10\" height=\"10\"/></g>", null)]
    [InlineData("<marker id=\"m\"/><g marker-mid=\"url(#m)\"><polyline points=\"0 0 5 0 10 0\"/></g>", "<marker id=\"m\"/><g marker-mid=\"url(#m)\"><path d=\"M0 0H5h5\"/></g>")]
    // The markers of a removed subtree are not written: the rectangle is converted, as it is when the output is minified again
    [InlineData("<metadata><g style=\"marker\"/><marker/></metadata><rect width=\"10\" height=\"10\"/>", "<path d=\"M0 0h10v10H0z\"/>")]
    [InlineData("<circle xmlns:marker=\"a\" r=\"1\"/><rect width=\"10\" height=\"10\"/>", "<circle r=\"1\"/><path d=\"M0 0h10v10H0z\"/>")]
    [InlineData("<metadata><g onclick=\"a()\"/><textPath/><mpath/></metadata><rect id=\"a\" width=\"10\" height=\"10\"/>", "<path id=\"a\" d=\"M0 0h10v10H0z\"/>")]
    [InlineData("<style>.a{fill:red}</style><rect class=\"a\" width=\"10\" height=\"10\"/>", "<style>.a{fill:red}</style><path class=\"a\" d=\"M0 0h10v10H0z\"/>")]
    public void Minify_ConvertShapesToPaths(string content, string? expected)
    {
        var formatter = new SvgMinifyFormatter { ConvertShapesToPaths = true };
        Assert.Equal($"<svg {Ns}>{expected ?? content}</svg>", Minify($"<svg {Ns}>{content}</svg>", formatter));
    }

    [Theory]
    [InlineData("<path d=\"M0 0H10\" fill=\"red\"/>\n<path fill=\"#ff0000\" d=\"M20 0h10\"/>\n<!--a--><path d=\"m40 0 10 10\" fill=\"red\"/>", "<path d=\"M0 0H10M20 0h10M40 0l10 10\" fill=\"red\"/>")]
    // The boxes overlap
    [InlineData("<path d=\"M0 0H10V10z\"/><path d=\"M5 5H15V15z\"/><path d=\"M30 0H40V10z\"/>", "<path d=\"M0 0H10V10z\"/><path d=\"M5 5H15V15zM30 0H40V10z\"/>")]
    // The stroke overlaps: 5 for a miter join (the miter limit is 4), 1 for a round join
    [InlineData("<g stroke=\"red\" stroke-width=\"2\"><path d=\"M0 0H10\"/><path d=\"M15 0h5\"/></g>", null)]
    [InlineData("<g stroke=\"red\" stroke-width=\"2\" stroke-linejoin=\"round\"><path d=\"M0 0H10\"/><path d=\"M15 0h5\"/></g>", "<g stroke=\"red\" stroke-width=\"2\" stroke-linejoin=\"round\"><path d=\"M0 0H10m5 0h5\"/></g>")]
    [InlineData("<style>.a{stroke:red;stroke-width:2}</style><path class=\"a\" d=\"M0 0H10\"/><path class=\"a\" d=\"M15 0h5\"/><path class=\"a\" d=\"M40 0H50\"/>", "<style>.a{stroke:red;stroke-width:2}</style><path class=\"a\" d=\"M0 0H10\"/><path class=\"a\" d=\"M15 0h5M40 0H50\"/>")]
    // Different attributes, an identifier, an attribute that is not a presentation attribute, or children
    [InlineData("<path d=\"M0 0H10\" fill=\"red\"/><path d=\"M20 0H30\"/>", null)]
    [InlineData("<path d=\"M0 0H10\" id=\"a\"/><path d=\"M20 0H30\" id=\"b\"/>", null)]
    [InlineData("<path d=\"M0 0H10\" role=\"img\"/><path d=\"M20 0H30\" role=\"img\"/>", null)]
    [InlineData("<path d=\"M0 0H10\"><title>a</title></path><path d=\"M20 0H30\"/>", null)]
    [InlineData("<path d=\"M0 0H10\"/><g id=\"a\"/><path d=\"M20 0H30\"/>", null)]
    [InlineData("<switch><path d=\"M0 0H10\"/><path d=\"M20 0H30\"/></switch>", null)]
    // The rendering depends on the bounding box or on the ends of the path
    [InlineData("<linearGradient id=\"a\"/><g fill=\"url(#a)\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g>", null)]
    [InlineData("<filter id=\"a\"/><path d=\"M0 0H10V10z\" filter=\"url(#a)\"/><path d=\"M20 0H30V10z\" filter=\"url(#a)\"/>", null)]
    [InlineData("<path d=\"M0 0H10V10z\" style=\"mask:url(#a)\"/><path d=\"M20 0H30V10z\" style=\"mask:url(#a)\"/>", null)]
    [InlineData("<g marker-end=\"url(#a)\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g>", null)]
    [InlineData("<style>.a{filter:blur(1px)}</style><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/>", null)]
    [InlineData("<style>.a:hover{fill:red}</style><path class=\"a\" d=\"M0 0H10V10z\"/><path class=\"a\" d=\"M20 0H30V10z\"/>", null)]
    [InlineData("<style>path+path{fill:red}</style><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/>", null)]
    // A use element draws the paths with the properties that it has: a gradient, a wider stroke
    [InlineData("<linearGradient id=\"a\"/><g id=\"b\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><use href=\"#b\" fill=\"url(#a)\"/>", null)]
    [InlineData("<defs><g id=\"b\"><g fill=\"red\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g></g></defs><g stroke=\"red\" stroke-width=\"30\"><use href=\"#b\"/></g>", null)]
    [InlineData("<symbol id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></symbol><g id=\"b\"><use href=\"#a\"/></g><use href=\"#b\" stroke=\"red\"/>", null)]
    [InlineData("<g id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><g id=\"b\"/><use href=\"#b\"><set attributeName=\"href\" to=\"#a\"/></use>", null)]
    [InlineData("<g id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><filter id=\"b\"><feImage href=\"#a\" stroke=\"red\"/></filter>", null)]
    [InlineData("<g id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><g id=\"b\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><a href=\"#b\"><use href=\"#a\"/><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></a>", "<g id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g><g id=\"b\"><path d=\"M0 0H10V10zM20 0H30V10z\"/></g><a href=\"#b\"><use href=\"#a\"/><path d=\"M0 0H10V10zM20 0H30V10z\"/></a>")]
    [InlineData("<metadata><use href=\"#a\"/></metadata><g id=\"a\"><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/></g>", "<g id=\"a\"><path d=\"M0 0H10V10zM20 0H30V10z\"/></g>")]
    // The stroke is not known when it depends on a condition, unlike a color
    [InlineData("<style>@media (width>9in){path{stroke:red;stroke-width:99}}</style><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/>", null)]
    [InlineData("<linearGradient id=\"a\"/><style>@media (width>9in){path{fill:url(#a)}}</style><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/>", null)]
    [InlineData("<style>@media (width>9in){path{fill:red}}</style><path d=\"M0 0H10V10z\"/><path d=\"M20 0H30V10z\"/>", "<style>@media (width>9in){path{fill:red}}</style><path d=\"M0 0H10V10zM20 0H30V10z\"/>")]
    // Path data with an error
    [InlineData("<path d=\"M0 0H10V\"/><path d=\"M20 0H30V10z\"/>", null)]
    public void Minify_MergePaths(string content, string? expected)
    {
        var formatter = new SvgMinifyFormatter { MergePaths = true };
        Assert.Equal($"<svg {Ns}>{expected ?? content}</svg>", Minify($"<svg {Ns}>{content}</svg>", formatter));
        Assert.Equal($"<svg {Ns}>{expected ?? content}</svg>", Minify($"<svg {Ns}>{expected ?? content}</svg>", formatter));
    }

    [Theory]
    // The path has the same coordinates as the rounded rectangle, and the sides are not rounded to the same coordinate
    [InlineData("<rect x=\".5\" y=\"7\" width=\".5\" height=\"10\"/>", "<path d=\"M1 7h1v10H1z\"/>")]
    [InlineData("<rect x=\"1.4\" y=\"7\" width=\"1.4\" height=\"10\"/>", "<path d=\"M1 7h1v10H1z\"/>")]
    [InlineData("<rect x=\"1.4\" y=\"7\" width=\".1\" height=\"10\"/>", "<rect x=\"1\" y=\"7\" width=\".1\" height=\"10\"/>")]
    // The number has too many digits before it is rounded
    [InlineData("<polygon points=\"32991788114.4,0 .10000000000000000000000000000000000000000001,0 1,1\"/>", "<path d=\"M32991788114 0H0L1 1z\"/>")]
    // The subtree with content in fractions of a bounding box is removed
    [InlineData("<metadata><clipPath clipPathUnits=\"objectBoundingBox\"><use/></clipPath></metadata><circle r=\"4.4\"/>", "<circle r=\"4\"/>")]
    public void Minify_ConvertShapesToPaths_Precision(string content, string expected)
    {
        var formatter = new SvgMinifyFormatter { ConvertShapesToPaths = true, Precision = 0 };
        Assert.Equal($"<svg {Ns}>{expected}</svg>", Minify($"<svg {Ns}>{content}</svg>", formatter));
        Assert.Equal($"<svg {Ns}>{expected}</svg>", Minify($"<svg {Ns}>{expected}</svg>", formatter));
    }

    [Fact]
    public void Minify_MergePaths_ConvertedShapes()
    {
        const string Svg = $"<svg {Ns}><rect width=\"4\" height=\"4\"/><path d=\"M10 0H14V4z\"/><polygon points=\"20 0 24 0 24 4\"/></svg>";
        Assert.Equal($"<svg {Ns}><path d=\"M0 0h4v4H0zM10 0h4V4zM20 0h4V4z\"/></svg>", Minify(Svg, new SvgMinifyFormatter { ConvertShapesToPaths = true, MergePaths = true }));
    }

    [Fact]
    public void Minify_MergePaths_WithoutShortenPathData()
    {
        const string Svg = $"<svg {Ns}><path d=\"M 0.10 0 L 5 0 L 10 0\"/><path d=\"M 20 0 L 30 0\"/></svg>";
        Assert.Equal($"<svg {Ns}><path d=\"M.1 0H5h5M20 0H30\"/></svg>", Minify(Svg, new SvgMinifyFormatter { MergePaths = true, ShortenPathData = false, Precision = 0 }));
    }

    [Theory]
    [InlineData("<linearGradient id=\"gradient\"/><rect id=\"unused\" width=\"1\" height=\"1\" fill=\"url(#gradient)\"/>", "<linearGradient id=\"a\"/><rect width=\"1\" height=\"1\" fill=\"url(#a)\"/>")]
    [InlineData("<g id=\"first\"><g id=\"second\"/></g><use href=\"#second\"/><use href=\" #first \"/>", "<g id=\"a\"><g id=\"b\"/></g><use href=\"#b\"/><use href=\"#a\"/>")]
    [InlineData("<clipPath id=\"clip\"/><g style=\"fill:red;clip-path:url( '#clip' )\"/><g clip-path='url(\"#clip\")'/>", "<clipPath id=\"a\"/><g style=\"fill:red;clip-path:url(#a)\"/><g clip-path=\"url(#a)\"/>")]
    [InlineData("<title id=\"title\">a</title><desc id=\"desc\">b</desc><g aria-labelledby=\"title desc missing\"/>", "<title id=\"a\">a</title><desc id=\"b\">b</desc><g aria-labelledby=\"a b missing\"/>")]
    [InlineData("<g><animate id=\"first\" attributeName=\"x\" begin=\"0s;last.end+1.5s\"/><animate id=\"last\" attributeName=\"x\" begin=\"1.5s; first.end ;click\"/></g>", "<g><animate id=\"a\" attributeName=\"x\" begin=\"0s;b.end+1.5s\"/><animate id=\"b\" attributeName=\"x\" begin=\"1.5s;a.end ;click\"/></g>")]
    [InlineData("<g id=\"first\"/><g id=\"second\"/><use><animate attributeName=\"href\" values=\"#first;#second\"/></use>", "<g id=\"a\"/><g id=\"b\"/><use><animate attributeName=\"href\" values=\"#a;#b\"/></use>")]
    [InlineData("<linearGradient id=\"first\"/><linearGradient id=\"second\"/><g fill=\"red\"><animate attributeName=\"fill\" values=\"red;url(#first);url(#second)\"/></g>", "<linearGradient id=\"a\"/><linearGradient id=\"b\"/><g fill=\"red\"><animate attributeName=\"fill\" values=\"red;url(#a);url(#b)\"/></g>")]
    // The attributes of the HTML elements that reference identifiers are unknown attributes on the SVG elements
    [InlineData("<linearGradient id=\"first\"/><g form=\"fill:url(#first)\" for=\"first\"/>", "<linearGradient id=\"a\"/><g form=\"fill:url(#a)\" for=\"first\"/>")]
    // The colors are not references
    [InlineData("<g id=\"abc\"/><g fill=\"#abc\"><animate attributeName=\"fill\" values=\"#abc;#def\"/></g>", "<g fill=\"#abc\"><animate attributeName=\"fill\" values=\"#abc;#def\"/></g>")]
    // The elements that have the same identifier
    [InlineData("<g id=\"first\"/><g id=\"first\"/><use href=\"#first\"/>", "<g id=\"a\"/><g id=\"a\"/><use href=\"#a\"/>")]
    // A missing element is still missing
    [InlineData("<g id=\"first\"/><use href=\"#first\"/><use href=\"#a\"/>", "<g id=\"b\"/><use href=\"#b\"/><use href=\"#a\"/>")]
    // An empty value is not an identifier
    [InlineData("<path id=\"\" d=\"M0 0H1\"/><animate attributeName=\"x\" begin=\".click\"/>", "<path d=\"M0 0H1\"/><animate attributeName=\"x\" begin=\".click\"/>")]
    // The identifiers that are referenced from somewhere else
    [InlineData("<style>#first{fill:red}</style><g id=\"first\"/><g id=\"second\"/><use href=\"#first\"/><use href=\"#second\"/>", "<style>#first{fill:red}</style><g id=\"first\"/><g id=\"a\"/><use href=\"#first\"/><use href=\"#a\"/>")]
    [InlineData("<style>.a{fill:url(#first)}</style><linearGradient id=\"first\"/>", null)]
    [InlineData("<g id=\"a b\"/><use href=\"#a%20b\"/>", null)]
    [InlineData("<g id=\"first\"/><use href=\"b.svg#first\"/>", null)]
    [InlineData("<g id=\"first\"/><foreignObject><a xmlns=\"http://www.w3.org/1999/xhtml\" href=\"#first\">a</a></foreignObject>", null)]
    [InlineData("<animate id=\"a-1.b\" attributeName=\"x\"/><animate attributeName=\"x\" begin=\"a\\-1\\.b.end\"/>", null)]
    // The scripts and the style sheets can read the identifiers
    [InlineData("<g id=\"first\"/><script>a</script>", null)]
    [InlineData("<g id=\"first\"/><g onclick=\"a()\"/>", null)]
    [InlineData("<style>[id^=f]{fill:red}</style><g id=\"first\"/>", null)]
    // The scripts of a removed subtree are not written
    [InlineData("<metadata><g onclick=\"a()\"/></metadata><g id=\"first\"/><use href=\"#first\"/>", "<g id=\"a\"/><use href=\"#a\"/>")]
    [InlineData("<metadata><g id=\"b\"><metadata onclick=\"url(#b)\"/></g></metadata><path d=\"M0 0H1\"/>", "<path d=\"M0 0H1\"/>")]
    // The elements that have no identifier anymore are removed, and their redundant attributes too
    [InlineData("<g id=\"first\"/><g fill=\"red\"><path id=\"second\" d=\"M0 0H1\" fill=\"red\"/></g>", "<g fill=\"red\"><path d=\"M0 0H1\"/></g>")]
    // The only reference to an identifier is in an attribute that is removed
    [InlineData("<linearGradient id=\"first\"/><path d=\"M0 0H1\" clip-path=\"url(#first)\" style=\"clip-path:none\"/>", "<linearGradient/><path d=\"M0 0H1\" style=\"clip-path:none\"/>")]
    [InlineData("<g fill=\"blue\"><g id=\"first\"><path d=\"M0 0H1\" fill=\"url(#second)\" style=\"fill:red\"/></g></g><clipPath id=\"second\"/><use href=\"#third\"/><g id=\"third\"/>", "<g fill=\"blue\"><g><path d=\"M0 0H1\" style=\"fill:red\"/></g></g><clipPath/><use href=\"#a\"/><g id=\"a\"/>")]
    public void Minify_ShortenIdentifiers(string content, string? expected)
    {
        var formatter = new SvgMinifyFormatter { ShortenIdentifiers = true };
        Assert.Equal($"<svg {Ns}>{expected ?? content}</svg>", Minify($"<svg {Ns}>{content}</svg>", formatter));
        Assert.Equal($"<svg {Ns}>{expected ?? content}</svg>", Minify($"<svg {Ns}>{expected ?? content}</svg>", formatter));
    }

    [Fact]
    public void Minify_ShortenIdentifiers_Element()
    {
        // The identifiers that the rest of the document uses are kept, and the new ones are not the ones of other elements
        var document = Parse($"<svg {Ns}><g><g id=\"first\"/><g id=\"second\"/><use href=\"#first\"/><use href=\"#second\"/></g><g id=\"a\"/><use href=\"#second\"/></svg>");
        Assert.Equal($"<g {Ns}><g id=\"b\"/><g id=\"second\"/><use href=\"#b\"/><use href=\"#second\"/></g>", document.DocumentElement!.FirstElementChild!.ToXml(new SvgMinifyFormatter { ShortenIdentifiers = true }));
    }

    [Fact]
    public void Minify_ShortenIdentifiers_ManyIdentifiers()
    {
        var svg = new System.Text.StringBuilder($"<svg {Ns}>");
        for (var i = 0; i < 4000; i++)
        {
            svg.Append(System.Globalization.CultureInfo.InvariantCulture, $"<g id=\"element{i}\"/><use href=\"#element{i}\"/>");
        }

        var formatter = new SvgMinifyFormatter { ShortenIdentifiers = true };
        var minified = Minify(svg.Append("</svg>").ToString(), formatter);
        var ids = Parse(minified).DocumentElement!.GetElementsByTagName("g").Select(element => element.Id).ToList();
        Assert.Equal(4000, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["a", "b", "Z", "aa", "ba", "Za", "ab"], [ids[0], ids[1], ids[51], ids[52], ids[53], ids[103], ids[104]]);
        Assert.Equal(3, ids.Max(id => id.Length));
        Assert.Equal(minified, Minify(minified, formatter));
    }

    [Fact]
    public void Minify_RemoveTitlesAndDescriptions()
    {
        const string Svg = $"<svg {Ns}><title>a</title><desc>b</desc><g><title>c</title></g><path d=\"M0 0H1\"><title>d</title></path></svg>";
        Assert.Equal(Svg, Minify(Svg));
        Assert.Equal($"<svg {Ns}><desc>b</desc><path d=\"M0 0H1\"/></svg>", Minify(Svg, new SvgMinifyFormatter { RemoveTitles = true }));
        Assert.Equal($"<svg {Ns}><title>a</title><g><title>c</title></g><path d=\"M0 0H1\"><title>d</title></path></svg>", Minify(Svg, new SvgMinifyFormatter { RemoveDescriptions = true }));

        // The references resolve to the first element that has the identifier
        const string DuplicateIdentifierSvg = $"<svg {Ns}><title id=\"a\">a</title><path id=\"a\" d=\"M0 0H1\"/><use href=\"#a\"/></svg>";
        Assert.Equal(DuplicateIdentifierSvg, Minify(DuplicateIdentifierSvg, new SvgMinifyFormatter { RemoveTitles = true }));
        Assert.Equal($"<svg {Ns}><path d=\"M0 0H1\"/></svg>", Minify($"<svg {Ns}><title id=\"a\">a</title><path id=\"a\" d=\"M0 0H1\"/></svg>", new SvgMinifyFormatter { RemoveTitles = true, ShortenIdentifiers = true }));

        const string StructuralSvg = $"<svg {Ns}><style>:first-child{{fill:red}}</style><title>a</title></svg>";
        Assert.Equal(StructuralSvg, Minify(StructuralSvg, new SvgMinifyFormatter { RemoveTitles = true }));
    }

    [Fact]
    public void MinifyLossy_Documentation()
    {
        #region WebPlatform_MinifySvgLossy
        var document = new DomParser().ParseFromString("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <title>Menu</title>
              <linearGradient id="background-gradient"><stop stop-color="#336699"/></linearGradient>
              <circle id="background" cx="12" cy="12" r="11.98765" fill="url(#background-gradient)"/>
              <rect x="6" y="7" width="12.0001" height="2"/>
              <rect x="6" y="11" width="12.0001" height="2"/>
              <rect x="6" y="15" width="12.0001" height="2"/>
            </svg>
            """, DomParserSupportedType.ImageSvgXml);

        var formatter = new SvgMinifyFormatter
        {
            Precision = 2,
            TransformPrecision = 5,
            ConvertShapesToPaths = true,
            MergePaths = true,
            ShortenIdentifiers = true,
            RemoveTitles = true,
            RemoveDescriptions = true,
        };

        var minified = document.ToXml(formatter);
        Assert.Equal("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><linearGradient id="a"><stop stop-color="#369"/></linearGradient><circle cx="12" cy="12" r="11.99" fill="url(#a)"/><path d="M6 7h12v2H6zm0 4h12v2H6zm0 4h12v2H6z"/></svg>""", minified);
        #endregion
    }

    [Fact]
    public void Minify_StyleFormatters()
    {
        const string Svg = $"<svg {Ns}><style>\n  .a {{ fill : #ff0000 ; }}\n</style><rect class=\"a\" width=\"1\" height=\"1\" style=\"stroke : blue ; stroke-width : 2px\"/></svg>";
        var formatter = new SvgMinifyFormatter
        {
            StyleElementFormatter = new CssMinifyFormatter(),
            StyleAttributeFormatter = new CssMinifyFormatter(),
        };

        Assert.Equal($"<svg {Ns}><style>.a{{fill:#f00}}</style><rect class=\"a\" width=\"1\" height=\"1\" style=\"stroke:blue;stroke-width:2px\"/></svg>", Minify(Svg, formatter));
    }

    [Fact]
    public void Minify_Element()
    {
        var document = Parse($"<svg {Ns}><g id=\"a\">\n  <rect width=\"1.0\" height=\"1\"/>\n</g></svg>");
        Assert.Equal($"<g {Ns} id=\"a\"><rect width=\"1\" height=\"1\"/></g>", document.GetElementById("a")!.ToXml(new SvgMinifyFormatter()));
    }

    [Fact]
    public void Minify_Element_KeepsInheritedAttributesOfAncestorsThatAreNotWritten()
    {
        var document = Parse($"<svg {Ns} fill=\"red\"><g><rect width=\"10\" height=\"10\" fill=\"red\"/></g><g fill=\"red\"><rect width=\"10\" height=\"10\" fill=\"red\"/></g></svg>");
        var groups = document.DocumentElement!.Children;

        Assert.Equal($"<svg {Ns} fill=\"red\"><g><rect width=\"10\" height=\"10\"/></g><g><rect width=\"10\" height=\"10\"/></g></svg>", document.ToXml(new SvgMinifyFormatter()));
        Assert.Equal($"<g {Ns}><rect width=\"10\" height=\"10\" fill=\"red\"/></g>", groups[0].ToXml(new SvgMinifyFormatter()));
        Assert.Equal($"<g {Ns} fill=\"red\"><rect width=\"10\" height=\"10\"/></g>", groups[1].ToXml(new SvgMinifyFormatter()));
    }

    [Fact]
    public void Minify_DetachedElement()
    {
        var document = Parse($"<svg {Ns}><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\"/></path></svg>");
        var svg = document.DocumentElement!;
        svg.Remove();

        Assert.Equal($"<svg {Ns}><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\"/></path></svg>", svg.ToXml(new SvgMinifyFormatter()));
    }

    [Theory]
    [InlineData("<r xmlns:p=\"u1\"><c xmlns=\"u1\" xmlns:p=\"u2\"><p:d/><e/></c></r>")]
    [InlineData("<r xmlns:p=\"u1\"><c xmlns:p=\"u2\"><p:d xmlns:p=\"u1\" p:a=\"1\"/></c></r>")]
    [InlineData("<r xmlns:p=\"u1\" xmlns:q=\"u1\"><c xmlns:q=\"u2\"><p:d q:a=\"1\"/></c></r>")]
    public void ToXml_PrefixBoundToAnotherNamespace(string xml)
    {
        // The prefix that a descendant binds to another namespace is not used for the names of the namespace of the ancestor
        Assert.Equal(xml, new DomParser().ParseFromString(xml, DomParserSupportedType.ApplicationXml).ToXml());
    }

    [Theory]
    [InlineData("<root xmlns=\"urn:a\"><a:b xmlns:a=\"urn:b\" a:c=\"&quot;&lt;\"/><!--x--><?pi data?>text &amp; <![CDATA[<cdata>]]></root>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><use xlink:href=\"#a\"/></svg>")]
    public void XmlFormatter_Default_MatchesXmlSerializer(string xml)
    {
        var document = new DomParser().ParseFromString(xml, DomParserSupportedType.ApplicationXml);
        Assert.Equal(new XmlSerializer().SerializeToString(document), document.ToXml());
        Assert.Equal(new XmlSerializer().SerializeToString(document), document.ToXml(XmlFormatter.Default));
    }

    [Fact(DisableParallelization = true)]
    public void Minify_NestedGroupsWithThePresentationAttributeOfTheirParent_TakesALinearTime()
    {
        const int Count = 16_000;
        var document = Parse($"<svg {Ns}>" + string.Concat(Enumerable.Repeat("<g fill=\"red\" stroke=\"none\"><rect width=\"1\"/>", Count)) + string.Concat(Enumerable.Repeat("</g>", Count)) + "</svg>");
        var result = CpuTimeBudget.Run("Minifying nested groups", TimeSpan.FromSeconds(6), () => document.ToXml(new SvgMinifyFormatter()));
        Assert.Equal(1, result.Split("fill=").Length - 1);
    }

    [Theory]
    [InlineData("<g fill=\"red\"><g fill=\"red\"><path fill=\"red\" d=\"M0 0\"/></g></g>", 1)]
    [InlineData("<g fill=\"red\"><g fill=\"blue\"><path fill=\"red\" d=\"M0 0\"/></g></g>", 3)]
    [InlineData("<g fill=\"red\"><g fill=\"red\"><g fill=\"blue\"><path fill=\"blue\" d=\"M0 0\"/></g></g></g>", 2)]
    [InlineData("<g fill=\"red\"><g fill=\"inherit\"><path fill=\"red\" d=\"M0 0\"/></g></g>", 1)]
    [InlineData("<g fill=\"red\"><g fill=\"red\" id=\"a\"><path fill=\"red\" d=\"M0 0\"/></g></g>", 2)]
    [InlineData("<style fill=\"red\" opacity=\"1\">a{}<g fill=\"red\" opacity=\"1\"/></style>", 1)]
    public void Minify_InheritedValueOfARemovedAttribute(string content, int expectedCount)
    {
        Assert.Equal(expectedCount, Minify($"<svg {Ns}>{content}</svg>").Split("fill=").Length - 1);
    }
}
