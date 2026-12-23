using System.Globalization;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Templating.Tool.Fuzz;

/// <summary>
/// The tool finds the extension that a directive declares, and only uses the delimiters of T4 for a template that has such a
/// block. It replaces every line break, and nothing else. A number of the arguments keeps its value.
/// </summary>
public static class TemplatingToolFuzzTargets
{
    private static readonly string?[] StartDelimiters = [null, "<%", "<#", "{{"];
    private static readonly string?[] EndDelimiters = [null, "%>", "#>", "}}"];
    private static readonly string[] LineEndings = ["\n", "\r\n", "\r"];

    private static readonly string[] DirectiveTokens = ["extension", "extension=", "Extension = ", "\"", "'", ".txt", " ", "\t", "=", "encoding=\"utf-8\"", "%>"];
    private static readonly string[] DelimiterTokens = ["<%", "%>", "<#", "#>", "<#=", "<#@", "a", "\n"];
    private static readonly string[] LineBreakTokens = ["\r", "\n", "\r\n", "\f", "\u0085", "\u2028", "\u2029"];
    private static readonly string[] JsonTokens = ["{", "}", "[", "]", "\"", ":", ",", "true", "false", "null", "0", "1", "9", ".", "-", "e-", "E+", "\\ud800", "\\u0000"];

    /// <summary>The input is the syntax of the directive, then the extension or the attributes.</summary>
    [FuzzTarget("templating-tool-output-extension")]
    [FuzzSeedSource(nameof(GetOutputExtensionSeeds))]
    [FuzzDictionary(nameof(DirectiveTokens))]
    internal static void OutputExtension(byte syntax, string text)
    {
        using var template = new Template();
        template.Load((syntax % 5) switch
        {
            0 => $"<%@ output {text} %>",
            1 => $"<%@ outputextension {text} %>",
            2 => $"<%@ output extension=\"{text}\" %>",
            3 => $"<%@ output encoding=\"utf-8\" Extension = '{text}' a=\"b\" %>",
            _ => $"<%@ output extension={text} a=\"b\" %>",
        });

        var extension = Program.GetDirectiveOutputExtension(template);
        if (extension is not null)
        {
            FuzzAssert.True(extension is ['.', ..], $"Invalid extension: {extension}");
            FuzzAssert.True(template.Blocks.Any(block => block.Text.Contains(extension[1..], StringComparison.Ordinal)), $"The extension does not come from the directive: {extension}");
        }

        // A plain extension is always found
        if (syntax % 5 is not 0 && text.Length > 0 && text.All(char.IsAsciiLetterOrDigit))
        {
            FuzzAssert.Equal("." + text, extension, "The extension is not found");
        }
    }

    /// <summary>The input is the options of the command line, then the text of the template.</summary>
    [FuzzTarget("templating-tool-delimiters")]
    [FuzzSeedSource(nameof(GetDelimiterSeeds))]
    [FuzzDictionary(nameof(DelimiterTokens))]
    internal static void Delimiters(byte startIndex, byte endIndex, string text)
    {
        var startOption = FuzzReader.Pick(StartDelimiters, startIndex);
        var endOption = FuzzReader.Pick(EndDelimiters, endIndex);
        if (!Program.TryResolveCodeBlockDelimiters(text, startOption, endOption, out var start, out var end))
        {
            FuzzAssert.True((startOption is "{{" && endOption is null) || (startOption is null && endOption is "}}"), "Valid delimiters are rejected");
            return;
        }

        FuzzAssert.True(startOption is null || startOption == start, "The start delimiter is not the one of the option");
        FuzzAssert.True(endOption is null || endOption == end, "The end delimiter is not the one of the option");
        if (startOption is not null && endOption is not null)
            return;

        FuzzAssert.True((start, end) is ("<%", "%>") or ("<#", "#>"), $"Unknown delimiters: {start} {end}");
        if (startOption is not null || endOption is not null)
            return;

        // The detection agrees with the parser: the T4 delimiters are used when they give a block, and the default ones do not
        using var template = new Template { StartCodeBlockDelimiter = "<#", EndCodeBlockDelimiter = "#>" };
        template.Load(text);
        var hasT4Block = template.Blocks.Any(block => block is not TextBlock);
        if (text.Contains("<%", StringComparison.Ordinal))
        {
            FuzzAssert.Equal("<%", start, "The default delimiter is ignored");
        }
        else if (hasT4Block)
        {
            FuzzAssert.Equal("<#", start, "The T4 delimiter is ignored");
        }
    }

