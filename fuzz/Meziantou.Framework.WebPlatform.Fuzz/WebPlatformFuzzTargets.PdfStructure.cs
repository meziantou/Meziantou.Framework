using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the structure of the documents printed to PDF: each character of the input opens an element (a part of a
/// table, of a list or of a ruby, an element with a role), closes one, or adds a text. Whatever the nesting of the elements,
/// the parts of a structure are in the element they need, and all the content is tagged or an artifact.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int PdfStructureMaxLength = 64;

    // (the elements are created by the DOM methods: the HTML parser would move the parts of a table)
    private static readonly (string Name, string? Attribute, string? Value)[] PdfStructureElements =
    [
        ("table", null, null), ("thead", null, null), ("tbody", null, null), ("tr", null, null), ("th", null, null), ("td", null, null),
        ("ul", null, null), ("li", null, null), ("ruby", null, null), ("rt", null, null), ("p", null, null), ("span", null, null),
        ("table", "role", "none"), ("td", "aria-hidden", "true"), ("tr", "style", "display: none"), ("ul", "role", "presentation"),
        ("div", "role", "table"), ("div", "role", "rowgroup"), ("div", "role", "row"), ("div", "role", "cell"), ("div", "role", "rowheader"),
        ("div", "role", "list"), ("div", "role", "listitem"), ("div", "role", "heading"), ("div", "role", "img"), ("div", "style", "opacity: 0.5"),
    ];

    private static string[] PdfStructureTokens => [.. Enumerable.Range(0, 26).Select(static i => ((char)('a' + i)).ToString()), ")", "."];

    [FuzzTarget("webplatform-pdf-structure")]
    [FuzzSeedSource(nameof(GetPdfStructureSeeds))]
    [FuzzDictionary(nameof(PdfStructureTokens))]
    public static void PdfStructure(string input)
    {
        if (input.Length > PdfStructureMaxLength)
        {
            input = input[..PdfStructureMaxLength];
        }

        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>@page { size: 300px 200px }</style><body>");
        var body = document.Body!;
        Element parent = body;
        foreach (var c in input)
        {
            if (c == ')')
            {
                parent = ReferenceEquals(parent, body) ? parent : parent.ParentElement!;
            }
            else if (c is >= 'a' and <= 'z')
            {
                var (name, attribute, value) = PdfStructureElements[c - 'a'];
                var element = document.CreateElement(name);
                if (attribute is not null)
                {
                    element.SetAttribute(attribute, value!);
                }

                parent.AppendChild(element);
                parent = element;
            }
            else
            {
                parent.AppendChild(document.CreateTextNode("x "));
            }
        }

        var pdf = PdfDocument.Open(context.PrintToPdf().ToByteArray());
        foreach (var issue in PdfAccessibilityInspector.Inspect(pdf).Issues)
        {
            FuzzAssert.True(issue.Kind != PdfAccessibilityIssueKind.UntaggedContent, $"A content is not tagged: {body.InnerHtml}");
        }

        foreach (var root in pdf.StructureTree.Elements)
        {
            Check(root);
        }

        void Check(PdfStructureElement element)
        {
            foreach (var child in element.Children)
            {
                var isValid = child.Type switch
                {
                    "THead" or "TBody" or "TFoot" => element.Type == "Table",
                    "TR" => element.Type is "Table" or "THead" or "TBody" or "TFoot",
                    "TH" or "TD" => element.Type == "TR",
                    "LI" => element.Type == "L",
                    "LBody" => element.Type == "LI",
                    "RB" or "RT" => element.Type == "Ruby",
                    _ => true,
                };
                FuzzAssert.True(isValid, $"{child.Type} in {element.Type}: {body.InnerHtml}");
                Check(child);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfStructureSeeds()
    {
        string[] values =
        [
            // Tables with empty and hidden cells, a hidden row, a presentational table with a table in it
            "abde)e.))d)cd.e.)f)))cdf.)n.)))of)",
            "mcdf.)f)))acdf.)))",

            // The roles of a table and of a list, at their place and elsewhere
            "qrst.)u.)))st)t.))t.)s.)",
            "vlw.)))w.)pw.))gh.)p.))h.)",

            // A ruby with two annotations, an image with a heading, a translucent group
            "k.i.j.).l.)j.)).)",
            "yx.).)zx.)ad.f.",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("pdf-structure-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
