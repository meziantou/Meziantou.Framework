using System.Buffers;
using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;
using static Meziantou.Framework.Language.Xml.Syntax.InternalSyntax.XmlDiagnosticDescriptors;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Xml.Syntax.InternalSyntax;

/// <summary>Reads a document into green nodes, reporting what is wrong with it rather than throwing.</summary>
/// <remarks>
/// <para>
/// Whitespace is trivia only inside a tag. Between tags it is character data, which XML says is significant, so it
/// becomes an <see cref="XmlTextSyntax"/> of its own.
/// </para>
/// <para>
/// The checks are those of a non-validating processor: the well-formedness constraints of XML 1.0 and of Namespaces
/// in XML 1.0. The document type declaration is read down to its markup declarations, to know where it ends and which
/// general entities it declares, but what each markup declaration holds is not checked.
/// </para>
/// <para>
/// Recovery aims to keep the shape the author meant. A tag missing its <c>&gt;</c> still opens its element, text a
/// tag cannot use becomes skipped-text trivia inside that tag, and an end tag that matches an element further up
/// closes the elements left open in between.
/// </para>
/// </remarks>
internal sealed class LanguageParser : ICharacterDataReporter
{
    private const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespaceUri = "http://www.w3.org/2000/xmlns/";

    private static readonly TagDiagnostics ElementTagDiagnostics = new(UnexpectedTextInStartTag, MissingAttributeValue, UnquotedAttributeValue, UnterminatedAttributeValue, MissingWhitespaceBeforeAttribute);
    private static readonly TagDiagnostics DeclarationDiagnostics = new(UnexpectedTextInDeclaration, DeclarationMissingAttributeValue, DeclarationUnquotedAttributeValue, DeclarationUnterminatedAttributeValue, DeclarationMissingWhitespaceBeforeAttribute);

    /// <summary>The characters a public identifier may hold (the <c>PubidChar</c> production).</summary>
    private static readonly SearchValues<char> PublicIdentifierCharacters = SearchValues.Create(" \r\nabcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-'()+,./:=?;!*#@$_%");

    private readonly string _text;
    private readonly List<GreenNode?> _documentNodes = [];
    private readonly Stack<ElementBuilder> _elementStack = new();

    // How many of the open elements have each name, so that an end tag that matches none of them does not walk the stack.
    private readonly Dictionary<string, int> _openElementCounts = new(StringComparer.Ordinal);

    // The namespaces each prefix is bound to by the open elements, the innermost last.
    private readonly Dictionary<string, List<string>> _namespaceBindings = new(StringComparer.Ordinal);

    // What is wrong with the text read since the last node was built. Building a node takes them, see Finish.
    private readonly List<PendingDiagnostic> _pendingDiagnostics = [];

    // The characters XML does not allow, in the order of the text, and how many of them a node has taken.
    private readonly List<PendingDiagnostic> _invalidCharacters = [];
    private int _reportedInvalidCharacters;

    // Reused by every tag: the syntax list copies the attributes, and nothing keeps either list once the tag is built.
    private readonly List<GreenNode?> _attributes = [];
    private readonly List<AttributeInfo> _attributeInfos = [];

    // The content lists of the elements closed so far, cleared, for the elements opened next.
    private readonly Stack<List<GreenNode?>> _contentPool = new();

    private int _position;

    private bool _hasRootElement;
    private bool _hasDocumentType;
    private bool _hasMisplacedContent;
    private HashSet<string>? _declaredEntities;
    private bool _mayDeclareEntitiesElsewhere;

    public LanguageParser(SourceText source) => _text = source.Text;

    public XmlDocumentSyntax ParseDocument()
    {
        FindInvalidCharacters();

        while (!IsAtEnd)
        {
            if (Current != '<')
            {
                ParseText();
            }
            else if (Match("<!--"))
            {
                ParseComment();
            }
            else if (Match("<![CDATA["))
            {
                ParseCData();
            }
            else if (IsAtXmlDeclaration())
            {
                ParseDeclaration();
            }
            else if (Match("<?"))
            {
                ParseProcessingInstruction();
            }
            else if (MatchInsensitive("<!DOCTYPE"))
            {
                ParseDocumentType();
            }
            else if (Match("</"))
            {
                ParseEndTag();
            }
            else
            {
                ParseStartTagOrSkippedText();
            }
        }

        // An element the document never closed keeps everything read since its start tag, and is closed here without
        // an end tag so the text it covers is still accounted for.
        while (_elementStack.Count > 0)
        {
            CloseUnclosedElement();
        }

        // A document whose top level already holds something misplaced has been reported for that; saying the root
        // element is missing as well would only repeat it.
        if (!_hasRootElement && !_hasMisplacedContent)
        {
            AddDiagnostic(_text.Length, 0, MissingRootElement);
        }

        return Finish(new XmlDocumentSyntax(SyntaxFactory.List(CollectionsMarshal.AsSpan(_documentNodes)), SyntaxFactory.Token(SyntaxKind.EndOfFileToken)), start: 0);
    }

    private bool IsAtEnd => _position >= _text.Length;
    private char Current => _position < _text.Length ? _text[_position] : '\0';

    bool ICharacterDataReporter.IsEntityDeclared(string name) => _mayDeclareEntitiesElsewhere || (_declaredEntities?.Contains(name) ?? false);

    void ICharacterDataReporter.Report(int start, int length, DiagnosticDescriptor descriptor, params object?[] arguments) => AddDiagnostic(start, length, descriptor, arguments);

    /// <summary>Attaches to <paramref name="node"/> what is wrong with the text it covers and that no node below it took.</summary>
    /// <param name="node">The node, which covers the text up to the reading position.</param>
    /// <param name="start">Where the node starts, trivia included.</param>
    /// <param name="mark">How many of the pending diagnostics were there before the node, and belong to another one.</param>
    private TNode Finish<TNode>(TNode node, int start, int mark = 0)
        where TNode : GreenNode
    {
        while (_reportedInvalidCharacters < _invalidCharacters.Count && _invalidCharacters[_reportedInvalidCharacters].Start < _position)
        {
            _pendingDiagnostics.Add(_invalidCharacters[_reportedInvalidCharacters]);
            _reportedInvalidCharacters++;
        }

        if (_pendingDiagnostics.Count == mark)
            return node;

        var diagnostics = new SyntaxDiagnosticInfo[_pendingDiagnostics.Count - mark];
        for (var i = 0; i < diagnostics.Length; i++)
        {
            diagnostics[i] = _pendingDiagnostics[mark + i].ToInfo(start);
        }

        _pendingDiagnostics.RemoveRange(mark, diagnostics.Length);

        return (TNode)node.WithAdditionalDiagnostics(diagnostics);
    }

    /// <summary>Finds every run of UTF-16 units that is not an XML character, wherever it stands.</summary>
    private void FindInvalidCharacters()
    {
        var index = 0;
        while (true)
        {
            var start = CharacterData.IndexOfInvalidCharacter(_text, index);
            if (start < 0)
                return;

            index = start;
            do
            {
                index++;
            }
            while (index < _text.Length && CharacterData.IsInvalidUnit(_text, index));

            _invalidCharacters.Add(new(start, index - start, InvalidCharacter, [((int)_text[start]).ToString("X4", CultureInfo.InvariantCulture)]));
        }
    }

