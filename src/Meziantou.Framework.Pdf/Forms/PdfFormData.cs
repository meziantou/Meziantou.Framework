using System.Globalization;
using System.Text;
using System.Xml;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Writing;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// The values of the fields of a form, apart from the document: read from and written to FDF (Forms Data Format, ISO
/// 32000-2, 12.7.8) and XFDF (XML Forms Data Format, ISO 19444-1). <see cref="PdfInteractiveForm.ExportData"/> exports
/// the values of a form, and <see cref="PdfInteractiveForm.ImportData(PdfFormData)"/> fills a form with them.
/// </summary>
/// <remarks>
/// Only the values of the fields are read and written: the annotations, the appearances, the JavaScript and the other
/// entries of FDF and XFDF are ignored. The names of the fields are fully qualified (<c>address.city</c>); the files
/// store them as a hierarchy of partial names.
/// </remarks>
public sealed class PdfFormData
{
    private const int MaxDepth = 64;
    private const int MaxFields = 100_000;

    /// <summary>
    /// The length of all the names and the number of all the values that are read: the fields of a parent that has a long
    /// name all have it, and several fields can refer to the same array of values.
    /// </summary>
    private const long MaxContentLength = 64 * 1024 * 1024;

    private static readonly PdfName FdfName = PdfName.Create("FDF");
    private static readonly PdfName FieldsName = PdfName.Create("Fields");
    private static readonly PdfName KidsName = PdfName.Create("Kids");
    private static readonly PdfName TName = PdfName.Create("T");
    private static readonly PdfName VName = PdfName.Create("V");
    private static readonly PdfName FName = PdfName.Create("F");
    private static readonly PdfName UFName = PdfName.Create("UF");
    private static readonly PdfName RootName = PdfName.Create("Root");
    private static readonly PdfName EncodingName = PdfName.Create("Encoding");

    /// <summary>The namespace of XFDF.</summary>
    private const string XfdfNamespace = "http://ns.adobe.com/xfdf/";

    /// <summary>Gets or sets the file the data belongs to: <c>/F</c> of the FDF dictionary, <c>href</c> of the <c>f</c> element of XFDF.</summary>
    public string? SourceFile { get; set; }

    /// <summary>Gets the values of the fields.</summary>
    public IList<PdfFormDataField> Fields { get; } = [];

    /// <summary>Reads FDF data (ISO 32000-2, 12.7.8): the <c>/Fields</c> of the FDF dictionary.</summary>
    /// <param name="data">The FDF file.</param>
    /// <param name="options">The options of the reader, or <see langword="null"/> for the default options.</param>
    /// <returns>The data.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not an FDF file.</exception>
    /// <exception cref="PdfResourceLimitException">The fully qualified names of the fields have more than 67,108,864 characters in total.</exception>
    /// <exception cref="PdfException">The file cannot be read.</exception>
    /// <remarks>
    /// The names and the values that do not start with a Unicode byte order mark are in the encoding the file declares
    /// (<c>/Encoding</c> of the FDF dictionary): <c>utf_8</c>, <c>utf_16</c>, <c>Shift-JIS</c>, <c>GBK</c>,
    /// <c>BigFive</c> or <c>UHC</c>. They are in PDFDocEncoding when it declares none, or another one.
    /// </remarks>
    public static PdfFormData ParseFdf(ReadOnlySpan<byte> data, PdfReadOptions? options = null)
    {
        // FDF has the syntax of PDF (12.7.8.1), with the %FDF- header
        var bytes = data.ToArray();
        var header = bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf("%FDF-"u8);
        if (header >= 0)
        {
            "%PDF-"u8.CopyTo(bytes.AsSpan(header));
        }

        var document = PdfDocument.Open(bytes, options);
        if (document.Trailer.GetResolved(RootName) is not PdfDictionary catalog || catalog.GetResolved(FdfName) is not PdfDictionary fdf)
            throw new InvalidPdfContentException("The file has no FDF dictionary");

        var result = new PdfFormData { SourceFile = ReadFileSpecification(fdf.GetResolved(FName)) };
        if (fdf.GetResolved(FieldsName) is PdfArray fields)
        {
            ReadFdfFields(fields, prefix: null, new FdfContext(GetFdfEncoding(fdf.GetName(EncodingName)?.Value)), result, depth: 0);
        }

        return result;
    }

