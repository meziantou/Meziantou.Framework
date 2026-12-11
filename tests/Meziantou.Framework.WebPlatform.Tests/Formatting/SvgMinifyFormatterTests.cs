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
    [InlineData("<root xmlns=\"urn:a\"><a:b xmlns:a=\"urn:b\" a:c=\"&quot;&lt;\"/><!--x--><?pi data?>text &amp; <![CDATA[<cdata>]]></root>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><use xlink:href=\"#a\"/></svg>")]
    public void XmlFormatter_Default_MatchesXmlSerializer(string xml)
    {
        var document = new DomParser().ParseFromString(xml, DomParserSupportedType.ApplicationXml);
        Assert.Equal(new XmlSerializer().SerializeToString(document), document.ToXml());
        Assert.Equal(new XmlSerializer().SerializeToString(document), document.ToXml(XmlFormatter.Default));
    }
}
