using System.Text;
using System.Xml;

namespace Meziantou.Framework.Markdown.Mathematics;

internal sealed partial class LatexMathParser
{
    private const string SuperscriptCharacters = "\u2070\u00B9\u00B2\u00B3\u2074\u2075\u2076\u2077\u2078\u2079\u207A\u207B\u207C\u207D\u207E\u2071\u207F";
    private const string SuperscriptValues = "0123456789+-=()in";
    private const string SubscriptCharacters = "\u2080\u2081\u2082\u2083\u2084\u2085\u2086\u2087\u2088\u2089\u208A\u208B\u208C\u208D\u208E\u2090\u2091\u2095\u1D62\u2C7C\u2096\u2097\u2098\u2099\u2092\u209A\u1D63\u209B\u209C\u1D64\u1D65\u2093";
    private const string SubscriptValues = "0123456789+-=()aehijklmnoprstuvx";

    private int _openGroups;

    private static bool IsScriptCharacter(LatexMathToken token, string characters) => token is { Kind: LatexMathTokenKind.Character, Text.Length: 1 } && characters.Contains(token.Text, StringComparison.Ordinal);

    // The superscript and subscript characters of Unicode are the scripts of the characters they stand for
    private MathMLNode ParseScriptCharacters(string characters, string values)
    {
        var nodes = new List<MathMLNode>();
        while (IsScriptCharacter(Peek(), characters))
        {
            var token = Read();
            var value = values[characters.IndexOf(token.Text, StringComparison.Ordinal)].ToString();
            nodes.Add(char.IsAsciiDigit(value[0]) ? ApplyAlphabet(MathMLNode.Token("mn", value)) : ParseCharacter(token with { Text = value }));
        }

        return MathMLNode.Row(nodes);
    }

    private static MathMLNode Space(string width)
    {
        var space = new MathMLNode("mspace", MathAtomClass.Space) { Attributes = " width=\"" + width + "\"" };
        return space;
    }

    private static string? GetSpace(string command) => command switch
    {
        "\\," or "\\thinspace" => "0.1667em",
        "\\:" or "\\>" or "\\medspace" => "0.2222em",
        "\\;" or "\\thickspace" => "0.2778em",
        "\\!" or "\\negthinspace" => "-0.1667em",
        "\\negmedspace" => "-0.2222em",
        "\\negthickspace" => "-0.2778em",
        "\\enspace" => "0.5em",
        "\\quad" => "1em",
        "\\qquad" => "2em",
        _ => null,
    };

    // The commands of a space whose length is an argument
    private static bool IsSpaceCommand(string command) => command is "\\kern" or "\\mkern" or "\\hskip" or "\\mskip" or "\\hspace" or "\\mspace";

    // The size, in em of the size of the formula: it does not depend on the size around the switch
    private static double? GetSize(string command) => command switch
    {
        "\\tiny" or "\\Tiny" => 0.5,
        "\\sixptsize" => 0.6,
        "\\scriptsize" => 0.7,
        "\\footnotesize" => 0.8,
        "\\small" or "\\Small" => 0.9,
        "\\normalsize" => 1,
        "\\large" => 1.2,
        "\\Large" => 1.44,
        "\\LARGE" => 1.728,
        "\\huge" => 2.074,
        "\\Huge" => 2.488,
        _ => null,
    };

    private static string? GetStyle(string command) => command switch
    {
        "\\displaystyle" => " displaystyle=\"true\" scriptlevel=\"0\"",
        "\\textstyle" => " displaystyle=\"false\" scriptlevel=\"0\"",
        "\\scriptstyle" => " displaystyle=\"false\" scriptlevel=\"1\"",
        "\\scriptscriptstyle" => " displaystyle=\"false\" scriptlevel=\"2\"",
        _ => null,
    };

    // The number of arguments of the commands that are known and not supported: they are not read as math
    private static int GetRejectedArgumentCount(string command) => command switch
    {
        "\\url" or "\\includegraphics" or "\\label" or "\\ref" or "\\eqref" or "\\require" or "\\setOptions" or "\\ce" or "\\pu" or "\\cline" => 1,
        "\\href" or "\\htmlClass" or "\\htmlId" or "\\htmlStyle" or "\\htmlData" or "\\class" or "\\cssId" or "\\style" or "\\data" or "\\enclose" or "\\bbox" or "\\texttip" or "\\mathtip" => 2,
        "\\multicolumn" => 3,
        _ => 0,
    };