    /// <summary>Reads XFDF data (ISO 19444-1): the <c>field</c> and <c>value</c> elements of the <c>fields</c> element.</summary>
    /// <param name="xml">The XFDF document.</param>
    /// <returns>The data.</returns>
    /// <exception cref="InvalidPdfContentException">The text is not an XFDF document.</exception>
    /// <exception cref="PdfResourceLimitException">The fully qualified names of the fields have more than 67,108,864 characters in total.</exception>
    public static PdfFormData ParseXfdf(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        using var reader = new StringReader(xml);
        return ParseXfdf(reader);
    }

    /// <summary>Reads XFDF data (ISO 19444-1) from a stream: the <c>field</c> and <c>value</c> elements of the <c>fields</c> element.</summary>
    /// <param name="stream">The XFDF document, in the encoding of its byte order mark or of its XML declaration, UTF-8 by default.</param>
    /// <returns>The data.</returns>
    /// <exception cref="InvalidPdfContentException">The stream is not an XFDF document.</exception>
    /// <exception cref="PdfResourceLimitException">The fully qualified names of the fields have more than 67,108,864 characters in total.</exception>
    public static PdfFormData ParseXfdf(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        // The XML reader does not read the encodings of the code pages, nor a UTF-8 text whose declaration says UTF-16,
        // which the writers of strings produce: the declaration is read here
        var start = new byte[1024];
        var length = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        using var data = new PrefixedStream(start.AsMemory(0, length), stream);
        using var reader = new StreamReader(data, GetXmlEncoding(start.AsSpan(0, length)), detectEncodingFromByteOrderMarks: true);
        return ParseXfdf(reader);
    }

