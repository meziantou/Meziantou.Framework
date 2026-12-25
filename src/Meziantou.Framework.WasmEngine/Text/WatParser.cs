using System.Text;

namespace Meziantou.Framework.WasmEngine.Text;

/// <summary>The names and the number of the items of an index space.</summary>
/// <param name="kind">The kind of the items, for the messages.</param>
/// <param name="identifierKind">The kind of the identifiers, for the message of a duplicate.</param>
internal sealed class IndexSpace(string kind, string? identifierKind = null)
{
    private Dictionary<string, int>? _names;

    public string Kind { get; } = kind;

    public int Count { get; private set; }

    /// <summary>Adds an item, with an optional name, and returns its index.</summary>
    public int Add(string? name, int position)
    {
        if (name is not null)
        {
            _names ??= new(StringComparer.Ordinal);
            if (_names.ContainsKey(name))
                throw new WatException("duplicate " + (identifierKind ?? Kind) + " $" + name, position);

            _names.Add(name, Count);
        }

        return Count++;
    }

    public bool TryGetIndex(string name, out int index)
    {
        index = 0;
        return _names is not null && _names.TryGetValue(name, out index);
    }
}

/// <summary>What the binary format of a module does not keep: the names of the parameters, and the positions of the exports in the text.</summary>
internal sealed class WatModuleInfo
{
    /// <summary>The names of the parameters of each function (null for a parameter without name, or for a function without parameter name).</summary>
    public List<IReadOnlyList<string?>?> FunctionParameterNames { get; } = [];

    /// <summary>The name and the position of each export.</summary>
    public List<(string Name, int Position)> Exports { get; } = [];
}

/// <summary>Converts a module of the text format to the binary format (https://webassembly.github.io/spec/core/text/modules.html).</summary>
internal sealed partial class WatParser
{
    private sealed class TypeDefinition
    {
        public string? Name { get; init; }

        public required SNode Composite { get; init; }

        public bool Final { get; init; } = true;

        /// <summary>The declared supertypes (more than one is valid text, but not a valid module).</summary>
        public List<SNode> Supers { get; init; } = [];

        /// <summary>Whether the type is a final function type without supertype, alone in its recursive group: an implicit type use can reuse it.</summary>
        public bool IsPlain { get; set; }

        public Dictionary<string, int> FieldNames { get; } = new(StringComparer.Ordinal);

        /// <summary>The signature of a function type, once a type use needs it.</summary>
        public FunctionSignature? Signature { get; set; }
    }

    /// <summary>The parameters and the results of a function type. <see cref="Key"/> is the same for two signatures only when they have the same types.</summary>
    private sealed record FunctionSignature(string Key, int ParameterCount, int ResultCount, SNode? FirstResult, List<string?>? ParameterNames);

    /// <summary>
    /// A type use: the index of the type, the number of its parameters, and the names of the parameters when the type use names
    /// one. <see cref="HasSignature"/> is false when the type use is only an index.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct TypeUse(int TypeIndex, int ParameterCount, List<string?>? ParameterNames, bool HasSignature);

    private sealed record ImplicitType(FunctionSignature Signature, ByteWriter Encoding);

    private readonly CancellationToken _cancellationToken;
    private int _steps;
    private readonly WatModuleInfo? _info;

    private readonly List<TypeDefinition> _types = [];
    private readonly List<(int Start, int Count, bool IsRec)> _recGroups = [];

    /// <summary>The types that the type uses add after the types of the module, in the order of the text.</summary>
    private readonly List<ImplicitType> _implicitTypes = [];

    /// <summary>The first function type that an implicit type use can be, by signature.</summary>
    private Dictionary<string, int>? _functionTypes;

    /// <summary>The smallest index of a type use that is not the index of a type yet.</summary>
    private int _unknownTypeIndex = int.MaxValue;
    private readonly IndexSpace _typeSpace;
    private readonly IndexSpace _functionSpace = new("function");
    private readonly IndexSpace _tableSpace = new("table");
    private readonly IndexSpace _memorySpace = new("memory");
    private readonly IndexSpace _globalSpace = new("global");
    private readonly IndexSpace _tagSpace = new("tag");
    private readonly IndexSpace _elementSpace = new("elem segment");
    private readonly IndexSpace _dataSpace = new("data segment");

    private readonly ByteWriter _imports = new();
    private int _importCount;
    private readonly ByteWriter _functions = new();
    private int _functionCount;
    private readonly ByteWriter _tables = new();
    private int _tableCount;
    private readonly ByteWriter _memories = new();
    private int _memoryCount;
    private readonly ByteWriter _tags = new();
    private int _tagCount;
    private readonly ByteWriter _globals = new();
    private int _globalCount;
    private readonly ByteWriter _exports = new();
    private int _exportCount;
    private int _start = -1;

    /// <summary>The custom sections, by placement.</summary>
    private readonly Dictionary<string, List<(string Name, byte[] Data, int Position)>> _customSections = new(StringComparer.Ordinal);
    private readonly ByteWriter _elements = new();
    private int _elementCount;
    private readonly ByteWriter _code = new();
    private readonly ByteWriter _data = new();
    private int _dataCount;

    // The bytes of the current signature or type, and of the current function body
    private readonly ByteWriter _scratch = new();
    private readonly ByteWriter _body = new();

