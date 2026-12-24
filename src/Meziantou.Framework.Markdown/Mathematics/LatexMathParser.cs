using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Meziantou.Framework.Markdown.Mathematics;

/// <summary>Converts the LaTeX of a formula to MathML.</summary>
internal sealed partial class LatexMathParser
{
    // Real formulas nest a few constructs. The frames of the parser are large: with the nesting of the blocks and of the inlines,
    // the formulas must fit in a stack of 1 MB.
    private const int MaximumDepth = 64;

    private readonly string _math;
    private readonly bool _strict;
    private readonly TextSpan _span;
    private readonly bool _block;
    private readonly LatexMathTokenizer _tokenizer;
    private readonly Stack<LatexMathToken> _pending = new();
    private int _depth;
    private bool _isArgument;

    // Whether the next nodes follow an operand that is not in their list, as the second cell of an aligned pair
    private bool _followsOperand;

    // The size of the nodes, which the switches of the size change, relative to the size of the formula
    private double _size = 1;

    // The constructs that are open, which tell whether a token that ends one of them is expected
    private int _openBraces;

    private LatexMathParser(string math, bool strict, TextSpan span, bool block, LatexMacroBudget macroBudget)
    {
        _math = math;
        _macroBudget = macroBudget;
        _strict = strict;
        _span = span;
        _block = block;
        _tokenizer = new LatexMathTokenizer(math);
    }

    /// <param name="macroBudget">The macro expansions that the formulas of the document share: the formulas of a document cannot each use the whole limit.</param>
    /// <exception cref="MarkdownMathException">The LaTeX is not supported, and <paramref name="strict"/> is <see langword="true"/>.</exception>
    public static List<MathMLNode> Parse(string math, bool strict, TextSpan span, bool block, LatexMacroBudget macroBudget)
    {
        var parser = new LatexMathParser(math, strict, span, block, macroBudget);
        var nodes = parser.ParseFormula();
        nodes.AddRange(parser._expansionErrors);
        return nodes;
    }

    /// <summary>Every construct that is not supported goes through this method: it is what strict mode throws for.</summary>
    private MathMLNode ReportError(string source, int position, string reason)
    {
        if (_strict)
        {
            var before = _math.AsSpan(0, position);
            var line = before.Count('\n') + 1;
            var column = position - (before.LastIndexOf('\n') + 1) + 1;
            throw new MarkdownMathException(string.Create(CultureInfo.InvariantCulture, $"{reason}: '{source}' at line {line}, column {column} of the formula"), _math, position, _span);
        }

        return MathMLNode.Element("merror", MathMLNode.Token("mtext", source));
    }

    private LatexMathToken PeekNonSpace()
    {
        SkipSpaces();
        return Peek();
    }

    private void SkipSpaces()
    {
        while (Peek().Kind == LatexMathTokenKind.Space)
        {
            _ = Read();
        }
    }

    // The nodes up to the end of the formula or to a token that ends a construct that is open
    private List<MathMLNode> ParseNodes()
    {
        var nodes = new List<MathMLNode>();
        List<MathMLNode>? numerator = null;
        MathMLNode? fraction = null;
        Segments? segments = null;
        var followsOperand = _followsOperand;
        _followsOperand = false;
        var size = _size;
        while (true)
        {
            var token = PeekNonSpace();
            if (IsEnd(token))
            {
                break;
            }

            if (token.Kind == LatexMathTokenKind.CloseBrace)
            {
                _ = Read();
                nodes.Add(ReportError("}", token.Position, "Unexpected closing brace"));
                continue;
            }

            if (IsInfixFraction(token))
            {
                _ = Read();
                if (numerator is not null)
                {
                    nodes.Add(ReportError(token.Text, token.Position, "Ambiguous fraction"));
                    continue;
                }

                segments?.Restart(nodes);
                fraction = CreateInfixFraction(token);
                numerator = nodes;
                nodes = [];
                followsOperand = false;
                continue;
            }

            if (token.Kind == LatexMathTokenKind.Command && GetAlphabetSwitch(token.Text) is var alphabet and not LatexMathAlphabet.None)
            {
                _ = Read();
                _alphabet = alphabet;
                continue;
            }

            if (token.Kind == LatexMathTokenKind.Command && TryParseDefinition(token, out var error))
            {
                if (error is not null)
                {
                    nodes.Add(error);
                }

                continue;
            }

            if (token.Kind == LatexMathTokenKind.Command && ParseSwitch(token, nodes, size, ref segments))
            {
                continue;
            }

            AddNode(nodes, ParseScripts(), followsOperand);
        }

        segments?.Close(nodes);
        _size = size;
        if (numerator is null || fraction is null)
        {
            return nodes;
        }

        // The fraction of an error has no delimiters and is after the error
        var target = fraction.Name == "mfrac" ? fraction : fraction.Children.First(child => child.Name == "mfrac");
        target.Children.Add(MathMLNode.Row(numerator));
        target.Children.Add(MathMLNode.Row(nodes));
        return [fraction];
    }

