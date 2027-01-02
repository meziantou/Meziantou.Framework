using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;
using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>
/// Formats JSON, XML and URL-encoded form values. Formatting must not change the data: parsing the output gives the same data as parsing the input,
/// and a value that cannot be parsed is written as is.
/// </summary>
public static class HumanReadableSerializerFormatterFuzzTargets
{
    private const int OrderFlag = 1;
    private const int WriteIndentedFlag = 2;
    private const int QuoteFlag = 2;
    private const int UnescapeFlag = 4;

    private static readonly HumanReadableSerializerOptions[] JsonOptions = CreateOptions(4, static (options, flags) => options.AddJsonFormatter(new JsonFormatterOptions
    {
        OrderProperties = (flags & OrderFlag) != 0,
        WriteIndented = (flags & WriteIndentedFlag) != 0,
    }));

    private static readonly HumanReadableSerializerOptions[] JsonObjectOptions = CreateOptions(4, static (options, flags) =>
    {
        options.QuoteAmbiguousStrings = (flags & QuoteFlag) != 0;
        options.AddJsonFormatter(new JsonFormatterOptions
        {
            OrderProperties = (flags & OrderFlag) != 0,
            FormatAsStandardObject = true,
        });
    });

    // The options to write the object that a JSON text represents
    private static readonly HumanReadableSerializerOptions[] ObjectOptions = CreateOptions(4, static (options, flags) =>
    {
        options.QuoteAmbiguousStrings = (flags & QuoteFlag) != 0;
        options.Converters.Add(new RawNumberConverter());
        options.Converters.Add(new ObjectPropertiesConverter());
    });

    private static readonly HumanReadableSerializerOptions[] XmlOptions = CreateOptions(4, static (options, flags) => options.AddXmlFormatter(new XmlFormatterOptions
    {
        OrderAttributes = (flags & OrderFlag) != 0,
        WriteIndented = (flags & WriteIndentedFlag) != 0,
    }));

    private static readonly HumanReadableSerializerOptions[] FormOptions = CreateOptions(8, static (options, flags) => options.AddUrlEncodedFormFormatter(new UrlEncodedFormFormatterOptions
    {
        OrderProperties = (flags & OrderFlag) != 0,
        PrettyFormat = (flags & WriteIndentedFlag) != 0,
        UnescapeValues = (flags & UnescapeFlag) != 0,
    }));

    private static readonly string[] JsonTokens = ["{", "}", "[", "]", ":", ",", "\"", "\"a\"", "\"b\":", "null", "true", "false", "0", "-1", "1.50", "1e-30", "1.5e300", "0.1", "E+", "\\u", "\\uD83D", "\\uDC68", "\\n", "\\\"", "{\"a\":", "[1,"];
    private static readonly string[] XmlTokens = ["<a>", "</a>", "<b/>", "<b>", "</b>", " ", "\n  ", "\t", "<!--", "-->", "<![CDATA[", "]]>", "<?p ", "?>", "&#10;", "&#13;", "&#32;", "&lt;", "&amp;", " xml:space=\"preserve\"", " xml:space=\"default\"", " xmlns=\"u\"", " xmlns:p=\"u\"", "<p:a>", " z=\"1\"", " b=\"2\"", "\u00A0", "\u0085", "\u2028", "\u2029", "&#x85;", "&#x2028;", "<?xml version=\"1.0\"?>", "<!DOCTYPE a>"];
    private static readonly string[] FormTokens = ["&", "=", "+", "%", "%20", "%26", "%3D", "%2B", "%25", "%C3%A9", "%FF", "a=b", "z=1&a=2", " "];

    private static readonly string[] JsonExamples =
    [
        "dummy", "null", "\"a\"", "{}", "[]", """{"foo":"bar","answers":[1,2,3]}""", """{"foo":"bar","answers":[ {"z": 1, "a": 2, "c":3 } ]}""", """{"b":1,"a":2}""",
        """{"big":123456789012345678901234567890,"tiny":1e-30,"huge":1.5e300,"precise":0.12345678901234567890123456789012,"decimal":1.50,"exponent":1e2,"negative":-12.5,"zero":-0}""",
        """{"a":[],"b":{},"c":null,"d":[null,[1,"x\ny"],{"e":true}],"f":false}""", """{"a":1,"a":2}""", """{"c\nd":1,"b":{"\u2028":[2]},"a":3}""", """{"a":"\uD800"}""", """["\u2028 \u0085 é <b>",79228162514264337593543950335,79228162514264337593543950336]""", "0e99999999999",
    ];