    private MathMLNode ParseRejected(LatexMathToken token, int count)
    {
        var source = new StringBuilder(token.Text);
        if (Peek().IsCharacter('['))
        {
            source.Append('[').Append(ReadRawOptionalArgument()).Append(']');
        }

        for (var i = 0; i < count && PeekNonSpace().Kind == LatexMathTokenKind.OpenBrace; i++)
        {
            source.Append('{').Append(ReadRawArgument()).Append('}');
        }

        return ReportError(source.ToString(), token.Position, "Unsupported command");
    }

    private MathMLNode? ParseLayout(LatexMathToken token)
    {
        if (GetSpace(token.Text) is { } width)
        {
            return Space(width);
        }

        if (GetRejectedArgumentCount(token.Text) is var count and > 0)
        {
            return ParseRejected(token, count);
        }

        if (IsSpaceCommand(token.Text))
        {
            return ParseSpace(token);
        }

        return token.Text switch
        {
            "\\relax" or "\\allowbreak" or "\\nobreak" or "\\notag" or "\\nonumber" => new MathMLNode("mrow", MathAtomClass.Space),
            "\\phantom" => MathMLNode.Element("mphantom", ParseArgument(token)),
            "\\hphantom" => Pad(MathMLNode.Element("mphantom", ParseArgument(token)), " height=\"0\" depth=\"0\""),
            "\\vphantom" => Pad(MathMLNode.Element("mphantom", ParseArgument(token)), " width=\"0\""),
            "\\mathstrut" or "\\strut" => Pad(MathMLNode.Element("mphantom", MathMLNode.Token("mo", "(", attributes: " stretchy=\"false\"")), " width=\"0\""),
            "\\smash" => ParseSmash(token),
            "\\mathllap" => Overlap(ParseArgument(token), "transform:translateX(-100%);"),
            "\\mathrlap" => Pad(ParseArgument(token), " width=\"0\""),
            "\\mathclap" => Overlap(ParseArgument(token), "transform:translateX(-50%);"),
            "\\llap" => Overlap(ParseText(token, LatexMathAlphabet.None), "transform:translateX(-100%);"),
            "\\rlap" => Pad(ParseText(token, LatexMathAlphabet.None), " width=\"0\""),
            "\\clap" => Overlap(ParseText(token, LatexMathAlphabet.None), "transform:translateX(-50%);"),
            "\\raisebox" or "\\raise" or "\\lower" => ParseRaise(token),
            "\\cramped" => MathMLNode.Element("mrow", ParseArgument(token)),
            "\\ketbra" => ParseKetBra(token, stretchy: false),
            "\\Ketbra" => ParseKetBra(token, stretchy: true),
            "\\vcenter" => MathMLNode.Element("mrow", ParseArgument(token)),
            "\\rule" => ParseRule(token),
            "\\boxed" => Styled(ParseArgument(token), "border:0.06em solid;padding:0.3em;"),
            "\\fbox" => Styled(ParseText(token, LatexMathAlphabet.None), "border:0.06em solid;padding:0.3em;"),
            "\\cancel" => Styled(ParseArgument(token), "background:linear-gradient(to top left,transparent 47%,currentcolor 47%,currentcolor 53%,transparent 53%);"),
            "\\bcancel" => Styled(ParseArgument(token), "background:linear-gradient(to top right,transparent 47%,currentcolor 47%,currentcolor 53%,transparent 53%);"),
            "\\xcancel" => Styled(Styled(ParseArgument(token), "background:linear-gradient(to top left,transparent 47%,currentcolor 47%,currentcolor 53%,transparent 53%);"), "background:linear-gradient(to top right,transparent 47%,currentcolor 47%,currentcolor 53%,transparent 53%);"),
            "\\sout" => Styled(ParseArgument(token), "background:linear-gradient(transparent 47%,currentcolor 47%,currentcolor 53%,transparent 53%);"),
            "\\phase" => MathMLNode.Element("mrow", MathMLNode.Token("mi", "\u2220", attributes: " mathvariant=\"normal\""), Styled(ParseArgument(token), "border-bottom:0.06em solid;")),
            "\\angl" => Styled(ParseArgument(token), "border-top:0.06em solid;border-right:0.06em solid;"),
            "\\angln" => Styled(MathMLNode.Token("mi", "n"), "border-top:0.06em solid;border-right:0.06em solid;"),
            "\\textcolor" => ParseTextColor(token),
            "\\colorbox" => ParseColorBox(token, frame: false),
            "\\fcolorbox" => ParseColorBox(token, frame: true),
            "\\bra" => Delimit("\u27E8", ParseArgument(token), "|", stretchy: false),
            "\\ket" => Delimit("|", ParseArgument(token), "\u27E9", stretchy: false),
            "\\braket" => Delimit("\u27E8", ParseArgument(token), "\u27E9", stretchy: false),
            "\\set" => Delimit("{", ParseArgument(token), "}", stretchy: false),
            "\\Bra" => Delimit("\u27E8", ParseArgument(token), "|", stretchy: true),
            "\\Ket" => Delimit("|", ParseArgument(token), "\u27E9", stretchy: true),
            "\\Braket" => Delimit("\u27E8", ParseArgument(token), "\u27E9", stretchy: true),
            "\\Set" => Delimit("{", ParseArgument(token), "}", stretchy: true),
            "\\tag" => ParseTag(token),
            "\\cfrac" => ParseContinuedFraction(token),
            "\\genfrac" => ParseGeneralFraction(token),
            "\\nicefrac" => MathMLNode.Element("mrow", Pad(MathMLNode.Element("mstyle", ParseArgument(token)), " voffset=\"0.4em\""), MathMLNode.Token("mo", "/", attributes: " lspace=\"0\" rspace=\"0\""), MathMLNode.Element("mstyle", ParseArgument(token))),
            "\\overunderset" => ParseOverUnder(token),
            "\\sideset" => ParseSideSet(token),
            "\\prescript" => ParsePrescript(token),
            "\\buildrel" => ParseBuildRelation(token),
            "\\root" => ParseRootOf(token),
            "\\char" => ParseChar(token),
            "\\unicode" => ParseUnicode(token),
            "\\mathchoice" => ParseChoice(token),
            "\\begingroup" => ParseBeginGroup(token),
            "\\verb" => ParseVerbatim(token),
            _ => null,
        };
    }

