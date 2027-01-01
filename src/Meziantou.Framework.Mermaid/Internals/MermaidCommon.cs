namespace Meziantou.Framework.Mermaid.Internals;

/// <summary>The statements and values that several diagrams share.</summary>
internal static class MermaidCommon
{
    /// <summary>The largest padding of a diagram that the parser reads, so that a text cannot ask for a huge drawing. The model accepts larger ones, which the writer rejects.</summary>
    public const double MaxPadding = 1000;

    /// <summary>The largest space between the nodes or the ranks of a diagram that the parser reads. The model accepts larger ones, which the writer rejects.</summary>
    public const double MaxSpacing = 10_000;

    public static DiagramDirection? ParseDirection(string value) => value switch
    {
        "TB" or "TD" or "v" => DiagramDirection.TopToBottom,
        "BT" or "^" => DiagramDirection.BottomToTop,
        "LR" or ">" => DiagramDirection.LeftToRight,
        "RL" or "<" => DiagramDirection.RightToLeft,
        _ => null,
    };

    public static string FormatDirection(DiagramDirection direction) => direction switch
    {
        DiagramDirection.BottomToTop => "BT",
        DiagramDirection.LeftToRight => "LR",
        DiagramDirection.RightToLeft => "RL",
        _ => "TB",
    };

    /// <summary>Splits class names separated by commas, without the duplicates. A <c>%%</c> after a comma starts a comment, as after a space.</summary>
    public static string[] SplitClassNames(string value) => [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeWhile(name => !IsComment(name)).Distinct(StringComparer.Ordinal)];

    /// <summary>Indicates whether a name would be read as a <c>%%</c> comment.</summary>
    public static bool IsComment(string name) => name.StartsWith("%%", StringComparison.Ordinal);

    public static EdgeCurve? ParseCurve(string? value) => value?.Trim() switch
    {
        "basis" => EdgeCurve.Basis,
        "linear" => EdgeCurve.Linear,
        "step" => EdgeCurve.Step,
        "stepBefore" => EdgeCurve.StepBefore,
        "stepAfter" => EdgeCurve.StepAfter,
        "cardinal" => EdgeCurve.Cardinal,
        "catmullRom" => EdgeCurve.CatmullRom,
        "monotoneX" => EdgeCurve.MonotoneX,
        "monotoneY" => EdgeCurve.MonotoneY,
        "natural" => EdgeCurve.Natural,
        "bumpX" => EdgeCurve.BumpX,
        "bumpY" => EdgeCurve.BumpY,
        _ => null,
    };

    public static string FormatCurve(EdgeCurve curve) => curve switch
    {
        EdgeCurve.Linear => "linear",
        EdgeCurve.Step => "step",
        EdgeCurve.StepBefore => "stepBefore",
        EdgeCurve.StepAfter => "stepAfter",
        EdgeCurve.Cardinal => "cardinal",
        EdgeCurve.CatmullRom => "catmullRom",
        EdgeCurve.MonotoneX => "monotoneX",
        EdgeCurve.MonotoneY => "monotoneY",
        EdgeCurve.Natural => "natural",
        EdgeCurve.BumpX => "bumpX",
        EdgeCurve.BumpY => "bumpY",
        _ => "basis",
    };

    /// <summary>
    /// Reads the accessibility statements: <c>accTitle: text</c>, <c>accDescr: text</c> and <c>accDescr { lines }</c>.
    /// </summary>
    /// <returns><see langword="true"/> when the scanner was on one of them.</returns>
    public static bool TryParseAccessibility(Scanner scanner, ISceneSource diagram)
    {
        var content = new MermaidContent(diagram);
        if (scanner.StartsWith("accTitle") && IsFollowedBy(scanner, "accTitle".Length, ':'))
        {
            scanner.Position += "accTitle".Length;
            scanner.SkipSpaces();
            scanner.Expect(":");
            content.AccessibleTitle = MermaidText.DecodeEntities(scanner.ReadLine().Trim());
            return true;
        }

        if (scanner.StartsWith("accDescr"))
        {
            var start = scanner.Position;
            scanner.Position += "accDescr".Length;
            scanner.SkipSpaces();
            if (scanner.TryConsume(":"))
            {
                content.Description = MermaidText.DecodeEntities(scanner.ReadLine().Trim());
                return true;
            }

            if (scanner.TryConsume("{"))
            {
                var end = scanner.Text.IndexOfOrdinal('}', scanner.Position);
                if (end < 0)
                    throw scanner.Error(start, "The description is not closed by '}'.");

                // The %% comments of the block are not part of the description
                var lines = scanner.Text[scanner.Position..end].Split('\n').Select(line => line.Trim()).Where(line => !line.StartsWith("%%", StringComparison.Ordinal));
                content.Description = MermaidText.DecodeEntities(string.Join('\n', lines).Trim());
                scanner.Position = end + 1;
                return true;
            }

            scanner.Position = start;
        }

        return false;
    }

