using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml.Serialization;

/// <summary>
/// Writes TOML tokens for use by <see cref="TomlConverter"/> implementations.
/// </summary>
/// <remarks>
/// TOML writes the keys of a table before its sub-tables, whatever order the members are written in, so the writer collects
/// the document and writes it as UTF-8 when <see cref="WriteEndDocument"/> is called.
/// </remarks>
public sealed class TomlWriter
{
    private readonly Stack<TomlNode> _stack;
    private readonly int _effectiveMaxDepth;
    private readonly TomlSerializationOperationState _operationState;
    private readonly TextWriter? _textWriter;
    private readonly TomlOutputBuffer? _output;

    // The nodes of a document written by TomlSerializer, which are used again once it is written
    private readonly TomlNodePool? _pool;
    private TomlNode? _root;
    private string? _pendingPropertyName;
    private bool _pendingPropertyNameIsLiteral;
    private TomlDottedKeyHandling? _pendingPropertyDottedKeyHandling;
    private bool _documentStarted;
    private bool _documentEnded;

    // The tables created by the expansion of a dotted key, which a table written later can extend
    private HashSet<TomlTable>? _implicitTables;

    /// <summary>
    /// Initializes a new instance of the <see cref="TomlWriter"/> class.
    /// </summary>
    public TomlWriter(TextWriter writer, TomlSerializerOptions? options = null)
        : this(writer, output: null, options, operationState: null)
    {
        ArgumentNullException.ThrowIfNull(writer);
    }

    internal TomlWriter(TextWriter? writer, TomlOutputBuffer? output, TomlSerializerOptions? options, TomlSerializationOperationState? operationState, TomlNodePool? pool = null)
    {
        _pool = pool;
        _textWriter = writer;
        _output = output;
        Options = options ?? TomlSerializerOptions.Default;
        _operationState = operationState ?? new TomlSerializationOperationState(Options);
        _stack = new Stack<TomlNode>();
        _effectiveMaxDepth = TomlDepthHelper.GetEffectiveMaxDepth(Options.MaxDepth);
    }

    internal TomlNode? RootValue => _root;

    internal TomlTable? CurrentTable => _stack.Count > 0 && _stack.Peek() is TomlTable table ? table : null;

    internal bool CanWriteTableArrayValue => _stack.Count > 0 && _stack.Peek() is TomlTable && _pendingPropertyName is not null;

    internal void TryAttachMetadata(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        if (Options.MetadataStore is not { } store)
        {
            return;
        }

        if (!store.TryGetProperties(instance, out var metadata) || metadata is null)
        {
            return;
        }

        // The writer adds the formatting of the members to the metadata of the table, which must not change the store
        if (CurrentTable is { } table)
        {
            table.PropertiesMetadata = table.PropertiesMetadata is { } existing ? TomlPropertiesMetadata.Merge(existing, metadata) : metadata.Clone();
        }
    }

    /// <summary>
    /// Gets the options instance used by this writer.
    /// </summary>
    public TomlSerializerOptions Options { get; }

    internal TomlSerializationOperationState OperationState => _operationState;

