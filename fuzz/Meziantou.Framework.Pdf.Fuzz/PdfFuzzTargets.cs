using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Parsing;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// The form data readers (FDF and XFDF) only throw <see cref="PdfException"/>, and what they read is written back to a
/// fixed point: written, read and written again, the data gives the same file. The tools that rewrite documents keep
/// them: the writer is deterministic (<see cref="PdfRoundTripValidator"/>), and the optimizer and the sanitizer give files
/// that can be read back with the same pages.
/// </summary>
public static partial class PdfFuzzTargets
{
    private static readonly PdfReadOptions ReadOptions = new()
    {
        MaxDecodedStreamLength = 4 * 1024 * 1024,
        MaxNestingDepth = 64,
    };

    private static readonly string[] FdfTokens =
    [
        "%FDF-1.2", "%PDF-1.7", "%%EOF", "obj", "endobj", "trailer", "xref", "startxref", "<<", ">>", "[", "]", "(", ")", "<", ">", "R", "1 0 R", "1 0 obj",
        "/Root", "/FDF", "/Fields", "/Kids", "/T", "/V", "/F", "/UF", "/Type", "/Filespec", "/Off", "/Yes", "<FEFF", "null", "true", "\\(", "\\)", "\\\\", "#20",
    ];

    private static readonly string[] XfdfTokens =
    [
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "<xfdf xmlns=\"http://ns.adobe.com/xfdf/\" xml:space=\"preserve\">", "</xfdf>", "<fields>", "</fields>",
        "<field name=\"", "\">", "</field>", "<value>", "</value>", "<value/>", "<f href=\"", "\"/>", "<annots/>", "<value-richtext>", "&amp;", "&lt;", "&#x1;", "<!DOCTYPE",
        "<![CDATA[", "]]>", ".",
    ];

    private static readonly string[] PdfTokens =
    [
        "%PDF-1.7", "%%EOF", "obj", "endobj", "stream", "endstream", "xref", "trailer", "startxref", "<<", ">>", "[", "]", "R", "null",
        "/Type", "/Catalog", "/Pages", "/Page", "/Kids", "/Count", "/Parent", "/MediaBox", "/CropBox", "/Resources", "/Contents", "/Font", "/XObject",
        "/Outlines", "/First", "/Info", "/Metadata", "/Names", "/JavaScript", "/OpenAction", "/AA", "/AcroForm", "/XFA", "/Annots", "/Thumb",
        "/OCProperties", "/OC", "/OCGs", "/D", "/OFF", "/BDC", "/EMC", "/Length", "/Filter", "/FlateDecode",
    ];

    private static readonly string[] OptimizerTokens =
    [
        .. PdfTokens,
        "/S /JavaScript", "/JS (app.alert\\(1\\))", "/S /Rendition", "/S /Named /N /NextPage", "/A", "/Next", "/PresSteps", "/NavNode", "/NA", "/PA", "/Prev",
        "/Templates", "/Template", "/3DD", "/3D", "/OnInstantiate", "/RichMedia", "/RichMediaSettings", "/Activation", "/Scripts", "/Fields", "/CO", "/Title",
        "/AA", "/OpenAction", "/EF", "/Filespec", "/EmbeddedFile", "/AF", "/URI", "/Base", "stream\n\nendstream",
    ];

    private static readonly string[] PdfAConversionTokens =
    [
        .. PdfTokens,
        "/Group", "/S /Transparency", "/SMask", "/BM", "/Normal", "/Multiply", "/ca", "/CA", "/BitsPerComponent 16", "/Width", "/Height",
        "/OCMD", "/P /AllOff", "/BaseState", "/ON", "/EmbeddedFiles", "/EF", "/Filespec", "/FileAttachment", "/Requirements", "/PresSteps",
        "/CIDSet", "/CharSet", "/Version", "/ICCBased", "/JPXDecode", "/LZWDecode",
    ];

    private static readonly string[] OptimizerRenderingTokens =
    [
        .. PdfTokens,
        "/ExtGState", "/gs", "/SMask", "/S /Luminosity", "/S /Alpha", "/G", "/Group", "/S /Transparency", "/Pattern", "/PatternType 1", "/scn", "/Properties", "/OCG", "/OCMD", "/VE", "/Not", "/And", "/Or",
        "/P /AllOn", "/P /AllOff", "/BaseState", "/ON", "/AS", "/Event /View", "/Usage", "/ViewState", "/Intent", "/Type3", "/CharProcs", "/Encoding", "/Differences", "/AP", "/N", "/Subtype /Form", "/Do", "BDC", "EMC", "BI", "ID", "EI",
    ];

    private static readonly string[] RemovePagesTokens =
    [
        .. PdfTokens,
        "/Threads", "/B", "/V", "/N", "/T", "/P", "/F", "/Next", "/A", "/S /GoTo", "/S /URI", "/Dest", "/Dests", "/StructTreeRoot", "/StructElem", "/K", "/Pg", "/MCR", "/MCID", "/OBJR", "/Obj", "/ParentTree", "/Nums", "/StructParents", "/Annot", "/Widget", "/Fields",
    ];

    private static readonly string[] NormalizerTokens =
    [
        .. PdfTokens,
        "/ID", "/Info", "/CreationDate", "/ModDate", "/LastModified", "/M", "(D:20260101000000Z)", "/Producer", "/Type /Metadata", "/Subtype /XML", "/Type /Annot", "/Rect", "/Params", "/EmbeddedFile",
        "/BaseFont", "/FontName", "/ABCDEF+Custom", "/AAAAAA+Custom", "/FontDescriptor", "/Sig",
    ];

    private static readonly string[] NormalizerXmpTokens =
    [
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"1\">", "</x:xmpmeta>", "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">", "</rdf:RDF>", "<rdf:Description rdf:about=\"uuid:1\">", "</rdf:Description>",
        " xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"", " xmlns:xmpMM=\"http://ns.adobe.com/xap/1.0/mm/\"", " xmlns:stEvt=\"http://ns.adobe.com/xap/1.0/sType/ResourceEvent#\"", " xmlns=\"\"", " xml:space=\"preserve\"",
        "<xmp:CreateDate>", "</xmp:CreateDate>", " xmp:ModifyDate=\"2026\"", "<xmpMM:InstanceID/>", " stEvt:when=\"2026\"", "<rdf:Seq>", "</rdf:Seq>", "<rdf:li>", "</rdf:li>", "<![CDATA[", "]]>", "<?a b?>", "<!-- -->", "&#13;", "&#10;", "&lt;", "\r\n",
    ];

    private static readonly string[] AppearanceTokens =
    [
        "<body>", "</body>", "<p>", "</p>", "<b>", "</b>", "<i>", "</i>", "<span style=\"", "</span>", "<br/>", "<div>", "</div>",
        "font-size:", "font-weight:bold", "font-style:italic", "font-family:", "font:", "color:#", "color:rgb(", "text-align:center", "text-align:right",
        "pt", "px", ";", "Times", "Courier", "serif", "monospace", "&amp;", "<![CDATA[", "<?xml version=\"1.0\"?>",
        "None", "Square", "Circle", "Diamond", "OpenArrow", "ClosedArrow", "Butt", "ROpenArrow", "RClosedArrow", "Slash",
    ];

    private static readonly string[] LineEndings = ["None", "Square", "Circle", "Diamond", "OpenArrow", "ClosedArrow", "Butt", "ROpenArrow", "RClosedArrow", "Slash"];

    private static readonly string[] FlowLayoutTokens = ["\n", "# ", "## ", "- ", "|", "---", " ", "W", "tion", "ation", "\u00AD", "\n@", "\n!", "|@", "|!"];

    // A media box can be thousands of inches wide: the limit of the image rejects the pages larger than 2000 x 2000 pixels at 18 dpi,
    // as the renderer would spend most of the time of an input painting their background
    private static readonly Rendering.PdfRenderOptions RenderOptions = new()
    {
        Dpi = 18,
        MaxOperations = 200_000,
        UseSystemFonts = false,
        Configuration = new Imaging.ImageConfiguration { Limits = new Imaging.ImageResourceLimits { MaxFramePixels = 4_000_000 } },
    };

    private static readonly string[] EndOfFileTokens = ["startxref", "%%EOF", "stream", "endstream", "endobj", "%", "(", ")", "\\", "<", "<<", ">", ">>", "/", "[", "]", "{", "}", "\r", "\n", " ", "0", "12", "+1", "1.5"];

    private static readonly string[] HeaderFooterTokens = ["{page}", "{pages}", "{label}", "{date}", "{bates}", "{{", "}}", "{", "}", "Page ", " of "];

    private static readonly string[] WatermarkTokens = ["DRAFT", "CONFIDENTIAL", "COPY", "TOP SECRET", " ", "€", "é", "Ā", "中", "\0", "\t", "\n", "W"];

    private static readonly string[] FormScriptTokens =
    [
        "event.value", "event.rc = false;", "event.target", "event.source", "this.getField(\"A\")", "this.getField(\"B\").value", ".value = ", ".valueAsString",
        "AFSimple_Calculate(\"SUM\", \"A, B\");", "AFNumber_Format(2, 0, 0, 0, \"$\", true);", "AFNumber_Keystroke(2, 0, 0, 0, \"\", true);", "AFPercent_Format(1, 0);",
        "AFDate_FormatEx(\"yyyy-mm-dd\");", "AFDate_KeystrokeEx(\"mm/dd/yyyy\");", "AFTime_Format(1);", "AFSpecial_Format(2);", "AFRange_Validate(true, 0, true, 10);",
        "util.printf(\"%,0.2f\", 1)", "util.printd(\"mmmm d\", new Date())", "util.scand(\"yyyy\", \"2026\")", "app.alert(\"x\")", "app.launchURL(\"u\")", "this.submitForm()",
        "this.getField(\"Check\").checkThisBox(0, true);", ".isBoxChecked(0)", "this.getField(\"Radio\").checkThisBox(1);", "this.getField(\"Group\").getArray()", "this.getField(\"Combo\").value", "this.getField(\"List\")", "\"Group.X\"",
        "AFSimple_Calculate(\"AVG\", new Array(\"Group\"));", "AFSpecial_KeystrokeEx(\"AA99\");", "util.printd(0, new Date())",
        "while (true) {}", "function f() { f(); } f();", "new Array(1e9)", "throw 1;", "\u0000", "\n",
    ];

    private static readonly string[] ContentStreamTokens =
    [
        "BT", "ET", "Tf", "Td", "TD", "Tm", "T*", "Tj", "TJ", "'", "\"", "Tc", "Tw", "Tz", "TL", "Ts", "Tr", "cm", "q", "Q", "Do", "BDC", "BMC", "EMC", "BI", "ID", "EI",
        "re", "m", "l", "c", "f", "S", "rg", "RG", "k", "cs", "scn", "sh", "gs", "d", "true", "false", "null", "endobj", "stream", "obj", "R",
        "[", "]", "<<", ">>", "(", ")", "<", ">", "{", "}", "/", "%", "\\", "\\(", "\\101", "#20", "/F1", "/ActualText", "/L", "-", ".", "0.5", "-1e3", "\r\n",
    ];

    // Rows of bilevel pixels: white, black, alternating, and strokes
    private static readonly byte[][] Jbig2Tokens = FuzzDictionary.Binary("\0", "\0\0\0\0", "\u00FF", "\u00FF\u00FF", "\u00AA", "\u0055", "\u000F", "\u00F0", "\u0018");

    // The markers of JPEG and JPEG 2000, and the names of the boxes of a JPEG 2000 file
    // The headers of pdf-image-rgb-samples (8 bits, inverted, with a color key) and the sample values that end ranges
    private static readonly byte[][] ImageRgbSampleTokens = FuzzDictionary.Binary("\u0007", "\u000F", "\u0017", "'", "g", "\u0000", "ÿ", "\u0080", "\u007F", "\u0001", "\u000Fð");

    private static readonly byte[][] ImageTokens =
    FuzzDictionary.Binary([
        "\u00FF\u00D8", "\u00FF\u00D9", "\u00FF\u00C0", "\u00FF\u00C1", "\u00FF\u00C2", "\u00FF\u00C4", "\u00FF\u00DA", "\u00FF\u00DB", "\u00FF\u00EE", "Adobe", "JFIF",
        "\u00FF\u004F", "\u00FF\u0051", "\u00FF\u0052", "\u00FF\u005C", "\u00FF\u0090", "\u00FF\u0093", "jP  ", "ftyp", "jp2 ", "jp2h", "ihdr", "colr", "pclr", "cmap", "cdef", "jp2c",
    ]);

    private static readonly string[] CMapTokens =
    [
        "begincmap", "endcmap", "begincodespacerange", "endcodespacerange", "beginbfchar", "endbfchar", "beginbfrange", "endbfrange",
        "begincidchar", "endcidchar", "begincidrange", "endcidrange", "usecmap", "/Identity-H", "/Identity-V", "/UniGB-UCS2-H", "def", "begin", "end",
        "<00>", "<FF>", "<0000>", "<FFFF>", "<0041>", "<D83DDE00>", "<00000000>", "[", "]", "(", ")", "\\", "/", "1", "100", " ",
    ];

    // The length of the start of a text the font shapes that is wrapped by measuring the whole texts, with a hyphenator
    private const int MaxHyphenatedShapedTextLength = 128;

    // The bytes of the sizes and of the widths that are not in proportion to the byte
    private static readonly double[] TextWrappingSizes = [0, -10, 1e300, double.Epsilon, double.NaN, double.PositiveInfinity];
    private static readonly double[] TextWrappingWidths = [0, -10, 1e300, double.Epsilon, double.NaN, double.PositiveInfinity];

    private static readonly string[] TextWrappingTokens =
    [
        " ", "  ", "-", "\u00AD", "\u00A0", "\t", "\n", "\r\n", "\u200B", "\u2003", "\u3000", "\u0085", "\u2028", "\u2014", "\u20AC", "\u00E9", "longword", "xxxxxxxx", "(", ")", "/", "12", "\u03B1", "\u2714",
        "\u0628", "\u0644\u0627", "\u064E", "\u0301", "\u2060", "\u200D", "\u202E", "\uFB01", "AVATAR", "xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx",
    ];

    private static readonly string[] RedactionTokens =
    [
        "BT", "ET", "Tj", "TJ", "'", "\"", "Tc", "Tw", "Tz", "TL", "Ts", "Tr", "Tf", "Td", "TD", "Tm", "T*", "/F1", "/F2", "/F3", "/Im1", "/Fm1", "/Fm2", "/Fm3", "Do", "q", "Q", "cm", "re", "m", "l", "c", "h", "f", "S", "W", "n", "w", "M",
        "/Span", "BDC", "EMC", "BI", "ID", "EI", "sh", "/Sh1", "-6", "1000", "0", "(SECRET)", "[(S) 600 (E)]", "DP", "BX", "EX", "<< /V (SECRET) >>",
    ];

