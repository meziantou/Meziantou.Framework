using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

internal sealed partial class LatexMathParser
{
    // Chromium aligns the content of a cell, which is a block, only with the second value
    private const string LeftAlignment = "text-align:left;";
    private const string RightAlignment = "text-align:right;text-align:-webkit-right;";

    // The columns of the environments that align the two sides of a relation
    private const string AlignedPair = "rl";

    // The columns and the rules of a table, with the repetitions of the columns
    private const int MaximumColumnsLength = 1000;
    private const int MaximumColumnRepetitionDepth = 8;

    private int _openTables;

    // The character that ends the part of a commutative diagram
    private string? _stopCharacter;

    private static bool IsRowSeparator(LatexMathToken token) => token is { Kind: LatexMathTokenKind.Command, Text: "\\\\" or "\\cr" or "\\newline" };

    // The lines of the formula
    private List<MathMLNode> ParseFormula()
    {
        var nodes = ParseNodes();
        if (!IsRowSeparator(Peek()))
        {
            return nodes;
        }

        var table = MathMLNode.Element("mtable");
        table.Attributes = " displaystyle=\"true\"";
        while (true)
        {
            var row = CreateRow([nodes], _ => LeftAlignment);
            table.Children.Add(row);
            var token = PeekNonSpace();
            if (!IsRowSeparator(token))
            {
                return [table];
            }

            _ = Read();
            ParseRowSpace(row, token, table.Children);
            nodes = ParseNodes();
        }
    }

    private static MathMLNode CreateRow(List<List<MathMLNode>> cells, Func<int, string> getStyle)
    {
        var row = MathMLNode.Element("mtr");
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = new MathMLNode("mtd") { Children = cells[i] };
            AddStyle(cell, getStyle(i));
            row.Children.Add(cell);
        }

