using System.Diagnostics;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WasmEngine.Components;
using Meziantou.Framework.WasmEngine.Components.Runtime;

namespace Meziantou.Framework.WasmEngine.Fuzz;

/// <summary>
/// The targets of the component model:
/// <list type="bullet">
/// <item>The decoding of a component only throws a <see cref="WasmCompileException"/>; the instantiation of a component
/// without imports, and the calls of its exported functions with default values, only throw the exceptions of the engine.</item>
/// <item>The conversion of the text format of a component returns a component or throws a <see cref="FormatException"/>.</item>
/// <item>The canonical ABI: a value lifted from a memory is the same after it is lowered to another memory and lifted
/// again, and after it is lowered to core values and lifted again.</item>
/// <item>The copies between the ends of a stream: the reader receives the elements that the writer writes, whether the
/// elements are copied as bytes or as values, and the writer knows when a read waits.</item>
/// </list>
/// </summary>
public static class WasmComponentFuzzTargets
{
    private static readonly WasmRuntime Runtime = new(new WasmRuntimeOptions { MaxMemorySize = 16 * 1024 * 1024, MaxStackSize = 256 * 1024 });

    // The preamble, the section ids, and the opcodes of the types and of the canonical definitions
    public static readonly string[] BinaryTokens = ["\0asm\r\0\u0001\0", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0009", "\u000A", "\u000B", "\u0000\u0000", "\u0001\u0000", "@", "A", "B", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z", "{", "|", "}", "~", "\u007F", "h", "i", "f", "e", "?", "<", "[constructor]", "[method]", "[static]", ".", "-", ":", "/", "@0.2.0", "@1", "wasi:io/streams"];