    private WatParser(IndexSpace typeSpace, WatModuleInfo? info, CancellationToken cancellationToken)
    {
        _typeSpace = typeSpace;
        _info = info;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Converts the nodes of a text that is a module, or the fields of a module.</summary>
    /// <exception cref="WatException">The text is not valid.</exception>
    public static byte[] ParseModule(List<SNode> nodes, WatModuleInfo? info = null, CancellationToken cancellationToken = default)
        => nodes.Count == 1 && nodes[0].IsListOf("module") ? EncodeModule(nodes[0], info, cancellationToken) : EncodeModuleFields(nodes, 0, info, cancellationToken);

    /// <summary>Converts a <c>(module ...)</c> node: the text format, <c>(module binary "..."*)</c> or <c>(module quote "..."*)</c>.</summary>
    /// <exception cref="WatException">The text is not valid.</exception>
    public static byte[] EncodeModule(SNode module, WatModuleInfo? info = null, CancellationToken cancellationToken = default)
    {
        var items = module.Items!;
        var index = 1;
        if (index < items.Count && items[index].IsKeyword("definition"))
        {
            index++;
        }

        GetId(items, ref index);
        if (index < items.Count && items[index].IsKeyword("binary"))
            return ConcatenateStrings(items, index + 1);

        if (index < items.Count && items[index].IsKeyword("quote"))
        {
            // The strings are concatenated, then decoded
            var text = DecodeUtf8(ConcatenateStrings(items, index + 1), module.Position);
            return ParseModule(SExpressionReader.Parse("(module " + text + "\n)", cancellationToken), info, cancellationToken);
        }

        return EncodeModuleFields(items, index, info, cancellationToken);
    }

    /// <summary>Concatenates the bytes of the strings from <paramref name="start"/> to the end of the list.</summary>
    public static byte[] ConcatenateStrings(List<SNode> items, int start)
    {
        var writer = new ByteWriter();
        for (var i = start; i < items.Count; i++)
        {
            writer.Bytes(GetStringBytes(items[i]));
        }

        return writer.ToArray();
    }

    private static byte[] EncodeModuleFields(List<SNode> fields, int start, WatModuleInfo? info, CancellationToken cancellationToken)
    {
        var parser = new WatParser(new IndexSpace("type"), info, cancellationToken);
        var module = parser.Encode(fields, start);
        if (parser._unknownTypeIndex >= parser._types.Count + parser._implicitTypes.Count)
            return module;

        // A type use has the index of a type that a later type use adds: the number of its parameters, which are the first
        // locals of a function, was not known. The module is encoded again with all the types.
        info?.FunctionParameterNames.Clear();
        info?.Exports.Clear();
        var secondParser = new WatParser(new IndexSpace("type"), info, cancellationToken);
        secondParser._implicitTypes.AddRange(parser._implicitTypes);
        return secondParser.Encode(fields, start);
    }

    private void CheckCancellation()
    {
        if ((++_steps & 0xFFF) == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private byte[] Encode(List<SNode> fields, int start)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        DeclareFields(fields, start);
        EncodeFields(fields, start);

        var module = new ByteWriter();
        module.Bytes([0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00]);
        WriteCustomSections(module, "before", "first");
        var types = EncodeTypes(out var typeCount);
        WriteSection(module, "type", 1, types, typeCount);
        WriteSection(module, "import", 2, _imports, _importCount);
        WriteSection(module, "func", 3, _functions, _functionCount);
        WriteSection(module, "table", 4, _tables, _tableCount);
        WriteSection(module, "memory", 5, _memories, _memoryCount);
        WriteSection(module, "tag", 13, _tags, _tagCount);
        WriteSection(module, "global", 6, _globals, _globalCount);
        WriteSection(module, "export", 7, _exports, _exportCount);
        WriteIndexSection(module, "start", 8, _start >= 0 ? _start : null);
        WriteSection(module, "elem", 9, _elements, _elementCount);
        WriteIndexSection(module, "datacount", 12, _dataCount > 0 ? _dataCount : null);
        WriteSection(module, "code", 10, _code, _functionCount);
        WriteSection(module, "data", 11, _data, _dataCount);
        WriteCustomSections(module, "after", "last");
        if (_customSections.Count > 0)
            throw new WatException("malformed annotation: unknown placement of a custom section", _customSections.Values.Min(sections => sections[0].Position));

        return module.ToArray();
    }

    private void WriteSection(ByteWriter module, string name, byte id, ByteWriter content, int count)
    {
        WriteCustomSections(module, "before", name);
        if (count > 0)
        {
            module.Section(id, content, count);
        }

        WriteCustomSections(module, "after", name);
    }

    /// <summary>Writes a section whose content is an index or a count.</summary>
    private void WriteIndexSection(ByteWriter module, string name, byte id, int? value)
    {
        WriteCustomSections(module, "before", name);
        if (value is { } index)
        {
            var content = new ByteWriter();
            content.U32((uint)index);
            module.Section(id, content);
        }

        WriteCustomSections(module, "after", name);
    }

    /// <summary>Writes the custom sections placed before or after a section (or first, or last).</summary>
    private void WriteCustomSections(ByteWriter module, string direction, string section)
    {
        if (_customSections.Count == 0)
            return;

        var placement = direction + " " + section;
        if (!_customSections.TryGetValue(placement, out var sections))
            return;

        _customSections.Remove(placement);
        var content = new ByteWriter();
        foreach (var (name, data, _) in sections)
        {
            CheckCancellation();
            content.Truncate(0);
            content.Name(name);
            content.Bytes(data);
            module.Section(0, content);
        }
    }

    /// <summary>Reads a custom annotation (https://github.com/WebAssembly/annotations): <c>(@custom "name" (before|after section)? "data"*)</c>.</summary>
    private void ReadCustomSection(SNode field)
    {
        var items = field.Items!;
        if (items.Count < 2 || items[1] is not { IsList: false, Kind: TokenKind.String })
            throw new WatException("malformed annotation: expected the name of the custom section", field.Position);

        var name = GetString(items[1]);
        var placement = "after last";
        var index = 2;
        if (index < items.Count && items[index] is { IsList: true, Items: [{ IsList: false, Kind: TokenKind.Reserved, Text: "before" or "after" } direction, { IsList: false, Kind: TokenKind.Reserved } section] })
        {
            placement = direction.Text + " " + section.Text;
            index++;
        }

        if (!_customSections.TryGetValue(placement, out var sections))
        {
            sections = [];
            _customSections.Add(placement, sections);
        }

        sections.Add((name, ConcatenateStrings(items, index), field.Position));
    }

    // ------------------------------------------------------------------------------------------------------------
    // The names (first pass)
    // ------------------------------------------------------------------------------------------------------------

    private static string? GetId(List<SNode> items, ref int index)
    {
        if (index < items.Count && items[index] is { IsList: false, Kind: TokenKind.Id } id)
        {
            index++;
            return id.Text;
        }

        return null;
    }

    /// <summary>Checks that a field has no item after the ones that were read.</summary>
    private static void ExpectEnd(List<SNode> items, int index)
    {
        if (index < items.Count)
            throw new WatException("unexpected token " + items[index], items[index].Position);
    }

    /// <summary>Whether a definition has an inline import, after its inline exports: <c>(import "module" "name")</c>.</summary>
    private static bool HasInlineImport(List<SNode> items, int index)
    {
        while (index < items.Count && items[index].IsListOf("export"))
        {
            index++;
        }

        return index < items.Count && items[index].IsListOf("import");
    }

    private bool _hasDefinitions;
    private bool _hasTagDefinitions;

    private void DeclareFields(List<SNode> fields, int start)
    {
        for (var f = start; f < fields.Count; f++)
        {
            CheckCancellation();
            var field = fields[f];
            if (!field.IsList || field.Head is not { } head)
                throw new WatException("malformed module field", field.Position);

            var items = field.Items!;
            var index = 1;
            switch (head)
            {
                case "type":
                    DeclareType(field);
                    _recGroups.Add((_types.Count - 1, 1, false));
                    break;

                case "rec":
                    var groupStart = _types.Count;
                    for (var i = 1; i < items.Count; i++)
                    {
                        if (!items[i].IsListOf("type"))
                            throw new WatException("expected a type definition", items[i].Position);

                        DeclareType(items[i]);

                        // (rec (type ...)) is the type (type ...)
                        _types[^1].IsPlain &= items.Count == 2;
                    }

                    _recGroups.Add((groupStart, _types.Count - groupStart, true));
                    break;

                case "import":
                    if (items.Count != 4 || !items[3].IsList)
                        throw new WatException("malformed import", field.Position);

                    CheckImportOrder(items[3].Head, field.Position);
                    var descriptorIndex = 1;
                    var name = GetId(items[3].Items!, ref descriptorIndex);
                    GetSpace(items[3].Head, items[3].Position).Add(name, items[3].Position);
                    break;

                case "func" or "table" or "memory" or "global" or "tag":
                {
                    var name2 = GetId(items, ref index);
                    if (HasInlineImport(items, index))
                    {
                        CheckImportOrder(head, field.Position);
                    }
                    else if (head == "tag")
                    {
                        _hasTagDefinitions = true;
                    }
                    else
                    {
                        _hasDefinitions = true;
                    }

                    GetSpace(head, field.Position).Add(name2, field.Position);

                    // A table or a memory with inline elements or data defines a segment
                    if (head == "table" && items.Any(item => item.IsListOf("elem")))
                    {
                        _elementSpace.Add(null, field.Position);
                    }
                    else if (head == "memory" && items.Any(item => item.IsListOf("data")))
                    {
                        _dataSpace.Add(null, field.Position);
                    }

                    break;
                }

                case "elem":
                    _elementSpace.Add(GetId(items, ref index), field.Position);
                    break;

                case "data":
                    _dataSpace.Add(GetId(items, ref index), field.Position);
                    break;

                case "export" or "start" or "@custom":
                    break;

                default:
                    throw new WatException("unknown module field " + head, field.Position);
            }
        }
    }

    /// <summary>
    /// The imports must precede the definitions of functions, tables, memories and globals. The tags can precede the imports,
    /// as with wat2wasm, but not the imports of tags: the index of an import precedes the index of a definition.
    /// </summary>
    private void CheckImportOrder(string? kind, int position)
    {
        if (_hasDefinitions || (_hasTagDefinitions && kind == "tag"))
            throw new WatException("import after definition", position);
    }

    private IndexSpace GetSpace(string? kind, int position) => kind switch
    {
        "func" => _functionSpace,
        "table" => _tableSpace,
        "memory" => _memorySpace,
        "global" => _globalSpace,
        "tag" => _tagSpace,
        _ => throw new WatException("malformed import or export kind", position),
    };

    private void DeclareType(SNode node)
    {
        var items = node.Items!;
        var index = 1;
        var name = GetId(items, ref index);
        if (index != items.Count - 1 || !items[index].IsList)
            throw new WatException("malformed type definition", node.Position);

        var definition = items[index];
        var final = true;
        var supers = new List<SNode>();
        if (definition.IsListOf("sub"))
        {
            var subItems = definition.Items!;
            var subIndex = 1;
            final = false;
            if (subIndex < subItems.Count && subItems[subIndex].IsKeyword("final"))
            {
                final = true;
                subIndex++;
            }

            while (subIndex < subItems.Count && !subItems[subIndex].IsList)
            {
                supers.Add(subItems[subIndex++]);
            }

            if (subIndex != subItems.Count - 1)
                throw new WatException("malformed sub type", definition.Position);

            definition = subItems[subIndex];
        }

        var type = new TypeDefinition { Name = name, Composite = definition, Final = final, Supers = supers, IsPlain = final && supers.Count == 0 && definition.IsListOf("func") };
        if (definition.IsListOf("struct"))
        {
            var fieldIndex = 0;
            foreach (var field in definition.Items!.Skip(1))
            {
                if (!field.IsListOf("field"))
                    throw new WatException("malformed field", field.Position);

                var fieldItems = field.Items!;
                var nameIndex = 1;
                var fieldName = GetId(fieldItems, ref nameIndex);
                if (fieldName is not null)
                {
                    if (fieldItems.Count != 3)
                        throw new WatException("malformed field", field.Position);

                    if (type.FieldNames.ContainsKey(fieldName))
                        throw new WatException("duplicate field $" + fieldName, field.Position);

                    type.FieldNames.Add(fieldName, fieldIndex);
                }

                fieldIndex += fieldItems.Count - nameIndex;
            }
        }

        _types.Add(type);
        _typeSpace.Add(name, node.Position);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Indices and types
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Resolves an index: a name of the index space, or a number.</summary>
    private static int ResolveIndex(SNode node, IndexSpace space)
    {
        if (TryResolveIndex(node, space, out var index))
            return index;

        throw new WatException("expected a " + space.Kind + " index", node.Position);
    }

    /// <summary>Resolves an index, or returns false when the node is neither a name nor an unsigned number.</summary>
    private static bool TryResolveIndex(SNode node, IndexSpace space, out int index)
    {
        if (node is { IsList: false, Kind: TokenKind.Id })
        {
            if (!space.TryGetIndex(node.Text, out index))
                throw new WatException("unknown " + space.Kind + " $" + node.Text, node.Position);

            return true;
        }

        return TryReadIndexNumber(node, out index);
    }

    private static bool TryReadIndexNumber(SNode node, out int index)
    {
        if (node is { IsList: false, Kind: TokenKind.Number } && WatNumbers.TryParseUnsigned(node.Text.AsSpan(), uint.MaxValue, out var value))
        {
            index = (int)Math.Min(value, int.MaxValue);
            return true;
        }

        index = 0;
        return false;
    }

    private static readonly Dictionary<string, byte> AbstractHeapTypes = new(StringComparer.Ordinal)
    {
        ["func"] = 0x70,
        ["extern"] = 0x6F,
        ["any"] = 0x6E,
        ["eq"] = 0x6D,
        ["i31"] = 0x6C,
        ["struct"] = 0x6B,
        ["array"] = 0x6A,
        ["exn"] = 0x69,
        ["none"] = 0x71,
        ["noextern"] = 0x72,
        ["nofunc"] = 0x73,
        ["noexn"] = 0x74,
    };

    private static readonly Dictionary<string, byte> ReferenceShorthands = new(StringComparer.Ordinal)
    {
        ["funcref"] = 0x70,
        ["externref"] = 0x6F,
        ["anyref"] = 0x6E,
        ["eqref"] = 0x6D,
        ["i31ref"] = 0x6C,
        ["structref"] = 0x6B,
        ["arrayref"] = 0x6A,
        ["exnref"] = 0x69,
        ["nullref"] = 0x71,
        ["nullexternref"] = 0x72,
        ["nullfuncref"] = 0x73,
        ["nullexnref"] = 0x74,
    };

    private void WriteHeapType(SNode node, ByteWriter writer)
    {
        if (!node.IsList && node.Kind == TokenKind.Keyword && AbstractHeapTypes.TryGetValue(node.Text, out var code))
        {
            writer.Byte(code);
            return;
        }

        writer.S64(ResolveIndex(node, _typeSpace));
    }

    /// <summary>Writes a reference type and returns whether it is nullable.</summary>
    private bool WriteRefType(SNode node, ByteWriter writer)
    {
        if (!node.IsList)
        {
            if (node.Kind == TokenKind.Keyword && ReferenceShorthands.TryGetValue(node.Text, out var code))
            {
                writer.Byte(code);
                return true;
            }

            throw new WatException("malformed reference type", node.Position);
        }

        var items = node.Items!;
        if (!node.IsListOf("ref"))
            throw new WatException("malformed reference type", node.Position);

        var nullable = items.Count == 3 && items[1].IsKeyword("null");
        if (items.Count != (nullable ? 3 : 2))
            throw new WatException("malformed reference type", node.Position);

        writer.Byte(nullable ? (byte)0x63 : (byte)0x64);
        WriteHeapType(items[^1], writer);
        return nullable;
    }

    private void WriteValType(SNode node, ByteWriter writer)
    {
        CheckCancellation();
        if (!node.IsList && node.Kind == TokenKind.Keyword)
        {
            switch (node.Text)
            {
                case "i32":
                    writer.Byte(0x7F);
                    return;
                case "i64":
                    writer.Byte(0x7E);
                    return;
                case "f32":
                    writer.Byte(0x7D);
                    return;
                case "f64":
                    writer.Byte(0x7C);
                    return;
                case "v128":
                    writer.Byte(0x7B);
                    return;
            }
        }

        WriteRefType(node, writer);
    }

    private static bool IsRefType(SNode node) => node.IsListOf("ref") || (node is { IsList: false, Kind: TokenKind.Keyword } && ReferenceShorthands.ContainsKey(node.Text));

    private void WriteStorageType(SNode node, ByteWriter writer)
    {
        if (node.IsKeyword("i8"))
        {
            writer.Byte(0x78);
        }
        else if (node.IsKeyword("i16"))
        {
            writer.Byte(0x77);
        }
        else
        {
            WriteValType(node, writer);
        }
    }

    private void WriteFieldType(SNode node, ByteWriter writer)
    {
        if (node.IsListOf("mut"))
        {
            if (node.Items!.Count != 2)
                throw new WatException("malformed mutable type", node.Position);

            WriteStorageType(node.Items[1], writer);
            writer.Byte(1);
        }
        else
        {
            WriteStorageType(node, writer);
            writer.Byte(0);
        }
    }

    private ByteWriter EncodeTypes(out int count)
    {
        var writer = new ByteWriter();
        foreach (var (start, length, isRec) in _recGroups)
        {
            if (isRec)
            {
                writer.Byte(0x4E);
                writer.U32((uint)length);
            }

            for (var i = start; i < start + length; i++)
            {
                EncodeTypeDefinition(_types[i], writer);
            }
        }

        foreach (var type in _implicitTypes)
        {
            writer.Append(type.Encoding);
        }

        count = _recGroups.Count + _implicitTypes.Count;
        return writer;
    }

    private void EncodeTypeDefinition(TypeDefinition type, ByteWriter writer)
    {
        if (!type.Final || type.Supers.Count > 0)
        {
            writer.Byte(type.Final ? (byte)0x4F : (byte)0x50);
            writer.U32((uint)type.Supers.Count);
            foreach (var super in type.Supers)
            {
                writer.U32((uint)ResolveIndex(super, _typeSpace));
            }
        }

        var composite = type.Composite;
        var items = composite.Items!;
        switch (composite.Head)
        {
            case "func":
            {
                var end = 1;
                var signature = ReadSignature(items, ref end, allowNames: true);
                if (end != items.Count)
                    throw new WatException("malformed function type", composite.Position);

                WriteFunctionType(signature, items, 1, writer);
                break;
            }

            case "struct":
            {
                var fields = new ByteWriter();
                var fieldCount = 0;
                foreach (var field in items.Skip(1))
                {
                    var fieldItems = field.Items!;
                    var index = 1;
                    GetId(fieldItems, ref index);
                    for (; index < fieldItems.Count; index++)
                    {
                        WriteFieldType(fieldItems[index], fields);
                        fieldCount++;
                    }
                }

                writer.Byte(0x5F);
                writer.Vector(fields, fieldCount);
                break;
            }

            case "array":
                if (items.Count != 2)
                    throw new WatException("malformed array type", composite.Position);

                writer.Byte(0x5E);
                WriteFieldType(items[1], writer);
                break;

            default:
                throw new WatException("malformed type definition", composite.Position);
        }
    }

    /// <summary>Reads <c>(param ...)* (result ...)*</c>, and moves after the last result.</summary>
    private FunctionSignature ReadSignature(List<SNode> items, ref int index, bool allowNames)
    {
        var key = _scratch;
        key.Truncate(0);
        var parameterCount = 0;
        List<string?>? names = null;
        for (; index < items.Count && items[index].IsListOf("param"); index++)
        {
            var parameterItems = items[index].Items!;
            var typeIndex = 1;
            var name = GetId(parameterItems, ref typeIndex);
            if (name is not null)
            {
                if (!allowNames || parameterItems.Count != 3)
                    throw new WatException("malformed parameter", items[index].Position);

                names ??= [.. Enumerable.Repeat<string?>(null, parameterCount)];
            }

            for (; typeIndex < parameterItems.Count; typeIndex++)
            {
                WriteKeyType(parameterItems[typeIndex], key);
                parameterCount++;
                names?.Add(name);
            }
        }

        key.Byte(0x60);
        var resultCount = 0;
        SNode? firstResult = null;
        for (; index < items.Count && items[index].IsListOf("result"); index++)
        {
            var resultItems = items[index].Items!;
            for (var i = 1; i < resultItems.Count; i++)
            {
                firstResult ??= resultItems[i];
                WriteKeyType(resultItems[i], key);
                resultCount++;
            }
        }

        return new FunctionSignature(CreateKey(key.WrittenSpan), parameterCount, resultCount, firstResult, names);
    }

    /// <summary>A text with a character per byte: the hash code of a string is not predictable, unlike the one of its bytes.</summary>
    private static string CreateKey(ReadOnlySpan<byte> bytes)
    {
        var characters = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            characters[i] = (char)bytes[i];
        }

        return new string(characters);
    }

    /// <summary>Writes a value type, in the same way for the equal types: funcref is (ref null func).</summary>
    private void WriteKeyType(SNode type, ByteWriter writer)
    {
        if (type is { IsList: false, Kind: TokenKind.Keyword } && ReferenceShorthands.TryGetValue(type.Text, out var heapType))
        {
            CheckCancellation();
            writer.Byte(0x63);
            writer.Byte(heapType);
        }
        else
        {
            WriteValType(type, writer);
        }
    }

    /// <summary>Writes a function type, whose parameters and results start at <paramref name="index"/>.</summary>
    private void WriteFunctionType(FunctionSignature signature, List<SNode> items, int index, ByteWriter writer)
    {
        writer.Byte(0x60);
        writer.U32((uint)signature.ParameterCount);
        for (; index < items.Count && items[index].IsListOf("param"); index++)
        {
            var parameterItems = items[index].Items!;
            var typeIndex = 1;
            GetId(parameterItems, ref typeIndex);
            for (; typeIndex < parameterItems.Count; typeIndex++)
            {
                WriteValType(parameterItems[typeIndex], writer);
            }
        }

        writer.U32((uint)signature.ResultCount);
        for (; index < items.Count && items[index].IsListOf("result"); index++)
        {
            var resultItems = items[index].Items!;
            for (var i = 1; i < resultItems.Count; i++)
            {
                WriteValType(resultItems[i], writer);
            }
        }
    }

    private FunctionSignature GetSignature(TypeDefinition type)
    {
        if (type.Signature is null)
        {
            var index = 1;
            type.Signature = ReadSignature(type.Composite.Items!, ref index, allowNames: true);
        }

        return type.Signature;
    }

    /// <summary>
    /// Returns the index of a function type with this signature: the first plain type of the module, or an implicit type that is
    /// added after the types of the module. The parameters and the results start at <paramref name="start"/>.
    /// </summary>
    private int GetImplicitType(FunctionSignature signature, List<SNode> items, int start)
    {
        if (_functionTypes is null)
        {
            _functionTypes = new(StringComparer.Ordinal);
            for (var i = 0; i < _types.Count; i++)
            {
                if (_types[i].IsPlain && GetSignature(_types[i]).Key is var typeKey && !_functionTypes.ContainsKey(typeKey))
                {
                    _functionTypes.Add(typeKey, i);
                }
            }

            for (var i = 0; i < _implicitTypes.Count; i++)
            {
                _functionTypes.Add(_implicitTypes[i].Signature.Key, _types.Count + i);
            }
        }

        if (!_functionTypes.TryGetValue(signature.Key, out var typeIndex))
        {
            var encoding = new ByteWriter();
            WriteFunctionType(signature, items, start, encoding);
            typeIndex = _types.Count + _implicitTypes.Count;
            _implicitTypes.Add(new ImplicitType(signature, encoding));
            _functionTypes.Add(signature.Key, typeIndex);
        }

        return typeIndex;
    }

    /// <summary>The signature of a type, or null when it is not a function type, or not a type yet.</summary>
    private FunctionSignature? TryGetSignature(int typeIndex)
    {
        if (typeIndex < _types.Count)
            return _types[typeIndex].Composite.IsListOf("func") ? GetSignature(_types[typeIndex]) : null;

        if (typeIndex - _types.Count < _implicitTypes.Count)
            return _implicitTypes[typeIndex - _types.Count].Signature;

        _unknownTypeIndex = Math.Min(_unknownTypeIndex, typeIndex);
        return null;
    }

    /// <summary>
    /// Parses a type use (https://webassembly.github.io/spec/core/text/modules.html#type-uses): <c>(type x)?</c> followed by
    /// the parameters and the results.
    /// </summary>
    private TypeUse ParseTypeUse(List<SNode> items, ref int index)
    {
        if (index >= items.Count || !items[index].IsListOf("type"))
        {
            var start = index;
            var implicitSignature = ReadSignature(items, ref index, allowNames: true);
            return new TypeUse(GetImplicitType(implicitSignature, items, start), implicitSignature.ParameterCount, implicitSignature.ParameterNames, HasSignature: true);
        }

        var typeItems = items[index].Items!;
        if (typeItems.Count != 2)
            throw new WatException("malformed type use", items[index].Position);

        var typeIndex = ResolveIndex(typeItems[1], _typeSpace);
        index++;
        var signature = TryGetSignature(typeIndex);
        if (index >= items.Count || (!items[index].IsListOf("param") && !items[index].IsListOf("result")))
            return new TypeUse(typeIndex, signature?.ParameterCount ?? 0, ParameterNames: null, HasSignature: false);

        var inlineSignature = ReadSignature(items, ref index, allowNames: true);
        if (inlineSignature is { ParameterCount: 0, ResultCount: 0 })
            return new TypeUse(typeIndex, signature?.ParameterCount ?? 0, ParameterNames: null, HasSignature: false);

        if (signature is not null && signature.Key != inlineSignature.Key)
            throw new WatException("inline function type", items[index - 1].Position);

        return new TypeUse(typeIndex, inlineSignature.ParameterCount, inlineSignature.ParameterNames, HasSignature: true);
    }

    // ------------------------------------------------------------------------------------------------------------
    // The fields (second pass)
    // ------------------------------------------------------------------------------------------------------------

    private void EncodeFields(List<SNode> fields, int start)
    {
        for (var f = start; f < fields.Count; f++)
        {
            CheckCancellation();
            var field = fields[f];
            var items = field.Items!;
            var index = 1;
            switch (field.Head)
            {
                case "type" or "rec":
                    break;

                case "import":
                    EncodeImport(items);
                    break;

                case "func":
                {
                    ReadDefinitionHeader(items, ref index, out var exports, out var import);
                    var typeUse = ParseTypeUse(items, ref index);
                    AddFunctionInfo(typeUse);
                    if (import is not null)
                    {
                        ExpectEnd(items, index);
                        WriteImport(import, 0x00);
                        _imports.U32((uint)typeUse.TypeIndex);
                        WriteExports(exports, 0x00, _importedFunctions++);
                    }
                    else
                    {
                        _functions.U32((uint)typeUse.TypeIndex);
                        WriteExports(exports, 0x00, _importedFunctions + _functionCount);
                        _functionCount++;
                        EncodeFunctionBody(items, index, typeUse);
                    }

                    break;
                }

                case "table":
                    EncodeTable(field);
                    break;

                case "memory":
                    EncodeMemory(field);
                    break;

                case "global":
                    EncodeGlobal(field);
                    break;

                case "tag":
                {
                    ReadDefinitionHeader(items, ref index, out var exports, out var import);
                    var typeUse = ParseTypeUse(items, ref index);
                    ExpectEnd(items, index);
                    if (import is not null)
                    {
                        WriteImport(import, 0x04);
                        _imports.Byte(0);
                        _imports.U32((uint)typeUse.TypeIndex);
                        WriteExports(exports, 0x04, _importedTags++);
                    }
                    else
                    {
                        _tags.Byte(0);
                        _tags.U32((uint)typeUse.TypeIndex);
                        WriteExports(exports, 0x04, _importedTags + _tagCount);
                        _tagCount++;
                    }

                    break;
                }

                case "export":
                {
                    if (items.Count != 3 || !items[2].IsList || items[2].Items!.Count != 2)
                        throw new WatException("malformed export", field.Position);

                    var name = GetString(items[1]);
                    var descriptor = items[2];
                    var space = GetSpace(descriptor.Head, descriptor.Position);
                    var kind = descriptor.Head switch { "func" => 0x00, "table" => 0x01, "memory" => 0x02, "global" => 0x03, _ => 0x04 };
                    WriteExport(name, (byte)kind, ResolveIndex(descriptor.Items![1], space), field.Position);
                    break;
                }

                case "@custom":
                    ReadCustomSection(field);
                    break;

                case "start":
                    if (items.Count != 2)
                        throw new WatException("malformed start", field.Position);

                    if (_start >= 0)
                        throw new WatException("multiple start sections", field.Position);

                    _start = ResolveIndex(items[1], _functionSpace);
                    break;

                case "elem":
                    EncodeElementSegment(field);
                    break;

                case "data":
                    EncodeDataSegment(field);
                    break;
            }
        }
    }

    private int _importedFunctions;
    private int _importedTables;
    private int _importedMemories;
    private int _importedGlobals;
    private int _importedTags;

    /// <summary>Adds the names of the parameters of a function: the ones of its type use, or else of its type.</summary>
    private void AddFunctionInfo(TypeUse typeUse)
    {
        if (_info is null)
            return;

        var names = typeUse.ParameterNames;
        if (!typeUse.HasSignature && typeUse.TypeIndex < _types.Count)
        {
            names = TryGetSignature(typeUse.TypeIndex)?.ParameterNames;
        }

        _info.FunctionParameterNames.Add(names);
    }

    private static byte[] GetStringBytes(SNode node)
    {
        if (node is not { IsList: false, Kind: TokenKind.String })
            throw new WatException("expected a string", node.Position);

        return node.Bytes;
    }

    private static string GetString(SNode node) => DecodeUtf8(GetStringBytes(node), node.Position);

    public static string DecodeUtf8(byte[] bytes, int position)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new WatException("malformed UTF-8 encoding", position);
        }
    }