    // The outer size is the one of the element around the nodes, which an attribute is relative to
    private bool ParseSwitch(LatexMathToken token, List<MathMLNode> nodes, double outerSize, ref Segments? segments)
    {
        if (GetStyle(token.Text) is { } style)
        {
            _ = Read();
            (segments ??= new()).SetStyle(nodes, style);
            return true;
        }

        if (GetSize(token.Text) is { } size)
        {
            _ = Read();
            _size = size;
            (segments ??= new()).SetSize(nodes, LatexMathLength.Format(size / outerSize));
            return true;
        }

        if (token.Text == "\\color")
        {
            _ = Read();
            if (ReadColor() is { } color)
            {
                (segments ??= new()).SetColor(nodes, color);
            }
            else
            {
                nodes.Add(ReportColor(token));
            }

            return true;
        }

        return false;
    }

    private bool IsEnd(LatexMathToken token) => token.Kind switch
    {
        LatexMathTokenKind.End => true,
        LatexMathTokenKind.CloseBrace => _openBraces > 0,
        LatexMathTokenKind.Command => token.Text switch
        {
            "\\endgroup" => _openGroups > 0,
            "\\right" or "\\middle" => _openFences > 0,
            "\\end" => _openTables > 0,
            _ => IsRowSeparator(token) && (_openTables > 0 || _depth == 0),
        },
        LatexMathTokenKind.Alignment => _openTables > 0,
        LatexMathTokenKind.Character => (_openTextMath > 0 && token.Text == "$") || token.Text == _stopCharacter,
        _ => false,
    };

    private static bool IsInfixFraction(LatexMathToken token) => token is { Kind: LatexMathTokenKind.Command, Text: "\\over" or "\\atop" or "\\above" or "\\choose" or "\\brace" or "\\brack" or "\\overwithdelims" or "\\atopwithdelims" or "\\abovewithdelims" };

    // A fraction whose numerator and denominator are added once they are read
    private MathMLNode CreateInfixFraction(LatexMathToken token)
    {
        var fraction = MathMLNode.Element("mfrac");
        var (open, close) = token.Text switch
        {
            "\\choose" => ("(", ")"),
            "\\brace" => ("{", "}"),
            "\\brack" => ("[", "]"),
            _ => ("", ""),
        };
        if (token.Text.EndsWith("withdelims", StringComparison.Ordinal) && (!ReadDelimiterArgument(out open) || !ReadDelimiterArgument(out close)))
        {
            return MathMLNode.Element("mrow", ReportError(token.Text, token.Position, "Missing delimiter"), fraction);
        }

        if (token.Text is "\\above" or "\\abovewithdelims")
        {
            if (ReadLength() is not { } thickness)
            {
                return MathMLNode.Element("mrow", ReportLength(token), fraction);
            }

            fraction.Attributes = " linethickness=\"" + thickness + "\"";
        }
        else if (token.Text is not ("\\over" or "\\overwithdelims"))
        {
            fraction.Attributes = " linethickness=\"0\"";
        }

        return open.Length == 0 && close.Length == 0 ? fraction : Fence(open, fraction, close);
    }

    private static MathMLNode Fence(string open, MathMLNode content, string close) => MathMLNode.Element(
        "mrow",
        MathMLNode.Token("mo", open, MathAtomClass.Open, " form=\"prefix\""),
        content,
        MathMLNode.Token("mo", close, MathAtomClass.Close, " form=\"postfix\""));

