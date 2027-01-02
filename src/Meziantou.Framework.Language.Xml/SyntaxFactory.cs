using Meziantou.Framework.Language.InternalSyntax;
using Green = Meziantou.Framework.Language.Xml.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Xml;

/// <summary>Builds XML nodes, tokens, and trivia.</summary>
/// <remarks>
/// A node built here is not part of any document, so its span starts at zero. Putting it into a tree with
/// <see cref="SyntaxNodeExtensions.ReplaceNode{TRoot}(TRoot, SyntaxNode, SyntaxNode)"/> gives it a real position,
/// without re-reading any text.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Language.Xml.Tests/XmlSyntaxTreeTests.cs" ref:region="SyntaxFactory_XmlDocument" ref:dedent="true">
/// var node = SyntaxFactory.XmlEmptyElement("package", [SyntaxFactory.XmlAttribute("version", "1.0.0")]);
/// var document = SyntaxFactory.XmlDocument(node);
/// Assert.Equal("&lt;package version=\"1.0.0\" /&gt;", document.ToFullString());
/// </code>
/// </example>
public static class SyntaxFactory
{
    /// <summary>A single space.</summary>
    public static SyntaxTrivia Space => Whitespace(" ");

    /// <summary>A single tab.</summary>
    public static SyntaxTrivia Tab => Whitespace("\t");

    /// <summary>A Unix line break.</summary>
    public static SyntaxTrivia LineFeed => Trivia(SyntaxKind.EndOfLineTrivia, "\n");

    /// <summary>A Windows line break.</summary>
    public static SyntaxTrivia CarriageReturnLineFeed => Trivia(SyntaxKind.EndOfLineTrivia, "\r\n");

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia Whitespace(string text) => Trivia(SyntaxKind.WhitespaceTrivia, text);

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia EndOfLine(string text) => Trivia(SyntaxKind.EndOfLineTrivia, text);

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxTrivia Trivia(SyntaxKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SyntaxTrivia(token: default, Green.SyntaxFactory.Trivia(kind, text), position: 0, index: 0);
    }

    /// <summary>Creates a token of <paramref name="kind"/> spelled <paramref name="text"/>.</summary>
    /// <remarks>
    /// <paramref name="text"/> is written exactly as given, without checking that it is valid for a token of this kind.
    /// The <see cref="SyntaxToken.ValueText"/> of an attribute value or of character data is what an XML processor reads.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SyntaxToken Token(SyntaxKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var token = kind switch
        {
            SyntaxKind.AttributeValueToken => Green.SyntaxFactory.TokenWithValue(leading: null, kind, text, Green.CharacterData.Decode(text, isAttribute: true)),
            SyntaxKind.TextToken => Green.SyntaxFactory.TokenWithValue(leading: null, kind, text, Green.CharacterData.Decode(text, isAttribute: false)),
            _ => Green.SyntaxFactory.Token(leading: null, kind, text),
        };