    public static readonly string[] TextTokens = ["(component", "(core module", "(core instance", "(core func", "(instance", "(instantiate", "(with", "(func", "(param", "(result", "(export", "(import", "(type", "(alias", "export", "outer", "(canon", "lift", "lower", "resource.new", "resource.drop", "resource.rep", "(memory", "(realloc", "(post-return", "async", "(callback", "string-encoding=utf8", "string-encoding=utf16", "string-encoding=latin1+utf16", "(record", "(field", "(variant", "(case", "(list", "(tuple", "(flags", "(enum", "(option", "(result", "(error", "(own", "(borrow", "(resource", "(rep i32)", "(dtor", "(sub resource)", "(stream", "(future", "stream.new", "stream.read", "stream.write", "future.new", "task.return", "waitable-set.new", "waitable-set.wait", "thread.yield", "u8", "u32", "s64", "f64", "char", "string", "bool", "(definition", "binary", "quote", ")", "$c", "0", "(implements", "(version-suffix", "(external-id", "(eq", "\"[method]r.f\"", "\"[constructor]r\"", "\"a:b/c@1.0.0\""];

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (name, text) in Components)
        {
            yield return (name, WasmRuntime.WatToWasm(text));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        foreach (var (name, text) in Components)
        {
            yield return FuzzSeed.FromText(name, text);
        }
    }

    [FuzzTarget("component-compile")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void CompileTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        WasmComponent component;
        try
        {
            component = Runtime.CompileComponent(bytes);
        }
        catch (WasmCompileException)
        {
            return;
        }

        FuzzAssert.True(WasmRuntime.IsComponent(bytes), "A component that compiles does not start with the preamble of a component");
        if (component.Imports.Count > 0)
            return;

        var deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 5);
        using var store = Runtime.CreateStore(new WasmStoreOptions
        {
            // Low enough that the inputs reach them before the deadline
            MaxComponentInstances = 200,
            MaxComponentHandles = 1_000,
            MaxComponentThreads = 32,
            MaxComponentErrorContextsSize = 100_000,
            CheckInterrupt = () =>
            {
                if (Stopwatch.GetTimestamp() > Volatile.Read(ref deadline))
                    throw new OperationCanceledException("The execution is too long");
            },
        });

        WasmComponentInstance instance;
        try
        {
            instance = store.InstantiateComponent(component);
        }
        catch (WasmLinkException ex)
        {
            // The validation checks the instantiations: a valid component without imports links
            FuzzAssert.True(false, "A valid component without imports does not link: " + ex.Message);
            return;
        }
        catch (Exception ex) when (ex is WasmException or OperationCanceledException)
        {
            CheckLockedDown(store);
            return;
        }

        foreach (var export in instance.Exports)
        {
            if (instance.GetFunction(export.Name) is not { Type: { } type } function)
                continue;

            var arguments = new ComponentValue[type.Parameters.Length];
            var callable = true;
            for (var i = 0; i < arguments.Length; i++)
            {
                if (GetDefault(type.Parameters[i].Type, depth: 0) is not { } value)
                {
                    callable = false;
                    break;
                }

                arguments[i] = value;
            }

            if (!callable)
                continue;

            Volatile.Write(ref deadline, Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 5));
            try
            {
                function.Call(arguments);
            }
            catch (Exception ex) when (ex is WasmException or OperationCanceledException)
            {
                // A trap locks the store down: the other functions cannot be called
                CheckLockedDown(store);
                return;
            }
        }
    }

    private static readonly WasmComponent EmptyComponent = Runtime.CompileComponent(WasmRuntime.WatToWasm("(component)"));

    private static void CheckLockedDown(WasmStore store)
    {
        try
        {
            store.InstantiateComponent(EmptyComponent);
        }
        catch (WasmTrapException)
        {
            return;
        }

        FuzzAssert.True(false, "The store can be used after a component failed");
    }

    /// <summary>The default value of a type (zero, empty, the first case), or null for the handles and the streams.</summary>
    private static ComponentValue? GetDefault(ComponentValueType type, int depth)
    {
        if (depth > 16)
            return null;

        switch (type)
        {
            case ComponentPrimitiveType primitive:
                return primitive.Kind switch
                {
                    ComponentValueTypeKind.Bool => ComponentValue.FromBool(false),
                    ComponentValueTypeKind.S8 => ComponentValue.FromS8(0),
                    ComponentValueTypeKind.U8 => ComponentValue.FromU8(0),
                    ComponentValueTypeKind.S16 => ComponentValue.FromS16(0),
                    ComponentValueTypeKind.U16 => ComponentValue.FromU16(0),
                    ComponentValueTypeKind.S32 => ComponentValue.FromS32(0),
                    ComponentValueTypeKind.U32 => ComponentValue.FromU32(0),
                    ComponentValueTypeKind.S64 => ComponentValue.FromS64(0),
                    ComponentValueTypeKind.U64 => ComponentValue.FromU64(0),
                    ComponentValueTypeKind.F32 => ComponentValue.FromF32(0),
                    ComponentValueTypeKind.F64 => ComponentValue.FromF64(0),
                    ComponentValueTypeKind.Char => ComponentValue.FromChar(new Rune('a')),
                    ComponentValueTypeKind.String => ComponentValue.FromString("a"),
                    _ => null,
                };

            case ComponentListType { FixedLength: { } length } list:
                if (GetDefault(list.ElementType, depth + 1) is not { } element)
                    return null;

                return ComponentValue.FromList(Enumerable.Repeat(element, Math.Min(length, 1024)));

            case ComponentListType or ComponentMapType:
                return ComponentValue.FromList([]);

            case ComponentRecordType record:
                return GetDefaults(record.Fields.Select(field => field.Type), depth);

            case ComponentTupleType tuple:
                return GetDefaults(tuple.Types, depth);

            case ComponentEnumType enumeration:
                return ComponentValue.FromEnum(enumeration.Labels[0]);

            case ComponentFlagsType:
                return ComponentValue.FromFlags([]);

            case ComponentOptionType:
                return ComponentValue.NoneValue;

            case ComponentResultType result:
                if (result.Ok is null)
                    return ComponentValue.Ok();

                return GetDefault(result.Ok, depth + 1) is { } ok ? ComponentValue.Ok(ok) : null;

            case ComponentVariantType variant:
                var first = variant.Cases[0];
                if (first.Type is null)
                    return ComponentValue.FromCase(first.Name);

                return GetDefault(first.Type, depth + 1) is { } payload ? ComponentValue.FromCase(first.Name, payload) : null;

            default:
                return null;
        }
    }

    private static ComponentValue? GetDefaults(IEnumerable<ComponentValueType> types, int depth)
    {
        var values = new List<ComponentValue>();
        foreach (var type in types)
        {
            if (GetDefault(type, depth + 1) is not { } value)
                return null;

            values.Add(value);
        }

        return ComponentValue.FromRecord([.. values]);
    }

    [FuzzTarget("component-wat2wasm")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void WatToWasmTarget(string text)
    {
        byte[] bytes;
        try
        {
            bytes = WasmRuntime.WatToWasm(text);
        }
        catch (FormatException)
        {
            return;
        }

        if (!WasmRuntime.IsComponent(bytes))
            return;

        try
        {
            Runtime.CompileComponent(bytes);
        }
        catch (WasmCompileException)
        {
            // The text is well-formed, but the component is not valid
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Canonical ABI
    // ------------------------------------------------------------------------------------------------------------

    private static IEnumerable<(string Name, byte[] Data)> GetCanonicalAbiSeeds()
    {
        // The type (see ReadType), the string encoding, then the content of the memory
        yield return ("u32", [6, 0, 42, 0, 0, 0]);
        yield return ("string", [12, 0, 8, 0, 0, 0, 5, 0, 0, 0, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o']);
        yield return ("string-utf16", [12, 1, 8, 0, 0, 0, 2, 0, 0, 0, (byte)'h', 0, (byte)'i', 0]);
        yield return ("string-latin1", [12, 2, 8, 0, 0, 0, 2, 0, 0, 0, (byte)'h', (byte)'i']);
        yield return ("list-u8", [13, 2, 0, 8, 0, 0, 0, 3, 0, 0, 0, 1, 2, 3]);
        yield return ("list-u16", [13, 4, 0, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 255, 255]);
        yield return ("list-s16", [13, 3, 0, 8, 0, 0, 0, 2, 0, 0, 0, 0, 128, 255, 127]);
        yield return ("list-u32", [13, 6, 0, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 255, 255, 255, 255]);
        yield return ("list-s32", [13, 5, 0, 8, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 128, 255, 255, 255, 127]);
        yield return ("list-u64", [13, 8, 0, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255]);
        yield return ("list-s64", [13, 7, 0, 8, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 255, 255, 255, 255, 255, 255, 255, 127]);
        yield return ("list-f32", [13, 9, 0, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 160, 127, 0, 0, 0, 128]);
        yield return ("list-f64", [13, 10, 0, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 0, 0, 244, 127, 0, 0, 0, 0, 0, 0, 0, 128]);
        yield return ("f32-negative-zero", [9, 0, 0, 0, 0, 128]);
        yield return ("f32-nan", [9, 0, 1, 0, 160, 127]);
        yield return ("f64-zero", [10, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        yield return ("f64-nan", [10, 0, 1, 0, 0, 0, 0, 0, 244, 255]);
        yield return ("option-f64-negative-zero", [19, 10, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128]);
        yield return ("fixed-list-u32", [21, 6, 1, 0, 1, 0, 0, 0, 255, 255, 255, 255]);
        yield return ("record", [14, 2, 6, 12, 0, 7, 0, 0, 0, 16, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)'o', (byte)'k']);
        yield return ("variant", [16, 2, 255, 10, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F]);
        yield return ("option-result", [19, 20, 11, 12, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0x41, 0, 0, 0]);
        yield return ("flags-enum", [15, 2, 18, 5, 17, 3, 0, 5, 0, 0, 0, 1]);

        // With a 64-bit memory (the high bit of the encoding)
        yield return ("memory64-string-utf16", [12, 0x81, 16, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, (byte)'h', 0, (byte)'i', 0]);
        yield return ("memory64-string-utf16-overflow", [12, 0x81, 16, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0x80, (byte)'h', 0, (byte)'i', 0, 0, 0]);
        yield return ("memory64-string-latin1-utf16", [12, 0x82, 16, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0x80, (byte)'h', 0, (byte)'i', 0]);
        yield return ("memory64-list-option", [13, 19, 6, 0x80, 16, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 42, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        yield return ("enum-of-two-bytes", [13, 17, 255, 2, 8, 0, 0, 0, 2, 0, 0, 0, 1, 0, 254, 0]);
    }

    /// <summary>Reads a type: a kind, then its operands (the element types, the number of fields or cases).</summary>
    private static ComponentValueType ReadType(ref ReadOnlySpan<byte> data, int depth)
    {
        var kind = FuzzReader.ReadByte(ref data) % (depth >= 4 ? 13 : 22);
        switch (kind)
        {
            case 0: return ComponentValueType.Bool;
            case 1: return ComponentValueType.S8;
            case 2: return ComponentValueType.U8;
            case 3: return ComponentValueType.S16;
            case 4: return ComponentValueType.U16;
            case 5: return ComponentValueType.S32;
            case 6: return ComponentValueType.U32;
            case 7: return ComponentValueType.S64;
            case 8: return ComponentValueType.U64;
            case 9: return ComponentValueType.F32;
            case 10: return ComponentValueType.F64;
            case 11: return ComponentValueType.Char;
            case 12: return ComponentValueType.String;
            case 13: return new ComponentListType(ReadType(ref data, depth + 1));
            case 14: return new ComponentRecordType(ReadTypes(ref data, depth).Select((type, index) => new ComponentField("f" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), type)));
            case 15: return new ComponentTupleType(ReadTypes(ref data, depth));
            case 16:
            {
                var count = (FuzzReader.ReadByte(ref data) % 4) + 1;
                var cases = new List<ComponentCase>();
                for (var i = 0; i < count; i++)
                {
                    var hasPayload = FuzzReader.ReadByte(ref data) % 2 == 0;
                    cases.Add(new ComponentCase("c" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), hasPayload ? ReadType(ref data, depth + 1) : null));
                }

                return new ComponentVariantType(cases);
            }

            case 17: return new ComponentEnumType(Labels("e", (FuzzReader.ReadByte(ref data) % 300) + 1));
            case 18: return new ComponentFlagsType(Labels("f", (FuzzReader.ReadByte(ref data) % 32) + 1));
            case 19: return new ComponentOptionType(ReadType(ref data, depth + 1));
            case 20:
            {
                var shape = FuzzReader.ReadByte(ref data);
                var ok = (shape & 1) != 0 ? ReadType(ref data, depth + 1) : null;
                var error = (shape & 2) != 0 ? ReadType(ref data, depth + 1) : null;
                return new ComponentResultType(ok, error);
            }

            default: return new ComponentListType(ReadType(ref data, depth + 1), (FuzzReader.ReadByte(ref data) % 8) + 1);
        }

        static IEnumerable<string> Labels(string prefix, int count) => Enumerable.Range(0, count).Select(index => prefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static ComponentValueType[] ReadTypes(ref ReadOnlySpan<byte> data, int depth)
    {
        var count = (FuzzReader.ReadByte(ref data) % 4) + 1;
        var types = new ComponentValueType[count];
        for (var i = 0; i < count; i++)
        {
            types[i] = ReadType(ref data, depth + 1);
        }

        return types;
    }

    private sealed class FuzzOutOfMemoryException : Exception
    {
        public FuzzOutOfMemoryException()
        {
        }

        public FuzzOutOfMemoryException(string message)
            : base(message)
        {
        }

        public FuzzOutOfMemoryException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>Checks the properties of the layouts of a type, and of the types that it contains.</summary>
    private static void CheckLayout(ComponentValueType type, bool is64)
    {
        var layout = type.GetLayout(is64);
        FuzzAssert.True(ulong.IsPow2(layout.Alignment) && layout.Alignment <= 8, "The alignment is not 1, 2, 4 or 8");
        FuzzAssert.True(layout.Size % layout.Alignment == 0, "The size is not a multiple of the alignment");
        FuzzAssert.True(layout.FlatTypes.Length == layout.FlatCount || (layout.FlatTypes.Length == 0 && layout.FlatCount > CanonicalAbi.MaxFlatParams), "The number of the flat types is not the number of the types");

        if (type.Despecialized is ComponentRecordType record)
        {
            var end = 0UL;
            for (var i = 0; i < record.Fields.Length; i++)
            {
                var field = record.Fields[i].Type.GetLayout(is64);
                FuzzAssert.True(layout.FieldOffsets[i] >= end && layout.FieldOffsets[i] % field.Alignment == 0, "The fields overlap, or are not aligned");
                end = layout.FieldOffsets[i] + field.Size;
                CheckLayout(record.Fields[i].Type, is64);
            }

            FuzzAssert.True(end <= layout.Size, "The fields are larger than the record");
        }
        else if (type.Despecialized is ComponentVariantType variant)
        {
            foreach (var variantCase in variant.Cases)
            {
                if (variantCase.Type is null)
                    continue;

                var payload = variantCase.Type.GetLayout(is64);
                FuzzAssert.True(layout.PayloadOffset % payload.Alignment == 0 && layout.PayloadOffset + payload.Size <= layout.Size, "The payload is not in the variant");
                CheckLayout(variantCase.Type, is64);
            }
        }
        else if (type is ComponentListType list)
        {
            CheckLayout(list.ElementType, is64);
        }
    }

    /// <summary>A memory and a realloc function that allocates after the previous allocation, and grows the memory.</summary>
    private static CanonicalOptions CreateOptions(WasmStore store, ComponentStringEncoding encoding, bool is64, byte[]? content)
    {
        const ulong MaxPages = 256;
        var memory = store.CreateMemory(new WasmMemoryType(1, MaxPages, is64: is64));
        content?.AsSpan(0, Math.Min(content.Length, (int)WasmMemoryType.PageSize)).CopyTo(memory.GetSpan());
        var next = 1024UL;
        var addressType = is64 ? WasmValueType.I64 : WasmValueType.I32;
        var realloc = store.CreateFunction(new WasmFunctionType([addressType, addressType, addressType, addressType], [addressType]), (arguments, results) =>
        {
            var oldPointer = GetAddress(arguments[0]);
            var oldLength = GetAddress(arguments[1]);
            var alignment = GetAddress(arguments[2]);
            var newLength = GetAddress(arguments[3]);
            if (newLength > MaxPages * WasmMemoryType.PageSize)
                throw new FuzzOutOfMemoryException();

            var pointer = (next + alignment - 1) / alignment * alignment;
            next = pointer + newLength;
            var length = (ulong)memory.GetSpan().Length;
            if (next > length)
            {
                // Each growth copies the memory: it at least doubles, so that the copies stay proportional to the size
                var pages = length / WasmMemoryType.PageSize;
                var missing = (next - length + WasmMemoryType.PageSize - 1) / WasmMemoryType.PageSize;
                if (pages + missing > MaxPages)
                    throw new FuzzOutOfMemoryException();

                memory.Grow(Math.Max(missing, Math.Min(pages, MaxPages - pages)));
            }

            var span = memory.GetSpan();
            span.Slice((int)oldPointer, (int)Math.Min(oldLength, newLength)).CopyTo(span[(int)pointer..]);
            results[0] = is64 ? WasmValue.FromI64((long)pointer) : WasmValue.FromI32((int)pointer);

            ulong GetAddress(WasmValue value) => is64 ? (ulong)value.I64 : (uint)value.I32;
        });

        return new CanonicalOptions { Memory = memory, Realloc = realloc, StringEncoding = encoding };
    }

    [FuzzTarget("component-canonical-abi")]
    [FuzzSeedSource(nameof(GetCanonicalAbiSeeds))]
    internal static void CanonicalAbiTarget(ReadOnlySpan<byte> data)
    {
        var type = ReadType(ref data, depth: 0);
        var options = FuzzReader.ReadByte(ref data);
        var encoding = (ComponentStringEncoding)((options & 0x7F) % 3);
        var is64 = (options & 0x80) != 0;
        CheckLayout(type, is64);
        using var store = Runtime.CreateStore();
        var componentStore = ((ManagedStore)store).Components;
        var instance = new ComponentInstanceState(componentStore);

        var source = new LiftLowerContext(LiftLowerDirection.Lift, CreateOptions(store, encoding, is64, data.ToArray()), instance);
        ComponentValue value;
        try
        {
            value = CanonicalAbi.Load(source, 0, type);
        }
        catch (WasmTrapException)
        {
            // The memory is not a valid value of the type
            return;
        }

        // Lowered to another memory, and lifted again
        var target = new LiftLowerContext(LiftLowerDirection.Lower, CreateOptions(store, encoding, is64, content: null), instance);
        ComponentValue copy;
        try
        {
            var pointer = target.Reallocate(0, 0, CanonicalAbi.Alignment(target, type), CanonicalAbi.ElemSize(target, type));
            CanonicalAbi.Store(target, value, type, pointer);
            copy = CanonicalAbi.Load(target.ReverseDirection(), pointer, type);
        }
        catch (FuzzOutOfMemoryException)
        {
            return;
        }

        FuzzAssert.True(value.Equals(copy), $"The value {FuzzAssert.Format(value.ToString())} is {FuzzAssert.Format(copy.ToString())} after it is stored and loaded");
        FuzzAssert.Equal(value.GetHashCode(), copy.GetHashCode(), "The hash code of a value after it is stored and loaded");

        // The same numbers with other bits
        var sameNumbers = ChangeFloatBits(value);
        FuzzAssert.True(value.Equals(sameNumbers) && sameNumbers.Equals(value), $"The value {FuzzAssert.Format(value.ToString())} is not equal to {FuzzAssert.Format(sameNumbers.ToString())}");
        FuzzAssert.Equal(value.GetHashCode(), sameNumbers.GetHashCode(), "The hash code of a value with other bits for its zeros and its NaN");

        // Lowered to core values, and lifted again
        var function = new ComponentFunctionType([new ComponentField("value", type)], result: null);
        List<WasmValue> flat;
        try
        {
            flat = CanonicalAbi.LowerFlatValues(target, CanonicalAbi.MaxFlatParams, [value], function, results: false);
        }
        catch (FuzzOutOfMemoryException)
        {
            return;
        }

        var lifted = CanonicalAbi.LiftFlatValues(target.ReverseDirection(), CanonicalAbi.MaxFlatParams, new CanonicalAbi.CoreValueIterator(flat), function, results: false);
        FuzzAssert.True(value.Equals(lifted[0]), $"The value {FuzzAssert.Format(value.ToString())} is {FuzzAssert.Format(lifted[0].ToString())} after it is lowered and lifted");
        FuzzAssert.Equal(value.GetHashCode(), lifted[0].GetHashCode(), "The hash code of a value after it is lowered and lifted");
    }

    /// <summary>Returns an equal value, with the other sign for its zeros, and another payload for its NaN.</summary>
    private static ComponentValue ChangeFloatBits(ComponentValue value)
    {
        switch (value.Kind)
        {
            case ComponentValueKind.F32:
                var f32 = value.AsF32();
                return f32 == 0 ? ComponentValue.FromF32(-f32) : float.IsNaN(f32) ? ComponentValue.FromF32(BitConverter.UInt32BitsToSingle(0xFFC12345)) : value;

            case ComponentValueKind.F64:
                var f64 = value.AsF64();
                return f64 == 0 ? ComponentValue.FromF64(-f64) : double.IsNaN(f64) ? ComponentValue.FromF64(BitConverter.UInt64BitsToDouble(0xFFF8000000012345)) : value;

            case ComponentValueKind.List:
                return ComponentValue.FromList(value.AsList().Select(ChangeFloatBits));

            case ComponentValueKind.Record:
                return ComponentValue.FromRecord([.. value.AsRecord().Select(ChangeFloatBits)]);

            case ComponentValueKind.Case when value.Payload is { } payload:
                return ComponentValue.FromCase(value.CaseName, ChangeFloatBits(payload));

            default:
                return value;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStreamSeeds()
    {
        // The type of the elements, then the operations: a write (0) and a read (1) with their length and their kind of
        // buffer, the events (2, 3), the cancellations (4, 5)
        for (var type = (byte)0; type < 4; type++)
        {
            yield return ("write-then-read-" + type, [type, 0, 10, 0, 1, 4, 0, 3, 1, 6, 0, 2, 3]);
            yield return ("read-then-write-" + type, [type, 1, 10, 1, 0, 4, 1, 2, 0, 6, 1, 3, 2]);
            yield return ("empty-read-" + type, [type, 1, 0, 0, 0, 5, 2, 3, 1, 9, 2, 2, 3]);
            yield return ("cancel-" + type, [type, 1, 5, 2, 5, 3, 0, 5, 1, 4, 2, 0, 3, 2, 1, 3, 1, 2, 3]);
        }
    }

    [FuzzTarget("component-streams")]
    [FuzzSeedSource(nameof(GetStreamSeeds))]
    internal static void StreamsTarget(ReadOnlySpan<byte> data)
    {
        var type = (FuzzReader.ReadByte(ref data) % 4) switch
        {
            0 => ComponentValueType.U8,
            1 => ComponentValueType.U16,
            2 => ComponentValueType.S32,
            _ => ComponentValueType.U64,
        };

        using var store = Runtime.CreateStore();
        var instance = new ComponentInstanceState(((ManagedStore)store).Components);
        var (reader, writer) = ComponentStreams.NewStream(type, owner: null);
        IReadableBuffer? source = null;
        IWritableBuffer? destination = null;
        Func<int, ComponentValue[]>? getReceived = null;
        var written = 0;
        var received = 0;
        var readWaits = 0;
        writer.OtherWaits = () => readWaits++;
        while (!data.IsEmpty)
        {
            var previousReadWaits = readWaits;
            switch (FuzzReader.ReadByte(ref data) % 6)
            {
                case 0:
                    var values = GetValues(written, FuzzReader.ReadByte(ref data));
                    var kind = FuzzReader.ReadByte(ref data) % 3;
                    if (writer.State is not StreamOrFutureEnd.EndState.Idle)
                        break;

                    source = kind switch
                    {
                        0 => new HostReadableBuffer(type, values),
                        1 when type.Kind is ComponentValueTypeKind.U8 => new HostReadableByteBuffer(type, Array.ConvertAll(values, value => value.AsU8())),
                        _ => new ReadableGuestBuffer(type, CreateMemory(values), 8, (ulong)values.Length),
                    };
                    writer.Copy(source);
                    break;

                case 1:
                    var length = FuzzReader.ReadByte(ref data);
                    kind = FuzzReader.ReadByte(ref data) % 3;
                    if (reader.State is not StreamOrFutureEnd.EndState.Idle)
                        break;

                    if (kind == 0)
                    {
                        var buffer = new HostWritableBuffer(type, length);
                        getReceived = count => [.. buffer.Received];
                        destination = buffer;
                    }
                    else if (kind == 1 && type.Kind is ComponentValueTypeKind.U8)
                    {
                        var bytes = new byte[length];
                        getReceived = count => Array.ConvertAll(bytes[..count], ComponentValue.FromU8);
                        destination = new HostWritableByteBuffer(type, bytes);
                    }
                    else
                    {
                        var memory = CreateMemory([]);
                        getReceived = count => new ReadableGuestBuffer(type, memory, 8, (ulong)count).Read(count);
                        destination = new WritableGuestBuffer(type, memory, 8, length);
                    }

                    reader.Copy(destination);
                    FuzzAssert.Equal(reader.IsWaiting ? 1 : 0, readWaits - previousReadWaits, "The writer does not know that a read waits");
                    break;

                case 2 when writer.HasPendingEvent():
                    var progress = GetProgress(writer);
                    FuzzAssert.Equal(source!.Progress, progress, "The progress of the write is not the number of elements read from its buffer");
                    written += progress;
                    source = null;
                    break;

                case 3 when reader.HasPendingEvent():
                    progress = GetProgress(reader);
                    FuzzAssert.Equal(destination!.Progress, progress, "The progress of the read is not the number of elements written to its buffer");
                    var actual = getReceived!(progress);
                    FuzzAssert.True(actual.AsSpan().SequenceEqual(GetValues(received, progress)), "The reader does not receive the elements of the writer");
                    received += progress;
                    destination = null;
                    break;

                case 4 when writer.State is StreamOrFutureEnd.EndState.Copying:
                    writer.Cancel();
                    break;

                case 5 when reader.State is StreamOrFutureEnd.EndState.Copying:
                    reader.Cancel();
                    break;
            }

            FuzzAssert.Equal(written + (source?.Progress ?? 0), received + (destination?.Progress ?? 0), "The number of elements that are read is not the number of elements that are written");
            FuzzAssert.True(!writer.IsWaiting || !reader.IsWaiting, "A read and a write wait for each other");
        }

        LiftLowerContext CreateMemory(ComponentValue[] values)
        {
            var context = new LiftLowerContext(LiftLowerDirection.Lift, CreateOptions(store, ComponentStringEncoding.Utf8, is64: false, content: null), instance);
            new WritableGuestBuffer(type, context, 8, (ulong)values.Length).Write(values);
            return context;
        }

        static int GetProgress(StreamOrFutureEnd end)
        {
            var (_, _, payload) = end.GetPendingEvent();
            FuzzAssert.Equal(StreamOrFutureEnd.EndState.Idle, end.State, "The end is not idle after its copy");
            return (int)(payload >> 4);
        }

        ComponentValue[] GetValues(int start, int count)
        {
            var values = new ComponentValue[count];
            for (var i = 0; i < values.Length; i++)
            {
                var value = (ulong)(start + i) * 0x9E3779B97F4A7C15UL;
                values[i] = type.Kind switch
                {
                    ComponentValueTypeKind.U8 => ComponentValue.FromU8((byte)(value >> 32)),
                    ComponentValueTypeKind.U16 => ComponentValue.FromU16((ushort)(value >> 32)),
                    ComponentValueTypeKind.S32 => ComponentValue.FromS32((int)(value >> 32)),
                    _ => ComponentValue.FromU64(value),
                };
            }

            return values;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Seeds: the components of the unit tests (tests/Meziantou.Framework.WasmEngine.Tests/WasmComponentTests.cs)
    // ------------------------------------------------------------------------------------------------------------

    private static readonly (string Name, string Text)[] Components =
    [
        ("empty", "(component)"),
        ("greet", """
            (component
              (core module $M
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func $realloc (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  (local.set $pointer (global.get $heap))
                  (global.set $heap (i32.add (global.get $heap) (local.get 3)))
                  (local.get $pointer))
                (data (i32.const 16) "Hello, ")
                (func (export "greet") (param $name i32) (param $length i32) (result i32)
                  (local $result i32)
                  (local.set $result (call $realloc (i32.const 0) (i32.const 0) (i32.const 1) (i32.add (local.get $length) (i32.const 7))))
                  (memory.copy (local.get $result) (i32.const 16) (i32.const 7))
                  (memory.copy (i32.add (local.get $result) (i32.const 7)) (local.get $name) (local.get $length))
                  (i32.store (i32.const 0) (local.get $result))
                  (i32.store (i32.const 4) (i32.add (local.get $length) (i32.const 7)))
                  (i32.const 0)))
              (core instance $m (instantiate $M))
              (func (export "greet") (param "name" string) (result string)
                (canon lift (core func $m "greet") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """),
        ("add", """
            (component
              (import "add" (func $add (param "a" u32) (param "b" u32) (result u32)))
              (core func $add-core (canon lower (func $add)))
              (core module $M
                (import "host" "add" (func $add (param i32 i32) (result i32)))
                (func (export "run") (result i32)
                  (call $add (i32.const 40) (i32.const 2))))
              (core instance $m (instantiate $M (with "host" (instance (export "add" (func $add-core))))))
              (func (export "run") (result u32) (canon lift (core func $m "run"))))
            """),
        ("resources", """
            (component
              (type $counter (resource (rep i32)))
              (core func $new (canon resource.new $counter))
              (core func $rep (canon resource.rep $counter))
              (core func $drop (canon resource.drop $counter))
              (core module $M
                (import "" "new" (func $new (param i32) (result i32)))
                (import "" "rep" (func $rep (param i32) (result i32)))
                (import "" "drop" (func $drop (param i32)))
                (func (export "run") (result i32)
                  (local $handle i32)
                  (local.set $handle (call $new (i32.const 41)))
                  (call $rep (local.get $handle))
                  (call $drop (local.get $handle))
                  (i32.const 1)
                  i32.add))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new)) (export "rep" (func $rep)) (export "drop" (func $drop))))))
              (func (export "run") (result u32) (canon lift (core func $m "run"))))
            """),
        ("values", """
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 1024))
                (func (export "echo") (param i32 i32 i32 i32 i32) (result i32)
                  (i32.store (i32.const 8) (local.get 0))
                  (i32.const 8)))
              (core instance $m (instantiate $M))
              (type $t (record (field "a" u32) (field "b" string) (field "c" (list u8))))
              (func (export "echo") (param "value" $t) (result (tuple u32 (option (result f64 (error char))) (flags "a" "b") (enum "x" "y")))
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """),
        ("trap", """
            (component
              (core module $M
                (func (export "fail") unreachable)
                (func (export "ok")))
              (core instance $m (instantiate $M))
              (func (export "ok") (canon lift (core func $m "ok")))
              (func (export "fail") (canon lift (core func $m "fail"))))
            """),
        ("interface", """
            (component
              (core module $M (func (export "f") (result i32) (i32.const 7)))
              (core instance $m (instantiate $M))
              (func $f (result u32) (canon lift (core func $m "f")))
              (instance $i (export "f" (func $f)))
              (export "test:demo/api@1.0.0" (instance $i)))
            """),
        ("async", """
            (component
              (core module $M
                (import "" "task.return" (func $task.return (param i32)))
                (func (export "run") (result i32)
                  (call $task.return (i32.const 42))
                  (i32.const 0))
                (func (export "callback") (param i32 i32 i32) (result i32) unreachable))
              (core func $task.return (canon task.return (result u32)))
              (core instance $m (instantiate $M (with "" (instance (export "task.return" (func $task.return))))))
              (func (export "run") async (result u32) (canon lift (core func $m "run") async (callback (core func $m "callback")))))
            """),
        ("validation-names", """
            (component
              (import "wasi:io/streams@0.2.0" (instance
                (export "input-stream" (type $input (sub resource)))
                (export "output-stream" (type $output (sub resource)))
                (export "[method]input-stream.subscribe" (func (param "self" (borrow $input))))
                (export "[method]output-stream.subscribe" (func (param "self" (borrow $output))))
                (export "[static]output-stream.create" (func (result (own $output))))))
              (import "a:b/c@1" (version-suffix ".2.3") (instance))
              (import "my-store" (implements "wasi:keyvalue/store@0.2.0") (external-id "id") (instance)))
            """),
        ("validation-instantiation", """
            (component
              (import "t1" (type $t1 (sub resource)))
              (import "t2" (type $t2 (sub resource)))
              (component $c (import "a" (type $a (sub resource))) (import "b" (type (eq $a))))
              (instance (instantiate $c (with "a" (type $t1)) (with "b" (type $t2)))))
            """),
        ("types-chain", "(component (type $t0 u8)" + string.Concat(Enumerable.Range(0, 100).Select(i => FormattableString.Invariant($"(type $t{i + 1} (tuple $t{i}))"))) + ")"),
        ("types-doubling-values", "(component (type $t0 u8)" + string.Concat(Enumerable.Range(0, 34).Select(i => FormattableString.Invariant($"(type $t{i + 1} (result $t{i} (error $t{i})))"))) + ")"),
        ("types-doubling-instances", "(component (type $t0 (instance))" + string.Concat(Enumerable.Range(0, 32).Select(i => FormattableString.Invariant($"(type $t{i + 1} (instance (alias outer 1 $t{i} (type $u)) (export \"a\" (instance (type $u))) (export \"b\" (instance (type $u)))))"))) + ")"),
        ("types-doubling-resources", "(component (component $c0 (type $r (resource (rep i32))) (export \"r\" (type $r)))" + string.Concat(Enumerable.Range(0, 10).Select(i => FormattableString.Invariant($"(component $c{i + 1} (alias outer 1 $c{i} (component $p)) (instance (instantiate $p)) (instance (instantiate $p)))"))) + ")"),
        ("types-fixed-length-list", """
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 0))
                (func (export "f") (param i32)))
              (core instance $m (instantiate $M))
              (func (export "f") (param "x" (list u8 100000000))
                (canon lift (core func $m "f") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """),
        ("nested-resource-i64", """
            (component
              (type $r (resource (rep i64)))
              (core func $new (canon resource.new $r))
              (core module $M
                (import "" "new" (func $new (param i64) (result i32)))
                (func (export "create") (result i32) (call $new (i64.const 1)))
                (func (export "option") (param i32 i64) (result i64) (local.get 1)))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new))))))
              (export $r-export "r" (type $r))
              (func (export "create") (result (own $r-export)) (canon lift (core func $m "create")))
              (func (export "option") (param "r" (option (borrow $r-export))) (result u64) (canon lift (core func $m "option"))))
            """),
        ("stream-write", """
            (component
              (type $s (stream u32))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $new (canon stream.new $s))
              (core func $write (canon stream.write $s async (memory (core memory $memory "memory"))))
              (core func $read (canon stream.read $s async (memory (core memory $memory "memory")))))
            """),
        ("instances-doubling", "(component (component $c0)" + string.Concat(Enumerable.Range(0, 20).Select(i => FormattableString.Invariant($"(component $c{i + 1} (alias outer 1 {i} (component $p)) (instance (instantiate $p)) (instance (instantiate $p)))"))) + "(instance (instantiate $c20)))"),
        ("async-yields", """
            (component
              (core module $M
                (func (export "f") (result i32) (i32.const 1))
                (func (export "callback") (param i32 i32 i32) (result i32) (i32.const 1)))
              (core instance $m (instantiate $M))
              (func (export "f") async (canon lift (core func $m "f") async (callback (core func $m "callback")))))
            """),
        ("async-stream", """
            (component
              (type $s (stream u8))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $new (canon stream.new $s))
              (core func $write (canon stream.write $s async (memory (core memory $memory "memory"))))
              (core func $read (canon stream.read $s async (memory (core memory $memory "memory"))))
              (core func $set (canon waitable-set.new))
              (core func $join (canon waitable.join))
              (core func $wait (canon waitable-set.wait (memory (core memory $memory "memory"))))
              (core func $return (canon task.return))
              (core module $M
                (import "" "new" (func $new (result i64)))
                (import "" "write" (func $write (param i32 i32 i32) (result i32)))
                (import "" "read" (func $read (param i32 i32 i32) (result i32)))
                (import "" "set" (func $set (result i32)))
                (import "" "join" (func $join (param i32 i32)))
                (import "" "wait" (func $wait (param i32 i32) (result i32)))
                (import "" "return" (func $return))
                (func (export "f") (local $ends i64) (local $set i32)
                  (local.set $ends (call $new))
                  (local.set $set (call $set))
                  (call $join (i32.wrap_i64 (local.get $ends)) (local.get $set))
                  (drop (call $read (i32.wrap_i64 (local.get $ends)) (i32.const 100) (i32.const 20)))
                  (drop (call $write (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))) (i32.const 0) (i32.const 10)))
                  (drop (call $wait (local.get $set) (i32.const 200)))
                  (call $return)))
              (core instance $m (instantiate $M (with "" (instance
                (export "new" (func $new)) (export "write" (func $write)) (export "read" (func $read)) (export "set" (func $set))
                (export "join" (func $join)) (export "wait" (func $wait)) (export "return" (func $return))))))
              (func (export "f") async (canon lift (core func $m "f") async)))
            """),
        ("threads", """
            (component
              (core module $Table (table (export "table") 1 funcref))
              (core instance $table (instantiate $Table))
              (core type $start (func (param i32)))
              (core func $new (canon thread.new-indirect $start (core table $table "table")))
              (core func $suspend (canon thread.suspend))
              (core func $yield (canon thread.yield))
              (core func $resume-later (canon thread.resume-later))
              (core module $M
                (import "" "table" (table 1 funcref))
                (import "" "new" (func $new (param i32 i32) (result i32)))
                (import "" "suspend" (func $suspend (result i32)))
                (import "" "yield" (func $yield (result i32)))
                (import "" "resume-later" (func $resume-later (param i32)))
                (func $start (param i32) (drop (call $suspend)))
                (elem (table 0) (offset (i32.const 0)) func $start)
                (func (export "f") (local $count i32)
                  (local.set $count (i32.const 40))
                  (loop $l
                    (call $resume-later (call $new (i32.const 0) (i32.const 0)))
                    (drop (call $yield))
                    (br_if $l (local.tee $count (i32.sub (local.get $count) (i32.const 1)))))))
              (core instance $m (instantiate $M (with "" (instance
                (export "table" (table $table "table")) (export "new" (func $new)) (export "suspend" (func $suspend))
                (export "yield" (func $yield)) (export "resume-later" (func $resume-later))))))
              (func (export "f") (canon lift (core func $m "f"))))
            """),
        ("validation-visibility", """
            (component
              (core module $M (func (export "f") (result i32) (i32.const 0)))
              (core instance $m (instantiate $M))
              (type $point (record (field "x" u32)))
              (export $point-export "point" (type $point))
              (func $f (result $point-export) (canon lift (core func $m "f")))
              (export "f" (func $f)))
            """),
    ];
}