    // A binary operator that follows no operand is a sign. A browser reads the first child of its parent as a sign, and the other
    // ones as binary operators: the form is written when the position is not enough.
    private static void AddNode(List<MathMLNode> nodes, MathMLNode node, bool followsOperand = false)
    {
        if (node is { Name: "mo", Class: MathAtomClass.Binary })
        {
            var previousAtom = FindLastAtom(nodes, nodes.Count);
            if (previousAtom is null ? nodes.Count > 0 && !followsOperand : previousAtom.Class is MathAtomClass.Binary or MathAtomClass.Relation or MathAtomClass.Open or MathAtomClass.Punctuation or MathAtomClass.Operator)
            {
                node.Attributes += " form=\"prefix\"";
                node.Class = MathAtomClass.Ordinary;
            }
            else if (previousAtom is null && followsOperand)
            {
                node.Attributes += " form=\"infix\"";
            }
        }

        // TeX has a thin space between a function and an operand, on both sides
        if (nodes is [.., var previous] && ((previous.IsFunction && node.Class is (MathAtomClass.Ordinary or MathAtomClass.Operator)) || (node.IsFunction && previous.Class is (MathAtomClass.Ordinary or MathAtomClass.Close))))
        {
            nodes.Add(Space("0.1667em"));
        }

        nodes.Add(node);
    }

    // The last of the first nodes that is not a space, which does not tell how the operator after it is read. The class of a part
    // with a style is the one of its last node: when it is a space, the atom can be before it, in the part.
    private static MathMLNode? FindLastAtom(List<MathMLNode> nodes, int count)
    {
        for (var i = count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            var isStyle = node.Name == "mstyle";
            if (node.Class != MathAtomClass.Space || (!isStyle && node.Children.Count > 0))
            {
                return node;
            }

            if (isStyle && FindLastAtom(node.Children, node.Children.Count) is { } atom)
            {
                return atom;
            }
        }

        return null;
    }

    // An atom with its scripts
    private MathMLNode ParseScripts()
    {
        var first = Peek();
        var node = first.Kind is LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || first.IsCharacter('\'') || IsScriptCharacter(first, SuperscriptCharacters) || IsScriptCharacter(first, SubscriptCharacters) ? MathMLNode.Element("mrow") : ParseAtom();
        MathMLNode? subscript = null;
        List<MathMLNode>? superscript = null;
        var hasSuperscript = false;
        while (true)
        {
            var token = PeekNonSpace();
            if (token.IsCharacter('\'') && !hasSuperscript)
            {
                (superscript ??= []).Add(ParsePrimes());
            }
            else if (token.Kind == LatexMathTokenKind.Superscript && !hasSuperscript)
            {
                _ = Read();
                hasSuperscript = true;
                (superscript ??= []).Add(ParseArgument(token));
            }
            else if (token.Kind == LatexMathTokenKind.Subscript && subscript is null)
            {
                _ = Read();
                subscript = ParseArgument(token);
            }
            else if (IsScriptCharacter(token, SuperscriptCharacters) && !hasSuperscript)
            {
                hasSuperscript = true;
                (superscript ??= []).Add(ParseScriptCharacters(SuperscriptCharacters, SuperscriptValues));
            }
            else if (IsScriptCharacter(token, SubscriptCharacters) && subscript is null)
            {
                subscript = ParseScriptCharacters(SubscriptCharacters, SubscriptValues);
            }
            else if (token.IsCommand("\\limits") || token.IsCommand("\\nolimits"))
            {
                _ = Read();
                if (node.Class != MathAtomClass.Operator)
                {
                    node = MathMLNode.Element("mrow", node, ReportError(token.Text, token.Position, "Limits without an operator"));
                    break;
                }

                node.HasLimits = token.Text == "\\limits";
                if (node is { Name: "mo", HasLimits: true } && !node.Attributes.Contains(" movablelimits=\"false\"", StringComparison.Ordinal))
                {
                    node.Attributes = node.Attributes.Replace(" movablelimits=\"true\"", "", StringComparison.Ordinal) + " movablelimits=\"false\"";
                }
            }
            else if (token.Kind is LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || token.IsCharacter('\'') || IsScriptCharacter(token, SuperscriptCharacters) || IsScriptCharacter(token, SubscriptCharacters))
            {
                _ = Read();
                var error = ReportError(token.Text, token.Position, token.Kind == LatexMathTokenKind.Subscript || IsScriptCharacter(token, SubscriptCharacters) ? "Double subscript" : "Double superscript");
                var result = MathMLNode.Element("mrow", AttachScripts(node, subscript, superscript), error);
                result.Class = node.Class;
                return result;
            }
            else
            {
                break;
            }
        }

        return AttachScripts(node, subscript, superscript);
    }