    private static readonly string[] XmlExamples =
    [
        "dummy", """<root value="42" foo="bar"><subitem>Sample</subitem></root>""", "<a> </a>", "<a></a>", "<a/>", "<p>Hello <b>a</b> <i>b</i></p>", "<p><b>a</b> Hello</p>", "<p>a<b> <i/> </b></p>",
        "<a> <![CDATA[ ]]> </a>", "<a><b/><![CDATA[ ]]></a>", "<a> <!--c--></a>", "<a><!--c--><b/><?p q?></a>", "<a xml:space='preserve'> <b xml:space='default'> <c/> </b></a>", "<a xml:space=' preserve '> <b/> </a>", "<a xmlns:p='u'><xmlns:b/></a>", "<a b='1&#10;2&#9;3'>4&#13;5</a>",
        "<?xml version=\"1.0\"?>\n<!--a-->\n<a>\n  <b>\n    <c>1</c>\n  </b>\n</a>\n", "<a xmlns='u' xmlns:p='u'><p:b p:z='1' a='2' xmlns:p='u'/></a>", "<!DOCTYPE a [<!ENTITY e 'x'>]><a>&e;</a>", "<a>\u2028</a>",
        "<a b='>\u0085&lt;!--\u2028' c='\u2029'>x&#x85;y&#x2028;z\u2029</a>", "<a xmlns='u\u2028'>\u2028<b>\u0085</b><!-->--><![CDATA[>]]>\u2028<?p >?></a>", "<a>\u2028<!--\u2028--><![CDATA[\u0085]]><?p \u2029?></a>", "<!DOCTYPE a [<!ENTITY e '>\"\u2028'><!--'>\u2028--><?p '>\u2028?>]><a>\u2028</a>",
        "<!--a-->\n<!--b-->\n<?p q?>\n<a>\n<b/>\n<!--c-->\n<b> <c/> </b>\n<?p q?>\n<b/></a>\n<!--d-->\n",
    ];

    private static readonly string[] FormExamples = ["a=b&c=d&ab", "a%22=b%22&c%26=d+fs", "z=b&a=d", "z=a%26b%3Dc%2Bd+e&a=%25", "", "&", "=", "a==b&&=c", "  a=b& c", "%FF=%2&+x=%20", "b=1&a=2&a=1", "a=1& a=2&+a=3& b", "a=1&\nb=2", "z=one+two&&a=%22%26&b"];

    /// <summary>The input is an option byte (bit 0: order the properties; bit 1: indent) followed by a JSON text.</summary>
    [FuzzTarget("human-readable-serializer-json")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void FormatJson(byte flags, string text)
    {
        var options = JsonOptions[flags & 3];
        var output = Format(ValueFormatter.JsonMediaTypeName, text, options);

        using var document = TryParseJson(text);
        if (document is null)
        {
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "An invalid JSON text is not written as is");
            return;
        }

        FuzzAssert.Equal(output, Format(ValueFormatter.JsonMediaTypeName, output, options), "Formatting the JSON again changes it");

        var order = (flags & OrderFlag) != 0;
        if (!TryGetCanonicalJson(document.RootElement, order, out var expected))
            return;

        using var outputDocument = JsonDocument.Parse(output);
        FuzzAssert.True(TryGetCanonicalJson(outputDocument.RootElement, orderProperties: false, out var actual), "The output has an invalid string or a duplicated property");
        FuzzAssert.Equal(expected, actual, "Formatting the JSON changes its values");
    }

    /// <summary>
    /// The input is an option byte (bit 0: order the properties; bit 1: quote the ambiguous strings) followed by a JSON text. The text is written as the objects, lists and values it contains.
    /// </summary>
    [FuzzTarget("human-readable-serializer-json-object")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void FormatJsonAsObject(byte flags, string text)
    {
        var order = (flags & OrderFlag) != 0;
        var output = Format(ValueFormatter.JsonMediaTypeName, text, JsonObjectOptions[flags & 3]);

        using var document = TryParseJson(text);
        if (document is null || document.RootElement.ValueKind is JsonValueKind.Null)
        {
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "An invalid JSON text or a null value is not written as is");
            return;
        }

        if (!TryGetCanonicalJson(document.RootElement, order, out _))
            return;

        FuzzAssert.Equal(HumanReadableSerializer.Serialize(ToObject(document.RootElement, order), ObjectOptions[flags & 3]), output, "The JSON is not written as the object it represents");
    }

