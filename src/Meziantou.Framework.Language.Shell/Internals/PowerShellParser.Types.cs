using Meziantou.Framework.Language.InternalSyntax;
using Red = Meziantou.Framework.Language.Shell;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

/// <summary>PowerShell type names, attributes, classes, and enumerations.</summary>
internal sealed partial class PowerShellParser
{
    // How many times looking for the end of an attribute can run up to the end of the script. Each one takes a time
    // proportional to the length of the script, and only a script with syntax errors has any.
    private const int MaximumUnterminatedAttributeScans = 16;

    private int _unterminatedAttributeScans;

    // The last run of attributes that PeekKeywordAfterAttributes looked past. The answer is the same from each of its
    // attributes, and lines such as `[a]` ask for it from each one.
    private readonly List<int> _attributeStarts = [];
    private string? _keywordAfterAttributes;

    /// <summary>Looks past a run of <c>[...]</c> attributes and returns the keyword that follows, without consuming anything.</summary>
    private string? PeekKeywordAfterAttributes()
    {
        if (_attributeStarts.BinarySearch(_lexer.Position) < 0)
        {
            _attributeStarts.Clear();
            _keywordAfterAttributes = FindKeywordAfterAttributes(_lexer.Position);
        }

        return _keywordAfterAttributes;
    }

    private string? FindKeywordAfterAttributes(int index)
    {
        var text = _lexer.Text;
        while (index < text.Length && text[index] == '[')
        {
            _attributeStarts.Add(index);
            index = ScanTypeName(_lexer.SkipTrivia(index + 1, includeLineBreaks: true), allowAssembly: true, out var isValid);
            if (!isValid)
                return null;

            index = _lexer.SkipTrivia(index, includeLineBreaks: false);
            if (index < text.Length && text[index] == '(')
            {
                if (_unterminatedAttributeScans >= MaximumUnterminatedAttributeScans)
                    return null;

                index = SkipParentheses(index);
                if (index >= text.Length)
                {
                    _unterminatedAttributeScans++;

                    return null;
                }

                index = _lexer.SkipTrivia(index, includeLineBreaks: true);
            }

            if (index >= text.Length || text[index] != ']')
                return null;

            index = _lexer.SkipTrivia(index + 1, includeLineBreaks: true);
        }

        return GetKeyword(index);
    }

    /// <summary>
    /// Returns the index after the <c>)</c> that closes the <c>(</c> at <paramref name="index"/>, or the length of the text.
    /// The parentheses in strings and in comments do not count.
    /// </summary>
    private int SkipParentheses(int index)
    {
        var text = _lexer.Text;
        var depth = 0;
        while (index < text.Length)
        {
            var current = text[index];
            if (PowerShellLexer.IsQuote(current))
            {
                index = SkipString(index);
                continue;
            }

            if (current == '`')
            {
                index += 2;
                continue;
            }

            if ((current == '#' && PowerShellLexer.IsWordBoundary(text[index - 1])) || (current == '<' && index + 1 < text.Length && text[index + 1] == '#'))
            {
                index = _lexer.SkipTrivia(index, includeLineBreaks: false);
                continue;
            }

            index++;
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')' && --depth == 0)
            {
                return index;
            }
        }