    // The standard fonts, then the embedded fonts
    private static readonly Lazy<PdfFont[]> TextWrappingFonts = new(() =>
    [
        .. Enum.GetValues<PdfStandardFont>().Select(PdfFont.GetStandardFont),
        LoadFont("NotoSans-Regular.subset.ttf"),
        LoadFont("NotoNaskhArabic-Regular.subset.ttf"),
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetFdfSeeds() => GetSeeds(".fdf");

    private static IEnumerable<(string Name, byte[] Data)> GetXfdfSeeds() => GetSeeds(".xfdf");

    private static readonly string[] InvisibleTextTokens = ["\u200D", "\uFE0F", "\uFEFF", "\uE000", "\U0001F468", "\U0001F1EB", "\u05D0"];

    private static readonly string[] PdfAOutputProfileTokens = ["acsp", "prtr", "mntr", "RGB ", "CMYK", "GRAY", "XYZ ", "Lab ", "A2B0", "kTRC"];

    /// <summary>
    /// The input is an FDF file. Reading it only throws <see cref="PdfException"/>; the data read is written to a fixed
    /// point (FDF and XFDF), and the XFDF it writes reads back with the same names.
    /// </summary>
    [FuzzTarget("pdf-fdf")]
    [FuzzSeedSource(nameof(GetFdfSeeds))]
    [FuzzDictionary(nameof(FdfTokens))]
    internal static void Fdf(ReadOnlySpan<byte> data)
    {
        PdfFormData formData;
        try
        {
            formData = PdfFormData.ParseFdf(data, ReadOptions);
        }
        catch (PdfException)
        {
            return;
        }

        CheckFixedPoint(formData);
    }

    /// <summary>
    /// The input is an XFDF document. Reading it only throws <see cref="InvalidPdfContentException"/>; the data read is
    /// written to a fixed point, and the XFDF written reads back as the same data.
    /// </summary>
    [FuzzTarget("pdf-xfdf")]
    [FuzzSeedSource(nameof(GetXfdfSeeds))]
    [FuzzDictionary(nameof(XfdfTokens))]
    internal static void Xfdf(string text)
    {
        PdfFormData formData;
        try
        {
            formData = PdfFormData.ParseXfdf(text);
        }
        catch (InvalidPdfContentException)
        {
            return;
        }

        CheckFixedPoint(formData);
    }

    /// <summary>
    /// The input is the <c>datasets</c> packet of an XFA form, in an array of packets or in one XDP stream (bit 0 of
    /// <paramref name="options"/>). Reading it only throws <see cref="InvalidPdfContentException"/>; the values of its
    /// nodes, found by their paths, are the text of the elements; a value set reads back (with the characters XML cannot
    /// hold replaced), changes no other value, and stays after a save of the document.
    /// </summary>
    [FuzzTarget("pdf-xfa-datasets", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetXfaDatasetsSeeds))]
    [FuzzDictionary(nameof(XfaTokens))]
    internal static void XfaDatasets(byte options, string text)
    {
        const string Value = " vé<&\"]]>\r\n\t\u0001\uD800 ";
        var singleStream = (options & 1) != 0;
        var document = new PdfDocument();
        var stream = new PdfStream();
        stream.SetData(Encoding.UTF8.GetBytes(singleStream ? "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + text + "</xdp:xdp>" : text));
        PdfObject xfaObject = singleStream ? document.Objects.Add(stream) : new PdfArray([PdfString.FromText("datasets"), document.Objects.Add(stream)]);
        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("XFA")] = xfaObject };
        var xfa = document.Form.Xfa;
        FuzzAssert.True(xfa is not null, "The XFA form is not found");

        System.Xml.Linq.XElement data;
        try
        {
            data = xfa.LoadData();
        }
        catch (InvalidPdfContentException)
        {
            return;
        }

        // The values of the leaves of the data, by their paths
        // (a node marked as a group or as null has no value)
        var leaves = new List<(string Path, string? Value, bool IsGroup)>();
        foreach (var element in data.Descendants())
        {
            if (leaves.Count >= 16)
                break;

            if (!element.HasElements && GetXfaPath(data, element) is { } path)
            {
                var isGroup = element.Attribute(XfaDataNamespace + "dataNode")?.Value is "dataGroup";
                var value = isGroup || element.Attribute(XsiNamespace + "nil")?.Value.Trim() is "true" or "1" ? null : element.Value;
                leaves.Add((path, value, isGroup));
                FuzzAssert.Equal(value, xfa.GetValue(path), $"The value of '{FuzzText.Escape(path)}' is not the text of its node");
            }
        }

        // A node of a name the data does not have is created
        var created = "fuzz";
        for (var i = 0; data.Elements().Any(element => element.Name.LocalName == created); i++)
        {
            created = string.Create(CultureInfo.InvariantCulture, $"fuzz{i}");
        }

        created = "$data." + created + ".created";
        var values = leaves.Where(leaf => !leaf.IsGroup).ToList();
        var changedPath = values.Count > 0 ? values[options % values.Count].Path : created;
        xfa.SetValue(changedPath, Value);
        xfa.SetValue(created, Value);
        CheckValues(xfa);
        CheckValues(PdfDocument.Open(document.ToByteArray()).Form.Xfa!);

        void CheckValues(PdfXfaForm form)
        {
            FuzzAssert.Equal(ToXmlText(Value), form.GetValue(changedPath), "The value set does not read back");
            FuzzAssert.Equal(ToXmlText(Value), form.GetValue(created), "The value of a created node does not read back");
            foreach (var (path, value, _) in leaves)
            {
                if (path != changedPath)
                {
                    FuzzAssert.Equal(value, form.GetValue(path), $"The value of '{FuzzText.Escape(path)}' changed");
                }
            }
        }
    }

    /// <summary>
    /// The input is the template and the <c>datasets</c> packet of an XFA form, and the fields of its interactive form, one
    /// per line (<c>T</c> text, <c>R</c> rich text, <c>C</c> check box, <c>L</c> multi-select list box, then the full name,
    /// <c>=</c> and the value), separated by form feeds; bit 0 of <paramref name="options"/> puts the packets in one XDP
    /// stream. The synchronization only throws <see cref="InvalidPdfContentException"/>; it reports each field once,
    /// written or skipped, leaves the template unchanged, writes the value of the last field written, and its data stays
    /// after a save of the document.
    /// </summary>
    [FuzzTarget("pdf-xfa-synchronization", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetXfaSynchronizationSeeds))]
    [FuzzDictionary(nameof(XfaTokens))]
    [FuzzDictionary(nameof(XfaTemplateTokens))]
    internal static void XfaSynchronization(byte options, string text)
    {
        var parts = text.Split('\f', 3);
        var template = parts[0];
        var datasets = parts.Length > 1 ? parts[1] : "";
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        PdfObject xfaObject;
        if ((options & 1) != 0)
        {
            var stream = new PdfStream();
            stream.SetData(Encoding.UTF8.GetBytes("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + template + datasets + "</xdp:xdp>"));
            xfaObject = document.Objects.Add(stream);
        }
        else
        {
            var templateStream = new PdfStream();
            templateStream.SetData(Encoding.UTF8.GetBytes(template));
            var array = new PdfArray([PdfString.FromText("template"), document.Objects.Add(templateStream)]);
            if (datasets.Length > 0)
            {
                var datasetsStream = new PdfStream();
                datasetsStream.SetData(Encoding.UTF8.GetBytes(datasets));
                array.Add(PdfString.FromText("datasets"));
                array.Add(document.Objects.Add(datasetsStream));
            }

            xfaObject = array;
        }

        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(), [PdfName.Create("XFA")] = xfaObject };

        // The fields; a name the form refuses is skipped
        var form = document.Form;
        var rectangle = new PdfRectangle(10, 10, 100, 30);
        foreach (var line in parts.Length > 2 ? parts[2].Split('\n') : [])
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (line.Length < 3 || line[1] != ' ' || separator < 2)
                continue;

            var name = line[2..separator];
            var value = line[(separator + 1)..];
            try
            {
                switch (line[0])
                {
                    case 'T' or 'R':
                        var textField = form.AddTextField(page, name, rectangle);
                        textField.Value = value;
                        if (line[0] == 'R')
                        {
                            textField.Flags |= 1 << 25;
                        }

                        break;
                    case 'C':
                        form.AddCheckBox(page, name, rectangle, new PdfCheckBoxOptions { IsChecked = value.Length > 0 });
                        break;
                    case 'L':
                        form.AddListBox(page, name, rectangle, [new PdfChoiceOption("red", "Red"), new PdfChoiceOption("blue", "Blue")], new PdfChoiceFieldOptions { IsMultiSelect = true });
                        break;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        var xfa = form.Xfa!;
        PdfXfaSynchronizationResult result;
        System.Xml.Linq.XDocument? templateBefore;
        try
        {
            templateBefore = xfa.FindPacket("template")?.Load();
            result = form.SynchronizeXfaData();
        }
        catch (InvalidPdfContentException)
        {
            return;
        }

        // Each name is reported once
        var fields = form.GetFields();
        var names = fields.Select(field => field.FullName).Distinct(StringComparer.Ordinal).Count();
        FuzzAssert.Equal(names, result.UpdatedFields.Count + result.SkippedFields.Count, "A field is not reported once");
        foreach (var field in fields)
        {
            var fullName = field.FullName;
            FuzzAssert.True(result.UpdatedFields.Contains(fullName, StringComparer.Ordinal) != result.SkippedFields.ContainsKey(fullName), $"The field '{FuzzText.Escape(fullName)}' is not reported once");
        }

        // Only the data changes
        var templateAfter = xfa.FindPacket("template")?.Load();
        FuzzAssert.True(templateBefore is null ? templateAfter is null : System.Xml.Linq.XNode.DeepEquals(templateBefore, templateAfter), "The template changed");

        // Nothing is written after the last field written (when the names are distinct): its value is the value of a node of the data
        var data = xfa.LoadData();
        if (names == fields.Count && result.UpdatedFields.Count > 0 && form.FindField(result.UpdatedFields[^1]) is PdfTextField { Value: { Length: > 0 } last })
        {
            var expected = ToXmlText(last);
            FuzzAssert.True(data.Descendants().Any(element => !element.HasElements && element.Value == expected), $"The value of the field '{FuzzText.Escape(result.UpdatedFields[^1])}' is not in the data");
        }

        var read = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        FuzzAssert.True(System.Xml.Linq.XNode.DeepEquals(data, read.LoadData()), "The data changed when the document was saved");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXfaSynchronizationSeeds()
    {
        const string Template = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1" layout="tb"><pageSet><pageArea name="Page1"><contentArea w="300pt" h="300pt"/></pageArea></pageSet><subform name="Page1"><bind match="none"/><field name="Name"><ui><textEdit/></ui></field><field name="Email"><ui><textEdit/></ui><bind match="dataRef" ref="$.Contact.Email"/></field><field name="Phone"><ui><textEdit/></ui><bind match="dataRef" ref="$record.Phone"/></field><field name="Notes"><ui><textEdit allowRichText="1"/></ui><value><exData contentType="text/html"/></value></field><field name="Agree"><ui><checkButton/></ui><items><integer>1</integer><integer>0</integer></items></field><field name="Colors"><ui><choiceList open="multiSelect"/></ui></field><field name="Total"><ui><numericEdit/></ui><bind match="global"/></field></subform></subform></template>""";
        const string Datasets = """<xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form1><Name>Old</Name><Contact><Email>old@example.com</Email></Contact><Agree>0</Agree><Items><Item>A</Item><Item>B</Item></Items></form1></xfa:data></xfa:datasets>""";
        const string Fields = "T form1[0].Page1[0].Name[0]=Jane Doe\nT form1[0].Page1[0].Email[0]=jane@example.com\nT form1[0].Page1[0].Phone[0]=\nR form1[0].Page1[0].Notes[0]=Bold\nC form1[0].Page1[0].Agree[0]=1\nL form1[0].Page1[0].Colors[0]=\nT form1[0].Page1[0].Total[0]=10\nT Other=Not in the template";
        yield return FuzzSeed.FromText("hybrid-form", [0], string.Join('\f', Template, Datasets, Fields));
        yield return FuzzSeed.FromText("hybrid-form-single-stream", [1], string.Join('\f', Template, Datasets, Fields));

        const string Indexes = """<template xmlns="http://www.xfa.org/schema/xfa-template/2.8/"><subform name="order"><subform name="Line"><field name="Product"/></subform><subform><field name="Comment"><bind match="none"/></field><field name="Code"><bind match="dataRef" ref="$data.codes.code[1]"/></field><field name="Bad"><bind match="dataRef" ref="$.items[*].x"/></field></subform></subform></template>""";
        yield return FuzzSeed.FromText("indexes", [0], string.Join('\f', Indexes, "", "T order[0].Line[0].Product[0]=Apple\nT order[0].Line[1].Product[0]=Pear\nT order[0].#subform[0].Comment[0]=x\nT order[0].#subform[0].Code[0]=B\nT order[0].#subform[0].Bad[0]=x"));

        const string Names = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1"><field name="bad name"/><subform name="bad group"><field name="Inner"/></subform><field name="Good"/></subform></template>""";
        yield return FuzzSeed.FromText("names", [0], string.Join('\f', Names, "", "T form1[0].bad name[0]=x\nT form1[0].bad group[0].Inner[0]=z\nT form1[0].Good[0]=y"));

        // More levels than the library reads, in the template then in the data
        const string Good = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1"><field name="Good"/></subform></template>""";
        yield return FuzzSeed.FromText("too-deep-template", [0], string.Join('\f', "<template>" + CreateNestedElements("area", 550) + "</template>", "", "T form1[0].Good[0]=y"));
        yield return FuzzSeed.FromText("too-deep-datasets", [1], string.Join('\f', Good, "<datasets><data>" + CreateNestedElements("a", 550) + "</data></datasets>", "T form1[0].Good[0]=y"));
    }

    private static readonly string[] XfaTemplateTokens =
    [
        "<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\">", "</template>", "<subform name=\"", "</subform>", "<subform>", "<field name=\"", "</field>", "<exclGroup name=\"", "</exclGroup>",
        "<subformSet>", "<area>", "<pageSet>", "<pageArea name=\"", "<bind match=\"none\"/>", "<bind match=\"global\"/>", "<bind match=\"once\"/>", "<bind match=\"dataRef\" ref=\"", "$.", "$record.", "$data.", "[*]", "[1]",
        "<items><integer>1</integer><integer>0</integer></items>", "<value><exData contentType=\"text/html\"/></value>", "\f", "\nT ", "\nC ", "\nR ", "\nL ", "[0].", "[1].", "=",
    ];

    /// <summary>Gets the path of a node from the data element, or <see langword="null"/> when a name of the path is not a name a path can hold.</summary>
    private static string? GetXfaPath(System.Xml.Linq.XElement data, System.Xml.Linq.XElement element)
    {
        var dataNamespace = XfaDataNamespace;
        var parts = new List<string>();
        for (var node = element; node != data; node = node.Parent!)
        {
            // PdfXfaPath accepts 256 parts at most
            if (parts.Count >= 256)
                return null;

            var name = node.Name.LocalName;
            if (node.Name.Namespace == dataNamespace || !System.Xml.XmlConvert.IsStartNCNameChar(name[0]) || !name.All(System.Xml.XmlConvert.IsNCNameChar) || name.Contains('.', StringComparison.Ordinal))
                return null;

            var index = node.ElementsBeforeSelf().Count(sibling => sibling.Name.LocalName == name && sibling.Name.Namespace != dataNamespace);
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{name}[{index}]"));
        }

        parts.Add("$data");
        parts.Reverse();
        return string.Join('.', parts);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXfaDatasetsSeeds()
    {
        const string Data = "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><Name>Old</Name><Contact><Email>old@example.com</Email></Contact><Agree>0</Agree><Items><Item>A</Item><Item>B</Item></Items></form1></xfa:data></xfa:datasets>";
        yield return FuzzSeed.FromText("array", [0], Data);
        yield return FuzzSeed.FromText("single-stream", [1], Data);
        yield return FuzzSeed.FromText("empty", [0], "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"/>");
        yield return FuzzSeed.FromText("rich-text", [2], "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><Notes xfa:contentType=\"text/html\"><body xmlns=\"http://www.w3.org/1999/xhtml\"><p><b>Bold</b></p></body></Notes><Name/></form1></xfa:data><xfa:dataDescription/></xfa:datasets>");
        yield return FuzzSeed.FromText("namespaced", [3], "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\">\n  <xfa:data>\n    <o:order xmlns:o=\"urn:order\"><o:line>1</o:line><o:line>2</o:line></o:order>\n  </xfa:data>\n</xfa:datasets>");
        yield return FuzzSeed.FromText("dtd", [0], "<!DOCTYPE x [<!ENTITY e \"e\">]><x>&e;</x>");
        yield return FuzzSeed.FromText("nil-and-groups", [4], "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1 xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Name xsi:nil=\"true\"/><Lines xfa:dataNode=\"dataGroup\"/><Note xfa:dataNode=\"dataValue\">x</Note></form1></xfa:data></xfa:datasets>");

        // Below and above the depth the library reads
        foreach (var (name, options) in new[] { ("deep-array", (byte)0), ("deep-single-stream", (byte)1) })
        {
            yield return FuzzSeed.FromText(name, [options], "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data>" + CreateNestedElements("a", 450) + "</xfa:data></xfa:datasets>");
            yield return FuzzSeed.FromText("too-" + name, [options], "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data>" + CreateNestedElements("a", 550) + "</xfa:data></xfa:datasets>");
        }
    }

    private static string CreateNestedElements(string name, int depth) => string.Concat(Enumerable.Repeat("<" + name + ">", depth)) + string.Concat(Enumerable.Repeat("</" + name + ">", depth));

    private static readonly System.Xml.Linq.XNamespace XfaDataNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";

    private static readonly System.Xml.Linq.XNamespace XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

    private static readonly string[] XfaTokens =
    [
        "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\">", "</xfa:datasets>", "<xfa:data>", "</xfa:data>", "<xfa:data/>", "xfa:contentType=\"text/html\"",
        "xfa:dataNode=\"dataGroup\"", "<xfa:dataDescription/>", "<form1>", "</form1>", "<Name>", "</Name>", "<Item>", "</Item>", "/>", "xmlns=\"", "xmlns:x=\"urn:x\"", "<x:a>", "</x:a>",
        "&amp;", "&#xD;", "<![CDATA[", "]]>", "<!--", "-->", "<?xml version=\"1.0\"?>", "<!DOCTYPE", "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", "xsi:nil=\"true\"",
    ];

    private static void CheckFixedPoint(PdfFormData formData)
    {
        foreach (var field in formData.Fields)
        {
            FuzzAssert.True(field.Values.Count > 0 || field.Value is null, "A field without values has a value");
        }

        var fdf = formData.ToFdf();
        var fromFdf = PdfFormData.ParseFdf(fdf);
        FuzzAssert.True(PdfFormData.ParseFdf(fromFdf.ToFdf()).ToFdf().AsSpan().SequenceEqual(fromFdf.ToFdf()), "The FDF written is not a fixed point");
        FuzzAssert.Equal(formData.SourceFile is null, fromFdf.SourceFile is null, "The FDF written lost the source file");

        // (as in FDF, a field without values is written, but not read back: the XFDF written from the data read back is a fixed point)
        var fromXfdf = PdfFormData.ParseXfdf(formData.ToXfdf());
        var xfdf = fromXfdf.ToXfdf();
        FuzzAssert.Equal(xfdf, PdfFormData.ParseXfdf(xfdf).ToXfdf(), "The XFDF written is not a fixed point");
        var names = new HashSet<string>(fromXfdf.Fields.Select(field => field.Name), StringComparer.Ordinal);
        foreach (var field in fromFdf.Fields)
        {
            if (field.Values.Count > 0)
            {
                FuzzAssert.True(names.Contains(ToXmlText(field.Name)), $"The field '{FuzzText.Escape(field.Name)}' is missing from the XFDF written");
            }
        }
    }

    /// <summary>Replaces the characters XML cannot hold with U+FFFD, as XFDF writes them.</summary>
    private static string ToXmlText(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(value, i, 2);
                i++;
            }
            else
            {
                builder.Append(char.IsSurrogate(value[i]) || !System.Xml.XmlConvert.IsXmlChar(value[i]) ? '\uFFFD' : value[i]);
            }
        }

        return builder.ToString();
    }

    /// <summary>The input is a PDF file: when it can be read and written, the writer is deterministic and keeps its pages.</summary>
    [FuzzTarget("pdf-round-trip", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void RoundTrip(ReadOnlySpan<byte> data)
    {
        PdfRoundTripResult result;
        try
        {
            result = PdfRoundTripValidator.Validate(data.ToArray(), ReadOptions);
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
            return;
        }

        FuzzAssert.True(result.Succeeded, $"The round trip failed: {result.Failure}");
    }

    /// <summary>
    /// The input is a PDF file. The optimizer plans every change, the plan is valid JSON, and the optimized document is
    /// written and read back with the same pages. The sanitizer keeps the bytes of the file and has nothing left to repair
    /// in its output.
    /// </summary>
    [FuzzTarget("pdf-optimizer", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetOptimizerSeeds))]
    [FuzzDictionary(nameof(OptimizerTokens))]
    internal static void Optimizer(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        PdfDocument document;
        int pageCount;
        try
        {
            document = PdfDocument.Open(bytes, ReadOptions);
            pageCount = document.Pages.Count;
        }
        catch (PdfException)
        {
            return;
        }

        try
        {
            var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
            {
                RemoveMetadata = true,
                RemoveJavaScript = true,
                RemoveAttachments = true,
                RemovePageThumbnails = true,
                RemoveComments = true,
                RemoveOpenAction = true,
                RemoveXfa = true,
                RemoveFormFields = true,
                RemoveBookmarks = true,
                FlattenOptionalContent = true,
                PruneUnusedResources = true,
                PruneUnreachableObjects = true,
                CompressStreams = true,
                MaxImageResolution = 36,
                MaxMaskResolution = 48,
                AllowSignatureInvalidation = true,
            });
            using (System.Text.Json.JsonDocument.Parse(plan.ToJson()))
            {
            }

            PdfOptimizer.Apply(plan);
            var written = document.ToByteArray();
            var read = PdfDocument.Open(written, ReadOptions);
            FuzzAssert.False(read.IsRepaired, "The optimized document is repaired when it is read");
            FuzzAssert.Equal(pageCount, read.Pages.Count, "The optimizer changed the number of pages");

            // What is removed for security is removed at once, with the outline kept
            var sanitized = PdfDocument.Open(bytes, ReadOptions);
            var options = new PdfOptimizationOptions { RemoveJavaScript = true, RemoveAttachments = true, AllowSignatureInvalidation = true };
            PdfOptimizer.Apply(PdfOptimizer.CreatePlan(sanitized, options));
            var withoutScripts = PdfDocument.Open(sanitized.ToByteArray(), ReadOptions);
            CheckNoScript(withoutScripts);
            var rest = PdfOptimizer.CreatePlan(withoutScripts, options);
            FuzzAssert.True(rest.Actions.Count == 0, $"The optimizer left something to remove: {string.Join(", ", rest.Actions)}");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }

        PdfSanitizationResult sanitizedFile;
        try
        {
            sanitizedFile = PdfSaveSanitizer.Sanitize(bytes, ReadOptions);
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal) || ex.Message.Contains("rebuilt", StringComparison.Ordinal))
        {
            return;
        }

        if (!sanitizedFile.HasChanges)
        {
            FuzzAssert.True(sanitizedFile.Output.Span.SequenceEqual(bytes), "The sanitizer changed a file it did not repair");
            return;
        }

        FuzzAssert.True(sanitizedFile.Output.Span.StartsWith(bytes), "The sanitizer did not keep the bytes of the file");
        FuzzAssert.False(PdfSaveSanitizer.Sanitize(sanitizedFile.Output, ReadOptions).HasChanges, "The output of the sanitizer still needs repairs");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOptimizerSeeds()
    {
        foreach (var seed in GetPdfSeeds())
        {
            yield return seed;
        }

        const string Script = "<< /S /JavaScript /JS (app.alert\\(1\\)) >>";
        const string Named = "<< /S /Named /N /NextPage >>";
        yield return ("scripts", Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 2 0 R /OpenAction << /S /Named /N /NextPage /Next [" + Named + " " + Script + "] >> /Names << /Templates << /Names [(Template) 6 0 R] >> >> >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /PresSteps 4 0 R /Annots [8 0 R 10 0 R] >> endobj\n" +
            "4 0 obj << /Type /NavNode /NA " + Script + " /PA " + Named + " /Next 5 0 R >> endobj\n" +
            "5 0 obj << /Type /NavNode /NA " + Named + " /PA " + Script + " /Prev 4 0 R >> endobj\n" +
            "6 0 obj << /Type /Template /MediaBox [0 0 100 100] /AA << /O " + Script + " /C " + Named + " >> /Annots [7 0 R] >> endobj\n" +
            "7 0 obj << /Type /Annot /Subtype /Link /Rect [0 0 10 10] /A " + Script + " >> endobj\n" +
            "8 0 obj << /Type /Annot /Subtype /3D /Rect [0 0 10 10] /3DD 9 0 R >> endobj\n" +
            "9 0 obj << /Type /3D /Subtype /U3D /OnInstantiate 11 0 R /Length 3 >> stream\nU3D\nendstream endobj\n" +
            "10 0 obj << /Type /Annot /Subtype /RichMedia /Rect [0 0 10 10] /RichMediaSettings << /Activation << /Condition /PO /Scripts [12 0 R] >> >> >> endobj\n" +
            "11 0 obj << /Length 12 >> stream\napp.alert(1)\nendstream endobj\n" +
            "12 0 obj << /Type /Filespec /F (script.js) /EF << /F 11 0 R >> >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF"));

        // Streams used as dictionaries
        yield return ("scripts-in-streams", Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R /Names 5 0 R /Outlines 6 0 R /AcroForm 7 0 R /URI 8 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /AA 9 0 R /Annots [10 0 R 11 0 R] >> endobj\n" +
            "4 0 obj << /S /Named /N /NextPage /Next 12 0 R /Length 0 >> stream\n\nendstream endobj\n" +
            "5 0 obj << /JavaScript << /Names [(a) " + Script + "] >> /EmbeddedFiles << /Names [(a) 13 0 R] >> /Length 0 >> stream\n\nendstream endobj\n" +
            "6 0 obj << /First << /Title (a) /A 12 0 R >> /Length 0 >> stream\n\nendstream endobj\n" +
            "7 0 obj << /Fields [<< /T (a) /AA << /K 12 0 R >> >>] /Length 0 >> stream\n\nendstream endobj\n" +
            "8 0 obj << /Base (javascript:) /Length 0 >> stream\n\nendstream endobj\n" +
            "9 0 obj << /O " + Script + " /C << /S /GoToE /F 13 0 R >> /Length 0 >> stream\n\nendstream endobj\n" +
            "10 0 obj << /Type /Annot /Subtype /Widget /Rect [0 0 10 10] /A 12 0 R /AA [<< /E " + Script + " >> 9 0 R] >> endobj\n" +
            "11 0 obj << /Type /Annot /Subtype /RichMedia /Rect [0 0 10 10] /RichMediaSettings << /Activation 14 0 R >> >> endobj\n" +
            "12 0 obj << /S /JavaScript /JS (app.alert\\(1\\)) /Length 0 >> stream\n\nendstream endobj\n" +
            "13 0 obj << /Type /Filespec /F (a) /EF 15 0 R >> endobj\n" +
            "14 0 obj << /Scripts [(app.alert\\(1\\))] /Length 0 >> stream\n\nendstream endobj\n" +
            "15 0 obj << /Type /EmbeddedFile /Length 1 >> stream\na\nendstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF"));

        const string Template = "<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"><event><script>1</script></event></template>";
        yield return ("xfa-scripts", CreateXfa("[(preamble) 4 0 R (template) 5 0 R (postamble) 6 0 R]", "<x>", Template, "</x>"));
        yield return ("xfa-scripts-single", CreateXfa("4 0 R", "<x>" + Template + "</x>", "", ""));

        static byte[] CreateXfa(string xfa, string first, string second, string third) => Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 2 0 R /URI << /Base (javascript:) >> /AcroForm << /Fields [] /XFA " + xfa + " >> >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [<< /Subtype /Link /Rect [0 0 1 1] /A << /S /URI /URI ( JavaScript:1) >> >>] >> endobj\n" +
            CreateStream(4, first) + CreateStream(5, second) + CreateStream(6, third) + "trailer << /Root 1 0 R >>\n%%EOF");

        static string CreateStream(int number, string data) => string.Create(CultureInfo.InvariantCulture, $"{number} 0 obj << /Length {data.Length} >> stream\n{data}\nendstream endobj\n");
    }

    /// <summary>Checks that no object of a document has an action that is a script, or that a script follows, and that its XFA form has no script.</summary>
    private static void CheckNoScript(PdfDocument document)
    {
        if (document.Form.Xfa is { } xfa)
        {
            foreach (var packet in xfa.Packets)
            {
                try
                {
                    FuzzAssert.False(packet.Load().Descendants().Any(element => element.Name.LocalName == "script" && element.Name.NamespaceName.StartsWith("http://www.xfa.org/schema/xfa-template/", StringComparison.Ordinal)), "The optimizer left a script in the XFA form");
                }
                catch (InvalidPdfContentException)
                {
                    // The start and the end tags of the root
                }
            }
        }

        var pending = new Stack<PdfObject>(document.Objects.GetReferences());
        while (pending.TryPop(out var value))
        {
            // The objects of the references are in the list
            var resolved = value is PdfReference reference ? reference.Resolve() : value;
            if (resolved is PdfArray array)
            {
                foreach (var item in array.Where(item => item is PdfArray or PdfDictionary))
                {
                    pending.Push(item);
                }
            }

            if ((resolved as PdfDictionary ?? (resolved as PdfStream)?.Dictionary) is not { } dictionary)
                continue;

            foreach (var (key, item) in dictionary)
            {
                if (item is PdfArray or PdfDictionary)
                {
                    pending.Push(item);
                }

                if (key.Value is "A" or "NA" or "PA")
                {
                    CheckAction(dictionary.GetResolved(key));
                }
                else if (key.Value == "AA")
                {
                    var additionalActions = dictionary.GetResolved(key);
                    CheckAdditionalActions(additionalActions);
                    if (additionalActions is PdfArray items)
                    {
                        for (var i = 0; i < items.Count; i++)
                        {
                            CheckAdditionalActions(items.GetResolved(i));
                        }
                    }
                }
            }
        }

        // Some viewers read the dictionary of a stream where a dictionary is expected
        static PdfDictionary? AsDictionary(PdfObject? value) => value as PdfDictionary ?? (value as PdfStream)?.Dictionary;

        static void CheckAdditionalActions(PdfObject? value)
        {
            if (AsDictionary(value) is { } additional)
            {
                foreach (var trigger in additional.Keys)
                {
                    CheckAction(additional.GetResolved(trigger));
                }
            }
        }

        static void CheckAction(PdfObject? value)
        {
            // The first actions of the chain: the ones that follow an action are not removed alone
            for (var i = 0; i < 100 && AsDictionary(value) is { } action; i++)
            {
                FuzzAssert.False(action.GetName(PdfNames.S)?.Value == "JavaScript", "The optimizer left a script");
                FuzzAssert.False(action.GetText(PdfNames.URI)?.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) is true, "The optimizer left a javascript: address");
                value = action.GetResolved(PdfNames.Next);
            }
        }
    }

