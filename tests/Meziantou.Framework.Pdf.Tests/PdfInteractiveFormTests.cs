using System.Text;
using System.Xml.Linq;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.TestHarness;

namespace Meziantou.Framework.Pdf.Tests;

public sealed class PdfInteractiveFormTests
{
    private static readonly PdfName AP = PdfName.Create("AP");

    [Fact]
    public void MultilineFieldWithAnEmbeddedFontShowsMoreLinesThanCharacters()
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans-cjk/NotoSansCJKjp-Regular.subset.otf");
        var document = new PdfDocument();
        var options = new PdfTextFieldOptions { IsMultiline = true, Font = font, FontSize = 4, Value = new string('日', 20) };
        var field = document.Form.AddTextField(document.Pages.Add(PdfSize.A5), "text", new PdfRectangle(10, 10, 11, 250), options);

        // The box is narrower than an ideograph: there are empty lines between the lines of one ideograph
        var content = Encoding.Latin1.GetString(field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        Assert.HasCount(20, content.Split('\n').Where(line => line.EndsWith(" TJ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(100, 35, 12)]
    [InlineData(35, 100, 12)]
    [InlineData(100, 60, 0)]
    [InlineData(100, 5, 12)]
    [InlineData(1, 100, 4)]
    public void MultilineFieldWithAnEmbeddedFontShowsTheFirstLinesOfALongText(double width, double height, double fontSize)
    {
        var font = PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var options = new PdfTextFieldOptions { IsMultiline = true, Font = font, FontSize = fontSize };
        var field = document.Form.AddTextField(document.Pages.Add(PdfSize.A5), "text", new PdfRectangle(10, 10, 10 + width, 10 + height), options);

        field.Value = new string('x', 500);
        var expected = GetContent();
        field.Value = new string('x', 1 << 17);
        Assert.Equal(expected, GetContent());

        string GetContent() => Encoding.Latin1.GetString(field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
    }
    private static readonly PdfName AS = PdfName.Create("AS");
    private static readonly PdfName DA = PdfName.Create("DA");
    private static readonly PdfName DR = PdfName.Create("DR");
    private static readonly PdfName MK = PdfName.Create("MK");

    /// <summary>
    /// A form of each field type, written by hand: a text field merged with its widget, a hierarchy (address.city), a
    /// check box and a group of radio buttons with their appearance states, a combo box, a list box, a read-only field
    /// and a signed signature field. The second page has a field of its own.
    /// </summary>
    private static byte[] CreateForm()
    {
        const string Check = "<< /N << /Yes 30 0 R /Off 31 0 R >> >>";
        return new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R 11 0 R 13 0 R 14 0 R 17 0 R 18 0 R 19 0 R 20 0 R 21 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 40 0 R /TiRo 41 0 R >> >> /SigFlags 3 >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [10 0 R 12 0 R 13 0 R 15 0 R 16 0 R 17 0 R 18 0 R 19 0 R 20 0 R] >>")
            .Add(4, "<< /Type /Page /Parent 2 0 R /Annots [21 0 R] >>")
            .Add(10, "<< /FT /Tx /T (name) /TU (Your name) /V (Old) /Type /Annot /Subtype /Widget /Rect [10 250 150 270] /P 3 0 R /DA (/TiRo 12 Tf 0 0 1 rg) /MK << /BC [0] >> >>")
            .Add(11, "<< /T (address) /Kids [12 0 R] >>")
            .Add(12, "<< /FT /Tx /T (city) /Parent 11 0 R /Type /Annot /Subtype /Widget /Rect [10 220 150 240] /P 3 0 R /Ff 4096 >>")
            .Add(13, "<< /FT /Btn /T (agree) /V /Off /AS /Off /Type /Annot /Subtype /Widget /Rect [10 190 25 205] /P 3 0 R /AP " + Check + " >>")
            .Add(14, "<< /FT /Btn /Ff 49152 /T (size) /V /S /Kids [15 0 R 16 0 R] >>")
            .Add(15, "<< /Type /Annot /Subtype /Widget /Parent 14 0 R /Rect [10 160 25 175] /P 3 0 R /AS /S /AP << /N << /S 30 0 R /Off 31 0 R >> >> >>")
            .Add(16, "<< /Type /Annot /Subtype /Widget /Parent 14 0 R /Rect [40 160 55 175] /P 3 0 R /AS /Off /AP << /N << /L 30 0 R /Off 31 0 R >> >> >>")
            .Add(17, "<< /FT /Ch /Ff 131072 /T (country) /Opt [[(fr) (France)] [(de) (Germany)] (Other)] /V (fr) /Type /Annot /Subtype /Widget /Rect [10 130 150 150] /P 3 0 R >>")
            .Add(18, "<< /FT /Ch /Ff 2097152 /T (colors) /Opt [(red) (green) (blue)] /Type /Annot /Subtype /Widget /Rect [160 100 290 150] /P 3 0 R /DA (/Helv 10 Tf 0 g) >>")
            .Add(19, "<< /FT /Tx /Ff 1 /T (id) /V (42) /Type /Annot /Subtype /Widget /Rect [10 70 150 90] /P 3 0 R >>")
            .Add(20, "<< /FT /Sig /T (signature) /V << /Type /Sig /Filter /Adobe.PPKLite >> /Type /Annot /Subtype /Widget /Rect [0 0 0 0] /P 3 0 R /F 132 >>")
            .Add(21, "<< /FT /Tx /T (other) /V (Second page) /Type /Annot /Subtype /Widget /Rect [10 10 150 30] /P 4 0 R >>")
            .Add(30, HandWrittenPdf.Stream("0 0 15 15 re f", " /Type /XObject /Subtype /Form /BBox [0 0 15 15]"))
            .Add(31, HandWrittenPdf.Stream(" ", " /Type /XObject /Subtype /Form /BBox [0 0 15 15]"))
            .Add(40, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
            .Add(41, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>")
            .ToArray();
    }

    /// <summary>A form whose fields are the objects from 10, written by hand; the ones that are widgets are on the page. The objects 30 and 31 are appearances: a black square and nothing.</summary>
    private static byte[] CreateForm(string[] fields, string formEntries = "", int[]? topFields = null)
    {
        const string Widget = " /Type /Annot /Subtype /Widget /P 3 0 R /Rect ";
        var numbers = Enumerable.Range(10, fields.Length).ToArray();
        static string GetReferences(IEnumerable<int> numbers) => string.Join(' ', numbers.Select(number => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{number} 0 R")));
        var pdf = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [" + GetReferences(topFields ?? numbers) + "] /DA (/Helv 12 Tf 0 g) " + formEntries + " >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [" + GetReferences(numbers.Where(number => fields[number - 10].Contains("{widget}", StringComparison.Ordinal))) + "] >>")
            .Add(30, HandWrittenPdf.Stream("0 0 15 15 re f", " /Type /XObject /Subtype /Form /BBox [0 0 15 15]"))
            .Add(31, HandWrittenPdf.Stream(" ", " /Type /XObject /Subtype /Form /BBox [0 0 15 15]"));
        for (var i = 0; i < fields.Length; i++)
        {
            pdf.Add(numbers[i], fields[i].Replace("{widget}", Widget, StringComparison.Ordinal));
        }

        return pdf.ToArray();
    }

    private static string GetAppearance(PdfFormField field) => Encoding.Latin1.GetString(field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());

    public static TheoryData<string, bool> LineBreaks
    {
        get
        {
            var result = new TheoryData<string, bool>();
            foreach (var lineBreak in (string[])["\n", "\r", "\r\n"])
            {
                result.Add(lineBreak, false);
                result.Add(lineBreak, true);
            }

            return result;
        }
    }

    [Theory]
    [MemberData(nameof(LineBreaks))]
    public void TheLineBreaksOfAMultilineFieldStartNewLines(string lineBreak, bool embeddedFont)
    {
        var font = embeddedFont ? PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf") : PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 300));
        var field = document.Form.AddTextField(page, "text", new PdfRectangle(10, 10, 210, 110), new PdfTextFieldOptions { IsMultiline = true, Font = font });

        // The font has no glyph for the ideograph: it is replaced, and the lines are not
        foreach (var last in (string[])["Line two", "Line \u65E5 two"])
        {
            field.Value = "Line one" + lineBreak + last;

            Assert.Equal("Line one" + lineBreak + last, field.Value);
            var copy = PdfDocument.Open(document.ToByteArray());
            copy.Form.Flatten();
            Assert.Equal(["Line one", last.Replace('\u65E5', '?')], PdfDocument.Open(copy.ToByteArray()).Pages[0].ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    [Fact]
    public void TheLineBreaksOfASingleLineFieldAreSpaces()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 300));
        var text = document.Form.AddTextField(page, "text", new PdfRectangle(10, 10, 210, 30));
        var combo = document.Form.AddComboBox(page, "combo", new PdfRectangle(10, 40, 210, 60), [new PdfChoiceOption("a", "First\rsecond")]);

        text.Value = "One\r\ntwo\tthree\nfour";
        combo.Value = "a";

        Assert.Contains("(One two three four) Tj", GetAppearance(text), StringComparison.Ordinal);
        Assert.Contains("(First second) Tj", GetAppearance(combo), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(60, false)]
    [InlineData(60, true)]
    public void AnAutomaticFontSizeFitsTheLinesOfAMultilineField(int wordCount, bool embeddedFont)
    {
        var font = embeddedFont ? PdfFont.Load(TestHarness.RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf") : null;
        var words = Enumerable.Range(1, wordCount).Select(i => "word" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 300));
        var field = document.Form.AddTextField(page, "text", new PdfRectangle(10, 10, 260, 60), new PdfTextFieldOptions { IsMultiline = true, FontSize = 0, Font = font, Value = string.Join(' ', words) });

        // The text that fits at 12 points keeps this size, the size of the fields before
        Assert.Equal(wordCount == 12, GetAppearance(field).Contains(" 12 Tf", StringComparison.Ordinal));
        document.Form.Flatten();
        Assert.Equal(words, PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText().Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData("/S /U", "0 0.5 m\n140 0.5 l\nS")]
    [InlineData("/S /D /D [4 2]", "[4 2] 0 d\n0.5 0.5 139 19 re\nS\n[] 0 d")]
    [InlineData("/S /D", "[3] 0 d\n0.5 0.5 139 19 re\nS")]
    [InlineData("/S /D /D [0 0]", "1 w\n0.5 0.5 139 19 re\nS")]
    [InlineData("/S /B", "0.5 0.5 139 19 re\nS\n1 g\n1 1 m")]
    [InlineData("/S /I", "0.5 0.5 139 19 re\nS\n0.5 g\n1 1 m")]
    [InlineData("/S /S", "0.5 0.5 139 19 re\nS\n/Tx BMC")]
    public void AFilledFieldKeepsTheStyleOfItsBorder(string style, string expected)
    {
        var document = PdfDocument.Open(CreateForm(["<< /FT /Tx /T (name) {widget} [10 250 150 270] /MK << /BC [0] >> /BS << /W 1 " + style + " >> >>"]));

        var field = document.Form.FindField("name")!;
        field.Value = "x";

        Assert.Contains(expected, GetAppearance(field), StringComparison.Ordinal);
        Assert.Contains("(x) Tj", GetAppearance(field), StringComparison.Ordinal);
    }

    [Fact]
    public void ANewFieldUsesAFontWhoseResourceNameIsEscaped()
    {
        var document = PdfDocument.Open(CreateForm(["<< /FT /Tx /T (name) {widget} [10 250 150 270] >>"], "/DR << /Font << /My#20Font << /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >> >> >>"));
        var options = new PdfTextFieldOptions { Font = PdfFont.GetStandardFont(PdfStandardFont.TimesRoman), Value = "x" };

        var field = document.Form.AddTextField(document.Pages[0], "new", new PdfRectangle(10, 10, 150, 30), options);

        Assert.Equal("/My#20Font 12 Tf 0 g", field.Dictionary.GetText(DA));
        var resources = field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!;
        Assert.Equal("Times-Roman", resources.Get<PdfDictionary>(PdfNames.Font)!.Keys.Select(key => resources.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(key)!.GetName(PdfNames.BaseFont)!.Value).Single());
    }

    [Fact]
    public void AFontNameWithTheNullCharacterInTheDefaultAppearanceIsNotAResource()
    {
        // The /Ti#00Ro of the default appearance names no font of /DR: the value is shown in the default font
        var data = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /DR << /Font << /TiRo 41 0 R >> >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [10 0 R] >>")
            .Add(10, "<< /FT /Tx /T (name) /Type /Annot /Subtype /Widget /Rect [10 250 150 270] /P 3 0 R /DA (/Ti#00Ro 12 Tf 0 g) >>")
            .Add(41, "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>")
            .ToArray();
        var document = PdfDocument.Open(data);

        document.Form.FindField("name")!.Value = "Jane Doe";

        var appearance = PdfDocument.Open(document.ToByteArray()).Form.FindField("name")!.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!;
        Assert.Contains("(Jane Doe) Tj", Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void FieldsAreRead()
    {
        var form = PdfDocument.Open(CreateForm()).Form;

        Assert.True(form.Exists);
        Assert.HasCount(9, form.Fields);
        var fields = form.GetFields();
        Assert.Equal(["name", "address.city", "agree", "size", "country", "colors", "id", "signature", "other"], fields.Select(field => field.FullName));
        Assert.Equal([typeof(PdfTextField), typeof(PdfTextField), typeof(PdfCheckBoxField), typeof(PdfRadioButtonField), typeof(PdfChoiceField), typeof(PdfChoiceField), typeof(PdfTextField), typeof(PdfSignatureField), typeof(PdfTextField)], fields.Select(field => field.GetType()));

        var name = Assert.IsType<PdfTextField>(form.FindField("name"));
        Assert.Equal("Old", name.Value);
        Assert.Equal("Your name", name.AlternateName);
        Assert.Single(name.Widgets);
        Assert.True(Assert.IsType<PdfTextField>(form.FindField("address.city")).IsMultiline);
        var address = form.FindField("address")!;
        Assert.False(address.IsTerminal);
        Assert.Null(address.FieldType);
        Assert.Same(address.Dictionary, form.FindField("address.city")!.Parent!.Dictionary);

        var agree = Assert.IsType<PdfCheckBoxField>(form.FindField("agree"));
        Assert.False(agree.IsChecked);
        Assert.Equal("Yes", agree.OnValue);
        var size = Assert.IsType<PdfRadioButtonField>(form.FindField("size"));
        Assert.Equal(["S", "L"], size.Options);
        Assert.Equal("S", size.Value);
        Assert.HasCount(2, size.Widgets);

        var country = Assert.IsType<PdfChoiceField>(form.FindField("country"));
        Assert.True(country.IsComboBox);
        Assert.Equal([new PdfChoiceOption("fr", "France"), new PdfChoiceOption("de", "Germany"), new PdfChoiceOption("Other", "Other")], country.Options);
        Assert.Equal("fr", country.Value);
        var colors = Assert.IsType<PdfChoiceField>(form.FindField("colors"));
        Assert.True(colors.IsMultiSelect);
        Assert.Empty(colors.SelectedValues);

        Assert.True(form.FindField("id")!.IsReadOnly);
        Assert.True(Assert.IsType<PdfSignatureField>(form.FindField("signature")).IsSigned);
        Assert.Null(form.FindField("missing"));
        Assert.Null(form.FindField("address.missing"));
    }

    [Fact]
    public void TheFieldsOfTheSameNameAndThePeriodsOfTheNamesAreFound()
    {
        // Two nodes named form with different children, a partial name with a period, and two fields with the same name
        string[] fields =
        [
            "<< /T (form) /Kids [12 0 R] >>",
            "<< /T (form) /Kids [13 0 R] >>",
            "<< /FT /Tx /T (x) /V (1) /Parent 10 0 R {widget} [10 250 50 270] >>",
            "<< /FT /Tx /T (y) /V (2) /Parent 11 0 R {widget} [60 250 100 270] >>",
            "<< /FT /Tx /T (first.last) /V (3) {widget} [110 250 150 270] >>",
            "<< /FT /Tx /T (dup) /V (4) {widget} [10 200 50 220] >>",
            "<< /FT /Tx /T (dup) /V (4) {widget} [60 200 100 220] >>",
        ];
        var document = PdfDocument.Open(CreateForm(fields, topFields: [10, 11, 14, 15, 16]));
        var form = document.Form;
        Assert.All(form.GetFields(), field => Assert.Equal(field.FullName, form.FindField(field.FullName)?.FullName));
        Assert.Same(form.GetFields()[1].Dictionary, form.FindField("form.y")!.Dictionary);
        Assert.Same(form.Fields[0].Dictionary, form.FindField("form")!.Dictionary);
        Assert.Null(form.FindField("form."));
        Assert.Null(form.FindField(".form"));
        Assert.Null(form.FindField("last"));
        Assert.Null(form.FindField(""));

        var data = form.ExportData();
        var result = form.ImportData(data);

        Assert.Equal(["form.x", "form.y", "first.last", "dup"], data.Fields.Select(field => field.Name));
        Assert.Empty(result.UnknownFields);
        Assert.Empty(result.RejectedFields);
        Assert.Equal(["form.x", "form.y", "first.last", "dup"], result.UpdatedFields);
        Assert.Equal(["1", "2", "3", "4", "4"], form.GetFields().Select(field => field.Value));

        // The fields of the same name are one field
        var imported = new PdfFormData();
        imported.Fields.Add(new PdfFormDataField("dup", "ignored"));
        imported.Fields.Add(new PdfFormDataField("dup", "5"));
        Assert.Equal(["dup"], form.ImportData(imported).UpdatedFields);
        Assert.Equal(["1", "2", "3", "5", "5"], PdfDocument.Open(document.ToByteArray()).Form.GetFields().Select(field => field.Value));
    }

    [Fact]
    public void TheFieldsAreFoundAfterTheHierarchyChanges()
    {
        var document = PdfDocument.Open(CreateForm());
        var form = document.Form;
        var city = form.FindField("address.city")!;

        city.Dictionary[PdfFormField.TName] = PdfString.FromText("town");
        Assert.Null(form.FindField("address.city"));
        Assert.Same(city.Dictionary, form.FindField("address.town")!.Dictionary);

        // A field created through the object model, then a widget that becomes a field
        var kids = form.FindField("address")!.Dictionary.Get<PdfArray>(PdfNames.Kids)!;
        var street = new PdfDictionary { [PdfFormField.TName] = PdfString.FromText("street"), [PdfFormField.FTName] = PdfName.Create("Tx") };
        kids.Add(document.Objects.Add(street));
        Assert.Same(street, form.FindField("address.street")!.Dictionary);
        Assert.HasCount(2, form.FindField("size")!.Widgets);
        var button = form.FindField("size")!.GetWidgetDictionaries()[1].Dictionary;
        button[PdfFormField.TName] = PdfString.FromText("large");
        Assert.Same(button, form.FindField("size.large")!.Dictionary);

        form.RemoveField(form.FindField("address")!);
        Assert.Null(form.FindField("address.town"));
        Assert.NotNull(form.FindField("name"));
        form.Dictionary![PdfName.Create("Fields")] = new PdfArray();
        Assert.Null(form.FindField("name"));
        form.AddTextField(document.Pages[0], "name", new PdfRectangle(0, 0, 10, 10));
        Assert.NotNull(form.FindField("name"));
        document.Catalog.Remove(PdfName.Create("AcroForm"));
        Assert.Null(form.FindField("name"));
    }

    [Fact]
    public void ImportingValuesDoesNotReadTheFormForEachField()
    {
        // A form four times as large: the memory of an import that reads the form for each field is sixteen times as large
        Import(50, changeAnotherDocument: false);
        var small = Import(500, changeAnotherDocument: false);
        var large = Import(2000, changeAnotherDocument: false);
        Assert.True(large < small * 6, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{small} bytes for 500 fields, {large} for 2000"));

        // The changes of another document do not make the form be read again
        large = Import(2000, changeAnotherDocument: true);
        Assert.True(large < small * 6, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{small} bytes for 500 fields, {large} for 2000 while another document changes"));

        static long Import(int count, bool changeAnotherDocument)
        {
            var document = new PdfDocument();
            var fields = new PdfArray();
            var data = new PdfFormData();
            for (var i = 0; i < count; i++)
            {
                var name = "field" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                fields.Add(document.Objects.Add(new PdfDictionary { [PdfFormField.TName] = PdfString.FromText(name), [PdfFormField.FTName] = PdfName.Create("Tx") }));
                data.Fields.Add(new PdfFormDataField(name, "value"));
            }

            document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = fields };
            var other = new PdfDocument();
            var otherReference = other.Objects.Add(PdfInteger.Get(0));
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            if (changeAnotherDocument)
            {
                foreach (var item in data.Fields)
                {
                    other.Objects.Set(otherReference, PdfInteger.Get(1));
                    Assert.NotNull(document.Form.FindField(item.Name));
                }

                return GC.GetAllocatedBytesForCurrentThread() - allocated;
            }

            var result = document.Form.ImportData(data);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.HasCount(count, result.UpdatedFields);
            return allocated;
        }
    }

    [Fact]
    public void AFieldAtTheMaximumDepthHasItsWholeNameAndInheritsFromTheFirstField()
    {
        var document = new PdfDocument();
        var top = new PdfDictionary { [PdfFormField.TName] = PdfString.FromText("n0"), [PdfFormField.FTName] = PdfName.Create("Tx") };
        var node = top;
        var name = "n0";
        for (var i = 1; i <= 32; i++)
        {
            var partialName = "n" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var kid = new PdfDictionary { [PdfFormField.TName] = PdfString.FromText(partialName) };
            node[PdfNames.Kids] = new PdfArray(document.Objects.Add(kid));
            node = kid;
            name += "." + partialName;
        }

        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(document.Objects.Add(top)) };

        var field = Assert.Single(document.Form.GetFields());
        Assert.Equal(name, field.FullName);
        Assert.IsType<PdfTextField>(field);
        Assert.Same(node, document.Form.FindField(name)!.Dictionary);
    }

    [Fact]
    public void TheWidgetsOfACheckBoxHaveDifferentOnStates()
    {
        string[] fields =
        [
            "<< /FT /Btn /T (answer) /V /Off /Kids [11 0 R 12 0 R] >>",
            "<< /Parent 10 0 R {widget} [10 250 25 265] /AS /Off /AP << /N << /Yes 30 0 R /Off 31 0 R >> >> >>",
            "<< /Parent 10 0 R {widget} [40 250 55 265] /AS /Off /AP << /N << /No 30 0 R /Off 31 0 R >> >> >>",
        ];
        var document = PdfDocument.Open(CreateForm(fields, topFields: [10]));
        var field = Assert.IsType<PdfCheckBoxField>(document.Form.FindField("answer"));

        field.Value = "No";
        Check(document.Form, "No", ["Off", "No"]);

        // The value is kept by an export and an import
        var data = PdfFormData.ParseFdf(document.Form.ExportData().ToFdf());
        var other = PdfDocument.Open(CreateForm(fields, topFields: [10]));
        Assert.Equal(["answer"], other.Form.ImportData(data).UpdatedFields);
        Check(PdfDocument.Open(other.ToByteArray()).Form, "No", ["Off", "No"]);

        field.Value = "Yes";
        Check(document.Form, "Yes", ["Yes", "Off"]);
        field.Value = null;
        Check(document.Form, "Off", ["Off", "Off"]);
        field.IsChecked = true;
        Check(document.Form, "Yes", ["Yes", "Off"]);
        Assert.Throws<ArgumentException>(() => field.Value = "Maybe");

        static void Check(PdfInteractiveForm form, string value, string[] states)
        {
            var field = form.FindField("answer")!;
            Assert.Equal(value, field.Value);
            Assert.Equal(states, field.Widgets.Select(widget => widget.Dictionary.GetName(AS)!.Value));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1 << 15)]
    public void AnOnStateThatIsNotInUtf8KeepsItsBytes(int flags)
    {
        // The state is "Né" in Latin-1
        var document = PdfDocument.Open(CreateForm(["<< /FT /Btn /Ff " + flags.ToString(System.Globalization.CultureInfo.InvariantCulture) + " /T (box) /V /Off /AS /Off {widget} [10 250 25 265] /AP << /N << /N#E9 30 0 R /Off 31 0 R >> >> >>"]));
        var field = document.Form.FindField("box")!;

        field.Value = "N\u00E9";
        Check();
        field.Value = null;
        Assert.Empty(document.Form.ImportData(new PdfFormData { Fields = { new PdfFormDataField("box", "N\u00E9") } }).RejectedFields);
        Check();
        if (field is PdfCheckBoxField box)
        {
            field.Value = null;
            box.IsChecked = true;
            Check();
        }

        void Check()
        {
            var state = field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfDictionary>(PdfNames.N)!.Keys.First();
            Assert.Equal(state, field.Dictionary.GetName(PdfFormField.VName));
            Assert.Equal(state, field.Dictionary.GetName(AS));
            Assert.Contains("/AS /N#E9", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false })), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AValueInAStreamIsRead()
    {
        var document = PdfDocument.Open(CreateForm(["<< /FT /Tx /T (text) /V 11 0 R {widget} [10 250 150 270] >>", HandWrittenPdf.Stream("Hello World")], topFields: [10]));

        Assert.Equal("Hello World", document.Form.FindField("text")!.Value);
        var data = document.Form.ExportData();
        Assert.Equal("Hello World", PdfFormData.ParseFdf(data.ToFdf()).Fields.Single().Value);
        Assert.Equal("Hello World", PdfFormData.ParseXfdf(data.ToXfdf()).Fields.Single().Value);
        document.Form.Flatten();
        Assert.Contains("Hello World", PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void SettingAValueRemovesTheRichText()
    {
        string[] fields =
        [
            "<< /FT /Tx /Ff 33554432 /T (value) /V (Secret) /RV (<body><p>Secret</p></body>) {widget} [10 250 150 270] >>",
            "<< /FT /Tx /Ff 33554432 /T (display) /V (Secret) /RV (<body><p>Secret</p></body>) {widget} [10 200 150 220] >>",
        ];
        var document = PdfDocument.Open(CreateForm(fields));

        document.Form.FindField("value")!.Value = "New";
        ((PdfTextField)document.Form.FindField("display")!).SetValue("New", "Shown");

        Assert.All(document.Form.GetFields(), field => Assert.Null(field.Dictionary[PdfFormField.RVName]));
        Assert.DoesNotContain("Secret", Encoding.Latin1.GetString(document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false })), StringComparison.Ordinal);
    }

    /// <summary>Checks that a saved file holds a text nowhere: neither in its bytes, in Latin-1 and UTF-16, nor in the strings, the names and the decoded streams of its objects, those that nothing refers to included.</summary>
    private static void AssertDoesNotHold(byte[] file, string text)
    {
        AssertData(file, "the file");
        var document = PdfDocument.Open(file);
        foreach (var reference in document.Objects.GetReferences())
        {
            AssertObject(reference.Resolve(), reference.ToString(), depth: 0);
        }

        void AssertObject(PdfObject value, string path, int depth)
        {
            Assert.True(depth < 100);
            switch (value)
            {
                case PdfString item:
                    Assert.DoesNotContain(text, item.ToText(), StringComparison.Ordinal);
                    break;
                case PdfName item:
                    Assert.DoesNotContain(text, item.Value, StringComparison.Ordinal);
                    break;
                case PdfArray array:
                    foreach (var item in array)
                    {
                        AssertObject(item, path, depth + 1);
                    }

                    break;
                case PdfDictionary dictionary:
                    foreach (var entry in dictionary)
                    {
                        AssertObject(entry.Value, path + "/" + entry.Key.Value, depth + 1);
                    }

                    break;
                case PdfStream stream:
                    AssertObject(stream.Dictionary, path, depth + 1);
                    AssertData(stream.GetDecodedData(), path);
                    break;
            }
        }

        void AssertData(byte[] data, string path)
        {
            Assert.True(data.AsSpan().IndexOf(Encoding.Latin1.GetBytes(text)) < 0, path);
            Assert.True(data.AsSpan().IndexOf(Encoding.BigEndianUnicode.GetBytes(text)) < 0, path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIncrementalSaveDoesNotHoldTheReplacedValues(bool xrefStream)
    {
        var document = PdfDocument.Open(CreateForm());
        var original = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = xrefStream });
        document = PdfDocument.Open(original);
        var name = document.Form.FindField("name")!;
        var country = (PdfChoiceField)document.Form.FindField("country")!;

        name.Value = "SECRET-1";
        ((PdfTextField)name).SetValue("SECRET-2", "SECRET-3");
        country.Value = "fr";
        name.Value = "public";
        var first = Save();
        var length = first.Length;
        AssertDoesNotHold(first, "SECRET");
        Assert.Equal("public", PdfDocument.Open(first).Form.FindField("name")!.Value);
        Assert.Contains("(public) Tj", GetAppearance(PdfDocument.Open(first).Form.FindField("name")!), StringComparison.Ordinal);

        // The document can be changed and saved again
        for (var i = 0; i < 100; i++)
        {
            name.Value = "SECRET";
        }

        name.Value = "after!";
        var second = Save();
        AssertDoesNotHold(second, "SECRET");
        Assert.Contains("(after!) Tj", GetAppearance(PdfDocument.Open(second).Form.FindField("name")!), StringComparison.Ordinal);
        Assert.HasCountLessThan(length + 100, second, "The appearances replaced are not written");

        // The files, the annotations and the appearances added then removed are not written either
        var file = document.EmbeddedFiles.Add("SECRET.txt", "SECRET"u8);
        document.EmbeddedFiles.Remove(file);
        document.Pages[0].Annotations.Remove(document.Pages[0].Annotations.AddFreeText(new PdfRectangle(0, 0, 50, 50), "SECRET"));
        AssertDoesNotHold(Save(), "SECRET");

        byte[] Save()
        {
            using var output = new MemoryStream();
            document.SaveIncremental(output);
            Assert.Equal(original, output.ToArray()[..original.Length]);
            return output.ToArray();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARemovedWidgetLeavesTheCalculationOrder(bool redact)
    {
        string[] fields =
        [
            "<< /T (group) /Kids [11 0 R] >>",
            "<< /FT /Tx /T (total) /V (SECRET) /Parent 10 0 R /Kids [12 0 R 13 0 R] >>",
            "<< /Parent 11 0 R {widget} [10 250 50 270] /AP << /N 16 0 R >> >>",
            "<< /Parent 11 0 R {widget} [60 250 100 270] /AP << /N 16 0 R >> >>",
            "<< /FT /Tx /T (single) /V (SECRET) {widget} [110 250 150 270] >>",
            "<< /FT /Tx /T (kept) /V (Kept) {widget} [10 10 50 30] >>",
            HandWrittenPdf.Stream("BT (SECRET) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 40 20]"),
        ];
        var data = CreateForm(fields, "/CO [11 0 R 14 0 R 10 0 R 15 0 R]", topFields: [10, 14, 15]);
        var document = PdfDocument.Open(data);

        // A field that still has a widget keeps its place
        Remove(new PdfRectangle(0, 240, 55, 280));
        Assert.HasCount(4, GetOrder()!);
        Assert.Equal(["group.total", "single", "kept"], document.Form.GetFields().Select(field => field.FullName));

        Remove(new PdfRectangle(0, 240, 300, 280));
        Assert.Equal(["kept"], document.Form.GetFields().Select(field => field.FullName));
        Assert.Equal(["kept"], document.Form.CalculationOrder.Select(field => field.FullName));
        Assert.Single(GetOrder()!);
        AssertDoesNotHold(document.ToByteArray(), "SECRET");

        Remove(new PdfRectangle(0, 0, 300, 300));
        Assert.Null(GetOrder());

        PdfArray? GetOrder() => document.Form.Dictionary!.Get<PdfArray>(PdfName.Create("CO"));

        void Remove(PdfRectangle area)
        {
            if (redact)
            {
                document.Pages[0].Redact([area]);
            }
            else
            {
                foreach (var annotation in document.Pages[0].Annotations.Where(item => item.Rectangle.Left >= area.Left && item.Rectangle.Right <= area.Right && item.Rectangle.Bottom >= area.Bottom).ToList())
                {
                    Assert.True(document.Pages[0].Annotations.Remove(annotation));
                }
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Parent 15 0 R")]
    [InlineData("/Parent 3 0 R")]
    public void AWidgetWhoseParentIsMissingOrWrongIsRemovedFromItsField(string parent)
    {
        string[] fields =
        [
            "<< /T (group) /Kids [11 0 R] >>",
            "<< /FT /Tx /T (total) /V (SECRET) /Kids [12 0 R] >>",
            "<< " + parent + " {widget} [10 250 50 270] >>",
            "<< /FT /Tx /T (kept) /V (Kept) {widget} [10 10 50 30] >>",
            "null",
            "<< /T (other) /Kids [13 0 R] >>",
        ];
        var document = PdfDocument.Open(CreateForm(fields, "/CO [11 0 R]", topFields: [10, 15]));

        document.Pages[0].Redact([new PdfRectangle(0, 240, 55, 280)]);

        Assert.Equal(["other.kept"], document.Form.GetFields().Select(field => field.FullName));
        Assert.Empty(document.Form.CalculationOrder);
        AssertDoesNotHold(document.ToByteArray(), "SECRET");
    }

    [Fact]
    public void AnAncestorWithoutParentIsRemovedWithItsLastKid()
    {
        string[] fields =
        [
            "<< /T (group) /V (SECRET) /Kids [11 0 R] >>",
            "<< /FT /Tx /T (total) /V (SECRET) /Kids [12 0 R] >>",
            "<< /Parent 11 0 R {widget} [10 250 50 270] >>",
        ];
        var document = PdfDocument.Open(CreateForm(fields, "/CO [10 0 R 11 0 R]", topFields: [10]));

        document.Pages[0].Redact([new PdfRectangle(0, 240, 55, 280)]);

        Assert.Empty(document.Form.Fields);
        Assert.Empty(document.Form.CalculationOrder);
        AssertDoesNotHold(document.ToByteArray(), "SECRET");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARedactedFieldLeavesItsValueNowhere(bool applyRedactions)
    {
        // The reset button and the link refer to the field, and the value is in every entry that can hold it
        string[] fields =
        [
            "<< /FT /Tx /T (ssn) /TU (Number) /V (SECRET) /DV (SECRET) /RV (<body><p>SECRET</p></body>) {widget} [10 250 50 270] /MK << /CA (SECRET) >> /AP << /N 14 0 R /D 14 0 R >> /AA << /F << /S /JavaScript /JS (SECRET) >> >> >>",
            "<< /FT /Btn /Ff 65536 /T (reset) {widget} [10 10 50 30] /A << /S /ResetForm /Fields [10 0 R] >> >>",
            "<< /FT /Tx /T (kept) /V (Kept) {widget} [60 10 100 30] >>",
            HandWrittenPdf.Stream("<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><ssn>SECRET</ssn></form1></xfa:data></xfa:datasets>"),
            HandWrittenPdf.Stream("BT (SECRET) Tj ET", " /Type /XObject /Subtype /Form /BBox [0 0 40 20]"),
        ];
        foreach (var xfa in (string[])["/XFA [(datasets) 13 0 R]", "/XFA 13 0 R"])
        {
            var document = PdfDocument.Open(CreateForm(fields, xfa, topFields: [10, 11, 12]));
            var area = new PdfRectangle(0, 240, 55, 280);
            if (applyRedactions)
            {
                document.Pages[0].Annotations.AddRedaction([area]);
                document.ApplyRedactions();
            }
            else
            {
                document.Pages[0].Redact([area]);
            }

            var saved = document.ToByteArray();
            AssertDoesNotHold(saved, "SECRET");
            var read = PdfDocument.Open(saved);
            Assert.Null(read.Form.Xfa);
            Assert.Equal(["reset", "kept"], read.Form.GetFields().Select(field => field.FullName));
            Assert.Equal("Kept", read.Form.FindField("kept")!.Value);

            // The action still names the field
            var reset = read.Pages[0].Annotations.Select(annotation => annotation.Dictionary.Get<PdfDictionary>(PdfNames.A)).Single(action => action is not null)!;
            Assert.Equal("ssn", reset.Get<PdfArray>(PdfName.Create("Fields"))!.TryGetResolved<PdfDictionary>(0, out var field) ? field.GetText(PdfFormField.TName) : null);
        }
    }

    [Fact]
    public void ARedactionThatRemovesNoFieldKeepsTheXfaForm()
    {
        var document = PdfDocument.Open(CreateXfaForm(singleStream: false));

        document.Pages[0].Redact([new PdfRectangle(200, 200, 300, 300)]);

        Assert.NotNull(PdfDocument.Open(document.ToByteArray()).Form.Xfa);
    }

    [Fact]
    public void AFlattenedFormThatKeepsItsSignatureHasNoXfaForm()
    {
        string[] fields =
        [
            "<< /FT /Tx /T (name) /V (Flattened) {widget} [10 250 50 270] >>",
            "<< /FT /Sig /T (signature) /V << /Type /Sig /Filter /Adobe.PPKLite >> {widget} [0 0 0 0] >>",
            HandWrittenPdf.Stream("<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"/>"),
        ];
        var document = PdfDocument.Open(CreateForm(fields, "/XFA [(datasets) 12 0 R]", topFields: [10, 11]));
        document.Catalog[PdfName.Create("NeedsRendering")] = PdfBoolean.True;

        document.Form.Flatten();

        Assert.Equal(["signature"], document.Form.GetFields().Select(field => field.FullName));
        Assert.Null(document.Form.Xfa);
        Assert.Null(document.Catalog[PdfName.Create("NeedsRendering")]);
    }

    [Fact]
    public void ATextLongerThanTheMaximumLengthIsCutButNotImported()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 300));
        var field = document.Form.AddTextField(page, "text", new PdfRectangle(10, 10, 150, 30), new PdfTextFieldOptions { MaxLength = 3, Value = "old" });

        var result = document.Form.ImportData(new PdfFormData { Fields = { new PdfFormDataField("text", "long") } });
        Assert.Empty(result.UpdatedFields);
        Assert.Equal(["text"], result.RejectedFields.Keys);
        Assert.Equal("old", field.Value);
        Assert.Equal(["text"], document.Form.ImportData(new PdfFormData { Fields = { new PdfFormDataField("text", "new") } }).UpdatedFields);
        Assert.Equal("new", field.Value);

        field.Value = "long";
        Assert.Equal("lon", field.Value);

        // The two parts of a surrogate pair are kept or removed together
        field.Value = "ab\U0001F600";
        Assert.Equal("ab", field.Value);
        field.SetValue("a\U0001F600b", "shown");
        Assert.Equal("a\U0001F600", field.Value);
    }

    [Fact]
    public void Example_FillForm()
    {
        var data = CreateForm();

        #region Pdf_FillForm
        var document = PdfDocument.Open(data);
        var form = document.Form;
        form.FindField("name")!.Value = "Jane Doe";
        ((PdfCheckBoxField)form.FindField("agree")!).IsChecked = true;
        form.FindField("size")!.Value = "L";
        form.FindField("country")!.Value = "de";
        ((PdfChoiceField)form.FindField("colors")!).SetSelectedValues(["red", "blue"]);

        // The values and the appearances of the fields are appended: the signatures stay valid
        using var output = new MemoryStream();
        document.SaveIncremental(output);
        #endregion

        Assert.Equal(data, output.ToArray()[..data.Length]);
        var read = PdfDocument.Open(output.ToArray()).Form;
        Assert.Equal("Jane Doe", read.FindField("name")!.Value);
        Assert.True(((PdfCheckBoxField)read.FindField("agree")!).IsChecked);
        Assert.Equal(PdfName.Create("Yes"), read.FindField("agree")!.Dictionary.GetName(AS));
        Assert.Equal("L", read.FindField("size")!.Value);
        var sizeWidgets = read.FindField("size")!.Widgets;
        Assert.Equal([PdfName.Create("Off"), PdfName.Create("L")], sizeWidgets.Select(widget => widget.Dictionary.GetName(AS)));
        Assert.Equal("de", read.FindField("country")!.Value);
        Assert.Equal(["red", "blue"], ((PdfChoiceField)read.FindField("colors")!).SelectedValues);
        Assert.Equal([0, 2], read.FindField("colors")!.Dictionary.Get<PdfArray>(PdfName.Create("I"))!.Select(item => (int)((PdfInteger)item).Value));

        // The other fields keep their values
        Assert.Equal("42", read.FindField("id")!.Value);
        Assert.Equal("Second page", read.FindField("other")!.Value);

        // The appearance of the text field shows the value in the font, size and color of its default appearance, with its border
        var appearance = read.FindField("name")!.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!;
        var content = Encoding.Latin1.GetString(appearance.GetDecodedData());
        Assert.Contains("/Tx BMC", content, StringComparison.Ordinal);
        Assert.Contains("(Jane Doe) Tj", content, StringComparison.Ordinal);
        Assert.Contains("0 0 1 rg", content, StringComparison.Ordinal);
        Assert.Contains(" 12 Tf", content, StringComparison.Ordinal);
        Assert.Equal("Times-Roman", appearance.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!.Select(entry => PdfReference.ResolveIfReference(entry.Value)).OfType<PdfDictionary>().Single().GetName(PdfNames.BaseFont)!.Value);
        Assert.Equal([0, 0, 140, 20], appearance.Dictionary.Get<PdfArray>(PdfNames.BBox)!.Select(item => ((PdfNumber)item).DoubleValue));
        var combo = Encoding.Latin1.GetString(read.FindField("country")!.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        Assert.Contains("(Germany) Tj", combo, StringComparison.Ordinal);
    }

    [Fact]
    public void TheIndexesOfTheSelectedOptionsAreInAscendingOrder()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 200));
        PdfChoiceOption[] choices = [new("a", "A"), new("b", "B"), new("c", "C"), new("a", "Again")];
        document.Form.AddListBox(page, "created", new PdfRectangle(0, 0, 50, 50), choices, new PdfChoiceFieldOptions { IsMultiSelect = true, SelectedValues = ["c", "b"] });
        document.Form.AddListBox(page, "set", new PdfRectangle(0, 100, 50, 150), choices, new PdfChoiceFieldOptions { IsMultiSelect = true }).SetSelectedValues(["c", "a", "c"]);

        var form = PdfDocument.Open(document.ToByteArray()).Form;

        Check("created", ["c", "b"], [1, 2]);
        Check("set", ["c", "a", "c"], [0, 2]);

        void Check(string name, string[] values, long[] indexes)
        {
            var field = (PdfChoiceField)form.FindField(name)!;
            Assert.Equal(values, field.SelectedValues);
            Assert.Equal(indexes, field.Dictionary.Get<PdfArray>(PdfName.Create("I"))!.Select(item => ((PdfInteger)item).Value));
        }
    }

    [Fact]
    public void InvalidValuesAreRefused()
    {
        var form = PdfDocument.Open(CreateForm()).Form;

        Assert.Throws<InvalidOperationException>(() => form.FindField("id")!.Value = "43");
        Assert.Throws<ArgumentException>(() => form.FindField("size")!.Value = "XL");
        Assert.Throws<ArgumentException>(() => form.FindField("country")!.Value = "it");
        Assert.Throws<ArgumentException>(() => ((PdfChoiceField)form.FindField("country")!).SetSelectedValues(["fr", "de"]));
        Assert.Throws<ArgumentException>(() => form.FindField("agree")!.Value = "Maybe");
        Assert.Throws<NotSupportedException>(() => form.FindField("signature")!.Value = "x");
        Assert.Throws<NotSupportedException>(() => form.FindField("address")!.Value = "x");

        form.FindField("agree")!.Value = "Yes";
        Assert.True(((PdfCheckBoxField)form.FindField("agree")!).IsChecked);
        form.FindField("size")!.Value = null;
        Assert.Null(form.FindField("size")!.Value);
        Assert.All(form.FindField("size")!.Widgets, widget => Assert.Equal(PdfName.Create("Off"), widget.Dictionary.GetName(AS)));
    }

    [Fact]
    public void Example_FlattenForm()
    {
        var document = PdfDocument.Open(CreateForm());
        document.Form.FindField("name")!.Value = "Jane Doe";
        document.Form.FindField("address.city")!.Value = "Paris";

        #region Pdf_FlattenForm
        // The fields are drawn on their pages and removed: the values cannot be changed anymore
        document.Form.Flatten();
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        var text = read.Pages[0].ExtractText();
        Assert.Contains("Jane Doe", text, StringComparison.Ordinal);
        Assert.Contains("Paris", text, StringComparison.Ordinal);
        Assert.Contains("France", text, StringComparison.Ordinal);
        Assert.Contains("42", text, StringComparison.Ordinal);
        Assert.Equal("Second page", read.Pages[1].ExtractText());

        // The signed signature field is kept, with its widget; the other widgets are gone
        var field = Assert.Single(read.Form.GetFields());
        Assert.Equal("signature", field.FullName);
        Assert.Single(read.Pages[0].Annotations);
        Assert.Empty(read.Pages[1].Annotations);

        // The check box was drawn with the appearance of its state: off, an empty form
        using var image = read.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        Assert.Equal(255, image.Frames[0][17, 300 - 197].R);
        Assert.Equal(0, image.Frames[0][17, 300 - 167].R);
    }

    [Theory]
    [InlineData("/NeedAppearances true", "", true)]
    [InlineData("/NeedAppearances true", "/AS /Off", false)]
    [InlineData("", "", false)]
    public void ACheckedBoxWithoutAppearanceStateIsFlattened(string formEntries, string state, bool isDrawn)
    {
        var document = PdfDocument.Open(CreateForm(["<< /FT /Btn /T (box) /V /Yes " + state + " {widget} [10 250 25 265] /AP << /N << /Yes 30 0 R /Off 31 0 R >> >> >>"], formEntries));

        document.Form.Flatten();

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        Assert.Equal(isDrawn ? 0 : 255, image.Frames[0][17, 300 - 257].R);
    }

    [Fact]
    public void Example_RemoveField()
    {
        var document = PdfDocument.Open(CreateForm());
        var annotationCount = document.Pages[0].Annotations.Count;

        #region Pdf_RemoveField
        // The field is removed from the form with its descendants, and their widgets from the pages
        var field = document.Form.FindField("address")!;
        document.Form.RemoveField(field);
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Null(read.Form.FindField("address"));
        Assert.Null(read.Form.FindField("address.city"));
        Assert.Equal(["name", "agree", "size", "country", "colors", "id", "signature", "other"], read.Form.GetFields().Select(item => item.FullName));
        Assert.HasCount(annotationCount - 1, read.Pages[0].Annotations);

        // A radio button group: both widgets are removed
        read.Form.RemoveField(read.Form.FindField("size")!);
        Assert.HasCount(annotationCount - 3, read.Pages[0].Annotations);

        // A signed signature field: the signature flags are recomputed
        read.Form.Dictionary![PdfName.Create("SigFlags")] = PdfInteger.Get(3);
        read.Form.RemoveField(read.Form.FindField("signature")!);
        Assert.Null(read.Form.Dictionary[PdfName.Create("SigFlags")]);

        // A field of another form
        Assert.Throws<ArgumentException>(() => document.Form.RemoveField(read.Form.FindField("name")!));
    }

    [Fact]
    public void ARemovedFieldLeavesTheCalculationOrder()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var a = document.Form.AddTextField(page, "a", new PdfRectangle(10, 10, 100, 30));
        var b = document.Form.AddTextField(page, "b", new PdfRectangle(10, 40, 100, 60));
        document.Form.Dictionary![PdfName.Create("CO")] = new PdfArray(a.Reference!, b.Reference!);

        document.Form.RemoveField(a);
        Assert.Equal(["b"], document.Form.CalculationOrder.Select(field => field.FullName));

        document.Form.RemoveField(b);
        Assert.Null(document.Form.Dictionary[PdfName.Create("CO")]);
        Assert.Empty(document.Form.Fields);
        Assert.Empty(page.Annotations);
    }
    [Fact]
    public void AFormWithoutSignatureIsRemovedWhenFlattened()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(200, 100));
        var widget = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Annot,
            [PdfNames.Subtype] = PdfName.Create("Widget"),
            [PdfName.Create("FT")] = PdfName.Create("Tx"),
            [PdfName.Create("T")] = PdfString.FromText("field"),
            [PdfNames.Rect] = PdfArray.FromNumbers(10, 10, 190, 40),
            [PdfNames.P] = page.Reference,
            [PdfName.Create("Ff")] = PdfInteger.Get(1 << 24), // Comb
            [PdfName.Create("MaxLen")] = PdfInteger.Get(6),
        };
        var reference = document.Objects.Add(widget);
        page.Dictionary[PdfNames.Annots] = new PdfArray(reference);
        document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = new PdfArray(reference), [PdfName.Create("NeedAppearances")] = PdfBoolean.True };

        var field = Assert.IsType<PdfTextField>(document.Form.FindField("field"));
        Assert.True(field.IsComb);
        Assert.True(document.Form.NeedAppearances);
        field.Value = "ABCDEFGH";
        Assert.Equal("ABCDEF", field.Value);
        document.Form.Flatten();

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.False(read.Form.Exists);
        Assert.Empty(read.Pages[0].Annotations);
        Assert.Equal("ABCDEF", read.Pages[0].ExtractText().Replace("\n", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheAppearanceOfAValueHasTheOpacityOfTheWidget(bool flatten)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [4 0 R] >>")
            .Add(4, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (field) /Rect [20 0 40 100] /P 3 0 R /CA 0.5 /MK << /R 90 /BG [1 0 0] >> >>");
        var document = PdfDocument.Open(file.ToArray());

        Assert.IsType<PdfTextField>(document.Form.FindField("field")).Value = "a";
        if (flatten)
        {
            document.Form.Flatten();
        }

        using var image = PdfDocument.Open(document.ToByteArray()).Pages[0].Render(new Meziantou.Framework.Pdf.Rendering.PdfRenderOptions { UseSystemFonts = false });
        foreach (var y in new[] { 2, 50 })
        {
            var pixel = image.Frames[0][30, y];
            Assert.True(pixel.R == 255 && pixel.G is >= 126 and <= 129 && pixel.B == pixel.G, $"({pixel.R}, {pixel.G}, {pixel.B})");
        }

        Assert.Equal(255, image.Frames[0][10, 50].G);
        Assert.Equal(255, image.Frames[0][50, 50].G);
    }

    [Fact]
    public void RemovingAPageRemovesItsFields()
    {
        var document = PdfDocument.Open(CreateForm());

        document.Pages.RemoveAt(1);

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Null(read.Form.FindField("other"));
        Assert.HasCount(8, read.Form.Fields);

        document.Pages.RemoveAt(0);
        read = PdfDocument.Open(document.ToByteArray());
        Assert.Empty(read.Form.Fields);
    }

    [Fact]
    public void AnInheritedValueIsRead()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 100 100] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [11 0 R] >>")
            .Add(10, "<< /T (parent) /FT /Tx /V (inherited) /Ff 2 /Kids [11 0 R] >>")
            .Add(11, "<< /T (child) /Parent 10 0 R /Type /Annot /Subtype /Widget /Rect [0 0 10 10] >>");
        var field = PdfDocument.Open(file.ToArray()).Form.FindField("parent.child")!;

        Assert.IsType<PdfTextField>(field);
        Assert.Equal("inherited", field.Value);
        Assert.True(field.IsRequired);
    }

    /// <summary>A form created with the API: a field of each type on one page, the text fields in Helvetica.</summary>
    internal static PdfDocument CreateFields()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(300, 400));
        var form = document.Form;
        form.AddTextField(page, "name", new PdfRectangle(10, 360, 190, 380), new PdfTextFieldOptions { Value = "Jane", AlternateName = "Your name", IsRequired = true });
        form.AddTextField(page, "address.street", new PdfRectangle(10, 300, 190, 350), new PdfTextFieldOptions { IsMultiline = true, Value = "1 Main Street\nSpringfield", BackgroundColor = PdfColor.FromRgb(0.9, 0.9, 1) });
        form.AddTextField(page, "address.zip", new PdfRectangle(200, 330, 290, 350), new PdfTextFieldOptions { MaxLength = 5, IsComb = true });
        form.AddCheckBox(page, "agree", new PdfRectangle(10, 270, 25, 285), new PdfCheckBoxOptions { IsChecked = true });
        form.AddRadioButtons("size", [new PdfRadioButton(page, new PdfRectangle(10, 240, 25, 255), "S"), new PdfRadioButton(page, new PdfRectangle(40, 240, 55, 255), "M"), new PdfRadioButton(page, new PdfRectangle(70, 240, 85, 255), "L")], new PdfRadioButtonOptions { Value = "M" });
        form.AddComboBox(page, "country", new PdfRectangle(10, 200, 150, 220), [new PdfChoiceOption("fr", "France"), new PdfChoiceOption("de", "Germany")], new PdfChoiceFieldOptions { SelectedValues = ["fr"] });
        form.AddListBox(page, "colors", new PdfRectangle(160, 150, 290, 220), [new PdfChoiceOption("red", "Red"), new PdfChoiceOption("green", "Green"), new PdfChoiceOption("blue", "Blue")], new PdfChoiceFieldOptions { IsMultiSelect = true, SelectedValues = ["red", "blue"] });
        form.AddTextField(page, "id", new PdfRectangle(10, 120, 150, 140), new PdfTextFieldOptions { Value = "42", IsReadOnly = true, Alignment = PdfTextAlignment.Right });
        form.AddSignatureField(page, "signature", new PdfRectangle(10, 10, 190, 60));
        return document;
    }

    [Fact]
    public void Example_CreateForm()
    {
        #region Pdf_CreateForm
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var form = document.Form;
        form.AddTextField(page, "name", new PdfRectangle(50, 780, 300, 800), new PdfTextFieldOptions { Value = "Jane Doe", IsRequired = true });
        form.AddTextField(page, "address.city", new PdfRectangle(50, 750, 300, 770));
        form.AddCheckBox(page, "agree", new PdfRectangle(50, 720, 65, 735), new PdfCheckBoxOptions { IsChecked = true });
        form.AddRadioButtons("size",
        [
            new PdfRadioButton(page, new PdfRectangle(50, 690, 65, 705), "S"),
            new PdfRadioButton(page, new PdfRectangle(80, 690, 95, 705), "L"),
        ], new PdfRadioButtonOptions { Value = "S" });
        form.AddComboBox(page, "country", new PdfRectangle(50, 650, 200, 670), [new PdfChoiceOption("fr", "France"), new PdfChoiceOption("de", "Germany")], new PdfChoiceFieldOptions { SelectedValues = ["fr"] });
        form.AddSignatureField(page, "signature", new PdfRectangle(50, 550, 250, 620));

        var data = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(data).Form;
        Assert.Equal(["name", "address.city", "agree", "size", "country", "signature"], read.GetFields().Select(field => field.FullName));
        Assert.Equal("Jane Doe", read.FindField("name")!.Value);
        Assert.True(read.FindField("name")!.IsRequired);
        Assert.Null(read.FindField("address.city")!.Value);
        Assert.True(((PdfCheckBoxField)read.FindField("agree")!).IsChecked);
        Assert.Equal("S", read.FindField("size")!.Value);
        Assert.Equal("fr", read.FindField("country")!.Value);
        Assert.False(((PdfSignatureField)read.FindField("signature")!).IsSigned);
    }

    [Fact]
    public void CreatedFieldsAreRead()
    {
        var read = PdfDocument.Open(CreateFields().ToByteArray()).Form;

        var fields = read.GetFields();
        Assert.Equal(["name", "address.street", "address.zip", "agree", "size", "country", "colors", "id", "signature"], fields.Select(field => field.FullName));
        Assert.Equal([typeof(PdfTextField), typeof(PdfTextField), typeof(PdfTextField), typeof(PdfCheckBoxField), typeof(PdfRadioButtonField), typeof(PdfChoiceField), typeof(PdfChoiceField), typeof(PdfTextField), typeof(PdfSignatureField)], fields.Select(field => field.GetType()));
        Assert.HasCount(11, read.Document.Pages[0].Annotations);

        var name = (PdfTextField)read.FindField("name")!;
        Assert.Equal("Jane", name.Value);
        Assert.Equal("Your name", name.AlternateName);
        Assert.True(name.IsRequired);
        Assert.False(name.IsReadOnly);
        Assert.Equal("/Helv 12 Tf 0 g", name.Dictionary.Get<PdfString>(DA)!.ToText());
        var content = Encoding.Latin1.GetString(name.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        Assert.Contains("/Tx BMC", content, StringComparison.Ordinal);
        Assert.Contains("(Jane) Tj", content, StringComparison.Ordinal);

        var street = (PdfTextField)read.FindField("address.street")!;
        Assert.True(street.IsMultiline);
        Assert.Equal("1 Main Street\nSpringfield", street.Value);
        Assert.False(read.FindField("address")!.IsTerminal);
        var zip = (PdfTextField)read.FindField("address.zip")!;
        Assert.True(zip.IsComb);
        Assert.Equal(5, zip.MaxLength);
        Assert.Null(zip.Value);

        var agree = (PdfCheckBoxField)read.FindField("agree")!;
        Assert.True(agree.IsChecked);
        Assert.Equal("Yes", agree.OnValue);
        Assert.Equal(PdfName.Create("Yes"), agree.Dictionary.GetName(AS));
        Assert.Equal("4", agree.Dictionary.Get<PdfDictionary>(MK)!.Get<PdfString>(PdfName.Create("CA"))!.ToText());
        Assert.Equal("/ZaDb 0 Tf 0 g", agree.Dictionary.Get<PdfString>(DA)!.ToText());

        var size = (PdfRadioButtonField)read.FindField("size")!;
        Assert.Equal(["S", "M", "L"], size.Options);
        Assert.Equal("M", size.Value);
        Assert.Equal([PdfName.Create("Off"), PdfName.Create("M"), PdfName.Create("Off")], size.Widgets.Select(widget => widget.Dictionary.GetName(AS)));
        Assert.Equal(1 << 14, size.Flags & (1 << 14)); // NoToggleToOff

        var country = (PdfChoiceField)read.FindField("country")!;
        Assert.True(country.IsComboBox);
        Assert.False(country.IsEditable);
        Assert.Equal([new PdfChoiceOption("fr", "France"), new PdfChoiceOption("de", "Germany")], country.Options);
        Assert.Equal("fr", country.Value);
        Assert.Contains("(France) Tj", Encoding.Latin1.GetString(country.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData()), StringComparison.Ordinal);
        var colors = (PdfChoiceField)read.FindField("colors")!;
        Assert.False(colors.IsComboBox);
        Assert.True(colors.IsMultiSelect);
        Assert.Equal(["red", "blue"], colors.SelectedValues);

        var id = (PdfTextField)read.FindField("id")!;
        Assert.True(id.IsReadOnly);
        Assert.Equal(2, id.Dictionary.GetInteger(PdfName.Create("Q"), 0));

        var signature = (PdfSignatureField)read.FindField("signature")!;
        Assert.False(signature.IsSigned);
        Assert.NotNull(signature.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N));

        var fonts = read.Dictionary!.Get<PdfDictionary>(DR)!.Get<PdfDictionary>(PdfNames.Font)!;
        Assert.Equal(["Helv", "ZaDb"], fonts.Select(entry => entry.Key.Value));
        Assert.Equal(["Helvetica", "ZapfDingbats"], fonts.Select(entry => ((PdfDictionary)PdfReference.ResolveIfReference(entry.Value)).GetName(PdfNames.BaseFont)!.Value));
    }

    [Fact]
    public void CreatedFieldsAreFilledAndFlattened()
    {
        var data = CreateFields().ToByteArray();
        var document = PdfDocument.Open(data);
        var form = document.Form;
        form.FindField("name")!.Value = "John";
        form.FindField("address.zip")!.Value = "75001";
        ((PdfCheckBoxField)form.FindField("agree")!).IsChecked = false;
        form.FindField("size")!.Value = "L";
        form.FindField("country")!.Value = "de";
        ((PdfChoiceField)form.FindField("colors")!).SetSelectedValues(["green"]);
        Assert.Throws<InvalidOperationException>(() => form.FindField("id")!.Value = "43");
        using var output = new MemoryStream();
        document.SaveIncremental(output);

        var read = PdfDocument.Open(output.ToArray());
        Assert.Equal("John", read.Form.FindField("name")!.Value);
        Assert.Equal("75001", read.Form.FindField("address.zip")!.Value);
        Assert.False(((PdfCheckBoxField)read.Form.FindField("agree")!).IsChecked);
        Assert.Equal(PdfName.Create("Off"), read.Form.FindField("agree")!.Dictionary.GetName(AS));
        Assert.Equal("L", read.Form.FindField("size")!.Value);
        Assert.Equal("de", read.Form.FindField("country")!.Value);
        Assert.Equal(["green"], ((PdfChoiceField)read.Form.FindField("colors")!).SelectedValues);

        read.Form.Flatten();
        var flattened = PdfDocument.Open(read.ToByteArray());
        var text = flattened.Pages[0].ExtractText();
        Assert.Contains("John", text, StringComparison.Ordinal);
        Assert.Contains("Springfield", text, StringComparison.Ordinal);
        Assert.Contains("Germany", text, StringComparison.Ordinal);
        Assert.Contains("Green", text, StringComparison.Ordinal);
        Assert.Contains("42", text, StringComparison.Ordinal);
        Assert.Contains("75001", text.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);

        // The signature field is not signed: it is flattened with the others
        Assert.False(flattened.Form.Exists);
        Assert.Empty(flattened.Pages[0].Annotations);

        // The radio button L is on, M is off; the check box is off
        using var image = flattened.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });
        Assert.True(image.Frames[0][77, 400 - 248].R < 128);
        Assert.Equal(255, image.Frames[0][47, 400 - 248].R);
        Assert.Equal(255, image.Frames[0][17, 400 - 278].R);
    }

    [Fact]
    public void CheckedButtonsAreDrawn()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(new PdfSize(100, 40));
        var styles = Enum.GetValues<PdfCheckBoxStyle>();
        for (var i = 0; i < styles.Length; i++)
        {
            document.Form.AddCheckBox(page, "box" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), PdfRectangle.FromSize(5 + (i * 15), 5, 12, 12), new PdfCheckBoxOptions { IsChecked = true, Style = styles[i], BorderColor = null, TextColor = PdfColor.FromRgb(1, 0, 0) });
        }

        using var image = document.Pages[0].Render(new PdfRenderOptions { UseSystemFonts = false });

        // The symbol of each box is red, inside the box
        var frame = image.Frames[0];
        for (var i = 0; i < styles.Length; i++)
        {
            var red = 0;
            for (var y = 40 - 17; y < 40 - 5; y++)
            {
                for (var x = 5 + (i * 15); x < 17 + (i * 15); x++)
                {
                    red += frame[x, y] is { R: > 200, G: < 100 } ? 1 : 0;
                }
            }

            Assert.True(red > 4, $"{styles[i]}: {red.ToString(System.Globalization.CultureInfo.InvariantCulture)} red pixels");
        }

        Assert.Equal(255, frame[3, 20].G);
    }

    [Fact]
    public void Example_CreateFieldWithEmbeddedFont()
    {
        var fontPath = (RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf").Value;

        #region Pdf_CreateFieldWithEmbeddedFont
        var font = PdfFont.Load(fontPath);
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);

        // The font is added to the default resources of the form, embedded whole so that viewers can show what users type
        document.Form.AddTextField(page, "comment", new PdfRectangle(50, 780, 300, 800), new PdfTextFieldOptions { Font = font, Value = "Été “fine” — 1€" });
        var data = document.ToByteArray();

        // The fonts of a saved document cannot show new text: give the font again to fill the fields that use it
        var filled = PdfDocument.Open(data);
        filled.Form.AddFont(font);
        filled.Form.FindField("comment")!.Value = "AVATAR Office";
        #endregion

        var read = PdfDocument.Open(data);
        var field = read.Form.FindField("comment")!;
        Assert.Equal("/F1 12 Tf 0 g", field.Dictionary.Get<PdfString>(DA)!.ToText());
        var resource = read.Form.Dictionary!.Get<PdfDictionary>(DR)!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        Assert.Equal(PdfNames.Type0, resource.GetName(PdfNames.Subtype));

        // Embedded whole: the name has no subset tag, and every glyph has a width
        Assert.Equal(font.PostScriptName, resource.GetName(PdfNames.BaseFont)!.Value);
        var descendant = (PdfDictionary)resource.Get<PdfArray>(PdfNames.DescendantFonts)!.GetResolved(0);
        var widths = descendant.Get<PdfArray>(PdfNames.W)!;
        Assert.Equal(0, ((PdfInteger)widths[0]).Value);
        var glyphCount = ((Meziantou.Framework.Pdf.Fonts.EmbeddedPdfFont)font).Face.GlyphCount;
        Assert.HasCount(glyphCount, (PdfArray)widths[1]);

        // The appearance uses the same font object
        var appearance = field.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!;
        Assert.Same(resource, appearance.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!.Select(entry => PdfReference.ResolveIfReference(entry.Value)).Single());

        // The value stays readable when the form is flattened
        read.Form.Flatten();
        Assert.Equal("Été “fine” — 1€", PdfDocument.Open(read.ToByteArray()).Pages[0].ExtractText());

        // The filled document draws the new value with the font given again, and keeps the font of the file for viewers
        var refilled = PdfDocument.Open(filled.ToByteArray());
        var filledField = refilled.Form.FindField("comment")!;
        Assert.Equal("/F1 12 Tf 0 g", filledField.Dictionary.Get<PdfString>(DA)!.ToText());
        var filledFont = (PdfDictionary)PdfReference.ResolveIfReference(filledField.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.Dictionary.Get<PdfDictionary>(PdfNames.Resources)!.Get<PdfDictionary>(PdfNames.Font)!.Single().Value);
        Assert.Equal(PdfNames.Type0, filledFont.GetName(PdfNames.Subtype));
        Assert.EndsWith("+" + font.PostScriptName, filledFont.GetName(PdfNames.BaseFont)!.Value, StringComparison.Ordinal);
        Assert.Equal(font.PostScriptName, refilled.Form.Dictionary!.Get<PdfDictionary>(DR)!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!.GetName(PdfNames.BaseFont)!.Value);
        refilled.Form.Flatten();
        Assert.Equal("AVATAR Office", PdfDocument.Open(refilled.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void AReadOnlyFieldEmbedsASubsetOfItsFont()
    {
        var font = PdfFont.Load(RepositoryPaths.Fonts / "noto-sans/NotoSans-Regular.subset.ttf");
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        Assert.Equal("F1", document.Form.AddTextField(page, "a", new PdfRectangle(10, 10, 200, 30), new PdfTextFieldOptions { Font = font, Value = "Office", IsReadOnly = true }).Dictionary.Get<PdfString>(DA)!.ToText()[1..3]);
        document.Form.AddTextField(page, "b", new PdfRectangle(10, 40, 200, 60), new PdfTextFieldOptions { Font = font, Value = "AVATAR", SubsetFont = true });

        // The second field uses the same font resource
        Assert.Equal("/F1 12 Tf 0 g", document.Form.FindField("b")!.Dictionary.Get<PdfString>(DA)!.ToText());
        Assert.Equal("Helv", document.Form.AddFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica)));
        Assert.Equal("Helv", document.Form.AddFont(PdfFont.GetStandardFont(PdfStandardFont.Helvetica)));

        var read = PdfDocument.Open(document.ToByteArray());
        var resource = read.Form.Dictionary!.Get<PdfDictionary>(DR)!.Get<PdfDictionary>(PdfNames.Font)!.Get<PdfDictionary>(PdfName.Create("F1"))!;
        Assert.EndsWith("+" + font.PostScriptName, resource.GetName(PdfNames.BaseFont)!.Value, StringComparison.Ordinal);
        read.Form.Flatten();
        Assert.Equal("Office\nAVATAR", PdfDocument.Open(read.ToByteArray()).Pages[0].ExtractText());
    }

    [Fact]
    public void FieldsAreCreatedInAnExistingForm()
    {
        var document = PdfDocument.Open(CreateForm());
        var page = document.Pages[0];

        // A field in an existing group, and a text that its default font cannot show
        var zip = document.Form.AddTextField(page, "address.zip", new PdfRectangle(160, 220, 290, 240), new PdfTextFieldOptions { Value = "75001" });
        Assert.Equal("address.zip", zip.FullName);
        Assert.Same(document.Form.FindField("address")!.Dictionary, zip.Parent!.Dictionary);
        Assert.Equal(["city", "zip"], document.Form.FindField("address")!.Children.Select(field => field.Name));

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("75001", read.Form.FindField("address.zip")!.Value);
        Assert.HasCount(10, read.Form.GetFields());
        Assert.Equal(["Helv", "TiRo"], read.Form.Dictionary!.Get<PdfDictionary>(DR)!.Get<PdfDictionary>(PdfNames.Font)!.Select(entry => entry.Key.Value));
    }

    [Fact]
    public void InvalidFieldsAreRefused()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        var other = new PdfDocument().Pages.Add(PdfSize.A5);
        var form = document.Form;
        var rectangle = new PdfRectangle(10, 10, 100, 30);
        form.AddTextField(page, "name", rectangle);
        form.AddTextField(page, "group.child", rectangle);

        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "name", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "group.child", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "name.child", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "a..b", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "a\uD800b", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddListBox(page, "list.\uDC00", rectangle, [new PdfChoiceOption("a", "A")]));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, string.Join('.', Enumerable.Repeat("deep", 33)), rectangle));
        var deep = new PdfDocument();
        Assert.HasCount(32, deep.Form.AddTextField(deep.Pages.Add(PdfSize.A5), string.Join('.', Enumerable.Repeat("deep", 32)), rectangle).FullName.Split('.'));
        Assert.Throws<ArgumentException>(() => form.AddTextField(other, "other", rectangle));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "comb", rectangle, new PdfTextFieldOptions { IsComb = true }));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "long", rectangle, new PdfTextFieldOptions { MaxLength = 2, Value = "abc" }));
        Assert.Throws<ArgumentException>(() => form.AddTextField(page, "justified", rectangle, new PdfTextFieldOptions { Alignment = PdfTextAlignment.Justify }));
        Assert.Throws<ArgumentException>(() => form.AddCheckBox(page, "off", rectangle, new PdfCheckBoxOptions { OnValue = "Off" }));
        Assert.Throws<ArgumentException>(() => form.AddRadioButtons("none", []));
        Assert.Throws<ArgumentException>(() => form.AddRadioButtons("missing", [new PdfRadioButton(page, rectangle, "A")], new PdfRadioButtonOptions { Value = "B" }));
        Assert.Throws<ArgumentException>(() => form.AddComboBox(page, "combo", rectangle, [new PdfChoiceOption("a", "A")], new PdfChoiceFieldOptions { IsMultiSelect = true }));
        Assert.Throws<ArgumentException>(() => form.AddComboBox(page, "combo", rectangle, [new PdfChoiceOption("a", "A")], new PdfChoiceFieldOptions { SelectedValues = ["b"] }));
        Assert.Throws<ArgumentException>(() => form.AddListBox(page, "list", rectangle, [new PdfChoiceOption("a", "A")], new PdfChoiceFieldOptions { IsEditable = true }));
        Assert.Throws<ArgumentException>(() => form.AddListBox(page, "list", rectangle, [new PdfChoiceOption("a", "A"), new PdfChoiceOption("b", "B")], new PdfChoiceFieldOptions { SelectedValues = ["a", "b"] }));