        return text.Length;
    }

    /// <summary>Returns the index after the string that starts at <paramref name="index"/>, or the length of the text.</summary>
    private int SkipString(int index)
    {
        var text = _lexer.Text;
        var isVerbatim = PowerShellLexer.IsSingleQuote(text[index]);
        index++;
        while (index < text.Length)
        {
            var current = text[index];
            if (!isVerbatim && current == '`')
            {
                index += 2;
            }
            else if (!isVerbatim && current == '$' && index + 1 < text.Length && text[index + 1] == '(' && _lexer.GetClosingParenthesis(index + 1) is var end and > 0)
            {
                index = end + 1;
            }
            else if (isVerbatim ? PowerShellLexer.IsSingleQuote(current) : PowerShellLexer.IsDoubleQuote(current))
            {
                return index + 1;
            }
            else
            {
                index++;
            }
        }

        return text.Length;
    }

    // ---- type names ----

    /// <summary>
    /// Returns the end of the type name at <paramref name="start"/>: a name, the type arguments of a generic type, the
    /// ranks of an array, and an assembly name.
    /// </summary>
    /// <param name="start">The index of the name.</param>
    /// <param name="allowAssembly">Not set where a comma separates types, as in the base types of a class.</param>
    /// <param name="isValid">Set to whether the text up to the returned index is a complete type name.</param>
    private int ScanTypeName(int start, bool allowAssembly, out bool isValid)
    {
        // Each open bracket is the start of a list of type arguments, or of an argument in brackets of its own, which can
        // have an assembly name: `[Dictionary[[int, mscorlib], [string, mscorlib]]]`.
        const char ArgumentList = 'A';
        const char Argument = 'a';
        var text = _lexer.Text;
        var brackets = new Stack<char>();
        var index = start;
        isValid = false;
        while (true)
        {
            // A name, or the bracket in front of it.
            if (brackets.Count > 0)
            {
                index = _lexer.SkipTrivia(index, includeLineBreaks: true);
                if (index < text.Length && text[index] == '[' && brackets.Peek() == ArgumentList)
                {
                    brackets.Push(Argument);
                    index = _lexer.SkipTrivia(index + 1, includeLineBreaks: true);
                }
            }

            var nameEnd = ScanSimpleTypeName(index);
            if (nameEnd == index)
                return index;

            index = nameEnd;
            var canHaveArguments = true;
            var canHaveRanks = true;

            // What follows the name, up to the comma in front of the next one.
            while (true)
            {
                var next = _lexer.SkipTrivia(index, includeLineBreaks: brackets.Count > 0);
                var current = next < text.Length ? text[next] : '\0';
                if (current == '[' && canHaveRanks)
                {
                    var rankEnd = _lexer.SkipTrivia(next + 1, includeLineBreaks: true);
                    while (rankEnd < text.Length && text[rankEnd] == ',')
                    {
                        rankEnd = _lexer.SkipTrivia(rankEnd + 1, includeLineBreaks: true);
                    }

                    if (rankEnd < text.Length && text[rankEnd] == ']')
                    {
                        index = rankEnd + 1;
                        canHaveArguments = false;
                        continue;
                    }

                    if (!canHaveArguments)
                        return index;

                    brackets.Push(ArgumentList);
                    index = next + 1;
                    break;
                }

                if (current == ',' && (brackets.Count == 0 ? allowAssembly : brackets.Peek() == Argument))
                {
                    var assemblyEnd = ScanAssemblyName(next + 1);
                    if (assemblyEnd == next + 1)
                        return index;

                    index = assemblyEnd;
                    canHaveRanks = false;
                    continue;
                }

                if (brackets.Count == 0)
                {
                    isValid = true;

                    return index;
                }

                if (current == ',')
                {
                    index = next + 1;
                    break;
                }

                if (current != ']')
                    return index;

                // The arguments of a type end the type itself, which can still be an array; an argument in brackets is
                // complete.
                canHaveArguments = false;
                canHaveRanks = brackets.Pop() == ArgumentList;
                index = next + 1;
            }
        }
    }

    /// <summary>Returns the end of the name at <paramref name="index"/>, such as <c>System.IO.File</c> or <c>List`1</c>.</summary>
    private int ScanSimpleTypeName(int index)
    {
        var text = _lexer.Text;
        if (index >= text.Length || !PowerShellLexer.IsNameStart(text[index]))
            return index;

        while (index < text.Length)
        {
            if (text[index] == '`' && index + 1 < text.Length && PowerShellLexer.IsNameCharacter(text[index + 1]))
            {
                index += 2;
            }
            else if (PowerShellLexer.IsNameCharacter(text[index]) || text[index] is '.' or '+' or '#' or '\\')
            {
                index++;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    /// <summary>
    /// Returns the end of the assembly name at <paramref name="index"/>, such as <c>System, Version=1.0.0.0</c>, without the
    /// whitespace after it, or <paramref name="index"/> when there is none.
    /// </summary>
    private int ScanAssemblyName(int index)
    {
        var text = _lexer.Text;
        var end = index;
        var followsComma = true;
        while (index < text.Length)
        {
            index = _lexer.SkipTrivia(index, includeLineBreaks: false);
            var start = index;
            while (index < text.Length && text[index] is not (',' or '[' or ']' or '(' or ')' or '{' or '}' or ';' or '|' or '&' or '$' or '@' or '\r' or '\n')
                && !PowerShellLexer.IsWhitespace(text[index]) && !PowerShellLexer.IsQuote(text[index]))
            {
                index++;
            }

            if (index == start || !followsComma)
                break;

            end = index;
            index = _lexer.SkipTrivia(index, includeLineBreaks: false);
            followsComma = index < text.Length && text[index] == ',';
            if (followsComma)
            {
                index++;
            }
        }

        return end;
    }

    /// <summary>Reads a type name, reporting one that is missing.</summary>
    private ScannedToken ReadTypeName(bool allowAssembly)
    {
        AccumulateStatementTrivia();
        var end = ScanTypeName(_lexer.Position, allowAssembly, out _);
        if (end > _lexer.Position)
            return ReadOperatorToken(SyntaxKind.GenericToken, end - _lexer.Position);

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", "Expected a type name.");

        return MissingToken(SyntaxKind.GenericToken);
    }

    /// <summary>
    /// Reads the <c>]</c> after a type name. Unlike the one after the arguments of an attribute, it has to be on the same line.
    /// </summary>
    private ScannedToken ReadTypeNameEnd()
    {
        AccumulateInlineTrivia();
        if (_lexer.Current == ']')
            return ReadOperatorToken(SyntaxKind.CloseBracketToken, length: 1);

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", "Expected ']'.");

        return MissingToken(SyntaxKind.CloseBracketToken);
    }

    private PowerShellTypeLiteralSyntax ParseTypeLiteral()
    {
        var openBracket = ReadOperatorToken(SyntaxKind.OpenBracketToken, length: 1);
        var name = ReadTypeName(allowAssembly: true);

        return new PowerShellTypeLiteralSyntax(openBracket, name, ReadTypeNameEnd());
    }

    /// <summary>Reads what starts with a <c>[</c>: an attribute when it has parentheses, and a type literal otherwise.</summary>
    private (PowerShellTypeLiteralSyntax? Type, PowerShellAttributeSyntax? Attribute) ParseTypeOrAttribute()
    {
        var openBracket = ReadOperatorToken(SyntaxKind.OpenBracketToken, length: 1);
        var name = ReadTypeName(allowAssembly: true);
        AccumulateInlineTrivia();

        return _lexer.Current == '(' && !name.IsMissing
            ? (null, ParseAttributeArguments(openBracket, name))
            : (new PowerShellTypeLiteralSyntax(openBracket, name, ReadTypeNameEnd()), null);
    }

    /// <summary>
    /// A type without brackets, as in the base types of a class and the type arguments of a method. Its bracket tokens are
    /// missing.
    /// </summary>
    private PowerShellTypeLiteralSyntax ParseTypeWithoutBrackets(bool allowAssembly)
    {
        AccumulateStatementTrivia();
        var openBracket = MissingToken(SyntaxKind.OpenBracketToken, _lexer.Position);
        var name = ReadTypeName(allowAssembly);

        return new PowerShellTypeLiteralSyntax(openBracket, name, MissingToken(SyntaxKind.CloseBracketToken, _lexer.Position));
    }

    /// <summary>
    /// Reads the type arguments of a generic method, as in <c>$x.Convert[int]('1')</c>, which PowerShell 7 introduced.
    /// Without arguments right after them the brackets are an index, and nothing is consumed.
    /// </summary>
    private PowerShellIndexExpressionSyntax? TryParseTypeArguments(ShellExpressionSyntax target)
    {
        var text = _lexer.Text;
        var start = _lexer.SkipTrivia(_lexer.Position, includeLineBreaks: false);
        if (!IsPowerShellCore || start >= text.Length || text[start] != '[')
            return null;

        // Scanning first keeps an index such as `$a.b[0]` from being parsed twice.
        var scan = start + 1;
        if (scan < text.Length && text[scan] == '[')
            return null;

        while (true)
        {
            scan = _lexer.SkipTrivia(scan, includeLineBreaks: true);
            var isBracketed = scan < text.Length && text[scan] == '[';
            var nameStart = isBracketed ? _lexer.SkipTrivia(scan + 1, includeLineBreaks: true) : scan;
            scan = ScanTypeName(nameStart, allowAssembly: isBracketed, out var isValid);
            if (!isValid)
                return null;

            scan = _lexer.SkipTrivia(scan, includeLineBreaks: !isBracketed);
            if (isBracketed)
            {
                if (scan >= text.Length || text[scan] != ']')
                    return null;

                scan = _lexer.SkipTrivia(scan + 1, includeLineBreaks: true);
            }

            if (scan >= text.Length || text[scan] != ',')
                break;

            scan++;
        }

        if (scan + 1 >= text.Length || text[scan] != ']' || text[scan + 1] is not ('(' or '{'))
            return null;

        AccumulateInlineTrivia();
        var openBracket = ReadOperatorToken(SyntaxKind.OpenBracketToken, length: 1);
        var types = new List<PowerShellTypeLiteralSyntax>();
        var separators = new List<ScannedToken>();
        while (true)
        {
            AccumulateStatementTrivia();
            types.Add(_lexer.Current == '[' ? ParseTypeLiteral() : ParseTypeWithoutBrackets(allowAssembly: false));
            AccumulateStatementTrivia();
            if (_lexer.Current != ',')
                break;

            separators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
        }

        ShellExpressionSyntax arguments = separators.Count == 0 ? types[0] : new PowerShellArrayLiteralSyntax(ParserHelpers.Separated(types, separators));

        return new PowerShellIndexExpressionSyntax(target, openBracket, arguments, ExpectCharacter(']', SyntaxKind.CloseBracketToken));
    }

    // ---- attributes ----

    /// <summary>Reads the attributes and types in front of a declaration. Each of them is an attribute, without parentheses for a type.</summary>
    private List<PowerShellAttributeSyntax> ParseAttributeList()
    {
        var attributes = new List<PowerShellAttributeSyntax>();
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.Current != '[')
                return attributes;

            var openBracket = ReadOperatorToken(SyntaxKind.OpenBracketToken, length: 1);
            var name = ReadTypeName(allowAssembly: true);
            AccumulateInlineTrivia();
            attributes.Add(_lexer.Current == '(' && !name.IsMissing
                ? ParseAttributeArguments(openBracket, name)
                : new PowerShellAttributeSyntax(openBracket, name, null, null, null, ReadTypeNameEnd()));
        }
    }

    private PowerShellAttributeSyntax ParseAttributeArguments(ScannedToken openBracket, ScannedToken name)
    {
        var openParen = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
        var (arguments, separators) = ParseArgumentList(ParseAttributeArgument);
        var closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);

        return new PowerShellAttributeSyntax(openBracket, name, openParen, ParserHelpers.Separated(arguments, separators), closeParen, ExpectCharacter(']', SyntaxKind.CloseBracketToken));
    }

    /// <summary>
    /// Reads one attribute argument. Attributes take either positional values or named ones written <c>Name = value</c>. The
    /// value can be left out, as in <c>[Parameter(Mandatory)]</c>.
    /// </summary>
    private ShellExpressionSyntax ParseAttributeArgument()
    {
        if (!PowerShellLexer.IsNameStart(_lexer.Current))
            return ParseExpression();

        var name = new PowerShellLiteralExpressionSyntax(SyntaxKind.PowerShellBareWord, ReadIdentifierToken());
        AccumulateInlineTrivia();
        if (_lexer.Current != '=')
            return name;

        var equalsToken = ReadOperatorToken(SyntaxKind.EqualsToken, length: 1);
        AccumulateStatementTrivia();

        return new PowerShellAssignmentExpressionSyntax(name, equalsToken, ParseExpression());
    }

    /// <summary>Reports the types among the attributes of something that can only have attributes.</summary>
    private void CheckTypeConstraints(IReadOnlyList<PowerShellAttributeSyntax> attributes, string subject)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.GetSlot(2) is null)
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0002", $"{subject} can have attributes, but not a type.");
                break;
            }
        }
    }

    // ---- classes and enumerations ----

    private PowerShellTypeDefinitionSyntax ParseTypeDefinition(IReadOnlyList<PowerShellAttributeSyntax> attributes)
    {
        CheckTypeConstraints(attributes, "A type definition");
        var keyword = ReadKeywordToken();
        var kind = string.Equals(keyword.Text, "enum", StringComparison.OrdinalIgnoreCase)
            ? SyntaxKind.PowerShellEnumDefinition
            : SyntaxKind.PowerShellClassDefinition;

        // Unlike a function name, a type name has to be a plain identifier.
        AccumulateStatementTrivia();
        var nameToken = PowerShellLexer.IsNameStart(_lexer.Current) ? ReadIdentifierToken() : ReportMissingName();

        ScannedToken colonToken = default;
        var baseTypes = new List<PowerShellTypeLiteralSyntax>();
        var baseSeparators = new List<ScannedToken>();
        AccumulateStatementTrivia();
        if (_lexer.Current == ':')
        {
            colonToken = ReadOperatorToken(SyntaxKind.ColonToken, length: 1);
            if (kind == SyntaxKind.PowerShellEnumDefinition && !IsPowerShellCore)
            {
                AddDiagnostic(colonToken.Span, "SHELL0002", "The underlying type of an enumeration requires PowerShell 7.");
            }

            while (true)
            {
                baseTypes.Add(ParseTypeWithoutBrackets(allowAssembly: false));
                AccumulateStatementTrivia();
                if (_lexer.Current != ',' || kind == SyntaxKind.PowerShellEnumDefinition)
                    break;

                baseSeparators.Add(ReadOperatorToken(SyntaxKind.CommaToken, length: 1));
            }
        }

        var openBrace = ExpectCharacter('{', SyntaxKind.OpenBraceToken);
        var members = openBrace.IsMissing ? new ShellStatementListSyntax(null) : ParseMembers(kind, nameToken.Text);
        var closeBrace = openBrace.IsMissing ? MissingToken(SyntaxKind.CloseBraceToken) : ExpectCharacter('}', SyntaxKind.CloseBraceToken);

        return new PowerShellTypeDefinitionSyntax(kind, ParserHelpers.List(attributes), keyword, nameToken, colonToken.Green, ParserHelpers.Separated(baseTypes, baseSeparators), openBrace, members, closeBrace);
    }

    private ShellStatementListSyntax ParseMembers(SyntaxKind kind, string typeName)
    {
        AccumulateStatementTrivia();
        if (!TryEnterRecursion(new TextSpan(_lexer.Position, 0)))
            return new ShellStatementListSyntax(ConsumeRestAsSkippedText());

        var context = EnterBrackets();
        var statements = new List<ShellStatementSyntax>();
        var separators = new List<ScannedToken>();

        // Only a property or a value can have a `;` after it, even on a following line.
        var allowsSeparator = false;
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.IsAtEnd || _lexer.Current == '}')
                break;

            var positionBefore = _lexer.Position;
            if (_lexer.Current == ';')
            {
                if (!allowsSeparator)
                {
                    AddUnexpectedTokenDiagnostic();
                }

                AddSeparator(statements, separators, ReadOperatorToken(SyntaxKind.SemicolonToken, length: 1));
                continue;
            }

            var member = kind == SyntaxKind.PowerShellEnumDefinition ? ParseEnumMember() : ParseClassMember(typeName);
            if (member is null)
            {
                // PowerShell ends the type at what is not a member, and reads the rest as statements, which are code that
                // the tree has to show.
                AddUnexpectedTokenDiagnostic();
                member = _lexer.Current == ')' ? ConsumeUnexpectedCharacter() : ParseStatement(PeekKeyword());
            }

            AddStatement(statements, separators, member);
            allowsSeparator = member is PowerShellPropertyDefinitionSyntax or PowerShellEnumMemberSyntax;
            if (_lexer.Position == positionBefore)
            {
                AddStatement(statements, separators, ConsumeUnexpectedCharacter());
            }
            else if (allowsSeparator && !IsAtMemberEnd())
            {
                AddUnexpectedTokenDiagnostic();
            }
        }

        LeaveBrackets(context);
        _depth--;

        return new ShellStatementListSyntax(ParserHelpers.Separated(statements, separators));
    }

    private bool IsAtMemberEnd()
    {
        AccumulateInlineTrivia();

        return _lexer.IsAtEnd || _lexer.Current is ';' or '}' || IsAtLineBreak() || FollowsLineBreakTrivia();
    }

    /// <summary>Reads <c>Name</c> or <c>Name = value</c>, or returns <see langword="null"/> when no name is there.</summary>
    private PowerShellEnumMemberSyntax? ParseEnumMember()
    {
        if (!PowerShellLexer.IsNameStart(_lexer.Current))
            return null;

        var name = ReadIdentifierToken();
        AccumulateInlineTrivia();
        if (_lexer.Current != '=')
            return new PowerShellEnumMemberSyntax(name, null, null);

        var equalsToken = ReadOperatorToken(SyntaxKind.EqualsToken, length: 1);
        AccumulateInlineTrivia();
        if (IsAtLineBreak())
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0023", "Expected a value after '='.");

            return new PowerShellEnumMemberSyntax(name, equalsToken, null);
        }

        return new PowerShellEnumMemberSyntax(name, equalsToken, ParseExpression());
    }

    /// <summary>Reads a property or a method, or returns <see langword="null"/> when what is there cannot start any.</summary>
    private ShellStatementSyntax? ParseClassMember(string typeName)
    {
        var modifiers = new List<ShellSyntaxNode>();
        while (true)
        {
            AccumulateStatementTrivia();
            if (_lexer.Current == '[')
            {
                var (type, attribute) = ParseTypeOrAttribute();
                if (type is not null && modifiers.Exists(modifier => modifier is PowerShellTypeLiteralSyntax))
                {
                    AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0002", "A class member can have only one type.");
                }

                modifiers.Add(type is not null ? type : attribute!);
                continue;
            }

            var word = GetIdentifierAt(_lexer.Position);
            if (!word.Equals("static", StringComparison.OrdinalIgnoreCase) && !word.Equals("hidden", StringComparison.OrdinalIgnoreCase))
                break;

            var keyword = ReadOperatorToken(SyntaxKind.KeywordToken, word.Length);
            if (modifiers.Exists(modifier => modifier is PowerShellMemberModifierSyntax && string.Equals(modifier.ToString(), keyword.Text, StringComparison.OrdinalIgnoreCase)))
            {
                AddDiagnostic(keyword.Span, "SHELL0002", $"The member already is '{keyword.Text}'.");
            }

            modifiers.Add(new PowerShellMemberModifierSyntax(keyword));
        }

        if (_lexer.Current == '$' && _lexer.Peek(1) != '(' && IsVariableNameStart(_lexer.Peek(1)))
            return ParseProperty(modifiers);

        if (PowerShellLexer.IsNameStart(_lexer.Current))
            return ParseMethod(modifiers, typeName);

        if (modifiers.Count == 0)
            return null;

        AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0013", "Expected a property or a method.");

        return new PowerShellPropertyDefinitionSyntax(
            ParserHelpers.List(modifiers),
            new PowerShellVariableExpressionSyntax(MissingToken(SyntaxKind.DollarToken), MissingToken(SyntaxKind.VariableNameToken)),
            equalsToken: null,
            defaultValue: null);
    }

    /// <summary>Returns the identifier at <paramref name="index"/>, which is empty when there is none.</summary>
    private ReadOnlySpan<char> GetIdentifierAt(int index)
    {
        var text = _lexer.Text;
        var end = index;
        while (end < text.Length && PowerShellLexer.IsNameCharacter(text[end]))
        {
            end++;
        }

        return text.AsSpan(index, end - index);
    }

    private PowerShellPropertyDefinitionSyntax ParseProperty(List<ShellSyntaxNode> modifiers)
    {
        var variable = ParseVariableExpression();
        AccumulateInlineTrivia();
        if (_lexer.Current != '=')
            return new PowerShellPropertyDefinitionSyntax(ParserHelpers.List(modifiers), variable, equalsToken: null, defaultValue: null);

        var equalsToken = ReadOperatorToken(SyntaxKind.EqualsToken, length: 1);
        AccumulateStatementTrivia();

        // PowerShell accepts `$x = ` without a value.
        var value = _lexer.IsAtEnd || _lexer.Current is ';' or '}' ? null : ParseExpression();

        return new PowerShellPropertyDefinitionSyntax(ParserHelpers.List(modifiers), variable, equalsToken, value);
    }

    /// <summary>
    /// Reads a method, starting at its name. Without parentheses and without a body, the words are a statement instead, so
    /// that the tree has the commands of a class whose <c>}</c> was forgotten.
    /// </summary>
    private PowerShellMethodDefinitionSyntax? ParseMethod(List<ShellSyntaxNode> modifiers, string typeName)
    {
        var word = GetIdentifierAt(_lexer.Position);
        var next = _lexer.SkipTrivia(_lexer.Position + word.Length, includeLineBreaks: false);
        var hasParameters = next < _lexer.Text.Length && _lexer.Text[next] == '(';
        if (!hasParameters && modifiers.Count == 0)
            return null;

        if (!IsPowerShellCore && IsReservedWord(PeekKeyword()))
        {
            AddDiagnostic(new TextSpan(_lexer.Position, word.Length), "SHELL0013", $"The keyword '{word.ToString()}' can only be the name of a method in PowerShell 7.");
        }

        var isConstructor = word.Equals(typeName, StringComparison.OrdinalIgnoreCase);
        var name = ReadIdentifierToken();
        AccumulateInlineTrivia();
        var parameters = new List<PowerShellParameterSyntax>();
        var separators = new List<ScannedToken>();
        ScannedToken openParen;
        ScannedToken closeParen;
        if (hasParameters)
        {
            openParen = ReadOperatorToken(SyntaxKind.OpenParenToken, length: 1);
            ParseParameterList(parameters, separators);
            closeParen = ExpectCharacter(')', SyntaxKind.CloseParenToken);
        }
        else
        {
            AddDiagnostic(new TextSpan(_lexer.Position, 0), "SHELL0012", "Expected '('.");
            openParen = MissingToken(SyntaxKind.OpenParenToken);
            closeParen = MissingToken(SyntaxKind.CloseParenToken);
        }

        PowerShellBaseConstructorCallSyntax? baseCall = null;
        AccumulateStatementTrivia();
        if (_lexer.Current == ':')
        {
            if (!isConstructor)
            {
                AddDiagnostic(new TextSpan(_lexer.Position, 1), "SHELL0002", "Only a constructor can call the constructor of the base class.");
            }

            baseCall = ParseBaseConstructorCall();
        }

        return new PowerShellMethodDefinitionSyntax(ParserHelpers.List(modifiers), name, openParen, ParserHelpers.Separated(parameters, separators), closeParen, baseCall, ParseScriptBlock(StatementListKind.MethodBody));
    }

    /// <summary>Returns whether <paramref name="keyword"/> is a keyword everywhere, unlike the ones that only mean something at one place.</summary>
    private static bool IsReservedWord(string? keyword) => keyword is not (null or "namespace" or "module" or "assembly" or "clean" or "static" or "hidden");

    private PowerShellBaseConstructorCallSyntax ParseBaseConstructorCall()
    {
        var colonToken = ReadOperatorToken(SyntaxKind.ColonToken, length: 1);
        var baseKeyword = ExpectKeyword("base");
        var openParen = ExpectCharacter('(', SyntaxKind.OpenParenToken);
        if (openParen.IsMissing)
            return new PowerShellBaseConstructorCallSyntax(colonToken, baseKeyword, openParen, null, MissingToken(SyntaxKind.CloseParenToken));

        var (arguments, separators) = ParseArgumentList(ParseExpression);

        return new PowerShellBaseConstructorCallSyntax(colonToken, baseKeyword, openParen, ParserHelpers.Separated(arguments, separators), ExpectCharacter(')', SyntaxKind.CloseParenToken));
    }
}
