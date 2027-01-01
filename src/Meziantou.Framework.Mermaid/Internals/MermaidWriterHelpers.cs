using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Mermaid.Internals;

internal static class MermaidWriterHelpers
{
    /// <summary>Writes the front matter: the title, the theme when it is one of the themes of Mermaid, and the configuration of the diagram.</summary>
    public static void WriteFrontMatter(StringBuilder builder, ISceneSource diagram, string section, List<string> configuration, bool includeTitle = true)
    {
        var content = new MermaidContent(diagram);
        // An empty title is read back as no title
        var title = includeTitle && !string.IsNullOrEmpty(content.Title) ? content.Title : null;
        var themeName = content.Theme switch
        {
            var theme when ReferenceEquals(theme, DiagramTheme.Dark) => "dark",
            var theme when ReferenceEquals(theme, DiagramTheme.Forest) => "forest",
            var theme when ReferenceEquals(theme, DiagramTheme.Neutral) => "neutral",
            var theme when ReferenceEquals(theme, DiagramTheme.Base) => "base",
            _ => null,
        };

        if (title is null && themeName is null && configuration.Count is 0)
            return;

        builder.Append("---\n");
        if (title is not null)
        {
            builder.Append("title: ").Append(YamlDoubleQuoted(title)).Append('\n');
        }

        if (themeName is not null || configuration.Count > 0)
        {
            builder.Append("config:\n");
            if (themeName is not null)
            {
                builder.Append("  theme: ").Append(themeName).Append('\n');
            }

            if (configuration.Count > 0)
            {
                builder.Append("  ").Append(section).Append(":\n");
                foreach (var line in configuration)
                {
                    builder.Append("    ").Append(line).Append('\n');
                }
            }
        }

        builder.Append("---\n");
    }

    /// <summary>Adds the padding of a diagram to its configuration, when it is not the default one.</summary>
    /// <exception cref="ArgumentException">The padding is greater than <see cref="MermaidCommon.MaxPadding"/>: the parser would ignore it.</exception>
    public static void AddPadding(List<string> configuration, Diagram diagram, double defaultValue, string name = "diagramPadding") => AddNumber(configuration, name, diagram.Padding, defaultValue, 0, MermaidCommon.MaxPadding);

    /// <summary>Adds a number to the configuration of a diagram, when it is not the default one.</summary>
    /// <exception cref="ArgumentException">The number is out of the range that the parser reads.</exception>
    public static void AddNumber(List<string> configuration, string name, double value, double defaultValue, double minimum, double maximum)
    {
        if (value == defaultValue)
            return;

        if (!(value >= minimum && value <= maximum))
            throw new ArgumentException($"The setting '{name}' cannot be written as Mermaid: {MermaidStyle.Number(value)} is not between {MermaidStyle.Number(minimum)} and {MermaidStyle.Number(maximum)}.", nameof(value));

        configuration.Add(name + ": " + MermaidStyle.Number(value));
    }

    /// <summary>Writes a number, positive or zero, with digits and a point only. Reading it gives the same number, as the exponent of its shortest text is expanded.</summary>
    public static string FormatDecimal(double value)
    {
        if (value is 0)
            return "0";

        var text = MermaidStyle.Number(value);
        var exponentIndex = text.IndexOf('E', StringComparison.Ordinal);
        if (exponentIndex < 0)
            return text;

        // 1.5E-07 is 0.00000015, 1.5E+20 is 150000000000000000000
        var digits = text[..exponentIndex].Replace(".", string.Empty, StringComparison.Ordinal);
        var integerLength = 1 + int.Parse(text.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        if (integerLength <= 0)
            return "0." + new string('0', -integerLength) + digits;

        // The exponent of a large number is at least 15, but its shortest text can have 17 digits
        return integerLength >= digits.Length ? digits.PadRight(integerLength, '0') : digits[..integerLength] + "." + digits[integerLength..];
    }

    public static void WriteAccessibility(StringBuilder builder, ISceneSource diagram, int indent)
    {
        var content = new MermaidContent(diagram);
        // An empty value is not written: some lexers read the separator and the spaces after it, line ends included,
        // so the next statement would become the value.
        if (content.AccessibleTitle is { } title && !string.IsNullOrWhiteSpace(title))
        {
            builder.AppendIndent(indent).Append("accTitle: ").Append(EncodeLine(title)).Append('\n');
        }

        if (content.Description is { } text && !string.IsNullOrWhiteSpace(text))
        {
            // The lines are trimmed, so the blank lines at both ends are not read back
            var description = text.Trim();
            if (description.Contains('\n', StringComparison.Ordinal))
            {
                builder.AppendIndent(indent).Append("accDescr {\n");
                foreach (var line in description.Split('\n'))
                {
                    builder.AppendIndent(indent + 1).Append(EncodeLine(line, "}")).Append('\n');
                }

                builder.AppendIndent(indent).Append("}\n");
            }
            else
            {
                builder.AppendIndent(indent).Append("accDescr: ").Append(EncodeLine(description)).Append('\n');
            }
        }
    }

    /// <summary>Encodes a value that stays on its line. As in Mermaid, the value ends at the line feed only (a carriage return reads as one), so these two
    /// characters are entity codes: the other Unicode line breaks, such as U+2028, are part of the value.</summary>
    /// <param name="value">The value to encode.</param>
    /// <param name="reserved">The other characters to write as entity codes, because they end the value.</param>
    private static string EncodeLine(string value, string reserved = "") => MermaidText.EncodeEntities(value.Trim(), "\r\n" + reserved);

    public static string YamlSingleQuoted(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Writes a YAML double-quoted string, with escapes for the characters YAML does not allow as is.</summary>
    public static string YamlDoubleQuoted(string value)
    {
        var builder = new StringBuilder("\"");
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '%' when i > 0 && value[i - 1] is '%':
                    // %% starts a directive or a comment anywhere in the text, front matter included
                    builder.Append("\\u0025");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        builder.Append(c).Append(value[i + 1]);
                        i++;
                    }
                    else if (char.IsSurrogate(c))
                    {
                        // YAML cannot hold a lone surrogate, even escaped: it becomes the replacement character
                        builder.Append('\uFFFD');
                    }
                    else if (char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085' or '\uFEFF' or '\uFFFE' or '\uFFFF')
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }
}