    [RequiresUnreferencedCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    internal TomlTypeInfo ResolveTypeInfo(Type type)
    {
        return _operationState.ResolveTypeInfo(type);
    }

    /// <summary>
    /// Writes the start of a TOML document.
    /// </summary>
    public void WriteStartDocument()
    {
        if (_documentStarted)
        {
            throw new InvalidOperationException("Document has already started.");
        }

        _documentStarted = true;
    }

    /// <summary>
    /// Writes the end of a TOML document.
    /// </summary>
    public void WriteEndDocument()
    {
        if (!_documentStarted)
        {
            throw new InvalidOperationException("Document has not started.");
        }

        if (_documentEnded)
        {
            throw new InvalidOperationException("Document has already ended.");
        }

        if (_stack.Count != 0)
        {
            throw new InvalidOperationException("Unbalanced container writes.");
        }

        if (_root is null)
        {
            throw new TomlException("No root value was written.");
        }

        if (_root is not TomlTable rootTable)
        {
            throw new TomlException($"The root value must be a TOML table, but was `{_root.GetType().FullName}`.");
        }

        if (_output is not null)
        {
            TomlModelTextWriter.WriteDocument(_output, rootTable, Options);
        }
        else if (_textWriter is not null)
        {
            using var output = new TomlOutputBuffer();
            TomlModelTextWriter.WriteDocument(output, rootTable, Options);
            WriteUtf8(_textWriter, output.WrittenSpan);
        }

        _documentEnded = true;
    }

    internal static void WriteUtf8(TextWriter writer, ReadOnlySpan<byte> utf8)
    {
        const int ChunkSize = 4096;
        var decoder = Encoding.UTF8.GetDecoder();
        Span<char> chars = stackalloc char[ChunkSize];
        while (!utf8.IsEmpty)
        {
            var byteCount = Math.Min(utf8.Length, ChunkSize);
            decoder.Convert(utf8[..byteCount], chars, flush: byteCount == utf8.Length, out var bytesUsed, out var charsUsed, out _);
            writer.Write(chars[..charsUsed]);
            utf8 = utf8[bytesUsed..];
        }
    }

    /// <summary>
    /// Writes the start of a table value.
    /// </summary>
    public void WriteStartTable() => WriteStartTable(capacity: 0);

    /// <summary>
    /// Writes the start of a table value, sized for the expected number of keys, such as the number of members of a type.
    /// </summary>
    /// <param name="capacity">The expected number of keys. The table can contain more keys.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public void WriteStartTable(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        ValidateContainerDepth();
        var inline = _stack.Count > 0 && _stack.Peek() is TomlArray;
        var table = _pool?.RentTable(inline, capacity) ?? new TomlTable(inline, capacity);

        // The table can be an existing table created by the expansion of a dotted key
        _stack.Push((TomlTable)WriteValue(table));
    }

    /// <summary>
    /// Writes the start of an inline table value.
    /// </summary>
    public void WriteStartInlineTable()
    {
        ValidateContainerDepth();
        var table = _pool?.RentTable(inline: true, capacity: 0) ?? new TomlTable(inline: true);
        WriteValue(table);
        _stack.Push(table);
    }

    /// <summary>
    /// Writes the end of an inline table value.
    /// </summary>
    public void WriteEndInlineTable()
    {
        if (_stack.Count == 0 || _stack.Peek() is not TomlTable { IsInline: true })
        {
            throw new InvalidOperationException("No inline table to end.");
        }

        _stack.Pop();
    }

    /// <summary>
    /// Writes the end of a table value.
    /// </summary>
    public void WriteEndTable()
    {
        if (_stack.Count == 0 || _stack.Peek() is not TomlTable)
        {
            throw new InvalidOperationException("No table to end.");
        }

        _stack.Pop();
    }

    /// <summary>
    /// Writes a property name within the current table context.
    /// </summary>
    /// <param name="name">The property name.</param>
    public void WritePropertyName(string name)
    {
        WritePropertyNameCore(name, isLiteral: false, dottedKeyHandling: null);
    }

    internal void WritePropertyName(string name, TomlDottedKeyHandling? dottedKeyHandling)
    {
        WritePropertyNameCore(name, isLiteral: false, dottedKeyHandling);
    }

    internal void WritePropertyNameLiteral(string name)
    {
        WritePropertyNameCore(name, isLiteral: true, dottedKeyHandling: null);
    }