    private MathMLNode ParseSideSet(LatexMathToken token)
    {
        var left = ParseArgument(token);
        var right = ParseArgument(token);
        return MathMLNode.Element("mrow", left, ParseArgument(token), right);
    }

    private static MathMLNode Pad(MathMLNode content, string attributes) => new("mpadded") { Attributes = attributes, Children = [content] };

    // MathML Core has no negative lspace
    private static MathMLNode Overlap(MathMLNode content, string style) => Pad(Styled(content, style), " width=\"0\"");

    private static MathMLNode Styled(MathMLNode content, string style)
    {
        var node = MathMLNode.Element("mrow", content);
        AddStyle(node, style);
        return node;
    }

    private static MathMLNode Delimit(string open, MathMLNode content, string close, bool stretchy)
    {
        var attribute = stretchy ? " stretchy=\"true\"" : " stretchy=\"false\"";
        return MathMLNode.Element("mrow", MathMLNode.Token("mo", open, MathAtomClass.Open, " form=\"prefix\"" + attribute), content, MathMLNode.Token("mo", close, MathAtomClass.Close, " form=\"postfix\"" + attribute));
    }

    private MathMLNode ParseKetBra(LatexMathToken token, bool stretchy)
    {
        var ket = Delimit("|", ParseArgument(token), "\u27E9", stretchy);
        return MathMLNode.Element("mrow", ket, Delimit("\u27E8", ParseArgument(token), "|", stretchy));
    }

    // A length, with or without braces
    private string? ReadLength()
    {
        if (PeekNonSpace().Kind == LatexMathTokenKind.OpenBrace)
        {
            var text = ReadRawArgument();
            return text is not null && LatexMathLength.TryParse(text, out var braced) ? braced : null;
        }

        var builder = new StringBuilder();
        while (Peek() is { Kind: LatexMathTokenKind.Character } token && (char.IsAsciiDigit(token.Text[0]) || token.Text is "." or "-" or "+"))
        {
            builder.Append(Read().Text);
        }

        SkipSpaces();
        for (var i = 0; i < 2 && Peek() is { Kind: LatexMathTokenKind.Character } letter && char.IsAsciiLetter(letter.Text[0]); i++)
        {
            builder.Append(Read().Text);
        }

        return LatexMathLength.TryParse(builder.ToString(), out var length) ? length : null;
    }

    private MathMLNode ReportLength(LatexMathToken token) => ReportError(token.Text, token.Position, "Invalid length");

