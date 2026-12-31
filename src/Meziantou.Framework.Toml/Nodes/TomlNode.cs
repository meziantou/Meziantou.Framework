using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Nodes;

/// <summary>
/// The base class of the mutable TOML document model: <see cref="TomlTable"/>, <see cref="TomlArray"/>,
/// <see cref="TomlTableArray"/> and <see cref="TomlValue"/>.
/// </summary>
/// <remarks>
/// A node has at most one parent. Use <see cref="DeepClone"/> to add a copy of a node to another container.
/// </remarks>
public abstract partial class TomlNode
{
    private protected TomlNode()
    {
    }

    /// <summary>Gets the table or array that contains the node.</summary>
    public TomlNode? Parent { get; private set; }

    /// <summary>Gets the root of the tree that contains the node.</summary>
    public TomlNode Root
    {
        get
        {
            var node = this;
            while (node.Parent is { } parent)
            {
                node = parent;
            }

            return node;
        }
    }

    /// <summary>Gets or sets the value of a key of the table. The getter returns <see langword="null"/> when the table has no such key.</summary>
    /// <exception cref="InvalidOperationException">The node is not a table.</exception>
    public TomlNode? this[string key]
    {
        get => AsTable()[key];
        set => AsTable()[key] = value;
    }

    /// <summary>Gets or sets the element at an index of the array.</summary>
    /// <exception cref="InvalidOperationException">The node is not an array.</exception>
    public TomlNode this[int index]
    {
        get => this switch
        {
            TomlArray array => array[index],
            TomlTableArray tableArray => tableArray[index],
            _ => throw new InvalidOperationException($"The node of type '{GetType().Name}' is not an array."),
        };
        set
        {
            switch (this)
            {
                case TomlArray array:
                    array[index] = value;
                    break;
                case TomlTableArray tableArray:
                    tableArray[index] = value as TomlTable ?? throw new ArgumentException("An array of tables can only contain tables.", nameof(value));
                    break;
                default:
                    throw new InvalidOperationException($"The node of type '{GetType().Name}' is not an array.");
            }
        }
    }

    /// <summary>Gets the kind of the value.</summary>
    public abstract TomlValueKind GetValueKind();

    /// <summary>Gets the node as a table.</summary>
    /// <exception cref="InvalidOperationException">The node is not a table.</exception>
    public TomlTable AsTable() => this as TomlTable ?? throw new InvalidOperationException($"The node of type '{GetType().Name}' is not a table.");

    /// <summary>Gets the node as an array.</summary>
    /// <exception cref="InvalidOperationException">The node is not an array.</exception>
    public TomlArray AsArray() => this as TomlArray ?? throw new InvalidOperationException($"The node of type '{GetType().Name}' is not an array.");

    /// <summary>Gets the node as an array of tables.</summary>
    /// <exception cref="InvalidOperationException">The node is not an array of tables.</exception>
    public TomlTableArray AsTableArray() => this as TomlTableArray ?? throw new InvalidOperationException($"The node of type '{GetType().Name}' is not an array of tables.");

    /// <summary>Gets the node as a value.</summary>
    /// <exception cref="InvalidOperationException">The node is not a value.</exception>
    public TomlValue AsValue() => this as TomlValue ?? throw new InvalidOperationException($"The node of type '{GetType().Name}' is not a value.");

    /// <summary>Gets the value of the node converted to <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">The node is not a value, or its value cannot be converted.</exception>
    public T GetValue<T>() => AsValue().GetValue<T>();

    /// <summary>Gets a copy of the node and its descendants, without a parent.</summary>
    public abstract TomlNode DeepClone();

    /// <summary>Compares two nodes and their descendants.</summary>
    /// <remarks>Tables are equal when they have the same keys with equal values, in any order. Integers are compared by value, so <c>1</c> stored as an <see cref="int"/> equals <c>1</c> stored as a <see cref="long"/>. Floats are equal when their TOML texts read back to the same <see cref="double"/>, so <c>0.1</c> stored as a <see cref="float"/> or a <see cref="decimal"/> equals <c>0.1</c> stored as a <see cref="double"/>.</remarks>
    public static bool DeepEquals(TomlNode? node1, TomlNode? node2)
    {
        if (ReferenceEquals(node1, node2))
        {
            return true;
        }

        if (node1 is null || node2 is null)
        {
            return false;
        }

        TomlDepthHelper.EnsureSufficientExecutionStack();
        return node1.DeepEqualsCore(node2);
    }

    private protected abstract bool DeepEqualsCore(TomlNode other);