    private static MathMLNode AttachScripts(MathMLNode node, MathMLNode? subscript, List<MathMLNode>? superscript)
    {
        MathMLNode result;
        switch (subscript, superscript)
        {
            case (null, null):
                return node;
            case (not null, null):
                result = MathMLNode.Element(node.HasLimits ? "munder" : "msub", node, subscript);
                break;
            case (null, not null):
                result = MathMLNode.Element(node.HasLimits ? "mover" : "msup", node, MathMLNode.Row(superscript));
                break;
            default:
                result = MathMLNode.Element(node.HasLimits ? "munderover" : "msubsup", node, subscript, MathMLNode.Row(superscript));
                break;
        }

        result.Class = node.Class;
        result.IsFunction = node.IsFunction;
        return result;
    }

    private MathMLNode ParsePrimes()
    {
        var count = 0;
        while (Peek().IsCharacter('\''))
        {
            _ = Read();
            count++;
        }

        return MathMLNode.Token("mo", count switch { 2 => "\u2033", 3 => "\u2034", 4 => "\u2057", _ => new string('\u2032', count) }, attributes: " lspace=\"0\" rspace=\"0\"");
    }

    // The argument of a command or of a script: a group or an atom without scripts. A number is its first digit, as in TeX.
    private MathMLNode ParseArgument(LatexMathToken owner)
    {
        var token = PeekNonSpace();
        if (token.Kind is LatexMathTokenKind.End or LatexMathTokenKind.CloseBrace or LatexMathTokenKind.Alignment or LatexMathTokenKind.Superscript or LatexMathTokenKind.Subscript || IsInfixFraction(token) || IsEnd(token))
        {
            return ReportError(owner.Text, owner.Position, "Missing argument");
        }

        if (token.Kind == LatexMathTokenKind.Character && char.IsAsciiDigit(token.Text[0]))
        {
            _ = Read();
            return ApplyAlphabet(MathMLNode.Token("mn", token.Text));
        }

        // The braces of an argument are not a group: {=} is still a relation
        _isArgument = token.Kind == LatexMathTokenKind.OpenBrace;
        var node = ParseAtom();
        _isArgument = false;
        return token.Kind == LatexMathTokenKind.OpenBrace && node is { Name: "mrow", Class: MathAtomClass.Ordinary, Children: [var child] } ? child : node;
    }

    private MathMLNode ParseAtom()
    {
        if (IsNestedTooDeeply)
        {
            return ReportRemaining();
        }

        _depth++;
        try
        {
            var token = Read();
            return token.Kind switch
            {
                LatexMathTokenKind.OpenBrace => ParseGroup(token),
                LatexMathTokenKind.Command => ParseCommand(token),
                LatexMathTokenKind.Character => ParseCharacter(token),
                _ => ReportError(token.Text, token.Position, "Unexpected character"),
            };
        }
        finally
        {
            _depth--;
        }
    }

    // The formula can be in many blocks and inlines, or the stack of the thread can be small
    private bool IsNestedTooDeeply => _depth >= MaximumDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack();

    // Nothing is read after the error: the rest of the formula is in it
    private MathMLNode ReportRemaining()
    {
        var token = Peek();
        var source = _math[token.Position..];
        var error = ReportError(source, token.Position, "The formula is nested too deeply");
        _pending.Clear();
        _tokenizer.Position = _math.Length;
        return error;
    }

    private MathMLNode ParseGroup(LatexMathToken open)
    {
        var isArgument = _isArgument;
        _isArgument = false;
        var alphabet = _alphabet;
        var stop = _stopCharacter;
        var changes = _macroChanges.Count;
        _stopCharacter = null;
        _openBraces++;
        var nodes = ParseNodes();
        _openBraces--;
        RestoreMacros(changes);
        _stopCharacter = stop;
        _alphabet = alphabet;
        if (Peek().Kind == LatexMathTokenKind.CloseBrace)
        {
            _ = Read();
        }
        else
        {
            nodes.Add(ReportError("{", open.Position, "Unclosed group"));
        }

        // A group is an ordinary atom, whatever its content: an operator alone has no space around it
        if (!isArgument && nodes is [{ Name: "mo", Class: not MathAtomClass.Ordinary } symbol] && !symbol.Attributes.Contains("space=", StringComparison.Ordinal))
        {
            return new MathMLNode("mrow") { Children = [MathMLNode.Token("mo", symbol.Text ?? "", symbol.Class, symbol.Attributes + " lspace=\"0\" rspace=\"0\"")] };
        }

        return nodes is [{ Class: MathAtomClass.Ordinary } node] ? node : new MathMLNode("mrow") { Children = nodes };
    }