    private MathMLNode ParseSpace(LatexMathToken token)
    {
        if (token.Text == "\\hspace" && Peek().IsCharacter('*'))
        {
            _ = Read();
        }

        return ReadLength() is { } length ? Space(length) : ReportLength(token);
    }

    private MathMLNode ParseSmash(LatexMathToken token)
    {
        var part = "";
        if (PeekNonSpace().IsCharacter('['))
        {
            part = ReadRawOptionalArgument() ?? "?";
        }

        return part switch
        {
            "" or "tb" or "bt" => Pad(ParseArgument(token), " height=\"0\" depth=\"0\""),
            "t" => Pad(ParseArgument(token), " height=\"0\""),
            "b" => Pad(ParseArgument(token), " depth=\"0\""),
            _ => ReportError(token.Text, token.Position, "Unsupported part"),
        };
    }

    private MathMLNode ParseRaise(LatexMathToken token)
    {
        if (ReadLength() is not { } length)
        {
            return ReportLength(token);
        }

        if (token.Text == "\\lower")
        {
            length = length is ['-', ..] ? length[1..] : "-" + length;
        }

        return Pad(token.Text == "\\raisebox" ? ParseText(token, LatexMathAlphabet.None) : ParseArgument(token), " voffset=\"" + length + "\"");
    }

    private MathMLNode ParseRule(LatexMathToken token)
    {
        string? raise = null;
        if (PeekNonSpace().IsCharacter('['))
        {
            var text = ReadRawOptionalArgument();
            if (text is null || !LatexMathLength.TryParse(text, out raise))
            {
                return ReportLength(token);
            }
        }

        if (ReadLength() is not { } width || ReadLength() is not { } height)
        {
            return ReportLength(token);
        }

        var rule = new MathMLNode("mspace") { Attributes = " width=\"" + width + "\" height=\"" + height + "\"" };
        AddStyle(rule, "background:currentcolor;");
        return raise is null ? rule : Pad(rule, " voffset=\"" + raise + "\"");
    }

    private string? ReadColor() => ReadRawArgument() is { } text && LatexMathColor.TryParse(text, out var color) ? color : null;

    private MathMLNode ReportColor(LatexMathToken token) => ReportError(token.Text, token.Position, "Invalid color");

    private MathMLNode ParseTextColor(LatexMathToken token)
    {
        if (ReadColor() is not { } color)
        {
            return ReportColor(token);
        }

        return new MathMLNode("mstyle") { Attributes = " mathcolor=\"" + color + "\"", Children = [ParseArgument(token)] };
    }

    private MathMLNode ParseColorBox(LatexMathToken token, bool frame)
    {
        var border = frame ? ReadColor() : "";
        if (border is null || ReadColor() is not { } background)
        {
            return ReportColor(token);
        }

        var box = new MathMLNode("mrow") { Attributes = " mathbackground=\"" + background + "\"", Children = [ParseText(token, LatexMathAlphabet.None)] };
        AddStyle(box, frame ? "border:0.06em solid " + border + ";padding:0.3em;" : "padding:0.3em;");
        return box;
    }

    private MathMLNode ParseTag(LatexMathToken token)
    {
        var parentheses = true;
        if (Peek().IsCharacter('*'))
        {
            _ = Read();
            parentheses = false;
        }

        var text = ParseText(token, LatexMathAlphabet.None);
        var node = MathMLNode.Element("mrow", Space("2em"));
        node.Children.AddRange(parentheses ? [MathMLNode.Token("mtext", "("), text, MathMLNode.Token("mtext", ")")] : [text]);
        return node;
    }

    private MathMLNode ParseContinuedFraction(LatexMathToken token)
    {
        var alignment = "c";
        if (PeekNonSpace().IsCharacter('['))
        {
            alignment = ReadRawOptionalArgument() ?? "?";
        }

        return alignment is "l" or "c" or "r" ? Style(ParseFraction(token), displayStyle: true) : ReportError(token.Text, token.Position, "Unsupported alignment");
    }

    private MathMLNode ParseGeneralFraction(LatexMathToken token)
    {
        if (!ReadDelimiterArgument(out var open) || !ReadDelimiterArgument(out var close) || ReadThickness() is not { } thickness || ReadRawOrToken() is not { } style || style is not ("" or "0" or "1" or "2" or "3"))
        {
            return ReportError(token.Text, token.Position, "Invalid fraction");
        }

        var fraction = ParseFraction(token);
        fraction.Attributes = thickness;
        var node = open.Length == 0 && close.Length == 0 ? fraction : Fence(open, fraction, close);
        return style switch
        {
            "0" => Style(node, displayStyle: true),
            "1" => Style(node, displayStyle: false),
            "2" or "3" => new MathMLNode("mstyle") { Attributes = style == "2" ? " displaystyle=\"false\" scriptlevel=\"1\"" : " displaystyle=\"false\" scriptlevel=\"2\"", Children = [node] },
            _ => node,
        };
    }

