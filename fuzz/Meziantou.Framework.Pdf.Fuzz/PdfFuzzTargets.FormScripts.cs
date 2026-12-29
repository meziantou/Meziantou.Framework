using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>The functions of the viewers that check and calculate the values of the fields (AFNumber_Keystroke, AFSpecial_KeystrokeEx, AFDate_KeystrokeEx, AFSimple_Calculate) do what an oracle written in C# does.</summary>
public static partial class PdfFuzzTargets
{
    private static readonly string[] FormScriptValueTokens =
    [
        "1,234", "1.234,5", "1'234.5", "1,5", "-", "(", ")", ",", ".", "'", "e", "E+", "%", "$", "€", " ", "\0", "9", "A", "O", "X", "AA99", "999-99-9999",
        "01/02/24", "10:75", "23:59", "am", "pm", "Friday", "January", "Mon", "Mar", "2024-02-29", "0.1", "1e308", "NaN", "Infinity",
    ];

    // Each has the date, or the time: a value written with the format is read back
    private static readonly string[] FormDateFormats = ["mm/dd/yyyy", "m/d/yy", "d-mmm-yyyy", "dddd, mmmm d, yyyy", "ddd d mmm yy", "HH:MM", "h:MM tt", "HH:MM:ss"];

    // The scripts take microseconds, but the time limit is measured with the wall clock: it also counts the time the process does
    // not run (a suspended virtual machine, a machine without a free core), and any script then exceeds the default of one second.
    // The number of statements does not depend on the machine: it finds the scripts that do too much work, and the timeout of the
    // fuzzer finds the ones that hang
    private static readonly JavaScript.PdfFormScriptOptions FormScriptValueOptions = new() { Timeout = TimeSpan.FromDays(1), MaxStatements = 100_000, ThrowOnScriptError = true };

    /// <summary>
    /// The input is a value and a mask, separated by a NUL character. The value is set in fields whose keystroke scripts are
    /// those of the viewers: a number that is accepted is a number and is accepted again as the same number, a date that is
    /// accepted is read back from its text, a value matches the mask when each of its characters does, and the total of a
    /// parent field is the total of the fields under it.
    /// </summary>
    [FuzzTarget("pdf-form-script-values", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetFormScriptValueSeeds))]
    [FuzzDictionary(nameof(FormScriptValueTokens))]
    internal static void FormScriptValues(string input)
    {
        var parts = input.Split('\0');
        var value = parts[0];
        var mask = parts.Length > 1 ? parts[1] : "AA99";
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.A5);
        var order = new PdfArray();
        for (var style = 0; style <= 4; style++)
        {
            AddField(FormattableString.Invariant($"Number{style}"), "K", FormattableString.Invariant($"AFNumber_Keystroke(2, {style}, 0, 0, '', true);"));
        }

        for (var i = 0; i < FormDateFormats.Length; i++)
        {
            AddField(FormattableString.Invariant($"Date{i}"), "K", $"AFDate_KeystrokeEx('{FormDateFormats[i]}');");
            AddField(FormattableString.Invariant($"DateCheck{i}"), "K", $"var d = util.scand('{FormDateFormats[i]}', event.value); var e = util.scand('{FormDateFormats[i]}', util.printd('{FormDateFormats[i]}', d)); event.rc = d.getTime() === e.getTime() || d.getFullYear() < 1950 || d.getFullYear() > 2049;");
        }

        // Each UTF-16 code unit is escaped: a mask can have an unpaired surrogate
        AddField("Mask", "K", $"AFSpecial_KeystrokeEx('{string.Concat(mask.Select(c => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)))}');");
        AddField("Group.X", action: null, script: null).Value = value;
        AddField("Group.Nested.Y", action: null, script: null).Value = "0.2";
        foreach (var function in (string[])["SUM", "AVG", "PRD", "MIN", "MAX"])
        {
            order.Add(AddField(function + "1", "C", $"AFSimple_Calculate('{function}', new Array('Group'));").Reference!);
            order.Add(AddField(function + "2", "C", $"AFSimple_Calculate('{function}', 'Group.X, Group.Nested.Y');").Reference!);
        }

        using var session = JavaScript.PdfInteractiveFormScriptExtensions.CreateScriptSession(document.Form, FormScriptValueOptions);
        for (var style = 0; style <= 4; style++)
        {
            var name = FormattableString.Invariant($"Number{style}");
            if (!session.SetValue(name, value).IsAccepted || document.Form.FindField(name)!.Value is not { } number || IsBlank(number))
                continue;

            FuzzAssert.True(double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed), "A value that is not a number was accepted");

            // With a decimal comma, a period before three digits separates the thousands
            if (style is 0 or 1 or 4)
            {
                FuzzAssert.True(session.SetValue(name, number).IsAccepted, "The number written by the script is rejected");
                FuzzAssert.Equal(number, document.Form.FindField(name)!.Value, "The number written by the script is read as another number");
            }
        }

        for (var i = 0; i < FormDateFormats.Length; i++)
        {
            if (!IsBlank(value) && session.SetValue(FormattableString.Invariant($"Date{i}"), value).IsAccepted)
            {
                FuzzAssert.True(session.SetValue(FormattableString.Invariant($"DateCheck{i}"), value).IsAccepted, "The text of a date is read as another date");
            }
        }

        FuzzAssert.Equal(value.Length == 0 || MatchesMask(mask, value), session.SetValue("Mask", value).IsAccepted, "The mask accepts a value that does not match it, or the reverse");

        // The calculations would run each time a value is set
        document.Form.Dictionary![PdfName.Create("CO")] = order;
        session.Recalculate();
        foreach (var function in (string[])["SUM", "AVG", "PRD", "MIN", "MAX"])
        {
            FuzzAssert.Equal(document.Form.FindField(function + "2")!.Value, document.Form.FindField(function + "1")!.Value, "The total of a parent field is not the total of its fields");
        }

        PdfTextField AddField(string name, string? action, string? script)
        {
            var field = document.Form.AddTextField(page, name, new PdfRectangle(10, 10, 100, 30));
            if (action is not null && script is not null)
            {
                field.Dictionary[PdfName.Create("AA")] = new PdfDictionary
                {
                    [PdfName.Create(action)] = new PdfDictionary { [PdfName.Create("S")] = PdfName.Create("JavaScript"), [PdfName.Create("JS")] = PdfString.FromText(script) },
                };
            }

            return field;
        }

        // The byte order mark is a white space for a script, not for .NET
        static bool IsBlank(string value) => value.All(c => char.IsWhiteSpace(c) || c == '\uFEFF');

        static bool MatchesMask(string mask, string value)
        {
            if (mask.Length != value.Length)
                return false;

            for (var i = 0; i < mask.Length; i++)
            {
                var isMatch = mask[i] switch
                {
                    '9' => char.IsAsciiDigit(value[i]),
                    'A' => char.IsAsciiLetter(value[i]),
                    'O' => char.IsAsciiLetterOrDigit(value[i]),
                    'X' => true,
                    var literal => literal == value[i],
                };
                if (!isMatch)
                    return false;
            }

            return true;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormScriptValueSeeds()
    {
        string[] values = ["1,234", "-1,234,567.5", "1,5", "1.234,5", "1234.5", "1'234.5", "(1,234.5)", "abc", "0.1", "01/02/24", "10:75", "12:30 am", "10:15:60", "Friday, January 5, 2024", "Mon 4 Mar 2024", "29-Feb-2024", "ab12\0AA99", "1234\0AA99", "4é-1\0OX-9"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText(FormattableString.Invariant($"value-{i}"), values[i]);
        }
    }
}
