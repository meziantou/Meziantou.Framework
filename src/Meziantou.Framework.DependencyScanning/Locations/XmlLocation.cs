using System.Xml.Linq;
using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.Language;
using Meziantou.Framework.Language.Xml;

namespace Meziantou.Framework.DependencyScanning;

/// <summary>The location of a value in an XML file: the value of an element or of an attribute, or a part of it.</summary>
/// <remarks>
/// The column and length are offsets in the value as <see cref="XElement.Value"/> or <see cref="XAttribute.Value"/>
/// exposes it: line breaks normalized, references resolved, and, for an attribute, whitespace normalized to spaces.
/// An update maps them back onto the text written in the file.
/// </remarks>
internal class XmlLocation : Location, ILocationLineInfo
{
    private readonly LineInfo _lineInfo;
    private readonly string _elementName;
    private readonly bool _isSingleText;

    public XmlLocation(IFileSystem fileSystem, string filePath, XElement element)
        : this(fileSystem, filePath, element, attribute: null)
    {
    }

    public XmlLocation(IFileSystem fileSystem, string filePath, XElement element, XAttribute? attribute)
        : base(fileSystem, filePath)
    {
        XPath = XmlUtilities.CreateXPath(element);
        _elementName = element.Name.LocalName;
        _isSingleText = attribute is not null || XmlUtilities.HasOnlyText(element);
        _lineInfo = LineInfo.FromXObject((XObject?)attribute ?? element);
        AttributeName = attribute?.Name.LocalName;
    }

    public XmlLocation(IFileSystem fileSystem, string filePath, XElement element, int column, int length)
        : this(fileSystem, filePath, element, attribute: null, column, length)
    {
    }

    public XmlLocation(IFileSystem fileSystem, string filePath, XElement element, XAttribute? attribute, int column, int length)
        : base(fileSystem, filePath)
    {
        XPath = XmlUtilities.CreateXPath(element);
        _elementName = element.Name.LocalName;
        _isSingleText = attribute is not null || XmlUtilities.HasOnlyText(element);
        var lineInfo = LineInfo.FromXObject((XObject?)attribute ?? element);
        _lineInfo = lineInfo == default ? default : new LineInfo(lineInfo.LineNumber, lineInfo.LinePosition + Math.Max(column, 0));
        AttributeName = attribute?.Name.LocalName;
        StartPosition = column;
        Length = length;
    }

    public string XPath { get; }
    public string? AttributeName { get; }

    public int StartPosition { get; set; } = -1;
    public int Length { get; private set; } = -1;

    /// <remarks>The value of an element that holds a comment or a CDATA section does not map onto a single run of text.</remarks>
    public override bool IsUpdatable => CanWriteFile && _isSingleText;

    private protected override bool TracksWrittenValue => true;
    int ILocationLineInfo.LineNumber => _lineInfo.LineNumber;
    int ILocationLineInfo.LinePosition => _lineInfo.LinePosition;