    private string? ReadRawOrToken() => PeekNonSpace().Kind switch
    {
        LatexMathTokenKind.OpenBrace => ReadRawArgument(),
        LatexMathTokenKind.Character => Read().Text,
        _ => null,
    };

    private string? ReadThickness()
    {
        if (PeekNonSpace().Kind != LatexMathTokenKind.OpenBrace || ReadRawArgument() is not { } text)
        {
            return null;
        }

        return text.Length == 0 ? "" : LatexMathLength.TryParse(text, out var length) ? " linethickness=\"" + length + "\"" : null;
    }

    private bool ReadDelimiterArgument(out string text)
    {
        text = "";
        var hasBrace = PeekNonSpace().Kind == LatexMathTokenKind.OpenBrace;
        if (hasBrace)
        {
            _ = Read();
            if (PeekNonSpace().Kind == LatexMathTokenKind.CloseBrace)
            {
                _ = Read();
                return true;
            }
        }

        if (!LatexMathSymbols.TryGetDelimiter(Peek(), out text))
        {
            return false;
        }

        _ = Read();
        if (hasBrace)
        {
            if (PeekNonSpace().Kind != LatexMathTokenKind.CloseBrace)
            {
                return false;
            }

            _ = Read();
        }

        return true;
    }

    private MathMLNode ParseOverUnder(LatexMathToken token)
    {
        var over = ParseArgument(token);
        var under = ParseArgument(token);
        var content = ParseArgument(token);
        var node = MathMLNode.Element("munderover", content, under, over);
        node.Class = content.Class;
        return node;
    }

    private MathMLNode ParsePrescript(LatexMathToken token)
    {
        var superscript = ParseArgument(token);
        var subscript = ParseArgument(token);
        return MathMLNode.Element("mmultiscripts", ParseArgument(token), MathMLNode.Element("mprescripts"), subscript, superscript);
    }

    // The nodes up to a command, which is read
    private List<MathMLNode>? ParseUntilCommand(string command)
    {
        var nodes = new List<MathMLNode>();
        while (true)
        {
            var token = PeekNonSpace();
            if (token.IsCommand(command))
            {
                _ = Read();
                return nodes;
            }

            if (IsEnd(token) || IsInfixFraction(token) || token.Kind == LatexMathTokenKind.CloseBrace)
            {
                return null;
            }

            AddNode(nodes, ParseScripts());
        }
    }

    private MathMLNode ParseBuildRelation(LatexMathToken token)
    {
        if (ParseUntilCommand("\\over") is not { } over)
        {
            return ReportError(token.Text, token.Position, "\\buildrel without \\over");
        }

        var node = MathMLNode.Element("mover", ParseArgument(token), MathMLNode.Row(over));
        node.Class = MathAtomClass.Relation;
        return node;
    }

    private MathMLNode ParseRootOf(LatexMathToken token)
    {
        if (ParseUntilCommand("\\of") is not { } index)
        {
            return ReportError(token.Text, token.Position, "\\root without \\of");
        }

        return MathMLNode.Element("mroot", ParseArgument(token), MathMLNode.Row(index));
    }

    // \char"263A, \char'101 or \char65
    private MathMLNode ParseChar(LatexMathToken token)
    {
        var numberBase = 10;
        if (PeekNonSpace() is { Kind: LatexMathTokenKind.Character, Text: "\"" or "'" })
        {
            numberBase = Read().Text == "\"" ? 16 : 8;
        }

        var digits = new StringBuilder();
        while (Peek() is { Kind: LatexMathTokenKind.Character } next && (numberBase == 16 ? char.IsAsciiHexDigit(next.Text[0]) : next.Text[0] >= '0' && next.Text[0] < '0' + numberBase))
        {
            digits.Append(Read().Text);
        }

        return CreateCharacter(token, digits.ToString(), numberBase);
    }

    private MathMLNode ParseUnicode(LatexMathToken token)
    {
        var text = ReadRawArgument() ?? "";
        return text is ['x' or 'X', .. var digits] ? CreateCharacter(token, digits, 16) : CreateCharacter(token, text, 10);
    }