    /// <summary>Reads the name, the inline exports and the inline import of a definition: <c>id? (export "name")* (import "module" "name")?</c>.</summary>
    private static void ReadDefinitionHeader(List<SNode> items, ref int index, out List<SNode>? exports, out SNode? import)
    {
        GetId(items, ref index);
        exports = null;
        import = null;
        for (; index < items.Count && items[index].IsListOf("export"); index++)
        {
            if (items[index].Items!.Count != 2)
                throw new WatException("malformed export", items[index].Position);

            exports ??= [];
            exports.Add(items[index]);
        }

        if (index < items.Count && items[index].IsListOf("import"))
        {
            import = items[index++];
            if (import.Items!.Count != 3)
                throw new WatException("malformed import", import.Position);
        }
    }

    /// <summary>Writes the names and the kind of an import: its type follows.</summary>
    private void WriteImport(SNode import, byte kind)
    {
        _imports.Name(GetString(import.Items![1]));
        _imports.Name(GetString(import.Items[2]));
        _imports.Byte(kind);
        _importCount++;
    }

    private void WriteExports(List<SNode>? exports, byte kind, int index)
    {
        if (exports is null)
            return;

        foreach (var export in exports)
        {
            WriteExport(GetString(export.Items![1]), kind, index, export.Position);
        }
    }