    /// <summary>
    /// The input is a PDF file, opened with all its objects read. The diagnostics are within their bounds: a repaired file
    /// reports that its cross-reference information was rebuilt, the offsets are in the file, the object numbers are
    /// positive, the list is bounded, and reading the file again adds nothing.
    /// </summary>
    [FuzzTarget("pdf-diagnostics", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Diagnostics(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data.ToArray(), new PdfReadOptions { LoadAllObjects = true, MaxDecodedStreamLength = 1 << 20 });
        }
        catch (PdfException)
        {
            return;
        }

        var diagnostics = document.Diagnostics;
        FuzzAssert.True(diagnostics.Count <= 1000, "The number of diagnostics is not bounded");
        FuzzAssert.Equal(document.IsRepaired, diagnostics.Any(diagnostic => diagnostic.Kind == PdfDiagnosticKind.CrossReferenceRebuilt), "A repaired file must report that its cross-reference information was rebuilt, and only a repaired file");
        foreach (var diagnostic in diagnostics)
        {
            FuzzAssert.True(diagnostic.Offset is not { } offset || (offset >= 0 && offset <= data.Length), $"The offset of a diagnostic is outside of the file: {diagnostic}");
            FuzzAssert.True(diagnostic.ObjectNumber is null or >= 0, $"The object number of a diagnostic is negative: {diagnostic}");
            FuzzAssert.False(string.IsNullOrEmpty(diagnostic.ToString()), "A diagnostic has no text");
        }

        try
        {
            FuzzAssert.Equal(diagnostics.Count, document.ValidateStructure().Count, "Reading the file again reports new problems");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a PDF file, opened from memory and over HTTP with range requests (a server of the bytes of the input).
    /// Both read the same document: the same pages and the same text of the first page after a prefetch, or both throw a
    /// documented exception.
    /// </summary>
    [FuzzTarget("pdf-http-range", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void HttpRange(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        var options = new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 };
        (int Pages, string Text)? expected;
        try
        {
            var local = PdfDocument.Open(file, options);
            expected = (local.Pages.Count, local.Pages.Count > 0 ? local.Pages[0].ExtractText() : "");
        }
        catch (PdfException)
        {
            expected = null;
        }

        var (actual, servedBytes) = ReadOverHttpAsync(file, options).GetAwaiter().GetResult();
        FuzzAssert.Equal(expected, actual, "The document read over HTTP is not the document read from memory");
        FuzzAssert.True(servedBytes <= (2L * file.Length) + (64 * 1024), "The bytes of the file are downloaded more than once");
    }

    private static async Task<((int Pages, string Text)? Result, long ServedBytes)> ReadOverHttpAsync(byte[] file, PdfReadOptions options)
    {
        using var handler = new RangeHandler(file);
        using var client = new HttpClient(handler, disposeHandler: false);
        try
        {
            var remote = await PdfDocument.OpenAsync(client, new Uri("https://localhost/file.pdf"), options).ConfigureAwait(false);
            if (remote.Pages.Count > 0)
            {
                await remote.PrefetchPageAsync(0).ConfigureAwait(false);
            }

            return ((remote.Pages.Count, remote.Pages.Count > 0 ? remote.Pages[0].ExtractText() : ""), handler.ServedBytes);
        }
        catch (PdfException)
        {
            return (null, handler.ServedBytes);
        }
    }

    /// <summary>Serves a file with range requests (RFC 9110, 14).</summary>
    private sealed class RangeHandler(byte[] file) : HttpMessageHandler
    {
        public long ServedBytes { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => Serve(request);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Serve(request));

        private HttpResponseMessage Serve(HttpRequestMessage request)
        {
            if (file.Length == 0 || request.Headers.Range is not { Ranges.Count: 1 } range || range.Ranges.First() is not { From: { } from, To: { } to } || from >= file.Length)
            {
                // An unsatisfiable range gives the length of the file (RFC 9110, 15.5.17)
                var empty = new ByteArrayContent([]);
                empty.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(file.Length);
                return new HttpResponseMessage(System.Net.HttpStatusCode.RequestedRangeNotSatisfiable) { Content = empty };
            }

            to = Math.Min(to, file.Length - 1);
            ServedBytes += to - from + 1;
            var content = new ByteArrayContent(file, (int)from, (int)(to - from + 1));
            content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, file.Length);
            return new HttpResponseMessage(System.Net.HttpStatusCode.PartialContent) { Content = content };
        }
    }

    /// <summary>
    /// The input is a PDF file. The typed views of its annotations read within their bounds (the opacity, the border, the
    /// rotation of the widgets); their appearances are drawn; flattening every annotation leaves only the pop-ups of the
    /// annotations of other pages and the widgets of signed signatures, the redactions are applied, and the document
    /// reads back.
    /// </summary>
    [FuzzTarget("pdf-annotation-model", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void AnnotationModel(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data.ToArray(), new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 });
            if (document.Pages.Count == 0)
                return;
        }
        catch (PdfException)
        {
            return;
        }

        try
        {
            foreach (var page in document.Pages.Take(4))
            {
                foreach (var annotation in page.Annotations.Take(64))
                {
                    ReadAnnotation(annotation);
                    _ = annotation.UpdateAppearance();
                }
            }

            foreach (var page in document.Pages.Take(4))
            {
                page.FlattenAnnotations(new PdfAnnotationFlattenOptions { Filter = annotation => annotation is not PdfRedactAnnotation });
                foreach (var annotation in page.Annotations)
                {
                    FuzzAssert.True(annotation is PdfPopupAnnotation or PdfWidgetAnnotation or PdfRedactAnnotation, $"A {annotation.Subtype} annotation was not flattened");
                }
            }

            document.ApplyRedactions();
            FuzzAssert.False(document.Pages.Take(4).Any(page => page.Annotations.OfType<PdfRedactAnnotation>().Any()), "A redaction annotation was not applied");
            var read = PdfDocument.Open(document.ToByteArray());
            FuzzAssert.Equal(document.Pages.Count, read.Pages.Count, "The pages of the flattened document did not read back");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no appearance stream can be added
        }
    }

    /// <summary>
    /// The input is a PDF file. The typed views of the document read within their bounds: the actions and their
    /// <c>/Next</c> chains, the additional actions, the optional content, the viewer preferences, the portfolio and its
    /// folders, and the revisions, which are prefixes of the file in increasing order that open as documents.
    /// </summary>
    [FuzzTarget("pdf-document-views", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void DocumentViews(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data.ToArray(), new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 });
        }
        catch (PdfException)
        {
            return;
        }

        try
        {
            ReadAction(document.OpenAction, depth: 0);
            foreach (var trigger in document.AdditionalActions.Triggers)
            {
                ReadAction(document.AdditionalActions[trigger], depth: 0);
            }

            foreach (var page in document.Pages.Take(4))
            {
                foreach (var trigger in page.AdditionalActions.Triggers)
                {
                    ReadAction(page.AdditionalActions[trigger], depth: 0);
                }

                foreach (var annotation in page.Annotations.Take(64))
                {
                    _ = annotation.OptionalContent;
                    ReadAction((annotation as PdfLinkAnnotation)?.Action ?? (annotation as PdfWidgetAnnotation)?.Action, depth: 0);
                    foreach (var trigger in annotation.AdditionalActions.Triggers)
                    {
                        ReadAction(annotation.AdditionalActions[trigger], depth: 0);
                    }
                }
            }

            foreach (var item in document.Outlines.Take(64))
            {
                ReadAction(item.Action, depth: 0);
            }

            var content = document.OptionalContent;
            foreach (var group in content.Groups.Take(64))
            {
                _ = (group.Name, group.Intents, group.IsVisible);
            }

            if (content.DefaultConfiguration is { } configuration)
            {
                _ = (configuration.BaseState, configuration.LockedGroups, configuration.RadioButtonGroups, configuration.Name);
            }

            FuzzAssert.True(content.Configurations.Count <= 4096, "Too many optional content configurations");
            var preferences = document.ViewerPreferences;
            _ = (preferences.HideToolbar, preferences.DisplayDocumentTitle, preferences.NonFullScreenPageMode, preferences.Direction, preferences.Duplex, preferences.PickTrayByPdfSize, preferences.EnforcedPreferences);
            FuzzAssert.True(preferences.PrintPageRanges.All(range => range.First >= 0 && range.Last >= range.First), "A print page range is not in order");
            FuzzAssert.True(preferences.NumberOfCopies is null or (>= 1 and <= 5), "The number of copies is out of range");
            _ = (document.PageLayout, document.PageMode);

            if (document.Portfolio is { } portfolio)
            {
                _ = (portfolio.View, portfolio.InitialFile, portfolio.SortFields, portfolio.SortAscending);
                foreach (var field in portfolio.Fields)
                {
                    _ = (field.Name, field.Type, field.Order, field.IsVisible, field.IsEditable);
                }

                var pending = new Stack<(PdfPortfolioFolder Folder, int Depth)>();
                if (portfolio.RootFolder is { } root)
                {
                    pending.Push((root, 0));
                }

                var count = 0;
                while (pending.Count > 0 && count++ < 10_000)
                {
                    var (folder, depth) = pending.Pop();
                    FuzzAssert.True(depth <= 32, "The folders of a portfolio are nested too deeply");
                    _ = (folder.Name, folder.Id);
                    foreach (var child in folder.Children.Take(16))
                    {
                        pending.Push((child, depth + 1));
                    }
                }
            }

            var revisions = document.Revisions;
            for (var i = 0; i < revisions.Count; i++)
            {
                FuzzAssert.True(revisions[i].Length > 0 && revisions[i].Length <= data.Length, "A revision is not a prefix of the file");
                FuzzAssert.True(i == 0 || revisions[i].Length > revisions[i - 1].Length, "The revisions are not in increasing order");
                FuzzAssert.Equal(i == revisions.Count - 1, revisions[i].IsLatest, "Only the last revision is the latest");
            }

            foreach (var revision in revisions.Take(3))
            {
                try
                {
                    _ = revision.Open().Pages.Count;
                }
                catch (PdfException)
                {
                }
            }
        }
        catch (PdfException)
        {
        }
    }

    private static void ReadAction(PdfAction? action, int depth)
    {
        if (action is null || depth > 4)
            return;

        _ = action.Kind;
        switch (action)
        {
            case PdfGoToAction goTo:
                _ = goTo.Destination;
                break;
            case PdfGoToRemoteAction remote:
                _ = (remote.FileName, remote.PageIndex, remote.DestinationName, remote.NewWindow);
                break;
            case PdfGoToEmbeddedAction embedded:
                _ = (embedded.FileName, embedded.TargetFileName);
                break;
            case PdfLaunchAction launch:
                _ = launch.FileName;
                break;
            case PdfUriAction uri:
                _ = (uri.Uri, uri.IsMap);
                break;
            case PdfNamedAction named:
                _ = named.Name;
                break;
            case PdfSubmitFormAction submit:
                _ = (submit.Url, submit.FieldNames, submit.Flags);
                break;
            case PdfResetFormAction reset:
                _ = (reset.FieldNames, reset.Exclude);
                break;
            case PdfImportDataAction import:
                _ = import.FileName;
                break;
            case PdfHideAction hide:
                _ = (hide.FieldNames, hide.Hides);
                break;
            case PdfSetOptionalContentStateAction state:
                _ = (state.Changes, state.PreserveRadioButtons);
                break;
            case PdfJavaScriptAction script:
                _ = script.Script;
                break;
        }

        var next = action.Next;
        FuzzAssert.True(next.Count <= 256, "Too many actions after an action");
        foreach (var item in next.Take(4))
        {
            ReadAction(item, depth + 1);
        }
    }

    private static void ReadAnnotation(PdfAnnotation annotation)
    {
        _ = annotation.Rectangle;
        _ = annotation.Contents;
        _ = annotation.UniqueName;
        _ = annotation.ModificationDate;
        _ = annotation.Color;
        _ = annotation.HasAppearance;
        var border = annotation.Border;
        FuzzAssert.True(border.Width >= 0 && double.IsFinite(border.Width), "The width of a border is not a positive number");
        FuzzAssert.True(border.CloudyIntensity is >= 0 and <= 2, "The intensity of a cloudy border is out of range");
        FuzzAssert.True(border.DashPattern.Count > 0 && border.DashPattern.All(length => length >= 0), "The dashes of a border are out of range");
        _ = border.BorderStyle;
        if (annotation is PdfMarkupAnnotation markup)
        {
            FuzzAssert.True(markup.Opacity is >= 0 and <= 1, "The opacity of an annotation is out of range");
            _ = markup.Popup;
            _ = markup.InReplyTo;
            _ = markup.ReplyType;
            _ = markup.RichContents;
            _ = markup.GetReplies();
        }

        switch (annotation)
        {
            case PdfTextAnnotation text:
                _ = (text.Icon, text.IsOpen, text.State, text.StateModel);
                break;
            case PdfFreeTextAnnotation freeText:
                _ = (freeText.DefaultAppearance, freeText.Alignment, freeText.CalloutLineEnding, freeText.Intent);
                FuzzAssert.True(freeText.CalloutLine.Count is 0 or 2 or 3, "A callout line does not have 2 or 3 points");
                break;
            case PdfLineAnnotation line:
                _ = (line.Start, line.End, line.StartEnding, line.EndEnding, line.InteriorColor, line.LeaderLineLength, line.LeaderLineExtension, line.ShowCaption);
                break;
            case PdfSquareAnnotation square:
                _ = square.InteriorColor;
                break;
            case PdfCircleAnnotation circle:
                _ = circle.InteriorColor;
                break;
            case PdfPolygonAnnotation polygon:
                FuzzAssert.True(polygon.Vertices.Count <= 65536, "Too many vertices");
                _ = polygon.InteriorColor;
                break;
            case PdfPolyLineAnnotation polyline:
                FuzzAssert.True(polyline.Vertices.Count <= 65536, "Too many vertices");
                _ = (polyline.StartEnding, polyline.EndEnding, polyline.InteriorColor);
                break;
            case PdfInkAnnotation ink:
                FuzzAssert.True(ink.Strokes.Sum(stroke => stroke.Count) <= 65536, "Too many points in the strokes");
                break;
            case PdfTextMarkupAnnotation textMarkup:
                _ = (textMarkup.Kind, textMarkup.Regions);
                break;
            case PdfStampAnnotation stamp:
                FuzzAssert.False(string.IsNullOrEmpty(stamp.Icon), "A stamp has no name");
                break;
            case PdfCaretAnnotation caret:
                _ = caret.ShowsParagraphSymbol;
                break;
            case PdfRedactAnnotation redact:
                FuzzAssert.True(redact.Regions.Count > 0, "A redaction has no region");
                _ = (redact.InteriorColor, redact.OverlayText, redact.RepeatOverlayText);
                break;
            case PdfPopupAnnotation popup:
                _ = (popup.Parent, popup.IsOpen);
                break;
            case PdfWidgetAnnotation widget:
                var characteristics = widget.AppearanceCharacteristics;
                FuzzAssert.True(characteristics.Rotation is 0 or 90 or 180 or 270, "The rotation of a widget is not a multiple of 90");
                _ = (widget.AppearanceState, widget.HighlightMode, characteristics.BorderColor, characteristics.BackgroundColor, characteristics.NormalCaption, characteristics.RolloverCaption, characteristics.DownCaption);
                break;
        }
    }