        // An editable combo box accepts a text that is not an option
        var combo = form.AddComboBox(page, "combo", rectangle, [new PdfChoiceOption("a", "A")], new PdfChoiceFieldOptions { IsEditable = true, SelectedValues = ["other"] });
        Assert.True(combo.IsEditable);
        Assert.Equal("other", combo.Value);

        // The refused fields left nothing behind
        Assert.Equal(["name", "group.child", "combo"], form.GetFields().Select(field => field.FullName));
        Assert.HasCount(3, page.Annotations);
    }

    [Fact]
    public void FormDataIsExported()
    {
        var form = PdfDocument.Open(CreateForm()).Form;

        #region Pdf_ExportFormData
        var data = form.ExportData();
        var fdf = data.ToFdf();
        var xfdf = data.ToXfdf();
        #endregion

        Assert.Equal(["name", "address.city", "agree", "size", "country", "colors", "id", "other"], data.Fields.Select(field => field.Name));
        Assert.Equal(["Old", null, "Off", "S", "fr", null, "42", "Second page"], data.Fields.Select(field => field.Value));
        Assert.Equal([false, false, true, true, false, false, false, false], data.Fields.Select(field => field.IsName));

        var text = Encoding.Latin1.GetString(fdf);
        Assert.StartsWith("%FDF-1.2\n", text, StringComparison.Ordinal);
        Assert.Contains("<</T (address) /Kids [<</T (city)>>]>>", text, StringComparison.Ordinal);
        Assert.Contains("<</T (agree) /V /Off>>", text, StringComparison.Ordinal);
        Assert.Contains("<field name=\"address\">\n      <field name=\"city\" />\n    </field>", xfdf, StringComparison.Ordinal);
        Assert.Contains("<field name=\"size\">\n      <value>S</value>\n    </field>", xfdf, StringComparison.Ordinal);

        var fromFdf = PdfFormData.ParseFdf(fdf);
        Assert.Equal(data.Fields.Where(field => field.Values.Count > 0).Select(field => field.ToString()), fromFdf.Fields.Select(field => field.ToString()));
        var fromXfdf = PdfFormData.ParseXfdf(xfdf);
        Assert.Equal(data.Fields.Where(field => field.Values.Count > 0).Select(field => field.ToString()), fromXfdf.Fields.Select(field => field.ToString()));
    }

    [Fact]
    public void FdfNameWithANullCharacterIsWrittenAsItWasRead()
    {
        // PdfName.Create refuses the null character, but a name read from a file keeps it (#00)
        var data = PdfFormData.ParseFdf("%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [<< /T (agree) /V /Yes#00a >>] >> >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"u8.ToArray());
        Assert.Equal("Yes\0a", data.Fields.Single().Value);

        var fdf = data.ToFdf();

        Assert.Contains("/V /Yes#00a", Encoding.Latin1.GetString(fdf), StringComparison.Ordinal);
        Assert.Equal("Yes\0a", PdfFormData.ParseFdf(fdf).Fields.Single().Value);
    }

    [Fact]
    public void FdfIsImported()
    {
        // An FDF file as viewers write it: no cross-reference table, a hierarchy of partial names, names for the buttons
        var fdf = """
            %FDF-1.2
            1 0 obj
            << /FDF << /F (form.pdf) /Fields [
              << /T (name) /V (Jane Doe) >>
              << /T (address) /Kids [ << /T (city) /V <FEFF0050006100720069007300A0> >> ] >>
              << /T (agree) /V /Yes >>
              << /T (size) /V /L >>
              << /T (colors) /V [(red) (blue)] >>
              << /T (id) /V (43) >>
              << /T (missing) /V (x) >>
              << /T (country) /V (es) >>
            ] >> >>
            endobj
            trailer
            << /Root 1 0 R >>
            %%EOF
            """u8.ToArray();
        var document = PdfDocument.Open(CreateForm());

        #region Pdf_ImportFormData
        var data = PdfFormData.ParseFdf(fdf);
        var result = document.Form.ImportData(data);
        #endregion

        Assert.Equal("form.pdf", data.SourceFile);
        Assert.Equal(["name", "address.city", "agree", "size", "colors"], result.UpdatedFields);
        Assert.Equal(["missing"], result.UnknownFields);
        Assert.Equal(["id", "country"], result.RejectedFields.Keys.Order(StringComparer.Ordinal).Reverse());

        var form = PdfDocument.Open(document.ToByteArray()).Form;
        Assert.Equal("Jane Doe", form.FindField("name")!.Value);
        Assert.Equal("Paris\u00A0", form.FindField("address.city")!.Value);
        Assert.True(((PdfCheckBoxField)form.FindField("agree")!).IsChecked);
        Assert.Equal("L", form.FindField("size")!.Value);
        Assert.Equal(["red", "blue"], ((PdfChoiceField)form.FindField("colors")!).SelectedValues);
        Assert.Equal("42", form.FindField("id")!.Value);
        var appearance = form.FindField("name")!.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!;
        Assert.Contains("(Jane Doe) Tj", Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void XfdfIsImported()
    {
        var xfdf = """
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve">
              <f href="form.pdf"/>
              <fields>
                <field name="name"><value>Jane &amp; John</value></field>
                <field name="address"><field name="city"><value>Lyon</value></field></field>
                <field name="agree"><value>Off</value></field>
                <field name="colors"><value>green</value><value>blue</value></field>
              </fields>
              <annots/>
            </xfdf>
            """;
        var document = PdfDocument.Open(CreateForm());

        var data = PdfFormData.ParseXfdf(xfdf);
        var result = document.Form.ImportData(data);

        Assert.Equal("form.pdf", data.SourceFile);
        Assert.Equal(["name", "address.city", "agree", "colors"], result.UpdatedFields);
        Assert.Equal("Jane & John", document.Form.FindField("name")!.Value);
        Assert.Equal("Lyon", document.Form.FindField("address.city")!.Value);
        Assert.False(((PdfCheckBoxField)document.Form.FindField("agree")!).IsChecked);
        Assert.Equal(["green", "blue"], ((PdfChoiceField)document.Form.FindField("colors")!).SelectedValues);
    }

    [Theory]
    [InlineData("utf_8", "utf-8", "G\u00E9rald \u5C71\u7530")]
    [InlineData("utf_16", "utf-16BE", "G\u00E9rald \u5C71\u7530")]
    [InlineData("Shift-JIS", "shift_jis", "\u5C71\u7530")]
    [InlineData("GBK", "gbk", "\u5C71\u7530")]
    [InlineData("BigFive", "big5", "\u5C71\u7530")]
    [InlineData("UHC", "ks_c_5601-1987", "\uD55C\uAE00")]
    [InlineData("PDFDocEncoding", "iso-8859-1", "G\u00E9rald")]
    [InlineData("Unknown", "iso-8859-1", "G\u00E9rald")]
    public void FdfStringsAreInTheEncodingOfTheFile(string fdfEncoding, string encodingName, string text)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(encodingName) ?? Encoding.GetEncoding(encodingName);
        string Encode(string value) => "<" + Convert.ToHexString(encoding.GetBytes(value)) + ">";
        var encoded = Encode(text);
        var unicode = "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("\u00E9\u5C71")) + ">";
        var stream = Convert.ToHexString(encoding.GetBytes(text)) + ">";
        var fdf = Encoding.Latin1.GetBytes("%FDF-1.2\n1 0 obj\n<< /FDF << /Encoding /" + fdfEncoding + " /Fields ["
            + "<< /T " + encoded + " /V " + encoded + " >> << /T " + Encode("unicode") + " /V " + unicode + " >> << /T " + Encode("array") + " /V [" + encoded + " " + unicode + "] >> << /T " + Encode("stream") + " /V 2 0 R >>"
            + "] >> >>\nendobj\n2 0 obj\n<< /Filter /ASCIIHexDecode /Length " + stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " >>\nstream\n" + stream + "\nendstream\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");

        var data = PdfFormData.ParseFdf(fdf);

        Assert.Equal([text, "unicode", "array", "stream"], data.Fields.Select(field => field.Name));
        Assert.Equal([text], data.Fields[0].Values);
        Assert.Equal(["\u00E9\u5C71"], data.Fields[1].Values);
        Assert.Equal([text, "\u00E9\u5C71"], data.Fields[2].Values);
        Assert.Equal([text], data.Fields[3].Values);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>", "iso-8859-1", false)]
    [InlineData("<?xml version='1.0' encoding = 'windows-1252' standalone='yes' ?>", "windows-1252", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "utf-8", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "utf-8", true)]
    [InlineData("<?xml version=\"1.0\"?>", "utf-8", false)]
    [InlineData("", "utf-8", true)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", "utf-16", true)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", "utf-16BE", true)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", "utf-16BE", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", "utf-16", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-16\"?>", "utf-8", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"unknown\"?>", "utf-8", false)]
    [InlineData("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>", "utf-8", true)]
    public void XfdfStreamsAreReadInTheirEncoding(string declaration, string encodingName, bool hasPreamble)
    {
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(encodingName) ?? Encoding.GetEncoding(encodingName);

        // The value is after the bytes read to find the encoding
        var xml = declaration + "<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields><field name=\"filler\"><value>" + new string('x', 5000) + "</value></field><field name=\"name\"><value>G\u00E9rald</value></field></fields></xfdf>";
        using var stream = new MemoryStream([.. hasPreamble ? encoding.GetPreamble() : [], .. encoding.GetBytes(xml)]);

        var data = PdfFormData.ParseXfdf(stream);

        Assert.Equal(["filler", "name"], data.Fields.Select(field => field.Name));
        Assert.Equal("G\u00E9rald", data.Fields[1].Value);
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData("<html/>")]
    [InlineData("<xfdf><fields>")]
    [InlineData("<!DOCTYPE xfdf [<!ENTITY e \"x\">]><xfdf/>")]
    public void InvalidXfdfIsRejected(string xml)
    {
        Assert.Throws<InvalidPdfContentException>(() => PdfFormData.ParseXfdf(xml));
    }

    [Fact]
    public void FormDataWritesCharactersXmlCannotHold()
    {
        var data = new PdfFormData();
        data.Fields.Add(new PdfFormDataField("a.b", "x\u0001\uD800y"));
        data.Fields.Add(new PdfFormDataField("a", ["1", "2"]));

        var xfdf = PdfFormData.ParseXfdf(data.ToXfdf());
        var fdf = PdfFormData.ParseFdf(data.ToFdf());

        Assert.Equal(["a.b = x\uFFFD\uFFFDy", "a = 1, 2"], xfdf.Fields.Select(field => field.ToString()));
        Assert.Equal(["a = 1, 2", "a.b = x\u0001\uFFFDy"], fdf.Fields.Select(field => field.ToString()));
        Assert.Throws<InvalidPdfContentException>(() => PdfFormData.ParseFdf("%FDF-1.2\n1 0 obj\n<< >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF"u8));
    }

    [Fact]
    public void FormDataWritesNamesOfManyPartsToAFixedPoint()
    {
        // The files nest a field per partial name: the readers read 64 levels
        var name = string.Join('.', Enumerable.Repeat("p", 100));
        var data = new PdfFormData();
        data.Fields.Add(new PdfFormDataField(name, "x"));

        var xfdf = PdfFormData.ParseXfdf(data.ToXfdf());
        var fdf = PdfFormData.ParseFdf(data.ToFdf());

        Assert.Equal([name + " = x"], xfdf.Fields.Select(field => field.ToString()));
        Assert.Equal([name + " = x"], fdf.Fields.Select(field => field.ToString()));
        Assert.Equal(data.ToXfdf(), xfdf.ToXfdf());
    }

    [Fact]
    public void FieldsWhoseKidsReferToTheFieldAreRead()
    {
        var kids = string.Join(' ', Enumerable.Repeat("4 0 R", 8));
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /CO [4 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, "<< /T (a) /Kids [" + kids + "] >>");

        var form = PdfDocument.Open(file.ToArray()).Form;

        var field = Assert.Single(form.Fields);
        Assert.False(field.IsTerminal);
        Assert.HasCount(8, field.Children);
        Assert.Empty(form.GetFields());
        Assert.Single(form.CalculationOrder);
    }

    [Fact]
    public void FormScriptsAreRead()
    {
        var data = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R 11 0 R 12 0 R] /CO [12 0 R] >> /Names << /JavaScript << /Names [(init) << /S /JavaScript /JS (var rate = 0.2;) >> (stream) << /S /JavaScript /JS 20 0 R >>] >> >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [10 0 R 11 0 R 12 0 R] >>")
            .Add(10, "<< /FT /Tx /T (Price) /Type /Annot /Subtype /Widget /Rect [10 250 150 270] /P 3 0 R /AA << /K << /S /JavaScript /JS (AFNumber_Keystroke\\(2, 0, 0, 0, \"\", true\\);) >> /F << /S /JavaScript /JS (AFNumber_Format\\(2, 0, 0, 0, \"$\", true\\);) >> >> >>")
            .Add(11, "<< /FT /Tx /T (Quantity) /Type /Annot /Subtype /Widget /Rect [10 220 150 240] /P 3 0 R /AA << /V << /S /URI /URI (https://example.com) >> >> >>")
            .Add(12, "<< /FT /Tx /T (Total) /Ff 1 /Type /Annot /Subtype /Widget /Rect [10 190 150 210] /P 3 0 R /DA (/Helv 10 Tf 0 g) /AA << /C << /S /JavaScript /JS (AFSimple_Calculate\\(\"PRD\", \"Price, Quantity\"\\);) >> >> >>")
            .Add(20, HandWrittenPdf.Stream("function twice(x) { return 2 * x; }"))
            .ToArray();
        var document = PdfDocument.Open(data);
        var form = document.Form;

        #region Pdf_ReadFormScripts
        var total = form.FindField("Total")!;
        var calculate = total.Actions.Calculate?.Script;
        var order = form.CalculationOrder;
        var documentScripts = document.JavaScripts;
        #endregion

        Assert.Equal("AFSimple_Calculate(\"PRD\", \"Price, Quantity\");", calculate);
        Assert.Equal(["Total"], order.Select(field => field.FullName));
        Assert.Equal(["init", "stream"], documentScripts.Keys);
        Assert.Equal("function twice(x) { return 2 * x; }", documentScripts["stream"]);
        var price = form.FindField("Price")!.Actions;
        Assert.StartsWith("AFNumber_Keystroke", price.Keystroke!.Script, StringComparison.Ordinal);
        Assert.StartsWith("AFNumber_Format", price.Format!.Script, StringComparison.Ordinal);
        Assert.Null(price.Validate);
        Assert.Null(form.FindField("Quantity")!.Actions.Validate);

        // A format script shows a text, while the value keeps the number
        var textField = (PdfTextField)form.FindField("Price")!;
        textField.SetValue("1234.5", "$1,234.50");
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("1234.5", read.Form.FindField("Price")!.Value);
        var appearance = Encoding.Latin1.GetString(read.Form.FindField("Price")!.Dictionary.Get<PdfDictionary>(AP)!.Get<PdfStream>(PdfNames.N)!.GetDecodedData());
        Assert.Contains("($1,234.50) Tj", appearance, StringComparison.Ordinal);
        Assert.DoesNotContain("1234.5", appearance, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => ((PdfTextField)form.FindField("Total")!).SetValue("1", "1"));
    }

    [Fact]
    public void TheFieldsNextToASignatureAreRemovedWhenFlattened()
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 8 0 R] /CO [5 0 R 7 0 R 8 0 R] >> /StructTreeRoot 10 0 R >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [5 0 R 6 0 R 7 0 R 8 0 R] >>")
            .Add(4, "<< /T (form) /Kids [5 0 R 6 0 R 9 0 R] >>")
            .Add(5, "<< /Type /Annot /Subtype /Widget /Parent 4 0 R /FT /Tx /T (text) /V (Hello) /DA (/Helv 12 Tf) /Rect [0 0 100 20] /P 3 0 R /StructParent 0 >>")
            .Add(6, "<< /Type /Annot /Subtype /Widget /Parent 4 0 R /FT /Sig /T (signature) /V << /Type /Sig /Contents <00> >> /Rect [0 0 0 0] /P 3 0 R /StructParent 1 >>")
            .Add(7, "<< /Type /Annot /Subtype /Widget /Parent 9 0 R /FT /Tx /T (nested) /Rect [0 40 100 60] /P 3 0 R >>")
            .Add(8, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (top) /Rect [0 80 100 100] /P 3 0 R >>")
            .Add(9, "<< /T (group) /Parent 4 0 R /Kids [7 0 R] >>")
            .Add(10, "<< /Type /StructTreeRoot /K [11 0 R 12 0 R] >>")
            .Add(11, "<< /Type /StructElem /S /Form /P 10 0 R /K << /Type /OBJR /Obj 5 0 R /Pg 3 0 R >> >>")
            .Add(12, "<< /Type /StructElem /S /Form /P 10 0 R /K [<< /Type /OBJR /Obj 6 0 R /Pg 3 0 R >>] >>");
        var document = PdfDocument.Open(file.ToArray());

        document.Form.Flatten();

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal(["form.signature"], read.Form.GetFields().Select(field => field.FullName));
        var root = Assert.Single(read.Form.Fields);
        Assert.HasCount(1, root.Dictionary.Get<PdfArray>(PdfNames.Kids)!);
        Assert.Null(read.Form.Dictionary![PdfName.Create("CO")]);
        Assert.HasCount(1, read.Pages[0].Annotations);
        var elements = read.StructureTree.Elements;
        Assert.Null(elements[0].Dictionary[PdfNames.K]);
        Assert.HasCount(1, elements[1].Dictionary.Get<PdfArray>(PdfNames.K)!);
    }

    private const string XfaTemplate = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1" layout="tb"><pageSet><pageArea name="Page1"><contentArea w="300pt" h="300pt"/></pageArea></pageSet><subform name="Page1"><bind match="none"/><field name="Name"><ui><textEdit/></ui></field><field name="Email"><ui><textEdit/></ui><bind match="dataRef" ref="$.Contact.Email"/></field><field name="Phone"><ui><textEdit/></ui><bind match="dataRef" ref="$record.Phone"/></field><field name="Notes"><ui><textEdit allowRichText="1"/></ui><value><exData contentType="text/html"/></value></field><field name="Agree"><ui><checkButton/></ui><items><integer>1</integer><integer>0</integer></items></field><field name="Colors"><ui><choiceList open="multiSelect"/></ui></field><field name="Total"><ui><numericEdit/></ui><bind match="global"/></field></subform></subform></template>""";

    private const string XfaDatasets = """<xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form1><Name>Old</Name><Contact><Email>old@example.com</Email></Contact><Agree>0</Agree><Items><Item>A</Item><Item>B</Item></Items></form1></xfa:data></xfa:datasets>""";

    /// <summary>
    /// A hybrid form written by hand: an XFA form (a template and its data) and the fields of the interactive form generated
    /// from it, named after the template (<c>form1[0].Page1[0].Name[0]</c>). <c>/XFA</c> is an array of packets or one stream.
    /// </summary>
    private static byte[] CreateXfaForm(bool singleStream, bool withDatasets = true)
    {
        const string Widget = " /Type /Annot /Subtype /Widget /Rect [10 10 150 30] /P 3 0 R";
        var datasets = withDatasets ? XfaDatasets : "";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /NeedsRendering false /AcroForm << /Fields [10 0 R 19 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 40 0 R >> >> /XFA " + (singleStream ? "20 0 R" : withDatasets ? "[(preamble) 20 0 R (template) 21 0 R (datasets) 22 0 R (postamble) 23 0 R]" : "[(preamble) 20 0 R (template) 21 0 R (postamble) 23 0 R]") + " >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /Annots [12 0 R 13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 18 0 R 19 0 R] >>")
            .Add(10, "<< /T (form1[0]) /Kids [11 0 R] >>")
            .Add(11, "<< /T (Page1[0]) /Parent 10 0 R /Kids [12 0 R 13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 18 0 R] >>")
            .Add(12, "<< /FT /Tx /T (Name[0]) /Parent 11 0 R /V (Old)" + Widget + " >>")
            .Add(13, "<< /FT /Tx /T (Email[0]) /Parent 11 0 R" + Widget + " >>")
            .Add(14, "<< /FT /Tx /T (Phone[0]) /Parent 11 0 R" + Widget + " >>")
            .Add(15, "<< /FT /Tx /Ff 33554432 /T (Notes[0]) /Parent 11 0 R /V (Bold) /RV (<body><p><b>Bold</b></p></body>)" + Widget + " >>")
            .Add(16, "<< /FT /Btn /T (Agree[0]) /Parent 11 0 R /V /Off /AS /Off /AP << /N << /1 30 0 R /Off 30 0 R >> >>" + Widget + " >>")
            .Add(17, "<< /FT /Ch /Ff 2097152 /T (Colors[0]) /Parent 11 0 R /Opt [(red) (blue)]" + Widget + " >>")
            .Add(18, "<< /FT /Tx /T (Total[0]) /Parent 11 0 R /V (10)" + Widget + " >>")
            .Add(19, "<< /FT /Tx /T (Other) /V (Not in the template)" + Widget + " >>")
            .Add(30, HandWrittenPdf.Stream(" ", " /Type /XObject /Subtype /Form /BBox [0 0 140 20]"))
            .Add(40, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        if (singleStream)
        {
            file.Add(20, HandWrittenPdf.Stream("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + XfaTemplate + datasets + "</xdp:xdp>"));
        }
        else
        {
            file.Add(20, HandWrittenPdf.Stream("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">"))
                .Add(21, HandWrittenPdf.Stream(XfaTemplate))
                .Add(23, HandWrittenPdf.Stream("</xdp:xdp>"));
            if (withDatasets)
            {
                file.Add(22, HandWrittenPdf.Stream(XfaDatasets));
            }
        }

        return file.ToArray();
    }

    private static string[] GetXfaPacketNames(bool singleStream) => singleStream ? ["template", "datasets"] : ["preamble", "template", "datasets", "postamble"];

    private const string XfaScripts = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1"><variables><script name="v" contentType="application/x-javascript">remaining()</script></variables><field name="a"><event activity="click"><script contentType="application/x-javascript">remaining()</script></event><calculate><script>remaining()</script></calculate></field></subform></template>""";

    private static PdfDocument OpenXfaPackets(params string[] packets)
    {
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /NeedsRendering true /AcroForm << /Fields [] /XFA [" + string.Concat(packets.Select((_, i) => string.Create(CultureInfo.InvariantCulture, $"(p{i}) {20 + i} 0 R "))) + "] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R >>");
        for (var i = 0; i < packets.Length; i++)
        {
            file.Add(20 + i, HandWrittenPdf.Stream(packets[i]));
        }

        return PdfDocument.Open(file.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptimizerRemovesTheScriptsOfTheXfaForm(bool singleStream)
    {
        // An element of the data can have the name of the scripts
        const string Data = """<xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form1><script>data</script></form1></xfa:data></xfa:datasets>""";
        const string Start = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">";
        const string End = "</xdp:xdp>";
        var document = singleStream ? OpenXfaPackets(Start + XfaScripts + Data + End) : OpenXfaPackets(Start, XfaScripts, Data, End);
        if (singleStream)
        {
            document.Form.Dictionary![PdfXfaForm.XfaName] = document.Form.Dictionary.Get<PdfArray>(PdfXfaForm.XfaName)![1];
        }

        var options = new PdfOptimizationOptions { RemoveJavaScript = true };
        var plan = PdfOptimizer.CreatePlan(document, options);

        Assert.Equal("Remove the scripts of the XFA form", Assert.Single(plan.Actions).Description);
        Assert.HasCount(1, PdfOptimizer.Apply(plan));
        var saved = document.ToByteArray(new PdfSaveOptions { UseObjectStreams = false, CompressStreams = false });
        Assert.DoesNotContain("remaining", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        var read = PdfDocument.Open(saved);
        Assert.Contains("<script>data</script>", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.Contains("activity=\"click\"", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        Assert.Empty(PdfOptimizer.CreatePlan(read, options).Actions);
    }

    [Theory]
    [InlineData("<a", "", true)] // not a document
    [InlineData("<!DOCTYPE a [<!ENTITY b 'c'>]><a/>", "", true)]
    [InlineData("<x><template xmlns='http://www.xfa.org/schema/xfa-template/3.3/'><event><script>1", "</script></event></template></x>", true)] // a script in two packets
    [InlineData("<x><!--", "<a><![CDATA[--><template><script>1</script></template><!--]]></a>--></x>", true)] // a script in the whole document only
    [InlineData("<x><template xmlns='http://www.xfa.org/schema/xfa-template/3.3/'><event>", "</event></template></x>", false)]
    [InlineData("<template xmlns='http://www.xfa.org/schema/xfa-template/3.3/'/>", "<config xmlns='http://www.xfa.org/schema/xci/3.0/'><present><script/></present></config>", false)] // no first and last packets
    public void OptimizerRemovesTheXfaFormWhoseScriptsCannotBeRemovedAlone(string first, string second, bool isRemoved)
    {
        var document = OpenXfaPackets(first, second);
        var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions { RemoveJavaScript = true });

        PdfOptimizer.Apply(plan);

        Assert.Equal(isRemoved ? ["Remove the XFA form: its scripts cannot be removed alone"] : [], plan.Actions.Select(action => action.Description));
        Assert.Equal(!isRemoved, document.Form.Dictionary!.ContainsKey(PdfXfaForm.XfaName));
        Assert.Equal(!isRemoved, document.Catalog.ContainsKey(PdfName.Create("NeedsRendering")));
    }

    [Fact]
    public void OptimizerRemovesTheXfaFormOnce()
    {
        var plan = PdfOptimizer.CreatePlan(OpenXfaPackets(XfaScripts), new PdfOptimizationOptions { RemoveJavaScript = true, RemoveXfa = true });

        Assert.Equal(PdfOptimizationActionKind.RemoveXfa, Assert.Single(plan.Actions).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Example_ReadXfaData(bool singleStream)
    {
        var data = CreateXfaForm(singleStream);

        #region Pdf_ReadXfaData
        var document = PdfDocument.Open(data);
        var xfa = document.Form.Xfa!;
        var packets = xfa.Packets.Select(packet => packet.Name).ToList();
        var name = xfa.GetValue("form1.Name");
        var secondItem = xfa.GetValue("form1.Items.Item[1]");

        // The whole data, as XML
        var record = xfa.LoadData().Elements().First();
        #endregion

        Assert.Equal(singleStream, xfa.IsSingleStream);
        Assert.Equal(GetXfaPacketNames(singleStream), packets);
        Assert.Equal("Old", name);
        Assert.Equal("B", secondItem);
        Assert.Equal("form1", record.Name.LocalName);
        Assert.Equal("A", xfa.GetValue("form1.Items.Item"));
        Assert.Equal("old@example.com", xfa.GetValue("$record.Contact.Email"));
        Assert.Equal("Old", xfa.GetValue("xfa.datasets.data.form1[0].Name[0]"));
        Assert.Equal("Old", xfa.GetValue("$data.form1.Name"));
        Assert.Null(xfa.GetValue("form1.Items"));
        Assert.Null(xfa.GetValue("form1.Missing"));
        Assert.Null(xfa.GetValue("form1.Items.Item[2]"));
        Assert.True(XNode.DeepEquals(XElement.Parse(XfaTemplate), xfa.FindPacket("template")!.Load().Root));
        Assert.Null(xfa.FindPacket("config"));
    }

    [Fact]
    public void ASingleStreamXfaFormIsParsedOnce()
    {
        // A template of 1 MB: its parsing is what the values cost
        var template = "<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\">" + string.Concat(Enumerable.Repeat("<field name=\"a\"/>", 60_000)) + "</template>";
        var xdp = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + template + "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><name>x</name></form1></xfa:data></xfa:datasets></xdp:xdp>";
        var document = PdfDocument.Open(CreateForm([], "/XFA 11 0 R"));
        var stream = new PdfStream();
        stream.SetData(Encoding.UTF8.GetBytes(xdp));
        document.Form.Dictionary![PdfXfaForm.XfaName] = document.Objects.Add(stream);
        var xfa = document.Form.Xfa!;
        Assert.Equal("x", xfa.GetValue("form1.name"));

        var parse = Measure(() => PdfXfaXml.Load(stream.GetDecodedData()));
        var serialize = Measure(() => PdfXfaXml.Serialize(XDocument.Parse(xdp))) - Measure(() => XDocument.Parse(xdp));
        var get = Measure(() => xfa.GetValue("form1.name"));
        var set = Measure(() => xfa.SetValue("form1.name", "y"));

        Assert.True(get < parse * 1.5, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"GetValue: {get} bytes, {parse} for one parse"));
        Assert.True(set < (parse * 1.5) + serialize, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SetValue: {set} bytes, {parse} for one parse, {serialize} to write"));
        Assert.Equal("y", xfa.GetValue("form1.name"));
        Assert.Equal(["template", "datasets"], xfa.Packets.Select(packet => packet.Name));

        static long Measure(Action action)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
    }

    [Fact]
    public void AFormWithoutXfaHasNoXfaForm()
    {
        Assert.Null(PdfDocument.Open(CreateForm()).Form.Xfa);
        Assert.Null(new PdfDocument().Form.Xfa);
        Assert.Throws<InvalidOperationException>(() => PdfDocument.Open(CreateForm()).Form.SynchronizeXfaData());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Example_SetXfaValue(bool singleStream)
    {
        var data = CreateXfaForm(singleStream);

        #region Pdf_SetXfaValue
        var document = PdfDocument.Open(data);
        var xfa = document.Form.Xfa!;
        xfa.SetValue("form1.Name", "Jane Doe");

        // The nodes the data does not have are created
        xfa.SetValue("form1.Items.Item[2]", "C");
        var output = document.ToByteArray();
        #endregion

        var read = PdfDocument.Open(output).Form.Xfa!;
        Assert.Equal(singleStream, read.IsSingleStream);
        Assert.Equal(GetXfaPacketNames(singleStream), read.Packets.Select(packet => packet.Name));
        Assert.Equal("Jane Doe", read.GetValue("form1.Name"));
        Assert.Equal("C", read.GetValue("form1.Items.Item[2]"));
        Assert.Equal("B", read.GetValue("form1.Items.Item[1]"));
        Assert.Equal("old@example.com", read.GetValue("form1.Contact.Email"));

        // Only the data changed
        Assert.True(XNode.DeepEquals(XElement.Parse(XfaTemplate), read.FindPacket("template")!.Load().Root));
        Assert.Equal("Old", PdfDocument.Open(output).Form.FindField("form1[0].Page1[0].Name[0]")!.Value);
        var datasets = read.FindPacket("datasets")!.Load().Root!;
        Assert.Equal("xfa", datasets.GetPrefixOfNamespace("http://www.xfa.org/schema/xfa-data/1.0/"));
        if (!singleStream)
        {
            Assert.Equal("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">", Encoding.UTF8.GetString(((PdfStream)PdfDocument.Open(output).Form.Dictionary!.Get<PdfArray>(PdfName.Create("XFA"))!.GetResolved(1)).GetDecodedData()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XfaValuesAreWrittenAsXmlText(bool singleStream)
    {
        var document = PdfDocument.Open(CreateXfaForm(singleStream));
        var xfa = document.Form.Xfa!;

        xfa.SetValue("form1.Name", "<a> & \"b\"\r\nline\u0001\uD800");
        xfa.SetValue("form1.Agree", null);
        xfa.SetValue("form1.New.Value", "");

        var read = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        Assert.Equal("<a> & \"b\"\r\nline��", read.GetValue("form1.Name"));
        Assert.Equal("", read.GetValue("form1.Agree"));
        Assert.Equal("", read.GetValue("form1.New.Value"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("form1..Name")]
    [InlineData("form1.Items.Item[*]")]
    [InlineData("form1.Items.Item[-1]")]
    [InlineData("form1.Items.Item[a]")]
    [InlineData("form1.#subform")]
    [InlineData("form1.Name[0")]
    [InlineData("$template.form1")]
    [InlineData("form1.Items.Item[5]")]
    public void InvalidXfaPathsAreRejected(string path)
    {
        var xfa = PdfDocument.Open(CreateXfaForm(singleStream: false)).Form.Xfa!;

        Assert.Throws<ArgumentException>(() => xfa.SetValue(path, "x"));
        if (path is not "form1.Items.Item[5]")
        {
            Assert.Throws<ArgumentException>(() => xfa.GetValue(path));
        }
    }

    [Fact]
    public void AnXfaDataGroupIsNotAValue()
    {
        var xfa = PdfDocument.Open(CreateXfaForm(singleStream: false)).Form.Xfa!;

        Assert.Throws<InvalidOperationException>(() => xfa.SetValue("form1.Items", "x"));
        Assert.Equal("A", xfa.GetValue("form1.Items.Item"));

        // An empty node marked as a group is a group too, and a node marked as a value is a value
        XNamespace xfaData = "http://www.xfa.org/schema/xfa-data/1.0/";
        var data = xfa.LoadData();
        data.Element("form1")!.Add(new XElement("Lines", new XAttribute(xfaData + "dataNode", "dataGroup")), new XElement("Note", new XAttribute(xfaData + "dataNode", "dataValue"), new XElement("b", "x")));
        xfa.SaveData(data);

        Assert.Null(xfa.GetValue("form1.Lines"));
        Assert.Throws<InvalidOperationException>(() => xfa.SetValue("form1.Lines", "x"));
        Assert.Equal("x", xfa.GetValue("form1.Note"));
        xfa.SetValue("form1.Note", "y");
        Assert.Equal("y", xfa.GetValue("form1.Note"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AValueWrittenToANullXfaNodeIsNotNull(bool singleStream)
    {
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        var document = PdfDocument.Open(CreateXfaForm(singleStream));
        var xfa = document.Form.Xfa!;
        var data = xfa.LoadData();
        var record = data.Element("form1")!;
        record.Add(new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName));
        record.Element("Name")!.ReplaceWith(new XElement("Name", new XAttribute(xsi + "nil", "true")));
        record.Element("Agree")!.ReplaceWith(new XElement("Agree", new XAttribute(xsi + "nil", "true")));
        record.Add(new XElement("Other", new XAttribute(xsi + "nil", "true")));
        xfa.SaveData(data);
        Assert.Null(xfa.GetValue("form1.Name"));
        Assert.Null(xfa.GetValue("form1.Other"));

        xfa.SetValue("form1.Other", "Set");
        document.Form.FindField("form1[0].Page1[0].Name[0]")!.Value = "Jane";
        ((PdfCheckBoxField)document.Form.FindField("form1[0].Page1[0].Agree[0]")!).IsChecked = true;
        document.Form.SynchronizeXfaData();

        var read = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        Assert.Equal("Set", read.GetValue("form1.Other"));
        Assert.Equal("Jane", read.GetValue("form1.Name"));
        Assert.Equal("1", read.GetValue("form1.Agree"));
        var readRecord = read.LoadData().Element("form1")!;
        Assert.Null(readRecord.Element("Name")!.Attribute(xsi + "nil"));
        Assert.Null(readRecord.Element("Agree")!.Attribute(xsi + "nil"));
        Assert.Null(readRecord.Element("Other")!.Attribute(xsi + "nil"));
    }

    [Fact]
    public void XfaFieldsWhoseNamesAreNotXmlNamesAreSkipped()
    {
        var template = """<template xmlns="http://www.xfa.org/schema/xfa-template/3.3/"><subform name="form1"><field name="bad name"/><subform name="bad group"><field name="Inner"/></subform><field name="Good"/></subform></template>""";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /XFA [(template) 20 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Add(10, "<< /T (form1[0]) /Kids [<< /FT /Tx /T (bad name[0]) /V (x) >> 11 0 R << /FT /Tx /T (Good[0]) /V (y) >>] >>")
            .Add(11, "<< /T (bad group[0]) /Parent 10 0 R /Kids [<< /FT /Tx /T (Inner[0]) /V (z) >>] >>")
            .Add(20, HandWrittenPdf.Stream(template));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Form.SynchronizeXfaData();

        Assert.Equal(["form1[0].Good[0]"], result.UpdatedFields);
        Assert.Contains("not an XML name", result.SkippedFields["form1[0].bad name[0]"], StringComparison.Ordinal);
        Assert.Contains("not a path of names", result.SkippedFields["form1[0].bad group[0].Inner[0]"], StringComparison.Ordinal);
        Assert.Equal("y", document.Form.Xfa!.GetValue("form1.Good"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADatasetsPacketIsAddedWhenTheFormHasNone(bool singleStream)
    {
        var document = PdfDocument.Open(CreateXfaForm(singleStream, withDatasets: false));
        var xfa = document.Form.Xfa!;
        Assert.Null(xfa.GetValue("form1.Name"));
        Assert.Empty(xfa.LoadData().Elements());

        xfa.SetValue("form1.Name", "Jane");

        var read = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        Assert.Equal(GetXfaPacketNames(singleStream), read.Packets.Select(packet => packet.Name));
        Assert.Equal("Jane", read.GetValue("form1.Name"));
    }

    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"e\">]><x>&e;</x>")]
    [InlineData("<xmlns:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"/>")]
    [InlineData("<?xml version=\"1.0IIIIIIII\u00E6\u00E6\u00E6\u00E6\u00E6\u00E6IIIIIIIIIIIIIIIIIIIIIIIIIIIIIII\"?>")]
    public void InvalidXfaPacketsAreRejected(string xml)
    {
        var document = PdfDocument.Open(CreateXfaForm(singleStream: false));
        var packet = document.Form.Xfa!.FindPacket("datasets")!;
        ((PdfStream)document.Form.Dictionary!.Get<PdfArray>(PdfName.Create("XFA"))!.GetResolved(5)).SetData(Encoding.UTF8.GetBytes(xml));

        Assert.Throws<InvalidPdfContentException>(packet.Load);
        Assert.Throws<InvalidPdfContentException>(() => document.Form.Xfa!.GetValue("x"));
        Assert.Throws<InvalidPdfContentException>(document.Form.Xfa!.FindPacket("preamble")!.Load);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnXfaPacketWithDeeplyNestedElementsIsRejected(bool singleStream)
    {
        const int Depth = 100_000;
        var document = PdfDocument.Open(CreateXfaForm(singleStream));
        var datasets = "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data>" + string.Concat(Enumerable.Repeat("<a>", Depth)) + string.Concat(Enumerable.Repeat("</a>", Depth)) + "</xfa:data></xfa:datasets>";
        var form = document.Catalog.Get<PdfDictionary>(PdfNames.AcroForm)!;
        var stream = singleStream ? form.Get<PdfStream>(PdfName.Create("XFA"))! : (PdfStream)form.Get<PdfArray>(PdfName.Create("XFA"))!.GetResolved(5);
        stream.SetData(Encoding.UTF8.GetBytes(singleStream ? "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">" + XfaTemplate + datasets + "</xdp:xdp>" : datasets));

        var xfa = document.Form.Xfa!;
        Assert.Throws<InvalidPdfContentException>(() => xfa.GetValue("b"));
        Assert.Throws<InvalidPdfContentException>(() => xfa.SetValue("b", "value"));
        Assert.Throws<InvalidPdfContentException>(xfa.LoadData);
        Assert.Throws<InvalidPdfContentException>(() => xfa.FindPacket("datasets")!.Load());
        Assert.Throws<InvalidPdfContentException>(document.Form.SynchronizeXfaData);
    }

    [Theory]
    [InlineData(true, 60, true)]
    [InlineData(true, 70, false)]
    [InlineData(false, 60, true)]
    [InlineData(false, 70, false)]
    public void TheLengthOfTheNamesOfTheFormDataIsLimited(bool isFdf, int count, bool isValid)
    {
        // The fields have the name of their parent, which has 1 MB
        var name = new string('n', 1_000_000);
        Func<PdfFormData> parse;
        if (isFdf)
        {
            var kids = string.Concat(Enumerable.Range(0, count).Select(i => $"<< /T (f{i}) /V (a) >>"));
            var fdf = Encoding.Latin1.GetBytes("%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [<< /T (" + name + ") /Kids [" + kids + "] >>] >> >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");
            parse = () => PdfFormData.ParseFdf(fdf);
        }
        else
        {
            var fields = string.Concat(Enumerable.Range(0, count).Select(i => $"<field name=\"f{i}\"><value>a</value></field>"));
            parse = () => PdfFormData.ParseXfdf("<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields><field name=\"" + name + "\">" + fields + "</field></fields></xfdf>");
        }

        if (isValid)
        {
            Assert.HasCount(count, parse().Fields);
        }
        else
        {
            Assert.Throws<PdfResourceLimitException>(parse);
        }
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void TheXfaPacketsShareTheLimitOfTheDecodedData(int count, bool isValid)
    {
        var packet = "<a>" + new string(' ', 993) + "</a>";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /XFA [" + string.Concat(Enumerable.Repeat("(p) 4 0 R ", count)) + "] >> >>")
            .Add(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Add(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Add(4, HandWrittenPdf.Stream(packet));
        var packets = PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxDecodedStreamLength = 4000 }).Form.Xfa!.Packets;

        Assert.HasCount(count, packets);
        Assert.All(packets.Take(4), packet => Assert.Equal("a", packet.Load().Root!.Name.LocalName));

        // A packet that is loaded again does not count twice
        Assert.All(packets.Take(4), packet => Assert.Equal("a", packet.Load().Root!.Name.LocalName));
        if (!isValid)
        {
            Assert.Throws<PdfResourceLimitException>(packets[4].Load);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheLongestXfaPathIsReadBack(bool singleStream)
    {
        var path = string.Join('.', Enumerable.Repeat("a", 256));
        var document = PdfDocument.Open(CreateXfaForm(singleStream));
        document.Form.Xfa!.SetValue(path, "value");

        Assert.Equal("value", PdfDocument.Open(document.ToByteArray()).Form.Xfa!.GetValue(path));
    }

    [Fact]
    public void AnXfaFieldWhoseDataPathIsTooLongIsSkipped()
    {
        // Each subform is bound to a path of 200 parts below the one of its parent
        var reference = string.Join('.', Enumerable.Repeat("a", 200));
        var template = "<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"><subform name=\"form1\"><bind match=\"dataRef\" ref=\"$." + reference + "\"/><subform name=\"Page1\"><bind match=\"dataRef\" ref=\"$." + reference + "\"/><field name=\"Name\"/></subform></subform></template>";
        var document = PdfDocument.Open(CreateXfaForm(singleStream: true));
        document.Form.Xfa!.FindPacket("template")!.Save(XDocument.Parse(template));

        var result = document.Form.SynchronizeXfaData();

        Assert.Empty(result.UpdatedFields);
        Assert.Contains("more than 256 parts", result.SkippedFields.Single(field => field.Key.Contains("Name", StringComparison.Ordinal)).Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Example_SynchronizeXfaData(bool singleStream)
    {
        var data = CreateXfaForm(singleStream);

        #region Pdf_SynchronizeXfaData
        var document = PdfDocument.Open(data);
        var form = document.Form;
        form.FindField("form1[0].Page1[0].Name[0]")!.Value = "Jane Doe";
        form.FindField("form1[0].Page1[0].Email[0]")!.Value = "jane@example.com";
        ((PdfCheckBoxField)form.FindField("form1[0].Page1[0].Agree[0]")!).IsChecked = true;

        // The values of the fields are written to the data of the XFA form
        var result = form.SynchronizeXfaData();
        #endregion

        Assert.Equal(["form1[0].Page1[0].Name[0]", "form1[0].Page1[0].Email[0]", "form1[0].Page1[0].Phone[0]", "form1[0].Page1[0].Agree[0]"], result.UpdatedFields);
        Assert.Equal(["Other", "form1[0].Page1[0].Colors[0]", "form1[0].Page1[0].Notes[0]", "form1[0].Page1[0].Total[0]"], result.SkippedFields.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("rich text", result.SkippedFields["form1[0].Page1[0].Notes[0]"], StringComparison.Ordinal);
        Assert.Contains("several choices", result.SkippedFields["form1[0].Page1[0].Colors[0]"], StringComparison.Ordinal);
        Assert.Contains("global binding", result.SkippedFields["form1[0].Page1[0].Total[0]"], StringComparison.Ordinal);
        Assert.Contains("no field of this name", result.SkippedFields["Other"], StringComparison.Ordinal);

        var read = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        Assert.Equal("Jane Doe", read.GetValue("form1.Name"));
        Assert.Equal("jane@example.com", read.GetValue("form1.Contact.Email"));
        Assert.Equal("", read.GetValue("form1.Phone"));
        Assert.Equal("1", read.GetValue("form1.Agree"));
        Assert.Null(read.GetValue("form1.Total"));
        Assert.Null(read.GetValue("form1.Notes"));
        Assert.Null(read.GetValue("form1.Page1"));
        Assert.True(XNode.DeepEquals(XElement.Parse(XfaTemplate), read.FindPacket("template")!.Load().Root));

        // Unchecked, the check box writes the off value of its items
        ((PdfCheckBoxField)form.FindField("form1[0].Page1[0].Agree[0]")!).IsChecked = false;
        form.SynchronizeXfaData();
        Assert.Equal("0", form.Xfa!.GetValue("form1.Agree"));
    }

    [Fact]
    public void XfaFieldsAreSynchronizedByTheIndexesOfTheirNames()
    {
        var template = """<template xmlns="http://www.xfa.org/schema/xfa-template/2.8/"><subform name="order"><subform name="Line"><field name="Product"/></subform><subform><field name="Comment"><bind match="none"/></field><field name="Code"><bind match="dataRef" ref="$data.codes.code[1]"/></field><field name="Bad"><bind match="dataRef" ref="$.items[*].x"/></field></subform></subform></template>""";
        var file = new HandWrittenPdf()
            .Add(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /XFA [(template) 20 0 R] >> >>")
            .Add(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Add(10, "<< /T (order[0]) /Kids [11 0 R 12 0 R 13 0 R] >>")
            .Add(11, "<< /T (Line[0]) /Parent 10 0 R /Kids [<< /FT /Tx /T (Product[0]) /V (Apple) >>] >>")
            .Add(12, "<< /T (Line[1]) /Parent 10 0 R /Kids [<< /FT /Tx /T (Product[0]) /V (Pear) >>] >>")
            .Add(13, "<< /T (#subform[0]) /Parent 10 0 R /Kids [<< /FT /Tx /T (Comment[0]) /V (x) >> << /FT /Tx /T (Code[0]) /V (B) >> << /FT /Tx /T (Bad[0]) /V (x) >> << /FT /Btn /Ff 65536 /T (Button[0]) >>] >>")
            .Add(20, HandWrittenPdf.Stream(template));
        var document = PdfDocument.Open(file.ToArray());

        var result = document.Form.SynchronizeXfaData();

        Assert.Equal(["order[0].Line[0].Product[0]", "order[0].Line[1].Product[0]"], result.UpdatedFields);
        Assert.Equal(["order[0].#subform[0].Bad[0]", "order[0].#subform[0].Button[0]", "order[0].#subform[0].Code[0]", "order[0].#subform[0].Comment[0]"], result.SkippedFields.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("previous index", result.SkippedFields["order[0].#subform[0].Code[0]"], StringComparison.Ordinal);
        Assert.Contains("not a path of names", result.SkippedFields["order[0].#subform[0].Bad[0]"], StringComparison.Ordinal);
        Assert.Contains("not bound", result.SkippedFields["order[0].#subform[0].Comment[0]"], StringComparison.Ordinal);
        Assert.Contains("no value", result.SkippedFields["order[0].#subform[0].Button[0]"], StringComparison.Ordinal);

        var xfa = PdfDocument.Open(document.ToByteArray()).Form.Xfa!;
        Assert.Equal(["template", "datasets"], xfa.Packets.Select(packet => packet.Name));
        Assert.Equal("Apple", xfa.GetValue("order.Line[0].Product"));
        Assert.Equal("Pear", xfa.GetValue("order.Line[1].Product"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Example_RemoveXfa(bool singleStream)
    {
        var document = PdfDocument.Open(CreateXfaForm(singleStream));

        #region Pdf_RemoveXfa
        // The fields of the interactive form are kept
        document.Form.Xfa?.RemoveFromDocument();
        #endregion

        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Null(read.Form.Xfa);
        Assert.False(read.Catalog.ContainsKey(PdfName.Create("NeedsRendering")));
        Assert.Equal("Old", read.Form.FindField("form1[0].Page1[0].Name[0]")!.Value);
    }
}
