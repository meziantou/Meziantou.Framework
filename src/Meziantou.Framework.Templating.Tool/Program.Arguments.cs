using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Templating.Tool;

internal static partial class Program
{
    /// <summary>
    /// Reads the arguments of the templates: the properties of the root object of <c>--arguments-file</c>, then the
    /// <c>--arg</c> values, in order. A later value replaces an earlier one with the same name.
    /// </summary>
    private static async Task<IReadOnlyList<TemplateArgumentValue>?> ReadArgumentsAsync(RenderOptions options, List<string> errors, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, TemplateArgumentValue>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(options.ArgumentsFile))
        {
            var path = FullPath.FromPath(options.ArgumentsFile);
            if (!File.Exists(path))
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"The arguments file '{path}' does not exist"));
                return null;
            }

            JsonDocument document;
            try
            {
                var stream = File.OpenRead(path);
                await using (stream.ConfigureAwait(false))
                {
                    document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (JsonException ex)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: error: The arguments file is not valid JSON: {ex.Message}"));
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: error: The arguments file cannot be read: {ex.Message}"));
                return null;
            }

            using (document)
            {
                if (document.RootElement.ValueKind is not JsonValueKind.Object)
                {
                    errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: error: The root of the arguments file must be an object"));
                    return null;
                }

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (!TryGetString(() => property.Name, out var name))
                    {
                        errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: error: The name of an argument is not valid Unicode text"));
                        continue;
                    }

                    if (!TryValidateArgumentName(name, errors))
                        continue;

                    if (!TryConvertJsonValue(property.Value, out var type, out var value))
                    {
                        var message = property.Value.ValueKind is JsonValueKind.String ? "is not valid Unicode text" : "is a number out of range";
                        errors.Add(string.Create(CultureInfo.InvariantCulture, $"{path}: error: The value of the argument '{name}' {message}"));
                        continue;
                    }

                    arguments[name] = new TemplateArgumentValue(name, type, value);
                }
            }
        }

        foreach (var argument in options.Arguments)
        {
            var separatorIndex = argument.IndexOf('=', StringComparison.Ordinal);
            if (separatorIndex < 0)
            {
                errors.Add(string.Create(CultureInfo.InvariantCulture, $"The argument '{argument}' must be written as name=value"));
                continue;
            }

            var name = argument[..separatorIndex];
            if (!TryValidateArgumentName(name, errors))
                continue;

            arguments[name] = new TemplateArgumentValue(name, typeof(string), argument[(separatorIndex + 1)..]);
        }

        if (errors.Count > 0)
            return null;

        return [.. arguments.Values];
    }

    private static bool TryValidateArgumentName(string name, List<string> errors)
    {
        // The name becomes a parameter of the generated C# method
        if (SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) is SyntaxKind.None)
            return true;

        errors.Add(string.Create(CultureInfo.InvariantCulture, $"The argument name '{name}' is not a valid C# identifier"));
        return false;
    }

    // The parser accepts an escaped surrogate without its pair, or bytes that are not UTF-8, which cannot be converted to a string
    private static bool TryGetString(Func<string> getValue, [NotNullWhen(true)] out string? value)
    {
        try
        {
            value = getValue();
            return true;
        }
        catch (InvalidOperationException)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Converts a JSON value to the value of a typed argument: a string is a <see cref="string"/>, a boolean a
    /// <see cref="bool"/>, an integer a <see cref="long"/>, another number a <see cref="decimal"/> (or a <see cref="double"/>
    /// when the <see cref="decimal"/> would lose digits that the <see cref="double"/> keeps), <c>null</c> an <see cref="object"/>, and an object or an array a <see cref="JsonElement"/>.
    /// </summary>
    internal static bool TryConvertJsonValue(JsonElement element, [NotNullWhen(true)] out Type? type, out object? value)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String when TryGetString(() => element.GetString()!, out var stringValue):
                (type, value) = (typeof(string), stringValue);
                return true;

            case JsonValueKind.True or JsonValueKind.False:
                (type, value) = (typeof(bool), element.GetBoolean());
                return true;

            case JsonValueKind.Number when element.TryGetInt64(out var int64Value):
                (type, value) = (typeof(long), int64Value);
                return true;

            case JsonValueKind.Number when element.TryGetDecimal(out var decimalValue) && !IsBetterAsDouble(element.GetRawText(), decimalValue):
                (type, value) = (typeof(decimal), decimalValue);
                return true;

            // A number that is too small for a double is read as 0
            case JsonValueKind.Number when element.TryGetDouble(out var doubleValue) && double.IsFinite(doubleValue) && (doubleValue != 0 || GetSignificantDigits(element.GetRawText()).Length is 0):
                (type, value) = (typeof(double), doubleValue);
                return true;

            case JsonValueKind.Null:
                (type, value) = (typeof(object), null);
                return true;

            case JsonValueKind.Object or JsonValueKind.Array:
                (type, value) = (typeof(JsonElement), element.Clone());
                return true;

            default:
                (type, value) = (null, null);
                return false;
        }
    }

    /// <summary>
    /// Determines whether a <see cref="double"/> holds a number better than a <see cref="decimal"/>. A <see cref="decimal"/> has at most
    /// 28 decimal places, so it rounds a small number to a few digits, or to 0.
    /// </summary>
    private static bool IsBetterAsDouble(string number, decimal value)
    {
        const int DoublePrecision = 17;
        var valueDigits = value.ToString(CultureInfo.InvariantCulture);
        if (GetSignificantDigits(number).SequenceEqual(GetSignificantDigits(valueDigits)))
            return false;

        return valueDigits.AsSpan().TrimStart("-0.").Length < DoublePrecision;
    }

    /// <summary>Gets the digits of a number, without its sign, its exponent, its separator, and the zeros around them.</summary>
    private static string GetSignificantDigits(string number)
    {
        var exponentIndex = number.AsSpan().IndexOfAny('e', 'E');
        var significand = exponentIndex < 0 ? number : number[..exponentIndex];
        return significand.Replace(".", "", StringComparison.Ordinal).Trim('-', '0');
    }

    private sealed record TemplateArgumentValue(string Name, Type Type, object? Value);
}
