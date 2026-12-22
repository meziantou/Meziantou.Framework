using System.Text;
using Green = Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Ini;

/// <summary>Builds INI nodes, tokens, and trivia.</summary>
/// <remarks>
/// <para>
/// A node built here is not part of any document, so its span starts at zero. Putting it into a tree with
/// <see cref="SyntaxNodeExtensions.ReplaceNode{TRoot}(TRoot, SyntaxNode, SyntaxNode)"/> gives it a real position,
/// without re-reading any text.
/// </para>
/// <para>
/// The methods that take a key, a section name, or a value check that the text reads back as that same key, name, or
/// value, so an edit cannot change the rest of the document. Without <see cref="IniParseOptions"/>, they check it
/// whatever <see cref="IniParseOptions.InlineComments"/> is, and <see cref="Value(string)"/> quotes a value that would
/// not read back otherwise. With options, they check it the way a document read with those options reads it, and quote
/// only what those options require.
/// </para>
/// </remarks>
public static class SyntaxFactory
{
    /// <summary>Options under which <c>;</c> and <c>#</c> start a comment anywhere, the strictest way to read a line.</summary>
    internal static readonly IniParseOptions StrictOptions = new() { InlineComments = IniInlineCommentMode.Anywhere };

    private const string ByteOrderMark = "\ufeff";

    /// <summary>A single space.</summary>
    public static SyntaxTrivia Space => Whitespace(" ");

    /// <summary>A single tab.</summary>
    public static SyntaxTrivia Tab => Whitespace("\t");

    /// <summary>A Unix line break.</summary>
    public static SyntaxTrivia LineFeed => Trivia(SyntaxKind.EndOfLineTrivia, "\n");

    /// <summary>A Windows line break.</summary>
    public static SyntaxTrivia CarriageReturnLineFeed => Trivia(SyntaxKind.EndOfLineTrivia, "\r\n");

    /// <remarks>A byte order mark, which only the start of a document can hold, is whitespace of its own.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is empty or holds something other than whitespace.</exception>
    public static SyntaxTrivia Whitespace(string text) => Trivia(SyntaxKind.WhitespaceTrivia, text);

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not <c>\n</c>, <c>\r\n</c>, or <c>\r</c>.</exception>
    public static SyntaxTrivia EndOfLine(string text) => Trivia(SyntaxKind.EndOfLineTrivia, text);

    /// <summary>Creates comment trivia.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not an INI comment.</exception>
    public static SyntaxTrivia Comment(string text) => Trivia(SyntaxKind.CommentTrivia, text);

    /// <summary>Creates trivia of the given kind.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not trivia of that kind, or <paramref name="kind"/> is not a kind of trivia.</exception>
    public static SyntaxTrivia Trivia(SyntaxKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var isValid = kind switch
        {
            SyntaxKind.WhitespaceTrivia => text is ByteOrderMark || (text.Length > 0 && text.All(Green.Lexer.IsWhitespace)),
            SyntaxKind.EndOfLineTrivia => text is "\n" or "\r\n" or "\r",
            SyntaxKind.CommentTrivia => text is [';' or '#', ..] && text.AsSpan().IndexOfAny('\r', '\n') < 0,
            _ => throw new ArgumentException($"{kind} is not a kind of trivia.", nameof(kind)),
        };

        if (!isValid)
            throw new ArgumentException(kind == SyntaxKind.CommentTrivia ? "An INI comment starts with ';' or '#' and does not span lines." : $"The text is not {kind}.", nameof(text));

        return new SyntaxTrivia(default, Green.SyntaxFactory.Trivia(kind, text), position: 0, index: 0);
    }

    public static SyntaxTriviaList TriviaList() => default;
    public static SyntaxTriviaList TriviaList(SyntaxTrivia trivia) => TriviaList([trivia]);
    public static SyntaxTriviaList TriviaList(params SyntaxTrivia[] trivia) => TriviaList((IEnumerable<SyntaxTrivia>)trivia);

    /// <exception cref="ArgumentNullException"><paramref name="trivia"/> is <see langword="null"/>.</exception>
    public static SyntaxTriviaList TriviaList(IEnumerable<SyntaxTrivia> trivia)
    {
        ArgumentNullException.ThrowIfNull(trivia);

        return new SyntaxTriviaList(default, SyntaxTriviaList.ToGreen(trivia), position: 0, index: 0);
    }

