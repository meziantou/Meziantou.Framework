using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.JavaScript;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Creates a script session on an order form (number, date and calculation scripts) and sets two values, as a server that
/// fills a form per request does. Each session defines the functions of the viewers before it runs the scripts of the form.
/// </summary>
[MemoryDiagnoser]
public class PdfFormScriptSessionBenchmark
{
    private byte[] _document = [];

    [GlobalSetup]
    public void Setup()
    {
        _document = CreateOrderForm();
    }

    [Benchmark(Baseline = true)]
    public PdfDocument OpenDocument() => PdfDocument.Open(_document);

    [Benchmark]
    public int CreateSession()
    {
        var document = PdfDocument.Open(_document);
        using var session = document.Form.CreateScriptSession();
        return session.InitializationDiagnostics.Count;
    }

    [Benchmark]
    public string? CreateSessionAndSetValues()
    {
        var document = PdfDocument.Open(_document);
        using var session = document.Form.CreateScriptSession();
        session.SetValue("Price", "12.5");
        session.SetValue("Quantity", "3");
        return document.Form.FindField("Total")!.Value;
    }

    private static byte[] CreateOrderForm()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var form = document.Form;
        var quantity = form.AddTextField(page, "Quantity", new PdfRectangle(50, 780, 200, 800));
        var price = form.AddTextField(page, "Price", new PdfRectangle(50, 750, 200, 770));
        var total = form.AddTextField(page, "Total", new PdfRectangle(50, 720, 200, 740), new PdfTextFieldOptions { IsReadOnly = true });
        var tax = form.AddTextField(page, "Tax", new PdfRectangle(50, 690, 200, 710), new PdfTextFieldOptions { IsReadOnly = true });
        var date = form.AddTextField(page, "Date", new PdfRectangle(50, 660, 200, 680));

        SetActions(quantity, keystroke: "AFNumber_Keystroke(0, 1, 0, 0, \"\", true);", validate: "AFRange_Validate(true, 1, true, 100);");
        SetActions(price, keystroke: "AFNumber_Keystroke(2, 0, 0, 0, \"\", true);", format: "AFNumber_Format(2, 0, 0, 0, \"$\", true);");
        SetActions(total, calculate: "AFSimple_Calculate(\"PRD\", new Array (\"Quantity\", \"Price\"));", format: "AFNumber_Format(2, 0, 0, 0, \"$\", true);");
        SetActions(tax, calculate: "event.value = taxOf(this.getField(\"Total\").value);", format: "AFPercent_Format(1, 0);");
        SetActions(date, keystroke: "AFDate_KeystrokeEx(\"yyyy-mm-dd\");", format: "AFDate_FormatEx(\"mmm d, yyyy\");");

        form.Dictionary![PdfName.Create("CO")] = new PdfArray(total.Reference!, tax.Reference!);
        document.Catalog[PdfName.Create("Names")] = new PdfDictionary
        {
            [PdfName.Create("JavaScript")] = new PdfDictionary
            {
                [PdfName.Create("Names")] = new PdfArray(PdfString.FromText("rates"), JavaScriptAction("var rate = 0.2; function taxOf(total) { return total > 0 ? rate : 0; }")),
            },
        };
        return document.ToByteArray();
    }

    private static void SetActions(PdfFormField field, string? keystroke = null, string? format = null, string? validate = null, string? calculate = null)
    {
        var actions = new PdfDictionary();
        void Add(string key, string? script)
        {
            if (script is not null)
            {
                actions[PdfName.Create(key)] = JavaScriptAction(script);
            }
        }

        Add("K", keystroke);
        Add("F", format);
        Add("V", validate);
        Add("C", calculate);
        field.Dictionary[PdfName.Create("AA")] = actions;
    }

    private static PdfDictionary JavaScriptAction(string script) => new()
    {
        [PdfName.Create("S")] = PdfName.Create("JavaScript"),
        [PdfName.Create("JS")] = PdfString.FromText(script),
    };
}