    /// <summary>The input is an option byte (bit 0: order the attributes; bit 1: indent) followed by an XML text.</summary>
    [FuzzTarget("human-readable-serializer-xml")]
    [FuzzSeedSource(nameof(GetXmlSeeds))]
    [FuzzDictionary(nameof(XmlTokens))]
    internal static void FormatXml(byte flags, string text)
    {
        var options = XmlOptions[flags & 3];
        var output = Format(ValueFormatter.XmlMediaTypeName, text, options);

        XDocument document;
        try
        {
            document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "An invalid XML text is not written as is");
            return;
        }

        // The entities and the default attributes of a DTD are expanded
        if (document.DocumentType is not null)
            return;

        try
        {
            _ = document.ToString(SaveOptions.DisableFormatting);
        }
        catch (ArgumentException)
        {
            // XmlReader accepts names that XmlWriter rejects, such as the elements with the prefix xmlns
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "An XML text that cannot be written is not written as is");
            return;
        }

        // The serializer writes these characters as line breaks, and XML has no escape sequence in these nodes
        if (document.DescendantNodes().Any(node => node is XCData or XComment or XProcessingInstruction && HasUnicodeLineBreak(node.ToString())))
            return;

        FuzzAssert.False(HasUnicodeLineBreak(output), "The output has an unescaped Unicode line break");

        var order = (flags & OrderFlag) != 0;
        var indent = (flags & WriteIndentedFlag) != 0;

        // XElement does not keep the prefix of a name, so XmlWriter chooses one when a namespace has several prefixes
        var hasNamespaceWithSeveralPrefixes = document.Descendants().Attributes()
            .Where(attribute => attribute.IsNamespaceDeclaration)
            .GroupBy(attribute => attribute.Value, StringComparer.Ordinal)
            .Any(group => group.Select(attribute => attribute.Name).Distinct().Skip(1).Any());
        if (!hasNamespaceWithSeveralPrefixes)
        {
            FuzzAssert.Equal(output, Format(ValueFormatter.XmlMediaTypeName, output, options), "Formatting the XML again changes it");
        }

        var expected = GetCanonicalXml(document, order, indent);
        var actual = GetCanonicalXml(XDocument.Parse(output, LoadOptions.PreserveWhitespace), orderAttributes: false, indent);
        FuzzAssert.Equal(expected, actual, "Formatting the XML changes its nodes");

        static bool HasUnicodeLineBreak(string value) => value.AsSpan().IndexOfAny('\u0085', '\u2028', '\u2029') >= 0;
    }

    /// <summary>The input is an option byte (bit 0: order the items; bit 1: write an item per line; bit 2: unescape) followed by a URL-encoded form.</summary>
    [FuzzTarget("human-readable-serializer-form")]
    [FuzzSeedSource(nameof(GetFormSeeds))]
    [FuzzDictionary(nameof(FormTokens))]
    internal static void FormatForm(byte flags, string text)
    {
        var order = (flags & OrderFlag) != 0;
        var pretty = (flags & WriteIndentedFlag) != 0;
        var unescape = (flags & UnescapeFlag) != 0;
        var output = Format(ValueFormatter.WwwFormUrlEncodedMediaTypeName, text, FormOptions[flags & 7]);

        var items = new List<(string Name, string Value)>();
        foreach (var item in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = item.IndexOf('=', StringComparison.Ordinal);
            items.Add(index < 0 ? (item, "") : (item[..index], item[(index + 1)..]));
        }

        if (items.Count is 0 || (!order && !pretty && !unescape))
        {
            FuzzAssert.Equal(text.ReplaceLineEndings("\n"), output, "The form is not written as is");
            return;
        }

        if (unescape)
        {
            items = items.ConvertAll(item => (Unescape(item.Name), Unescape(item.Value)));
        }

        if (order)
        {
            // The values of a repeated name keep their order
            items = [.. items.OrderBy(item => item.Name, StringComparer.Ordinal)];
        }

        using var writer = new HumanReadableTextWriter(FormOptions[0]);
        if (pretty)
        {
            writer.StartObject();
            foreach (var (name, value) in items)
            {
                writer.WritePropertyName(name);
                writer.WriteValue(value);
            }

            writer.EndObject();
        }
        else
        {
            writer.WriteValue(string.Join('&', items.Select(item => Escape(item.Name) + "=" + Escape(item.Value))));
        }

        FuzzAssert.Equal(writer.ToString(), output, "The form is not written as its items");

        static string Unescape(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

        // Only the characters that have a meaning in a form are escaped again
        string Escape(string value) => !unescape ? value : string.Concat(value.Select(c => c is '%' or '&' or '+' or '=' ? "%" + ((int)c).ToString("X2", CultureInfo.InvariantCulture) : c.ToString()));
    }

    private static string Format(string mediaType, string text, HumanReadableSerializerOptions options)
    {
        using var writer = new HumanReadableTextWriter(options);
        writer.WriteFormattedValue(mediaType, text);
        return writer.ToString();
    }

    private static HumanReadableSerializerOptions[] CreateOptions(int count, Action<HumanReadableSerializerOptions, int> configure)
    {
        var result = new HumanReadableSerializerOptions[count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new HumanReadableSerializerOptions();
            configure(result[i], i);
            result[i].MakeReadOnly();
        }

        return result;
    }

    private static JsonDocument? TryParseJson(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: the text has an unpaired surrogate
            return null;
        }
    }

    // Returns false when an object has the same property several times, or when a string has an escaped unpaired surrogate
    private static bool TryGetCanonicalJson(JsonElement element, bool orderProperties, out string result)
    {
        var sb = new StringBuilder();
        try
        {
            var success = Append(element);
            result = sb.ToString();
            return success;
        }
        catch (InvalidOperationException)
        {
            result = "";
            return false;
        }

        bool Append(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var properties = GetProperties(element, orderProperties);
                    if (properties.DistinctBy(property => property.Name, StringComparer.Ordinal).Count() != properties.Count)
                        return false;

                    sb.Append('{');
                    foreach (var (name, value) in properties)
                    {
                        AppendString(name);
                        sb.Append(':');
                        if (!Append(value))
                            return false;

                        sb.Append(',');
                    }

                    sb.Append('}');
                    return true;

                case JsonValueKind.Array:
                    sb.Append('[');
                    foreach (var item in element.EnumerateArray())
                    {
                        if (!Append(item))
                            return false;

                        sb.Append(',');
                    }

                    sb.Append(']');
                    return true;

                case JsonValueKind.String:
                    AppendString(element.GetString()!);
                    return true;

                default:
                    sb.Append(element.GetRawText());
                    return true;
            }
        }

        void AppendString(string value) => sb.Append(CultureInfo.InvariantCulture, $"{value.Length}\"{value}\"");
    }

    private static List<(string Name, JsonElement Value)> GetProperties(JsonElement element, bool orderProperties)
    {
        var properties = element.EnumerateObject().Select(property => (property.Name, property.Value));
        return [.. orderProperties ? properties.OrderBy(property => property.Name, StringComparer.Ordinal) : properties];
    }

    private static object? ToObject(JsonElement element, bool orderProperties)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => new ObjectProperties([.. GetProperties(element, orderProperties).Select(property => (property.Name, ToObject(property.Value, orderProperties)))]),
            JsonValueKind.Array => element.EnumerateArray().Select(item => ToObject(item, orderProperties)).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => ToNumber(element.GetRawText()),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    // A number is written as a decimal when the decimal has exactly the same value, and as its text otherwise
    private static object ToNumber(string text)
    {
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && GetCanonicalNumber(text) is { } number && number == GetCanonicalNumber(value.ToString(CultureInfo.InvariantCulture)))
            return value;

        return new RawNumber(text);
    }

    private sealed record RawNumber(string Text);

    private sealed class RawNumberConverter : HumanReadableConverter<RawNumber>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, RawNumber? value, HumanReadableSerializerOptions options) => writer.WriteValue(value!.Text);
    }

    private sealed record ObjectProperties((string Name, object? Value)[] Properties);

    // Unlike a dictionary, an object is always written as a map, even when the name of a property has several lines
    private sealed class ObjectPropertiesConverter : HumanReadableConverter<ObjectProperties>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, ObjectProperties? value, HumanReadableSerializerOptions options)
        {
            if (value!.Properties.Length is 0)
            {
                writer.WriteEmptyObject();
                return;
            }

            writer.StartObject();
            foreach (var (name, propertyValue) in value.Properties)
            {
                writer.WritePropertyName(name);
                HumanReadableSerializer.Serialize(writer, propertyValue, options);
            }

            writer.EndObject();
        }
    }

    // The digits without the zeros at both ends, and the exponent of the last digit. Returns null when the exponent is not an Int32.
    private static (bool IsNegative, string Digits, BigInteger Exponent)? GetCanonicalNumber(string text)
    {
        var parts = text.TrimStart('-').Split('e', 'E');
        var exponent = 0;
        if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            return null;

        var mantissa = parts[0].Split('.');
        var digits = string.Concat(mantissa).TrimStart('0');
        var trimmedDigits = digits.TrimEnd('0');
        if (trimmedDigits.Length is 0)
            return (false, "", 0);

        var decimalCount = mantissa.Length > 1 ? mantissa[1].Length : 0;
        return (text is ['-', ..], trimmedDigits, (BigInteger)exponent - decimalCount + (digits.Length - trimmedDigits.Length));
    }

    private static string GetCanonicalXml(XDocument document, bool orderAttributes, bool ignoreIndentation)
    {
        var sb = new StringBuilder();
        foreach (var node in document.Nodes())
        {
            // The whitespace outside of the root element is not part of the document
            if (node is not XText)
            {
                AppendNode(node, preserveWhitespace: !ignoreIndentation);
            }
        }

        return sb.ToString();

        void AppendNode(XNode node, bool preserveWhitespace)
        {
            switch (node)
            {
                case XCData cdata:
                    sb.Append("[cdata:").Append(cdata.Value).Append(']');
                    break;

                case XText text:
                    sb.Append(text.Value);
                    break;

                case XElement element:
                    AppendElement(element, preserveWhitespace);
                    break;

                default:
                    sb.Append(node.ToString(SaveOptions.DisableFormatting));
                    break;
            }
        }

        void AppendElement(XElement element, bool preserveWhitespace)
        {
            sb.Append('<').Append(element.Name);

            // The redundant declarations of namespaces are removed, and the names are already expanded
            var attributes = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration);
            if (orderAttributes)
            {
                attributes = attributes.OrderBy(attribute => attribute.Name.NamespaceName, StringComparer.Ordinal).ThenBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal);
            }

            foreach (var attribute in attributes)
            {
                // XmlWriter removes the whitespace around the value of xml:space
                var value = attribute.Name == XNamespace.Xml + "space" ? attribute.Value.Trim(' ', '\t', '\r', '\n') : attribute.Value;
                sb.Append(' ').Append(attribute.Name).Append("=\"").Append(value).Append('"');
            }

            sb.Append('>');

            if (ignoreIndentation)
            {
                var space = element.Attribute(XNamespace.Xml + "space")?.Value.Trim(' ', '\t', '\r', '\n');
                preserveWhitespace = space is "preserve" || (space is not "default" && preserveWhitespace);
                preserveWhitespace |= !element.Elements().Any() || element.Nodes().OfType<XText>().Any(text => text is XCData || !IsWhitespace(text));
            }

            foreach (var node in element.Nodes())
            {
                if (preserveWhitespace || node is not XText text || !IsWhitespace(text))
                {
                    AppendNode(node, preserveWhitespace);
                }
            }

            sb.Append("</>");
        }

        static bool IsWhitespace(XText text) => text.Value.All(c => c is ' ' or '\t' or '\r' or '\n');
    }

    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds() => GetSeeds(JsonExamples, 4);

    private static IEnumerable<(string Name, byte[] Data)> GetXmlSeeds() => GetSeeds(XmlExamples, 4);

    private static IEnumerable<(string Name, byte[] Data)> GetFormSeeds() => GetSeeds(FormExamples, 8);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples, int optionCount)
    {
        for (var i = 0; i < examples.Length; i++)
        {
            for (var flags = 0; flags < optionCount; flags++)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"example-{i}-options-{flags}"), [(byte)flags], examples[i]);
            }
        }
    }
}