    /// <summary>Writes an export (the duplicate names are reported by the validation).</summary>
    private void WriteExport(string name, byte kind, int index, int position)
    {
        _info?.Exports.Add((name, position));
        _exports.Name(name);
        _exports.Byte(kind);
        _exports.U32((uint)index);
        _exportCount++;
    }

    private void EncodeImport(List<SNode> import)
    {
        var descriptor = import[3];
        var items = descriptor.Items!;
        var index = 1;
        GetId(items, ref index);
        _imports.Name(GetString(import[1]));
        _imports.Name(GetString(import[2]));
        _importCount++;
        switch (descriptor.Head)
        {
            case "func":
            {
                var typeUse = ParseTypeUse(items, ref index);
                AddFunctionInfo(typeUse);
                _imports.Byte(0x00);
                _imports.U32((uint)typeUse.TypeIndex);
                _importedFunctions++;
                break;
            }

            case "table":
                _imports.Byte(0x01);
                WriteTableType(items, ref index, _imports);
                _importedTables++;
                break;

            case "memory":
                _imports.Byte(0x02);
                WriteMemoryType(items, ref index, _imports);
                _importedMemories++;
                break;

            case "global":
                if (index >= items.Count)
                    throw new WatException("malformed import: expected a global type", descriptor.Position);

                _imports.Byte(0x03);
                WriteGlobalType(items[index++], _imports);
                _importedGlobals++;
                break;

            case "tag":
            {
                var typeUse = ParseTypeUse(items, ref index);
                _imports.Byte(0x04);
                _imports.Byte(0);
                _imports.U32((uint)typeUse.TypeIndex);
                _importedTags++;
                break;
            }

            default:
                throw new WatException("malformed import kind", descriptor.Position);
        }

        ExpectEnd(items, index);
    }