    private static bool IsFollowedBy(Scanner scanner, int length, char c)
    {
        var position = scanner.Position + length;
        while (position < scanner.Text.Length && scanner.Text[position] is ' ' or '\t')
        {
            position++;
        }

        return position < scanner.Text.Length && scanner.Text[position] == c;
    }

    /// <summary>Applies the configuration that every diagram shares: the theme, the title and the padding.</summary>
    public static void ApplyCommonConfiguration(ISceneSource diagram, ParseContext context, string section)
    {
        var content = new MermaidContent(diagram);
        MermaidTheme.Apply(diagram, context);
        if (context.Title is { Length: > 0 } title)
        {
            content.Title = title;
        }

        if (context.Configuration.GetNumber(section, "diagramPadding") is { } padding)
        {
            if (padding is >= 0 and <= MaxPadding)
            {
                content.SetPadding(padding);
            }
            else
            {
                context.Warn(0, $"The configuration '{section}.diagramPadding' must be between 0 and {MermaidStyle.Number(MaxPadding)}: it is ignored.");
            }
        }
    }

    /// <summary>
    /// Reads an inline YAML mapping, as the <c>@{ shape: rect }</c> of the flowcharts; the scanner is on the opening brace.
    /// As in Mermaid, data on one line is a flow mapping, and data on several lines is a block mapping.
    /// </summary>
    public static Dictionary<string, object?> ReadInlineMapping(Scanner scanner)
    {
        var start = scanner.Position;
        var text = scanner.Text;
        var depth = 0;
        var quote = '\0';

        // The last character that is not a space: a single quote opens a string only where a value starts, not in "O'Neil"
        var previous = '\0';
        var position = start;
        for (; position < text.Length; position++)
        {
            var c = text[position];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    if (quote == '\'' && position + 1 < text.Length && text[position + 1] == '\'')
                    {
                        position++;
                    }
                    else
                    {
                        quote = '\0';
                    }
                }

                continue;
            }

            if (c == '"' || (c == '\'' && previous is '{' or '[' or ',' or ':' or '\n'))
            {
                quote = c;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    break;
            }

            if (c is not (' ' or '\t'))
            {
                previous = c;
            }
        }

        if (position >= text.Length)
            throw scanner.Error(start, "The data is not closed by '}'.");

        scanner.Position = position + 1;
        var flow = text[start..(position + 1)];
        var block = text[(start + 1)..position];
        string? error = null;
        object? value;
        if (!block.Contains('\n', StringComparison.Ordinal))
        {
            if (scanner.Context.TryReadYaml(flow, out value, out error) && value is Dictionary<string, object?> map)
                return map;
        }
        else
        {
            // Lines that end with a comma are a flow mapping, which Mermaid does not read on several lines
            var isFlow = block.Split('\n').Any(line => line.AsSpan().TrimEnd().EndsWith(","));
            foreach (var yaml in isFlow ? (ReadOnlySpan<string>)[flow, block] : [block, flow])
            {
                if (scanner.Context.TryReadYaml(yaml, out value, out var yamlError) && value is Dictionary<string, object?> map)
                    return map;

                error ??= yamlError;
            }

            if (string.IsNullOrWhiteSpace(block))
                return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        throw scanner.Error(start, error is null ? "The data must be a mapping." : "The data is not a valid YAML mapping: " + error);
    }

    /// <summary>Keeps the addresses that cannot run a script: http, https, mailto, relative addresses and fragments.</summary>
    public static string? SanitizeUrl(string url, ParseContext context, int offset)
    {
        var trimmed = url.Trim();
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        var slash = trimmed.IndexOfAny(['/', '?', '#']);

        // A scheme starts with a letter: %%{a: b} is a relative address
        if (colon < 0 || (slash >= 0 && slash < colon) || trimmed.StartsWith('%', StringComparison.Ordinal))
            return trimmed;

        var scheme = trimmed[..colon].ToLowerInvariant();
        if (scheme is "http" or "https" or "mailto")
            return trimmed;

        context.Warn(offset, $"The link '{trimmed}' is not allowed: only http, https, mailto and relative addresses are.");
        return null;
    }
}
