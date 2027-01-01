using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;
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

    // (the elements of the upper case letters)
    private static readonly (string Name, string? Attribute, string? Value)[] PdfStructureOtherElements =
    [
        ("td", "rowspan", "3"), ("td", "colspan", "3"), ("th", "rowspan", "0"), ("td", "colspan", "1001"), ("a", "href", "https://example.org/"),
        ("div", "style", "filter: grayscale(1)"), ("div", "style", "transform: rotateY(20deg)"), ("p", "style", "-webkit-text-stroke: 1px red; text-shadow: 1px 1px red"),
        ("p", "style", "color: transparent; background: linear-gradient(red, blue); background-clip: text"), ("iframe", "srcdoc", "<h1>Title</h1><a href=#b>x</a><p id=b>y</p>"),
        ("span", "lang", "fr"), ("p", "class", "alternate"), ("ul", "class", "alternate"), ("tr", "class", "decorative"), ("canvas", null, null),
        ("span", "aria-hidden", "true"),
    ];

    private static string[] PdfStructureTokens => [.. Enumerable.Range(0, 26).Select(static i => ((char)('a' + i)).ToString()), .. Enumerable.Range(0, 16).Select(static i => ((char)('A' + i)).ToString()), ")", "."];

    /// <summary>
    /// The table of the nodes of a printed document finds and lists the same entries as a dictionary. Each byte of the input
    /// is a number of keys to add, then the position of a key to look up.
    /// </summary>
    [FuzzTarget("webplatform-pdf-reference-table", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetReferenceTableSeeds))]
    internal static void PdfReferenceTable(ReadOnlySpan<byte> data)
    {
        var table = new ReferenceTable<object, ReferenceTableEntry>();
        var expected = new Dictionary<object, ReferenceTableEntry>(ReferenceEqualityComparer.Instance);
        var keys = new List<object>();
        foreach (var value in data)
        {
            for (var i = 0; i < value * 8; i++)
            {
                // (the keys are equal: only their references are different)
                object key = new string('k', 1);
                FuzzAssert.True(table.Find(key) is null, "An unknown key has an entry");
                var entry = new ReferenceTableEntry(key);
                table.Add(entry);
                expected.Add(key, entry);
                keys.Add(key);
            }

            if (keys.Count > 0)
            {
                var key = keys[value * 31 % keys.Count];
                FuzzAssert.True(ReferenceEquals(expected[key], table.Find(key)), "A key has another entry");
            }
        }

        FuzzAssert.Equal(expected.Count, table.Count, "The table has another number of entries");
        var index = 0;
        for (var entry = table.First; entry is not null; entry = entry.NextAdded)
        {
            FuzzAssert.True(ReferenceEquals(keys[index], entry.Key) && ReferenceEquals(entry, table.Find(entry.Key)), "The entries are not in the order they were added");
            index++;
        }

        FuzzAssert.Equal(keys.Count, index, "An entry is missing");
    }

    private sealed class ReferenceTableEntry(object key) : ReferenceTable<object, ReferenceTableEntry>.Entry(key);

    private static IEnumerable<(string Name, byte[] Data)> GetReferenceTableSeeds()
    {
        yield return ("small", [1, 0, 1]);
        yield return ("blocks", [255, 255, 255, 1]);
        yield return ("grow", [2, 3, 4, 5, 60]);
    }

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
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>@page { size: 300px 200px; @top-left { content: 'header' } } .alternate::before, .alternate::after { content: '!' / 'Warning' } .decorative::before { content: '!' / '' }</style><body>");
        var body = document.Body!;
        Element parent = body;
        var elementCount = 0;
        foreach (var c in input)
        {
            if (c == ')')
            {
                parent = ReferenceEquals(parent, body) ? parent : parent.ParentElement!;
            }
            else if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'P'))
            {
                var (name, attribute, value) = c >= 'a' ? PdfStructureElements[c - 'a'] : PdfStructureOtherElements[c - 'A'];
                var element = document.CreateElement(name);
                if (attribute is not null)
                {
                    element.SetAttribute(attribute, value!);
                }

                element.SetAttribute("id", elementCount.ToString(CultureInfo.InvariantCulture));
                elementCount++;
                parent.AppendChild(element);
                parent = element;
            }
            else
            {
                parent.AppendChild(document.CreateTextNode("x "));
            }
        }

        // Each element has a place in the PDF document, unless nothing is painted after it: the ids are in the order of the document
        var anchors = new List<int>();
        var printed = context.PrintToPdf(options: new PdfPrintOptions { AnchorCallback = (name, destination) => anchors.Add(int.Parse(name, CultureInfo.InvariantCulture)) });
        FuzzAssert.True(anchors.SequenceEqual(Enumerable.Range(0, anchors.Count)), $"The place of an element is missing: {string.Join(' ', anchors)} in {body.InnerHtml}");

        var pdf = PdfDocument.Open(printed.ToByteArray());
        var linkCount = 0;
        foreach (var issue in PdfAccessibilityInspector.Inspect(pdf).Issues)
        {
            FuzzAssert.True(issue.Kind != PdfAccessibilityIssueKind.UntaggedAnnotation, $"An annotation is not tagged: {body.InnerHtml}");
            FuzzAssert.True(issue.Kind != PdfAccessibilityIssueKind.UntaggedContent, $"A content is not tagged: {body.InnerHtml}");
        }

        foreach (var root in pdf.StructureTree.Elements)
        {
            Check(root);
        }

        // (each link annotation is in the structure element of its link, also in hidden content)
        FuzzAssert.True(linkCount == pdf.Pages.Sum(page => page.Annotations.OfType<PdfLinkAnnotation>().Count()), $"A link annotation is not in a link: {body.InnerHtml}");

        // The rows of a table have the same number of columns, and its cells do not overlap
        void CheckTable(PdfStructureElement table)
        {
            var covered = new List<int>();
            int? columnCount = null;
            foreach (var row in table.Children.SelectMany(child => child.Type == "TR" ? [child] : child.Children.Where(grandchild => grandchild.Type == "TR")))
            {
                var column = 0;
                foreach (var cell in row.Children)
                {
                    while (column < covered.Count && covered[column] > 0)
                    {
                        column++;
                    }

                    for (var end = column + GetSpan(cell, "ColSpan"); column < end; column++)
                    {
                        if (column == covered.Count)
                        {
                            covered.Add(0);
                        }

                        FuzzAssert.True(covered[column] == 0, $"The cells of a table overlap: {body.InnerHtml}");
                        covered[column] = GetSpan(cell, "RowSpan");
                    }
                }

                var count = covered.Count(value => value > 0);
                columnCount ??= count;
                FuzzAssert.True(columnCount == count, $"A row has {count} columns instead of {columnCount}: {body.InnerHtml}");
                for (var i = 0; i < covered.Count; i++)
                {
                    covered[i]--;
                }
            }

            FuzzAssert.True(covered.TrueForAll(value => value <= 0), $"A cell goes past the last row: {body.InnerHtml}");
        }

        static int GetSpan(PdfStructureElement cell, string name) => cell.GetAttribute("Table", name) is PdfInteger value ? (int)value.Value : 1;

        // The number of annotations in the content of a structure element (object references, 14.7.5.3)
        static int CountAnnotations(PdfStructureElement element)
        {
            var name = new PdfName("K");
            if (element.Dictionary.Get<PdfArray>(name) is not { } kids)
                return IsObjectReference(element.Dictionary.GetResolved(name)) ? 1 : 0;

            return Enumerable.Range(0, kids.Count).Count(i => IsObjectReference(kids.GetResolved(i)));
        }

        static bool IsObjectReference(PdfObject? kid) => kid is PdfDictionary dictionary && dictionary.GetName(new PdfName("Type"))?.Value == "OBJR";

        void Check(PdfStructureElement element)
        {
            if (element.Type == "Link")
            {
                linkCount += CountAnnotations(element);
            }

            if (element.Type == "Table")
            {
                var groups = element.Children.Select(child => child.Type).Where(type => type is "THead" or "TBody" or "TFoot").ToArray();
                FuzzAssert.True(groups.Length == 0 || (groups.Contains("TBody") && groups.Count(type => type == "THead") <= 1 && groups.Count(type => type == "TFoot") <= 1), $"The groups of a table are {string.Join(' ', groups)}: {body.InnerHtml}");
                CheckTable(element);
            }

            // The decorative content and the headers of the pages are not read, and the other alternative texts are not empty
            FuzzAssert.True(element.AlternateDescription is not "", $"An alternate text is empty: {body.InnerHtml}");
            foreach (var child in element.Children)
            {
                var isValid = child.Type switch
                {
                    "THead" or "TBody" or "TFoot" => element.Type == "Table",
                    "TR" => element.Type is "Table" or "THead" or "TBody" or "TFoot",
                    "TH" or "TD" => element.Type == "TR",
                    "LI" => element.Type == "L",
                    "LBody" => element.Type == "LI",
                    "Caption" when element.Type == "Table" => true,
                    "RB" or "RT" => element.Type == "Ruby",
                    _ => element.Type is not ("Table" or "THead" or "TBody" or "TFoot" or "TR" or "Ruby") && (element.Type != "L" || child.Type is "L" or "Caption"),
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

            // Spans that go past the table and rows of different lengths, links, rasterized scopes, gradient text, a nested document
            "ade.)e.)e.))df.))dB.)A.))dD.)))",
            "adC.)f.))df.)f.)))",
            "FkE.).)yx.))GI.)H.))J)J",

            // Languages, alternative texts of generated content in a paragraph, a list and a row, the fallback content of a canvas
            "LK.K.))",
            "Mh.))M.)adNf.))df.)))Ok.)",
            "FL.K.)E.)))",

            // Links in hidden content, in a paragraph, a row and a list, and hidden content in a link
            "kPE.)E.)).)",
            "adPE.))nE.)).))gPE.)))",
            "EP.))E.P.))",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("pdf-structure-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