    [FuzzTarget("templating-tool-line-breaks")]
    [FuzzSeedSource(nameof(GetLineBreakSeeds))]
    [FuzzDictionary(nameof(LineBreakTokens))]
    internal static void LineBreaks(byte lineEndingIndex, string text)
    {
        var lineEnding = FuzzReader.Pick(LineEndings, lineEndingIndex);
        var expected = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n' && i > 0 && text[i - 1] is '\r')
                continue;

            if (text[i] is '\r' or '\n')
            {
                expected.Append(lineEnding);
            }
            else
            {
                expected.Append(text[i]);
            }
        }

        FuzzAssert.Equal(expected.ToString(), Program.ReplaceLineBreaks(text, lineEnding), "The line breaks and the model disagree");
    }

    [FuzzTarget("templating-tool-json-value")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void JsonValue(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // An unpaired surrogate cannot be written in UTF-8
            return;
        }

        using (document)
        {
            var element = document.RootElement;
            var isConverted = Program.TryConvertJsonValue(element, out var type, out var value);
            FuzzAssert.True(isConverted || element.ValueKind is JsonValueKind.Number or JsonValueKind.String, "The value is rejected");
            FuzzAssert.True(value is null || type!.IsInstanceOfType(value), "The value does not have its type");
            if (element.ValueKind is not JsonValueKind.Number)
                return;

            var expected = double.Parse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
            var isZero = element.GetRawText().TakeWhile(c => c is not ('e' or 'E')).All(c => c is '-' or '.' or '0');
            if (!isConverted)
            {
                FuzzAssert.True(!double.IsFinite(expected) || (expected is 0 && !isZero), "A number is rejected");
                return;
            }

            var actual = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            FuzzAssert.True(isZero ? actual is 0 : actual is not 0, $"The number is read as {actual}");

            // A decimal that is not exact keeps at least 17 digits
            FuzzAssert.True(Math.Abs(actual - expected) <= Math.Abs(expected) * 1e-15, $"The number is read as {actual} instead of {expected}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutputExtensionSeeds()
    {
        string[] texts = ["extension=\".txt\"", "extension='.g.cs' encoding=\"utf-8\"", "extension = txt", "extension", "extension=", "extension=\"", "encoding=\"extension\"", "myextension=a extension=b"];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"attributes-{i}"), [0], texts[i]);
        }

        for (byte i = 1; i < 5; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"plain-{i}"), [i], "txt");
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"dot-{i}"), [i], ".g.cs");
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"empty-{i}"), [i], "");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDelimiterSeeds()
    {
        string[] texts = ["", "Hello", "<%= 1 %>", "<#= 1 #>", "a <# b", "#> <#", "<#= 1 #> <%", "<#<# #>"];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"detected-{i}"), [0, 0], texts[i]);
        }

        for (byte start = 0; start < StartDelimiters.Length; start++)
        {
            for (byte end = 0; end < EndDelimiters.Length; end++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"options-{start}-{end}"), [start, end], "<#= 1 #>");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLineBreakSeeds()
    {
        for (byte i = 0; i < LineEndings.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"all-{i}"), [i], "a\fb\n\u2028c\u0085d\r\ne\r\r\n\n\rf\u2029");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds()
    {
        string[] values =
        [
            "null", "true", "\"a\"", "\"\\ud800\"", "\"\\ud83d\\ude00\"", "[1, \"\\ud800\"]", "{ \"a\": 1 }", "0", "-0", "0.0", "0e5", "1", "1.50", "1e5", "-9223372036854775809",
            "1e-28", "1e-30", "1.23e-27", "-1e-30", "1e100", "1e400", "1e-400", "1e-320", "79228162514264337593543950335.5", "0.1234567890123456789012345678901234", "0.00000000000012345678901234567890",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"value-{i}"), [], values[i]);
        }
    }
}
