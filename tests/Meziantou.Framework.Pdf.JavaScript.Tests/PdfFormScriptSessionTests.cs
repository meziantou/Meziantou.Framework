using System.Globalization;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.JavaScript.Tests;

public sealed class PdfFormScriptSessionTests
{
    /// <summary>
    /// An order form as form designers write it: the quantity and the price are numbers (AF keystroke and format), the
    /// total is calculated (AFSimple_Calculate) and formatted as currency, the tax is a percentage of the total computed by
    /// a custom script that calls a function of the document-level scripts, and the date is formatted.
    /// </summary>
    internal static PdfDocument CreateOrderForm()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var form = document.Form;
        var quantity = form.AddTextField(page, "Quantity", new PdfRectangle(50, 780, 200, 800));
        var price = form.AddTextField(page, "Price", new PdfRectangle(50, 750, 200, 770));
        var total = form.AddTextField(page, "Total", new PdfRectangle(50, 720, 200, 740), new PdfTextFieldOptions { IsReadOnly = true });
        var tax = form.AddTextField(page, "Tax", new PdfRectangle(50, 690, 200, 710), new PdfTextFieldOptions { IsReadOnly = true });
        var date = form.AddTextField(page, "Date", new PdfRectangle(50, 660, 200, 680));
        form.AddTextField(page, "Notes", new PdfRectangle(50, 630, 200, 650));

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
        return PdfDocument.Open(document.ToByteArray());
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

    [Fact]
    public void CalculationsRunWhenAValueIsSet()
    {
        var document = CreateOrderForm();

        #region PdfJavaScript_SetValue
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions
        {
            Timeout = TimeSpan.FromSeconds(1),
            MaxStatements = 1_000_000,
            MemoryLimit = 64 * 1024 * 1024,
        });

        scripts.SetValue("Price", "12.5");
        var result = scripts.SetValue("Quantity", "3");
        #endregion

        Assert.True(result.IsAccepted);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(["Quantity", "Total", "Tax"], result.Changes.Select(change => change.Field.FullName));
        Assert.Equal("3", document.Form.FindField("Quantity")!.Value);
        Assert.Equal("37.5", document.Form.FindField("Total")!.Value);
        var total = result.Changes.Single(change => change.Field.FullName == "Total");
        Assert.Equal("$37.50", total.DisplayText);