    /// <summary>
    /// The input is two option bytes (the flags of a text field, the line endings), then a rich text value. The page has a
    /// text field whose value is drawn from it (rich text, comb or plain), and lines and polylines with endings, without
    /// appearances: the renderer generates them without throwing.
    /// </summary>
    [FuzzTarget("pdf-annotation-appearances")]
    [FuzzSeedSource(nameof(GetAppearanceSeeds))]
    [FuzzDictionary(nameof(AppearanceTokens))]
    internal static void AnnotationAppearances(byte options, byte endings, string text)
    {
        var flags = ((options & 1) != 0 ? 1 << 25 : 0) | ((options & 2) != 0 ? 1 << 24 : 0) | ((options & 4) != 0 ? 1 << 12 : 0);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        var annotations = new Objects.PdfArray();
        page.Dictionary[Objects.PdfName.Create("Annots")] = annotations;
        var widget = new Objects.PdfDictionary
        {
            [Objects.PdfName.Create("Type")] = Objects.PdfName.Create("Annot"),
            [Objects.PdfName.Create("Subtype")] = Objects.PdfName.Create("Widget"),
            [Objects.PdfName.Create("FT")] = Objects.PdfName.Create("Tx"),
            [Objects.PdfName.Create("T")] = Objects.PdfString.FromText("field"),
            [Objects.PdfName.Create("Ff")] = Objects.PdfInteger.Get(flags),
            [Objects.PdfName.Create("MaxLen")] = Objects.PdfInteger.Get((options >> 3) + 1),
            [Objects.PdfName.Create("V")] = Objects.PdfString.FromText(text),
            [Objects.PdfName.Create("RV")] = Objects.PdfString.FromText(text),
            [Objects.PdfName.Create("DS")] = Objects.PdfString.FromText("font-size:9pt"),
            [Objects.PdfName.Create("DA")] = Objects.PdfString.FromText("/Helv 0 Tf 0 g"),
            [Objects.PdfName.Create("Rect")] = Objects.PdfArray.FromNumbers(10, 100, 190, 190),
        };
        annotations.Add(document.Objects.Add(widget));
        var lineEndings = new Objects.PdfArray(Objects.PdfName.Create(LineEndings[endings % 10]), Objects.PdfName.Create(LineEndings[endings / 10 % 10]));
        foreach (var (subtype, key, points) in new[] { ("Line", "L", new double[] { 20, 20, 180, 80 }), ("PolyLine", "Vertices", new double[] { 20, 90, 100, 20, 100, 20, 180, 90 }) })
        {
            annotations.Add(document.Objects.Add(new Objects.PdfDictionary
            {
                [Objects.PdfName.Create("Type")] = Objects.PdfName.Create("Annot"),
                [Objects.PdfName.Create("Subtype")] = Objects.PdfName.Create(subtype),
                [Objects.PdfName.Create(key)] = Objects.PdfArray.FromNumbers(points),
                [Objects.PdfName.Create("LE")] = lineEndings,
                [Objects.PdfName.Create("C")] = Objects.PdfArray.FromNumbers(0, 0, 1),
                [Objects.PdfName.Create("IC")] = Objects.PdfArray.FromNumbers(1, 0, 0),
                [Objects.PdfName.Create("Rect")] = Objects.PdfArray.FromNumbers(0, 0, 200, 100),
            }));
        }

        try
        {
            using var image = Rendering.PdfRenderer.RenderPage(PdfDocument.Open(document.ToByteArray()).Pages[0], RenderOptions);
            FuzzAssert.Equal(50, image.Width, "The page was not rendered at the resolution of the options");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a PDF file. The colorants of its first page, its print production report, the plate of each colorant
    /// (gray) and the overprint simulation (opaque) are computed without throwing other exceptions than <see cref="PdfException"/>.
    /// </summary>
    [FuzzTarget("pdf-separations", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Separations(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            var report = PdfPrintProductionReport.Create(document);
            FuzzAssert.Equal(document.Pages.Count, report.Pages.Count, "The report does not have every page");
            if (document.Pages.Count == 0)
                return;

            var page = document.Pages[0];
            var colorants = PdfSeparations.GetColorants(page);
            FuzzAssert.True(colorants.ProcessColorants.All(colorant => colorant is "Cyan" or "Magenta" or "Yellow" or "Black"), "A process colorant is not a process colorant");
            foreach (var colorant in colorants.Colorants.Take(6))
            {
                using var plate = Rendering.PdfRenderer.RenderPage(page, new Rendering.PdfRenderOptions { Dpi = 9, MaxOperations = 200_000, UseSystemFonts = false, Plate = colorant });
                var frame = plate.Frames[0];
                for (var y = 0; y < plate.Height; y++)
                {
                    for (var x = 0; x < plate.Width; x++)
                    {
                        var pixel = frame[x, y];
                        FuzzAssert.True(pixel.R == pixel.G && pixel.G == pixel.B, "A plate is not gray");
                    }
                }
            }

            using var preview = Rendering.PdfRenderer.RenderPage(page, new Rendering.PdfRenderOptions { Dpi = 9, MaxOperations = 200_000, UseSystemFonts = false, SimulateOverprint = true });
            FuzzAssert.Equal(255, (int)preview.Frames[0][0, 0].A, "The overprint simulation is not opaque");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a PDF file: a document compared with itself, and with the document written and read back, shows the
    /// same elements; the diff of an equivalent comparison is empty.
    /// </summary>
    [FuzzTarget("pdf-compare", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Compare(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        byte[] written;
        try
        {
            document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count > 8)
                return;

            written = document.ToByteArray();
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var self = PdfDocumentComparer.Compare(document, document);
            FuzzAssert.True(AreSame(self), "A document differs from itself: " + self);
            var rewritten = PdfDocumentComparer.Compare(document, PdfDocument.Open(written, ReadOptions));
            var uncompressed = PdfDocumentComparer.Compare(document, PdfDocument.Open(document.ToByteArray(new PdfSaveOptions { CompressStreams = false }), ReadOptions));
            FuzzAssert.True(AreSame(uncompressed), "A document differs from the document written without compression: " + uncompressed);
            FuzzAssert.True(AreSame(rewritten), "A document differs from the document written: " + rewritten);
            FuzzAssert.Equal(rewritten.AreEquivalent, rewritten.ToString().Length == 0, "The diff of equivalent documents is not empty, or the diff of other ones is");
        }
        catch (PdfException)
        {
        }

        // The pages compared in part are not known to be equivalent
        static bool AreSame(PdfComparisonResult result) => result.Pages.All(page => page.Changes is PdfPageChangeKinds.None or PdfPageChangeKinds.Truncated);
    }

    /// <summary>
    /// The input is a PDF file: the table of the crop box of its first page is rebuilt, or a reason is given. A table has
    /// as many cells in each row as columns, and its boundaries are sorted (left to right, top to bottom).
    /// </summary>
    [FuzzTarget("pdf-table", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Table(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count == 0)
                return;

            var page = document.Pages[0];
            var result = PdfTableExtractor.Extract(page, page.CropBox);
            if (!result.Succeeded)
            {
                FuzzAssert.True(result.Failure is not null && result.Message is not null, "A failure has no reason");
                return;
            }

            var table = result.Table;
            FuzzAssert.True(table.ColumnCount >= 1 && table.RowCount >= 1, "A table has no cell");
            FuzzAssert.True(table.Rows.All(row => row.Count == table.ColumnCount), "A row does not have a cell per column");
            FuzzAssert.True(table.ColumnBoundaries.Zip(table.ColumnBoundaries.Skip(1)).All(pair => pair.First < pair.Second), "The columns are not sorted");
            FuzzAssert.True(table.RowBoundaries.Zip(table.RowBoundaries.Skip(1)).All(pair => pair.First > pair.Second), "The rows are not sorted");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a template: stamping it as a footer of a document of three pages either throws
    /// <see cref="ArgumentException"/> and leaves the document unchanged, or writes a document whose pages read back.
    /// </summary>
    [FuzzTarget("pdf-header-footer")]
    [FuzzSeedSource(nameof(GetHeaderFooterSeeds))]
    [FuzzDictionary(nameof(HeaderFooterTokens))]
    internal static void HeaderFooter(string template)
    {
        var document = new PdfDocument();
        for (var i = 0; i < 3; i++)
        {
            document.Pages.Add(PdfSize.A5).Rotation = i * 90;
        }

        var before = document.ToByteArray();
        try
        {
            document.AddHeaderFooter(new PdfHeaderFooterOptions
            {
                FooterCenter = template,
                HeaderRight = template,
                Date = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
                Bates = new PdfBatesNumbering { Prefix = "X" },
            });
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(document.ToByteArray().AsSpan().SequenceEqual(before), "A rejected template changed the document");
            return;
        }

        FuzzAssert.Equal(3, PdfDocument.Open(document.ToByteArray()).Pages.Count, "The stamped document lost pages");
    }

    /// <summary>
    /// The input is a byte of padding, then PDF tokens: the end of file trailer the scanner finds, which reads the input in
    /// chunks, is the one the tokens of the lexer give. The padding moves the tokens around the end of the first chunk.
    /// </summary>
    [FuzzTarget("pdf-end-of-file")]
    [FuzzSeedSource(nameof(GetEndOfFileSeeds))]
    [FuzzDictionary(nameof(EndOfFileTokens))]
    internal static void EndOfFile(byte padding, ReadOnlySpan<byte> data)
    {
        byte[] input = [.. padding == 0 ? [] : Enumerable.Repeat((byte)' ', 4096 - padding), .. data];

        FuzzAssert.Equal(FindWithLexer(input), new PdfEndOfFileScanner(new MemoryPdfInput(input), 0).Find(), "The scanner and the lexer find another end of file");

        static long FindWithLexer(byte[] input)
        {
            var lexer = new PdfLexer(input);
            var previous = default(PdfToken);
            while (true)
            {
                var token = lexer.Next();
                if (token.Kind == PdfTokenKind.EndOfInput)
                    return -1;

                if (lexer.IsKeyword(token, "stream"u8))
                {
                    var streamData = lexer.Span[token.End..];
                    var endOfStream = streamData.IndexOf("endstream"u8);
                    var endOfObject = (endOfStream >= 0 ? streamData[..endOfStream] : streamData).IndexOf("endobj"u8);
                    if (endOfObject < 0 && endOfStream < 0)
                        return -1;

                    lexer.Position = token.End + (endOfObject >= 0 ? endOfObject : endOfStream + "endstream".Length);
                }
                else if (token.Kind == PdfTokenKind.Integer && lexer.IsKeyword(previous, "startxref"u8))
                {
                    lexer.SkipWhitespace();
                    if (lexer.Span[lexer.Position..].StartsWith("%%EOF"u8))
                        return lexer.Position + 5;

                    lexer.Position = token.End;
                }

                previous = token;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEndOfFileSeeds()
    {
        string[] texts =
        [
            "trailer << /Size 1 >> startxref 12 %%EOF", "% startxref 0 %%EOF\n startxref 1 %%EOF", "/X (startxref (0) %%EOF \\) ) startxref 1 %%EOF", "<00 startxref 0 %%EOF> startxref 1 %%EOF",
            "1 0 obj << >> stream startxref 0 %%EOF endstream endobj startxref 1\n%%EOF", "stream startxref 0 %%EOF endobj startxref 1\n%%EOF endstream", "stream endstrendobj startxref 1 %%EOF",
            "startxref % c\n 1 %%EO\n startxref +1 \n%%EOF", "startxref 1.5 %%EOF", "startxref",
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            foreach (byte padding in (byte[])[0, 1, 12, 30])
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"{i}-{padding}"), [padding, .. Encoding.Latin1.GetBytes(texts[i])]);
            }
        }
    }

    /// <summary>
    /// The input is a first number (its distance to the greatest one), a first and a last page, then a number of pages per
    /// document. The Bates numbers either are rejected and leave the documents unchanged, or are contiguous.
    /// </summary>
    [FuzzTarget("pdf-bates")]
    [FuzzSeedSource(nameof(GetBatesSeeds))]
    internal static void Bates(byte start, byte firstPageByte, byte lastPage, ReadOnlySpan<byte> data)
    {
        var firstPage = firstPageByte % 4;
        var documents = new List<PdfDocument>();
        foreach (var count in data[..Math.Min(data.Length, 6)])
        {
            var document = new PdfDocument();
            for (var i = 0; i < count % 5; i++)
            {
                document.Pages.Add(PdfSize.A5);
            }

            documents.Add(document);
        }

        var before = documents.Select(document => document.ToByteArray()).ToList();
        var options = new PdfHeaderFooterOptions
        {
            FooterCenter = "{bates}",
            FirstPageIndex = firstPage,
            LastPageIndex = lastPage == 0xFF ? null : lastPage == 0xFE ? int.MinValue : lastPage % 5,
            Bates = new PdfBatesNumbering { StartNumber = long.MaxValue - start },
        };
        IReadOnlyList<PdfBatesRange> ranges;
        try
        {
            ranges = PdfBates.Apply(documents, options);
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(documents.Zip(before).All(pair => pair.First.ToByteArray().AsSpan().SequenceEqual(pair.Second)), "Rejected Bates numbers changed a document");
            return;
        }

        var expected = long.MaxValue - start;
        FuzzAssert.Equal(documents.Count, ranges.Count, "A document has no range");
        foreach (var range in ranges)
        {
            FuzzAssert.Equal(expected, range.FirstNumber, "The numbers are not contiguous");
            FuzzAssert.True(range.LastNumber >= range.FirstNumber - 1, "A range ends before it starts");
            expected = unchecked(range.LastNumber + 1);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBatesSeeds()
    {
        yield return ("one-document", [0, 0, 0xFF, 2]);
        yield return ("last-number", [2, 0, 0xFF, 2, 1]);
        yield return ("several-documents", [1, 0, 0xFF, 2, 1]);
        yield return ("empty-document", [1, 0, 0xFF, 2, 0]);
        yield return ("page-range", [200, 1, 2, 4, 1, 3]);
        yield return ("no-page", [200, 3, 0xFE, 4, 1, 3]);
    }

    /// <summary>
    /// The input is changes of the pages and of their labels, three bytes each. The index and the label of each page, which
    /// the document keeps between the changes, are those of the list of pages and of a document that just read the labels.
    /// </summary>
    [FuzzTarget("pdf-page-labels")]
    [FuzzSeedSource(nameof(GetPageLabelSeeds))]
    internal static void PageLabels(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        var pages = new List<PdfPage>();
        for (var changes = 0; changes < 40 && data.Length > 0; changes++)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var first = FuzzReader.ReadByte(ref data);
            var second = FuzzReader.ReadByte(ref data);
            switch (kind % 7)
            {
                case 0 or 1:
                    pages.Insert(first % (pages.Count + 1), document.Pages.Insert(first % (pages.Count + 1), PdfSize.A5));
                    break;
                case 2 when pages.Count > 0:
                    var removed = pages[first % pages.Count];
                    document.Pages.RemoveAt(first % pages.Count);
                    pages.Remove(removed);
                    FuzzAssert.True(document.Pages.IndexOf(removed) == -1 && removed.Label is null, "A removed page is in the document");
                    break;
                case 3 when pages.Count > 0:
                    var moved = pages[first % pages.Count];
                    document.Pages.Move(first % pages.Count, second % pages.Count);
                    pages.Remove(moved);
                    pages.Insert(second % (pages.Count + 1), moved);
                    break;
                case 4:
                    document.PageLabels.Set(first % 8, new PdfPageLabel((PdfPageLabelStyle)(second % 6), prefix: second > 128 ? "P" : null, startNumber: 1 + second));
                    break;
                case 5:
                    document.PageLabels.Remove(first % 8);
                    break;
                case 6 when document.Catalog.Get<PdfDictionary>(PdfName.Create("PageLabels"))?.Get<PdfArray>(PdfName.Create("Nums")) is { Count: > 1 } nums:
                    // The object model: the start number of a range
                    ((PdfDictionary)nums.GetResolved(((first % (nums.Count / 2)) * 2) + 1))[PdfName.Create("St")] = PdfInteger.Get(1 + second);
                    break;
            }

            FuzzAssert.True(pages.Select(document.Pages.IndexOf).SequenceEqual(Enumerable.Range(0, pages.Count)), "The index of a page is not its position");
            var fresh = new PdfPageLabelCollection(document);
            FuzzAssert.True(pages.Select(page => page.Label).SequenceEqual(pages.Select((_, index) => fresh.GetLabel(index))), "The label of a page is not the one of the objects");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPageLabelSeeds()
    {
        yield return ("pages", [0, 0, 0, 0, 1, 0, 0, 0, 0, 3, 0, 2, 2, 1, 0, 0, 1, 0]);
        yield return ("labels", [0, 0, 0, 0, 1, 0, 0, 2, 0, 4, 0, 1, 4, 1, 200, 6, 1, 7, 5, 0, 0, 4, 2, 5, 3, 2, 0]);
        yield return ("letters", [0, 0, 0, 4, 0, 4, 6, 0, 200, 4, 0, 5, 2, 0, 0]);
    }

    /// <summary>The input is a PDF file, whose first page is removed: no object of the saved document has a destination on the page.</summary>
    [FuzzTarget("pdf-remove-page", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void RemovePage(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count == 0)
                return;

            var removed = document.Pages[0].Reference;
            document.Pages.RemoveAt(0);

            var pending = new Stack<PdfDictionary>();
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            if (document.Catalog.Get<PdfDictionary>(PdfNames.Outlines) is { } root)
            {
                pending.Push(root);
            }

            while (pending.TryPop(out var item))
            {
                if (!visited.Add(item))
                    continue;

                if (visited.Count > 1)
                {
                    FuzzAssert.False(item.Get<PdfArray>(PdfNames.Dest) is { Count: > 0 } destination && removed.Equals(destination[0]), "A bookmark goes to a removed page");
                }

                if (item.Get<PdfDictionary>(PdfNames.First) is { } child)
                {
                    pending.Push(child);
                }

                if (visited.Count > 1 && item.Get<PdfDictionary>(PdfNames.Next) is { } next)
                {
                    pending.Push(next);
                }
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: the repaired page tree cannot add a node
        }
    }

    /// <summary>
    /// The input is a PDF file, converted to PDF/A-2b: a converted document has no file associated with one of its pages
    /// that is a file PDF/A-2 does not embed (a file that is not a PDF).
    /// </summary>
    [FuzzTarget("pdf-pdfa-conversion", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void PdfAConversion(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            if (document.Pages.Count > 0)
            {
                // Only the page refers to the file
                var stream = new PdfStream(new PdfDictionary());
                stream.SetData("text"u8);
                document.Pages[0].Dictionary[PdfName.Create("AF")] = new PdfArray(document.Objects.Add(new PdfDictionary { [PdfName.Create("EF")] = new PdfDictionary { [PdfNames.F] = document.Objects.Add(stream) } }));
            }

            var result = document.ConvertToPdfA(PdfAConformance.PdfA2B);
            FuzzAssert.Equal(result.Succeeded, document.PdfAConformance == PdfAConformance.PdfA2B, "The conformance is not the result of the conversion");
            if (document.Pages.Count > 0)
            {
                FuzzAssert.False(document.Pages[0].Dictionary.ContainsKey(PdfName.Create("AF")), "The page is still associated with a file that is not PDF/A");
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (IsObjectNumberExhausted(ex))
        {
            // The file uses the highest object numbers: no object can be added
        }
    }

    /// <summary>The input is an ICC profile: the document it is the output profile of is converted to PDF/A only when a renderer can read the profile, and it is then saved.</summary>
    [FuzzTarget("pdf-pdfa-output-profile", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetOutputProfileSeeds))]
    [FuzzDictionary(nameof(PdfAOutputProfileTokens))]
    internal static void PdfAOutputProfile(ReadOnlySpan<byte> data)
    {
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5);
        var result = document.ConvertToPdfA(PdfAConformance.PdfA2B, new PdfAConversionOptions { OutputIntentProfile = data.ToArray() });
        if (!result.Succeeded)
            return;

        FuzzAssert.True(data.Length > 132 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data) == data.Length && data.Slice(36, 4).SequenceEqual("acsp"u8), "An output profile that is not complete is accepted");
        FuzzAssert.Equal(1, PdfDocument.Open(document.ToByteArray()).Catalog.Get<PdfArray>(PdfName.Create("OutputIntents"))?.Count, "The document does not have one output intent");
    }

    /// <summary>
    /// The input is a PDF file, converted to PDF/A-1b, PDF/A-4, PDF/A-4e and PDF/A-4f: the conformance is set only when
    /// the conversion succeeds, and a converted document is saved and read back with the version of PDF of its part,
    /// without the document information (PDF/A-4), and without optional content or embedded files (PDF/A-1).
    /// </summary>
    [FuzzTarget("pdf-pdfa-conversion-levels", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfAConversionLevelSeeds))]
    [FuzzDictionary(nameof(PdfAConversionTokens))]
    internal static void PdfAConversionLevels(ReadOnlySpan<byte> data)
    {
        var file = data.ToArray();
        foreach (var level in new[] { PdfAConformance.PdfA1B, PdfAConformance.PdfA4, PdfAConformance.PdfA4E, PdfAConformance.PdfA4F })
        {
            try
            {
                var document = PdfDocument.Open(file, ReadOptions);
                var result = document.ConvertToPdfA(level);
                FuzzAssert.Equal(result.Succeeded, document.PdfAConformance == level, "The conformance is not the result of the conversion");
                if (!result.Succeeded)
                    continue;

                var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);
                if (level == PdfAConformance.PdfA1B)
                {
                    FuzzAssert.Equal(PdfVersion.Pdf14, read.Version, "A PDF/A-1 document is not a PDF 1.4 document");
                    FuzzAssert.False(read.Catalog.ContainsKey(PdfName.Create("OCProperties")), "A PDF/A-1 document has optional content");
                    FuzzAssert.Equal(0, read.EmbeddedFiles.Count, "A PDF/A-1 document has embedded files");
                }
                else
                {
                    FuzzAssert.Equal(PdfVersion.Pdf20, read.Version, "A PDF/A-4 document is not a PDF 2.0 document");
                    FuzzAssert.True(read.Trailer[PdfNames.Info] is null, "A PDF/A-4 document has a document information dictionary");
                }
            }
            catch (PdfException)
            {
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
            {
                // The file uses the highest object numbers: no object can be added
            }
        }
    }

    /// <summary>The PDF files of the seeds, and the documents of the tests of the conversion to PDF/A-1 and PDF/A-4.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetPdfAConversionLevelSeeds()
    {
        foreach (var seed in GetSeeds(".pdf"))
        {
            yield return seed;
        }

        yield return ("transparency-without-effect", CreatePdfASeed(
            "q /GS0 gs 10 0 0 10 0 0 cm /Im0 Do Q",
            "<< /ExtGState << /GS0 << /ca 1 /CA 1 /BM [/Normal /Multiply] /SMask /None >> >> /XObject << /Im0 5 0 R >> >>",
            pageEntries: "/Group << /S /Transparency /CS /DeviceRGB >>",
            catalogEntries: "",
            PdfASeedStream("\u00124Vx\u009A¼", "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 16 /SMask 6 0 R"),
            PdfASeedStream("àê", "/Type /XObject /Subtype /Image /Width 3 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 1")));
        yield return ("transparency", CreatePdfASeed("q /GS0 gs 0 0 10 10 re f Q", "<< /ExtGState << /GS0 << /ca 0.5 /BM /Multiply >> >> >>", pageEntries: "/Group << /S /Transparency >>", catalogEntries: ""));
        yield return ("optional-content", CreatePdfASeed(
            "/OC /L0 BDC 0 0 10 10 re f EMC /Fm Do",
            "<< /Properties << /L0 5 0 R >> /XObject << /Fm 6 0 R >> >>",
            pageEntries: "",
            catalogEntries: "/OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >>",
            "<< /Type /OCG /Name (Layer) >>",
            PdfASeedStream("", "/Type /XObject /Subtype /Form /BBox [0 0 1 1] /OC 7 0 R"),
            "<< /Type /OCMD /OCGs [5 0 R] /P /AllOff >>"));
        yield return ("actions-and-files", CreatePdfASeed(
            "",
            "<< >>",
            pageEntries: "/Annots [5 0 R 6 0 R] /PresSteps << >> /AA << /O << /S /JavaScript /JS (1) >> >>",
            catalogEntries: "/Version /1.7 /AA << /WC << /S /JavaScript /JS (1) >> >> /Requirements [] /Names << /EmbeddedFiles << /Names [(data.csv) 7 0 R] >> >>",
            "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /F 4 /AA << /E << /S /JavaScript /JS (1) >> /PO << /S /JavaScript /JS (2) >> /X << /S /Launch /F (a.exe) >> >> >>",
            "<< /Type /Annot /Subtype /FileAttachment /Rect [20 20 36 40] /FS 7 0 R >>",
            "<< /Type /Filespec /F (data.csv) /EF << /F 8 0 R >> >>",
            PdfASeedStream("a,b", "/Type /EmbeddedFile")));
        yield return ("font-subset", CreatePdfASeed(
            "BT /F1 12 Tf 10 10 Td <0001> Tj ET",
            "<< /Font << /F1 5 0 R >> >>",
            pageEntries: "",
            catalogEntries: "",
            "<< /Type /Font /Subtype /Type0 /BaseFont /ABCDEF+Noto /Encoding /Identity-H /DescendantFonts [6 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /ABCDEF+Noto /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 7 0 R /CIDToGIDMap /Identity >>",
            "<< /Type /FontDescriptor /FontName /ABCDEF+Noto /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile2 8 0 R >>",
            PdfASeedStream("", "")));
    }

    /// <summary>Writes a document of one page whose objects are numbered from 5, without cross-reference table: the reader rebuilds it.</summary>
    private static byte[] CreatePdfASeed(string content, string resources, string pageEntries, string catalogEntries, params string[] objects)
    {
        var builder = new StringBuilder("%PDF-1.7\n");
        builder.Append("1 0 obj\n<< /Type /Catalog /Pages 2 0 R ").Append(catalogEntries).Append(" >>\nendobj\n");
        builder.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        builder.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources ").Append(resources).Append(" /Contents 4 0 R ").Append(pageEntries).Append(" >>\nendobj\n");
        builder.Append("4 0 obj\n").Append(PdfASeedStream(content, "")).Append("\nendobj\n");
        for (var i = 0; i < objects.Length; i++)
        {
            builder.Append((5 + i).ToString(CultureInfo.InvariantCulture)).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        builder.Append("trailer\n<< /Root 1 0 R >>\n%%EOF\n");
        return Encoding.Latin1.GetBytes(builder.ToString());
    }

    /// <summary>Writes a stream object whose characters are the bytes of the data.</summary>
    private static string PdfASeedStream(string data, string entries) => "<< " + entries + " /Length " + data.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n" + data + "\nendstream";

    private static IEnumerable<(string Name, byte[] Data)> GetOutputProfileSeeds()
    {
        var srgb = Imaging.Metadata.IccProfile.Srgb.Data.ToArray();
        yield return ("srgb", srgb);
        yield return ("gray", Imaging.Metadata.IccProfile.SrgbGray.Data.ToArray());
        yield return ("cmyk", Imaging.Metadata.IccProfile.Cgats001CompatibleCmyk.Data.ToArray());
        yield return ("truncated", srgb[..^4]);
        yield return ("header", [0, 0, 0, 20, 0, 0, 0, 0, 2, 0, 0, 0, .. "prtrRGB "u8]);
    }

    /// <summary>
    /// The input is seven option bytes, then the text of a watermark added to a document of three pages rotated by 0, 90
    /// and 180 degrees: the position, the tiling and the placement; the first page; the last page (255 for none); the
    /// margin; the font size (0 for none); the spacing of the tiles (0 for none); the rotation (0 for none). The watermark
    /// either throws <see cref="ArgumentException"/> and leaves the document unchanged, or writes a document that reads
    /// back with the same pages, the pages outside the range unchanged and those of the range marked.
    /// </summary>
    [FuzzTarget("pdf-watermark")]
    [FuzzSeedSource(nameof(GetWatermarkSeeds))]
    [FuzzDictionary(nameof(WatermarkTokens))]
    internal static void Watermark(byte options, byte firstPage, byte lastPage, byte margin, byte fontSize, byte tileSpacing, byte rotation, string text)
    {
        var document = new PdfDocument();
        for (var i = 0; i < 3; i++)
        {
            document.Pages.Add(PdfSize.A5).Rotation = i * 90;
        }

        var before = document.ToByteArray();
        var contents = document.Pages.Select(page => page.GetContentData()).ToArray();
        PdfWatermarkOptions watermark;
        try
        {
            // The negative values of the margin and the spacing are invalid
            watermark = new PdfWatermarkOptions
            {
                Position = (PdfWatermarkPosition)((options & 0x0F) % 10),
                IsTiled = (options & 0x10) != 0,
                Placement = (options & 0x20) != 0 ? PdfContentPlacement.Under : PdfContentPlacement.Over,
                FirstPageIndex = firstPage & 3,
                LastPageIndex = lastPage == 0xFF ? null : lastPage & 3,
                Margin = (sbyte)margin,
                FontSize = fontSize == 0 ? null : fontSize / 2.0,
                TileSpacing = tileSpacing == 0 ? null : (sbyte)tileSpacing,
                Rotation = rotation == 0 ? null : (sbyte)rotation * 3,
            };
            document.AddWatermark(text, watermark);
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(document.ToByteArray().AsSpan().SequenceEqual(before), "A rejected watermark changed the document");
            return;
        }

        var read = PdfDocument.Open(document.ToByteArray());
        FuzzAssert.Equal(3, read.Pages.Count, "The watermarked document lost pages");
        var last = Math.Min(watermark.LastPageIndex ?? 2, 2);
        for (var i = 0; i < 3; i++)
        {
            var content = read.Pages[i].GetContentData();
            if (i < watermark.FirstPageIndex || i > last)
            {
                FuzzAssert.True(content.AsSpan().SequenceEqual(contents[i]), "A page outside the range changed");
            }
            else
            {
                // Helvetica Bold and the sizes of the input keep the steps of a tiled watermark far above the smallest one written
                FuzzAssert.True(System.Text.Encoding.Latin1.GetString(content).Contains("/Artifact", StringComparison.Ordinal), "A page of the range has no watermark");
            }
        }
    }

    /// <summary>
    /// The input is an option byte (the page size, the alignment, the columns, the hyphenation, the font), then a text whose lines
    /// are blocks: a heading (<c>#</c>), a list item (<c>-</c>), a table row (<c>|</c>), a rule (<c>---</c>), a drawing (<c>@</c>), an image
    /// (<c>!</c>), or a paragraph; a cell can also be a drawing or an image. The text is laid out without an exception, the lines, the
    /// images and the drawings are inside the margins, each of them is drawn once, and the document reads back with its tags.
    /// </summary>
    [FuzzTarget("pdf-flow-layout")]
    [FuzzSeedSource(nameof(GetFlowLayoutSeeds))]
    [FuzzDictionary(nameof(FlowLayoutTokens))]
    internal static void FlowLayout(byte options, string input)
    {
        var font = (options & 128) == 0 ? PdfFont.GetStandardFont(PdfStandardFont.Helvetica) : TextWrappingFonts.Value[^2];

        // The characters of the font: the others are an argument error of the caller
        var text = new string([.. input.Take(4000).Where(c => c is '\n' || (c >= ' ' && font.CanEncode(c.ToString())))]);
        var size = (options & 1) == 0 ? new PdfSize(200, 220) : PdfSize.A5;
        var alignment = (PdfTextAlignment)((options >> 1) & 3);
        // The words that do not fit are hyphenated with the dictionary of English
        var flow = new PdfFlowDocument(new PdfFlowOptions { Font = font, PageSize = size, MarginLeft = 20, MarginRight = 20, MarginTop = 20, MarginBottom = 20, Footer = (page, count) => $"{page}/{count}", Language = "en-US", Hyphenate = (options & 64) != 0 });
        var style = new PdfParagraphStyle { Alignment = alignment };
        var image = PdfImage.FromBilevel([0x50, 0xA0], 4, 2);
        var expected = new FlowContent();
        var drawingCount = 0;

        // A drawing whose size comes from the line: it is scaled down to its column and to a page
        void AddDrawing(PdfFlowContainer container, string line, bool isRepeated)
        {
            var drawingWidth = 1 + (line.Length * 37 % 500);
            var drawingHeight = 1 + (line.Length * 53 % 900);
            expected.Drawings += isRepeated ? 0 : 1;
            container.Drawing(drawingWidth, drawingHeight, context =>
            {
                var bounds = context.Bounds;
                CheckIsInsideMargins(bounds, "A drawing");
                FuzzAssert.True(context.Scale is > 0 and <= 1 && Math.Abs((bounds.Width / context.Scale) - drawingWidth) < 1e-6, $"The scale of a drawing is not the one of its box: {context.Scale} {bounds}");
                context.Content.Rectangle(bounds).Fill();
                drawingCount += isRepeated ? 0 : 1;
            }, line.Length % 2 == 0 ? line : null);
        }

        void AddImage(PdfFlowContainer container, string line)
        {
            expected.Images++;
            container.Image(image, "An image", 1 + (line.Length * 97 % 1200));
        }

        void CheckIsInsideMargins(PdfRectangle bounds, string name)
            => FuzzAssert.True(bounds.Left >= 19.99 && bounds.Right <= size.Width - 19.99 && bounds.Bottom >= 19.99 && bounds.Top <= size.Height - 19.99, $"{name} is outside of the margins: {bounds}");

        void AddBlocks(PdfFlowContainer container, IEnumerable<string> lines)
        {
            var items = new List<string>();
            var rows = new List<string[]>();
            void Flush()
            {
                if (items.Count > 0)
                {
                    container.List([.. items], ordered: (options & 8) != 0);
                    for (var i = 0; i < items.Count; i++)
                    {
                        expected.Add((options & 8) != 0 ? $"{i + 1}." : "•");
                        expected.Add(items[i]);
                    }

                    items.Clear();
                }

                if (rows.Count > 0)
                {
                    container.Table(table =>
                    {
                        // The first row gives the columns; the cells of a longer row do not fit
                        table.HeaderRow(cells => AddCells(cells, rows[0], isHeader: true));
                        foreach (var row in rows.Skip(1))
                        {
                            table.Row(cells => AddCells(cells, row, isHeader: false));
                        }

                        void AddCells(PdfFlowRowBuilder cells, string[] row, bool isHeader)
                        {
                            for (var i = 0; i < row.Length; i++)
                            {
                                var cell = row[i];
                                var rowSpan = !isHeader && i == 0 && row.Length < rows[0].Length ? 2 : 1;
                                if (cell.StartsWith('@', StringComparison.Ordinal))
                                {
                                    cells.Cell(content => AddDrawing(content, cell, isHeader), rowSpan: rowSpan);
                                }
                                else if (cell.StartsWith('!', StringComparison.Ordinal))
                                {
                                    cells.Cell(content => AddImage(content, cell), rowSpan: rowSpan);
                                }
                                else
                                {
                                    expected.Add(cell);
                                    cells.Cell(cell, rowSpan: rowSpan);
                                }
                            }
                        }
                    });
                    rows.Clear();
                }
            }

            foreach (var line in lines)
            {
                if (line.StartsWith("- ", StringComparison.Ordinal))
                {
                    items.Add(line[2..]);
                    continue;
                }

                if (line.StartsWith('|', StringComparison.Ordinal))
                {
                    rows.Add(line.Split('|', StringSplitOptions.RemoveEmptyEntries).Take(8).DefaultIfEmpty("").ToArray());
                    continue;
                }

                Flush();
                if (line == "---")
                {
                    container.Rule();
                }
                else if (line.StartsWith('@', StringComparison.Ordinal))
                {
                    AddDrawing(container, line, isRepeated: false);
                }
                else if (line.StartsWith('!', StringComparison.Ordinal))
                {
                    AddImage(container, line);
                }
                else if (line.StartsWith('#', StringComparison.Ordinal))
                {
                    expected.Add(line.TrimStart('#'));
                    container.Heading(Math.Clamp(line.TakeWhile(c => c == '#').Count(), 1, 6), line.TrimStart('#'));
                }
                else
                {
                    expected.Add(line);
                    container.Paragraph(line, style);
                }
            }

            Flush();
        }

        var lines = text.Split('\n');
        if ((options & 16) != 0)
        {
            flow.TableOfContents();
        }

        PdfDocument document;
        try
        {
            // Table throws when the cells of a row do not fit the columns
            if ((options & 32) != 0)
            {
                flow.Columns(2, 10, columns => AddBlocks(columns, lines));
            }
            else
            {
                AddBlocks(flow, lines);
            }

            document = flow.Build();
        }
        catch (ArgumentException ex) when (ex.Message.Contains("do not fit", StringComparison.Ordinal))
        {
            return;
        }

        var read = PdfDocument.Open(document.ToByteArray());
        FuzzAssert.Equal(document.Pages.Count, read.Pages.Count, "The pages of the flow document did not read back");
        FuzzAssert.True(read.StructureTree.Exists, "The flow document is not tagged");
        foreach (var page in read.Pages.Take(16))
        {
            foreach (var line in page.ExtractTextLayout().Lines)
            {
                // The glyphs of a line can go a little beyond its box (accents, the footer in the margin). A word of one character
                // cannot be broken: its glyph can be wider than the cell of a narrow column (8 columns in a column of the page). The
                // extraction can join the words of the cells of a row in one line, so the words are checked, not the line. It can
                // also join the glyphs of two such cells in one word when the first glyph overlaps the next cell, or ends just before
                // the glyph of the next cell: the layout does not kern, so the glyphs of one of its words touch each other, and the
                // word is split where a glyph does not start at the end of the previous one.
                foreach (var word in line.Words)
                {
                    // The invisible characters, such as the marks of the directions, have a glyph without advance: its box is not one
                    // of the text
                    foreach (var part in SplitOverlappingGlyphs([.. word.Glyphs.Where(glyph => !glyph.Text.All(c => char.GetUnicodeCategory(c) is UnicodeCategory.Format))]))
                    {
                        var left = part.Min(glyph => glyph.Bounds.Left);
                        var right = part.Max(glyph => glyph.Bounds.Right);
                        var partText = string.Concat(part.Select(glyph => glyph.Text));

                        // A mark is placed on its letter, but its box starts at the origin of its glyph, whose outline is on
                        // the left of it: the box can be after the end of the line
                        var tolerance = partText.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark) ? 12 : 1;
                        FuzzAssert.True((left >= 20 - tolerance && right <= size.Width - 20 + tolerance) || partText.Count(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) is not UnicodeCategory.Format) <= 1, $"A line is outside of the margins: {line.Text} {word.Text} {partText} [{left} {right}]");
                    }
                }

                FuzzAssert.True(line.Bounds.Bottom >= 0 && line.Bounds.Top <= size.Height, $"A line is outside of the page: {line.Text} {line.Bounds}");
            }

            foreach (var occurrence in page.GetImages())
            {
                CheckIsInsideMargins(occurrence.Bounds, "An image");
            }
        }

        // Each text, image and drawing is drawn once. The table of contents has the text of the headings again
        FuzzAssert.Equal(expected.Drawings, drawingCount, "The drawings are not drawn once");
        if ((options & 16) == 0)
        {
            expected.CheckIsDrawnOnce(read);
        }
    }

    private static List<List<PdfTextGlyph>> SplitOverlappingGlyphs(IReadOnlyList<PdfTextGlyph> glyphs)
    {
        var parts = new List<List<PdfTextGlyph>>();
        foreach (var glyph in glyphs)
        {
            if (parts.Count == 0 || Math.Abs(glyph.Bounds.Left - parts[^1][^1].Bounds.Right) > 0.01)
            {
                parts.Add([]);
            }

            parts[^1].Add(glyph);
        }

        return parts;
    }

    /// <summary>
    /// The input is a PDF file. The layout of its pages has nodes in bounds, and tagging the document does not change what
    /// its first page shows (only marked-content operators are added): the rendering is the same, the document reads back
    /// with a structure tree, and it cannot be tagged twice.
    /// </summary>
    [FuzzTarget("pdf-auto-tag", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void AutoTag(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data.ToArray(), new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 });
            if (document.Pages.Count is 0 or > 8 || document.StructureTree.Exists)
                return;

            foreach (var page in document.ExtractLayout())
            {
                foreach (var node in page.Nodes)
                {
                    FuzzAssert.True(double.IsFinite(node.Bounds.Width) && node.Bounds.Width >= 0, $"The bounds of a {node.Kind} are not valid");
                    FuzzAssert.True(node.Kind != PdfLayoutNodeKind.Heading || node.Level is >= 1 and <= 6, "The level of a heading is out of range");
                }
            }
        }
        catch (PdfException)
        {
            return;
        }

        Imaging.Rgba32[] before;
        try
        {
            using var image = Rendering.PdfRenderer.RenderPage(document.Pages[0], RenderOptions);
            before = Pixels(image);
        }
        catch (PdfException)
        {
            return;
        }

        PdfAutoTagResult result;
        try
        {
            result = document.AutoTag();
        }
        catch (PdfException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // Already marked as tagged
            return;
        }

        byte[] saved;
        try
        {
            saved = document.ToByteArray();
        }
        catch (PdfResourceLimitException)
        {
            // The save reads the objects that were not used yet: one of them can exceed a limit of the read options
            return;
        }

        var read = PdfDocument.Open(saved, new PdfReadOptions { MaxDecodedStreamLength = 1 << 20 });
        FuzzAssert.True(read.StructureTree.Exists, "The tagged document has no structure tree");
        var figures = new Stack<PdfStructureElement>(read.StructureTree.Elements);
        var figureCount = 0;
        while (figures.TryPop(out var element))
        {
            figureCount += element.Type == "Figure" ? 1 : 0;
            foreach (var child in element.Children)
            {
                figures.Push(child);
            }
        }

        FuzzAssert.Equal(result.Figures, figureCount, "The figures of the structure tree are not those of the result");
        foreach (var page in read.Pages)
        {
            CheckMarkedContentIdentifiers(page);
        }

        using (var image = Rendering.PdfRenderer.RenderPage(read.Pages[0], RenderOptions))
        {
            FuzzAssert.True(Pixels(image).AsSpan().SequenceEqual(before), "Tagging the document changed what its first page shows");
        }

        var tagged = false;
        try
        {
            read.AutoTag();
        }
        catch (InvalidOperationException)
        {
            tagged = true;
        }

        FuzzAssert.True(tagged, "A tagged document was tagged again");
    }

    /// <summary>
    /// The input is the content of a page with a font, a Type 3 font, an image, a shading and two forms, one of which paints text
    /// outside its bounding box and itself. The
    /// document that loses the content of an area is read back, a text that loses nothing has no glyph whose box is in the
    /// area, and the resources that retain removed content are streams.
    /// </summary>
    [FuzzTarget("pdf-redaction")]
    [FuzzSeedSource(nameof(GetRedactionSeeds))]
    [FuzzDictionary(nameof(RedactionTokens))]
    internal static void Redaction(ReadOnlySpan<byte> data)
    {
        if (data.Length > 4096)
            return;

        var content = data.ToArray();
        var document = CreateRedactionDocument(content);
        AddStructure(document);
        try
        {
            var area = new PdfRectangle(20, 20, 60, 120);
            var result = document.Pages[0].Redact([area], new PdfRedactionOptions { FillColor = null });
            var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);

            // The displacements of the removed glyphs are written with a bounded precision: only the glyphs well inside are checked
            // (a replacement text is a glyph whose box is the union of the boxes of the glyphs it replaces)
            if (result.RemovedGlyphCount == 0 && data.IndexOf("Span"u8) < 0 && data.IndexOf("Actual"u8) < 0)
            {
                foreach (var glyph in read.Pages[0].ExtractTextLayout().Lines.SelectMany(line => line.Glyphs))
                {
                    var box = glyph.Bounds;
                    FuzzAssert.False(box.Left < area.Right - 1 && box.Right > area.Left + 1 && box.Bottom < area.Top - 1 && box.Top > area.Bottom + 1, $"The glyph '{glyph.Text}' is in the redacted area");
                }
            }

            // The image of the resources, which can be decoded, loses pixels when it is painted in the area, even by a form that clips it
            if (result.RedactedImageCount == 0)
            {
                foreach (var image in read.Pages[0].GetImages())
                {
                    var box = image.Bounds;
                    FuzzAssert.False(!image.IsInline && image.Matrix is { B: 0, C: 0 } && box.Left < area.Right - 1 && box.Right > area.Left + 1 && box.Bottom < area.Top - 1 && box.Top > area.Bottom + 1, "An image in the redacted area lost no pixel");
                }
            }

            // A content that changes loses what no reader shows: the properties of the marked-content points, and the strings
            // and the dictionaries of the operators that take none
            if (result.RemovedGlyphCount > 0)
            {
                var reader = new ContentStreamReader(read.Pages[0].GetContentData());
                var operands = new List<PdfObject>();
                while (reader.TryRead(operands, out var name))
                {
                    FuzzAssert.False(name == "DP", "The properties of a marked-content point stay");
                    FuzzAssert.False(name is not ("Tj" or "TJ" or "'" or "\"" or "BI" or "BMC" or "BDC" or "MP") && operands.Exists(operand => operand is PdfString or PdfDictionary), $"The operator '{name}' keeps an operand that it does not use");
                }
            }

            foreach (var reference in result.FindRetainedResources())
            {
                FuzzAssert.True(reference.Resolve() is PdfStream, "A retained resource is not a stream");
            }

            var retained = result.FindRetainedResources().Count;
            document.Catalog.Remove(PdfNames.StructTreeRoot);
            FuzzAssert.Equal(result.FindRetainedResources().Count, retained, "The structure keeps content that is removed from the page");
        }
        catch (PdfException)
        {
            return;
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
            // A displacement of a removed glyph beyond the numbers of a file
            return;
        }
    }

    private static PdfDocument CreateRedactionDocument(byte[] content)
    {
        var document = new PdfDocument();
        var font = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfName.Create("Type1"), [PdfNames.BaseFont] = PdfName.Create("Courier") });
        var type3 = document.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.Type3,
            [PdfName.Create("FontBBox")] = PdfArray.FromNumbers([0, 0, 0, 0]),
            [PdfName.Create("FontMatrix")] = PdfArray.FromNumbers([0.001, 0, 0, 0.001, 0, 0]),
            [PdfNames.Encoding] = new PdfDictionary { [PdfNames.Differences] = new PdfArray(PdfInteger.Get(83), PdfName.Create("a")) },
            [PdfNames.CharProcs] = new PdfDictionary { [PdfName.Create("a")] = document.Objects.Add(new PdfStream(new PdfDictionary(), content)) },
            [PdfName.Create("FirstChar")] = PdfInteger.Get(83),
            [PdfName.Create("LastChar")] = PdfInteger.Get(83),
            [PdfName.Create("Widths")] = PdfArray.FromNumbers([500]),
            [PdfNames.Resources] = new PdfDictionary(),
        });
        // A font that is not a standard one, without widths: the position of what follows its glyphs is not known
        var noWidths = document.Objects.Add(new PdfDictionary { [PdfNames.Type] = PdfNames.Font, [PdfNames.Subtype] = PdfNames.TrueType, [PdfNames.BaseFont] = PdfName.Create("Custom"), [PdfNames.Encoding] = PdfName.Create("WinAnsiEncoding") });
        var fonts = new PdfDictionary { [PdfName.Create("F1")] = font, [PdfName.Create("F2")] = type3, [PdfName.Create("F3")] = noWidths };
        var form = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Form,
                [PdfName.Create("BBox")] = PdfArray.FromNumbers([0, 0, 200, 200]),
                [PdfNames.Resources] = new PdfDictionary { [PdfNames.Font] = fonts },
            },
            "BT /F1 10 Tf 10 30 Td (form) Tj ET"u8));
        var clippedResources = new PdfDictionary { [PdfNames.Font] = fonts };
        var clippedForm = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Form,
                [PdfName.Create("BBox")] = PdfArray.FromNumbers([0, 0, 10, 10]),
                [PdfNames.Resources] = clippedResources,
            },
            "BT /F1 10 Tf 10 30 Td (form) Tj ET /Fm1 Do /Fm2 Do /Fm3 Do q 50 0 0 50 20 20 cm /Im1 Do Q"u8));
        var image = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Image,
                [PdfName.Create("Width")] = PdfInteger.Get(1),
                [PdfName.Create("Height")] = PdfInteger.Get(1),
                [PdfName.Create("ColorSpace")] = PdfName.Create("DeviceGray"),
                [PdfName.Create("BitsPerComponent")] = PdfInteger.Get(8),
            },
            [0]));

        // A form that uses the resources of the content that paints it
        var inheritingForm = document.Objects.Add(new PdfStream(
            new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.XObject,
                [PdfNames.Subtype] = PdfNames.Form,
                [PdfName.Create("BBox")] = PdfArray.FromNumbers([0, 0, 200, 200]),
            },
            "q 10 0 0 10 10 10 cm /Im1 Do Q BT /F1 10 Tf 10 30 Td (form) Tj ET /Fm1 Do"u8));
        var xobjects = new PdfDictionary { [PdfName.Create("Fm1")] = form, [PdfName.Create("Fm2")] = clippedForm, [PdfName.Create("Fm3")] = inheritingForm, [PdfName.Create("Im1")] = image };
        clippedResources[PdfNames.XObject] = xobjects;
        var page = document.Pages.Add(new PdfSize(200, 200));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.Font] = fonts,
            [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Fm1")] = form, [PdfName.Create("Fm2")] = clippedForm, [PdfName.Create("Fm3")] = inheritingForm, [PdfName.Create("Im1")] = image },
            [PdfNames.Shading] = new PdfDictionary { [PdfName.Create("Sh1")] = PdfShading.Axial(PdfDeviceColorSpace.Gray, 0, 0, 200, 0, PdfFunction.Exponential([0], [1])).GetReference(document) },
        };
        page.Dictionary[PdfNames.Contents] = document.Objects.Add(new PdfStream(new PdfDictionary(), content));
        return document;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRedactionSeeds()
    {
        string[] seeds =
        [
            "BT /F1 10 Tf -6 Tc 10 100 Td (SECRET) Tj ET",
            "BT /F1 10 Tf -20 Tc 82 100 Td (SECRET) Tj ET",
            "BT /F1 12 Tf 2 Tc 110 Tz 10 100 Td [(AB) -250 (CD)] TJ (EF) Tj ET",
            "BT /F1 10 Tf 14 TL 3 Tr 10 150 Td (secret) Tj 0 Tr (top) ' 1 0 (bottom) \" ET",
            "BT /F1 20 Tf 1 Tr 8 w 70 100 Td (l) Tj ET",
            "BT /F2 20 Tf 10 100 Td (SSS) Tj ET 0 0 d0 -500 0 400 400 re f",
            "BT /F1 10 Tf 14 TL 10 150 Td 1 0 -260 (bottom) \" ET",
            "q 1 0 0 1 10 10 cm /Fm1 Do Q q 1 0 0 1 100 100 cm /Fm1 Do Q",
            "/Fm2 Do q 1 0 0 1 10 10 cm /Fm2 Do Q 500 Ts 1 0 0 1 100 100 cm /Fm2 Do",
            "2 0 0 2 0 0 cm q /Fm3 Do Q Q 100 0 0 100 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 00> EI q",
            "q 50 0 0 50 0 0 cm /Im1 Do Q 20 20 20 20 re f 0 0 m 200 200 l S",
            "q 30 30 10 10 re W n /Sh1 sh Q q 100 0 50 50 re W n /Sh1 sh Q /Sh1 sh",
            "q BT 7 Tr /F1 24 Tf 20 100 Td (SEC) Tj [(RE) 10 (T)] TJ ( ) Tj ET 0 0 200 200 re f Q",
            "q BT 7 Tr /F1 24 Tf 20 100 Td (SECRET) Tj 0 40 Td (KEPT) Tj ET /Sh1 sh Q",
            "BT /F1 10 Tf 10 100 Td (ab) Tj (secret) Tj [(re) 100 (t)] TJ (z) Tj 0 -14 Td (next) Tj ET",
            "/Fm3 Do /Fm3 Do /Fm2 Do /Fm2 Do q 50 0 0 50 20 20 cm /Im1 Do /Im1 Do Q",
            "0 0 200 200 re 40 40 100 100 re f* 0 1 -1 0 200 0 cm 30 30 100 100 re f",
            "BT /F3 10 Tf 5 100 Td (Public SECRET) Tj /F1 10 Tf (next) Tj 0 40 Td (kept) Tj ET",
            "BT /F1 10 Tf 5 60 Td (ab) Tj /F3 12 Tf 2 Tc [(c) -900 (d)] TJ -100 Tz (left) Tj T* (line) ' ET",
            "BT /F3 10 Tf 0 1 -1 0 40 5 Tm (up) Tj 0.7 0.7 -0.7 0.7 0 0 Tm (diagonal) Tj 7 Tr (clip) Tj ET 0 0 200 200 re f",
            "/Span << /MCID 1 /Private (SECRET) >> BDC BT /F1 10 Tf 30 100 Td (a) Tj ET EMC /Point << /V (SECRET) >> DP /Point /P1 DP BX (SECRET) << /V 1 >> foo EX (SECRET) q [(SECRET) 1] Q",
        ];
        return seeds.Select((seed, index) => FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"redaction-{index}"), seed));
    }

    private static Imaging.Rgba32[] Pixels(Imaging.Image<Imaging.Rgba32> image)
    {
        // A copy of the rows: the indexer of the frame takes a lease for each pixel
        var result = new Imaging.Rgba32[image.Width * image.Height];
        image.Frames[0].CopyPixelDataTo(result);
        return result;
    }

    /// <summary>
    /// The input is a CMap (9.7.5): a ToUnicode CMap, or the encoding of a composite font. The input is then read as a
    /// string of codes with it: each code is one to four bytes of the string, whose value is those bytes, and a CMap read
    /// again from the same bytes gives the same codes, texts and CIDs.
    /// </summary>
    [FuzzTarget("pdf-cmap")]
    [FuzzSeedSource(nameof(GetCMapSeeds))]
    [FuzzDictionary(nameof(CMapTokens))]
    internal static void CMapTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        CMap cmap;
        CMap again;
        try
        {
            // The second one is read with the CMap it uses
            var stream = new PdfStream(new PdfDictionary(), bytes);
            var cache = new DerivedObjectCache();
            var first = CMap.Get(stream, cache);
            var second = CMap.Get(new PdfStream(new PdfDictionary { [PdfName.Create("UseCMap")] = stream }, bytes), new DerivedObjectCache());
            FuzzAssert.True(ReferenceEquals(first, CMap.Get(stream, cache)), "The CMap of a stream is read twice");
            if (first is null || second is null)
                return;

            (cmap, again) = (first, second);
        }
        catch (PdfException)
        {
            return;
        }

        var remaining = data;
        for (var count = 0; !remaining.IsEmpty && count < 4096; count++)
        {
            var (code, length) = cmap.ReadCode(remaining);
            FuzzAssert.True(length is >= 1 and <= 4 && length <= remaining.Length, "A code is not one to four bytes of the string");
            uint value = 0;
            foreach (var b in remaining[..length])
            {
                value = (value << 8) | b;
            }

            FuzzAssert.Equal(value, code, "The value of a code is not its bytes");
            FuzzAssert.Equal((code, length), again.ReadCode(remaining), "A CMap read again splits the string into other codes");
            FuzzAssert.Equal(cmap.GetUnicode(code, length), again.GetUnicode(code, length), "A CMap read again gives another text");
            FuzzAssert.Equal(cmap.GetCid(code, length), again.GetCid(code, length), "A CMap read again gives another CID");
            remaining = remaining[length..];
        }
    }

    /// <summary>
    /// A bilevel image read from the input, encoded with JBIG2 (a generic region, template 0, typical prediction) and
    /// decoded: every pixel is the pixel of the image (the decoded samples are 1 for white). The input is a byte of width
    /// (1 to 300 pixels, most rows ending inside a byte) and one of height (1 to 64), then the rows, one bit per pixel, the
    /// missing bytes white.
    /// </summary>
    [FuzzTarget("pdf-jbig2-round-trip")]
    [FuzzSeedSource(nameof(GetJbig2RoundTripSeeds))]
    [FuzzDictionary(nameof(Jbig2Tokens))]
    internal static void Jbig2RoundTrip(byte widthByte, byte heightByte, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte * 300 / 256);
        var height = 1 + (heightByte % 64);
        var stride = (width + 7) / 8;
        var bitmap = new byte[stride * height];
        data[..Math.Min(data.Length, bitmap.Length)].CopyTo(bitmap);

        var encoded = Filters.Jbig2.Jbig2Encoder.Encode(bitmap, width, height);
        var decoded = Filters.Jbig2Filter.Decode(encoded, parameters: null, limit: 1 << 24);
        FuzzAssert.Equal(bitmap.Length, decoded.Length, "The decoded image has another size");
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * stride) + (x >> 3);
                var mask = 0x80 >> (x & 7);
                FuzzAssert.True(((bitmap[index] & mask) != 0) == ((decoded[index] & mask) == 0), $"The pixel ({x}, {y}) of a {width} x {height} image is not the pixel of the image");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJbig2RoundTripSeeds()
    {
        // The sizes of the tests of the encoder: a pixel, a row of whole bytes, rows ending inside a byte, and a wide image
        // with white and repeated rows (typical prediction); then strokes like the glyphs of a scan
        yield return ("one-pixel", [0, 0, 0x80]);
        yield return ("whole-bytes", [7, 2, 0xA5, 0x5A, 0xFF]);
        yield return ("partial-bytes", [65, 40, .. Enumerable.Range(0, 400).Select(i => (byte)(i * 37))]);
        yield return ("typical-rows", [255, 9, .. new byte[38], .. Enumerable.Repeat((byte)0x3C, 38), .. Enumerable.Repeat((byte)0x3C, 38), .. new byte[38]]);
        yield return ("strokes", [120, 30, .. Enumerable.Range(0, 30 * 15).Select(i => (byte)((i % 15) % 4 == 1 ? 0x0F : 0))]);
    }

    /// <summary>
    /// The elements of a page, matched by their places, as a scan of the elements left matches them: the first element at a
    /// place is taken. The input is a byte of tolerance, then elements and places to find, of three bytes each (the kind and
    /// two coordinates).
    /// </summary>
    [FuzzTarget("pdf-element-matcher")]
    [FuzzSeedSource(nameof(GetElementMatcherSeeds))]
    internal static void ElementMatcher(ReadOnlySpan<byte> data)
    {
        double[] tolerances = [0, 1e-9, 0.5, 2, 1e10, double.PositiveInfinity];
        double[] special = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, -1e12, 1e9];
        var tolerance = FuzzReader.Pick(tolerances, FuzzReader.ReadByte(ref data));
        var items = new List<(int Id, double X, double Y)>();
        var searches = new List<(int Id, double X, double Y)>();
        while (data.Length >= 3 && items.Count + searches.Count < 500)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var x = ReadCoordinate(ref data);
            var y = ReadCoordinate(ref data);
            (kind % 2 == 0 ? items : searches).Add((items.Count, x, y));
        }

        var matcher = new PdfElementMatcher<(int Id, double X, double Y)>(item => (item.X, item.Y, item.X, 0), IsAtSamePlace, tolerance);
        items.ForEach(matcher.Add);
        foreach (var search in searches)
        {
            var index = items.FindIndex(item => IsAtSamePlace(search, item));
            FuzzAssert.Equal(index >= 0, matcher.TryTakeAtSamePlace(search), "An element at a place is not found, or another one is");
            if (index >= 0)
            {
                items.RemoveAt(index);
            }

            FuzzAssert.True(matcher.GetRemaining().Select(item => item.Id).SequenceEqual(items.Select(item => item.Id)), "Another element than the first one at a place is taken");
        }

        bool IsAtSamePlace((int Id, double X, double Y) left, (int Id, double X, double Y) right) => AreClose(left.X, right.X) && AreClose(left.Y, right.Y);

        bool AreClose(double left, double right) => left.Equals(right) || Math.Abs(left - right) <= tolerance;

        double ReadCoordinate(ref ReadOnlySpan<byte> data)
        {
            var value = FuzzReader.ReadByte(ref data);
            return value < special.Length ? special[value] : (value - 128) / 4.0;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetElementMatcherSeeds()
    {
        for (byte tolerance = 0; tolerance < 6; tolerance++)
        {
            // Elements, then the places of the elements in the reverse order
            yield return ("reversed-" + tolerance.ToString(CultureInfo.InvariantCulture), [tolerance, .. Enumerable.Range(0, 60).SelectMany(i => (byte[])[0, (byte)(i * 4), (byte)(i * 7)]), .. Enumerable.Range(0, 60).Reverse().SelectMany(i => (byte[])[1, (byte)(i * 4), (byte)(i * 7)])]);
        }

        yield return ("special", [2, .. Enumerable.Range(0, 64).SelectMany(i => (byte[])[(byte)(i / 32), (byte)(i % 8), (byte)(i % 6)])]);
        yield return ("same-place", [2, .. Enumerable.Range(0, 64).SelectMany(i => (byte[])[(byte)(i / 32), 128, (byte)(128 + (i % 3))])]);
    }

    /// <summary>
    /// The options of a list box and the values to choose: the input is a byte of number of options, then a byte per option
    /// and per value. The values are refused when one is not an option; otherwise they are read back in their order, with
    /// the indexes of their options in ascending order.
    /// </summary>
    [FuzzTarget("pdf-choice-selection")]
    [FuzzSeedSource(nameof(GetChoiceSelectionSeeds))]
    internal static void ChoiceSelection(ReadOnlySpan<byte> data)
    {
        var count = FuzzReader.ReadByte(ref data) % 32;
        var options = new List<PdfChoiceOption>();
        for (var i = 0; i < count; i++)
        {
            var value = (FuzzReader.ReadByte(ref data) % 40).ToString(CultureInfo.InvariantCulture);
            options.Add(new PdfChoiceOption(value, "Option " + value));
        }

        var values = new List<string>();
        while (!data.IsEmpty && values.Count < 32)
        {
            values.Add((FuzzReader.ReadByte(ref data) % 40).ToString(CultureInfo.InvariantCulture));
        }

        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(100, 100));
        var field = document.Form.AddListBox(page, "list", new PdfRectangle(0, 0, 50, 50), options, new PdfChoiceFieldOptions { IsMultiSelect = true });
        var isValid = values.All(value => options.Exists(option => option.Value == value));
        try
        {
            field.SetSelectedValues(values);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isValid, "Values that are options are refused");
            return;
        }

        FuzzAssert.True(isValid, "A value that is not an option is accepted");
        var read = (PdfChoiceField)PdfDocument.Open(document.ToByteArray()).Form.FindField("list")!;
        FuzzAssert.True(values.SequenceEqual(read.SelectedValues), "The values read back are not the values chosen");
        var expected = values.Select(value => (long)options.FindIndex(option => option.Value == value)).Distinct().Order();
        var indexes = read.Dictionary.Get<PdfArray>(PdfName.Create("I"))?.Select(item => ((PdfInteger)item).Value) ?? [];
        FuzzAssert.True(expected.SequenceEqual(indexes), "The indexes are not those of the options chosen, in ascending order");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetChoiceSelectionSeeds()
    {
        yield return ("reversed", [3, 10, 11, 12, 12, 10]);
        yield return ("duplicates", [4, 1, 2, 3, 1, 3, 1, 3]);
        yield return ("one", [2, 1, 2, 2]);
        yield return ("none", [2, 1, 2]);
        yield return ("not-an-option", [2, 1, 2, 3]);
    }

    /// <summary>
    /// The input is a JPEG or a JPEG 2000 image. Its samples have the size their layout tells, and are the decoded data when
    /// they have 8 bits; the decode array [1 0] of a gray JPEG image inverts its pixels.
    /// </summary>
    [FuzzTarget("pdf-image-samples")]
    [FuzzSeedSource(nameof(GetImageSamplesSeeds))]
    [FuzzDictionary(nameof(ImageTokens))]
    internal static void ImageSamples(ReadOnlySpan<byte> data)
    {
        var isJpeg = data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]);
        var document = new PdfDocument();
        var stream = new PdfStream(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Image,
            [PdfNames.Width] = PdfInteger.Get(1),
            [PdfNames.Height] = PdfInteger.Get(1),
        });
        stream.SetEncodedData(data, isJpeg ? PdfNames.DCTDecode : PdfNames.JPXDecode);
        stream.DecodeLimits = new Filters.PdfDecodeLimits(maxDecodedStreamLength: 1 << 20);
        var page = document.Pages.Add(new PdfSize(10, 10));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Im1")] = document.Objects.Add(stream) } };
        page.CreateContentBuilder().AppendRawContent("/Im1 Do"u8);
        PdfImageSamples samples;
        try
        {
            samples = stream.DecodeImageSamples();
            FuzzAssert.Equal((long)samples.Width * samples.Height * samples.ComponentCount * samples.BitsPerComponent / 8, samples.Data.Length, "The samples do not have the size of their layout");
            FuzzAssert.Equal(samples.SourceBitsPerComponent > 8, samples.BitsPerComponent == 16, "The samples do not have the precision of the image");
            var decoded = stream.GetDecodedData();
            FuzzAssert.Equal(samples.Data.Length / (samples.BitsPerComponent / 8), decoded.Length, "The decoded data does not have a byte per component");
            FuzzAssert.True(samples.BitsPerComponent != 8 || samples.Data.Span.SequenceEqual(decoded), "The samples of 8 bits are not the decoded data");
        }
        catch (PdfException)
        {
            return;
        }

        if (!isJpeg || samples.ComponentCount != 1)
            return;

        try
        {
            using var image = page.GetImages()[0].Decode();
            stream.Dictionary[PdfNames.Decode] = PdfArray.FromNumbers(1, 0);
            using var inverted = page.GetImages()[0].Decode();
            var pixels = new Imaging.Rgba32[image!.Width * image.Height];
            var invertedPixels = new Imaging.Rgba32[pixels.Length];
            image.Frames[0].CopyPixelDataTo(pixels);
            inverted!.Frames[0].CopyPixelDataTo(invertedPixels);
            for (var i = 0; i < pixels.Length; i++)
            {
                FuzzAssert.Equal(255 - pixels[i].R, invertedPixels[i].R, "The decode array does not invert the pixels");
            }
        }
        catch (Exception ex) when (ex is PdfException or Imaging.ImageException)
        {
        }
    }

    private static List<(string Name, byte[] Data)> GetImageSamplesSeeds()
    {
        using var gray = Imaging.Image.ImportPixelData<Imaging.Gray8>([.. Enumerable.Range(0, 64).Select(i => new Imaging.Gray8((byte)(i * 3)))], 8, 8);
        using var rgb = Imaging.Image.ImportPixelData<Imaging.Rgb24>([.. Enumerable.Range(0, 64).Select(i => new Imaging.Rgb24((byte)i, 128, 255))], 8, 8);
        using var deepGray = Imaging.Image.ImportPixelData<Imaging.Gray16>([.. Enumerable.Range(0, 64).Select(i => new Imaging.Gray16((ushort)(4096 + (i % 8))))], 8, 8);
        using var deepRgb = Imaging.Image.ImportPixelData<Imaging.Rgb48>([.. Enumerable.Range(0, 64).Select(i => new Imaging.Rgb48((ushort)(i * 1000), 1, 65535))], 8, 8);
        var jpeg = new Imaging.Formats.JpegEncoder();
        var jpeg2000 = new Imaging.Formats.Jpeg2000Encoder { Compression = Imaging.Formats.Jpeg2000Compression.Lossless };
        List<(string Name, byte[] Data)> seeds =
        [
            Create("gray.jpg", gray, jpeg),
            Create("rgb.jpg", rgb, jpeg),
            Create("gray.jp2", gray, jpeg2000),
            Create("rgb.jp2", rgb, jpeg2000),
            Create("gray16.jp2", deepGray, jpeg2000),
            Create("rgb48.jp2", deepRgb, jpeg2000),
        ];
        return seeds;

        static (string Name, byte[] Data) Create(string name, Imaging.Image image, Imaging.Formats.ImageEncoder encoder)
        {
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            return (name, stream.ToArray());
        }
    }

    /// <summary>
    /// The input is a header and the samples of an image. The first byte gives the bits per component of a DeviceRGB image
    /// (1 to 8), its decode array (default, inverted, or read from the input) and whether it has a color key mask (read from
    /// the input); the next two its width, its height (1 to 32) and the bits per component of a mask (1, 2, 4, 8 or 16). The
    /// samples may end before the last row (an explicit mask, of 1 bit per sample, is read from the same samples when the
    /// first byte has 0x40). DeviceRGB images are decoded with tables: the pixels are those of the conversion
    /// per pixel of a color space that converts as DeviceRGB does. The values of a mask are those of its decode array.
    /// </summary>
    [FuzzTarget("pdf-image-rgb-samples")]
    [FuzzSeedSource(nameof(GetImageRgbSamplesSeeds))]
    [FuzzDictionary(nameof(ImageRgbSampleTokens))]
    internal static void ImageRgbSamples(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        var bitsPerComponent = (data[0] & 7) + 1;
        var decodeKind = (data[0] >> 3) & 3;
        var hasColorKey = (data[0] & 0x20) != 0;
        var stencil = (data[0] & 0x40) != 0;
        var width = (data[1] & 31) + 1;
        var height = (data[2] & 31) + 1;

        // An explicit mask has 1 bit per sample
        var maskBitsPerComponent = stencil ? 1 : 1 << ((data[1] >> 5) % 5);
        data = data[3..];
        var decodeArray = decodeKind switch
        {
            0 => new double[] { 0, 1, 0, 1, 0, 1 },
            1 => [1, 0, 1, 0, 1, 0],
            _ => ReadNumbers(ref data, 6, value => (sbyte)value / 64.0),
        };
        var dictionary = new PdfDictionary();
        if (hasColorKey)
        {
            dictionary[PdfNames.Mask] = PdfArray.FromNumbers(ReadNumbers(ref data, 6, value => value * (1 << bitsPerComponent) / 256.0));
        }

        var samples = data.ToArray();
        using var cache = new Rendering.RenderCache(RenderOptions);
        var image = Rendering.Images.PdfImageDecoder.DecodeSamples(samples, dictionary, Rendering.Colors.RenderColorSpace.Rgb, decodeArray, width, height, bitsPerComponent, cache);
        var expected = Rendering.Images.PdfImageDecoder.DecodeSamples(samples, dictionary, new ConvertedAsDeviceRgbSpace(), decodeArray, width, height, bitsPerComponent, cache);
        var pixels = new Imaging.Rgba32[width * height];
        var expectedPixels = new Imaging.Rgba32[width * height];
        image.Image.Frames[0].CopyPixelDataTo(pixels);
        expected.Image.Frames[0].CopyPixelDataTo(expectedPixels);
        for (var i = 0; i < pixels.Length; i++)
        {
            FuzzAssert.Equal(expectedPixels[i], pixels[i], "The pixels of the tables are not those of the conversion per pixel");
        }

        var (low, high) = (decodeArray[0], decodeArray[1]);
        var mask = new PdfStream(new PdfDictionary
        {
            [PdfNames.Width] = PdfInteger.Get(width),
            [PdfNames.Height] = PdfInteger.Get(height),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(maskBitsPerComponent),
            [PdfNames.Decode] = PdfArray.FromNumbers(low, high),
        });
        mask.SetData(samples);
        var values = Rendering.Images.PdfImageDecoder.DecodeMaskSamples(mask, cache, width, height, stencil);
        FuzzAssert.True(values is not null, "The mask was not decoded");
        var maxValue = (1 << maskBitsPerComponent) - 1;
        var rowBits = ((width * maskBitsPerComponent) + 7) / 8 * 8L;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // A sample whose bytes are not all in the data is 0
                var bit = (y * rowBits) + ((long)x * maskBitsPerComponent);
                var sample = 0;
                for (var i = 0; i < maskBitsPerComponent && ((bit + maskBitsPerComponent - 1) >> 3) < samples.Length; i++)
                {
                    sample = (sample << 1) | ((samples[(bit + i) >> 3] >> (7 - (int)((bit + i) & 7))) & 1);
                }

                var decoded = low + (sample * (high - low) / maxValue);
                var value = stencil ? (decoded < 0.5 ? (byte)255 : (byte)0) : Rendering.Colors.RenderColorSpace.ToByte(decoded);
                FuzzAssert.Equal(value, values[(y * width) + x], "The value of the mask is not its decoded sample");
            }
        }

        static double[] ReadNumbers(ref ReadOnlySpan<byte> data, int count, Func<byte, double> convert)
        {
            var result = new double[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = i < data.Length ? convert(data[i]) : 0;
            }

            data = data[Math.Min(count, data.Length)..];
            return result;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetImageRgbSamplesSeeds()
    {
        // The cases of the tests of the renderer: every bit depth, the three kinds of decode arrays, with and without a color
        // key mask, the data complete or truncated (with a stencil mask)
        for (var bitsPerComponent = 1; bitsPerComponent <= 8; bitsPerComponent++)
        {
            for (var decode = 0; decode < 3; decode++)
            {
                foreach (var colorKey in new[] { false, true })
                {
                    foreach (var truncated in new[] { false, true })
                    {
                        const int Width = 13;
                        const int Height = 18;
                        var header = new byte[]
                        {
                            (byte)((bitsPerComponent - 1) | (decode << 3) | (colorKey ? 0x20 : 0) | (truncated ? 0x40 : 0)),
                            (byte)((Width - 1) | ((bitsPerComponent % 5) << 5)),
                            Height - 1,
                        };
                        var numbers = decode == 2 ? new byte[] { 13, 45, 224, 96, 58, 6 } : [];
                        var key = colorKey ? new byte[] { 0, 128, 32, 255, 0, 200 } : [];
                        var samples = new byte[((Width * 3 * bitsPerComponent) + 7) / 8 * (truncated ? Height / 2 : Height)];
                        for (var i = 0; i < samples.Length; i++)
                        {
                            samples[i] = (byte)((i * 37) + (bitsPerComponent * 11));
                        }

                        yield return (string.Create(CultureInfo.InvariantCulture, $"bpc{bitsPerComponent}-decode{decode}{(colorKey ? "-key" : "")}{(truncated ? "-truncated" : "")}"), [.. header, .. numbers, .. key, .. samples]);
                    }
                }
            }
        }
    }

    /// <summary>A color space that converts as DeviceRGB does, but is not DeviceRGB: its images take the conversion per pixel.</summary>
    private sealed class ConvertedAsDeviceRgbSpace : Rendering.Colors.RenderColorSpace
    {
        public override int ComponentCount => 3;

        public override Rendering.Colors.RgbColor ToRgb(ReadOnlySpan<double> components) => Rgb.ToRgb(components);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCMapSeeds()
    {
        // The CMaps of the tests of the text extraction and of the renderer: code space ranges of one and two bytes, codes
        // mapped to texts one by one, by ranges and by arrays, to CIDs, to glyph names, and the PostScript around them
        string[] cmaps =
        [
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfchar <0041> <0041> <0001> <4E2D6587> endbfchar 1 beginbfrange <0042> <0043> <0042> endbfrange endcmap end end",
            "begincmap 2 begincodespacerange <41> <41> <0000> <00FF> endcodespacerange 2 begincidchar <41> 1 <0041> 2 endcidchar endcmap",
            "begincmap 2 begincodespacerange <41> <41> <0000> <00FF> endcodespacerange 2 beginbfchar <41> <0058> <0041> <0059> endbfchar endcmap",
            "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0020> <0051> endbfchar 2 beginbfrange <0000> <00FF> <0041> <0010> <0010> <007A> endbfrange 1 beginbfchar <0030> <0052> endbfchar endcmap",
            "begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfchar <01> <FB03> endbfchar endcmap",
            "begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <61> <64> <05D0> endbfrange endcmap",
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Test def 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0001> <0048> endbfchar endcmap CMapName currentdict /CMap defineresource pop end end",
            "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfrange <0010> <0012> [<0041> <0042> (C)] endbfrange 1 beginbfchar <0001> /fi endbfchar 1 begincidrange <0100> <01FF> 5 endcidrange (lit\\(eral\\)) /Identity-H usecmap endcmap",
            "begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <00> <FF> <" + string.Concat(Enumerable.Repeat("0061", 300)) + "> endbfrange endcmap",
        ];
        for (var i = 0; i < cmaps.Length; i++)
        {
            yield return ("cmap-" + i.ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(cmaps[i]));
        }
    }

    /// <summary>
    /// The input is a content stream. Each operand that <see cref="ContentStreamReader"/> keeps as a token is the object
    /// <see cref="PdfObjectParser"/> parses at its position, its accessors agree with that object, and the operands read
    /// as objects are the same. The text of a page that has the content is extracted without other exceptions than <see cref="PdfException"/>.
    /// </summary>
    [FuzzTarget("pdf-content-stream")]
    [FuzzSeedSource(nameof(GetContentStreamSeeds))]
    [FuzzDictionary(nameof(ContentStreamTokens))]
    internal static void ContentStream(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var reader = new ContentStreamReader(bytes, maxDepth: 64);
        var objectReader = new ContentStreamReader(bytes, maxDepth: 64);
        var objects = new List<PdfObject>();
        var position = 0;
        try
        {
            for (var count = 0; count < 100_000; count++)
            {
                var read = reader.TryRead(out var name);
                FuzzAssert.Equal(read, objectReader.TryRead(objects, out var objectName), "The two ways of reading the operations disagree on the end of the content");
                FuzzAssert.Equal(objectName, name, "The two ways of reading the operations give different operators");
                FuzzAssert.True(reader.Position >= position && reader.Position <= bytes.Length, "The position of the reader goes back or is outside of the content");
                FuzzAssert.Equal(objects.Count, reader.Operands.Length, "The two ways of reading the operations give different operands");
                FuzzAssert.Equal(objectReader.OperationMemory, reader.OperationMemory, "The two ways of reading the operations count different sizes");
                FuzzAssert.True(reader.OperationMemory >= objects.Count * 40L, "An operand is not counted in the memory of its operation");
                for (var i = 0; i < objects.Count; i++)
                {
                    CheckOperand(reader, bytes, reader.Operands[i], objects[i]);
                }

                position = reader.Position;
                if (!read)
                    break;
            }
        }
        catch (PdfResourceLimitException)
        {
        }

        var file = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> /XObject << /X 5 0 R >> >> /Contents 5 0 R >> endobj\n" +
            "4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> endobj\n" +
            "5 0 obj << /Type /XObject /Subtype /Form /Length " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " >> stream\n").Concat(bytes).Concat(Encoding.Latin1.GetBytes("\nendstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF")).ToArray();
        try
        {
            var page = PdfDocument.Open(file, ReadOptions).Pages[0];
            var layout = page.ExtractTextLayout();
            FuzzAssert.Equal(layout.Text, page.ExtractText(), "The text of the layout is not the text of the page");
            foreach (var line in layout.Lines)
            {
                foreach (var word in line.Words)
                {
                    FuzzAssert.Equal(string.Concat(word.Glyphs.Select(glyph => glyph.Text)), word.Text, "The text of a word is not the text of its glyphs");
                }
            }
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The replacement text of glyphs shown by a TJ array ends where its numbers move the pen back over its last glyph, and
    /// no further than that glyph's advance. The first byte is the number of glyphs, from 1 to 8, each of a Courier advance
    /// of 6; each other byte is an adjustment of 20 times its value as a signed byte, or an empty string for 0x80.
    /// </summary>
    [FuzzTarget("pdf-text-adjustments")]
    [FuzzSeedSource(nameof(GetTextAdjustmentsSeeds))]
    internal static void TextAdjustments(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var glyphs = 1 + (data[0] % 8);
        var content = new StringBuilder("BT /F1 10 Tf 100 700 Td /Span << /ActualText (xy) >> BDC [(").Append('a', glyphs).Append(')');
        var offset = 0d;
        foreach (var value in data[1..Math.Min(data.Length, 64)])
        {
            if (value == 0x80)
            {
                content.Append(" ()");
                continue;
            }

            var adjustment = (sbyte)value * 20;
            content.Append(' ').Append(adjustment.ToString(CultureInfo.InvariantCulture));
            offset -= adjustment / 100d;
        }

        content.Append("] TJ EMC ET");
        var bytes = Encoding.Latin1.GetBytes(content.ToString());
        var file = Encoding.Latin1.GetBytes(
            "%PDF-1.7\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >> endobj\n" +
            "4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Courier >> endobj\n" +
            "5 0 obj << /Length " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " >> stream\n").Concat(bytes).Concat(Encoding.Latin1.GetBytes("\nendstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF")).ToArray();

        var layout = PdfDocument.Open(file, ReadOptions).Pages[0].ExtractTextLayout();
        var glyph = layout.Lines.Single().Glyphs.Single();
        FuzzAssert.Equal("xy", glyph.Text, "The replacement text is not one glyph");

        // The last glyph starts at 100 + 6 * (glyphs - 1); the numbers after it shorten its advance of 6, down to nothing
        var expected = 100 + (6 * (glyphs - 1)) + Math.Clamp(6 + offset, 0, 6);
        FuzzAssert.True(Math.Abs(glyph.End.X - expected) < 1e-9, $"The replacement text ends at {glyph.End.X}, not at {expected}");
        FuzzAssert.True(Math.Abs(glyph.Bounds.Right - expected) < 1e-9 && Math.Abs(glyph.Bounds.Left - 100) < 1e-9, $"The box of the replacement text is {glyph.Bounds}, not from 100 to {expected}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextAdjustmentsSeeds()
    {
        // The cases of PdfTextExtractionTests.LayoutOfReplacementTextEndsWhereTheAdjustmentsMoveTheLastGlyph (300 is 15 x 20)
        yield return ("cancel", [1, 30]);
        yield return ("past-the-glyph", [1, 45]);
        yield return ("half", [1, 15]);
        yield return ("gap", [1, unchecked((byte)-15)]);
        yield return ("consecutive", [1, 15, 15]);
        yield return ("empty-string", [1, 15, 0x80, 15]);
        yield return ("gap-then-back", [1, unchecked((byte)-15), 15]);
        yield return ("back-then-gap", [1, 30, unchecked((byte)-15)]);
        yield return ("empty-string-first", [1, 0x80, 15]);
    }

    private static void CheckOperand(ContentStreamReader reader, byte[] content, in ContentOperand operand, PdfObject expected)
    {
        FuzzAssert.True(AreSame(reader.GetObject(operand), expected), "An operand read as a token is not the operand read as an object");
        FuzzAssert.Equal(expected is PdfNumber, operand.TryGetNumber(out var number), "A number operand is not a number");
        FuzzAssert.True(expected is not PdfNumber expectedNumber || expectedNumber.DoubleValue.Equals(number), "A number operand has a different value");
        FuzzAssert.Equal(expected is PdfString, reader.TryGetString(operand, out var bytes), "A string operand is not a string");
        FuzzAssert.True(expected is not PdfString expectedString || expectedString.Span.SequenceEqual(bytes), "A string operand has different bytes");
        FuzzAssert.Equal(expected is PdfName, reader.TryGetName(operand, out var name), "A name operand is not a name");
        FuzzAssert.True(expected is not PdfName expectedName || expectedName.Equals(name), "A name operand is a different name");
        FuzzAssert.Equal(expected is PdfArray, reader.TryGetArray(operand, out var array), "An array operand is not an array");
        if (expected is PdfArray expectedArray)
        {
            FuzzAssert.Equal(expectedArray.Count, array.Count, "An array operand has a different number of items");
            for (var i = 0; i < array.Count; i++)
            {
                CheckOperand(reader, content, array[i], expectedArray[i]);
            }
        }

        // A token is the object the parser reads at its position
        if (operand.Object is null && operand.Token.Kind is not PdfTokenKind.Keyword)
        {
            var parser = new PdfObjectParser(new PdfLexer(content, operand.Token.Start), objects: null, maxDepth: 64);
            FuzzAssert.True(AreSame(parser.ParseObject(), expected), "An operand read as a token is not the object the parser reads at its position");
            FuzzAssert.True(operand.Token.End <= reader.Position, "An operand ends after the operator");
        }
    }

    private static bool AreSame(PdfObject left, PdfObject right) => (left, right) switch
    {
        (PdfInteger a, PdfInteger b) => a.Value == b.Value,
        (PdfReal a, PdfReal b) => BitConverter.DoubleToInt64Bits(a.Value) == BitConverter.DoubleToInt64Bits(b.Value),
        (PdfName a, PdfName b) => a.Equals(b),
        (PdfString a, PdfString b) => a.IsHexadecimal == b.IsHexadecimal && a.Span.SequenceEqual(b.Span),
        (PdfBoolean a, PdfBoolean b) => a.Value == b.Value,
        (PdfNull, PdfNull) => true,
        (PdfArray a, PdfArray b) => a.Count == b.Count && a.Zip(b).All(pair => AreSame(pair.First, pair.Second)),
        (PdfDictionary a, PdfDictionary b) => a.Count == b.Count && a.All(entry => b.ContainsKey(entry.Key) && AreSame(entry.Value, b[entry.Key]!)),
        _ => false,
    };

    private static IEnumerable<(string Name, byte[] Data)> GetContentStreamSeeds()
    {
        // The contents of the tests of the content stream reader and of the text extraction
        string[] contents =
        [
            "1 2.5 -3 /N (s) <41> [1 (a)] << /K 1 >> true false null op",
            "1 ] 2 >> 3 ) 4 > { 5 } m",
            "1 2 m 3 [1 2",
            "[1 foo true 2] TJ [1 endobj 2] TJ [1 ) 2 >> 3 { } ] TJ [[1] (a)] TJ [<< /A 1 >>] TJ",
            "(a\\(b\\)\\n\\101\r\nc\\\r\nd) Tj <4 1 4> <> <zz41> Tj /A#20B /#41 / /A#2 Tf",
            "BI /W 1 /H 1 ID \u0000\u00FF EI Q",
            "--1 1.2.3 .5 - . -0.0 -0. 1e5 m",
            "/P << /A [1 2] /B >> BDC",
            "BT /F1 12 Tf 72 720 Td [(Hel) 0 (lo)] TJ 0 -14 Td (World) Tj T* (x) ' 1 2 (y) \" ET",
            "q 2 0 0 2 0 0 cm BT /F1 12 Tf 0 1 -1 0 300 300 Tm [(A) -500 (B) 250.5 (C)] TJ ET Q",
            "/Span << /ActualText (fi) >> BDC BT /F1 12 Tf 72 720 Td (A) Tj ET EMC /X Do",
            "BT /F1 10 Tf 100 700 Td /Span << /ActualText (xy) >> BDC [(ab) 556 (c) -300] TJ EMC ET",
        ];
        for (var i = 0; i < contents.Length; i++)
        {
            yield return ("content-" + i.ToString(CultureInfo.InvariantCulture), Encoding.Latin1.GetBytes(contents[i]));
        }

        // The values that are not closed in the dictionaries of the inline images, one in the other
        yield return FuzzSeed.FromText("inline-image-nested", "BI " + string.Concat(Enumerable.Repeat("/K [ ", 400)) + " ID x EI Q");
        yield return FuzzSeed.FromText("inline-images-nested", string.Concat(Enumerable.Repeat("BI /K [ /D << /K 1 ID x EI ", 80)) + "Q");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFlowLayoutSeeds()
    {
        yield return FuzzSeed.FromText("document", [0x11], "# Title\nA paragraph of text that is long enough to be broken into several lines of the page.\n- One\n- Two\n|a|b\n|c|d\n|e\n---\n## Section\nEnd.");
        yield return FuzzSeed.FromText("columns", [0x26], "# Columns\nThe quick brown fox jumps over the lazy dog.\nThe quick brown fox jumps over the lazy dog.\n- item");
        yield return FuzzSeed.FromText("long-word", [0x00], new string('W', 200));
        yield return FuzzSeed.FromText("drawings", [0x20], "@ a drawing\n@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@@\nText\n|a|@\n- item");
        yield return FuzzSeed.FromText("images", [0xA0], "Office AVATAR\n!!!!\n!!!\n|a|!!!!!|@@\n|b|c|!\n- To\n## Title\n!!!!!!!!!!!!!");
        yield return FuzzSeed.FromText("headings", [0x00], string.Concat(Enumerable.Repeat("text\n", 7)) + "# Chapter\n## Section\n|a|b\n|@@@@|c\n# Chapter\n!!!");
        yield return FuzzSeed.FromText("hyphenation", [0x40], "Hyphenation of the internationalization documentation is straightforward.\nincomprehensibilities\n- characteristically\n|responsibilities|b");

        // The rows taller than a page or a column, split between them (PdfFlowDocumentTests)
        var words = string.Join(' ', Enumerable.Repeat("word", 60));
        yield return FuzzSeed.FromText("tall-row", [0x00], "|a|b\n|c|" + words);
        yield return FuzzSeed.FromText("tall-row-columns", [0x20], "|a|b\n|c|" + words);
        yield return FuzzSeed.FromText("tall-row-span", [0x00], "|a|b\n|" + string.Join(' ', Enumerable.Repeat("span", 50)) + "\n|" + string.Join(' ', Enumerable.Repeat("second", 40)) + "\n|after");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHeaderFooterSeeds()
    {
        yield return FuzzSeed.FromText("page", "Page {page} of {pages}");
        yield return FuzzSeed.FromText("date", "{date} {{label}} {label}");
        yield return FuzzSeed.FromText("bates", "{bates}");
        yield return FuzzSeed.FromText("invalid", "{unknown} }");
    }

    /// <summary>
    /// The input is a font size, a width, and a text: each line is a cluster of invisible text. The text is extracted as it
    /// was given, without the characters that cannot be shown, and the glyphs are where the clusters are.
    /// </summary>
    [FuzzTarget("pdf-invisible-text")]
    [FuzzSeedSource(nameof(GetInvisibleTextSeeds))]
    [FuzzDictionary(nameof(InvisibleTextTokens))]
    internal static void InvisibleText(byte fontSizeByte, byte widthByte, string text)
    {
        var fontSize = fontSizeByte / 8d;
        var width = widthByte - 8d;
        var lines = text.Split('\n');
        if (lines.Length > 64)
            return;

        var clusters = lines.Select((line, index) => new PdfTextCluster(line, 0, -index * 40, width)).ToArray();
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var builder = page.CreateContentBuilder();
        try
        {
            builder.DrawInvisibleText(clusters, fontSize, PdfMatrix.CreateTranslation(50, 3000));
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(fontSize <= 0 || width < 0, "Valid clusters are not accepted");
            return;
        }

        FuzzAssert.True(fontSize > 0 && width >= 0, "Invalid clusters are accepted");

        // The order of a right-to-left text and the spaces depend on the layout: the visible characters do not
        var bytes = document.ToByteArray();
        var actual = GetRunes(PdfDocument.Open(bytes, ReadOptions).Pages[0].ExtractText());
        FuzzAssert.Equal(GetRunes(text), actual, "The text extracted is not the invisible text");
        FuzzAssert.True(bytes.AsSpan().SequenceEqual(document.ToByteArray()), "Saving the document again gives another file");

        // The characters of a word share its width: they are read in the order of the word, in both directions
        if (width > 0 && (text.All(char.IsAsciiLetter) || text.All(c => c is >= '\u05D0' and <= '\u05EA')))
        {
            var word = PdfDocument.Open(bytes, ReadOptions).Pages[0].ExtractText();
            FuzzAssert.Equal(text, string.Concat(word.Where(c => !char.IsWhiteSpace(c))), "The order of the characters of a word changed");
        }

        // The unpaired surrogates are left out
        static string GetRunes(string value)
        {
            var runes = new List<int>();
            for (var i = 0; i < value.Length;)
            {
                if (System.Text.Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var length) is System.Buffers.OperationStatus.Done && (System.Text.Rune.IsLetterOrDigit(rune) || System.Text.Rune.IsSymbol(rune)))
                {
                    runes.Add(rune.Value);
                }

                i += length;
            }

            runes.Sort();
            return string.Join(' ', runes.Select(rune => rune.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInvisibleTextSeeds()
    {
        yield return FuzzSeed.FromText("text", [128, 48], "office\nhours");
        yield return FuzzSeed.FromText("emoji", [128, 28], "👨‍👩‍👧\n🇫🇷\n👍🏽");
        yield return FuzzSeed.FromText("rtl", [96, 48], "שלום");
        yield return FuzzSeed.FromText("words", [128, 208], "The scanned page\nשלום עולם\n(עולם)\nabאב12");
        yield return FuzzSeed.FromText("long", [96, 248], new string('a', 63) + "😀" + new string('b', 100));
        yield return FuzzSeed.FromText("zero-width", [96, 8], "a");
        yield return FuzzSeed.FromText("negative-width", [96, 0], "a");
        yield return FuzzSeed.FromText("zero-size", [0, 48], "a");
        yield return FuzzSeed.FromText("empty", [96, 48], "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWatermarkSeeds()
    {
        // The options of the tests of PdfPageTests: option bytes, then the text
        yield return FuzzSeed.FromText("centered", [0x00, 0x00, 0xFF, 36, 0, 0, 0], "DRAFT");
        yield return FuzzSeed.FromText("corner", [(byte)PdfWatermarkPosition.TopRight, 0x00, 0xFF, 36, 48, 0, 0], "CONFIDENTIAL");
        yield return FuzzSeed.FromText("rotated-corner", [(byte)PdfWatermarkPosition.BottomLeft, 0x01, 0x01, 20, 40, 0, 0], "COPY");
        yield return FuzzSeed.FromText("range", [0x00, 0x01, 0x02, 36, 0, 0, 0], "DRAFT");
        yield return FuzzSeed.FromText("tiled", [0x10, 0x00, 0xFF, 36, 36, 12, 0], "CONFIDENTIAL");
        yield return FuzzSeed.FromText("tiled-under", [0x30, 0x00, 0xFF, 36, 0, 0, 0], "DRAFT");
        yield return FuzzSeed.FromText("rotation", [0x20, 0x00, 0xFF, 36, 40, 0, 30], "TOP SECRET");
        yield return FuzzSeed.FromText("invalid-margin", [(byte)PdfWatermarkPosition.Left, 0x00, 0xFF, 0xFF, 0, 0, 0], "DRAFT");
        yield return FuzzSeed.FromText("invalid-spacing", [0x10, 0x00, 0xFF, 36, 0, 0x80, 0], "DRAFT");
        yield return FuzzSeed.FromText("invalid-text", [0x00, 0x00, 0xFF, 36, 0, 0, 0], "中");
    }

    /// <summary>The input is a PDF file: the accessibility inspector reports issues of existing pages only, and does not change the document.</summary>
    [FuzzTarget("pdf-accessibility", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Accessibility(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            var report = PdfAccessibilityInspector.Inspect(document);
            foreach (var issue in report.Issues)
            {
                FuzzAssert.True(issue.PageIndex is null || (issue.PageIndex >= 0 && issue.PageIndex < document.Pages.Count), "An issue is on a page the document does not have");
                FuzzAssert.False(string.IsNullOrEmpty(issue.Message), "An issue has no message");
            }

            FuzzAssert.Equal(report.IsTagged, report.Issues.All(issue => issue.Kind != PdfAccessibilityIssueKind.MissingStructureTree), "A tagged document has no structure tree");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is a PDF file: its 2-up sheets have half as many pages, rounded up, and splitting its spreads adds one
    /// page per spread; both documents are written and read back.
    /// </summary>
    [FuzzTarget("pdf-imposition", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void Imposition(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            var count = document.Pages.Count;
            if (count > 16)
                return;

            var sheets = PdfImposition.CreateNUp(document, new PdfNUpOptions { Columns = 2, Rows = 1, SheetSize = PdfSize.A4.ToLandscape(), DrawBorders = true });
            FuzzAssert.Equal((count + 1) / 2, sheets.Pages.Count, "The 2-up document does not have one sheet per two pages");
            FuzzAssert.Equal((count + 1) / 2, PdfDocument.Open(sheets.ToByteArray()).Pages.Count, "The 2-up document lost sheets");

            var split = PdfImposition.SplitSpreads(document, new PdfSpreadSplitOptions { OnlyLandscapePages = false });
            FuzzAssert.Equal(count + split, document.Pages.Count, "Splitting the spreads did not add one page per spread");
            FuzzAssert.Equal(count + split, PdfDocument.Open(document.ToByteArray()).Pages.Count, "The split document lost pages");
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>The input is a PDF file: the scripts of its form and of its document are read without throwing other exceptions than <see cref="PdfException"/>.</summary>
    [FuzzTarget("pdf-script-extraction", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetPdfSeeds))]
    [FuzzDictionary(nameof(PdfTokens))]
    internal static void ScriptExtraction(ReadOnlySpan<byte> data)
    {
        try
        {
            var document = PdfDocument.Open(data.ToArray(), ReadOptions);
            foreach (var (name, script) in document.JavaScripts)
            {
                FuzzAssert.True(name is not null && script is not null, "A document script has no name or no text");
            }

            var fields = document.Form.GetFields();
            foreach (var field in fields.Take(100))
            {
                var actions = field.Actions;
                _ = actions.Keystroke?.Script.Length + actions.Format?.Script.Length + actions.Validate?.Script.Length + actions.Calculate?.Script.Length;
            }

            var order = document.Form.CalculationOrder;
            FuzzAssert.Equal(order.Count, order.Distinct().Count(), "A field is twice in the calculation order");
        }
        catch (PdfException)
        {
        }
    }

    /// <summary>
    /// The input is three scripts (the keystroke script of A, the calculation script of B, a document-level script),
    /// separated by NUL characters. A session with tight limits runs them on a form with each type of field, some under a
    /// parent: no exception of the host escapes, the failures of the scripts are diagnostics, whose number and length are
    /// bounded, the scripts of an operation stay within its budget, and each field that changed is one change, which gives
    /// its last value.
    /// </summary>
    [FuzzTarget("pdf-form-scripts")]
    [FuzzSeedSource(nameof(GetFormScriptSeeds))]
    [FuzzDictionary(nameof(FormScriptTokens))]
    internal static void FormScripts(string input)
    {
        var parts = input.Split('\0');
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        var a = document.Form.AddTextField(page, "A", new PdfRectangle(10, 10, 100, 30));
        var b = document.Form.AddTextField(page, "B", new PdfRectangle(10, 40, 100, 60), new PdfTextFieldOptions { IsReadOnly = true });
        static Objects.PdfDictionary Script(string text) => new() { [Objects.PdfName.Create("S")] = Objects.PdfName.Create("JavaScript"), [Objects.PdfName.Create("JS")] = Objects.PdfString.FromText(text) };
        document.Form.AddCheckBox(page, "Check", new PdfRectangle(10, 70, 20, 80), new PdfCheckBoxOptions { OnValue = "On" });
        document.Form.AddRadioButtons("Radio", [new PdfRadioButton(page, new PdfRectangle(10, 90, 20, 100), "first"), new PdfRadioButton(page, new PdfRectangle(30, 90, 40, 100), "2")]);
        var combo = document.Form.AddComboBox(page, "Combo", new PdfRectangle(10, 110, 100, 130), [new PdfChoiceOption("1", "One"), new PdfChoiceOption("2", "Two")]);
        document.Form.AddListBox(page, "List", new PdfRectangle(10, 140, 100, 180), [new PdfChoiceOption("a", "A"), new PdfChoiceOption("b", "B")], new PdfChoiceFieldOptions { IsMultiSelect = true });
        document.Form.AddTextField(page, "Group.X", new PdfRectangle(10, 190, 100, 210)).Value = "0.1";
        document.Form.AddTextField(page, "Group.Nested.Y", new PdfRectangle(10, 220, 100, 240)).Value = "0.2";
        var fieldNames = document.Form.GetFields().Select(field => field.FullName).ToList();
        a.Dictionary[Objects.PdfName.Create("AA")] = new Objects.PdfDictionary { [Objects.PdfName.Create("K")] = Script(parts[0]), [Objects.PdfName.Create("F")] = Script(parts[0]) };
        combo.Dictionary[Objects.PdfName.Create("AA")] = new Objects.PdfDictionary { [Objects.PdfName.Create("V")] = Script(parts[0]) };
        b.Dictionary[Objects.PdfName.Create("AA")] = new Objects.PdfDictionary { [Objects.PdfName.Create("C")] = Script(parts.Length > 1 ? parts[1] : "AFSimple_Calculate(\"SUM\", \"A\");") };
        document.Form.Dictionary![Objects.PdfName.Create("CO")] = new Objects.PdfArray(b.Reference!);
        if (parts.Length > 2)
        {
            document.Catalog[Objects.PdfName.Create("Names")] = new Objects.PdfDictionary
            {
                [Objects.PdfName.Create("JavaScript")] = new Objects.PdfDictionary { [Objects.PdfName.Create("Names")] = new Objects.PdfArray(Objects.PdfString.FromText("init"), Script(parts[2]), Objects.PdfString.FromText("next"), Script(parts[^1])) },
            };
        }

        var options = new JavaScript.PdfFormScriptOptions { Timeout = TimeSpan.FromMilliseconds(250), MaxStatements = 20_000, MemoryLimit = 8 * 1024 * 1024, MaxOperationStatements = 50_000, OperationMemoryLimit = 16 * 1024 * 1024, RecursionLimit = 100 };
        using var session = JavaScript.PdfInteractiveFormScriptExtensions.CreateScriptSession(document.Form, options);
        CheckDiagnostics(session.InitializationDiagnostics);
        var result = session.SetValue("A", "12");
        FuzzAssert.True(result.IsAccepted || result.Changes.All(change => change.Field.FullName != "A"), "A rejected value changed the field");
        CheckChanges(result);
        CheckChanges(session.SetValues([new("A", "1,5"), new("B", "x"), new("A", "2")]));
        CheckChanges(session.SetValues([new("Check", "On"), new("Radio", "2"), new("Combo", "2"), new("List", "b"), new("Group.X", "3"), new("Radio", null), new("Combo", "missing")]));
        CheckChanges(session.Recalculate());
        FuzzAssert.Equal(string.Join(",", fieldNames), string.Join(",", PdfDocument.Open(document.ToByteArray()).Form.GetFields().Select(field => field.FullName)), "The form lost fields");

        static void CheckDiagnostics(IReadOnlyList<JavaScript.PdfFormScriptDiagnostic> diagnostics)
        {
            FuzzAssert.True(diagnostics.Count <= 1001 && diagnostics.All(diagnostic => diagnostic.Message.Length <= 4097), "The diagnostics are not bounded");
            FuzzAssert.True(diagnostics.Count(diagnostic => diagnostic.Message.StartsWith("The scripts of the operation exceeded", StringComparison.Ordinal)) <= 1, "Scripts ran after the end of the budget of the operation");
        }

        static void CheckChanges(JavaScript.PdfFormScriptResult result)
        {
            CheckDiagnostics(result.Diagnostics);
            var dictionaries = new HashSet<Objects.PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (var change in result.Changes)
            {
                FuzzAssert.True(dictionaries.Add(change.Field.Dictionary), "A field is twice in the changes");
                FuzzAssert.Equal(GetValue(change.Field), change.NewValue ?? "", "The new value of a change is not the value of its field");
            }
        }

        // The value of a button that is off is null for a group of radio buttons, and the scripts see Off
        static string GetValue(PdfFormField field) => field switch
        {
            PdfCheckBoxField or PdfRadioButtonField => field.Value ?? "Off",
            PdfChoiceField { IsMultiSelect: true } choice => string.Join(',', choice.SelectedValues),
            _ => field.Value ?? "",
        };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormScriptSeeds()
    {
        yield return FuzzSeed.FromText("af", "AFNumber_Keystroke(2, 0, 0, 0, \"\", true);\0AFSimple_Calculate(\"SUM\", \"A\");\0var rate = 2;");
        yield return FuzzSeed.FromText("custom", "event.value = event.value + '0';\0event.value = this.getField('A').value * rate;\0var rate = 3;");
        yield return FuzzSeed.FromText("reject", "event.rc = false; app.alert('no');\0this.submitForm(); app.launchURL('x');");
        yield return FuzzSeed.FromText("limits", "while (true) {}\0function f() { return f(); } f();\0throw new Error('x');");
        yield return FuzzSeed.FromText("operation-limits", "for (var i = 0; i < 15000; i++) { }\0new Uint8Array(6000000);\0(this.k = this.k || []).push(new Uint8Array(6000000));");
        yield return FuzzSeed.FromText("diagnostics", "for (var i = 0; i < 600; i++) { app.alert('a'); }\0app.alert('x'.repeat(5000)); app.alert('\ud83d\ude00'.repeat(3000));\0throw new Error('y'.repeat(5000));");
        yield return FuzzSeed.FromText("assignments", "for (var i = 0; i < 5; i++) { this.getField('B').value = i; }\0for (var i = 0; i < 5; i++) { this.getField('A').value = i; this.getField('B').value = 'b' + i; } event.value = 'x';");
        yield return FuzzSeed.FromText("dates", "AFDate_KeystrokeEx('yyyy-mm-dd');\0event.value = util.printd('mmmm d, yyyy', util.scand('yyyy-mm-dd', '2026-03-01')) + util.printf('%,0.2f', 1234.5);");
        yield return FuzzSeed.FromText("buttons", "this.getField('Check').checkThisBox(0, event.value === '12'); this.getField('Radio').checkThisBox(1, true);\0event.value = this.getField('Check').isBoxChecked(0) + ',' + this.getField('Radio').value;");
        yield return FuzzSeed.FromText("choices", "this.getField('Combo').value = '1'; this.getField('List').value = 'a';\0event.value = this.getField('Combo').value + this.getField('List').value + this.getField('List').type;");
        yield return FuzzSeed.FromText("parent", "AFSpecial_KeystrokeEx('99');\0AFSimple_Calculate('SUM', new Array('Group')); event.value += '/' + this.getField('Group').getArray().length;");
    }

    /// <summary>
    /// The input is a font, a size, a width, a hyphenator and a text: the lines, the words the hyphenator receives and the
    /// errors are the same when the text of each candidate line is measured and when the widths of the characters are added
    /// or the starts of the candidate lines are measured first (unless such a start is wider than two lines), and the lines
    /// are in the order of the text. With a hyphenator and a font that shapes the text, only the start of a long text is
    /// wrapped by measuring the whole texts.
    /// </summary>
    [FuzzTarget("pdf-text-wrapping")]
    [FuzzSeedSource(nameof(GetTextWrappingSeeds))]
    [FuzzDictionary(nameof(TextWrappingTokens))]
    internal static void TextWrapping(byte fontIndex, byte sizeByte, byte widthByte, byte hyphenation, string text)
    {
        var font = FuzzReader.Pick(TextWrappingFonts.Value, fontIndex);
        var size = sizeByte >= 224 ? FuzzReader.Pick(TextWrappingSizes, sizeByte) : sizeByte / 8d;
        if (text.Length > 512)
            return;

        double width;
        if (widthByte >= 240)
        {
            width = FuzzReader.Pick(TextWrappingWidths, widthByte);
        }
        else if (widthByte >= 120 && font.CanEncode(text[..Math.Min(widthByte - 120, text.Length)]))
        {
            // The exact width of the start of the text: rounding must not change the line
            width = font.GetTextWidth(text[..Math.Min(widthByte - 120, text.Length)], size);
        }
        else
        {
            width = widthByte;
        }

        var (lines, log) = Wrap(text, font, size, width, hyphenation, measureWholeTexts: false);

        // The fonts are shared by the inputs: what an embedded font keeps (the widths of its glyphs and of the texts, the
        // shaped texts, the storage of shaping) gives the width and the glyphs of a font that never measured a text
        if (font is Fonts.EmbeddedPdfFont embedded && font.CanEncode(text))
        {
            var fresh = (Fonts.EmbeddedPdfFont)PdfFont.FromFace(embedded.Face);
            FuzzAssert.Equal(fresh.GetTextWidth(text, 10), font.GetTextWidth(text, 10), "The width of a text depends on the texts the font measured before");
            var expectedShape = fresh.Shape(text);
            var actualShape = embedded.Shape(text);
            FuzzAssert.True(expectedShape.Glyphs.AsSpan().SequenceEqual(actualShape.Glyphs) && expectedShape.Mappings.AsSpan().SequenceEqual(actualShape.Mappings), "The glyphs of a text depend on the texts the font shaped before");
            FuzzAssert.Equal(expectedShape.TrailingAdjustment, actualShape.TrailingAdjustment, "The glyphs of a text depend on the texts the font shaped before");
            FuzzAssert.Equal(expectedShape.NeedsActualText, actualShape.NeedsActualText, "The glyphs of a text depend on the texts the font shaped before");
        }

        // Measuring the whole texts shapes the text of the line for each position of the hyphenator, on each line: the
        // time is cubic in the length of the text, so only the start of a long text is compared
        var comparedText = text;
        if (!font.HasCharacterWidths && hyphenation != 0 && text.Length > MaxHyphenatedShapedTextLength)
        {
            comparedText = text[..(char.IsHighSurrogate(text[MaxHyphenatedShapedTextLength - 1]) ? MaxHyphenatedShapedTextLength - 1 : MaxHyphenatedShapedTextLength)];
        }

        var (expectedLines, expectedLog) = Wrap(comparedText, font, size, width, hyphenation, measureWholeTexts: true);
        var (comparedLines, comparedLog) = ReferenceEquals(comparedText, text) ? (lines, log) : Wrap(comparedText, font, size, width, hyphenation, measureWholeTexts: false);
        if (!StartsWithAWidePrefix(comparedText, font, size, width, expectedLines, comparedLines))
        {
            FuzzAssert.Equal(expectedLog, comparedLog, "The hyphenated words or the errors depend on how the text is measured");
            FuzzAssert.True(expectedLines.SequenceEqual(comparedLines), "The lines depend on how the text is measured");
        }

        // The errors of the text after the lines that are used may not be found
        var maxLines = text.Length % 5;
        var (firstLines, _) = Wrap(text, font, size, width, hyphenation, measureWholeTexts: false, maxLines);
        FuzzAssert.True(lines.Count is 0 || lines.Take(maxLines).SequenceEqual(firstLines.Take(maxLines)), "The first lines depend on the number of lines");

        // A text continued from one of its lines, as in the next text box, has the lines of the text left; the characters are
        // checked before
        FuzzAssert.True(!PdfTextWrapper.CanShow(text, 0, font) || lines.Count > 0 || log.Contains("The hyphenator", StringComparison.Ordinal), "A text the font can show is not accepted");
        if (lines.Count > 0 && text.Length > 0)
        {
            var start = lines[text.Length % lines.Count].Start;
            var (restLines, restLog) = Wrap(text[start..], font, size, width, hyphenation, measureWholeTexts: false);
            var (continuedLines, continuedLog) = Wrap(text, font, size, width, hyphenation, measureWholeTexts: false, start: start);
            FuzzAssert.Equal(restLog, continuedLog, "The hyphenated words or the errors depend on the text before the start");
            FuzzAssert.True(restLines.Select(line => line with { Start = line.Start + start }).SequenceEqual(continuedLines), "The lines depend on the text before the start");
        }

        for (var i = 0; i < lines.Count; i++)
        {
            FuzzAssert.True(lines[i].Start >= 0 && lines[i].Start <= text.Length, "A line starts outside of the text");
            FuzzAssert.True(i == 0 || lines[i].Start >= lines[i - 1].Start, "The lines are not in the order of the text");
        }

        FuzzAssert.True(lines.Count == 0 || lines[^1].EndsParagraph, "The last line does not end a paragraph");

        // Whether the first line that differs is one whose text has a start wider than two lines: the only lines that may differ
        static bool StartsWithAWidePrefix(string text, PdfFont font, double size, double width, List<PdfTextWrapper.Line> expected, List<PdfTextWrapper.Line> actual)
        {
            var index = 0;
            while (index < expected.Count && index < actual.Count && expected[index] == actual[index])
            {
                index++;
            }

            if (font.HasCharacterWidths || index >= expected.Count || index >= actual.Count || expected[index].Start != actual[index].Start)
                return false;

            var start = expected[index].Start;
            var end = index + 1 < expected.Count ? expected[index + 1].Start : text.Length;
            for (var prefixEnd = start + 32; prefixEnd < end; prefixEnd++)
            {
                if (font.CanEncode(text[start..prefixEnd]) && font.GetTextWidth(text[start..prefixEnd], size) > 2 * width)
                    return true;
            }

            return false;
        }

        static (List<PdfTextWrapper.Line> Lines, string Log) Wrap(string text, PdfFont font, double size, double width, byte hyphenation, bool measureWholeTexts, int maxLines = int.MaxValue, int start = 0)
        {
            var log = new StringBuilder();
            var hyphenator = hyphenation == 0 ? null : new FuzzHyphenator(hyphenation, log);
            try
            {
                return (PdfTextWrapper.Wrap(text, font, size, width, hyphenator, useCharacterWidths: !measureWholeTexts, usePrefixes: !measureWholeTexts, maxLines, start, canShowText: PdfTextWrapper.CanShow(text, start, font)), log.ToString());
            }
            catch (ArgumentException ex)
            {
                // A character without glyph
                return ([], log.Append(ex.Message).ToString());
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("The hyphenator", StringComparison.Ordinal))
            {
                return ([], log.Append(ex.Message).ToString());
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextWrappingSeeds()
    {
        // The texts of the tests of PdfContentBuilderTests: the font, the size in eighths, the width, the hyphenator, then the text
        const byte Courier = (byte)PdfStandardFont.Courier;
        const byte Helvetica = (byte)PdfStandardFont.Helvetica;
        yield return FuzzSeed.FromText("word", [Courier, 80, 60, 0], new string('x', 300));
        yield return FuzzSeed.FromText("word-hyphenated", [Courier, 80, 60, 4], new string('x', 300));
        yield return FuzzSeed.FromText("word-narrow", [Helvetica, 80, 0, 0], new string('x', 100));
        yield return FuzzSeed.FromText("word-exact-width", [Helvetica, 58, 127, 0], "The quick brown fox jumps over the lazy dog");
        yield return FuzzSeed.FromText("soft-hyphens", [Courier, 80, 60, 0], "abc\u00ADabc\u00ADabc\u00AD\u00ADabc\u00AD abc\u00AD\nabc\u00AD");
        yield return FuzzSeed.FromText("spaces", [Helvetica, 80, 30, 2], "  word   \u200B\t\u2003 word-word\u00A0word  \r\n\u0085 \u2028 ");
        yield return FuzzSeed.FromText("no-glyph", [Helvetica, 80, 30, 3], "word word\u65E5 word");
        yield return FuzzSeed.FromText("surrogates", [Helvetica, 80, 30, 0], "a\u00AD\uD83D\uDE00 \uD83D\u00AD\uDE00");
        yield return FuzzSeed.FromText("symbols", [(byte)PdfStandardFont.Symbol, 80, 30, 2], "\u03B1\u03B2\u00AD\u2211 \u221E");
        yield return FuzzSeed.FromText("infinite-size", [Helvetica, 229, 60, 5], "Hello world");
        yield return FuzzSeed.FromText("no-width", [Helvetica, 80, 244, 255], "Hello world");
        const byte NotoSans = 14;
        const byte NotoNaskhArabic = 15;
        yield return FuzzSeed.FromText("embedded-word", [NotoSans, 80, 80, 0], new string('x', 300));
        yield return FuzzSeed.FromText("embedded-word-hyphenated", [NotoSans, 80, 80, 4], "Hello " + new string('x', 200));
        yield return FuzzSeed.FromText("embedded-kerning", [NotoSans, 80, 80, 0], string.Concat(Enumerable.Repeat("AVTo\u0301", 60)));
        yield return FuzzSeed.FromText("embedded-no-glyph", [NotoSans, 80, 80, 0], new string('x', 100) + "\u65E5" + new string('x', 100));
        yield return FuzzSeed.FromText("embedded-surrogates", [NotoSans, 80, 80, 0], new string('x', 31) + "\uD83D\u00AD\uDE00" + new string('x', 100));
        yield return FuzzSeed.FromText("embedded-soft-hyphens", [NotoSans, 80, 20, 0], string.Concat(Enumerable.Repeat("xx\u00AD", 60)));
        yield return FuzzSeed.FromText("embedded-soft-hyphens-between-letters", [NotoSans, 80, 80, 0], string.Concat(Enumerable.Repeat("x\u00AD", 100)));
        yield return FuzzSeed.FromText("embedded-soft-hyphens-marks", [NotoNaskhArabic, 80, 80, 0], string.Concat(Enumerable.Repeat("\u0628\u00AD\u064E\u00AD\u0644\u00AD", 40)));
        yield return FuzzSeed.FromText("embedded-long-lines", [NotoSans, 80, 239, 0], string.Concat(Enumerable.Repeat("AVTo\u0301ffi", 60)));
        yield return FuzzSeed.FromText("embedded-no-width", [NotoSans, 80, 240, 0], new string('x', 100));
        yield return FuzzSeed.FromText("embedded-arabic", [NotoNaskhArabic, 80, 80, 0], string.Concat(Enumerable.Repeat("\u0628\u0644\u0627\u064E", 50)) + " 12");
    }

    private static PdfFont LoadFont(string name)
    {
        using var stream = typeof(PdfFuzzTargets).Assembly.GetManifestResourceStream(name)!;
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return PdfFont.Load(data.ToArray());
    }

    /// <summary>A hyphenator that writes positions at a regular interval, with others outside of the word and a count that may be wrong, and records what it receives.</summary>
    private sealed class FuzzHyphenator(byte options, StringBuilder log) : IPdfHyphenator
    {
        public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
        {
            FuzzAssert.Equal(word.Length, breakPositions.Length, "The buffer does not have the length of the word");
            FuzzAssert.True(breakPositions.IndexOfAnyExcept(0) < 0, "The buffer is not empty");
            log.Append(word).Append('\n');
            var interval = (options & 0x0F) + 1;
            var count = 0;
            for (var position = interval; position < word.Length && count < breakPositions.Length; position += interval)
            {
                breakPositions[count++] = (options & 0x10) != 0 ? word.Length - position : position;
            }

            // Positions that are not returned, or are outside of the word
            breakPositions[^1] = (options & 0x20) != 0 ? word.Length + 1 : 1;
            return (options & 0xC0) switch
            {
                0x40 => breakPositions.Length,
                0x80 => count / 2,
                0xC0 => word.Length % 5 == 0 ? breakPositions.Length + 1 : count,
                _ => count,
            };
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAppearanceSeeds()
    {
        yield return FuzzSeed.FromText("rich-text", [1, 12], "<?xml version=\"1.0\"?><body xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hello <b>bold</b> <span style=\"color:#FF0000;font-style:italic\">red</span></p><p style=\"font:bold 14pt Times\">Title</p></body>");
        yield return FuzzSeed.FromText("rich-text-multiline", [5, 34], "<body><p style=\"text-align:center;font-size:20px\">A<br/>B</p><div style=\"color:rgb(0,128,255);font-family:Courier\">C</div></body>");
        yield return FuzzSeed.FromText("comb", [2 | (5 << 3), 56], "ABCDEF");
        yield return FuzzSeed.FromText("plain", [0, 99], "Plain text");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string extension)
    {
        var assembly = typeof(PdfFuzzTargets).Assembly;
        // The damaged and encrypted fixtures under DocumentSeedsPrefix are the seeds of pdf-document only
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.EndsWith(extension, StringComparison.Ordinal) && !name.StartsWith(DocumentSeedsPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name, memory.ToArray());
        }
    }
}