    private void WritePropertyNameCore(string name, bool isLiteral, TomlDottedKeyHandling? dottedKeyHandling)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_stack.Count == 0 || _stack.Peek() is not TomlTable)
        {
            throw new InvalidOperationException("Property names can only be written inside a table.");
        }

        _pendingPropertyName = name;
        _pendingPropertyNameIsLiteral = isLiteral;
        _pendingPropertyDottedKeyHandling = dottedKeyHandling;
    }

    /// <summary>
    /// Writes the start of an array value.
    /// </summary>
    public void WriteStartArray()
    {
        ValidateContainerDepth();
        var array = _pool?.RentArray() ?? new TomlArray();
        WriteValue(array);
        _stack.Push(array);
    }

    /// <summary>
    /// Writes the start of an array-of-tables value.
    /// </summary>
    /// <remarks>
    /// This method writes an array container whose elements must be tables.
    /// </remarks>
    public void WriteStartTableArray()
    {
        ValidateContainerDepth();
        var array = _pool?.RentTableArray() ?? new TomlTableArray();
        WriteValue(array);
        _stack.Push(array);
    }

    /// <summary>
    /// Writes the end of an array value.
    /// </summary>
    public void WriteEndArray()
    {
        if (_stack.Count == 0 || _stack.Peek() is not TomlArray)
        {
            throw new InvalidOperationException("No array to end.");
        }

        _stack.Pop();
    }

    /// <summary>
    /// Writes the end of an array-of-tables value.
    /// </summary>
    public void WriteEndTableArray()
    {
        if (_stack.Count == 0 || _stack.Peek() is not TomlTableArray)
        {
            throw new InvalidOperationException("No table array to end.");
        }

        _stack.Pop();
    }

    /// <summary>
    /// Writes a string value.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteStringValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteValue(_pool?.RentString(value) ?? TomlValue.Create(value));
    }

    /// <summary>
    /// Writes an integer value.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteIntegerValue(long value)
    {
        WriteValue(_pool?.RentInteger(value) ?? TomlValue.Create(value));
    }

    /// <summary>
    /// Writes a floating point value.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteFloatValue(double value)
    {
        WriteValue(_pool?.RentFloat(value) ?? TomlValue.Create(value));
    }

    // Writes a scalar that another TomlWriter produced, so it is already a TOML value
    internal void WriteWrittenValue(object value)
    {
        WriteValue(value as TomlNode ?? TomlValue.CreateFromObject(value));
    }

    /// <summary>
    /// Writes a single-precision floating point value with its own round-trip formatting.
    /// </summary>
    /// <remarks>Widening the value to <see cref="double"/> would add digits, such as <c>0.10000000149011612</c> for <c>0.1f</c>.</remarks>
    /// <param name="value">The value.</param>
    public void WriteFloatValue(float value)
    {
        WriteValue(TomlValue.Create(value));
    }

    /// <summary>
    /// Writes a decimal value as a TOML float.
    /// </summary>
    /// <remarks>The value is not converted to <see cref="double"/>, which would lose digits. <see cref="TomlReader.GetDecimal"/> reads it back.</remarks>
    /// <param name="value">The value.</param>
    public void WriteDecimalValue(decimal value)
    {
        WriteValue(TomlValue.Create(value));
    }

    // Writes a finite float from its invariant text, such as the exact digits of a Decimal128
    internal void WriteFloatLiteral(string text)
    {
        WriteValue(TomlValue.CreateFromObject(new TomlFloatLiteral(text)));
    }

    /// <summary>
    /// Writes a boolean value.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteBooleanValue(bool value)
    {
        WriteValue(_pool?.RentBoolean(value) ?? TomlValue.Create(value));
    }

    /// <summary>
    /// Writes a TOML date/time value.
    /// </summary>
    /// <param name="value">The value.</param>
    public void WriteDateTimeValue(TomlDateTime value)
    {
        WriteValue(_pool?.RentDateTime(value) ?? TomlValue.Create(value));
    }

    // Returns the value stored in the document
    private TomlNode WriteValue(TomlNode value)
    {
        if (!_documentStarted)
        {
            throw new InvalidOperationException("Document has not started.");
        }

        if (_documentEnded)
        {
            throw new InvalidOperationException("Document has already ended.");
        }

        if (_stack.Count == 0)
        {
            _root = value;
            return value;
        }

        var parent = _stack.Peek();
        if (parent is TomlTable table)
        {
            if (_pendingPropertyName is null)
            {
                throw new InvalidOperationException("A property name must be written before writing a value into a table.");
            }

            var stored = WriteTableValue(table, _pendingPropertyName, value, _pendingPropertyNameIsLiteral, _pendingPropertyDottedKeyHandling);
            _pendingPropertyName = null;
            _pendingPropertyNameIsLiteral = false;
            _pendingPropertyDottedKeyHandling = null;
            return stored;
        }

        if (parent is TomlArray array)
        {
            array.Add(value);
            return value;
        }

        if (parent is TomlTableArray tableArray)
        {
            if (value is not TomlTable childTable)
            {
                throw new TomlException($"Array-of-tables values must be tables, but encountered `{value.GetType().FullName}`.");
            }

            tableArray.Add(childTable);
            return value;
        }

        throw new InvalidOperationException($"Unsupported container type `{parent.GetType().FullName}`.");
    }

    internal void ApplyPropertyMetadata(string propertyName, TomlPropertyMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(propertyName);
        ArgumentNullException.ThrowIfNull(metadata);
        if (CurrentTable is not { } table)
        {
            throw new InvalidOperationException("Property metadata can only be applied inside a table.");
        }

        // The metadata objects are shared with the store or with every instance of the type, so they are never modified
        table.PropertiesMetadata ??= new TomlPropertiesMetadata();
        if (table.PropertiesMetadata.TryGetProperty(propertyName, out var existing))
        {
            var merged = existing.Clone();
            merged.MergeFormattingFrom(metadata);
            table.PropertiesMetadata.SetProperty(propertyName, merged);
        }
        else
        {
            table.PropertiesMetadata.SetProperty(propertyName, metadata);
        }
    }

    private TomlNode WriteTableValue(TomlTable table, string propertyName, TomlNode value, bool isLiteralPropertyName, TomlDottedKeyHandling? dottedKeyHandling)
    {
        var effectiveDottedKeyHandling = dottedKeyHandling ?? Options.DottedKeyHandling;
        if (isLiteralPropertyName || effectiveDottedKeyHandling != TomlDottedKeyHandling.Expand || !propertyName.Contains('.', StringComparison.Ordinal))
        {
            return SetValue(table, propertyName, value, propertyName);
        }

        // Expand "a.b.c" into nested tables. A key with an empty segment, such as "a..b" or "a.", is written as is, and is
        // checked before any table is created.
        var segments = propertyName.Split('.');
        if (Array.IndexOf(segments, string.Empty) >= 0)
        {
            return SetValue(table, propertyName, value, propertyName);
        }

        var current = table;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i];
            if (!current.TryGetValue(segment, out var existing))
            {
                var next = new TomlTable();
                current[segment] = next;
                (_implicitTables ??= new HashSet<TomlTable>(ReferenceEqualityComparer.Instance)).Add(next);
                current = next;
                continue;
            }

            if (existing is TomlTable nextTable)
            {
                current = nextTable;
                continue;
            }

            throw new TomlException($"Cannot expand dotted key '{propertyName}' because '{segment}' is already set to `{existing.GetType().FullName}`.");
        }

        // The formatting of the member applies to the key it is written as, in the table it is written to
        if (table.PropertiesMetadata is { } metadata && metadata.TryGetProperty(propertyName, out var propertyMetadata))
        {
            metadata.RemoveProperty(propertyName);
            current.PropertiesMetadata ??= new TomlPropertiesMetadata();
            current.PropertiesMetadata.SetProperty(segments[^1], propertyMetadata);
        }

        return SetValue(current, segments[^1], value, propertyName);
    }

    // A key written twice (for example two members that map to the same name) would silently lose a value. Only a
    // table created by the expansion of a dotted key (a.b = 1) can be extended by a table written later (a).
    private TomlNode SetValue(TomlTable table, string key, TomlNode value, string propertyName)
    {
        if (table.TryGetValueWithoutMap(key, out var existing))
        {
            if (value is TomlTable { IsInline: false, Count: 0 } && existing is TomlTable existingTable && _implicitTables?.Remove(existingTable) == true)
            {
                return existingTable;
            }

            throw new TomlException($"The TOML key '{propertyName}' is written more than once.");
        }

        table.AddNew(key, value);
        return value;
    }

    private void ValidateContainerDepth()
    {
        var nextDepth = _stack.Count + 1;
        if (nextDepth > _effectiveMaxDepth)
        {
            TomlDepthHelper.ThrowDepthExceeded(_effectiveMaxDepth);
        }

        TomlDepthHelper.EnsureSufficientExecutionStack();
    }
}
