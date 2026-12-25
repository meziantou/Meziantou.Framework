namespace Meziantou.Framework.WasmEngine;

internal readonly record struct ImportInfo(string Module, string Name, WasmExternKind Kind, int Index);

internal readonly record struct ExportInfo(string Name, WasmExternKind Kind, int Index);

internal sealed class TableInfo
{
    public ValType ElementType { get; init; }

    public ulong Minimum { get; init; }

    public ulong? Maximum { get; init; }

    public bool Is64 { get; init; }

    /// <summary>The initial value of the elements, or null (null references).</summary>
    public CompiledCode? Init { get; init; }

    public ValType AddressType => Is64 ? ValType.I64 : ValType.I32;
}

internal sealed class MemoryInfo
{
    public ulong Minimum { get; init; }

    public ulong? Maximum { get; init; }

    public bool Is64 { get; init; }

    public bool Shared { get; init; }

    /// <summary>
    /// Whether the host read the bytes of the memory of an instance of the module: it likely reads the ones of the next
    /// instances too, whose bytes are then an array from the start instead of a copy (see <see cref="ManagedMemory"/>).
    /// </summary>
    public bool IsReadByHost { get; set; }

    public ValType AddressType => Is64 ? ValType.I64 : ValType.I32;
}

internal sealed class GlobalInfo
{
    public ValType Type { get; init; }

    public bool Mutable { get; init; }

    /// <summary>The initial value of a defined global, null for an import.</summary>
    public CompiledCode? Init { get; init; }
}

internal enum SegmentMode : byte
{
    Active,
    Passive,
    Declarative,
}

internal sealed class ElementSegment
{
    public SegmentMode Mode { get; init; }

    public int Table { get; init; }

    public CompiledCode? Offset { get; init; }

    public ValType Type { get; init; }

    /// <summary>The expressions of the elements.</summary>
    public CompiledCode[] Items { get; init; } = [];

    /// <summary>The function indices of the elements when they are all <c>ref.func</c> (the binary forms with function indices), or null.</summary>
    public int[]? FunctionIndices { get; init; }

    public int Count => FunctionIndices?.Length ?? Items.Length;
}

internal sealed class DataSegment
{
    public SegmentMode Mode { get; init; }

    public int Memory { get; init; }

    public CompiledCode? Offset { get; init; }

    /// <summary>The bytes of the segment: a part of <see cref="ModuleInfo.Bytes"/>.</summary>
    public ReadOnlyMemory<byte> Bytes { get; init; }
}

/// <summary>A decoded and validated module.</summary>
internal sealed class ModuleInfo
{
    /// <summary>The binary of the module.</summary>
    public required byte[] Bytes { get; init; }

    // 1 or -1 once ThrowsExceptions is computed
    private int _throwsExceptions;

    public List<DefinedType> Types { get; } = [];

    public List<ImportInfo> Imports { get; } = [];

    /// <summary>The type of each function: the imported functions first.</summary>
    public List<DefinedType> Functions { get; } = [];

    public int ImportedFunctionCount { get; set; }

    public List<TableInfo> Tables { get; } = [];

    public int ImportedTableCount { get; set; }

    public List<MemoryInfo> Memories { get; } = [];

    public int ImportedMemoryCount { get; set; }

    public List<GlobalInfo> Globals { get; } = [];

    public int ImportedGlobalCount { get; set; }

    /// <summary>The type of each tag (a function type without results).</summary>
    public List<DefinedType> Tags { get; } = [];

    /// <summary>
    /// Whether the functions of the module have <c>throw</c> or <c>throw_ref</c> instructions. The compiled functions of the
    /// module then return the exceptions that they do not catch in <see cref="Machine._pendingException"/>, and read this
    /// field after each call; the code of the other modules does not.
    /// </summary>
    public bool ThrowsExceptions
    {
        get
        {
            // Two threads can compute it at the same time: the result is the same
            if (_throwsExceptions == 0)
            {
                _throwsExceptions = Tags.Count > 0 && HasThrow() ? 1 : -1;
            }

            return _throwsExceptions > 0;
        }

        // The code cache has the value: computing it would decode the functions
        set => _throwsExceptions = value ? 1 : -1;
    }

    private bool HasThrow()
    {
        foreach (var code in Code)
        {
            foreach (ref readonly var instruction in code.Code.AsSpan())
            {
                if (instruction.Op is Op.Throw or Op.ThrowRef)
                    return true;
            }
        }

        return false;
    }

    public int ImportedTagCount { get; set; }

    public List<ExportInfo> Exports { get; } = [];

    public int Start { get; set; } = -1;

    public List<ElementSegment> Elements { get; } = [];

    public List<DataSegment> Data { get; } = [];

    /// <summary>The number of data segments of the data count section, or null.</summary>
    public int? DataCount { get; set; }

    /// <summary>The code of the defined functions.</summary>
    public List<CompiledCode> Code { get; } = [];

    /// <summary>The sum of <see cref="CompiledCode.EstimateSize"/> of the functions.</summary>
    public long CodeSize { get; set; }

    /// <summary>An estimate of the memory of the module, in bytes (see <see cref="WasmModule.EstimatedMemorySize"/>).</summary>
    public long EstimateSize()
    {
        // The sizes of the items are the ones of their objects, and of the entries of the lists that reference them. The
        // types can be shared with other modules: each module counts them
        const int ConstantSize = 350;
        long size = Bytes.Length + CodeSize + (Functions.Count * 8L) + (Tables.Count * 100L) + (Memories.Count * 100L) + (Tags.Count * 8L) + (Globals.Count * (100L + ConstantSize)) + (Data.Count * (80L + ConstantSize)) + (DeclaredFunctionReferences.Count * 16L);
        foreach (var type in Types)
        {
            size += 400 + ((type.Parameters.Length + type.Results.Length + type.Fields.Length) * 40L) + (type.Depth * 8L);
        }

        foreach (var import in Imports)
        {
            size += 100 + ((import.Module.Length + import.Name.Length) * 2L);
        }

        foreach (var export in Exports)
        {
            size += 60 + (export.Name.Length * 2L);
        }

        foreach (var element in Elements)
        {
            size += 100 + ConstantSize + ((element.FunctionIndices?.Length ?? 0) * 4L) + (element.Items.Length * (long)ConstantSize);
        }

        return size;
    }

    /// <summary>The start and the end of the body of each defined function, when the module was decoded without its code (see <see cref="ModuleDecoder.DecodeWithoutCode"/>).</summary>
    public List<(int Start, int End)> BodyRanges { get; } = [];

    /// <summary>The functions that the code can reference with <c>ref.func</c> (referenced outside of the functions, https://webassembly.github.io/spec/core/valid/modules.html#valid-module).</summary>
    public HashSet<int> DeclaredFunctionReferences { get; } = [];
}
