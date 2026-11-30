namespace Meziantou.Framework.Markdown.Mathematics;

internal sealed partial class LatexMathParser
{
    private const int MaximumExpansions = 1000;

    // The characters of the tokens that the macros expand to: the size of the output depends on them. Macros that double their
    // argument are exponential, even with few expansions.
    private const int MaximumExpandedLength = 65_536;

    private readonly Stack<(string Name, Macro? Previous)> _macroChanges = new();

    // The errors of the expansions, which are at the end of the formula
    private readonly List<MathMLNode> _expansionErrors = [];
    private Dictionary<string, Macro>? _macros;
    private bool _noExpand;
    private int _expansions;
    private int _expandedLength;

    private LatexMathToken Read()
    {
        _ = Peek();
        return _pending.Pop();
    }

    private LatexMathToken Peek()
    {
        while (true)
        {
            if (!_pending.TryPeek(out var token))
            {
                token = _tokenizer.Read();
                _pending.Push(token);
            }

            if (_macros is null || _noExpand || token.Kind != LatexMathTokenKind.Command || token.IsPrimitive || !_macros.TryGetValue(token.Text, out var macro))
            {
                return token;
            }

            _ = _pending.Pop();
            Expand(token, macro);
        }
    }

    private LatexMathToken ReadUnexpanded()
    {
        _noExpand = true;
        var token = Read();
        _noExpand = false;
        return token;
    }

    private LatexMathToken PeekUnexpanded(bool skipSpaces = true)
    {
        _noExpand = true;
        var token = skipSpaces ? PeekNonSpace() : Peek();
        _noExpand = false;
        return token;
    }

    private void Expand(LatexMathToken call, Macro macro)
    {
        var arguments = new List<LatexMathToken>[macro.ParameterCount];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (i == 0 && macro.Default is not null)
            {
                arguments[0] = PeekUnexpanded().IsCharacter('[') ? ReadBrackets(call) : macro.Default;
                continue;
            }

            arguments[i] = ReadMacroArgument(call);
        }

        var tokens = new List<LatexMathToken>();
        var length = 0;
        for (var i = 0; i < macro.Body.Count && length <= MaximumExpandedLength; i++)
        {
            var token = macro.Body[i];
            if (token.Kind != LatexMathTokenKind.Parameter || i + 1 >= macro.Body.Count)
            {
                tokens.Add(token with { Position = call.Position });
                length += token.Text.Length;
                continue;
            }

            // # and a digit, or ## for the # of a macro that the body defines
            i++;
            if (macro.Body[i].Kind == LatexMathTokenKind.Parameter)
            {
                tokens.Add(token with { Position = call.Position });
                length++;
                continue;
            }

            foreach (var argument in arguments[macro.Body[i].Text[0] - '1'])
            {
                tokens.Add(argument);
                length += argument.Text.Length;
                if (length > MaximumExpandedLength)
                {
                    break;
                }
            }
        }