        // The value keeps the number, the appearance shows the text of the format script
        var read = PdfDocument.Open(document.ToByteArray());
        Assert.Equal("37.5", read.Form.FindField("Total")!.Value);
        var appearance = read.Form.FindField("Total")!.Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfName.Create("N"))!;
        Assert.Contains("($37.50) Tj", System.Text.Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void KeystrokeAndValidationScriptsRejectValues()
    {
        var document = CreateOrderForm();
        using var scripts = document.Form.CreateScriptSession();

        var notANumber = scripts.SetValue("Quantity", "three");
        var malformed = scripts.SetValue("Quantity", "1.2.3");
        var outOfRange = scripts.SetValue("Quantity", "500");
        var badDate = scripts.SetValue("Date", "2026-02-30");

        Assert.False(notANumber.IsAccepted);
        Assert.Empty(notANumber.Changes);
        Assert.Equal(PdfFormScriptDiagnosticKind.Alert, Assert.Single(notANumber.Diagnostics).Kind);
        Assert.False(malformed.IsAccepted);
        Assert.False(outOfRange.IsAccepted);
        Assert.False(badDate.IsAccepted);
        Assert.Null(document.Form.FindField("Quantity")!.Value);

        var date = scripts.SetValue("Date", "2026-03-01");
        Assert.True(date.IsAccepted);
        Assert.Equal("Mar 1, 2026", date.Changes.Single(change => change.Field.FullName == "Date").DisplayText);
    }

    [Fact]
    public void SetValuesCalculatesOnce()
    {
        var document = CreateOrderForm();
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValues(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Price"] = "10", ["Quantity"] = "2" });

        Assert.True(result.IsAccepted);
        Assert.Equal(["Price", "Quantity", "Total", "Tax"], result.Changes.Select(change => change.Field.FullName));
        Assert.Equal("20", document.Form.FindField("Total")!.Value);
        Assert.Equal("$10.00", result.Changes[0].DisplayText);
    }

    [Fact]
    public void AFieldAssignedSeveralTimesIsOneChange()
    {
        var document = CreateOrderForm();
        document.Form.FindField("Notes")!.Value = "initial";
        SetActions(document.Form.FindField("Notes")!, format: "app.alert('Notes ' + event.value); event.value = '<' + event.value + '>';");
        SetActions(document.Form.FindField("Date")!, validate: "this.getField('Notes').value = 'first'; this.getField('Quantity').value = 1; this.getField('Notes').value = 'second'; this.getField('Date').value = 'temporary';", format: "app.alert('Date ' + event.value);");
        SetActions(document.Form.FindField("Total")!, calculate: "this.getField('Total').value = 'intermediate'; this.getField('Notes').value = 'third'; event.value = 'total';", format: "app.alert('Total ' + event.value);");
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Date", "today");

        Assert.True(result.IsAccepted);
        Assert.Equal(
            [("Notes", "initial", "third", "<third>"), ("Quantity", null, "1", null), ("Date", null, "today", "today"), ("Total", null, "total", "total"), ("Tax", null, "0", "0.0%")],
            result.Changes.Select(change => (change.Field.FullName, change.OldValue, change.NewValue, change.DisplayText)));
        Assert.Equal(["Notes third", "Date today", "Total total"], result.Diagnostics.Select(diagnostic => diagnostic.Message));
        Assert.Contains("(<third>) Tj", GetAppearance(document.Form.FindField("Notes")!), StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldAssignedByFormatScriptsIsOneChange()
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Notes")!, format: "app.alert('Notes'); this.getField('Date').value = 'a'; this.getField('Date').value = 'b'; this.getField('Notes').value = 'changed';");
        SetActions(document.Form.FindField("Date")!, format: "app.alert('Date');");
        document.Form.Dictionary![PdfName.Create("CO")] = null;
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Notes", "value");

        // The format scripts run for the fields that changed before them: Date is not formatted
        Assert.Equal([("Notes", null, "changed", "value"), ("Date", null, "b", null)], result.Changes.Select(change => (change.Field.FullName, change.OldValue, change.NewValue, change.DisplayText)));
        Assert.Equal(["Notes"], result.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void AFieldSetSeveralTimesByTheHostIsOneChange()
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Notes")!, format: "app.alert(event.value);");
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValues([new("Notes", "a"), new("Notes", "b"), new("Notes", "c")]);

        Assert.Equal([("Notes", null, "c")], result.Changes.Where(change => change.Field.FullName == "Notes").Select(change => (change.Field.FullName, change.OldValue, change.NewValue)));
        Assert.Equal(["c"], result.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void ANestedFieldAssignedSeveralTimesIsOneChange()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var source = document.Form.AddTextField(page, "Source", new PdfRectangle(50, 780, 200, 800));
        var street = document.Form.AddTextField(page, "Person.Address.Street", new PdfRectangle(50, 750, 200, 770));
        var city = document.Form.AddTextField(page, "Person.Address.City", new PdfRectangle(50, 720, 200, 740));
        SetActions(source, validate: "for (var i = 1; i <= 3; i++) { this.getField('Person.Address.Street').value = 's' + i; this.getField('Person.Address.City').value = 'c' + i; }");
        SetActions(street, format: "app.alert(event.value);");
        SetActions(city, format: "app.alert(event.value);");
        document = PdfDocument.Open(document.ToByteArray());
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Source", "x");

        Assert.Equal(
            [("Person.Address.Street", null, "s3"), ("Person.Address.City", null, "c3"), ("Source", null, "x")],
            result.Changes.Select(change => (change.Field.FullName, change.OldValue, change.NewValue)));
        Assert.Equal(["s3", "c3"], result.Diagnostics.Select(diagnostic => diagnostic.Message));
    }

    [Fact]
    public void AFieldWhoseValueReturnsToTheOriginalIsFormatted()
    {
        var document = CreateOrderForm();
        document.Form.FindField("Notes")!.Value = "initial";
        SetActions(document.Form.FindField("Notes")!, format: "event.value = '<' + event.value + '>';");
        SetActions(document.Form.FindField("Date")!, validate: "this.getField('Notes').value = 'temporary'; this.getField('Notes').value = 'initial';");
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Date", "today");

        // The assignments rewrote the appearance of the field
        var change = Assert.Single(result.Changes, change => change.Field.FullName == "Notes");
        Assert.Equal(("initial", "initial", "<initial>"), (change.OldValue, change.NewValue, change.DisplayText));
        Assert.Contains("(<initial>) Tj", GetAppearance(change.Field), StringComparison.Ordinal);
    }

    private static string GetAppearance(PdfFormField field)
    {
        var appearance = field.Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfName.Create("N"))!;
        return System.Text.Encoding.Latin1.GetString(appearance.GetDecodedData());
    }

    [Fact]
    public void SettingTheSameValueKeepsTheFormattedAppearance()
    {
        var document = CreateOrderForm();
        using var scripts = document.Form.CreateScriptSession();
        scripts.SetValue("Price", "12.5");

        var result = scripts.SetValue("Price", "12.5");

        Assert.True(result.IsAccepted);
        Assert.Empty(result.Changes);
        var appearance = document.Form.FindField("Price")!.Dictionary.Get<PdfDictionary>(PdfName.Create("AP"))!.Get<PdfStream>(PdfName.Create("N"))!;
        Assert.Contains("($12.50) Tj", System.Text.Encoding.Latin1.GetString(appearance.GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void DocumentAndFieldScriptsShareTheDocument()
    {
        var document = CreateOrderForm();
        var names = (PdfArray)((PdfDictionary)((PdfDictionary)document.Catalog.GetResolved(PdfName.Create("Names"))!).GetResolved(PdfName.Create("JavaScript"))!).GetResolved(PdfName.Create("Names"))!;
        names.Add(PdfString.FromText("settings"));
        names.Add(JavaScriptAction("this.multiplier = 3;"));
        SetActions(document.Form.FindField("Tax")!, calculate: "event.value = this.multiplier * this.getField(\"Total\").value;");
        using var scripts = document.Form.CreateScriptSession();

        scripts.SetValues(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Price"] = "10", ["Quantity"] = "2" });

        Assert.Equal("60", document.Form.FindField("Tax")!.Value);
    }

    [Fact]
    public void ScriptsNeverRunImplicitly()
    {
        var document = CreateOrderForm();

        document.Form.FindField("Quantity")!.Value = "4";

        Assert.Null(document.Form.FindField("Total")!.Value);
    }

    [Fact]
    public void ErrorsLimitsAndBlockedCallsAreReported()
    {
        var document = CreateOrderForm();
        var notes = document.Form.FindField("Notes")!;
        SetActions(notes, validate: "this.submitForm('https://example.com'); app.launchURL('https://example.com'); app.alert('Saved');");
        SetActions(document.Form.FindField("Total")!, calculate: "while (true) { }");
        SetActions(document.Form.FindField("Tax")!, calculate: "undefinedFunction();");
        var alerts = new List<string>();
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = TimeSpan.FromMilliseconds(200), MaxStatements = 100_000, Alert = alerts.Add });

        var result = scripts.SetValue("Notes", "hello");

        Assert.True(result.IsAccepted);
        Assert.Equal(
            [PdfFormScriptDiagnosticKind.BlockedCall, PdfFormScriptDiagnosticKind.BlockedCall, PdfFormScriptDiagnosticKind.Alert, PdfFormScriptDiagnosticKind.LimitExceeded, PdfFormScriptDiagnosticKind.Error],
            result.Diagnostics.Select(diagnostic => diagnostic.Kind));
        Assert.Equal(["Saved"], alerts);
        Assert.Equal("Total", result.Diagnostics[3].FieldName);
        Assert.Equal(PdfFormScriptEvent.Calculate, result.Diagnostics[3].Event);
        Assert.Equal("hello", document.Form.FindField("Notes")!.Value);

        using var strict = document.Form.CreateScriptSession(new PdfFormScriptOptions { MaxStatements = 100_000, ThrowOnScriptError = true });
        Assert.Throws<PdfFormScriptException>(() => strict.Recalculate());
    }

    /// <summary>A form of calculated fields, <c>Total0</c>, <c>Total1</c>..., and a field <c>A</c>.</summary>
    private static PdfDocument CreateCalculatedForm(int count, string script, string? format = null)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        document.Form.AddTextField(page, "A", new PdfRectangle(50, 780, 200, 800)).Value = "1";
        var order = new PdfArray();
        for (var i = 0; i < count; i++)
        {
            var field = document.Form.AddTextField(page, "Total" + i.ToString(CultureInfo.InvariantCulture), new PdfRectangle(50, 720, 200, 740));
            SetActions(field, calculate: script, format: format);
            order.Add(field.Reference!);
        }

        document.Form.Dictionary![PdfName.Create("CO")] = order;
        return document;
    }

    private static void SetDocumentScripts(PdfDocument document, IEnumerable<PdfObject> actions)
    {
        var names = new PdfArray();
        foreach (var action in actions)
        {
            names.Add(PdfString.FromText("script" + (names.Count / 2).ToString("D4", CultureInfo.InvariantCulture)));
            names.Add(action);
        }

        document.Catalog[PdfName.Create("Names")] = new PdfDictionary { [PdfName.Create("JavaScript")] = new PdfDictionary { [PdfName.Create("Names")] = names } };
    }

    [Theory]
    [InlineData("statement")]
    [InlineData("memory")]
    [InlineData("time")]
    public void TheScriptsOfAnOperationShareABudget(string limit)
    {
        // Each script is far below the limits of a script
        var document = CreateCalculatedForm(20, limit == "memory" ? "event.value = new Uint8Array(4000000).length;" : "for (var i = 0; i < 1000; i++) { } event.value = i;");
        var options = limit switch
        {
            "statement" => new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1), MaxOperationStatements = 5500 },
            "memory" => new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1), OperationMemoryLimit = 20_000_000 },
            _ => new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1), OperationTimeout = TimeSpan.FromTicks(1) },
        };
        using var scripts = document.Form.CreateScriptSession(options);
        Assert.Empty(scripts.InitializationDiagnostics);

        var result = scripts.Recalculate();

        // The script that ends the budget may be stopped too; the next ones do not run, and are one diagnostic
        Assert.InRange(result.Changes.Count, limit == "time" ? 0 : 2, 6);
        Assert.InRange(result.Diagnostics.Count, 1, 2);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(PdfFormScriptDiagnosticKind.LimitExceeded, diagnostic.Kind));
        Assert.Contains($"exceeded their {limit} limit", result.Diagnostics[^1].Message, StringComparison.Ordinal);

        // Each operation has its own budget
        if (limit != "time")
        {
            document.Form.FindField("Total0")!.Value = null;
            Assert.Contains("Total0", scripts.SetValue("A", "2").Changes.Select(change => change.Field.FullName));
        }

        using var strict = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = options.Timeout, OperationTimeout = options.OperationTimeout, MaxOperationStatements = options.MaxOperationStatements, OperationMemoryLimit = options.OperationMemoryLimit, ThrowOnScriptError = true });
        Assert.Throws<PdfFormScriptException>(() => strict.Recalculate());
    }

    [Fact]
    public void TheDocumentScriptsShareABudget()
    {
        // Each script keeps 8 MB
        var document = CreateOrderForm();
        SetDocumentScripts(document, Enumerable.Range(0, 100).Select(_ => JavaScriptAction("(this.kept = this.kept || []).push(new Uint8Array(8000000));")));

        // The default limit of an operation is 4 times the one of a script
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1), MemoryLimit = 10_000_000 });

        Assert.Equal("4", scripts.Evaluate("String(this.kept.length)"));
        Assert.Contains("exceeded their memory limit", scripts.InitializationDiagnostics[^1].Message, StringComparison.Ordinal);
        Assert.InRange(scripts.InitializationDiagnostics.Count, 1, 2);
        Assert.True(scripts.SetValue("Notes", "a").IsAccepted);
    }

    [Fact]
    public void ADocumentScriptWithSeveralNamesRunsOnce()
    {
        // 50 names refer to the same action, 50 actions refer to the same script, and two actions have the same text
        const string Script = "this.count = (this.count || 0) + 1;";
        var document = CreateOrderForm();
        var action = document.Objects.Add(JavaScriptAction(Script));
        var text = document.Objects.Add(PdfString.FromText(Script));
        SetDocumentScripts(document,
        [
            .. Enumerable.Repeat(action, 50),
            .. Enumerable.Range(0, 50).Select(_ => new PdfDictionary { [PdfName.Create("S")] = PdfName.Create("JavaScript"), [PdfName.Create("JS")] = text }),
            JavaScriptAction(Script),
            JavaScriptAction(Script),
        ]);
        document = PdfDocument.Open(document.ToByteArray());
        Assert.HasCount(102, document.JavaScripts);

        using var scripts = document.Form.CreateScriptSession();

        Assert.Empty(scripts.InitializationDiagnostics);
        Assert.Equal("4", scripts.Evaluate("String(this.count)"));
    }

    [Fact]
    public void TheNumberAndTheLengthOfTheDiagnosticsAreLimited()
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Notes")!, validate: "app.alert('\ud83d\ude00'.repeat(3000)); app.alert('x' + '\ud83d\ude00'.repeat(3000)); for (var i = 0; i < 1500; i++) app.alert('a');");
        var alerts = new List<string>();
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1), Alert = alerts.Add });

        var diagnostics = scripts.SetValue("Notes", "a").Diagnostics;

        // The callback receives every alert, in full
        Assert.HasCount(1502, alerts);
        Assert.HasCount(6000, alerts[0]);
        Assert.HasCount(1001, diagnostics);
        Assert.Equal(string.Concat(Enumerable.Repeat("\ud83d\ude00", 2048)) + "…", diagnostics[0].Message);
        Assert.Equal("x" + string.Concat(Enumerable.Repeat("\ud83d\ude00", 2047)) + "…", diagnostics[1].Message);
        Assert.Equal(PdfFormScriptDiagnosticKind.Alert, diagnostics[999].Kind);
        Assert.Equal(PdfFormScriptDiagnosticKind.LimitExceeded, diagnostics[1000].Kind);

        // Each operation has its own list
        Assert.Empty(scripts.SetValue("Price", "1").Diagnostics);
    }

    [Fact]
    public void ACanceledOperationIsOneDiagnostic()
    {
        using var cancellation = new CancellationTokenSource();
        using var scripts = CreateCalculatedForm(5, "event.value = 1;").Form.CreateScriptSession(new PdfFormScriptOptions { CancellationToken = cancellation.Token });
        cancellation.Cancel();

        var result = scripts.Recalculate();

        Assert.Empty(result.Changes);
        Assert.Equal(PdfFormScriptDiagnosticKind.LimitExceeded, Assert.Single(result.Diagnostics).Kind);
    }

    [Fact]
    public void AFormWithManyCalculatedFieldsStaysBelowTheLimitsOfAnOperation()
    {
        // The limits of the memory and of the statements are the default ones; a busy machine can need more time
        var document = CreateCalculatedForm(1000, "AFSimple_Calculate('SUM', new Array('A', 'A', 'A', 'A', 'A'));", "AFNumber_Format(2, 0, 0, 0, '$', true);");
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1) });

        var result = scripts.SetValue("A", "1234");

        Assert.Empty(result.Diagnostics);
        Assert.HasCount(1001, result.Changes);
        Assert.Equal("$6,170.00", result.Changes[^1].DisplayText);
    }

    [Fact]
    public void TheTotalOfALargeFormIsCalculated()
    {
        Recalculate(100);
        var small = Recalculate(1000);
        var large = Recalculate(5000);

        // Five times the fields: the memory of a script that reads the form for each field is 25 times as large
        Assert.True(large < small * 8, string.Create(CultureInfo.InvariantCulture, $"{small} bytes for 1000 fields, {large} for 5000"));

        static long Recalculate(int count)
        {
            var document = new PdfDocument();
            var fields = new PdfArray();
            for (var i = 0; i < count; i++)
            {
                fields.Add(document.Objects.Add(new PdfDictionary
                {
                    [PdfName.Create("FT")] = PdfName.Create("Tx"),
                    [PdfName.Create("T")] = PdfString.FromText("f" + i.ToString(CultureInfo.InvariantCulture)),
                    [PdfName.Create("V")] = PdfString.FromText("1"),
                }));
            }

            var script = string.Create(CultureInfo.InvariantCulture, $"var total = 0; for (var i = 0; i < {count}; i++) total += this.getField('f' + i).value; event.value = total;");
            var reference = document.Objects.Add(new PdfDictionary
            {
                [PdfName.Create("FT")] = PdfName.Create("Tx"),
                [PdfName.Create("T")] = PdfString.FromText("total"),
                [PdfName.Create("AA")] = new PdfDictionary { [PdfName.Create("C")] = new PdfDictionary { [PdfName.Create("S")] = PdfName.Create("JavaScript"), [PdfName.Create("JS")] = PdfString.FromText(script) } },
            });
            fields.Add(reference);
            document.Catalog[PdfName.Create("AcroForm")] = new PdfDictionary { [PdfName.Create("Fields")] = fields, [PdfName.Create("CO")] = new PdfArray(reference) };

            // The limits of the memory and of the statements are the default ones; a busy machine can need more than a second
            using var session = document.Form.CreateScriptSession(new PdfFormScriptOptions { Timeout = TimeSpan.FromMinutes(1) });
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var result = session.Recalculate();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Assert.Empty(result.Diagnostics);
            Assert.Equal(count.ToString(CultureInfo.InvariantCulture), document.Form.FindField("total")!.Value);
            return allocated;
        }
    }

    [Theory]
    [InlineData("util.printf('%,0.2f', 1234567.891)", "1,234,567.89")]
    [InlineData("util.printf('%05d|%s|%x', 42, 'a', 255)", "00042|a|ff")]
    [InlineData("util.printd('yyyy-mm-dd HH:MM', new Date(2026, 2, 1, 14, 5))", "2026-03-01 14:05")]
    [InlineData("util.printd('dddd d mmmm yy, h tt', new Date(2026, 2, 1, 14, 5))", "Sunday 1 March 26, 2 pm")]
    [InlineData("util.printd('mm/dd/yyyy', util.scand('mm/dd/yyyy', '03/01/2026'))", "03/01/2026")]
    [InlineData("String(util.scand('yyyy-mm-dd', '2026-02-30'))", "null")]
    [InlineData("util.printd('HH:MM', util.scand('h:MM tt', '12:30 am'))", "00:30")]
    [InlineData("util.printd('HH:MM', util.scand('h:MM tt', '12:30 pm'))", "12:30")]
    [InlineData("util.printd('HH:MM', util.scand('h:MM tt', '1:30 pm'))", "13:30")]
    [InlineData("String(AFMakeNumber('1.2.3'))", "null")]
    [InlineData("String(AFMakeNumber('(1,234.5)'))", "-1234.5")]
    [InlineData("var event = { value: -1234.5 }; AFNumber_Format(1, 2, 2, 0, ' €', false); event.value", "(1.234,5 €)")]
    [InlineData("var event = { value: '5551234567' }; AFSpecial_Format(2); event.value", "(555) 123-4567")]
    [InlineData("var event = { value: 0.125 }; AFPercent_Format(2, 0); event.value", "12.50%")]
    [InlineData("String(AFMakeNumber('1,234'))", "1234")]
    [InlineData("String(AFMakeNumber('1,5'))", "1.5")]
    [InlineData("String(AFMakeNumber('0,125'))", "0.125")]
    [InlineData("String(AFMakeNumber('1,234,567'))", "1234567")]
    [InlineData("util.printd(0, new Date(2000, 7, 1, 14, 56, 5))", "D:20000801145605+00'00'")]
    [InlineData("util.printd(1, new Date(2000, 7, 1, 14, 56, 5))", "2000.08.01 14:56:05")]
    [InlineData("util.printd(2, new Date(2000, 7, 1, 14, 56, 5))", "2000/08/01 14:56:05")]
    [InlineData("util.printd('yyyy-mm-dd', util.scand('mm/dd/yyyy', '01/02/24'))", "2024-01-02")]
    [InlineData("util.printd('yyyy-mm-dd', util.scand('mm/dd/yyyy', '01/02/50'))", "1950-01-02")]
    [InlineData("util.printd('yyyy-mm-dd', util.scand('m/d/yy', '1/2/2024'))", "2024-01-02")]
    [InlineData("util.printd('yyyy-mm-dd HH:MM', util.scand('yyyy-mm-dd', '2024-01-02 pm'))", "2024-01-02 00:00")]
    [InlineData("String(util.scand('HH:MM', '10:75'))", "null")]
    [InlineData("String(util.scand('HH:MM', '24:00'))", "null")]
    [InlineData("String(util.scand('HH:MM:ss', '10:15:60'))", "null")]
    [InlineData("util.printd('yyyy-mm-dd', util.scand('dddd, mmmm d, yyyy', 'Friday, January 5, 2024'))", "2024-01-05")]
    [InlineData("util.printd('yyyy-mm-dd', util.scand('ddd d mmm yyyy', 'Mon 4 Mar 2024'))", "2024-03-04")]
    [InlineData("String(util.scand('dddd, mmmm d, yyyy', 'Friday, 5, 2024'))", "null")]
    [InlineData("String(util.scand('mmmm d, yyyy', 'Friday 5, 2024'))", "null")]
    public void ViewerFunctionsFormatWithFixedRules(string script, string expected)
    {
        var document = CreateOrderForm();
        using var scripts = document.Form.CreateScriptSession();

        Assert.Equal(expected, scripts.Evaluate(script));
    }

    [Theory]
    [InlineData("AFNumber_Keystroke(2, 0, 0, 0, '', true);", "1,234", "1234")]
    [InlineData("AFNumber_Keystroke(2, 1, 0, 0, '', true);", "1,234", "1234")]
    [InlineData("AFNumber_Keystroke(2, 0, 0, 0, '', true);", "-1,234,567.5", "-1234567.5")]
    [InlineData("AFNumber_Keystroke(2, 0, 0, 0, '', true);", "1,5", "1.5")]
    [InlineData("AFNumber_Keystroke(2, 2, 0, 0, '', true);", "1.234,5", "1234.5")]
    [InlineData("AFNumber_Keystroke(2, 3, 0, 0, '', true);", "1.234,5", "1234.5")]
    [InlineData("AFNumber_Keystroke(2, 2, 0, 0, '', true);", "1.234", "1234")]
    [InlineData("AFNumber_Keystroke(2, 2, 0, 0, '', true);", "1,234", "1.234")]
    [InlineData("AFNumber_Keystroke(2, 2, 0, 0, '', true);", "1234.5", "1234.5")]
    [InlineData("AFNumber_Keystroke(2, 4, 0, 0, '', true);", "1'234.5", "1234.5")]
    [InlineData("AFPercent_Keystroke(2, 2);", "0,125", "0.125")]
    [InlineData("AFNumber_Keystroke(2, 0, 0, 0, '', true);", "abc", null)]
    [InlineData("AFDate_KeystrokeEx('HH:MM');", "10:75", null)]
    [InlineData("AFDate_KeystrokeEx('dddd, mmmm d, yyyy');", "Friday, January 5, 2024", "Friday, January 5, 2024")]
    [InlineData("AFSpecial_KeystrokeEx('AA99');", "ab12", "ab12")]
    [InlineData("AFSpecial_KeystrokeEx('AA99');", "1234", null)]
    [InlineData("AFSpecial_KeystrokeEx('AA99');", "ab123", null)]
    [InlineData("AFSpecial_KeystrokeEx('OX-9');", "4é-1", "4é-1")]
    [InlineData("AFSpecial_KeystrokeEx('OX-9');", "éé-1", null)]
    [InlineData("AFSpecial_KeystrokeEx('OX-9');", "4é.1", null)]
    public void KeystrokeFunctionsCheckTheFormat(string script, string value, string? expected)
    {
        var document = CreateOrderForm();
        var notes = document.Form.FindField("Notes")!;
        SetActions(notes, keystroke: script);
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Notes", value);

        Assert.Equal(expected is not null, result.IsAccepted);
        Assert.Equal(expected, notes.Value);
        Assert.Equal(expected is null ? 1 : 0, result.Diagnostics.Count(diagnostic => diagnostic.Kind == PdfFormScriptDiagnosticKind.Alert));
    }

    [Fact]
    public void AYearOfTwoDigitsIsShownInItsCentury()
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Date")!, keystroke: "AFDate_KeystrokeEx('mm/dd/yyyy');", format: "AFDate_FormatEx('mm/dd/yyyy');");
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.SetValue("Date", "01/02/24");

        Assert.Equal("01/02/2024", result.Changes.Single(change => change.Field.FullName == "Date").DisplayText);
    }

    [Theory]
    [InlineData("AFSimple_Calculate('SUM', new Array('p'));", "0.3")]
    [InlineData("AFSimple_Calculate('SUM', new Array('p.x', 'p.q.y'));", "0.3")]
    [InlineData("AFSimple_Calculate('AVG', 'p');", "0.15")]
    [InlineData("AFSimple_Calculate('MIN', 'p');", "0.1")]
    [InlineData("AFSimple_Calculate('PRD', 'p');", "0.02")]
    [InlineData("AFSimple_Calculate('SUM', 'missing');", "0")]
    [InlineData("event.value = this.getField('p').getArray().map(function (field) { return field.name; }).join();", "p.x,p.q.y")]
    [InlineData("event.value = this.getField('p.x').getArray()[0].name;", "p.x")]
    public void AParentFieldStandsForTheFieldsUnderIt(string script, string expected)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        document.Form.AddTextField(page, "p.x", new PdfRectangle(50, 780, 200, 800)).Value = "0.1";
        document.Form.AddTextField(page, "p.q.y", new PdfRectangle(50, 750, 200, 770)).Value = "0.2";
        var total = document.Form.AddTextField(page, "total", new PdfRectangle(50, 720, 200, 740));
        SetActions(total, calculate: script);
        document.Form.Dictionary![PdfName.Create("CO")] = new PdfArray(total.Reference!);
        using var scripts = document.Form.CreateScriptSession();

        var result = scripts.Recalculate();

        Assert.Empty(result.Diagnostics);
        Assert.Equal(expected, total.Value);
    }

    [Fact]
    public void TheKidsThatManyFieldsShareAreReadOnce()
    {
        // 2,000 fields under "p" have the same array of 2,000 kids
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var total = document.Form.AddTextField(page, "total", new PdfRectangle(50, 720, 200, 740));
        SetActions(total, calculate: "AFSimple_Calculate('SUM', 'p');");
        var kid = document.Objects.Add(new PdfDictionary { [PdfName.Create("T")] = PdfString.FromText("x"), [PdfName.Create("FT")] = PdfName.Create("Tx"), [PdfName.Create("V")] = PdfString.FromText("2") });
        var kids = document.Objects.Add(new PdfArray(Enumerable.Repeat<PdfObject>(kid, 2000)));
        var parents = new PdfArray(Enumerable.Range(0, 2000).Select(i => (PdfObject)new PdfDictionary { [PdfName.Create("T")] = PdfString.FromText("f" + i.ToString(CultureInfo.InvariantCulture)), [PdfName.Create("Kids")] = kids }));
        document.Form.Dictionary!.Get<PdfArray>("Fields")!.Add(document.Objects.Add(new PdfDictionary { [PdfName.Create("T")] = PdfString.FromText("p"), [PdfName.Create("Kids")] = parents }));
        document.Form.Dictionary![PdfName.Create("CO")] = new PdfArray(total.Reference!);
        using var scripts = document.Form.CreateScriptSession();

        var before = GC.GetTotalAllocatedBytes();
        var result = scripts.Recalculate();

        Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 150_000_000);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("2", total.Value);
    }

    [Theory]
    [InlineData("12345678901.23", "0.1", "12345678901.33")]
    [InlineData("9007199254740991", "0", "9007199254740991")]
    [InlineData("1234567890123.45", "0", "1234567890123.45")]
    [InlineData("-0.1", "-0.2", "-0.3")]
    [InlineData("0.0000004", "1", "1")]
    public void TheNoiseOfTheTotalsIsRemoved(string first, string second, string expected)
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Total")!, calculate: "AFSimple_Calculate('SUM', 'Notes, Date');");
        SetActions(document.Form.FindField("Date")!);
        using var scripts = document.Form.CreateScriptSession();

        scripts.SetValues([new("Notes", first), new("Date", second)]);

        Assert.Equal(expected, document.Form.FindField("Total")!.Value);
    }

    [Fact]
    public void AScriptChecksTheBoxesByTheirIndex()
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A4);
        var source = document.Form.AddTextField(page, "Source", new PdfRectangle(50, 780, 200, 800));
        var box = document.Form.AddCheckBox(page, "Box", new PdfRectangle(50, 750, 60, 760), new PdfCheckBoxOptions { OnValue = "On" });
        var radio = document.Form.AddRadioButtons("Radio", [new PdfRadioButton(page, new PdfRectangle(50, 720, 60, 730), "first"), new PdfRadioButton(page, new PdfRectangle(70, 720, 80, 730), "second")]);
        SetActions(source, validate: "event.value = run(event.value);");
        using var scripts = document.Form.CreateScriptSession();
        scripts.Evaluate("function run(name) { return String(commands[name]()); }");
        scripts.Evaluate("""
            var box = this.getField("Box"), radio = this.getField("Radio");
            var commands = {
              check: function () { box.checkThisBox(0, true); return box.isBoxChecked(0); },
              uncheck: function () { box.checkThisBox(0, false); return box.isBoxChecked(0); },
              checkByDefault: function () { box.checkThisBox(0); return box.isBoxChecked(0); },
              missing: function () { box.checkThisBox(3, true); return box.isBoxChecked(3); },
              second: function () { radio.checkThisBox(1, true); return radio.isBoxChecked(0) + "," + radio.isBoxChecked(1); },
              uncheckRadio: function () { radio.checkThisBox(1, false); return radio.isBoxChecked(1); },
            };
            """);

        Assert.Equal(("true", "On"), (Run("check"), box.Value));
        Assert.Equal(("false", "Off"), (Run("uncheck"), box.Value));
        Assert.Equal(("true", "On"), (Run("checkByDefault"), box.Value));
        Assert.Equal(("false", "On"), (Run("missing"), box.Value));
        Assert.Equal(("false,true", "second"), (Run("second"), radio.Value));
        Assert.Equal(("true", "second"), (Run("uncheckRadio"), radio.Value));

        string? Run(string command)
        {
            var result = scripts.SetValue("Source", command);
            Assert.Empty(result.Diagnostics);
            return source.Value;
        }
    }

    [Fact]
    public void TheAlertCallbackCannotUseTheSession()
    {
        var document = CreateOrderForm();
        SetActions(document.Form.FindField("Notes")!, validate: "try { app.alert('Saved'); } catch (e) { event.rc = false; }");
        PdfFormScriptSession? session = null;
        var exceptions = new List<InvalidOperationException>();
        var catches = true;
        using var scripts = document.Form.CreateScriptSession(new PdfFormScriptOptions
        {
            Alert = _ =>
            {
                if (!catches)
                {
                    session!.Recalculate();
                }

                exceptions.Add(Assert.Throws<InvalidOperationException>(() => session!.SetValue("Quantity", "1")));
                exceptions.Add(Assert.Throws<InvalidOperationException>(() => session!.Recalculate()));
            },
        });
        session = scripts;

        var result = scripts.SetValues([new("Price", "10"), new("Notes", "a")]);

        Assert.HasCount(2, exceptions);
        Assert.True(result.IsAccepted);
        Assert.Equal(["Price", "Notes", "Total", "Tax"], result.Changes.Select(change => change.Field.FullName));
        Assert.Equal(["Saved"], result.Diagnostics.Select(diagnostic => diagnostic.Message));

        // An exception of the callback ends the call, and the session can be used again
        catches = false;
        Assert.Throws<InvalidOperationException>(() => scripts.SetValue("Notes", "b"));
        Assert.Equal("a", document.Form.FindField("Notes")!.Value);
        Assert.Equal(["Quantity", "Total", "Tax"], scripts.SetValue("Quantity", "2").Changes.Select(change => change.Field.FullName));
    }

    [Fact]
    public void SessionsDoNotShareTheFunctionsOfTheViewers()
    {
        var first = CreateOrderForm();
        var second = CreateOrderForm();
        using var firstScripts = first.Form.CreateScriptSession();
        using var secondScripts = second.Form.CreateScriptSession();

        // A session that replaces a function of the viewers and adds a global does not change the other session
        firstScripts.Evaluate("AFNumber_Format = function () { event.value = 'replaced'; }; var shared = 1;");
        var firstResult = firstScripts.SetValues(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Price"] = "10", ["Quantity"] = "2" });
        var secondResult = secondScripts.SetValues(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Price"] = "10", ["Quantity"] = "2" });

        Assert.Equal("replaced", firstResult.Changes.Single(change => change.Field.FullName == "Total").DisplayText);
        Assert.Equal("$20.00", secondResult.Changes.Single(change => change.Field.FullName == "Total").DisplayText);
        Assert.Equal("undefined", secondScripts.Evaluate("typeof shared"));
    }

    [Fact]
    public void SessionsRunOnSeveralThreads()
    {
        var results = new string?[8];
        var threads = new Thread[results.Length];
        for (var i = 0; i < threads.Length; i++)
        {
            var index = i;
            threads[i] = new Thread(() =>
            {
                var document = CreateOrderForm();
                using var scripts = document.Form.CreateScriptSession();
                for (var quantity = 1; quantity <= 20; quantity++)
                {
                    scripts.SetValues(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Price"] = (index + 1).ToString(CultureInfo.InvariantCulture), ["Quantity"] = quantity.ToString(CultureInfo.InvariantCulture) });
                }

                results[index] = scripts.Evaluate("this.getField('Total').value + '|' + util.printf('%,0.2f', this.getField('Total').value * 1000)");
            });
        }

        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        Assert.Equal(Enumerable.Range(1, results.Length).Select(price => (price * 20).ToString(CultureInfo.InvariantCulture) + "|" + (price * 20_000).ToString("N2", CultureInfo.InvariantCulture)), results);
    }

    [Fact]
    public void CompressedResource_ReadsEveryResourceOfTheBuild()
    {
        var assembly = typeof(PdfFormScriptSession).Assembly;
        Span<byte> signature = stackalloc byte[4];
        var count = 0;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            // The build compresses a resource into a zip archive whose only entry is named "content" (eng/CompressedEmbeddedResources.targets)
            using var resourceStream = assembly.GetManifestResourceStream(name)!;
            if (resourceStream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) != signature.Length || !signature.SequenceEqual("PK\u0003\u0004"u8))
                continue;

            resourceStream.Position = 0;
            using var archive = new System.IO.Compression.ZipArchive(resourceStream, System.IO.Compression.ZipArchiveMode.Read);
            if (archive.Entries is not [{ FullName: "content" } entry])
                continue;

            using var expected = new MemoryStream();
            using (var entryStream = entry.Open())
            {
                entryStream.CopyTo(expected);
            }

            using var stream = CompressedResource.Open(assembly, name);
            using var actual = new MemoryStream();
            stream.CopyTo(actual);
            Assert.Equal(expected.ToArray(), actual.ToArray());
            count++;
        }

        // The prelude and the form API scripts
        Assert.Equal(2, count);
    }
}