    private void WriteGlobalType(SNode node, ByteWriter writer)
    {
        if (node.IsListOf("mut"))
        {
            if (node.Items!.Count != 2)
                throw new WatException("malformed mutable type", node.Position);

            WriteValType(node.Items[1], writer);
            writer.Byte(1);
        }
        else
        {
            WriteValType(node, writer);
            writer.Byte(0);
        }
    }

    /// <summary>Writes limits: <c>min max?</c> (with the address type of i64 limits).</summary>
    private static void WriteLimits(List<SNode> items, ref int index, ByteWriter writer, bool is64, bool allowShared)
    {
        if (index >= items.Count || !TryReadLimit(items[index], out var minimum))
            throw new WatException("malformed limits", items[Math.Min(index, items.Count - 1)].Position);

        index++;
        ulong? maximum = null;
        if (index < items.Count && items[index] is { IsList: false, Kind: TokenKind.Number })
        {
            if (!TryReadLimit(items[index], out var value))
                throw new WatException("malformed limits", items[index].Position);

            maximum = value;
            index++;
        }

        var shared = false;
        if (allowShared && index < items.Count && items[index].IsKeyword("shared"))
        {
            shared = true;
            index++;
        }

        writer.Byte((byte)((maximum.HasValue ? 1 : 0) | (shared ? 2 : 0) | (is64 ? 4 : 0)));
        writer.U32(minimum);
        if (maximum is { } max)
        {
            writer.U32(max);
        }
    }

