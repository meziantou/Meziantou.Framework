using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Reads the elements, the attributes and the texts of an XML document with their positions in its text. <c>System.Xml.XmlReader</c>
/// is not used because every save checks its XMP packet, and the gain maps of JPEG files are described in one: a trimmed application
/// would always keep it, with the HTTP client it refers to.
/// </summary>
/// <remarks>
/// It accepts the documents that <c>XmlReader</c> accepts with its default settings (DTDs prohibited, names of XML 1.0 fourth edition,
/// namespaces), and gives the same names, namespaces and values. The only known differences are two malformed documents that <c>XmlReader</c>
/// accepts: a version that only starts with 1.0, and a character reference far above U+10FFFF, which it takes for another character. The document is untrusted: the time is linear in its
/// length, and the nesting is kept in a list.
/// </remarks>
internal sealed class XmlScanner
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    private const string Whitespace = " \t\r\n";
    private const int NoNamespaceId = 0;
    private const int XmlnsNamespaceId = 2;
    private const int UndeclaredId = -1;

    // Attributes are compared two by two up to this count, then with a set
    private const int MaxComparedAttributes = 8;

    // The characters that no part of a document can have; the text has no unpaired surrogate
    private static readonly SearchValues<char> InvalidCharacters = SearchValues.Create("\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u000B\u000C\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F\uFFFE\uFFFF");

    private readonly string _text;
    private readonly bool _isFragment;
    private readonly List<OpenElement> _elements = [];
    private readonly List<Attribute> _attributes = [];

    // The namespaces, and the one that each prefix has in the current scope. Closing an element restores the previous ones.
    private readonly List<string> _namespaces = ["", XmlNamespace, XmlnsNamespace];
    private readonly Dictionary<string, int> _namespaceIds = new(StringComparer.Ordinal) { [""] = NoNamespaceId, [XmlNamespace] = 1, [XmlnsNamespace] = XmlnsNamespaceId };
    private readonly Dictionary<string, int> _prefixes = new(StringComparer.Ordinal) { [""] = 0, ["xml"] = 1, ["xmlns"] = 2 };
    private readonly List<int> _bindings = [NoNamespaceId, 1, XmlnsNamespaceId];
    private readonly List<(int Prefix, int PreviousNamespaceId)> _declarations = [];

    private int _position;
    private bool _hasRoot;
    private Name _name;
    private int _namespaceId;
    private int _valueStart;
    private int _valueEnd;
    private bool _isCData;

    /// <summary>Initializes a scanner.</summary>
    /// <param name="text">A text without unpaired surrogates.</param>
    /// <param name="start">The position of the document in the text, after its byte order mark.</param>
    /// <param name="isFragment"><see langword="true"/> to accept any content at the root, as in an element: several elements, texts, or nothing.</param>
    public XmlScanner(string text, int start, bool isFragment = false)
    {
        _text = text;
        _isFragment = isFragment;
        _position = start;
        IsMalformed = text.AsSpan(start).ContainsAny(InvalidCharacters) || !TryReadDeclaration();
    }

    /// <summary>Gets a value indicating whether <see cref="Read"/> stopped because the document is not well-formed.</summary>
    public bool IsMalformed { get; private set; }

    public XmlScannerNodeType NodeType { get; private set; }

    /// <summary>Gets the position of the current node.</summary>
    public int Start { get; private set; }

    /// <summary>Gets the position after the current node (after the start tag, for an element).</summary>
    public int End => _position;

    /// <summary>Gets the number of elements that contain the current element.</summary>
    public int Depth { get; private set; }

    /// <summary>Gets a value indicating whether the current element is <c>&lt;name/&gt;</c>.</summary>
    public bool IsEmptyElement { get; private set; }

    /// <summary>Gets the name of the current element, without its prefix.</summary>
    public ReadOnlySpan<char> LocalName => GetLocalName(_name);

    /// <summary>Gets the name of the current element, as it is in the document.</summary>
    public ReadOnlySpan<char> QualifiedName => _text.AsSpan(_name.Start, _name.End - _name.Start);

    /// <summary>Gets the namespace of the current element.</summary>
    public string NamespaceUri => _namespaces[_namespaceId];

    /// <summary>Gets the attributes of the current element, in order, including the namespace declarations.</summary>
    public ReadOnlySpan<Attribute> Attributes => CollectionsMarshal.AsSpan(_attributes);

    private bool CanHaveText => _isFragment || _elements.Count > 0;

    /// <summary>Moves to the next node.</summary>
    /// <returns><see langword="false"/> at the end of the document, or when it is not well-formed (<see cref="IsMalformed"/>).</returns>
    public bool Read()
    {
        NodeType = XmlScannerNodeType.None;
        while (!IsMalformed && NodeType is XmlScannerNodeType.None)
        {
            if (_position == _text.Length)
            {
                IsMalformed = _elements.Count > 0 || (!_hasRoot && !_isFragment);
                break;
            }

            Start = _position;
            IsMalformed = !TryReadNode();
        }

        return !IsMalformed && NodeType is not XmlScannerNodeType.None;
    }

    public ReadOnlySpan<char> GetLocalName(Attribute attribute) => GetLocalName(attribute.Name);

    public string GetNamespaceUri(Attribute attribute) => _namespaces[attribute.NamespaceId];

    public string GetValue(Attribute attribute) => Decode(attribute.ValueStart, attribute.ValueEnd, isAttribute: true, hasReferences: true);

    /// <summary>Gets the value of the current text.</summary>
    public string GetValue() => Decode(_valueStart, _valueEnd, isAttribute: false, hasReferences: !_isCData);

    /// <summary>
    /// Continues the copy of a document after a removed element. The texts around the element are joined, and a text cannot contain <c>]]&gt;</c>:
    /// the character that could complete it is escaped.
    /// </summary>
    /// <param name="builder">The copy, up to the removed element.</param>
    /// <param name="text">The text of the document.</param>
    /// <param name="position">The position after the removed element, moved after the character when it is escaped.</param>
    public static void AppendJoinedText(StringBuilder builder, string text, ref int position)
    {
        if (position < text.Length && builder is [.., ']'] && text[position] is ']' or '>')
        {
            builder.Append(text[position] is '>' ? "&gt;" : "&#93;");
            position++;
        }
    }

    // Leaves the type of the node to None when it is not reported
    private bool TryReadNode()
    {
        var text = _text.AsSpan(_position);
        if (text[0] is not '<')
            return TryReadText();

        if (text.StartsWith("<!--", StringComparison.Ordinal))
        {
            // A comment has no double hyphen but the one of its end
            var length = text[4..].IndexOf("--", StringComparison.Ordinal);
            _position += 4 + length + 3;
            return length >= 0 && _position <= _text.Length && _text[_position - 1] is '>';
        }

        if (text.StartsWith("<?", StringComparison.Ordinal))
            return TryReadProcessingInstruction();

        if (text.StartsWith("</", StringComparison.Ordinal))
            return TryReadEndTag();

        if (CanHaveText && text.StartsWith("<![CDATA[", StringComparison.Ordinal))
        {
            var length = text[9..].IndexOf("]]>", StringComparison.Ordinal);
            if (length < 0)
                return false;

            SetText(_position + 9, _position + 9 + length, isCData: true);
            _position = _valueEnd + 3;
            return true;
        }

        // A document type declaration is not the start of a name either: DTDs are not supported
        return TryReadStartTag();
    }

    private bool TryReadText()
    {
        var length = _text.AsSpan(_position).IndexOf('<');
        var end = length < 0 ? _text.Length : _position + length;
        var text = _text.AsSpan(_position, end - _position);
        var isWhitespace = !text.ContainsAnyExcept(Whitespace);
        if (!isWhitespace)
        {
            if (!CanHaveText || text.Contains("]]>", StringComparison.Ordinal) || !TryCheckReferences(text, out isWhitespace))
                return false;
        }

        if (!isWhitespace)
        {
            SetText(_position, end, isCData: false);
        }

        _position = end;
        return true;
    }

    private void SetText(int start, int end, bool isCData)
    {
        NodeType = XmlScannerNodeType.Text;
        _valueStart = start;
        _valueEnd = end;
        _isCData = isCData;
    }

    // <?xml version="1.0" encoding="UTF-8" standalone="yes"?>: the text is decoded, so the encoding is ignored
    private bool TryReadDeclaration()
    {
        const string DeclarationStart = "<?xml";
        if (!_text.AsSpan(_position).StartsWith(DeclarationStart, StringComparison.Ordinal))
            return true;

        // The target of a processing instruction can start with xml
        var position = _position + DeclarationStart.Length;
        if (position < _text.Length && (_text[position] is ':' || XmlNameCharacters.IsName(_text[position])))
            return true;

        ReadOnlySpan<string> names = ["version", "encoding", "standalone"];
        for (var next = 0; ;)
        {
            var separator = position;
            SkipWhitespace(ref position);
            if (_text.AsSpan(position).StartsWith("?>", StringComparison.Ordinal))
            {
                _position = position + 2;
                return next > 0;
            }

            if (position == separator || !TryReadAttribute(ref position, out var attribute))
                return false;

            var index = names.IndexOf(_text[attribute.Name.Start..attribute.Name.End]);
            var value = _text.AsSpan(attribute.ValueStart, attribute.ValueEnd - attribute.ValueStart);
            var isValid = index switch
            {
                0 => next is 0 && value is "1.0",
                1 => next is 1,
                2 => next > 0 && value is "yes" or "no",
                _ => false,
            };

            if (!isValid || index < next || value.ContainsAny("\t\r\n&>\"'"))
                return false;

            next = index + 1;
        }
    }

    private bool TryReadProcessingInstruction()
    {
        var position = _position + 2;
        if (!TryReadName(ref position, out var target) || target.HasPrefix || GetLocalName(target).Equals("xml", StringComparison.OrdinalIgnoreCase))
            return false;

        var text = _text.AsSpan(position);
        var length = text.IndexOf("?>", StringComparison.Ordinal);
        if (length < 0 || (length > 0 && !IsWhitespace(text[0])))
            return false;

        _position = position + length + 2;
        return true;
    }

    private bool TryReadStartTag()
    {
        var position = _position + 1;
        if ((!CanHaveText && _hasRoot) || !TryReadName(ref position, out _name))
            return false;

        var declarationCount = _declarations.Count;
        _attributes.Clear();
        while (true)
        {
            var separator = position;
            SkipWhitespace(ref position);
            var end = _text.AsSpan(position);
            if (end is ['>', ..] or ['/', '>', ..])
            {
                IsEmptyElement = end[0] is '/';
                _position = position + (IsEmptyElement ? 2 : 1);
                break;
            }

            if (position == separator || !TryReadAttribute(ref position, out var attribute) || !TryDeclareNamespace(attribute))
                return false;

            _attributes.Add(attribute);
        }

        // The declarations of the element apply to its own name and to all its attributes
        if (!TryGetNamespaceId(_name, out _namespaceId) || !TryResolveAttributes())
            return false;

        _hasRoot = true;
        NodeType = XmlScannerNodeType.Element;
        Depth = _elements.Count;
        if (IsEmptyElement)
        {
            RestoreNamespaces(declarationCount);
        }
        else
        {
            _elements.Add(new OpenElement(_name, declarationCount));
        }

        return true;
    }

    private bool TryReadEndTag()
    {
        if (_elements.Count is 0)
            return false;

        var element = _elements[^1];
        var name = _text.AsSpan(element.Name.Start, element.Name.End - element.Name.Start);
        var position = _position + 2;
        if (!_text.AsSpan(position).StartsWith(name, StringComparison.Ordinal))
            return false;

        // Another name that starts with this one has no end of tag here
        position += name.Length;
        SkipWhitespace(ref position);
        if (position == _text.Length || _text[position] is not '>')
            return false;

        _position = position + 1;
        _elements.RemoveAt(_elements.Count - 1);
        RestoreNamespaces(element.DeclarationCount);
        NodeType = XmlScannerNodeType.EndElement;
        Depth = _elements.Count;
        return true;
    }

    private bool TryReadAttribute(ref int position, out Attribute attribute)
    {
        attribute = default;
        if (!TryReadName(ref position, out var name))
            return false;

        SkipWhitespace(ref position);
        if (position == _text.Length || _text[position] is not '=')
            return false;

        position++;
        SkipWhitespace(ref position);
        if (position == _text.Length || _text[position] is not ('"' or '\''))
            return false;

        var start = position + 1;
        var length = _text.AsSpan(start).IndexOf(_text[position]);
        if (length < 0)
            return false;

        var value = _text.AsSpan(start, length);
        if (value.Contains('<') || !TryCheckReferences(value, out _))
            return false;

        position = start + length + 1;
        attribute = new Attribute(name, start, start + length, NoNamespaceId);
        return true;
    }

    /// <summary>Applies an attribute that declares a namespace, and checks the reserved names (Namespaces in XML 1.0, section 3).</summary>
    private bool TryDeclareNamespace(Attribute attribute)
    {
        var name = attribute.Name;
        var localName = GetLocalName(name);
        var prefix = GetPrefix(name);
        if (prefix is "xml" && localName is "space")
            return GetValue(attribute).AsSpan().Trim(Whitespace) is "preserve" or "default";

        ReadOnlySpan<char> declaredPrefix;
        if (prefix is "xmlns")
        {
            declaredPrefix = localName;
        }
        else if (!name.HasPrefix && localName is "xmlns")
        {
            declaredPrefix = "";
        }
        else
        {
            return true;
        }

        var uri = GetValue(attribute);
        if (declaredPrefix is "xmlns" || uri is XmlnsNamespace || (declaredPrefix is "xml") != (uri is XmlNamespace) || (uri is "" && !declaredPrefix.IsEmpty))
            return false;

        ref var namespaceId = ref CollectionsMarshal.GetValueRefOrAddDefault(_namespaceIds, uri, out var exists);
        if (!exists)
        {
            namespaceId = _namespaces.Count;
            _namespaces.Add(uri);
        }

        ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(_prefixes.GetAlternateLookup<ReadOnlySpan<char>>(), declaredPrefix, out exists);
        if (!exists)
        {
            index = _bindings.Count;
            _bindings.Add(UndeclaredId);
        }

        _declarations.Add((index, _bindings[index]));
        _bindings[index] = namespaceId;
        return true;
    }

    private void RestoreNamespaces(int declarationCount)
    {
        while (_declarations.Count > declarationCount)
        {
            var (prefix, previousNamespaceId) = _declarations[^1];
            _bindings[prefix] = previousNamespaceId;
            _declarations.RemoveAt(_declarations.Count - 1);
        }
    }

    private bool TryGetNamespaceId(Name name, out int namespaceId)
    {
        namespaceId = _prefixes.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(GetPrefix(name), out var index) ? _bindings[index] : UndeclaredId;
        return namespaceId is not UndeclaredId;
    }

    /// <summary>Sets the namespaces of the attributes, and checks that no two of them have the same name.</summary>
    private bool TryResolveAttributes()
    {
        var attributes = CollectionsMarshal.AsSpan(_attributes);
        var names = attributes.Length > MaxComparedAttributes ? new HashSet<(int NamespaceId, string LocalName)>(attributes.Length) : null;
        for (var i = 0; i < attributes.Length; i++)
        {
            // The default namespace does not apply to the attributes
            ref var attribute = ref attributes[i];
            var localName = GetLocalName(attribute.Name);
            var namespaceId = localName is "xmlns" ? XmlnsNamespaceId : NoNamespaceId;
            if (attribute.Name.HasPrefix && !TryGetNamespaceId(attribute.Name, out namespaceId))
                return false;

            attribute = attribute with { NamespaceId = namespaceId };
            if (names is not null)
            {
                if (!names.Add((namespaceId, localName.ToString())))
                    return false;

                continue;
            }

            foreach (var other in attributes[..i])
            {
                if (other.NamespaceId == namespaceId && GetLocalName(other.Name).SequenceEqual(localName))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Reads a name that can have a prefix.</summary>
    private bool TryReadName(ref int position, out Name name)
    {
        var start = position;
        name = default;
        if (!TrySkipName(ref position))
            return false;

        var localStart = start;
        if (position < _text.Length && _text[position] is ':')
        {
            position++;
            localStart = position;
            if (!TrySkipName(ref position))
                return false;
        }

        name = new Name(start, localStart, position);
        return true;
    }

    private bool TrySkipName(ref int position)
    {
        if (position >= _text.Length || !XmlNameCharacters.IsNameStart(_text[position]))
            return false;

        do
        {
            position++;
        }
        while (position < _text.Length && XmlNameCharacters.IsName(_text[position]));

        return true;
    }

    private void SkipWhitespace(ref int position)
    {
        while (position < _text.Length && IsWhitespace(_text[position]))
        {
            position++;
        }
    }

    private ReadOnlySpan<char> GetLocalName(Name name) => _text.AsSpan(name.LocalStart, name.End - name.LocalStart);

    private ReadOnlySpan<char> GetPrefix(Name name) => name.HasPrefix ? _text.AsSpan(name.Start, name.LocalStart - name.Start - 1) : default;

    /// <summary>Gets a value: the references are replaced, and the line breaks (and the tabs of an attribute) are normalized.</summary>
    private string Decode(int start, int end, bool isAttribute, bool hasReferences)
    {
        var text = _text.AsSpan(start, end - start);
        if (!text.ContainsAny("&\t\r\n"))
            return text.ToString();

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c is '&' && hasReferences)
            {
                _ = TryReadReference(text, ref i, out var value);
                builder.Append(value);
                continue;
            }

            i++;
            if (c is '\r')
            {
                c = '\n';
                if (i < text.Length && text[i] is '\n')
                {
                    i++;
                }
            }

            builder.Append(isAttribute && (c is '\n' or '\t') ? ' ' : c);
        }

        return builder.ToString();
    }

    /// <summary>Checks that each <c>&amp;</c> starts a character reference or one of the predefined entities, the only ones without a DTD.</summary>
    private static bool TryCheckReferences(ReadOnlySpan<char> text, out bool isWhitespace)
    {
        isWhitespace = true;
        for (var i = 0; i < text.Length;)
        {
            if (text[i] is not '&')
            {
                var length = text[i..].IndexOf('&');
                var end = length < 0 ? text.Length : i + length;
                isWhitespace = isWhitespace && !text[i..end].ContainsAnyExcept(Whitespace);
                i = end;
                continue;
            }

            if (!TryReadReference(text, ref i, out var value))
                return false;

            isWhitespace &= value.Value is ' ' or '\t' or '\r' or '\n';
        }

        return true;
    }

    private static bool TryReadReference(ReadOnlySpan<char> text, ref int position, out Rune value)
    {
        value = default;
        var reference = text[(position + 1)..];
        if (reference is not ['#', ..])
        {
            (var length, value) = reference switch
            {
                ['a', 'm', 'p', ';', ..] => (4, new Rune('&')),
                ['a', 'p', 'o', 's', ';', ..] => (5, new Rune('\'')),
                ['q', 'u', 'o', 't', ';', ..] => (5, new Rune('"')),
                ['l', 't', ';', ..] => (3, new Rune('<')),
                ['g', 't', ';', ..] => (3, new Rune('>')),
                _ => default,
            };

            position += length + 1;
            return length > 0;
        }

        var isHexadecimal = reference is ['#', 'x', ..];
        var index = isHexadecimal ? 2 : 1;
        var start = index;
        var number = 0;
        for (; index < reference.Length && (isHexadecimal ? char.IsAsciiHexDigit(reference[index]) : char.IsAsciiDigit(reference[index])); index++)
        {
            // The low four bits of an ASCII letter are its value, minus 9
            var digit = (reference[index] & 0xF) + (char.IsAsciiLetter(reference[index]) ? 9 : 0);
            number = (number * (isHexadecimal ? 16 : 10)) + digit;
            if (number > 0x10FFFF)
                return false;
        }

        if (index == start || index == reference.Length || reference[index] is not ';' || !Rune.TryCreate(number, out value))
            return false;

        position += index + 2;
        return !value.IsBmp || !InvalidCharacters.Contains((char)number);
    }

    private static bool IsWhitespace(char value) => value is ' ' or '\t' or '\r' or '\n';

    /// <summary>The positions of a name: its prefix, when it has one, ends before the colon that precedes the local name.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Name(int Start, int LocalStart, int End)
    {
        public bool HasPrefix => LocalStart > Start;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct OpenElement(Name Name, int DeclarationCount);

    /// <summary>An attribute of the current element: the positions of its name and of its value, without the quotes.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Attribute(Name Name, int ValueStart, int ValueEnd, int NamespaceId)
    {
        /// <summary>Gets the position of the attribute.</summary>
        public int Start => Name.Start;
    }
}