    protected internal override async Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken)
    {
        // XML has no escape for these characters, not even a character reference: writing one would corrupt the file
        if (!XmlUtilities.IsValidXmlText(newValue))
            throw new ArgumentException("The new value contains a character that XML cannot represent, such as a control character or an unpaired surrogate", nameof(newValue));

        if (oldValue is null)
            throw new DependencyScannerException("The value expected at the location is unknown, so the file cannot be updated safely. Provide the expected value.");

        var stream = FileSystem.OpenReadWrite(FilePath);
        try
        {
            var file = await StreamUtilities.ReadForUpdateAsync(stream, isXml: true, cancellationToken).ConfigureAwait(false);
            var updatedContent = ReplaceValue(file.Text, oldValue, newValue);
            await StreamUtilities.WriteForUpdateAsync(stream, file, updatedContent, cancellationToken).ConfigureAwait(false);

            if (StartPosition >= 0)
            {
                Length = newValue.Length;
            }

            SetCurrentValue(newValue);
            NotifyValueReplaced(Math.Max(0, StartPosition), oldValue, newValue);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override string ToString()
    {
        if (AttributeName is null)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{FilePath}:{XPath}:{_lineInfo}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{FilePath}:{XPath}/@{AttributeName}:{_lineInfo}");
    }

    private XmlSyntaxNode? FindNode(XmlDocumentSyntax root)
    {
        // The path only holds indexes, so the name tells whether an element was inserted or removed before this one
        var name = root.SelectSingleSyntaxNode(XPath) switch
        {
            XmlElementSyntax element => element.Name,
            XmlEmptyElementSyntax element => element.Name,
            _ => null,
        };
        if (name is null || !name.AsSpan(name.IndexOf(':', StringComparison.Ordinal) + 1).Equals(_elementName, StringComparison.Ordinal))
            return null;

        return root.SelectSingleSyntaxNode(AttributeName is null ? XPath : $"{XPath}/@{AttributeName}");
    }

    /// <summary>Determines whether the document holds a value at this location. A value that cannot be decoded, which cannot be updated either, is not checked.</summary>
    private bool HoldsValue(string text, XmlDocumentSyntax root, string value)
    {
        var (sourceText, isAttribute) = FindNode(root) switch
        {
            XmlAttributeSyntax attribute => (text[attribute.ValueToken.SpanStart..attribute.ValueToken.Span.End], true),
            XmlElementSyntax element when element.Content.All(child => child is XmlTextSyntax) => (element.GetInnerText(), false),
            XmlElementSyntax => (null, false),
            _ => ("", false),
        };

        return sourceText is null || !XmlUtilities.TryDecodeCharacterData(sourceText, isAttribute, out var currentValue, out _) || HoldsValue(currentValue, value);
    }

    private bool HoldsValue(string currentValue, string value)
    {
        if (StartPosition < 0)
            return string.Equals(currentValue, value, StringComparison.Ordinal);

        return StartPosition <= currentValue.Length && currentValue.AsSpan(StartPosition).StartsWith(value, StringComparison.Ordinal);
    }

    private string ReplaceValue(string text, string oldValue, string newValue)
    {
        var root = XmlSyntaxTree.ParseText(text).GetRoot();
        var node = FindNode(root) ?? throw new DependencyScannerException("Dependency not found. File was probably modified since last scan.");
        var (sourceStart, sourceEnd, isAttribute, quote) = node switch
        {
            XmlAttributeSyntax attribute => (attribute.ValueToken.SpanStart, attribute.ValueToken.Span.End, true, attribute.StartQuoteToken.Text is ['\''] ? '\'' : '"'),
            XmlElementSyntax element => GetElementContentSpan(text, element),

            // A self-closing element has no content to carry a value.
            XmlEmptyElementSyntax => throw new DependencyScannerException("Cannot update value of a self-closing XML element."),
            _ => throw new DependencyScannerException("Dependency not found. File was probably modified since last scan."),
        };

        var sourceText = text[sourceStart..sourceEnd];
        if (!XmlUtilities.TryDecodeCharacterData(sourceText, isAttribute, out var currentValue, out var sourceOffsets))
            throw new DependencyScannerException($"The value '{sourceText}' contains an entity reference that cannot be resolved. The location cannot be mapped onto the file.");

        // The locations that share the value follow the updates of each other, so the old value is never searched elsewhere
        if (!HoldsValue(currentValue, oldValue))
            throw new DependencyScannerException($"Expected value '{oldValue}' was not found at the recorded location in the current value '{currentValue}'. The file was probably modified since last scan.");

        EnsureSiblingsHoldTheirValues((sibling, value) => sibling is not XmlLocation location || location.HoldsValue(text, root, value));

        var start = Math.Max(0, StartPosition);
        var replaceStart = sourceOffsets[start];
        var replaceEnd = sourceOffsets[start + oldValue.Length];
        if (replaceStart < 0 || replaceEnd < 0)
            throw new DependencyScannerException($"The recorded location splits a character reference in '{sourceText}'. The location cannot be mapped onto the file.");

        replaceStart += sourceStart;
        replaceEnd += sourceStart;
        var escapedValue = XmlUtilities.EscapeCharacterData(newValue, isAttribute, quote);

        // A line feed written right after a carriage return would merge with it into a single line break
        if (!isAttribute && escapedValue is ['\n', ..] && replaceStart > 0 && text[replaceStart - 1] == '\r')
        {
            escapedValue = string.Concat("&#xA;", escapedValue.AsSpan(1));
        }

        return string.Concat(text.AsSpan(0, replaceStart), escapedValue, text.AsSpan(replaceEnd));
    }

    private protected override void OnValueReplaced(Location other, int start, string oldValue, string newValue)
    {
        if (other is not XmlLocation location ||
            !string.Equals(location.XPath, XPath, StringComparison.Ordinal) ||
            !string.Equals(location.AttributeName, AttributeName, StringComparison.Ordinal) ||
            !string.Equals(location.FilePath, FilePath, StringComparison.Ordinal))
        {
            return;
        }

        if (TryFollowValue(Math.Max(0, StartPosition), start, oldValue, newValue))
        {
            if (StartPosition >= 0)
            {
                Length = newValue.Length;
            }
        }
        else if (StartPosition >= start + oldValue.Length)
        {
            StartPosition += newValue.Length - oldValue.Length;
        }
    }

    private static (int Start, int End, bool IsAttribute, char Quote) GetElementContentSpan(string text, XmlElementSyntax element)
    {
        foreach (var child in element.Content)
        {
            // The value of an element holding anything but text does not map onto a single run of text: comments and
            // processing instructions are not part of it, and a CDATA section or a child element has its own escaping.
            if (child is not XmlTextSyntax)
                throw new DependencyScannerException($"Cannot update the value of the XML element '{element.Name}' because it contains child elements, comments, CDATA sections or processing instructions.");
        }

        if (element.EndTag is not { } endTag)
            throw new DependencyScannerException($"Cannot update the value of the XML element '{element.Name}' because it has no end tag.");

        var start = element.StartTag.FullSpan.End;
        var end = endTag.FullSpan.Start;
        if (end < start || !text.AsSpan(start, end - start).Equals(element.GetInnerText(), StringComparison.Ordinal))
            throw new DependencyScannerException($"Cannot locate the content of the XML element '{element.Name}'.");

        return (start, end, false, '"');
    }
}