    private static bool TryReadLimit(SNode node, out ulong value)
    {
        value = 0;
        return node is { IsList: false, Kind: TokenKind.Number } && WatNumbers.TryParseUnsigned(node.Text.AsSpan(), ulong.MaxValue, out value);
    }

    private static bool ReadAddressType(List<SNode> items, ref int index)
    {
        if (index < items.Count && items[index].IsKeyword("i64"))
        {
            index++;
            return true;
        }

        if (index < items.Count && items[index].IsKeyword("i32"))
        {
            index++;
        }

        return false;
    }

    private void WriteTableType(List<SNode> items, ref int index, ByteWriter writer)
    {
        var is64 = ReadAddressType(items, ref index);
        var limits = new ByteWriter();
        WriteLimits(items, ref index, limits, is64, allowShared: false);
        if (index >= items.Count)
            throw new WatException("malformed table type", items[^1].Position);

        WriteRefType(items[index++], writer);
        writer.Append(limits);
    }

    private static void WriteMemoryType(List<SNode> items, ref int index, ByteWriter writer)
    {
        var is64 = ReadAddressType(items, ref index);
        WriteLimits(items, ref index, writer, is64, allowShared: true);
    }

    private void EncodeTable(SNode field)
    {
        var items = field.Items!;
        var index = 1;
        ReadDefinitionHeader(items, ref index, out var exports, out var import);
        if (import is not null)
        {
            WriteImport(import, 0x01);
            WriteTableType(items, ref index, _imports);
            ExpectEnd(items, index);
            WriteExports(exports, 0x01, _importedTables++);
            return;
        }

        var tableIndex = _importedTables + _tableCount++;
        WriteExports(exports, 0x01, tableIndex);

        // (table i64? reftype (elem ...)): the limits are the number of elements
        var start = index;
        var is64 = ReadAddressType(items, ref index);
        if (index + 1 < items.Count && IsRefType(items[index]) && items[index + 1].IsListOf("elem"))
        {
            ExpectEnd(items, index + 2);
            var elementType = items[index];
            var elements = items[index + 1].Items!;
            var count = elements.Count - 1;
            WriteRefType(elementType, _tables);
            _tables.Byte(is64 ? (byte)0x05 : (byte)0x01);
            _tables.U32((uint)count);
            _tables.U32((uint)count);

            // An active segment at offset 0 of the table. Its type is the type of the table: the function indices are
            // ref.func expressions.
            _elements.U32(6);
            _elements.U32((uint)tableIndex);
            WriteZeroOffset(is64, _elements);
            WriteRefType(elementType, _elements);
            _elements.U32((uint)count);
            var usesExpressions = elements.Skip(1).Any(item => item.IsList);
            for (var i = 1; i < elements.Count; i++)
            {
                if (usesExpressions)
                {
                    EncodeElementExpression(elements[i], _elements);
                }
                else
                {
                    CheckCancellation();
                    _elements.Byte(0xD2);
                    _elements.U32((uint)ResolveIndex(elements[i], _functionSpace));
                    _elements.Byte(0x0B);
                }
            }

            _elementCount++;
            return;
        }

        index = start;
        var type = new ByteWriter();
        WriteTableType(items, ref index, type);
        if (index < items.Count)
        {
            // A table with an initial value
            _tables.Byte(0x40);
            _tables.Byte(0);
            _tables.Append(type);
            EncodeConstantExpression(items, index, _tables);
        }
        else
        {
            _tables.Append(type);
        }
    }