    /// <summary>Creates a token whose text is fixed by its kind, such as a bracket or separator.</summary>
    public static SyntaxToken Token(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.Token(kind), position: 0, index: 0);

    /// <summary>Creates a token with trivia on either side.</summary>
    public static SyntaxToken Token(SyntaxTriviaList leading, SyntaxKind kind, SyntaxTriviaList trailing)
        => new(parent: null, Green.SyntaxFactory.Token(leading.Node, kind, trailing.Node), position: 0, index: 0);

    /// <summary>Creates a zero-width token standing in for one the text does not have.</summary>
    public static SyntaxToken MissingToken(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.MissingToken(kind), position: 0, index: 0);

    /// <summary>Creates a token holding text the parser could make no sense of.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxToken BadToken(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxToken(parent: null, Green.SyntaxFactory.BadToken(leading: null, text, trailing: null), position: 0, index: 0);
    }

    /// <summary>Creates a key token written exactly as <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> would not read back as this key: it is empty, starts with <c>[</c>, <c>;</c>, or <c>#</c>,
    /// has whitespace around it, or holds <c>=</c>, <c>:</c>, <c>;</c>, <c>#</c>, or a line break.
    /// </exception>
    public static SyntaxToken Key(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return TryKey(text, StrictOptions) ?? throw new ArgumentException($"'{text}' cannot be written as an INI key.", nameof(text));
    }

    /// <summary>Creates a key token written exactly as <paramref name="text"/>, for a document read with <paramref name="options"/>.</summary>
    /// <remarks>
    /// A key may hold <c>;</c> and <c>#</c> where <paramref name="options"/> do not read them as the start of a comment,
    /// such as <c>C#</c> when <see cref="IniParseOptions.InlineComments"/> is <see cref="IniInlineCommentMode.AfterWhitespace"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> would not read back as this key under <paramref name="options"/>: it is empty, starts with
    /// <c>[</c>, <c>;</c>, or <c>#</c>, has whitespace around it, holds <c>=</c>, a <c>:</c> that would be the
    /// separator, or a line break, or holds a <c>;</c> or <c>#</c> that would start a comment. In the git dialect, a key is a
    /// letter followed by letters, digits, and <c>-</c>.
    /// </exception>
    public static SyntaxToken Key(string text, IniParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);

        return TryKey(text, options) ?? throw new ArgumentException($"'{text}' cannot be written as an INI key with these options.", nameof(text));
    }

    /// <summary>Creates a section name token written exactly as <paramref name="text"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> would not read back as this name: it is empty, has whitespace around it, or holds a
    /// <c>]</c> that nothing but whitespace follows, <c>;</c>, <c>#</c>, or a line break.
    /// </exception>
    public static SyntaxToken SectionName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return TrySectionName(text, StrictOptions) ?? throw new ArgumentException($"'{text}' cannot be written as an INI section name.", nameof(text));
    }

    /// <summary>Creates a section name token written exactly as <paramref name="text"/>, for a document read with <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> would not read back as this name under <paramref name="options"/>: it is empty, has
    /// whitespace around it, holds a <c>]</c> that nothing but whitespace or a comment would follow, or a line break, or holds
    /// a <c>;</c> or <c>#</c> that would start a comment. In the git dialect, the name is letters, digits, and <c>-</c>, then
    /// an optional <c>.</c> and any subsection.
    /// </exception>
    public static SyntaxToken SectionName(string text, IniParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);

        return TrySectionName(text, options) ?? throw new ArgumentException($"'{text}' cannot be written as an INI section name with these options.", nameof(text));
    }

    /// <summary>Creates a value token that reads back as <paramref name="value"/>, in quotes when it has to be.</summary>
    /// <remarks>
    /// A value is quoted when it would otherwise lose part of itself: whitespace around it, a <c>;</c> or <c>#</c> that
    /// could start a comment, or a quote it starts with, which a quote in the comment after it could otherwise close. It
    /// is put in double quotes, or in single quotes when it holds a double quote.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="value"/> holds a line break, or needs quotes and holds both kinds of quote.
    /// </exception>
    public static SyntaxToken Value(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return ValueLine(value, StrictOptions, isContinuation: false)
            ?? throw new ArgumentException("The value cannot be written as an INI value: it holds a line break, or needs quotes and holds both kinds of quote.", nameof(value));
    }

    /// <summary>Creates a value token that reads back as <paramref name="value"/> in a document read with <paramref name="options"/>.</summary>
    /// <remarks>
    /// The value is quoted only when it would otherwise lose part of itself under <paramref name="options"/>, and never when
    /// <see cref="IniParseOptions.AllowQuotedValues"/> is <see langword="false"/>, since quotes are then part of the value.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="value"/> holds a line break, or cannot be written so that <paramref name="options"/> read it back:
    /// it needs quotes and they are not allowed, or it holds both kinds of quote.
    /// </exception>
    public static SyntaxToken Value(string value, IniParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        return ValueLine(value, options, isContinuation: false)
            ?? throw new ArgumentException("The value cannot be written as an INI value with these options: it holds a line break, needs quotes they do not allow, or needs quotes and holds both kinds of quote.", nameof(value));
    }

    /// <summary>Creates a value token written exactly as <paramref name="text"/>, quotes included.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="text"/> would not read back as one value: it has whitespace around it, a line break, or a
    /// <c>;</c> or <c>#</c> outside quotes.
    /// </exception>
    public static SyntaxToken RawValue(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Lex(text, Green.LexerMode.Value, SyntaxKind.ValueToken, StrictOptions, rejectCommentStart: true) ?? throw new ArgumentException($"'{text}' cannot be written as an INI value.", nameof(text));
    }

    public static SyntaxTokenList TokenList() => default;
    public static SyntaxTokenList TokenList(SyntaxToken token) => TokenList([token]);
    public static SyntaxTokenList TokenList(params SyntaxToken[] tokens) => TokenList((IEnumerable<SyntaxToken>)tokens);

    /// <exception cref="ArgumentNullException"><paramref name="tokens"/> is <see langword="null"/>.</exception>
    public static SyntaxTokenList TokenList(IEnumerable<SyntaxToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        return new SyntaxTokenList(tokens);
    }

    public static SyntaxList<TNode> List<TNode>()
        where TNode : IniSyntaxNode
        => default;

    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is <see langword="null"/>.</exception>
    public static SyntaxList<TNode> List<TNode>(IEnumerable<TNode> nodes)
        where TNode : IniSyntaxNode
        => new(nodes);

    public static SyntaxList<TNode> SingletonList<TNode>(TNode node)
        where TNode : IniSyntaxNode
        => new(node);

    /// <summary>Creates a document from <paramref name="entries"/>, ending the line of each that does not end its own.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is <see langword="null"/>.</exception>
    public static IniDocumentSyntax IniDocument(params IniEntrySyntax[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return IniDocument(List(entries.Select(entry => EndLine(entry, LineFeed, replaceLineBreaks: false, IniParseOptions.Default))), Token(SyntaxKind.EndOfFileToken));
    }

    /// <summary>Creates a document from <paramref name="entries"/>, ending the line of each one that another follows.</summary>
    /// <remarks>
    /// An entry followed by <see cref="IniSkippedTextSyntax"/> is left as it is, since that text is the rest of its line. The
    /// entries keep the text they were built with, whichever options that was for: give these options to
    /// <see cref="IniSyntaxTree.Create(IniDocumentSyntax, IniParseOptions?, string?)"/> to read the document with them.
    /// </remarks>
    public static IniDocumentSyntax IniDocument(SyntaxList<IniEntrySyntax> entries, SyntaxToken endOfFileToken)
        => IniDocument(entries, endOfFileToken, options: null);

    internal static IniDocumentSyntax IniDocument(SyntaxList<IniEntrySyntax> entries, SyntaxToken endOfFileToken, IniParseOptions? options)
        => (IniDocumentSyntax)Green.IniDocumentSyntax.Create(entries.Green, endOfFileToken.Node ?? Green.SyntaxFactory.Token(SyntaxKind.EndOfFileToken), options).CreateRed();

    /// <summary>Creates a section header such as <c>[database]</c>, ending with a line feed like every line of a document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> cannot be written as a section name; see <see cref="SectionName(string)"/>.</exception>
    public static IniSectionSyntax IniSection(string name) => IniSection(SectionName(name));

    /// <summary>Creates a section header such as <c>[database]</c> for a document read with <paramref name="options"/>, ending with a line feed like every line of a document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> cannot be written as a section name; see <see cref="SectionName(string, IniParseOptions)"/>.</exception>
    public static IniSectionSyntax IniSection(string name, IniParseOptions options) => IniSection(SectionName(name, options), options);

    internal static IniSectionSyntax IniSection(SyntaxToken nameToken, IniParseOptions? options = null)
        => IniSection(Token(SyntaxKind.OpenBracketToken), nameToken, Token(TriviaList(), SyntaxKind.CloseBracketToken, TriviaList(LineFeed)), options);

    public static IniSectionSyntax IniSection(SyntaxToken openBracketToken, SyntaxToken nameToken, SyntaxToken closeBracketToken)
        => IniSection(openBracketToken, nameToken, closeBracketToken, options: null);

    internal static IniSectionSyntax IniSection(SyntaxToken openBracketToken, SyntaxToken nameToken, SyntaxToken closeBracketToken, IniParseOptions? options)
        => (IniSectionSyntax)new Green.IniSectionSyntax(Required(openBracketToken, SyntaxKind.OpenBracketToken), Required(nameToken, SyntaxKind.KeyToken), Required(closeBracketToken, SyntaxKind.CloseBracketToken), options).CreateRed();

    /// <summary>Creates <c>key=value</c>, quoting <paramref name="value"/> when it has to be, and ending with a line feed like every line of a document.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> cannot be written as a key, or <paramref name="value"/> as a value; see <see cref="Key(string)"/> and <see cref="Value(string)"/>.
    /// </exception>
    public static IniPropertySyntax IniProperty(string key, string value) => IniProperty(Key(key), Token(SyntaxKind.EqualsToken), Value(value).WithTrailingTrivia(LineFeed));

    /// <summary>
    /// Creates <c>key=value</c> for a document read with <paramref name="options"/>, quoting <paramref name="value"/> only
    /// when they require it, and ending with a line feed like every line of a document.
    /// </summary>
    /// <remarks>
    /// When <see cref="IniParseOptions.AllowMultilineValues"/> is <see langword="true"/>, a value with line breaks continues
    /// on the lines below the key, indented by four spaces. Its lines are joined with <c>\n</c> when it is read back,
    /// whichever of <c>\r\n</c>, <c>\r</c>, or <c>\n</c> separated them.
    /// </remarks>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> cannot be written as a key, or <paramref name="value"/> as a value under <paramref name="options"/>;
    /// see <see cref="Key(string)"/> and <see cref="Value(string, IniParseOptions)"/>. A value with line breaks cannot end
    /// with an empty line.
    /// </exception>
    public static IniPropertySyntax IniProperty(string key, string value, IniParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        var keyToken = Key(key);
        var (valueToken, continuations) = ValueLines(value, options, "    ", LineFeed, nameof(value));

        return IniProperty(keyToken, Token(SyntaxKind.EqualsToken), valueToken, TokenList(continuations), options);
    }

    /// <exception cref="ArgumentException"><paramref name="separatorToken"/> is neither <c>=</c> nor <c>:</c>.</exception>
    public static IniPropertySyntax IniProperty(SyntaxToken keyToken, SyntaxToken separatorToken, SyntaxToken valueToken)
        => IniProperty(keyToken, separatorToken, valueToken, default);

    /// <summary>Creates a property whose value continues on the lines of <paramref name="continuationTokens"/>.</summary>
    /// <remarks>
    /// Each continuation token is a <see cref="SyntaxKind.ValueToken"/> for one line, whose leading trivia holds the blank
    /// lines and comment lines in front of it and its indentation. Only a document read with
    /// <see cref="IniParseOptions.AllowMultilineValues"/> reads them back as part of the value.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="separatorToken"/> is neither <c>=</c> nor <c>:</c>, or one of <paramref name="continuationTokens"/>
    /// is not a <see cref="SyntaxKind.ValueToken"/>.
    /// </exception>
    public static IniPropertySyntax IniProperty(SyntaxToken keyToken, SyntaxToken separatorToken, SyntaxToken valueToken, SyntaxTokenList continuationTokens)
        => IniProperty(keyToken, separatorToken, valueToken, continuationTokens, options: null);

    /// <param name="keyToken">The key.</param>
    /// <param name="separatorToken">The separator.</param>
    /// <param name="valueToken">The first line of the value.</param>
    /// <param name="continuationTokens">The lines the value continues on.</param>
    /// <param name="options">The options the tokens are written for, or <see langword="null"/> when they were built without any.</param>
    internal static IniPropertySyntax IniProperty(SyntaxToken keyToken, SyntaxToken separatorToken, SyntaxToken valueToken, SyntaxTokenList continuationTokens, IniParseOptions? options)
    {
        var separatorKind = separatorToken.Kind();
        if (separatorKind is not (SyntaxKind.EqualsToken or SyntaxKind.ColonToken))
            throw new ArgumentException("An INI property separator is '=' or ':'.", nameof(separatorToken));

        if (continuationTokens.Any(token => !token.IsKind(SyntaxKind.ValueToken)))
            throw new ArgumentException("An INI value continues on value tokens.", nameof(continuationTokens));

        return (IniPropertySyntax)new Green.IniPropertySyntax(Required(keyToken, SyntaxKind.KeyToken), separatorToken.Node!, Required(valueToken, SyntaxKind.ValueToken), continuationTokens.Node, options).CreateRed();
    }

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSkippedTextSyntax IniSkippedText(string text) => IniSkippedText(TokenList(BadToken(text)));

    public static IniSkippedTextSyntax IniSkippedText(SyntaxTokenList tokens)
        => (IniSkippedTextSyntax)new Green.IniSkippedTextSyntax(tokens.Node).CreateRed();

    /// <summary>Parses <paramref name="text"/> into a tree.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseSyntaxTree(string text, string? path = null) => IniSyntaxTree.ParseText(text, path);

    /// <summary>Parses <paramref name="text"/> into a tree.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniSyntaxTree ParseSyntaxTree(string text, IniParseOptions? options, string? path = null) => IniSyntaxTree.ParseText(text, options, path);

    /// <summary>Parses <paramref name="text"/> and returns its root.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniDocumentSyntax ParseDocument(string text) => IniSyntaxTree.ParseText(text).GetRoot();

    /// <summary>Parses <paramref name="text"/> and returns its root.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static IniDocumentSyntax ParseDocument(string text, IniParseOptions? options) => IniSyntaxTree.ParseText(text, options).GetRoot();

    /// <summary>Determines whether the two nodes have the same structure and text.</summary>
    public static bool AreEquivalent(IniSyntaxNode? oldNode, IniSyntaxNode? newNode)
        => oldNode is null ? newNode is null : oldNode.IsEquivalentTo(newNode);

    /// <summary>Returns <paramref name="entry"/> ending with a line break, which every entry of a document but the last needs.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="endOfLine">The line break to end it with.</param>
    /// <param name="replaceLineBreaks">Whether the line breaks it already has are replaced by <paramref name="endOfLine"/>, so that it matches the document it goes into.</param>
    /// <param name="options">The options of the document it goes into.</param>
    internal static IniEntrySyntax EndLine(IniEntrySyntax entry, SyntaxTrivia endOfLine, bool replaceLineBreaks, IniParseOptions options)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (replaceLineBreaks)
        {
            var text = endOfLine.ToFullString();
            var others = entry.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia) && !string.Equals(trivia.ToFullString(), text, StringComparison.Ordinal)).ToArray();
            if (others.Length > 0)
            {
                entry = entry.ReplaceTrivia(others, (_, _) => endOfLine);
            }
        }

        if (Green.IniDocumentSyntax.EndsItsLine(entry.Green, options))
            return entry;

        return (IniEntrySyntax)Green.IniDocumentSyntax.EndLine(entry.Green, endOfLine.UnderlyingNode!, options).CreateRed();
    }

    /// <summary>Gets the first line break of the document holding <paramref name="node"/>, or a line feed when it has none.</summary>
    internal static SyntaxTrivia GetEndOfLine(SyntaxNode node)
    {
        var root = node.AncestorsAndSelf().Last();
        var endOfLine = root.DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        if (endOfLine.RawKind != 0)
            return endOfLine;

        // A line feed after the carriage return that ends the only line of a git file makes this line break.
        return root is IniDocumentSyntax { Options.IsGit: true } && root.ToFullString() is [.., '\r'] ? CarriageReturnLineFeed : LineFeed;
    }

    /// <summary>Splits <paramref name="value"/> at its line breaks: <c>\r\n</c>, <c>\r</c>, or <c>\n</c>.</summary>
    internal static string[] SplitLines(string value) => value.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);

    /// <summary>Writes a value that may have line breaks as the tokens of its lines, each ending with <paramref name="endOfLine"/>.</summary>
    /// <param name="value">The value.</param>
    /// <param name="options">The options of the document it goes into.</param>
    /// <param name="indentation">The whitespace in front of each line the value continues on.</param>
    /// <param name="endOfLine">The line break ending each line, and making each blank line.</param>
    /// <param name="parameterName">The name of the parameter <paramref name="value"/> came from.</param>
    /// <exception cref="ArgumentException">The value cannot be written so that <paramref name="options"/> read it back.</exception>
    internal static (SyntaxToken First, SyntaxToken[] Continuations) ValueLines(string value, IniParseOptions options, string indentation, SyntaxTrivia endOfLine, string parameterName)
    {
        var result = TryValueLines(value, options, indentation, endOfLine, out var error);
        return result ?? throw new ArgumentException(error, parameterName);
    }

    /// <summary>Writes a value that may have line breaks as the tokens of its lines, or says why it cannot.</summary>
    /// <remarks>
    /// The lines are split at <c>\r\n</c>, <c>\r</c>, and <c>\n</c>, and a document joins them with <c>\n</c> when it reads
    /// them back.
    /// </remarks>
    internal static (SyntaxToken First, SyntaxToken[] Continuations)? TryValueLines(string value, IniParseOptions options, string indentation, SyntaxTrivia endOfLine, out string? error)
    {
        if (options.WritesLineBreaksAsEscapes)
        {
            if (ValueLine(value, options, isContinuation: false) is not { } line)
            {
                error = "The value cannot be written as an INI value with these options.";
                return null;
            }

            error = null;
            return (line.WithTrailingTrivia(endOfLine), []);
        }

        var lines = SplitLines(value);
        if (lines.Length > 1 && !options.EffectiveAllowMultilineValues)
        {
            error = "The value holds a line break, which a document read without AllowMultilineValues cannot read back.";
            return null;
        }

        // configparser drops the empty lines at the end of a value, and so does this parser, as they continue nothing.
        if (lines.Length > 1 && lines[^1].Length == 0)
        {
            error = "A value with line breaks cannot end with an empty line.";
            return null;
        }

        if (ValueLine(lines[0], options, isContinuation: false) is not { } first)
        {
            error = $"'{lines[0]}' cannot be written as an INI value with these options.";
            return null;
        }

        var continuations = new List<SyntaxToken>();
        var leading = new List<SyntaxTrivia>();
        foreach (var line in lines.AsSpan(1))
        {
            if (line.Length == 0)
            {
                leading.Add(endOfLine);
                continue;
            }

            if (ValueLine(line, options, isContinuation: true) is not { } token)
            {
                error = $"'{line}' cannot be written as a line of an INI value with these options.";
                return null;
            }

            leading.Add(Whitespace(indentation));
            continuations.Add(token.WithLeadingTrivia(leading).WithTrailingTrivia(endOfLine));
            leading.Clear();
        }

        error = null;
        return (first.WithTrailingTrivia(endOfLine), [.. continuations]);
    }

    /// <summary>Writes one line of a value so that <paramref name="options"/> read it back, quoted if it has to be and they allow it.</summary>
    /// <param name="value">The line.</param>
    /// <param name="options">The options of the document it goes into.</param>
    /// <param name="isContinuation">Whether the line starts a line of its own, where <c>;</c> and <c>#</c> always start a comment.</param>
    internal static SyntaxToken? ValueLine(string value, IniParseOptions options, bool isContinuation)
    {
        if (options.IsGit)
            return GitValue(value, options);

        if (options.EffectiveAllowEscapes)
            return EscapedValueLine(value, options, isContinuation);

        if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            return null;

        // A value is read after whitespace, so a comment character it starts with would start a comment there, unless
        // comments never start after a value begins. A line of its own is a comment whatever the mode.
        var rejectCommentStart = isContinuation || options.InlineComments != IniInlineCommentMode.None;
        var quote = value.Contains('"', StringComparison.Ordinal) ? '\'' : '"';

        // A quote at the start of a value is closed by the next one on the line, which could be in the comment after it,
        // so such a value is quoted when it can be.
        if (options.AllowQuotedValues && value is ['"' or '\'', ..] && LexValue(quote + value + quote, value, options, rejectCommentStart) is { } quoted)
            return quoted;

        if (LexValue(value, value, options, rejectCommentStart) is { } token)
            return token;

        if (!options.AllowQuotedValues)
            return null;

        return LexValue(quote + value + quote, value, options, rejectCommentStart);
    }

    /// <summary>Writes a value of the generic dialect with <see cref="IniParseOptions.AllowEscapes"/>, escaping what would not read back otherwise.</summary>
    /// <remarks>
    /// Backslashes, line breaks, null characters, and a quote the value starts with are always escaped. Then <c>;</c> and
    /// <c>#</c> are escaped if they would start a comment, and the value is quoted if it has whitespace around it.
    /// </remarks>
    private static SyntaxToken? EscapedValueLine(string value, IniParseOptions options, bool isContinuation)
    {
        var rejectCommentStart = isContinuation || options.InlineComments != IniInlineCommentMode.None;
        if (LexValue(Escape(value, escapeCommentStart: false, quote: null), value, options, rejectCommentStart) is { } plain)
            return plain;

        if (LexValue(Escape(value, escapeCommentStart: true, quote: null), value, options, rejectCommentStart) is { } escaped)
            return escaped;

        if (!options.AllowQuotedValues)
            return null;

        return LexValue('"' + Escape(value, escapeCommentStart: false, quote: '"') + '"', value, options, rejectCommentStart);

        static string Escape(string value, bool escapeCommentStart, char? quote)
        {
            var builder = new StringBuilder(value.Length + 2);
            for (var i = 0; i < value.Length; i++)
            {
                var current = value[i];
                switch (current)
                {
                    case '\\':
                        builder.Append(@"\\");
                        break;
                    case '\n':
                        builder.Append(@"\n");
                        break;
                    case '\r':
                        builder.Append(@"\r");
                        break;
                    case '\0':
                        builder.Append(@"\0");
                        break;
                    case ';' or '#' when escapeCommentStart:
                    case '"' or '\'' when current == quote || (quote is null && i == 0):
                        builder.Append('\\').Append(current);
                        break;
                    default:
                        builder.Append(current);
                        break;
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>Writes a value of the git dialect as git writes it: escaped, and in quotes when it has a space around it or holds a <c>;</c>, a <c>#</c>, or a carriage return.</summary>
    /// <remarks>
    /// Git has no escape for a carriage return, and writes one as it is, in quotes. A tab and a line feed are always
    /// escaped, so only a space or a carriage return can be lost at the ends of the value.
    /// </remarks>
    private static SyntaxToken? GitValue(string value, IniParseOptions options)
    {
        var needsQuotes = value is [' ', ..] or [.., ' '] || value.AsSpan().IndexOfAny(';', '#', '\r') >= 0;
        var builder = new StringBuilder(value.Length + 2);
        if (needsQuotes)
        {
            builder.Append('"');
        }

        foreach (var current in value)
        {
            switch (current)
            {
                case '\\' or '"':
                    builder.Append('\\').Append(current);
                    break;
                case '\n':
                    builder.Append(@"\n");
                    break;
                case '\t':
                    builder.Append(@"\t");
                    break;
                case '\b':
                    builder.Append(@"\b");
                    break;
                default:
                    builder.Append(current);
                    break;
            }
        }

        if (needsQuotes)
        {
            builder.Append('"');
        }

        return LexValue(builder.ToString(), value, options, rejectCommentStart: true);
    }

    /// <summary>Reads <paramref name="text"/> as a value, and returns its token when it reads back as <paramref name="value"/>.</summary>
    private static SyntaxToken? LexValue(string text, string value, IniParseOptions options, bool rejectCommentStart)
        => Lex(text, Green.LexerMode.Value, SyntaxKind.ValueToken, options, rejectCommentStart) is { } lexed && lexed.ValueText == value ? lexed : null;

    /// <summary>Determines whether a line of a value, with the trivia around it, reads back as <paramref name="value"/>.</summary>
    /// <remarks>The trivia after a value can change how it is read: a quote in a comment could close one the value starts with.</remarks>
    /// <param name="token">The line, with the trivia it has in the document.</param>
    /// <param name="options">The options of the document.</param>
    /// <param name="isContinuation">Whether the line continues a value, so that its leading trivia starts a line.</param>
    /// <param name="value">What the line should read back as.</param>
    /// <param name="allowDiagnostics">Whether a mistake in the line, such as an escape git does not know, is accepted when it does not change the value.</param>
    internal static bool ReadsBackAs(SyntaxToken token, IniParseOptions options, bool isContinuation, string value, bool allowDiagnostics = false)
    {
        var lexer = new Green.Lexer(SourceText.From(token.ToFullString()), options);
        var lexed = lexer.Lex(isContinuation ? Green.LexerMode.ValueContinuation : Green.LexerMode.Value);

        return lexed.RawKind == (int)SyntaxKind.ValueToken
            && (allowDiagnostics || lexer.Diagnostics.Count == 0)
            && lexed.GetLeadingTriviaWidth() == token.LeadingTrivia.FullSpan.Length
            && string.Equals(lexed.Text, token.Text, StringComparison.Ordinal)
            && string.Equals(lexed.ValueText, value, StringComparison.Ordinal);
    }

    internal static SyntaxToken? TryKey(string text, IniParseOptions options)
        => Lex(text, Green.LexerMode.LineStart, SyntaxKind.KeyToken, options, rejectCommentStart: true);

    /// <summary>Determines whether a document read with <paramref name="options"/> reads <paramref name="text"/> as this key, even if it reports it.</summary>
    internal static bool KeyReadsBack(string text, IniParseOptions options)
        => Lex(text, Green.LexerMode.LineStart, SyntaxKind.KeyToken, options, rejectCommentStart: true, allowDiagnostics: true) is not null;

    /// <summary>Writes a section name so that a document read with <paramref name="options"/> reads it back, or returns <see langword="null"/>.</summary>
    /// <remarks>In the git dialect, <c>remote.origin</c> is written <c>remote "origin"</c>, as git writes it.</remarks>
    internal static SyntaxToken? TrySectionName(string text, IniParseOptions options)
    {
        var written = text;
        if (options.IsGit && text.IndexOf('.', StringComparison.Ordinal) is var dot and >= 0)
        {
            var subsection = text[(dot + 1)..].Replace(@"\", @"\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            written = text[..dot] + " \"" + subsection + "\"";
        }

        return Lex(written, Green.LexerMode.SectionName, SyntaxKind.KeyToken, options, rejectCommentStart: true) is { } token && token.ValueText == text ? token : null;
    }

    /// <summary>Reads <paramref name="text"/> as the name of a header, even if it is reported, or returns <see langword="null"/> when the name would not be the whole text.</summary>
    internal static SyntaxToken? ReadSectionName(string text, IniParseOptions options)
        => Lex(text, Green.LexerMode.SectionName, SyntaxKind.KeyToken, options, rejectCommentStart: true, allowDiagnostics: true);

    /// <summary>Reads <paramref name="text"/> as <paramref name="mode"/> would, and returns the token if it is the whole text and nothing else.</summary>
    private static SyntaxToken? Lex(string text, Green.LexerMode mode, SyntaxKind kind, IniParseOptions options, bool rejectCommentStart, bool allowDiagnostics = false)
    {
        // A section name can hold a ']', so where it ends depends on the one that closes the header.
        var lexer = new Green.Lexer(SourceText.From(mode == Green.LexerMode.SectionName ? text + "]" : text), options);
        var token = lexer.Lex(mode);
        if (token.RawKind != (int)kind || (!allowDiagnostics && lexer.Diagnostics.Count > 0) || token.LeadingTrivia is not null || token.TrailingTrivia is not null || token.Width != text.Length)
            return null;

        if (rejectCommentStart && text is [';' or '#', ..])
            return null;

        return new SyntaxToken(parent: null, token, position: 0, index: 0);
    }

    private static Meziantou.Framework.Language.InternalSyntax.GreenNode Required(SyntaxToken token, SyntaxKind kind)
        => token.Node ?? Green.SyntaxFactory.MissingToken(kind);
}