    /// <summary>Gets the path of the node from its root, such as <c>$.servers[0].name</c>.</summary>
    /// <remarks>A key that is not a bare key is quoted and escaped like a TOML basic string, such as <c>$["a\\b"]</c>.</remarks>
    public string GetPath()
    {
        var segments = new List<string>();
        var node = this;
        while (node.Parent is { } parent)
        {
            switch (parent)
            {
                case TomlTable table:
                    var key = table.GetKeyOf(node);
                    segments.Add(TomlTextFormatter.IsBareKey(key) ? "." + key : "[\"" + key.EscapeForToml() + "\"]");
                    break;
                case TomlArray array:
                    segments.Add("[" + array.IndexOf(node).ToString(System.Globalization.CultureInfo.InvariantCulture) + "]");
                    break;
                case TomlTableArray tableArray:
                    segments.Add("[" + tableArray.IndexOf((TomlTable)node).ToString(System.Globalization.CultureInfo.InvariantCulture) + "]");
                    break;
            }

            node = parent;
        }

        var builder = new StringBuilder("$");
        for (var i = segments.Count - 1; i >= 0; i--)
        {
            builder.Append(segments[i]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Writes the node with a writer: a table as key/value pairs and sub-tables where the writer expects a key, and as an inline table otherwise.
    /// </summary>
    /// <param name="writer">The writer.</param>
    public abstract void WriteTo(Utf8TomlWriter writer);

    /// <summary>Gets the TOML text of the node: a document for a table, inline or not, and a value for the other nodes.</summary>
    /// <param name="options">The options of the writer.</param>
    public string ToTomlString(Utf8TomlWriterOptions options = default)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer, options))
        {
            if (this is not TomlTable)
            {
                // A value is written as the value of a key, which is removed from the text
                writer.WritePropertyNameRaw("a"u8);
                var start = writer.BytesPending;
                WriteTo(writer);
                writer.Flush();
                return Encoding.UTF8.GetString(buffer.WrittenSpan[start..]).TrimEnd('\r', '\n');
            }

            WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <inheritdoc />
    public override string ToString() => ToTomlString();

    internal void AttachTo(TomlNode parent)
    {
        if (Parent is not null)
        {
            throw ThrowHelper.GetExpectingNoParentException();
        }

        // Only a node with children can contain its new parent
        if (!HasChildren && !ReferenceEquals(parent, this))
        {
            Parent = parent;
            return;
        }

        for (var node = parent; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node, this))
            {
                throw new InvalidOperationException("A node cannot be added to itself or to one of its descendants.");
            }
        }

        Parent = parent;
    }

    internal void Detach() => Parent = null;

    internal void SetParentUnchecked(TomlNode parent) => Parent = parent;

    // For a node of the pool of the serializer, which is used again once the document is written
    internal void ClearParent() => Parent = null;

    private protected virtual bool HasChildren => false;