    /// <summary>Writes the offset 0 of a segment of an inline <c>elem</c> or <c>data</c>.</summary>
    private static void WriteZeroOffset(bool is64, ByteWriter writer)
    {
        writer.Byte(is64 ? (byte)0x42 : (byte)0x41);
        writer.Byte(0);
        writer.Byte(0x0B);
    }

    private void EncodeMemory(SNode field)
    {
        var items = field.Items!;
        var index = 1;
        ReadDefinitionHeader(items, ref index, out var exports, out var import);
        if (import is not null)
        {
            WriteImport(import, 0x02);
            WriteMemoryType(items, ref index, _imports);
            ExpectEnd(items, index);
            WriteExports(exports, 0x02, _importedMemories++);
            return;
        }

        var memoryIndex = _importedMemories + _memoryCount++;
        WriteExports(exports, 0x02, memoryIndex);
        var start = index;
        var is64 = ReadAddressType(items, ref index);
        if (index < items.Count && items[index].IsListOf("data"))
        {
            ExpectEnd(items, index + 1);
            _data.U32(memoryIndex == 0 ? 0u : 2u);
            if (memoryIndex != 0)
            {
                _data.U32((uint)memoryIndex);
            }

            WriteZeroOffset(is64, _data);
            var length = WriteDataStrings(items[index].Items!, 1);
            _dataCount++;

            // The limits are the number of pages of the data
            var pages = (uint)((length + 65535) / 65536);
            _memories.Byte(is64 ? (byte)0x05 : (byte)0x01);
            _memories.U32(pages);
            _memories.U32(pages);
            return;
        }

        index = start;
        WriteMemoryType(items, ref index, _memories);
        ExpectEnd(items, index);
    }

    /// <summary>Writes the length and the bytes of the strings of a data segment, and returns the length.</summary>
    private long WriteDataStrings(List<SNode> items, int start)
    {
        var length = 0L;
        for (var i = start; i < items.Count; i++)
        {
            CheckCancellation();
            length += GetStringBytes(items[i]).Length;
        }

        _data.U32((ulong)length);
        for (var i = start; i < items.Count; i++)
        {
            _data.Bytes(items[i].Bytes);
        }

        return length;
    }