        return new SyntaxToken(parent: null, token, position: 0, index: 0);
    }

    /// <summary>Creates a token of <paramref name="kind"/>, spelled the only way that kind can be.</summary>
    public static SyntaxToken Token(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.Token(kind), position: 0, index: 0);

    /// <summary>Creates a zero-width token standing in for one a document does not have.</summary>
    public static SyntaxToken MissingToken(SyntaxKind kind) => new(parent: null, Green.SyntaxFactory.MissingToken(kind), position: 0, index: 0);

    /// <summary>Creates a name token.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a qualified name (<c>name</c> or <c>prefix:name</c>).</exception>
    public static SyntaxToken Identifier(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsQualifiedName(name))
            throw new ArgumentException($"'{name}' is not a valid XML name.", nameof(name));

        return Token(SyntaxKind.IdentifierToken, name);
    }

    /// <summary>Creates an attribute value token, escaping what has to be escaped inside <paramref name="quote"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains a character XML does not allow.</exception>
    public static SyntaxToken AttributeValue(string value, char quote = '"')
    {
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfInvalidCharacter(value, nameof(value));

        var text = EscapeAttributeValue(value, quote);

        return new SyntaxToken(parent: null, Green.SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.AttributeValueToken, text, value), position: 0, index: 0);
    }

    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is <see langword="null"/>.</exception>
    public static XmlDocumentSyntax XmlDocument(params XmlNodeSyntax[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        return XmlDocument(new SyntaxList<XmlNodeSyntax>(nodes), Token(SyntaxKind.EndOfFileToken));
    }

    public static XmlDocumentSyntax XmlDocument(SyntaxList<XmlNodeSyntax> nodes, SyntaxToken endOfFileToken)
        => (XmlDocumentSyntax)new Green.XmlDocumentSyntax(nodes.Green, Required(endOfFileToken)).CreateRed();

    /// <summary>Creates an element with a start tag, content, and a matching end tag.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="content"/> is <see langword="null"/>.</exception>
    public static XmlElementSyntax XmlElement(string name, params XmlNodeSyntax[] content) => XmlElement(name, [], content);

    /// <summary>Creates an element with a start tag, content, and a matching end tag.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="attributes"/>, or <paramref name="content"/> is <see langword="null"/>.</exception>
    public static XmlElementSyntax XmlElement(string name, IEnumerable<XmlAttributeSyntax> attributes, IEnumerable<XmlNodeSyntax> content)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(content);

        return XmlElement(
            XmlElementStartTag(name, attributes),
            new SyntaxList<XmlNodeSyntax>(content),
            XmlElementEndTag(name));
    }

    public static XmlElementSyntax XmlElement(XmlElementStartTagSyntax startTag, SyntaxList<XmlNodeSyntax> content, XmlElementEndTagSyntax? endTag)
    {
        ArgumentNullException.ThrowIfNull(startTag);

        return (XmlElementSyntax)new Green.XmlElementSyntax(startTag.Green, content.Green, endTag?.Green).CreateRed();
    }

    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="attributes"/> is <see langword="null"/>.</exception>
    public static XmlElementStartTagSyntax XmlElementStartTag(string name, IEnumerable<XmlAttributeSyntax> attributes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attributes);

        return XmlElementStartTag(
            Token(SyntaxKind.LessThanToken),
            Identifier(name),
            new SyntaxList<XmlAttributeSyntax>(attributes.Select(SpaceBefore)),
            Token(SyntaxKind.GreaterThanToken));
    }

    public static XmlElementStartTagSyntax XmlElementStartTag(SyntaxToken lessThanToken, SyntaxToken nameToken, SyntaxList<XmlAttributeSyntax> attributes, SyntaxToken greaterThanToken)
        => (XmlElementStartTagSyntax)new Green.XmlElementStartTagSyntax(Required(lessThanToken), Required(nameToken), attributes.Green, Required(greaterThanToken)).CreateRed();

    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static XmlElementEndTagSyntax XmlElementEndTag(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return XmlElementEndTag(Token(SyntaxKind.LessThanSlashToken), Identifier(name), default, Token(SyntaxKind.GreaterThanToken));
    }

    public static XmlElementEndTagSyntax XmlElementEndTag(SyntaxToken lessThanSlashToken, SyntaxToken nameToken, SyntaxTokenList skippedTokens, SyntaxToken greaterThanToken)
        => (XmlElementEndTagSyntax)new Green.XmlElementEndTagSyntax(Required(lessThanSlashToken), Required(nameToken), skippedTokens.Node, Required(greaterThanToken)).CreateRed();

    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static XmlEmptyElementSyntax XmlEmptyElement(string name) => XmlEmptyElement(name, []);

    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="attributes"/> is <see langword="null"/>.</exception>
    public static XmlEmptyElementSyntax XmlEmptyElement(string name, IEnumerable<XmlAttributeSyntax> attributes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(attributes);

        return XmlEmptyElement(
            Token(SyntaxKind.LessThanToken),
            Identifier(name),
            new SyntaxList<XmlAttributeSyntax>(attributes.Select(SpaceBefore)),
            Token(SyntaxKind.SlashGreaterThanToken).WithLeadingTrivia(Space));
    }

    public static XmlEmptyElementSyntax XmlEmptyElement(SyntaxToken lessThanToken, SyntaxToken nameToken, SyntaxList<XmlAttributeSyntax> attributes, SyntaxToken slashGreaterThanToken)
        => (XmlEmptyElementSyntax)new Green.XmlEmptyElementSyntax(Required(lessThanToken), Required(nameToken), attributes.Green, Required(slashGreaterThanToken)).CreateRed();

    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    public static XmlAttributeSyntax XmlAttribute(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        return XmlAttribute(
            Identifier(name),
            Token(SyntaxKind.EqualsToken),
            Token(SyntaxKind.DoubleQuoteToken),
            AttributeValue(value),
            Token(SyntaxKind.DoubleQuoteToken));
    }

    public static XmlAttributeSyntax XmlAttribute(SyntaxToken nameToken, SyntaxToken equalsToken, SyntaxToken startQuoteToken, SyntaxToken valueToken, SyntaxToken endQuoteToken)
        => (XmlAttributeSyntax)new Green.XmlAttributeSyntax(Required(nameToken), Required(equalsToken), Required(startQuoteToken), Required(valueToken), Required(endQuoteToken)).CreateRed();

    /// <summary>Creates character data written <paramref name="text"/>.</summary>
    /// <remarks>
    /// <paramref name="text"/> is written exactly as given, so a reference it holds stays a reference; the node's
    /// <see cref="XmlTextSyntax.Value"/> is what that text reads as. Use <see cref="XmlTextValue"/> to escape a text.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static XmlTextSyntax XmlText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return XmlText(TextToken(text));
    }

    /// <summary>Creates character data that reads as <paramref name="value"/>, escaping what has to be escaped.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains a character XML does not allow.</exception>
    public static XmlTextSyntax XmlTextValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return XmlText(TextValueToken(value));
    }

    public static XmlTextSyntax XmlText(SyntaxToken textToken) => (XmlTextSyntax)new Green.XmlTextSyntax(Required(textToken)).CreateRed();

    /// <summary>Creates a comment.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains <c>--</c>, ends with <c>-</c>, or contains a character XML does not allow.</exception>
    public static XmlCommentSyntax XmlComment(string text) => XmlComment(Token(SyntaxKind.XmlCommentStartToken), CommentText(text), Token(SyntaxKind.XmlCommentEndToken));

    public static XmlCommentSyntax XmlComment(SyntaxToken startCommentToken, SyntaxToken textToken, SyntaxToken endCommentToken)
        => (XmlCommentSyntax)new Green.XmlCommentSyntax(Required(startCommentToken), Required(textToken), Required(endCommentToken)).CreateRed();

    /// <summary>Creates a CDATA section.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="text"/> contains <c>]]&gt;</c>, which ends a section, or a character XML does not allow.</exception>
    public static XmlCDataSectionSyntax XmlCDataSection(string text) => XmlCDataSection(Token(SyntaxKind.CDataStartToken), CDataText(text), Token(SyntaxKind.CDataEndToken));

    public static XmlCDataSectionSyntax XmlCDataSection(SyntaxToken startCDataToken, SyntaxToken textToken, SyntaxToken endCDataToken)
        => (XmlCDataSectionSyntax)new Green.XmlCDataSectionSyntax(Required(startCDataToken), Required(textToken), Required(endCDataToken)).CreateRed();

    /// <exception cref="ArgumentNullException"><paramref name="version"/> is <see langword="null"/>.</exception>
    public static XmlDeclarationSyntax XmlDeclaration(string version = "1.0", string? encoding = null, string? standalone = null)
    {
        ArgumentNullException.ThrowIfNull(version);

        var attributes = new List<XmlAttributeSyntax> { SpaceBefore(XmlAttribute("version", version)) };
        if (!string.IsNullOrEmpty(encoding))
        {
            attributes.Add(SpaceBefore(XmlAttribute("encoding", encoding)));
        }

        if (!string.IsNullOrEmpty(standalone))
        {
            attributes.Add(SpaceBefore(XmlAttribute("standalone", standalone)));
        }

        return XmlDeclaration(
            Token(SyntaxKind.LessThanQuestionXmlToken, "<?xml"),
            new SyntaxList<XmlAttributeSyntax>(attributes),
            Token(SyntaxKind.QuestionGreaterThanToken));
    }

    public static XmlDeclarationSyntax XmlDeclaration(SyntaxToken startDeclarationToken, SyntaxList<XmlAttributeSyntax> attributes, SyntaxToken endDeclarationToken)
        => (XmlDeclarationSyntax)new Green.XmlDeclarationSyntax(Required(startDeclarationToken), attributes.Green, Required(endDeclarationToken)).CreateRed();

    /// <summary>Creates a processing instruction.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="target"/> is not a name, contains a colon, or is the reserved <c>xml</c>; or <paramref name="data"/> starts
    /// with whitespace, which XML reads as part of what separates it from the target, or contains <c>?&gt;</c>, which ends an
    /// instruction, or a character XML does not allow.
    /// </exception>
    public static XmlProcessingInstructionSyntax XmlProcessingInstruction(string target, string? data)
    {
        return XmlProcessingInstruction(
            Token(SyntaxKind.LessThanQuestionToken),
            ProcessingInstructionTarget(target),
            ProcessingInstructionData(data),
            Token(SyntaxKind.QuestionGreaterThanToken));
    }

    public static XmlProcessingInstructionSyntax XmlProcessingInstruction(SyntaxToken startProcessingInstructionToken, SyntaxToken nameToken, SyntaxToken dataToken, SyntaxToken endProcessingInstructionToken)
        => (XmlProcessingInstructionSyntax)new Green.XmlProcessingInstructionSyntax(Required(startProcessingInstructionToken), Required(nameToken), Required(dataToken), Required(endProcessingInstructionToken)).CreateRed();

    /// <summary>Creates a document type declaration.</summary>
    /// <param name="name">The name of the root element.</param>
    /// <param name="value">What follows the name, such as <c>SYSTEM "a.dtd"</c>, written exactly as given. It may start with the name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a valid XML name.</exception>
    public static XmlDocumentTypeSyntax XmlDocumentType(string name, string? value = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        // Value holds everything the declaration carries, which begins with the name. A value that already starts
        // with the name is the whole content; one that does not is what follows it.
        var content = string.IsNullOrEmpty(value) ? "" : StartsWithName(value, name) ? value[name.Length..] : " " + value;

        return XmlDocumentType(
            Token(SyntaxKind.DocumentTypeStartToken, "<!DOCTYPE"),
            Identifier(name).WithLeadingTrivia(Space),
            Token(SyntaxKind.DocumentTypeContentToken, content),
            Token(SyntaxKind.GreaterThanToken));
    }

    public static XmlDocumentTypeSyntax XmlDocumentType(SyntaxToken startDocumentTypeToken, SyntaxToken nameToken, SyntaxToken contentToken, SyntaxToken greaterThanToken)
        => (XmlDocumentTypeSyntax)new Green.XmlDocumentTypeSyntax(Required(startDocumentTypeToken), Required(nameToken), Required(contentToken), Required(greaterThanToken)).CreateRed();

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static XmlSkippedTextSyntax XmlSkippedText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return XmlSkippedText(new SyntaxTokenList([Token(SyntaxKind.BadToken, text)]));
    }

    public static XmlSkippedTextSyntax XmlSkippedText(SyntaxTokenList tokens)
        => (XmlSkippedTextSyntax)new Green.XmlSkippedTextSyntax(tokens.Node).CreateRed();

    /// <summary>Determines whether <paramref name="value"/> begins with <paramref name="name"/> as a whole word.</summary>
    internal static bool StartsWithName(string value, string name)
    {
        if (name.Length == 0 || !value.StartsWith(name, StringComparison.Ordinal))
            return false;

        return value.Length == name.Length || char.IsWhiteSpace(value[name.Length]);
    }

    /// <summary>Creates a character data token whose value is what <paramref name="text"/> reads as.</summary>
    internal static SyntaxToken TextToken(string text) => Token(SyntaxKind.TextToken, text);

    /// <summary>Creates a character data token that reads as <paramref name="value"/>.</summary>
    internal static SyntaxToken TextValueToken(string value)
    {
        ThrowIfInvalidCharacter(value, nameof(value));

        return new SyntaxToken(parent: null, Green.SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.TextToken, EscapeText(value), value), position: 0, index: 0);
    }

    /// <summary>Creates the text of a comment, refusing the one that would end it.</summary>
    internal static SyntaxToken CommentText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains("--", StringComparison.Ordinal) || text is [.., '-'])
            throw new ArgumentException("A comment cannot contain '--' nor end with '-'.", nameof(text));

        ThrowIfInvalidCharacter(text, nameof(text));

        return Token(SyntaxKind.CommentToken, text);
    }

    /// <summary>Creates the text of a CDATA section, refusing the one that would end it.</summary>
    internal static SyntaxToken CDataText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains("]]>", StringComparison.Ordinal))
            throw new ArgumentException("A CDATA section cannot contain ']]>'. Split the text into two sections, or use character data.", nameof(text));

        ThrowIfInvalidCharacter(text, nameof(text));

        return Token(SyntaxKind.CDataToken, text);
    }

    internal static SyntaxToken ProcessingInstructionTarget(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!IsQualifiedName(target) || target.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException($"'{target}' is not a valid processing instruction target.", nameof(target));

        if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The processing instruction target '{target}' is reserved.", nameof(target));

        return Token(SyntaxKind.IdentifierToken, target);
    }

    /// <summary>Creates the data of a processing instruction, separated from its target by a space.</summary>
    /// <remarks>An instruction carrying no data is written without one, which is also how the parser reads it back.</remarks>
    internal static SyntaxToken ProcessingInstructionData(string? data)
    {
        if (string.IsNullOrEmpty(data))
            return MissingToken(SyntaxKind.ProcessingInstructionDataToken);

        if (data[0] is ' ' or '\t' or '\r' or '\n')
            throw new ArgumentException("The data of a processing instruction cannot start with whitespace, which separates it from the target.", nameof(data));

        if (data.Contains("?>", StringComparison.Ordinal))
            throw new ArgumentException("The data of a processing instruction cannot contain '?>'.", nameof(data));

        ThrowIfInvalidCharacter(data, nameof(data));

        return Token(SyntaxKind.ProcessingInstructionDataToken, data).WithLeadingTrivia(Space);
    }

    /// <summary>Determines whether <paramref name="name"/> is a <c>QName</c>: a name with at most one prefix.</summary>
    private static bool IsQualifiedName(string name)
    {
        if (name.Length == 0 || !Green.LanguageParser.IsQualifiedName(name))
            return false;

        var position = 0;
        while (position < name.Length)
        {
            if (!Green.CharacterData.TryReadScalar(name, position, name.Length, out var scalar, out var length))
                return false;

            if (position == 0 ? !SyntaxFacts.IsNameStartCharacter(scalar) : !SyntaxFacts.IsNameCharacter(scalar))
                return false;

            position += length;
        }

        return true;
    }

    private static void ThrowIfInvalidCharacter(string value, string parameterName)
    {
        var index = Green.CharacterData.IndexOfInvalidCharacter(value, 0);
        if (index >= 0)
            throw new ArgumentException($"The character U+{(int)value[index]:X4} is not allowed in XML.", parameterName);
    }

    /// <summary>Escapes what character data cannot hold literally.</summary>
    /// <remarks>A carriage return is written as a character reference: written literally, XML reads it back as a line feed.</remarks>
    private static string EscapeText(string value)
    {
        if (!value.AsSpan().ContainsAny("&<>\r"))
            return value;

        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\r", "&#xD;", StringComparison.Ordinal);
    }

    /// <summary>Escapes what an attribute value cannot hold literally.</summary>
    /// <remarks>
    /// Besides the markup characters and the quote in use, a tab, a line feed and a carriage return are written as
    /// character references: written literally, XML reads each of them back as a space.
    /// </remarks>
    private static string EscapeAttributeValue(string value, char quote)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var replacement = value[i] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' when quote == '"' => "&quot;",
                '\'' when quote == '\'' => "&apos;",
                '\t' => "&#x9;",
                '\n' => "&#xA;",
                '\r' => "&#xD;",
                _ => null,
            };

            if (replacement is null)
            {
                builder?.Append(value[i]);
            }
            else
            {
                builder ??= new StringBuilder(value.Length + 16).Append(value, 0, i);
                builder.Append(replacement);
            }
        }

        return builder?.ToString() ?? value;
    }

    private static XmlAttributeSyntax SpaceBefore(XmlAttributeSyntax attribute)
        => attribute.NameToken.HasLeadingTrivia ? attribute : attribute.WithLeadingTrivia(Space);

    /// <summary>Unwraps a token that a node requires, rejecting the default one no factory should produce.</summary>
    private static GreenNode Required(SyntaxToken token)
        => token.Node ?? throw new ArgumentException("A required token was not given.", nameof(token));
}