    private MathMLNode CreateCharacter(LatexMathToken token, string digits, int numberBase)
    {
        var value = 0L;
        foreach (var c in digits)
        {
            var digit = char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : numberBase;
            value = digit < numberBase && value <= 0x10FFFF ? (value * numberBase) + digit : long.MaxValue / 32;
        }

        if (digits.Length == 0 || value > 0x10FFFF || !Rune.IsValid((int)value) || (value < 0x10000 && !XmlConvert.IsXmlChar((char)value)))
        {
            return ReportError(token.Text, token.Position, "Invalid character");
        }

        return ParseCharacter(token with { Kind = LatexMathTokenKind.Character, Text = new Rune((int)value).ToString() });
    }

    // The choice of the style of the formula. The other ones are not converted.
    private MathMLNode ParseChoice(LatexMathToken token)
    {
        MathMLNode? result = null;
        for (var i = 0; i < 4; i++)
        {
            if (PeekNonSpace().Kind != LatexMathTokenKind.OpenBrace)
            {
                return ReportError(token.Text, token.Position, "Missing argument");
            }

            if (i == (_block ? 0 : 1))
            {
                result = ParseArgument(token);
            }
            else if (ReadRawArgument() is null)
            {
                return ReportError(token.Text, token.Position, "Missing argument");
            }
        }

        return result!;
    }

    private MathMLNode ParseBeginGroup(LatexMathToken token)
    {
        var alphabet = _alphabet;
        var changes = _macroChanges.Count;
        _openGroups++;
        var nodes = ParseNodes();
        _openGroups--;
        RestoreMacros(changes);
        _alphabet = alphabet;
        if (Peek().IsCommand("\\endgroup"))
        {
            _ = Read();
        }
        else
        {
            nodes.Add(ReportError(token.Text, token.Position, "\\begingroup without \\endgroup"));
        }

        return new MathMLNode("mrow") { Children = nodes };
    }

    // \verb|text|: the text is not made of tokens
    private MathMLNode ParseVerbatim(LatexMathToken token)
    {
        var start = token.Position + token.Text.Length;
        if (_pending.Count > 0 || start != _tokenizer.Position || start >= _math.Length)
        {
            return ReportError(token.Text, token.Position, "Invalid verbatim text");
        }

        var length = _math.AsSpan(start + 1).IndexOf(_math[start]);
        if (length < 0 || char.IsWhiteSpace(_math[start]) || char.IsSurrogate(_math[start]))
        {
            return ReportError(token.Text, token.Position, "Invalid verbatim text");
        }

        _tokenizer.Position = start + length + 2;
        return MathMLNode.Token("mtext", LatexMathAlphabets.Map(LatexMathAlphabet.Monospace, _math.Substring(start + 1, length), upright: true).Replace(' ', '\u00A0'));
    }

    // The style, the color and the size of the rest of a group. The segments are siblings: switches do not nest.
    private sealed class Segments
    {
        private int _start;
        private string _style = "";
        private string _color = "";
        private string _size = "";

        public void SetStyle(List<MathMLNode> nodes, string value)
        {
            Close(nodes);
            _style = value;
        }

        public void SetColor(List<MathMLNode> nodes, string value)
        {
            Close(nodes);
            _color = " mathcolor=\"" + value + "\"";
        }

        public void SetSize(List<MathMLNode> nodes, string value)
        {
            Close(nodes);
            _size = " mathsize=\"" + value + "\"";
        }

        public void Close(List<MathMLNode> nodes)
        {
            var attributes = _style + _color + _size;
            if (attributes.Length > 0 && nodes.Count > _start)
            {
                var content = nodes[_start..];

                // An operator that starts the segment is the first child of its element, but it follows the nodes before it
                if (content[0] is { Name: "mo", Class: MathAtomClass.Binary } symbol && !symbol.Attributes.Contains(" form=", StringComparison.Ordinal) && FindLastAtom(nodes, _start) is not null)
                {
                    symbol.Attributes += " form=\"infix\"";
                }

                nodes.RemoveRange(_start, nodes.Count - _start);
                nodes.Add(new MathMLNode("mstyle", content[^1].Class) { Attributes = attributes, Children = content });
            }

            _start = nodes.Count;
        }

        // The denominator starts a new list, with the same switches
        public void Restart(List<MathMLNode> nodes)
        {
            Close(nodes);
            _start = 0;
        }
    }
}