    private void EncodeGlobal(SNode field)
    {
        var items = field.Items!;
        var index = 1;
        ReadDefinitionHeader(items, ref index, out var exports, out var import);
        if (index >= items.Count)
            throw new WatException("malformed global", field.Position);

        if (import is not null)
        {
            WriteImport(import, 0x03);
            WriteGlobalType(items[index++], _imports);
            ExpectEnd(items, index);
            WriteExports(exports, 0x03, _importedGlobals++);
            return;
        }

        WriteGlobalType(items[index++], _globals);
        EncodeConstantExpression(items, index, _globals);
        WriteExports(exports, 0x03, _importedGlobals + _globalCount);
        _globalCount++;
    }

    /// <summary>Encodes the instructions of a constant expression, from <paramref name="index"/> to the end of the list, and its end.</summary>
    private void EncodeConstantExpression(List<SNode> items, int index, ByteWriter writer)
    {
        _context.Reset(parameterCount: 0);
        EncodeInstructions(items, index, writer);
        writer.Byte(0x0B);
    }

    /// <summary>The offset of a segment: <c>(offset instr*)</c> or a single folded instruction.</summary>
    private void EncodeOffset(SNode node, ByteWriter writer)
    {
        if (node.IsListOf("offset"))
        {
            EncodeConstantExpression(node.Items!, 1, writer);
        }
        else
        {
            EncodeConstantExpression([node], 0, writer);
        }
    }

    /// <summary>An element of a segment: <c>(item instr*)</c> or a single folded instruction.</summary>
    private void EncodeElementExpression(SNode node, ByteWriter writer)
    {
        if (!node.IsList)
            throw new WatException("malformed element: expected an expression", node.Position);

        if (node.IsListOf("item"))
        {
            EncodeConstantExpression(node.Items!, 1, writer);
        }
        else
        {
            EncodeConstantExpression([node], 0, writer);
        }
    }

    private void EncodeElementSegment(SNode field)
    {
        var items = field.Items!;
        var index = 1;
        GetId(items, ref index);
        var declarative = false;
        SNode? tableNode = null;
        SNode? offset = null;
        if (index < items.Count && items[index].IsKeyword("declare"))
        {
            declarative = true;
            index++;
        }
        else
        {
            if (index < items.Count && items[index].IsListOf("table"))
            {
                if (items[index].Items!.Count != 2)
                    throw new WatException("malformed table use", items[index].Position);

                tableNode = items[index].Items![1];
                index++;
            }
            else if (index + 1 < items.Count && items[index] is { IsList: false, Kind: TokenKind.Number } && items[index + 1].IsList)
            {
                // The legacy form of the table index: (elem 0 (i32.const 0) ...)
                tableNode = items[index];
                index++;
            }

            if (index < items.Count && items[index].IsList && !items[index].IsListOf("item") && !items[index].IsListOf("ref") && (items[index].IsListOf("offset") || tableNode is not null || IsInstructionList(items[index])))
            {
                offset = items[index];
                index++;
            }

            if (tableNode is not null && offset is null)
                throw new WatException("malformed element segment: expected an offset", field.Position);
        }

        // The elements: func x*, x* (the abbreviation of an active segment), or a reference type and expressions
        SNode? referenceType = null;
        var usesExpressions = false;
        if (index < items.Count && IsRefType(items[index]))
        {
            referenceType = items[index];
            usesExpressions = true;
            index++;
        }
        else
        {
            var hasKeyword = index < items.Count && items[index].IsKeyword("func");
            if (hasKeyword)
            {
                index++;
            }

            var expression = items.FindIndex(index, item => item.IsList);
            if (expression >= 0)
            {
                if (hasKeyword || expression != index)
                    throw new WatException("malformed element segment", items[expression].Position);

                usesExpressions = true;
            }
        }

        var tableIndex = tableNode is null ? 0 : ResolveIndex(tableNode, _tableSpace);
        var segment = _elements;
        if (usesExpressions)
        {
            referenceType ??= SNode.Token(field.Position, TokenKind.Keyword, "funcref");
            if (offset is not null)
            {
                segment.U32(6);
                segment.U32((uint)tableIndex);
                EncodeOffset(offset, segment);
            }
            else
            {
                segment.U32(declarative ? 7u : 5u);
            }

            WriteRefType(referenceType, segment);
        }
        else if (offset is not null)
        {
            segment.U32(tableNode is null ? 0u : 2u);
            if (tableNode is not null)
            {
                segment.U32((uint)tableIndex);
            }

            EncodeOffset(offset, segment);
            if (tableNode is not null)
            {
                segment.Byte(0);
            }
        }
        else
        {
            segment.U32(declarative ? 3u : 1u);
            segment.Byte(0);
        }

        segment.U32((uint)(items.Count - index));
        for (; index < items.Count; index++)
        {
            if (usesExpressions)
            {
                EncodeElementExpression(items[index], segment);
            }
            else
            {
                CheckCancellation();
                segment.U32((uint)ResolveIndex(items[index], _functionSpace));
            }
        }

        _elementCount++;
    }

    private static bool IsInstructionList(SNode node) => node.Head is { } head && (WatInstructions.TryGet(head, out _) || head is "block" or "loop" or "if");

    private void EncodeDataSegment(SNode field)
    {
        var items = field.Items!;
        var index = 1;
        GetId(items, ref index);
        SNode? memoryNode = null;
        if (index < items.Count && items[index].IsListOf("memory"))
        {
            if (items[index].Items!.Count != 2)
                throw new WatException("malformed memory use", items[index].Position);

            memoryNode = items[index].Items![1];
            index++;
        }
        else if (index + 1 < items.Count && items[index] is { IsList: false, Kind: TokenKind.Number } && items[index + 1].IsList)
        {
            // The legacy form of the memory index: (data 0 (i32.const 0) ...)
            memoryNode = items[index];
            index++;
        }

        if (index < items.Count && items[index].IsList)
        {
            _data.U32(memoryNode is null ? 0u : 2u);
            if (memoryNode is not null)
            {
                _data.U32((uint)ResolveIndex(memoryNode, _memorySpace));
            }

            EncodeOffset(items[index], _data);
            index++;
        }
        else if (memoryNode is not null)
        {
            throw new WatException("malformed data segment: expected an offset", field.Position);
        }
        else
        {
            _data.U32(1);
        }

        WriteDataStrings(items, index);
        _dataCount++;
    }
}