        return row;
    }

    // The styles are constants and lengths that were parsed
    private static void AddStyle(MathMLNode node, string style)
    {
        if (style.Length == 0)
        {
            return;
        }

        node.Attributes = node.Attributes.EndsWith(";\"", StringComparison.Ordinal) ? node.Attributes[..^1] + style + "\"" : node.Attributes + " style=\"" + style + "\"";
    }

    // The name of an environment, between braces, which is appended to the source
    private string? ReadName(StringBuilder source)
    {
        if (PeekNonSpace().Kind != LatexMathTokenKind.OpenBrace)
        {
            return null;
        }

        source.Append(Read().Text);
        var builder = new StringBuilder();
        while (Peek().Kind is LatexMathTokenKind.Character or LatexMathTokenKind.Space)
        {
            builder.Append(Read().Text);
        }

        source.Append(builder);
        if (Peek().Kind != LatexMathTokenKind.CloseBrace)
        {
            return null;
        }

        source.Append(Read().Text);
        return builder.ToString();
    }

    private MathMLNode ParseEnd(LatexMathToken token)
    {
        var source = new StringBuilder(token.Text);
        _ = ReadName(source);
        return ReportError(source.ToString(), token.Position, "\\end without \\begin");
    }

    private MathMLNode ParseEnvironment(LatexMathToken begin)
    {
        var source = new StringBuilder(begin.Text);
        var name = ReadName(source);
        if (name is null)
        {
            return ReportError(source.ToString(), begin.Position, "Missing environment name");
        }

        if (name == "CD")
        {
            return ParseCommutativeDiagram(begin, source.ToString());
        }

        if (GetEnvironment(name) is not { } environment)
        {
            SkipEnvironment(source);
            return ReportError(source.ToString(), begin.Position, "Unsupported environment");
        }

        if (environment.HasPosition)
        {
            SkipVerticalPosition();
        }

        var errors = new List<MathMLNode>();
        var columns = environment.Columns;
        List<string>? styles = null;
        var leftBorder = "";
        var alignment = "";
        switch (environment.Argument)
        {
            case EnvironmentArgument.Columns:
                styles = ParseColumns(begin, errors, out leftBorder);
                break;

            // In the environments without star, a bracket is the content of the first cell
            case EnvironmentArgument.Alignment when name is [.., '*'] && Peek().IsCharacter('['):
                alignment = ParseOptionalAlignment(begin, errors);
                break;

            case EnvironmentArgument.Count:
                if (ReadRawArgument() is null)
                {
                    errors.Add(ReportError(source.ToString(), begin.Position, "Missing argument"));
                }

                break;
        }

        var table = ParseTable(begin, name, source.ToString(), errors, hasPairs: columns == AlignedPair, i => styles is not null ? (i < styles.Count ? styles[i] : "") + (i == 0 ? leftBorder : "") : alignment + GetStyle(columns, i));
        if (name.StartsWith("multline", StringComparison.Ordinal) || name == "multlined")
        {
            if (table.Children is [{ Children: [var first, ..] }, _, ..])
            {
                AddStyle(first, LeftAlignment);
            }

            if (table.Children is [_, .., { Children: [var last, ..] }])
            {
                AddStyle(last, RightAlignment);
            }
        }

        if (environment.DisplayStyle)
        {
            table.Attributes += " displaystyle=\"true\"";
        }

        MathMLNode node = table;
        if (environment.Small)
        {
            node = MathMLNode.Element("mstyle", table);
            node.Attributes = " scriptlevel=\"1\"";
        }

        if (environment.Open.Length > 0 || environment.Close.Length > 0)
        {
            node = MathMLNode.Element(
                "mrow",
                MathMLNode.Token("mo", environment.Open, MathAtomClass.Open, " form=\"prefix\" stretchy=\"true\""),
                node,
                MathMLNode.Token("mo", environment.Close, MathAtomClass.Close, " form=\"postfix\" stretchy=\"true\""));
        }

        return errors.Count == 0 ? node : MathMLNode.Element("mrow", [.. errors, node]);
    }

    // The vertical position of a table that is a part of a formula, such as [t]: a formula has no other line to align it with
    private void SkipVerticalPosition()
    {
        if (!Peek().IsCharacter('['))
        {
            return;
        }

        var open = Read();
        if (Peek() is { Kind: LatexMathTokenKind.Character, Text: "t" or "c" or "b" })
        {
            var position = Read();
            if (Peek().IsCharacter(']'))
            {
                _ = Read();
                return;
            }

            _pending.Push(position);
        }

        // Another bracket is the content of the first cell
        _pending.Push(open);
    }

    // The columns of an alignment are in pairs, right then left, without space inside of a pair
    private static string GetStyle(string columns, int index)
    {
        if (columns.Length == 0)
        {
            return "";
        }

        return columns[index % columns.Length] switch
        {
            'L' => LeftAlignment,
            'r' => RightAlignment + "padding-right:0;",
            'l' => LeftAlignment + "padding-left:0;",
            'c' => "padding-left:0;padding-right:0;",
            _ => "",
        };
    }

    private MathMLNode ParseTable(LatexMathToken begin, string name, string source, List<MathMLNode> errors, bool hasPairs, Func<int, string> getStyle)
    {
        var table = MathMLNode.Element("mtable");
        var alphabet = _alphabet;
        var stop = _stopCharacter;
        _stopCharacter = null;
        _openTables++;
        var cells = new List<List<MathMLNode>>();
        var topBorder = ParseRules();
        while (true)
        {
            var changes = _macroChanges.Count;

            // The second cell of a pair continues the first one, even when it is empty: its first operator is a binary operator
            _followsOperand = hasPairs && cells.Count % 2 == 1;
            cells.Add(ParseNodes());
            _alphabet = alphabet;
            RestoreMacros(changes);
            var token = Peek();
            if (token.Kind == LatexMathTokenKind.Alignment)
            {
                _ = Read();
                continue;
            }

            // The line ending before \end does not start a row
            var isRowSeparator = IsRowSeparator(token);
            if (isRowSeparator || cells is not [[]])
            {
                var border = topBorder;
                table.Children.Add(CreateRow(cells, i => getStyle(i) + border));
                cells = [];
                topBorder = "";
            }

            if (isRowSeparator)
            {
                _ = Read();
                ParseRowSpace(table.Children[^1], token, errors);
                topBorder = ParseRules();
                continue;
            }

            if (token.IsCommand("\\end"))
            {
                _ = Read();
                var end = new StringBuilder(token.Text);
                if (ReadName(end) != name)
                {
                    errors.Add(ReportError(end.ToString(), token.Position, "The environments do not match"));
                }
            }
            else
            {
                errors.Add(ReportError(source, begin.Position, "\\begin without \\end"));
            }

            break;
        }

        // A rule after the last row
        if (topBorder.Length > 0 && table.Children is [.., var lastRow])
        {
            foreach (var cell in lastRow.Children)
            {
                AddStyle(cell, topBorder.Replace("border-top", "border-bottom", StringComparison.Ordinal));
            }
        }

        _openTables--;
        _stopCharacter = stop;
        return table;
    }

    private string ParseRules()
    {
        var border = "";
        while (PeekNonSpace() is { Kind: LatexMathTokenKind.Command, Text: "\\hline" or "\\hdashline" } rule)
        {
            _ = Read();
            border = rule.Text == "\\hline" ? "border-top:0.06em solid;" : "border-top:0.06em dashed;";
        }

        return border;
    }

    // \\[length], without space before the bracket, which would be the content of the next row. \\* forbids a page break.
    private void ParseRowSpace(MathMLNode row, LatexMathToken separator, List<MathMLNode> errors)
    {
        if (separator.Text == "\\\\" && Peek().IsCharacter('*'))
        {
            _ = Read();
        }

        if (!Peek().IsCharacter('['))
        {
            return;
        }

        var text = ReadRawOptionalArgument();
        if (text is null || !LatexMathLength.TryParse(text, out var length))
        {
            var error = ReportError(separator.Text + "[" + text, separator.Position, "Invalid length");
            (row.Children is [.., var last] ? last.Children : errors).Add(error);
            return;
        }

        foreach (var cell in row.Children)
        {
            AddStyle(cell, "padding-bottom:" + (length is ['-', ..] ? "0" : length) + ";");
        }
    }

    // The text of the tokens up to the closing bracket, or null when it is missing
    private string? ReadRawOptionalArgument()
    {
        _ = Read();
        var builder = new StringBuilder();
        while (Peek().Kind is LatexMathTokenKind.Character or LatexMathTokenKind.Space)
        {
            var token = Read();
            if (token.IsCharacter(']'))
            {
                return builder.ToString();
            }

            builder.Append(token.Text);
        }

        return null;
    }

    // The text of the tokens of an argument in braces, or null when it is missing
    private string? ReadRawArgument()
    {
        if (PeekNonSpace().Kind != LatexMathTokenKind.OpenBrace)
        {
            return null;
        }

        _ = Read();
        var builder = new StringBuilder();
        var depth = 1;
        while (true)
        {
            var token = Peek();
            if (token.Kind == LatexMathTokenKind.End)
            {
                return null;
            }

            _ = Read();
            depth += token.Kind switch { LatexMathTokenKind.OpenBrace => 1, LatexMathTokenKind.CloseBrace => -1, _ => 0 };
            if (depth == 0)
            {
                return builder.ToString();
            }

            builder.Append(token.Text);
        }
    }

    private List<string> ParseColumns(LatexMathToken begin, List<MathMLNode> errors, out string leftBorder)
    {
        leftBorder = "";
        var text = ReadRawArgument();
        if (text is null)
        {
            errors.Add(ReportError(begin.Text, begin.Position, "Missing columns"));
            return [];
        }

        var columns = new StringBuilder();
        if (!TryExpandColumns(text, columns, depth: 0))
        {
            errors.Add(ReportError(text, begin.Position, "Unsupported columns"));
            return [];
        }

        var styles = new List<string>();
        var afterColumn = false;
        var removesNextPadding = false;
        for (var i = 0; i < columns.Length; i++)
        {
            var c = columns[i];
            switch (c)
            {
                case 'l' or 'c' or 'r':
                    styles.Add(GetAlignment(c) + (removesNextPadding ? "padding-left:0;" : ""));
                    afterColumn = true;
                    removesNextPadding = false;
                    break;

                // @{}: no space between the column or the rule before it and the one after it
                case '@':
                    // The style is the one of each cell of the column: it is written once, however many separators follow the column
                    if (afterColumn && !removesNextPadding)
                    {
                        styles[^1] += "padding-right:0;";
                    }

                    removesNextPadding = true;
                    break;

                case '|' or ':':
                    afterColumn = false;
                    removesNextPadding = false;

                    // A second rule at the same place replaces the first one
                    var style = c == '|' ? "0.06em solid;" : "0.06em dashed;";
                    if (styles.Count == 0)
                    {
                        leftBorder = "border-left:" + style;
                    }
                    else if (!styles[^1].Contains("border", StringComparison.Ordinal))
                    {
                        styles[^1] += "border-right:" + style;
                    }

                    break;

                default:
                    errors.Add(ReportError(text, begin.Position, "Unsupported columns"));
                    return styles;
            }
        }

        return styles;
    }

    // Repeats the columns of *{n}{...}, and writes @{} as @. Returns false for the columns that are not supported.
    private static bool TryExpandColumns(ReadOnlySpan<char> text, StringBuilder columns, int depth)
    {
        while (!text.IsEmpty)
        {
            var c = text[0];
            text = text[1..];
            if (c == '@')
            {
                if (!TryReadBraces(ref text, out var separator) || !separator.IsWhiteSpace())
                {
                    return false;
                }

                columns.Append('@');
            }
            else if (c == '*')
            {
                if (depth >= MaximumColumnRepetitionDepth || !TryReadBraces(ref text, out var number) || !int.TryParse(number.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || !TryReadBraces(ref text, out var repeated))
                {
                    return false;
                }

                var start = columns.Length;
                if (!TryExpandColumns(repeated, columns, depth + 1))
                {
                    return false;
                }

                // The columns are repeated once their length is known, so that a large number is cheap
                var length = columns.Length - start;
                if ((long)length * count > MaximumColumnsLength - start)
                {
                    return false;
                }

                var expanded = columns.ToString(start, length);
                columns.Length = start;
                if (length > 0)
                {
                    columns.Insert(start, expanded, count);
                }
            }
            else if (columns.Length >= MaximumColumnsLength)
            {
                return false;
            }
            else if (c is not (' ' or '\u00A0'))
            {
                columns.Append(c);
            }
        }

        return true;

        // The text between the braces, which can have braces
        static bool TryReadBraces(ref ReadOnlySpan<char> text, out ReadOnlySpan<char> content)
        {
            text = text.TrimStart();
            content = default;
            if (text is not ['{', ..])
            {
                return false;
            }

            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                depth += text[i] switch { '{' => 1, '}' => -1, _ => 0 };
                if (depth == 0)
                {
                    content = text[1..i];
                    text = text[(i + 1)..];
                    return true;
                }
            }

            return false;
        }
    }

    // The alignment of every column
    private string ParseOptionalAlignment(LatexMathToken begin, List<MathMLNode> errors)
    {
        if (ReadRawOptionalArgument() is ("l" or "c" or "r") and var text)
        {
            return GetAlignment(text[0]);
        }

        errors.Add(ReportError(begin.Text, begin.Position, "Unsupported columns"));
        return "";
    }

    private static string GetAlignment(char c) => c switch { 'l' => LeftAlignment, 'r' => RightAlignment, _ => "" };

    // Reads up to the end of the environment
    private void SkipEnvironment(StringBuilder source)
    {
        var depth = 1;
        while (depth > 0 && Peek().Kind != LatexMathTokenKind.End)
        {
            var token = Read();
            source.Append(token.Text);
            if (token.IsCommand("\\begin"))
            {
                depth++;
            }
            else if (token.IsCommand("\\end"))
            {
                depth--;
                if (depth == 0)
                {
                    _ = ReadName(source);
                }
            }
            else if (token.Kind == LatexMathTokenKind.Command && Peek() is { Kind: LatexMathTokenKind.Character } next && char.IsAsciiLetter(next.Text[0]))
            {
                source.Append(' ');
            }
        }
    }

    // \substack{a \\ b}
    private MathMLNode ParseSubstack(LatexMathToken token)
    {
        if (PeekNonSpace().Kind != LatexMathTokenKind.OpenBrace)
        {
            return ReportError(token.Text, token.Position, "Missing argument");
        }

        _ = Read();
        var table = MathMLNode.Element("mtable");
        var errors = new List<MathMLNode>();
        var alphabet = _alphabet;
        var stop = _stopCharacter;
        _stopCharacter = null;
        _openTables++;
        _openBraces++;
        while (true)
        {
            var nodes = ParseNodes();
            var end = Peek();
            if (end.Kind == LatexMathTokenKind.Alignment)
            {
                _ = Read();
                errors.Add(ReportError("&", end.Position, "Unexpected alignment"));
            }

            var row = CreateRow([nodes], _ => "padding:0;");
            table.Children.Add(row);
            if (IsRowSeparator(end))
            {
                _ = Read();
                ParseRowSpace(row, end, errors);
                continue;
            }

            if (end.Kind == LatexMathTokenKind.CloseBrace)
            {
                _ = Read();
                break;
            }

            if (end.Kind != LatexMathTokenKind.Alignment)
            {
                errors.Add(ReportError(token.Text, token.Position, "Unclosed group"));
                break;
            }
        }

        _openBraces--;
        _openTables--;
        _alphabet = alphabet;
        _stopCharacter = stop;
        return errors.Count == 0 ? table : MathMLNode.Element("mrow", [.. errors, table]);
    }

    // The nodes up to a character
    private List<MathMLNode> ParseUntil(string character)
    {
        var stop = _stopCharacter;
        _stopCharacter = character;
        var nodes = ParseNodes();
        _stopCharacter = stop;
        return nodes;
    }

    private MathMLNode ParseCommutativeDiagram(LatexMathToken begin, string source)
    {
        var table = MathMLNode.Element("mtable");
        table.Attributes = " displaystyle=\"true\"";
        var errors = new List<MathMLNode>();
        _openTables++;
        var row = new List<List<MathMLNode>>();
        var afterVertical = false;
        while (true)
        {
            var nodes = ParseUntil("@");
            var token = Peek();

            // The vertical arrows are under the objects, with nothing between them
            if (!afterVertical || nodes.Count > 0)
            {
                if (nodes.Count > 0 || row.Count > 0 || !token.IsCharacter('@'))
                {
                    row.Add(nodes);
                }
            }

            if (token.IsCharacter('@'))
            {
                _ = Read();
                var arrow = ParseDiagramArrow(token, out var vertical);
                if (vertical && row.Count > 0)
                {
                    row.Add([]);
                }

                row.Add([arrow]);
                afterVertical = vertical;
                continue;
            }

            if (token.Kind == LatexMathTokenKind.Alignment)
            {
                _ = Read();
                errors.Add(ReportError("&", token.Position, "Unexpected alignment"));
                continue;
            }

            if (row is not ([] or [[]]))
            {
                table.Children.Add(CreateRow(row, _ => ""));
            }

            row = [];
            afterVertical = false;
            if (IsRowSeparator(token))
            {
                _ = Read();
                continue;
            }

            if (token.IsCommand("\\end"))
            {
                _ = Read();
                var end = new StringBuilder(token.Text);
                if (ReadName(end) != "CD")
                {
                    errors.Add(ReportError(end.ToString(), token.Position, "The environments do not match"));
                }
            }
            else
            {
                errors.Add(ReportError(source, begin.Position, "\\begin without \\end"));
            }

            break;
        }

        _openTables--;
        return errors.Count == 0 ? table : MathMLNode.Element("mrow", [.. errors, table]);
    }

    private MathMLNode ParseDiagramArrow(LatexMathToken at, out bool vertical)
    {
        var kind = Peek();
        vertical = kind is { Kind: LatexMathTokenKind.Character, Text: "V" or "A" or "|" };
        if (kind is not { Kind: LatexMathTokenKind.Character, Text: ">" or "<" or "V" or "A" or "=" or "|" or "." })
        {
            return ReportError("@", at.Position, "Unsupported arrow");
        }

        _ = Read();
        switch (kind.Text)
        {
            case ".":
                return MathMLNode.Element("mrow");
            case "=":
                return MathMLNode.Token("mo", "=", MathAtomClass.Relation, " stretchy=\"true\" minsize=\"2.5em\"");
            case "|":
                return MathMLNode.Token("mo", "\u2225", attributes: " stretchy=\"true\" minsize=\"1.5em\"");
        }

        var first = ParseLabel();
        var second = ParseLabel();
        if (first is null || second is null)
        {
            return ReportError("@" + kind.Text, at.Position, "Unclosed arrow");
        }

        return kind.Text is ">" or "<"
            ? MathMLNode.Element("munderover", MathMLNode.Token("mo", kind.Text == ">" ? "\u2192" : "\u2190", MathAtomClass.Relation, " stretchy=\"true\" minsize=\"2.5em\""), second, first)
            : MathMLNode.Element("mrow", first, MathMLNode.Token("mo", kind.Text == "V" ? "\u2193" : "\u2191", attributes: " stretchy=\"true\" minsize=\"1.5em\""), second);

        MathMLNode? ParseLabel()
        {
            var nodes = ParseUntil(kind.Text);
            if (Peek() is { Kind: LatexMathTokenKind.Character } end && end.Text == kind.Text)
            {
                _ = Read();
                var style = MathMLNode.Element("mstyle", [.. nodes]);
                style.Attributes = " scriptlevel=\"1\"";
                return style;
            }

            return null;
        }
    }

    private static EnvironmentDefinition? GetEnvironment(string name) => name switch
    {
        "matrix" or "matrix*" => Matrix("", ""),
        "pmatrix" or "pmatrix*" => Matrix("(", ")"),
        "bmatrix" or "bmatrix*" => Matrix("[", "]"),
        "Bmatrix" or "Bmatrix*" => Matrix("{", "}"),
        "vmatrix" or "vmatrix*" => Matrix("|", "|"),
        "Vmatrix" or "Vmatrix*" => Matrix("\u2016", "\u2016"),
        "smallmatrix" or "smallmatrix*" => Matrix("", "", small: true),
        "psmallmatrix" or "psmallmatrix*" => Matrix("(", ")", small: true),
        "bsmallmatrix" or "bsmallmatrix*" => Matrix("[", "]", small: true),
        "Bsmallmatrix" or "Bsmallmatrix*" => Matrix("{", "}", small: true),
        "vsmallmatrix" or "vsmallmatrix*" => Matrix("|", "|", small: true),
        "Vsmallmatrix" or "Vsmallmatrix*" => Matrix("\u2016", "\u2016", small: true),
        "array" => new("", "", "", EnvironmentArgument.Columns, DisplayStyle: false, HasPosition: true),
        "darray" => new("", "", "", EnvironmentArgument.Columns, DisplayStyle: true, HasPosition: true),
        "subarray" => new("", "", "", EnvironmentArgument.Columns, DisplayStyle: false, Small: true),
        "cases" => new("{", "", "L", EnvironmentArgument.None, DisplayStyle: false),
        "dcases" => new("{", "", "L", EnvironmentArgument.None, DisplayStyle: true),
        "rcases" => new("", "}", "L", EnvironmentArgument.None, DisplayStyle: false),
        "drcases" => new("", "}", "L", EnvironmentArgument.None, DisplayStyle: true),
        "align" or "align*" or "aligned" or "split" or "flalign" or "flalign*" => new("", "", AlignedPair, EnvironmentArgument.None, DisplayStyle: true, HasPosition: name == "aligned"),
        "alignat" or "alignat*" or "alignedat" or "xalignat" or "xalignat*" or "xxalignat" => new("", "", AlignedPair, EnvironmentArgument.Count, DisplayStyle: true, HasPosition: name == "alignedat"),
        "eqnarray" or "eqnarray*" => new("", "", "rcl", EnvironmentArgument.None, DisplayStyle: true),
        "gather" or "gather*" or "gathered" or "equation" or "equation*" or "multline" or "multline*" or "multlined" or "displaymath" => new("", "", "", EnvironmentArgument.None, DisplayStyle: true, HasPosition: name is "gathered" or "multlined"),
        "math" => new("", "", "", EnvironmentArgument.None, DisplayStyle: false),
        _ => null,
    };

    private static EnvironmentDefinition Matrix(string open, string close, bool small = false) => new(open, close, "", EnvironmentArgument.Alignment, DisplayStyle: false, small);

    private enum EnvironmentArgument
    {
        None,
        Columns,
        Alignment,
        Count,
    }

    private sealed record EnvironmentDefinition(string Open, string Close, string Columns, EnvironmentArgument Argument, bool DisplayStyle, bool Small = false, bool HasPosition = false);
}