    private void ParseText()
    {
        var start = _position;
        var length = _text.AsSpan(_position).IndexOf('<');
        _position = length < 0 ? _text.Length : _position + length;

        // Outside the root element any text but whitespace is an error of its own, so what it holds is not examined.
        var value = CharacterData.Read(_text, start, _position, isAttribute: false, _elementStack.Count > 0 ? this : null);

        AddNode(new XmlTextSyntax(SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.TextToken, _text[start.._position], value)), start);
    }

    private void ParseComment()
    {
        var start = _position;
        AddNode(ReadComment(), start);
    }

    private XmlCommentSyntax ReadComment()
    {
        var (textStart, textEnd, terminated) = ReadDelimited("<!--", "-->", UnterminatedComment);
        var endToken = terminated ? SyntaxFactory.Token(SyntaxKind.XmlCommentEndToken) : SyntaxFactory.MissingToken(SyntaxKind.XmlCommentEndToken);

        var doubleHyphen = _text.IndexOf("--", textStart, textEnd - textStart, StringComparison.Ordinal);
        if (doubleHyphen >= 0)
        {
            AddDiagnostic(doubleHyphen, 2, DoubleHyphenInComment);
        }
        else if (terminated && textEnd > textStart && _text[textEnd - 1] == '-')
        {
            AddDiagnostic(textEnd - 1, 4, HyphenBeforeCommentEnd);
        }

        return new XmlCommentSyntax(SyntaxFactory.Token(SyntaxKind.XmlCommentStartToken), SyntaxFactory.Token(leading: null, SyntaxKind.CommentToken, _text[textStart..textEnd]), endToken);
    }

    private void ParseCData()
    {
        var start = _position;
        var (textStart, textEnd, terminated) = ReadDelimited("<![CDATA[", "]]>", UnterminatedCData);
        var endToken = terminated ? SyntaxFactory.Token(SyntaxKind.CDataEndToken) : SyntaxFactory.MissingToken(SyntaxKind.CDataEndToken);

        AddNode(new XmlCDataSectionSyntax(SyntaxFactory.Token(SyntaxKind.CDataStartToken), SyntaxFactory.Token(leading: null, SyntaxKind.CDataToken, _text[textStart..textEnd]), endToken), start);
    }

    /// <summary>Reads past a construct written as an opening delimiter, free text, and a closing delimiter.</summary>
    private (int TextStart, int TextEnd, bool Terminated) ReadDelimited(string startText, string endText, DiagnosticDescriptor unterminated)
    {
        var start = _position;
        var textStart = _position + startText.Length;
        var end = _text.IndexOf(endText, textStart, StringComparison.Ordinal);
        if (end < 0)
        {
            _position = _text.Length;
            AddDiagnostic(start, _position - start, unterminated);

            return (textStart, _position, false);
        }

        _position = end + endText.Length;

        return (textStart, end, true);
    }

    /// <summary>Determines whether the reading position is an XML declaration rather than a processing instruction.</summary>
    /// <remarks>
    /// Only a target of exactly <c>xml</c> is one. <c>&lt;?xml-stylesheet</c> is an ordinary processing instruction, and
    /// taking it for a declaration would lose the rest of the document.
    /// </remarks>
    private bool IsAtXmlDeclaration()
    {
        if (!MatchInsensitive("<?xml"))
            return false;

        var next = _position + "<?xml".Length;

        return next >= _text.Length || SyntaxFacts.IsWhitespace(_text[next]) || _text[next] == '?';
    }

    private void ParseDeclaration()
    {
        var start = _position;
        _position += "<?xml".Length;
        var startText = _text[start.._position];
        var startToken = SyntaxFactory.Token(leading: null, SyntaxKind.LessThanQuestionXmlToken, startText);

        if (!string.Equals(startText, "<?xml", StringComparison.Ordinal))
        {
            AddDiagnostic(start, startText.Length, DeclarationCase, startText);
        }

        // A byte order mark decoded into the text is not content, so a declaration right after one is still first.
        if (start != 0 && !(start == 1 && _text[0] == '\uFEFF'))
        {
            AddDiagnostic(start, startText.Length, MisplacedDeclaration);
        }

        var attributes = _attributes;
        var infos = _attributeInfos;
        attributes.Clear();
        infos.Clear();
        GreenToken endToken;
        while (true)
        {
            var tagEnd = _position;
            var mark = _pendingDiagnostics.Count;
            var trivia = LexTagTrivia(isDeclaration: true, "xml", out var followsSkippedText);
            if (Match("?>"))
            {
                _position += 2;
                endToken = SyntaxFactory.Token(trivia, SyntaxKind.QuestionGreaterThanToken);
                break;
            }

            if (IsAtEnd || Current == '<')
            {
                endToken = WithLeading(SyntaxFactory.MissingToken(SyntaxKind.QuestionGreaterThanToken), trivia);
                AddDiagnostic(start, tagEnd - start, UnterminatedDeclaration);
                break;
            }

            attributes.Add(Finish(ParseAttribute(trivia, DeclarationDiagnostics, followsSkippedText, out var info), tagEnd, mark));
            infos.Add(info with { FullStart = tagEnd });
        }

        ValidateDeclaration(start, infos);
        AddNode(new XmlDeclarationSyntax(startToken, SyntaxFactory.List(CollectionsMarshal.AsSpan(attributes)), endToken), start);
    }

    /// <summary>Checks the pseudo-attributes: a version, then optionally an encoding, then optionally standalone.</summary>
    private void ValidateDeclaration(int start, List<AttributeInfo> attributes)
    {
        if (attributes.Count == 0 || !string.Equals(attributes[0].Name, "version", StringComparison.Ordinal))
        {
            AddDiagnostic(start, "<?xml".Length, MissingVersion);
        }

        var stage = 0;
        for (var i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            var order = attribute.Name switch
            {
                "version" => 1,
                "encoding" => 2,
                "standalone" => 3,
                _ => 0,
            };

            if (order <= stage)
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, UnexpectedDeclarationAttribute, attribute.Name);
                continue;
            }

            stage = order;
            if (!attribute.HasValue)
                continue;

            // Pseudo-attribute values are literal: a reference in one is not resolved, so the raw text is what counts.
            var value = attribute.RawValue;
            switch (order)
            {
                case 1 when !IsVersionNumber(value):
                    AddAttributeDiagnostic(i, attribute.ValueStart, value.Length, InvalidVersion, value);
                    break;

                case 2 when !IsEncodingName(value):
                    AddAttributeDiagnostic(i, attribute.ValueStart, value.Length, InvalidEncoding, value);
                    break;

                case 3 when value is not ("yes" or "no"):
                    AddAttributeDiagnostic(i, attribute.ValueStart, value.Length, InvalidStandalone, value);
                    break;
            }
        }

        static bool IsVersionNumber(string value)
            => value.Length > 2 && value.StartsWith("1.", StringComparison.Ordinal) && !value.AsSpan(2).ContainsAnyExceptInRange('0', '9');

        static bool IsEncodingName(string value)
        {
            if (value.Length == 0 || !char.IsAsciiLetter(value[0]))
                return false;

            foreach (var character in value.AsSpan(1))
            {
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
                    return false;
            }

            return true;
        }
    }

    private void ParseProcessingInstruction()
    {
        var start = _position;
        AddNode(ReadProcessingInstruction(), start);
    }

    private XmlProcessingInstructionSyntax ReadProcessingInstruction()
    {
        var start = _position;
        _position += 2;
        var end = _text.IndexOf("?>", _position, StringComparison.Ordinal);
        var terminated = end >= 0;
        var limit = terminated ? end : _text.Length;

        var startToken = SyntaxFactory.Token(SyntaxKind.LessThanQuestionToken);
        var nameTrivia = LexWhitespaceTrivia(limit);
        var nameStart = _position;
        if (IsAtNameStart())
        {
            SkipNameCharacters(limit);
        }

        var target = _text[nameStart.._position];
        var nameToken = target.Length > 0
            ? SyntaxFactory.Token(nameTrivia, SyntaxKind.IdentifierToken, target)
            : WithLeading(SyntaxFactory.MissingToken(SyntaxKind.IdentifierToken), nameTrivia);

        if (target.Length == 0 || nameTrivia is not null)
        {
            AddDiagnostic(start, Math.Max(2, nameStart - start), MissingProcessingInstructionTarget);
        }

        if (string.Equals(target, "xml", StringComparison.OrdinalIgnoreCase))
        {
            AddDiagnostic(nameStart, target.Length, ReservedProcessingInstructionTarget, target);
        }
        else if (target.Contains(':', StringComparison.Ordinal))
        {
            AddDiagnostic(nameStart, target.Length, ColonInProcessingInstructionTarget);
        }

        // The data is everything up to the closing delimiter, except the whitespace separating it from the target.
        var dataTrivia = LexWhitespaceTrivia(limit);
        var dataStart = _position;
        if (target.Length > 0 && dataTrivia is null && dataStart < limit)
        {
            AddDiagnostic(nameStart, target.Length, MissingWhitespaceAfterTarget);
        }

        var dataToken = dataStart < limit
            ? SyntaxFactory.Token(dataTrivia, SyntaxKind.ProcessingInstructionDataToken, _text[dataStart..limit])
            : WithLeading(SyntaxFactory.MissingToken(SyntaxKind.ProcessingInstructionDataToken), dataTrivia);

        GreenToken endToken;
        if (terminated)
        {
            _position = end + 2;
            endToken = SyntaxFactory.Token(SyntaxKind.QuestionGreaterThanToken);
        }
        else
        {
            _position = _text.Length;
            endToken = SyntaxFactory.MissingToken(SyntaxKind.QuestionGreaterThanToken);
            AddDiagnostic(start, _position - start, UnterminatedProcessingInstruction);
        }

        return new XmlProcessingInstructionSyntax(startToken, nameToken, dataToken, endToken);
    }

    private void ParseDocumentType()
    {
        var start = _position;
        _position += "<!DOCTYPE".Length;
        var startText = _text[start.._position];
        var startToken = SyntaxFactory.Token(leading: null, SyntaxKind.DocumentTypeStartToken, startText);

        if (!string.Equals(startText, "<!DOCTYPE", StringComparison.Ordinal))
        {
            AddDiagnostic(start, startText.Length, DocumentTypeCase, startText);
        }

        if (_elementStack.Count > 0)
        {
            AddDiagnostic(start, startText.Length, DocumentTypeInsideElement);
        }
        else if (_hasRootElement)
        {
            AddDiagnostic(start, startText.Length, DocumentTypeAfterRootElement);
        }
        else if (_hasDocumentType)
        {
            AddDiagnostic(start, startText.Length, DuplicateDocumentType);
        }

        _hasDocumentType = true;
        _declaredEntities ??= new(StringComparer.Ordinal);

        var trivia = LexWhitespaceTrivia();
        var nameStart = _position;
        SkipNameCharacters();

        var name = _text[nameStart.._position];
        var nameToken = name.Length > 0
            ? SyntaxFactory.Token(trivia, SyntaxKind.IdentifierToken, name)
            : WithLeading(SyntaxFactory.MissingToken(SyntaxKind.IdentifierToken), trivia);

        if (name.Length == 0)
        {
            AddDiagnostic(start, startText.Length, MissingDocumentTypeName);
        }
        else if (trivia is null)
        {
            AddDiagnostic(start, startText.Length, MissingWhitespaceInDocumentType);
        }

        if (name.Length > 0)
        {
            if (!IsNameStart(nameStart))
            {
                AddDiagnostic(nameStart, name.Length, InvalidDocumentTypeName, name);
            }
            else if (!IsQualifiedName(name))
            {
                AddDiagnostic(nameStart, name.Length, InvalidQualifiedName, name);
            }
        }

        var contentStart = _position;
        var terminated = ReadDocumentTypeContent();
        var contentToken = SyntaxFactory.Token(leading: null, SyntaxKind.DocumentTypeContentToken, _text[contentStart.._position]);
        GreenToken greaterThanToken;
        if (terminated)
        {
            _position++;
            greaterThanToken = SyntaxFactory.Token(SyntaxKind.GreaterThanToken);
        }
        else
        {
            // A comment or a processing instruction that never ends takes the rest of the document, and is reported for it.
            if (!IsAtEnd || !_pendingDiagnostics.Exists(diagnostic => diagnostic.Descriptor == UnterminatedComment || diagnostic.Descriptor == UnterminatedProcessingInstruction))
            {
                AddDiagnostic(start, _position - start, UnterminatedDocumentType);
            }

            greaterThanToken = SyntaxFactory.MissingToken(SyntaxKind.GreaterThanToken);
        }

        AddNode(new XmlDocumentTypeSyntax(startToken, nameToken, contentToken, greaterThanToken), start);
    }

    /// <summary>Reads what follows the name of a document type declaration: an external identifier and an internal subset, both optional.</summary>
    /// <returns><see langword="true"/> at the <c>&gt;</c> that ends the declaration; <see langword="false"/> where a declaration without one stops, at the next tag or at the end of the text.</returns>
    private bool ReadDocumentTypeContent()
    {
        var hasExternalIdentifier = false;
        var hasInternalSubset = false;
        var hasUnexpectedText = false;
        while (true)
        {
            var hasWhitespace = SkipWhitespace();
            if (IsAtEnd || Current == '<')
                return false;

            if (Current == '>')
                return true;

            if (!hasExternalIdentifier && !hasInternalSubset && !hasUnexpectedText && (IsAtWord("SYSTEM") || IsAtWord("PUBLIC")))
            {
                hasExternalIdentifier = true;

                // Declarations in the external subset cannot be seen without reading it.
                _mayDeclareEntitiesElsewhere = true;
                if (!hasWhitespace)
                {
                    AddDiagnostic(_position, "SYSTEM".Length, MissingWhitespaceBeforeText, _text.Substring(_position, "SYSTEM".Length));
                }

                ReadExternalIdentifier();
                continue;
            }

            if (Current == '[' && !hasInternalSubset)
            {
                hasInternalSubset = true;
                _position++;
                if (!ReadInternalSubset())
                    return false;

                continue;
            }

            // The first text that cannot be there is the mistake, and what follows is most likely a part of it.
            var start = _position;
            if (Current is '"' or '\'')
            {
                _ = SkipDocumentTypeLiteral();
            }
            else
            {
                do
                {
                    _position++;
                }
                while (!IsAtEnd && !SyntaxFacts.IsWhitespace(Current) && Current is not ('<' or '>' or '"' or '\'' or '['));
            }

            if (!hasUnexpectedText)
            {
                hasUnexpectedText = true;
                AddDiagnostic(start, _position - start, UnexpectedTextInDocumentType, _text[start.._position]);
            }
        }
    }

    /// <summary>Reads <c>SYSTEM "uri"</c> or <c>PUBLIC "id" "uri"</c>.</summary>
    private void ReadExternalIdentifier()
    {
        var keywordStart = _position;
        var isPublic = Current == 'P';
        _position += "SYSTEM".Length;
        var keyword = _text[keywordStart.._position];
        if (!TryReadLiteral(keyword, out var literalStart))
            return;

        if (!isPublic)
            return;

        var identifier = _text.AsSpan(literalStart + 1, _position - literalStart - 2);
        var invalidCharacter = identifier.IndexOfAnyExcept(PublicIdentifierCharacters);
        if (invalidCharacter >= 0)
        {
            AddDiagnostic(literalStart + 1 + invalidCharacter, 1, InvalidPublicIdentifier);
        }

        _ = TryReadLiteral(keyword, out _);

        bool TryReadLiteral(string keyword, out int start)
        {
            var hasWhitespace = SkipWhitespace();
            start = _position;
            if (Current is not ('"' or '\''))
            {
                AddDiagnostic(keywordStart, keyword.Length, MissingExternalIdentifier, keyword);
                return false;
            }

            var isTerminated = SkipDocumentTypeLiteral();
            if (isTerminated && !hasWhitespace)
            {
                AddDiagnostic(start, _position - start, MissingWhitespaceBeforeText, _text[start.._position]);
            }

            return isTerminated;
        }
    }

    /// <summary>Advances past the literal at the reading position, outside of the internal subset.</summary>
    /// <remarks>
    /// A system identifier may hold a <c>&lt;</c>, but the quote that ends one is followed by the internal subset or by the
    /// end of the declaration. Any other quote after a <c>&lt;</c> is one of a tag: the literal was never closed, and
    /// stopping at that tag keeps the rest of the document out of the declaration.
    /// </remarks>
    /// <returns><see langword="false"/> when the literal was never closed.</returns>
    private bool SkipDocumentTypeLiteral()
    {
        var start = _position + 1;
        var length = _text.AsSpan(start).IndexOf(_text[_position]);
        if (length >= 0)
        {
            var next = start + length + 1;
            if (_text.AsSpan(start, length).Contains('<'))
            {
                while (next < _text.Length && SyntaxFacts.IsWhitespace(_text[next]))
                {
                    next++;
                }

                if (next < _text.Length && _text[next] is not ('>' or '['))
                {
                    length = -1;
                }
            }
        }

        if (length >= 0)
        {
            _position = start + length + 1;

            return true;
        }

        var tag = _text.AsSpan(start).IndexOf('<');
        _position = tag < 0 ? _text.Length : start + tag;

        return false;
    }

    /// <summary>Reads the internal subset, from the text after its <c>[</c> to the one after its <c>]</c>.</summary>
    /// <returns><see langword="false"/> when the subset, and so the declaration, stops at the next tag or at the end of the text.</returns>
    private bool ReadInternalSubset()
    {
        while (true)
        {
            _ = SkipWhitespace();
            if (IsAtEnd)
                return false;

            if (Current == ']')
            {
                _position++;

                return true;
            }

            if (Match("<!--"))
            {
                _ = ReadComment();
            }
            else if (Match("<?"))
            {
                _ = ReadProcessingInstruction();
            }
            else if (Match("<!"))
            {
                ReadMarkupDeclaration();
            }
            else if (Current == '<')
            {
                // The internal subset holds no tag, so this one is the content of the document.
                return false;
            }
            else if (Current == '>' && IsFollowedByTag(_position + 1))
            {
                AddDiagnostic(_position, 1, UnterminatedInternalSubset);

                return true;
            }
            else if (!TryReadParameterEntityReference())
            {
                var start = _position;
                do
                {
                    _position++;
                }
                while (!IsAtEnd && Current is not ('<' or '>' or ']' or '%'));

                var text = _text.AsSpan(start, _position - start).TrimEnd(" \t\r\n").ToString();
                AddDiagnostic(start, text.Length, UnexpectedTextInInternalSubset, text);
            }
        }
    }

    /// <summary>Reads a declaration of the internal subset, such as <c>&lt;!ENTITY name "value"&gt;</c>.</summary>
    /// <remarks>
    /// Only the names of the general entities it declares are read. A declaration without its <c>&gt;</c> stops at the
    /// <c>&lt;</c> of the next one or at the <c>]</c> that ends the subset, neither of which it can hold outside of a literal.
    /// </remarks>
    private void ReadMarkupDeclaration()
    {
        var start = _position;
        _position += "<!".Length;
        while (char.IsAsciiLetter(Current))
        {
            _position++;
        }

        var keyword = _text[start.._position];
        if (keyword is not ("<!ENTITY" or "<!ELEMENT" or "<!ATTLIST" or "<!NOTATION"))
        {
            AddDiagnostic(start, keyword.Length, UnknownMarkupDeclaration, keyword);
        }
        else if (!SkipWhitespace())
        {
            AddDiagnostic(start, keyword.Length, MissingWhitespaceAfterKeyword, keyword);
        }
        else if (keyword is "<!ENTITY" && IsAtNameStart())
        {
            // A parameter entity, written with a '%', is not one a document's content can refer to.
            var nameStart = _position;
            SkipNameCharacters();
            _declaredEntities!.Add(_text[nameStart.._position]);
        }

        while (!IsAtEnd)
        {
            switch (Current)
            {
                case '>':
                    _position++;
                    return;

                case '<' or ']':
                    AddDiagnostic(start, _position - start, UnterminatedMarkupDeclaration, keyword);
                    return;

                case '"' or '\'':
                    SkipMarkupDeclarationLiteral();
                    break;

                case '%' when TryReadParameterEntityReference():
                    break;

                default:
                    _position++;
                    break;
            }
        }
    }

    /// <summary>Advances past the literal at the reading position, or only past its quote when nothing closes it.</summary>
    /// <remarks>
    /// The value of an entity may hold any markup, but the quote that ends it is followed by whitespace or by the end of
    /// the declaration. When it is not, the literal was most likely never closed and the quote is one of the content.
    /// </remarks>
    private void SkipMarkupDeclarationLiteral()
    {
        var start = _position + 1;
        var length = _text.AsSpan(start).IndexOf(_text[_position]);
        var end = start + length + 1;
        var isTerminated = length >= 0
            && (end >= _text.Length || SyntaxFacts.IsWhitespace(_text[end]) || _text[end] == '>' || !_text.AsSpan(start, length).ContainsAny('<', '>'));

        if (!isTerminated)
        {
            AddDiagnostic(_position, 1, UnterminatedLiteral);
        }

        _position = isTerminated ? end : start;
    }

    private bool TryReadParameterEntityReference()
    {
        if (Current != '%' || !IsNameStart(_position + 1))
            return false;

        var position = _position;
        _position++;
        SkipNameCharacters();
        if (Current != ';')
        {
            _position = position;

            return false;
        }

        _position++;

        // A parameter entity reference can pull in declarations from anywhere.
        _mayDeclareEntitiesElsewhere = true;

        return true;
    }

    /// <summary>Determines whether the first thing after <paramref name="position"/>, besides whitespace, is a tag.</summary>
    private bool IsFollowedByTag(int position)
    {
        while (position < _text.Length && SyntaxFacts.IsWhitespace(_text[position]))
        {
            position++;
        }

        return position < _text.Length && _text[position] == '<' && IsNameStart(position + 1);
    }

    private bool IsAtWord(string word)
        => Match(word) && !(CharacterData.TryReadScalar(_text, _position + word.Length, _text.Length, out var scalar, out _) && SyntaxFacts.IsNameCharacter(scalar));

    private bool SkipWhitespace()
    {
        var start = _position;
        while (SyntaxFacts.IsWhitespace(Current))
        {
            _position++;
        }

        return _position > start;
    }

    private void ParseEndTag()
    {
        var start = _position;
        _position += 2;
        var lessThanSlashToken = SyntaxFactory.Token(SyntaxKind.LessThanSlashToken);

        var trivia = LexWhitespaceTrivia();
        var nameStart = _position;
        SkipNameCharacters();

        var name = _text[nameStart.._position];
        var nameToken = name.Length > 0
            ? SyntaxFactory.Token(trivia, SyntaxKind.IdentifierToken, name)
            : WithLeading(SyntaxFactory.MissingToken(SyntaxKind.IdentifierToken), trivia);

        // What is wrong with the tag itself is reported only when the tag goes on to close an element. One that does
        // not is skipped as a whole, and saying so covers it.
        PendingDiagnostic? problem = trivia is not null && name.Length > 0 ? new(start + 2, nameStart - start - 2, WhitespaceBeforeEndTagName, []) : null;

        // Whatever a malformed tag puts between the name and the '>' is kept rather than dropped, but it stops at a
        // '<', which can only be the next tag.
        var skippedTrivia = LexWhitespaceTrivia();
        var skippedStart = _position;
        while (!IsAtEnd && Current is not ('>' or '<'))
        {
            _position++;
        }

        GreenNode? skippedTokens = null;
        if (_position > skippedStart)
        {
            var skipped = _text[skippedStart.._position];
            skippedTokens = SyntaxFactory.Token(skippedTrivia, SyntaxKind.BadToken, skipped).AsSkippedText();
            problem ??= new(skippedStart, skipped.Length, UnexpectedTextInEndTag, [skipped, name]);
        }

        // Trivia the skipped tokens did not claim belongs to the '>', missing or not, so no character is lost.
        var greaterThanTrivia = skippedTokens is null ? skippedTrivia : null;
        GreenToken greaterThanToken;
        if (IsAtEnd || Current == '<')
        {
            problem ??= new(start, _position - start, UnterminatedEndTag, [name]);
            greaterThanToken = WithLeading(SyntaxFactory.MissingToken(SyntaxKind.GreaterThanToken), greaterThanTrivia);
        }
        else
        {
            _position++;
            greaterThanToken = SyntaxFactory.Token(greaterThanTrivia, SyntaxKind.GreaterThanToken);
        }

        if (name.Length == 0 || !_openElementCounts.TryGetValue(name, out var openCount) || openCount == 0)
        {
            if (name.Length == 0)
            {
                AddDiagnostic(start, _position - start, MissingEndTagName);
            }
            else if (_elementStack.Count == 0)
            {
                AddDiagnostic(start, _position - start, UnexpectedEndTag, name);
            }
            else
            {
                AddDiagnostic(start, _position - start, MismatchedEndTag, name, _elementStack.Peek().Name);
            }

            AddNode(SkippedText(start, _position), start);

            return;
        }

        if (problem is { } pending)
        {
            AddDiagnostic(pending.Start, pending.Length, pending.Descriptor, pending.Arguments);
        }

        var endTag = Finish(new XmlElementEndTagSyntax(lessThanSlashToken, nameToken, skippedTokens, greaterThanToken), start);

        // The end tag belongs to an element further up, so the ones opened since were never closed.
        while (!string.Equals(_elementStack.Peek().Name, name, StringComparison.Ordinal))
        {
            CloseUnclosedElement();
        }

        var element = PopElement();
        var node = new XmlElementSyntax(element.StartTag, SyntaxFactory.List(CollectionsMarshal.AsSpan(element.Content)), endTag);
        ReturnContent(element.Content);
        AddNode(node, element.Start);
    }

    private void PushElement(ElementBuilder element)
    {
        _elementStack.Push(element);
        CollectionsMarshal.GetValueRefOrAddDefault(_openElementCounts, element.Name, out _)++;
    }

    /// <summary>Takes the innermost open element off the stack, along with the prefixes it declares.</summary>
    private ElementBuilder PopElement()
    {
        var element = _elementStack.Pop();
        CollectionsMarshal.GetValueRefOrAddDefault(_openElementCounts, element.Name, out _)--;
        RemoveNamespaceBindings(element.NamespaceBindings);

        return element;
    }

    private void CloseUnclosedElement()
    {
        var unclosed = PopElement();
        AddDiagnostic(unclosed.Start, unclosed.StartTag.FullWidth, MissingEndTag, unclosed.Name);
        var node = new XmlElementSyntax(unclosed.StartTag, SyntaxFactory.List(CollectionsMarshal.AsSpan(unclosed.Content)), endTag: null);
        ReturnContent(unclosed.Content);
        AddNode(node, unclosed.Start);
    }

    private List<GreenNode?> RentContent() => _contentPool.TryPop(out var content) ? content : [];

    /// <summary>Puts back the content list of an element whose syntax is built: the syntax list copied what it held.</summary>
    private void ReturnContent(List<GreenNode?> content)
    {
        content.Clear();
        _contentPool.Push(content);
    }

    private void ParseStartTagOrSkippedText()
    {
        var start = _position;
        _position++;
        if (!IsAtNameStart())
        {
            // Not a tag. The text runs to a '>', but not past a '<', which is the next tag rather than part of this one.
            while (!IsAtEnd && Current is not ('>' or '<'))
            {
                _position++;
            }

            if (!IsAtEnd && Current == '>')
            {
                _position++;
            }

            var isLoneLessThan = start + 1 >= _text.Length || SyntaxFacts.IsWhitespace(_text[start + 1]);
            AddDiagnostic(start, _position - start, isLoneLessThan ? UnescapedLessThan : InvalidStartTag);
            AddNode(SkippedText(start, _position), start);

            return;
        }

        var lessThanToken = SyntaxFactory.Token(SyntaxKind.LessThanToken);
        var nameStart = _position;
        SkipNameCharacters();

        var name = _text[nameStart.._position];
        var nameToken = SyntaxFactory.Token(leading: null, SyntaxKind.IdentifierToken, name);
        var attributes = _attributes;
        var infos = _attributeInfos;
        attributes.Clear();
        infos.Clear();

        while (true)
        {
            var tagEnd = _position;
            var mark = _pendingDiagnostics.Count;
            var trivia = LexTagTrivia(isDeclaration: false, name, out var followsSkippedText);
            if (Match("/>"))
            {
                _position += 2;
                RemoveNamespaceBindings(ValidateElement(nameStart, name, infos));
                AddNode(new XmlEmptyElementSyntax(lessThanToken, nameToken, SyntaxFactory.List(CollectionsMarshal.AsSpan(attributes)), SyntaxFactory.Token(trivia, SyntaxKind.SlashGreaterThanToken)), start);

                return;
            }

            if (IsAtEnd || Current is '>' or '<')
            {
                GreenToken greaterThanToken;
                if (Current == '>' && !IsAtEnd)
                {
                    _position++;
                    greaterThanToken = SyntaxFactory.Token(trivia, SyntaxKind.GreaterThanToken);
                }
                else
                {
                    // The tag was never closed, but it still opens its element: what follows is most likely its content.
                    AddDiagnostic(start, tagEnd - start, UnterminatedStartTag, name);
                    greaterThanToken = WithLeading(SyntaxFactory.MissingToken(SyntaxKind.GreaterThanToken), trivia);
                }

                var namespaceBindings = ValidateElement(nameStart, name, infos);
                var startTag = Finish(new XmlElementStartTagSyntax(lessThanToken, nameToken, SyntaxFactory.List(CollectionsMarshal.AsSpan(attributes)), greaterThanToken), start);
                PushElement(new ElementBuilder(start, name, startTag, namespaceBindings, RentContent()));

                return;
            }

            attributes.Add(Finish(ParseAttribute(trivia, ElementTagDiagnostics, followsSkippedText, out var info), tagEnd, mark));
            infos.Add(info with { FullStart = tagEnd });
        }
    }

    private XmlAttributeSyntax ParseAttribute(GreenNode? leadingTrivia, TagDiagnostics diagnostics, bool followsSkippedText, out AttributeInfo info)
    {
        var nameStart = _position;
        SkipNameCharacters();

        var name = _text[nameStart.._position];
        var nameToken = SyntaxFactory.Token(leadingTrivia, SyntaxKind.IdentifierToken, name);

        // Skipped text right in front of the name has been reported already, and is the more useful thing to say.
        if (!followsSkippedText && nameStart > 0 && !SyntaxFacts.IsWhitespace(_text[nameStart - 1]))
        {
            AddDiagnostic(nameStart, name.Length, diagnostics.MissingWhitespace, name);
        }

        var nameEnd = _position;
        var equalsTrivia = LexWhitespaceTrivia();
        if (IsAtEnd || Current != '=')
        {
            // An attribute with no value at all. Rewinding leaves the whitespace for whatever comes next to claim.
            _position = nameEnd;
            AddDiagnostic(nameStart, name.Length, diagnostics.MissingValue, name);
            info = new AttributeInfo(nameStart, name, nameEnd, RawValue: "", Value: "", HasValue: false);

            return new XmlAttributeSyntax(
                nameToken,
                SyntaxFactory.MissingToken(SyntaxKind.EqualsToken),
                SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken),
                SyntaxFactory.MissingToken(SyntaxKind.AttributeValueToken),
                SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken));
        }

        _position++;
        var equalsToken = SyntaxFactory.Token(equalsTrivia, SyntaxKind.EqualsToken);
        var equalsEnd = _position;
        var valueTrivia = LexWhitespaceTrivia();

        if (!IsAtEnd && Current is '"' or '\'')
        {
            var quote = Current;
            var quoteKind = quote == '"' ? SyntaxKind.DoubleQuoteToken : SyntaxKind.SingleQuoteToken;
            _position++;
            var valueStart = _position;

            // A value runs to its closing quote. One that meets what looks like the next tag first was most likely
            // never closed, and stopping there keeps the rest of the document out of it.
            while (!IsAtEnd && Current != quote && !IsAtMarkupStart())
            {
                _position++;
            }

            var raw = _text[valueStart.._position];
            var value = CharacterData.Read(_text, valueStart, _position, isAttribute: true, this);
            var valueToken = SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.AttributeValueToken, raw, value);
            GreenToken endQuoteToken;
            if (!IsAtEnd && Current == quote)
            {
                _position++;
                endQuoteToken = SyntaxFactory.Token(quoteKind);
            }
            else
            {
                AddDiagnostic(valueStart - 1, raw.Length + 1, diagnostics.UnterminatedValue, name);
                endQuoteToken = SyntaxFactory.MissingToken(quoteKind);
            }

            info = new AttributeInfo(nameStart, name, valueStart, raw, value, HasValue: true);

            return new XmlAttributeSyntax(nameToken, equalsToken, SyntaxFactory.Token(valueTrivia, quoteKind), valueToken, endQuoteToken);
        }

        var unquotedStart = _position;
        while (!IsAtEnd && !SyntaxFacts.IsWhitespace(Current) && Current is not ('>' or '<') && !Match("/>") && !Match("?>"))
        {
            _position++;
        }

        if (_position == unquotedStart)
        {
            // Nothing that could be a value. Rewinding leaves the whitespace for whatever comes next to claim.
            _position = equalsEnd;
            AddDiagnostic(nameStart, name.Length, diagnostics.MissingValue, name);
            info = new AttributeInfo(nameStart, name, equalsEnd, RawValue: "", Value: "", HasValue: false);

            return new XmlAttributeSyntax(
                nameToken,
                equalsToken,
                SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken),
                SyntaxFactory.MissingToken(SyntaxKind.AttributeValueToken),
                SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken));
        }

        var unquoted = _text[unquotedStart.._position];
        AddDiagnostic(unquotedStart, unquoted.Length, diagnostics.UnquotedValue, name);
        var unquotedValue = CharacterData.Read(_text, unquotedStart, _position, isAttribute: true, this);
        info = new AttributeInfo(nameStart, name, unquotedStart, unquoted, unquotedValue, HasValue: true);

        return new XmlAttributeSyntax(
            nameToken,
            equalsToken,
            WithLeading(SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken), valueTrivia),
            SyntaxFactory.TokenWithValue(leading: null, SyntaxKind.AttributeValueToken, unquoted, unquotedValue),
            SyntaxFactory.MissingToken(SyntaxKind.DoubleQuoteToken));
    }

    /// <summary>
    /// Checks the constraints a start tag can break once all of it is read: unique attributes, and the Namespaces in
    /// XML rules for its names and declarations.
    /// </summary>
    /// <returns>
    /// The prefixes the tag declares, which are in scope until <see cref="RemoveNamespaceBindings"/> takes them, or
    /// <see langword="null"/> when it declares none.
    /// </returns>
    private Dictionary<string, string>? ValidateElement(int nameStart, string name, List<AttributeInfo> attributes)
    {
        Dictionary<string, string>? bindings = null;

        // Most tags have a handful of attributes, where comparing each pair costs less than hashing them.
        var seenNames = attributes.Count > 8 ? new HashSet<string>(StringComparer.Ordinal) : null;
        for (var i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            if (seenNames is null ? IsNameUsedBefore(attributes, i) : !seenNames.Add(attribute.Name))
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, DuplicateAttribute, attribute.Name);
            }

            if (!IsQualifiedName(attribute.Name))
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, InvalidQualifiedName, attribute.Name);
                continue;
            }

            if (!TryGetNamespaceDeclarationPrefix(attribute.Name, out var prefix) || !attribute.HasValue)
                continue;

            var namespaceUri = attribute.Value;
            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, XmlnsPrefixDeclaration);
                continue;
            }

            if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            {
                if (!string.Equals(namespaceUri, XmlNamespaceUri, StringComparison.Ordinal))
                {
                    AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, XmlPrefixBinding);
                }

                continue;
            }

            if (namespaceUri is XmlNamespaceUri or XmlnsNamespaceUri)
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, ReservedNamespace, namespaceUri, attribute.Name);
            }
            else if (prefix.Length > 0 && namespaceUri.Length == 0)
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, EmptyPrefixedNamespace, prefix);
            }

            bindings ??= new(StringComparer.Ordinal);
            bindings[prefix] = namespaceUri;
        }

        AddNamespaceBindings(bindings);

        if (!IsQualifiedName(name))
        {
            AddDiagnostic(nameStart, name.Length, InvalidQualifiedName, name);
        }
        else if (TryGetPrefix(name, out var elementPrefix))
        {
            if (string.Equals(elementPrefix, "xmlns", StringComparison.Ordinal))
            {
                AddDiagnostic(nameStart, name.Length, XmlnsElementPrefix);
            }
            else if (ResolvePrefix(elementPrefix) is null)
            {
                AddDiagnostic(nameStart, elementPrefix.Length, UndeclaredPrefix, elementPrefix);
            }
        }

        // Two attributes can share a namespace and a local name under different prefixes.
        Dictionary<(string NamespaceUri, string LocalName), string>? qualified = null;
        for (var i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            if (TryGetNamespaceDeclarationPrefix(attribute.Name, out _) || !IsQualifiedName(attribute.Name) || !TryGetPrefix(attribute.Name, out var attributePrefix))
                continue;

            var namespaceUri = ResolvePrefix(attributePrefix);
            if (namespaceUri is null)
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attributePrefix.Length, UndeclaredPrefix, attributePrefix);
                continue;
            }

            // An attribute repeated under the same prefix has been reported as a duplicate already.
            var expandedName = (namespaceUri, attribute.Name[(attributePrefix.Length + 1)..]);
            qualified ??= [];
            if (!qualified.TryAdd(expandedName, attribute.Name) && !string.Equals(qualified[expandedName], attribute.Name, StringComparison.Ordinal))
            {
                AddAttributeDiagnostic(i, attribute.NameStart, attribute.Name.Length, DuplicateExpandedAttribute, qualified[expandedName], attribute.Name);
            }
        }

        return bindings;

        static bool IsNameUsedBefore(List<AttributeInfo> attributes, int index)
        {
            for (var i = 0; i < index; i++)
            {
                if (string.Equals(attributes[i].Name, attributes[index].Name, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
    }

    private void AddNamespaceBindings(Dictionary<string, string>? bindings)
    {
        if (bindings is null)
            return;

        foreach (var (prefix, namespaceUri) in bindings)
        {
            if (!_namespaceBindings.TryGetValue(prefix, out var namespaceUris))
            {
                namespaceUris = [];
                _namespaceBindings.Add(prefix, namespaceUris);
            }

            namespaceUris.Add(namespaceUri);
        }
    }

    private void RemoveNamespaceBindings(Dictionary<string, string>? bindings)
    {
        if (bindings is null)
            return;

        foreach (var prefix in bindings.Keys)
        {
            var namespaceUris = _namespaceBindings[prefix];
            namespaceUris.RemoveAt(namespaceUris.Count - 1);
        }
    }

    /// <summary>Determines whether a name is a <c>QName</c>: at most one colon, with a name on each side of it.</summary>
    internal static bool IsQualifiedName(string name)
    {
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return true;

        if (colon == 0 || colon == name.Length - 1 || name.AsSpan(colon + 1).Contains(':'))
            return false;

        return CharacterData.TryReadScalar(name, colon + 1, name.Length, out var scalar, out _) && SyntaxFacts.IsNameStartCharacter(scalar);
    }

    private static bool TryGetPrefix(string name, out string prefix)
    {
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        prefix = colon > 0 ? name[..colon] : "";

        return colon > 0;
    }

    private static bool TryGetNamespaceDeclarationPrefix(string name, out string prefix)
    {
        if (string.Equals(name, "xmlns", StringComparison.Ordinal))
        {
            prefix = "";

            return true;
        }

        if (name.StartsWith("xmlns:", StringComparison.Ordinal))
        {
            prefix = name["xmlns:".Length..];

            return true;
        }

        prefix = "";

        return false;
    }

    private string? ResolvePrefix(string prefix)
    {
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return XmlNamespaceUri;

        return _namespaceBindings.TryGetValue(prefix, out var namespaceUris) && namespaceUris.Count > 0 ? namespaceUris[^1] : null;
    }

    private XmlSkippedTextSyntax SkippedText(int start, int end)
        => new(SyntaxFactory.BadToken(leading: null, _text[start..end]));

    /// <summary>Determines whether an XML name begins at the reading position.</summary>
    private bool IsAtNameStart() => IsNameStart(_position);

    private bool IsNameStart(int position) => CharacterData.TryReadScalar(_text, position, _text.Length, out var scalar, out _) && SyntaxFacts.IsNameStartCharacter(scalar);

    /// <summary>Determines whether the reading position is a '&lt;' that starts a tag, a comment, or the like.</summary>
    private bool IsAtMarkupStart()
    {
        if (Current != '<' || _position + 1 >= _text.Length)
            return false;

        return _text[_position + 1] is '/' or '!' or '?' || IsNameStart(_position + 1);
    }

    /// <summary>Advances past the name characters at the reading position.</summary>
    /// <remarks>
    /// A name character may sit outside the basic plane, so the scan moves in scalar values rather than in UTF-16
    /// units. It does not require the first one to be a name <em>start</em> character: a tag whose name begins with a
    /// digit is malformed, and reading it anyway is what keeps the document round-tripping.
    /// </remarks>
    private void SkipNameCharacters(int limit = int.MaxValue)
    {
        var end = Math.Min(limit, _text.Length);
        while (_position < end && CharacterData.TryReadScalar(_text, _position, end, out var scalar, out var length) && SyntaxFacts.IsNameCharacter(scalar))
        {
            _position += length;
        }
    }

    /// <summary>Claims the trivia at the reading position inside a tag: whitespace, and any text the tag cannot use.</summary>
    /// <remarks>
    /// Text is skipped up to whatever the tag can use again: whitespace, a name, the end of the tag, or a '&lt;',
    /// which starts the next tag. Keeping it as trivia keeps the element and everything else in its tag.
    /// </remarks>
    private GreenNode? LexTagTrivia(bool isDeclaration, string tagName, out bool endsWithSkippedText)
    {
        GreenNode? single = null;
        List<GreenNode?>? pieces = null;
        endsWithSkippedText = false;
        while (true)
        {
            if (LexWhitespace(ref single, ref pieces, _text.Length))
            {
                endsWithSkippedText = false;
            }

            if (IsAtEnd || IsAtTagContinuation(isDeclaration))
                break;

            var skippedStart = _position;
            do
            {
                _position++;
            }
            while (!IsAtEnd && !SyntaxFacts.IsWhitespace(Current) && !IsAtTagContinuation(isDeclaration));

            var skipped = _text[skippedStart.._position];
            if (isDeclaration)
            {
                AddDiagnostic(skippedStart, skipped.Length, UnexpectedTextInDeclaration, skipped);
            }
            else
            {
                AddDiagnostic(skippedStart, skipped.Length, UnexpectedTextInStartTag, skipped, tagName);
            }

            Append(ref single, ref pieces, SyntaxFactory.Trivia(SyntaxKind.SkippedTextTrivia, skipped).AsSkippedText());
            endsWithSkippedText = true;
        }

        return pieces is null ? single : SyntaxFactory.List(CollectionsMarshal.AsSpan(pieces));
    }

    private bool IsAtTagContinuation(bool isDeclaration)
    {
        if (Current == '<' || IsAtNameStart())
            return true;

        return isDeclaration ? Match("?>") : Current == '>' || Match("/>");
    }

    /// <summary>Claims the whitespace at the reading position, which inside a tag is trivia.</summary>
    private GreenNode? LexWhitespaceTrivia(int limit = int.MaxValue)
    {
        GreenNode? single = null;
        List<GreenNode?>? pieces = null;
        _ = LexWhitespace(ref single, ref pieces, Math.Min(limit, _text.Length));

        return pieces is null ? single : SyntaxFactory.List(CollectionsMarshal.AsSpan(pieces));
    }

    private bool LexWhitespace(ref GreenNode? single, ref List<GreenNode?>? pieces, int end)
    {
        var start = _position;
        while (_position < end && SyntaxFacts.IsWhitespace(_text[_position]))
        {
            var pieceStart = _position;
            SyntaxKind kind;
            if (_text[_position] is '\r' or '\n')
            {
                kind = SyntaxKind.EndOfLineTrivia;
                if (_text[_position] == '\r' && _position + 1 < end && _text[_position + 1] == '\n')
                {
                    _position++;
                }

                _position++;
            }
            else
            {
                kind = SyntaxKind.WhitespaceTrivia;
                while (_position < end && _text[_position] is ' ' or '\t')
                {
                    _position++;
                }
            }

            Append(ref single, ref pieces, SyntaxFactory.Trivia(kind, _text.AsSpan(pieceStart, _position - pieceStart)));
        }

        return _position > start;
    }

    private static void Append(ref GreenNode? single, ref List<GreenNode?>? pieces, GreenNode item)
    {
        if (single is null && pieces is null)
        {
            single = item;
        }
        else
        {
            pieces ??= [single];
            pieces.Add(item);
        }
    }

    /// <summary>Puts trivia in front of a token that was built without any, such as a missing one.</summary>
    private static GreenToken WithLeading(GreenToken token, GreenNode? leading)
        => leading is null ? token : new GreenToken(token.RawKind, token.Text, leading, trailingTrivia: null, isMissing: token.IsMissing);

    private void AddNode(GreenNode node, int start)
    {
        if (_elementStack.Count > 0)
        {
            _elementStack.Peek().Content.Add(Finish(node, start));

            return;
        }

        switch ((SyntaxKind)node.RawKind)
        {
            case SyntaxKind.XmlElement or SyntaxKind.XmlEmptyElement:
                if (_hasRootElement)
                {
                    var isEmpty = node.RawKind == (int)SyntaxKind.XmlEmptyElement;
                    var startTag = isEmpty ? node : node.GetSlot(0)!;
                    var name = ((GreenToken)startTag.GetSlot(1)!).Text;
                    AddDiagnostic(start, startTag.FullWidth, MultipleRootElements, name);
                }

                _hasRootElement = true;
                break;

            case SyntaxKind.XmlText:
                ReportTextOutsideRootElement(start, start + node.FullWidth);
                break;

            case SyntaxKind.XmlCDataSection:
                AddDiagnostic(start, node.FullWidth, CDataOutsideRootElement);
                _hasMisplacedContent = true;
                break;

            case SyntaxKind.XmlSkippedText:
                _hasMisplacedContent = true;
                break;
        }

        _documentNodes.Add(Finish(node, start));
    }

    /// <summary>Reports what a run of text between top-level nodes holds besides whitespace, which is all it may hold.</summary>
    private void ReportTextOutsideRootElement(int start, int end)
    {
        var first = start;
        while (first < end && (SyntaxFacts.IsWhitespace(_text[first]) || (first == 0 && _text[first] == '\uFEFF')))
        {
            first++;
        }

        if (first == end)
            return;

        var last = end;
        while (SyntaxFacts.IsWhitespace(_text[last - 1]))
        {
            last--;
        }

        AddDiagnostic(first, last - first, TextOutsideRootElement);
        _hasMisplacedContent = true;
    }

    private void AddDiagnostic(int start, int length, DiagnosticDescriptor descriptor, params object?[] arguments)
        => _pendingDiagnostics.Add(new(start, length, descriptor, arguments));

    /// <summary>Attaches a diagnostic to an attribute of the tag being read, which is already built.</summary>
    private void AddAttributeDiagnostic(int index, int start, int length, DiagnosticDescriptor descriptor, params object?[] arguments)
        => _attributes[index] = _attributes[index]!.WithAdditionalDiagnostics(new PendingDiagnostic(start, length, descriptor, arguments).ToInfo(_attributeInfos[index].FullStart));

    private bool Match(string token)
    {
        if (_position + token.Length > _text.Length)
            return false;

        return string.Compare(_text, _position, token, 0, token.Length, StringComparison.Ordinal) == 0;
    }

    private bool MatchInsensitive(string token)
    {
        if (_position + token.Length > _text.Length)
            return false;

        return string.Compare(_text, _position, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private readonly record struct AttributeInfo(int NameStart, string Name, int ValueStart, string RawValue, string Value, bool HasValue)
    {
        /// <summary>Gets where the attribute starts, including the trivia in front of its name.</summary>
        public int FullStart { get; init; }
    }

    /// <summary>A diagnostic waiting for the node it is about, positioned in the text.</summary>
    private readonly record struct PendingDiagnostic(int Start, int Length, DiagnosticDescriptor Descriptor, object?[] Arguments)
    {
        public SyntaxDiagnosticInfo ToInfo(int nodeStart) => new(Start - nodeStart, Length, Descriptor, Arguments);
    }

    private sealed record TagDiagnostics(
        DiagnosticDescriptor UnexpectedText,
        DiagnosticDescriptor MissingValue,
        DiagnosticDescriptor UnquotedValue,
        DiagnosticDescriptor UnterminatedValue,
        DiagnosticDescriptor MissingWhitespace);

    private readonly struct ElementBuilder(int start, string name, GreenNode startTag, Dictionary<string, string>? namespaceBindings, List<GreenNode?> content)
    {
        public int Start { get; } = start;
        public string Name { get; } = name;
        public GreenNode StartTag { get; } = startTag;
        public Dictionary<string, string>? NamespaceBindings { get; } = namespaceBindings;
        public List<GreenNode?> Content { get; } = content;
    }
}