        _expansions++;
        _expandedLength += length;
        if (_expansions > MaximumExpansions || _expandedLength > MaximumExpandedLength)
        {
            _expansionErrors.Add(ReportError(_math[call.Position..], call.Position, "Too many macro expansions"));
            _pending.Clear();
            _tokenizer.Position = _math.Length;
            _macros = null;
            return;
        }

        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            _pending.Push(tokens[i]);
        }
    }

    // A group without its braces, or a token
    private List<LatexMathToken> ReadMacroArgument(LatexMathToken owner)
    {
        var token = PeekUnexpanded();
        if (token.Kind is LatexMathTokenKind.End or LatexMathTokenKind.CloseBrace)
        {
            _expansionErrors.Add(ReportError(owner.Text, owner.Position, "Missing argument"));
            return [];
        }

        _ = ReadUnexpanded();
        if (token.Kind != LatexMathTokenKind.OpenBrace)
        {
            return [token];
        }

        var tokens = new List<LatexMathToken>();
        var depth = 1;
        while (true)
        {
            token = PeekUnexpanded(skipSpaces: false);
            if (token.Kind == LatexMathTokenKind.End)
            {
                _expansionErrors.Add(ReportError(owner.Text, owner.Position, "Unclosed argument"));
                return tokens;
            }

            _ = ReadUnexpanded();
            depth += token.Kind switch { LatexMathTokenKind.OpenBrace => 1, LatexMathTokenKind.CloseBrace => -1, _ => 0 };
            if (depth == 0)
            {
                return tokens;
            }

            tokens.Add(token);
        }
    }

    private List<LatexMathToken> ReadBrackets(LatexMathToken owner)
    {
        _ = ReadUnexpanded();
        var tokens = new List<LatexMathToken>();
        var depth = 0;
        while (true)
        {
            var token = PeekUnexpanded(skipSpaces: false);
            if (token.Kind == LatexMathTokenKind.End || (token.Kind == LatexMathTokenKind.CloseBrace && depth == 0))
            {
                _expansionErrors.Add(ReportError(owner.Text, owner.Position, "Unclosed optional argument"));
                return tokens;
            }

            _ = ReadUnexpanded();
            if (depth == 0 && token.IsCharacter(']'))
            {
                return tokens;
            }

            depth += token.Kind switch { LatexMathTokenKind.OpenBrace => 1, LatexMathTokenKind.CloseBrace => -1, _ => 0 };
            tokens.Add(token);
        }
    }

    /// <summary>Reads the definition of a macro.</summary>
    /// <returns><see langword="false"/> when the token does not define a macro; otherwise, <paramref name="error"/> is the error of the definition.</returns>
    private bool TryParseDefinition(LatexMathToken token, out MathMLNode? error)
    {
        error = null;
        switch (token.Text)
        {
            case "\\newcommand" or "\\renewcommand" or "\\providecommand":
                _ = Read();
                error = ParseNewCommand(token);
                return true;
            case "\\def":
                _ = Read();
                error = ParseDefinition(token);
                return true;
            case "\\let":
                _ = Read();
                error = ParseLet(token);
                return true;
            case "\\DeclareMathOperator":
                _ = Read();
                error = ParseOperatorDefinition(token);
                return true;
            default:
                return false;
        }
    }

    private MathMLNode ReportDefinition(LatexMathToken token) => ReportError(token.Text, token.Position, "Invalid definition");

    // The name of a macro, with or without braces
    private string? ReadMacroName()
    {
        var token = PeekUnexpanded();
        var hasBrace = token.Kind == LatexMathTokenKind.OpenBrace;
        if (hasBrace)
        {
            _ = ReadUnexpanded();
            token = PeekUnexpanded();
        }

        if (token.Kind != LatexMathTokenKind.Command)
        {
            return null;
        }

        _ = ReadUnexpanded();
        if (hasBrace)
        {
            if (PeekUnexpanded().Kind != LatexMathTokenKind.CloseBrace)
            {
                return null;
            }

            _ = ReadUnexpanded();
        }

        return token.Text;
    }

    private MathMLNode? ParseNewCommand(LatexMathToken token)
    {
        if (PeekUnexpanded().IsCharacter('*'))
        {
            _ = ReadUnexpanded();
        }

        if (ReadMacroName() is not { } name)
        {
            return ReportDefinition(token);
        }

        var count = 0;
        List<LatexMathToken>? defaultValue = null;
        if (PeekUnexpanded().IsCharacter('['))
        {
            if (ReadBrackets(token) is not [{ Kind: LatexMathTokenKind.Character, Text: [>= '0' and <= '9' and var digit] }])
            {
                return ReportDefinition(token);
            }

            count = digit - '0';
            if (count > 0 && PeekUnexpanded().IsCharacter('['))
            {
                defaultValue = ReadBrackets(token);
            }
        }

        var body = ReadBody(count);
        if (body is null)
        {
            return ReportDefinition(token);
        }

        if (token.Text != "\\providecommand" || (_macros?.ContainsKey(name) is not true && !LatexMathSymbols.TryCreateCommand(name, out _)))
        {
            Define(name, new(count, body, defaultValue));
        }

        return null;
    }

    private MathMLNode? ParseDefinition(LatexMathToken token)
    {
        if (PeekUnexpanded().Kind != LatexMathTokenKind.Command || ReadMacroName() is not { } name)
        {
            return ReportDefinition(token);
        }

        var count = 0;
        while (PeekUnexpanded().Kind == LatexMathTokenKind.Parameter)
        {
            _ = ReadUnexpanded();
            if (count == 9 || !PeekUnexpanded(skipSpaces: false).IsCharacter((char)('1' + count)))
            {
                return ReportDefinition(token);
            }

            _ = ReadUnexpanded();
            count++;
        }

        if (ReadBody(count) is not { } body)
        {
            return ReportDefinition(token);
        }

        Define(name, new(count, body, Default: null));
        return null;
    }

    private MathMLNode? ParseLet(LatexMathToken token)
    {
        if (PeekUnexpanded().Kind != LatexMathTokenKind.Command || ReadMacroName() is not { } name)
        {
            return ReportDefinition(token);
        }

        if (PeekUnexpanded().IsCharacter('='))
        {
            _ = ReadUnexpanded();
        }

        var value = PeekUnexpanded();
        if (value.Kind is not (LatexMathTokenKind.Command or LatexMathTokenKind.Character))
        {
            return ReportDefinition(token);
        }

        // The current meaning of the value: it does not change when the value is defined again
        _ = ReadUnexpanded();
        Define(name, _macros?.GetValueOrDefault(value.Text) is { } macro && value is { Kind: LatexMathTokenKind.Command, IsPrimitive: false } ? macro : new(0, [value with { IsPrimitive = true }], Default: null));
        return null;
    }

    private MathMLNode? ParseOperatorDefinition(LatexMathToken token)
    {
        var hasLimits = PeekUnexpanded().IsCharacter('*');
        if (hasLimits)
        {
            _ = ReadUnexpanded();
        }

        if (ReadMacroName() is not { } name || ReadBody(0) is not { } body)
        {
            return ReportDefinition(token);
        }

        Define(name, new(0, [new(LatexMathTokenKind.Command, hasLimits ? "\\operatornamewithlimits" : "\\operatorname", 0, IsPrimitive: true), new(LatexMathTokenKind.OpenBrace, "{", 0), .. body, new(LatexMathTokenKind.CloseBrace, "}", 0)], Default: null));
        return null;
    }

    private List<LatexMathToken>? ReadBody(int parameterCount)
    {
        if (PeekUnexpanded().Kind != LatexMathTokenKind.OpenBrace)
        {
            return null;
        }

        var errors = _expansionErrors.Count;
        var body = ReadMacroArgument(PeekUnexpanded());
        if (_expansionErrors.Count > errors)
        {
            return body;
        }

        for (var i = 0; i < body.Count; i++)
        {
            if (body[i].Kind != LatexMathTokenKind.Parameter)
            {
                continue;
            }

            i++;
            if (i >= body.Count || !(body[i].Kind == LatexMathTokenKind.Parameter || (body[i] is { Kind: LatexMathTokenKind.Character, Text: [>= '1' and <= '9' and var digit] } && digit - '0' <= parameterCount)))
            {
                return null;
            }
        }

        return body;
    }

    private void Define(string name, Macro macro)
    {
        _macros ??= new Dictionary<string, Macro>(StringComparer.Ordinal);
        _macroChanges.Push((name, _macros.GetValueOrDefault(name)));
        _macros[name] = macro;
    }

    // The definitions of a group end with it
    private void RestoreMacros(int changes)
    {
        while (_macroChanges.Count > changes)
        {
            var (name, previous) = _macroChanges.Pop();
            if (_macros is null)
            {
                continue;
            }

            if (previous is null)
            {
                _ = _macros.Remove(name);
            }
            else
            {
                _macros[name] = previous;
            }
        }
    }

    private sealed record Macro(int ParameterCount, List<LatexMathToken> Body, List<LatexMathToken>? Default);
}