    private MathMLNode ParseCharacter(LatexMathToken token)
    {
        if (char.IsAsciiDigit(token.Text[0]))
        {
            return ParseNumber(token);
        }

        if (LatexMathSymbols.TryCreateCharacter(token.Text, out var node))
        {
            return ApplyAlphabet(node);
        }

        var rune = Rune.GetRuneAt(token.Text, 0);
        return ApplyAlphabet(MathMLNode.Token(Rune.IsLetter(rune) ? "mi" : Rune.IsDigit(rune) ? "mn" : "mtext", token.Text));
    }

    // A decimal separator is part of the number only before a digit
    private MathMLNode ParseNumber(LatexMathToken token)
    {
        var builder = new StringBuilder(token.Text);
        while (true)
        {
            var next = Peek();
            if (next.Kind != LatexMathTokenKind.Character)
            {
                break;
            }

            if (char.IsAsciiDigit(next.Text[0]))
            {
                builder.Append(Read().Text);
                continue;
            }

            if (next.IsCharacter('.'))
            {
                var dot = Read();
                var isDecimal = Peek() is { Kind: LatexMathTokenKind.Character } digit && char.IsAsciiDigit(digit.Text[0]);
                if (isDecimal)
                {
                    builder.Append('.');
                    continue;
                }

                _pending.Push(dot);
            }

            break;
        }

        return ApplyAlphabet(MathMLNode.Token("mn", builder.ToString()));
    }

    private MathMLNode ParseCommand(LatexMathToken token)
    {
        if (LatexMathSymbols.TryCreateCommand(token.Text, out var symbol))
        {
            return ApplyAlphabet(symbol);
        }

        return token.Text switch
        {
            "\\frac" => ParseFraction(token),
            "\\dfrac" => Style(ParseFraction(token), displayStyle: true),
            "\\tfrac" => Style(ParseFraction(token), displayStyle: false),
            "\\binom" => ParseBinomial(token),
            "\\dbinom" => Style(ParseBinomial(token), displayStyle: true),
            "\\tbinom" => Style(ParseBinomial(token), displayStyle: false),
            "\\sqrt" => ParseRoot(token),
            _ => ParseFunction(token) ?? ParseLayout(token) ?? ReportError(token.Text, token.Position, "Unsupported command"),
        };
    }

    private MathMLNode ParseFraction(LatexMathToken token)
    {
        var numerator = ParseArgument(token);
        return MathMLNode.Element("mfrac", numerator, ParseArgument(token));
    }

    private MathMLNode ParseBinomial(LatexMathToken token)
    {
        var fraction = ParseFraction(token);
        fraction.Attributes = " linethickness=\"0\"";
        return Fence("(", fraction, ")");
    }

    private static MathMLNode Style(MathMLNode node, bool displayStyle)
    {
        var style = MathMLNode.Element("mstyle", node);
        style.Attributes = displayStyle ? " displaystyle=\"true\" scriptlevel=\"0\"" : " displaystyle=\"false\" scriptlevel=\"0\"";
        return style;
    }

    private MathMLNode ParseRoot(LatexMathToken token)
    {
        if (!PeekNonSpace().IsCharacter('['))
        {
            return MathMLNode.Element("msqrt", ParseArgument(token));
        }

        var index = ParseOptionalArgument(token);
        return MathMLNode.Element("mroot", ParseArgument(token), index);
    }

    // [...], whose ] ends the argument only outside of the braces
    private MathMLNode ParseOptionalArgument(LatexMathToken owner)
    {
        _ = Read();
        var alphabet = _alphabet;
        var nodes = ParseUntil("]");
        _alphabet = alphabet;
        if (Peek().IsCharacter(']'))
        {
            _ = Read();
        }
        else
        {
            nodes.Add(ReportError(owner.Text, owner.Position, "Unclosed optional argument"));
        }

        return MathMLNode.Row(nodes);
    }
}