    /// <summary>Writes the data as FDF (ISO 32000-2, 12.7.8): a field hierarchy of partial names in the FDF dictionary.</summary>
    /// <returns>The FDF file.</returns>
    /// <remarks>A name given several times is written once, with its last value.</remarks>
    public byte[] ToFdf()
    {
        var root = BuildTree();
        var fdf = new PdfDictionary();
        if (SourceFile is not null)
        {
            fdf[FName] = PdfString.FromText(SourceFile);
        }

        fdf[FieldsName] = ToFdfFields(root);
        var catalog = new PdfDictionary { [FdfName] = fdf };

        var writer = new PdfByteWriter();
        writer.WriteAscii("%FDF-1.2\n");

        // A comment of bytes above 127 tells that the file is binary (7.5.2)
        writer.Write([(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
        var offset = writer.Position;
        writer.WriteAscii("1 0 obj\n");
        PdfObjectSerializer.Write(writer, catalog, ReferenceWriter.Identity);
        writer.WriteAscii("\nendobj\n");
        var xref = writer.Position;
        writer.WriteAscii("xref\n0 2\n0000000000 65535 f \n");
        writer.WriteAscii(offset.ToString("D10", CultureInfo.InvariantCulture));
        writer.WriteAscii(" 00000 n \ntrailer\n<</Root 1 0 R>>\nstartxref\n");
        writer.WriteAscii(xref.ToString(CultureInfo.InvariantCulture));
        writer.WriteAscii("\n%%EOF\n");
        return writer.ToArray();
    }

    /// <summary>Writes the data as XFDF (ISO 19444-1): nested <c>field</c> elements with partial names, and their <c>value</c> elements.</summary>
    /// <returns>The XFDF document.</returns>
    /// <remarks>
    /// A name given several times is written once, with its last value. The characters that XML cannot hold (control
    /// characters, unpaired surrogates) are written as U+FFFD.
    /// </remarks>
    public string ToXfdf()
    {
        var root = BuildTree();
        var output = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true, NewLineChars = "\n" };
        using (var writer = XmlWriter.Create(output, settings))
        {
            writer.WriteStartElement("xfdf", XfdfNamespace);
            writer.WriteAttributeString("xml", "space", ns: null, "preserve");
            if (SourceFile is not null)
            {
                writer.WriteStartElement("f", XfdfNamespace);
                writer.WriteAttributeString("href", ToXmlText(SourceFile));
                writer.WriteEndElement();
            }

            writer.WriteStartElement("fields", XfdfNamespace);
            WriteXfdfFields(writer, root);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + output.ToString() + "\n";
    }

    private static PdfFormData ParseXfdf(TextReader text)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = 256L * 1024 * 1024,
        };

        var result = new PdfFormData();
        try
        {
            using var reader = XmlReader.Create(text, settings);
            reader.MoveToContent();
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "xfdf")
                throw new InvalidPdfContentException("The document is not an XFDF document: its root element is not 'xfdf'");

            if (reader.IsEmptyElement)
                return result;

            reader.Read();
            while (!reader.EOF && reader.Depth > 0)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1)
                {
                    if (reader.LocalName == "f")
                    {
                        result.SourceFile = reader.GetAttribute("href");
                    }
                    else if (reader.LocalName == "fields")
                    {
                        ReadXfdfFields(reader, prefix: null, values: null, result, new ContentBudget(), depth: 0);
                        reader.Read();
                        continue;
                    }

                    reader.Skip();
                    continue;
                }

                reader.Read();
            }
        }
        catch (XmlException ex)
        {
            throw new InvalidPdfContentException("The document is not an XFDF document: " + ex.Message, ex);
        }

        return result;
    }

    /// <summary>
    /// Reads the children of the element the reader is on: its <c>value</c> elements into <paramref name="values"/>, and
    /// its <c>field</c> elements as fields of their own. The reader is left on the end of the element.
    /// </summary>
    private static void ReadXfdfFields(XmlReader reader, string? prefix, List<string>? values, PdfFormData result, ContentBudget budget, int depth)
    {
        if (reader.IsEmptyElement)
            return;

        using var subtree = reader.ReadSubtree();
        subtree.Read();
        subtree.Read();
        while (!subtree.EOF)
        {
            if (subtree.NodeType != XmlNodeType.Element || subtree.Depth != 1)
            {
                subtree.Read();
                continue;
            }

            if (values is not null && subtree.LocalName == "value")
            {
                values.Add(subtree.ReadElementContentAsString());
            }
            else if (subtree.LocalName == "field" && depth < MaxDepth)
            {
                var name = budget.Combine(prefix, subtree.GetAttribute("name") ?? "");
                var fieldValues = new List<string>();
                ReadXfdfFields(subtree, name, fieldValues, result, budget, depth + 1);
                if (fieldValues.Count > 0 && result.Fields.Count < MaxFields)
                {
                    result.Fields.Add(new PdfFormDataField(name, fieldValues));
                }

                subtree.Read();
            }
            else
            {
                subtree.Skip();
            }
        }
    }

    /// <summary>Gets the encoding of the XML declaration of a document, or UTF-8 when it has none. A byte order mark takes precedence over it.</summary>
    private static Encoding GetXmlEncoding(ReadOnlySpan<byte> start)
    {
        if (start.StartsWith("<\0?\0"u8))
            return Encoding.Unicode;

        if (start.StartsWith("\0<\0?"u8))
            return Encoding.BigEndianUnicode;

        if (!start.StartsWith("<?xml"u8) || start.IndexOf("?>"u8) is var end && end < 0)
            return Encoding.UTF8;

        // The declaration is in ASCII: encoding = "name", in single or double quotes
        var declaration = Encoding.Latin1.GetString(start[..end]);
        var position = declaration.IndexOf("encoding", StringComparison.Ordinal);
        if (position < 0)
            return Encoding.UTF8;

        var value = declaration.AsSpan(position + "encoding".Length).TrimStart();
        if (value is not ['=', ..] || value[1..].TrimStart() is not [('"' or '\'') and var quote, .. var name] || name.IndexOf(quote) is var nameEnd && nameEnd < 0)
            return Encoding.UTF8;

        // The declaration was read as ASCII: the encoding is not one whose characters are not those of ASCII
        return GetEncoding(name[..nameEnd].ToString()) is { } encoding && encoding.GetBytes("<") is [(byte)'<'] ? encoding : Encoding.UTF8;
    }

    /// <summary>Gets the encoding of the strings of an FDF file (ISO 32000-2, 12.7.8.3), or <see langword="null"/> for PDFDocEncoding.</summary>
    private static Encoding? GetFdfEncoding(string? name) => name switch
    {
        "utf_8" or "utf-8" or "UTF-8" => Encoding.UTF8,
        "utf_16" or "utf-16" or "UTF-16" => Encoding.BigEndianUnicode,
        "Shift-JIS" or "Shift_JIS" => GetEncoding("shift_jis"),
        "GBK" => GetEncoding("gbk"),
        "BigFive" or "Big5" => GetEncoding("big5"),
        "UHC" => GetEncoding("ks_c_5601-1987"),
        _ => null,
    };

    private static Encoding? GetEncoding(string name)
    {
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Decodes a string of an FDF file: a text string when it has a byte order mark, otherwise in the encoding of the file.</summary>
    private static string DecodeFdfString(PdfString value, Encoding? encoding) => encoding is null || value.Bytes.Span is [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..] or [0xEF, 0xBB, 0xBF, ..] ? value.ToText() : encoding.GetString(value.Bytes.Span);

    /// <summary>Reads a value of an FDF file: a string, a stream that holds a long string (7.9.3), or a name.</summary>
    private static string? ReadFdfText(PdfObject? value, FdfContext context)
    {
        // Several fields can refer to the same value
        if (value is null)
            return null;

        if (!context.Texts.TryGetValue(value, out var result))
        {
            result = DecodeFdfText(value, context.Encoding);
            context.Texts.Add(value, result);
        }

        return result;
    }

    private static string? DecodeFdfText(PdfObject value, Encoding? encoding)
    {
        switch (value)
        {
            case PdfString text:
                return DecodeFdfString(text, encoding);
            case PdfStream stream:
                try
                {
                    return DecodeFdfString(PdfString.FromBytes(stream.GetDecodedData()), encoding);
                }
                catch (PdfException)
                {
                    return null;
                }

            default:
                return PdfFormField.ToText(value);
        }
    }

    private static void ReadFdfFields(PdfArray fields, string? prefix, FdfContext context, PdfFormData result, int depth)
    {
        if (depth > MaxDepth)
            return;

        for (var i = 0; i < fields.Count && result.Fields.Count < MaxFields; i++)
        {
            if (!fields.TryGetResolved<PdfDictionary>(i, out var field) || !context.Visited.Add(field))
                continue;

            var name = context.Budget.Combine(prefix, ReadFdfText(field.Get<PdfString>(TName), context) ?? "");
            var value = field.GetResolved(VName);
            if (value is PdfArray array)
            {
                context.Budget.Charge(array.Count);
                var values = new List<string>();
                for (var j = 0; j < array.Count; j++)
                {
                    if (ReadFdfText(array.GetResolved(j), context) is { } item)
                    {
                        values.Add(item);
                    }
                }

                result.Fields.Add(new PdfFormDataField(name, values));
            }
            else if (ReadFdfText(value, context) is { } text)
            {
                result.Fields.Add(new PdfFormDataField(name, text) { IsName = value is PdfName });
            }

            if (field.GetResolved(KidsName) is PdfArray kids && context.Visited.Add(kids))
            {
                ReadFdfFields(kids, name, context, result, depth + 1);
            }
        }
    }

    private static string? ReadFileSpecification(PdfObject? value) => value switch
    {
        PdfString text => text.ToText(),
        PdfDictionary specification => specification.GetText(UFName) ?? specification.GetText(FName),
        _ => null,
    };

    /// <summary>What is left of <see cref="MaxContentLength"/> for the names and the values.</summary>
    private sealed class ContentBudget
    {
        private long _remaining = MaxContentLength;

        /// <exception cref="PdfResourceLimitException">The names and the values are longer than the limit.</exception>
        public void Charge(long length)
        {
            _remaining -= length;
            if (_remaining < 0)
                throw new PdfResourceLimitException(string.Create(CultureInfo.InvariantCulture, $"The names of the fields of the form data have more than {MaxContentLength} characters"));
        }

        /// <summary>Gets the fully qualified name of a field from the one of its parent.</summary>
        public string Combine(string? prefix, string name)
        {
            Charge((prefix?.Length ?? 0L) + name.Length + 1);
            return prefix is null ? name : prefix + "." + name;
        }
    }

    /// <summary>The state of the reader of an FDF file.</summary>
    private sealed class FdfContext(Encoding? encoding)
    {
        public Encoding? Encoding { get; } = encoding;

        public ContentBudget Budget { get; } = new();

        /// <summary>Gets the fields and the arrays of kids that were read.</summary>
        public HashSet<PdfObject> Visited { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Gets the texts of the names and of the values that were read.</summary>
        public Dictionary<PdfObject, string?> Texts { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// Builds the hierarchy of partial names; a name given several times keeps its last value. The hierarchy is at most
    /// <see cref="MaxDepth"/> levels deep, the depth the readers read: the last partial name keeps the dots of the parts
    /// beyond it.
    /// </summary>
    private Node BuildTree()
    {
        var root = new Node("");
        foreach (var field in Fields)
        {
            var node = root;
            foreach (var part in field.Name.Split('.', MaxDepth))
            {
                node = node.GetChild(part);
            }

            node.Field = field;
        }

        return root;
    }

    private static PdfArray ToFdfFields(Node parent)
    {
        var array = new PdfArray();
        foreach (var node in parent.Children)
        {
            var dictionary = new PdfDictionary { [TName] = PdfString.FromText(node.Name) };
            if (node.Field is { } field)
            {
                dictionary[VName] = field.Values.Count switch
                {
                    0 => null,
                    // A name read from a file can contain the null character (#00), which PdfName.Create refuses: it is
                    // written as it was read (fuzz regression)
                    1 when field.IsName => field.Values[0].Contains('\0', StringComparison.Ordinal) ? PdfName.FromBytes(Encoding.UTF8.GetBytes(field.Values[0])) : PdfName.Create(field.Values[0]),
                    1 => PdfString.FromText(field.Values[0]),
                    _ => new PdfArray(field.Values.Select(value => (PdfObject)PdfString.FromText(value))),
                };
            }

            if (node.Children.Count > 0)
            {
                dictionary[KidsName] = ToFdfFields(node);
            }

            array.Add(dictionary);
        }

        return array;
    }

    private static void WriteXfdfFields(XmlWriter writer, Node parent)
    {
        foreach (var node in parent.Children)
        {
            writer.WriteStartElement("field", XfdfNamespace);
            writer.WriteAttributeString("name", ToXmlText(node.Name));
            if (node.Field is { } field)
            {
                foreach (var value in field.Values)
                {
                    writer.WriteElementString("value", XfdfNamespace, ToXmlText(value));
                }
            }

            WriteXfdfFields(writer, node);
            writer.WriteEndElement();
        }
    }

    /// <summary>Replaces the characters XML 1.0 cannot hold with U+FFFD.</summary>
    internal static string ToXmlText(string value)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var valid = true;
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    builder?.Append(c).Append(value[i + 1]);
                    i++;
                    continue;
                }

                valid = false;
            }
            else if (char.IsLowSurrogate(c) || !XmlConvert.IsXmlChar(c))
            {
                valid = false;
            }

            if (!valid)
            {
                builder ??= new StringBuilder(value, 0, i, value.Length);
                builder.Append('\uFFFD');
            }
            else
            {
                builder?.Append(c);
            }
        }

        return builder?.ToString() ?? value;
    }

    /// <summary>The bytes already read from a stream, then the rest of the stream, which is left open.</summary>
    private sealed class PrefixedStream(ReadOnlyMemory<byte> prefix, Stream stream) : Stream
    {
        private ReadOnlyMemory<byte> _prefix = prefix;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_prefix.IsEmpty)
                return stream.Read(buffer);

            var count = Math.Min(buffer.Length, _prefix.Length);
            _prefix.Span[..count].CopyTo(buffer);
            _prefix = _prefix[count..];
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Node(string name)
    {
        private Dictionary<string, Node>? _index;

        public string Name { get; } = name;

        public List<Node> Children { get; } = [];

        public PdfFormDataField? Field { get; set; }

        public Node GetChild(string name)
        {
            _index ??= new Dictionary<string, Node>(StringComparer.Ordinal);
            if (!_index.TryGetValue(name, out var child))
            {
                child = new Node(name);
                _index.Add(name, child);
                Children.Add(child);
            }

            return child;
        }
    }
}