    internal static TomlNode? Attach(TomlNode parent, TomlNode? node)
    {
        node?.AttachTo(parent);
        return node;
    }

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(string value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(bool value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(int value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(long value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(double value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(float value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(decimal value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(TomlDateTime value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(DateTime value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(DateTimeOffset value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(DateOnly value) => TomlValue.Create(value);

    /// <summary>Creates a value node.</summary>
    public static implicit operator TomlNode(TimeOnly value) => TomlValue.Create(value);

    /// <summary>Gets the value of a node.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static explicit operator string?(TomlNode? value) => value?.GetValue<string>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator bool(TomlNode value) => Required(value).GetValue<bool>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator int(TomlNode value) => Required(value).GetValue<int>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator long(TomlNode value) => Required(value).GetValue<long>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator double(TomlNode value) => Required(value).GetValue<double>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator float(TomlNode value) => Required(value).GetValue<float>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator decimal(TomlNode value) => Required(value).GetValue<decimal>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator TomlDateTime(TomlNode value) => Required(value).GetValue<TomlDateTime>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator DateTime(TomlNode value) => Required(value).GetValue<DateTime>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator DateTimeOffset(TomlNode value) => Required(value).GetValue<DateTimeOffset>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator DateOnly(TomlNode value) => Required(value).GetValue<DateOnly>();

    /// <summary>Gets the value of a node.</summary>
    public static explicit operator TimeOnly(TomlNode value) => Required(value).GetValue<TimeOnly>();

    private static TomlNode Required(TomlNode value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value;
    }

    /// <summary>Creates a node from an element of a <see cref="TomlDocument"/>.</summary>
    /// <param name="element">The element.</param>
    public static TomlNode Create(TomlElement element)
    {
        if (element.ValueKind == TomlValueKind.Undefined)
        {
            throw new ArgumentException("The element is undefined.", nameof(element));
        }

        var document = element.Document;
        return Create(document, element.RowIndex, element.RowIndex == TomlDocument.RootRow ? document.CreateKeyNameCache() : null, level: 0);
    }

    // The methods that create the nodes of a level use little stack compared to what the check leaves
    private const int LevelsBetweenStackChecks = 16;

    private static TomlNode Create(TomlDocument document, int rowIndex, TomlDocument.KeyNameCache? keyNames, int level)
    {
        ref var row = ref document.GetRow(rowIndex);
        return row.Kind == TomlDocument.RowKind.Value ? CreateValue(document, row) : CreateContainer(document, row, keyNames, level);
    }

    private static TomlNode CreateContainer(TomlDocument document, in TomlDocument.Row row, TomlDocument.KeyNameCache? keyNames, int level)
    {
        if (level % LevelsBetweenStackChecks == 0)
        {
            TomlDepthHelper.EnsureSufficientExecutionStack();
        }

        return row.Kind switch
        {
            TomlDocument.RowKind.Array => CreateArray(document, row, keyNames, level + 1),
            TomlDocument.RowKind.ArrayOfTables => CreateTableArray(document, row, keyNames, level + 1),
            _ => CreateTable(document, row, keyNames, level + 1),
        };
    }

    private static TomlValue CreateValue(TomlDocument document, in TomlDocument.Row row)
    {
        ref readonly var token = ref row.Token;
        switch (token.Type)
        {
            case Utf8TomlTokenType.String:
                return new TomlValue<string>(Utf8TomlStringDecoder.GetString(document.GetValueSpan(row), token.Flags));
            case Utf8TomlTokenType.Integer:
                return new TomlValue<long>(token.Data);
            case Utf8TomlTokenType.Float:
                return new TomlValue<double>(BitConverter.Int64BitsToDouble(token.Data));
            case Utf8TomlTokenType.Boolean:
                return new TomlValue<bool>(token.Data != 0);
            default:
                Utf8TomlReader.TryGetTomlDateTime(document.Buffer, token, out var dateTime);
                return new TomlValue<TomlDateTime>(dateTime);
        }
    }

    private static TomlArray CreateArray(TomlDocument document, in TomlDocument.Row row, TomlDocument.KeyNameCache? keyNames, int level)
    {
        ref var container = ref document.GetContainer(row);
        var child = container.FirstChild;

        if (child < 0)
        {
            return new TomlArray([]);
        }

        var items = new TomlNode[container.ChildCount];
        var array = new TomlArray(items);

        // A span is written without the check of the type of the elements of an array
        foreach (ref var item in items.AsSpan())
        {
            ref var childRow = ref document.GetRow(child);
            var node = childRow.Kind == TomlDocument.RowKind.Value ? CreateValue(document, childRow) : CreateContainer(document, childRow, keyNames, level);
            node.SetParentUnchecked(array);
            item = node;
            child = childRow.NextSibling;
        }

        return array;
    }

    private static TomlTableArray CreateTableArray(TomlDocument document, in TomlDocument.Row row, TomlDocument.KeyNameCache? keyNames, int level)
    {
        ref var container = ref document.GetContainer(row);
        var child = container.FirstChild;
        var tables = new TomlTable[container.ChildCount];
        for (var i = 0; i < tables.Length; i++)
        {
            tables[i] = (TomlTable)Create(document, child, keyNames, level);
            child = document.GetRow(child).NextSibling;
        }

        return new TomlTableArray(tables);
    }

    // The keys of a document are unique, and the values are new
    private static TomlTable CreateTable(TomlDocument document, in TomlDocument.Row row, TomlDocument.KeyNameCache? keyNames, int level)
    {
        ref var container = ref document.GetContainer(row);
        var child = container.FirstChild;
        var table = new TomlTable(row.Kind == TomlDocument.RowKind.InlineTable, container.ChildCount);
        var tableKeyNames = container.ChildCount <= TomlDocument.KeyNameCache.MaxTableKeyCount ? keyNames : null;
        while (child >= 0)
        {
            ref var childRow = ref document.GetRow(child);
            table.AddUnchecked(document.GetKeyName(childRow, tableKeyNames), Create(document, child, keyNames, level));
            child = childRow.NextSibling;
        }

        return table;
    }
}
