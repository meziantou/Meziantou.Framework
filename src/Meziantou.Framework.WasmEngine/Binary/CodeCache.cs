using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The code cache of a module (<see cref="WasmModule.CreateCodeCache"/>): the validated and compiled code of its functions,
/// so that a later compilation of the same binary skips the validation and the compilation of the code section.
/// </summary>
/// <remarks>
/// <para>
/// The layout: a header (the magic number, the version of the format, the identity of the build of the engine, the
/// SHA-256 hash of the binary of the module), whether the code throws exceptions, each defined function, and the SHA-256
/// hash of the preceding bytes. The numbers are LEB128 integers (zigzag for the signed ones). A function is the description
/// of its frame, then the size of its code and its code: the reader skips the code, which is decoded when the function is
/// used the first time (see <see cref="CompiledCode"/>). An instruction is its opcode, a byte whose bits tell which
/// operands are not zero, and these operands.
/// </para>
/// <para>
/// The other sections of the module are decoded again from its binary: the types are canonicalized by the registry of
/// the runtime, and the concrete types of the code are written as indices of the types of the module.
/// </para>
/// </remarks>
internal static class CodeCache
{
    private const int FormatVersion = 3;
    private const int EngineIdSize = 16;

    /// <summary>The size of the SHA-256 hashes: the hash of the binary in the header, and the hash of the cache at its end.</summary>
    internal const int HashSize = 32;

    /// <summary>The size of the header: the code of the functions follows it.</summary>
    internal const int HeaderSize = 4 + 4 + EngineIdSize + HashSize;

    // The maximum number of locals and operands of a function: a larger number is not one of the compiler
    private const int MaxFrameSize = 16 * 1024 * 1024;

    private const byte HasI0 = 1;
    private const byte HasI1 = 2;
    private const byte HasI2 = 4;
    private const byte HasFlags = 8;

    private static ReadOnlySpan<byte> Magic => "MFWC"u8;

    /// <summary>The identity of the build of the engine: the opcodes and the layout of the code change between builds.</summary>
    private static readonly byte[] EngineId = GetEngineId();

    private static byte[] GetEngineId()
    {
        try
        {
            return typeof(CodeCache).Module.ModuleVersionId.ToByteArray();
        }
#pragma warning disable CA1031 // A platform without the identity of the module uses the version of the assembly
        catch (Exception)
#pragma warning restore CA1031
        {
            var version = typeof(CodeCache).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            return SHA256.HashData(Encoding.UTF8.GetBytes(version))[..EngineIdSize];
        }
    }

    /// <summary>Writes the code cache of a module.</summary>
    /// <exception cref="NotSupportedException">The code references a type that is not a type of the module.</exception>
    public static byte[] Serialize(ModuleInfo module, byte[] moduleBytes)
    {
        var typeIndices = new Dictionary<DefinedType, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < module.Types.Count; i++)
        {
            typeIndices.TryAdd(module.Types[i], i);
        }

        var writer = new Writer(HeaderSize + (module.Code.Sum(code => code.Code.Length) * 6));
        writer.WriteBytes(Magic);
        writer.WriteInt32(FormatVersion);
        writer.WriteBytes(EngineId);
        Span<byte> moduleHash = stackalloc byte[HashSize];
        SHA256.HashData(moduleBytes, moduleHash);
        writer.WriteBytes(moduleHash);

        writer.WriteByte(module.ThrowsExceptions ? (byte)1 : (byte)0);
        writer.WriteUInt((uint)module.Code.Count);
        var codeWriter = new Writer(capacity: 1024);
        foreach (var code in module.Code)
        {
            WriteFrame(ref writer, code, typeIndices);
            codeWriter.Clear();
            WriteCode(ref codeWriter, code);
            writer.WriteUInt((uint)codeWriter.WrittenSpan.Length);
            writer.WriteBytes(codeWriter.WrittenSpan);
        }

        Span<byte> hash = stackalloc byte[HashSize];
        SHA256.HashData(writer.WrittenSpan, hash);
        writer.WriteBytes(hash);
        return writer.ToArray();
    }

    /// <summary>Returns whether a code cache was written by this build of the engine for this binary, and is not corrupted.</summary>
    public static bool IsValid(byte[] moduleBytes, ReadOnlySpan<byte> cache)
    {
        if (cache.Length < HeaderSize + HashSize || !cache.StartsWith(Magic))
            return false;

        if (BinaryPrimitives.ReadInt32LittleEndian(cache[4..]) != FormatVersion || !cache.Slice(8, EngineIdSize).SequenceEqual(EngineId))
            return false;

        Span<byte> hash = stackalloc byte[HashSize];
        SHA256.HashData(moduleBytes, hash);
        if (!cache.Slice(8 + EngineIdSize, HashSize).SequenceEqual(hash))
            return false;

        SHA256.HashData(cache[..^HashSize], hash);
        return cache[^HashSize..].SequenceEqual(hash);
    }

    /// <summary>
    /// Reads the defined functions of a module decoded without its code section (<see cref="ModuleDecoder.DecodeWithoutCode"/>).
    /// Their code is decoded when it is used: the module keeps a copy of the bytes of the cache.
    /// </summary>
    /// <exception cref="CodeCacheFormatException">The cache is malformed or does not match the module.</exception>
    public static void ReadCode(ReadOnlySpan<byte> cache, ModuleInfo module, CompilationContext context) => ReadPayload(cache[HeaderSize..^HashSize].ToArray(), module, context);

    /// <summary>Reads the defined functions of a module: the bytes of a cache between its header and its hash.</summary>
    /// <exception cref="CodeCacheFormatException">The code is malformed or does not match the module.</exception>
    internal static void ReadPayload(byte[] payload, ModuleInfo module, CompilationContext context)
    {
        var reader = new Reader(payload);
        var throwsExceptions = reader.ReadByte();
        if (throwsExceptions > 1)
            throw new CodeCacheFormatException("Invalid flags");

        module.ThrowsExceptions = throwsExceptions != 0;
        var count = reader.ReadCount();
        if (count != module.BodyRanges.Count)
            throw new CodeCacheFormatException("The number of functions does not match the module");

        var runs = new List<LocalRun>();
        for (var i = 0; i < count; i++)
        {
            if (i % 1024 == 0)
            {
                context.ThrowIfCancellationRequested();
            }

            var functionIndex = module.ImportedFunctionCount + i;
            var code = ReadFunction(ref reader, payload, module, module.Functions[functionIndex], runs);
            code.FunctionIndex = functionIndex;
            (code.BodyStart, code.BodyEnd) = module.BodyRanges[i];
            module.Code.Add(code);
        }

        if (!reader.AtEnd)
            throw new CodeCacheFormatException("Unexpected data after the code");
    }

    /// <summary>Writes what the frames of a function need: the runs of its locals after the parameters, and the height of its stack.</summary>
    private static void WriteFrame(ref Writer writer, CompiledCode code, Dictionary<DefinedType, int> typeIndices)
    {
        writer.WriteUInt((uint)code.MaxStackHeight);
        writer.WriteUInt((uint)code.EstimateSize());
        var runs = code.Locals.Runs;
        writer.WriteUInt((uint)runs.Length);
        var position = code.Locals.Parameters.Length;
        foreach (ref readonly var run in runs)
        {
            writer.WriteUInt((uint)(run.End - position));
            WriteValType(ref writer, run.Type, typeIndices);
            position = run.End;
        }
    }

    private static void WriteCode(ref Writer writer, CompiledCode code)
    {
        writer.WriteUInt((uint)code.Code.Length);
        foreach (ref readonly var instr in code.Code.AsSpan())
        {
            writer.WriteUInt(instr.Op);
            var operands = (byte)((instr.I0 != 0 ? HasI0 : 0) | (instr.I1 != 0 ? HasI1 : 0) | (instr.I2 != 0 ? HasI2 : 0) | (instr.Flags != 0 ? HasFlags : 0));
            writer.WriteByte(operands);
            if (instr.I0 != 0)
            {
                writer.WriteInt(instr.I0);
            }

            // The 64-bit operand is in the same place as these two
            if (instr.I1 != 0)
            {
                writer.WriteInt(instr.I1);
            }

            if (instr.I2 != 0)
            {
                writer.WriteInt(instr.I2);
            }

            if (instr.Flags != 0)
            {
                writer.WriteUInt(instr.Flags);
            }
        }

        writer.WriteUInt((uint)code.BranchTables.Length);
        foreach (var target in code.BranchTables)
        {
            writer.WriteInt(target.Pc);
            writer.WriteInt(target.Arity);
            writer.WriteInt(target.Height);
        }

        writer.WriteUInt((uint)code.Handlers.Length);
        foreach (var handler in code.Handlers)
        {
            writer.WriteInt(handler.Start);
            writer.WriteInt(handler.End);
            writer.WriteUInt((uint)handler.Catches.Length);
            foreach (var clause in handler.Catches)
            {
                writer.WriteByte((byte)clause.Kind);
                writer.WriteInt(clause.Tag);
                writer.WriteInt(clause.Pc);
                writer.WriteInt(clause.Arity);
                writer.WriteInt(clause.Height);
            }
        }
    }

    private static CompiledCode ReadFunction(ref Reader reader, byte[] payload, ModuleInfo module, DefinedType type, List<LocalRun> runs)
    {
        var maxStackHeight = reader.ReadUInt();
        module.CodeSize += reader.ReadUInt();
        runs.Clear();
        var length = type.Parameters.Length;
        var runCount = reader.ReadCount();
        for (var i = 0; i < runCount; i++)
        {
            var count = reader.ReadUInt();
            if (count > (uint)(MaxFrameSize - length))
                throw new CodeCacheFormatException("Invalid number of locals");

            LocalTypes.AddRun(runs, ref length, ReadValType(ref reader, module), (int)count);
        }

        if (maxStackHeight > (uint)(MaxFrameSize - length))
            throw new CodeCacheFormatException("Invalid stack height");

        var size = reader.ReadCount();
        var position = reader.Skip(size);
        return new CompiledCode(new CachedCode(payload, position, size))
        {
            Locals = new LocalTypes(type.Parameters, [.. runs]),
            MaxStackHeight = (int)maxStackHeight,
            ParameterCount = type.Parameters.Length,
            Results = type.Results,
        };
    }

    /// <summary>Decodes the code of a function.</summary>
    /// <exception cref="CodeCacheFormatException">The code is malformed.</exception>
    public static (Instr[] Code, BranchTarget[] BranchTables, HandlerInfo[] Handlers) Decode(CachedCode cached)
    {
        var reader = new Reader(cached.Payload.AsSpan(cached.Position, cached.Size));
        var code = new Instr[reader.ReadCount()];
        for (var i = 0; i < code.Length; i++)
        {
            ref var instr = ref code[i];
            var op = reader.ReadUInt();
            if (op > ushort.MaxValue)
                throw new CodeCacheFormatException("Invalid opcode");

            instr.Op = (ushort)op;
            var operands = reader.ReadByte();
            if ((operands & HasI0) != 0)
            {
                instr.I0 = reader.ReadInt();
            }

            if ((operands & HasI1) != 0)
            {
                instr.I1 = reader.ReadInt();
            }

            if ((operands & HasI2) != 0)
            {
                instr.I2 = reader.ReadInt();
            }

            if ((operands & HasFlags) != 0)
            {
                var flags = reader.ReadUInt();
                if (flags > ushort.MaxValue)
                    throw new CodeCacheFormatException("Invalid flags");

                instr.Flags = (ushort)flags;
            }

            // The machine reads the high bits of a 128-bit operand from the next instruction, without a check
            if (i > 0 && code[i - 1].HasVectorOperand && instr.Op != Op.Nop)
                throw new CodeCacheFormatException("The operand of a vector instruction is missing");
        }

        if (code is [.., { HasVectorOperand: true }])
            throw new CodeCacheFormatException("The operand of a vector instruction is missing");

        var branchTables = new BranchTarget[reader.ReadCount()];
        for (var i = 0; i < branchTables.Length; i++)
        {
            branchTables[i] = new BranchTarget { Pc = reader.ReadInt(), Arity = reader.ReadInt(), Height = reader.ReadInt() };
        }

        var handlers = new HandlerInfo[reader.ReadCount()];
        for (var i = 0; i < handlers.Length; i++)
        {
            var start = reader.ReadInt();
            var end = reader.ReadInt();
            var catches = new CatchClause[reader.ReadCount()];
            for (var j = 0; j < catches.Length; j++)
            {
                var kind = reader.ReadByte();
                if (kind > (byte)CatchKind.CatchAllRef)
                    throw new CodeCacheFormatException("Invalid catch clause");

                catches[j] = new CatchClause { Kind = (CatchKind)kind, Tag = reader.ReadInt(), Pc = reader.ReadInt(), Arity = reader.ReadInt(), Height = reader.ReadInt() };
            }

            handlers[i] = new HandlerInfo { Start = start, End = end, Catches = catches };
        }

        if (!reader.AtEnd)
            throw new CodeCacheFormatException("Unexpected data after the code of a function");

        return (code, branchTables, handlers);
    }

    private static int GetTypeIndex(DefinedType type, Dictionary<DefinedType, int> typeIndices)
        => typeIndices.TryGetValue(type, out var index) ? index : throw new NotSupportedException("The code references a type that is not a type of the module");

    private static void WriteValType(ref Writer writer, ValType type, Dictionary<DefinedType, int> typeIndices)
    {
        writer.WriteByte((byte)type.Code);
        if (type.Code != ValueCode.Ref)
            return;

        writer.WriteByte(type.Nullable ? (byte)1 : (byte)0);
        if (type.Defined is { } defined)
        {
            writer.WriteUInt((uint)GetTypeIndex(defined, typeIndices) + 1);
        }
        else
        {
            writer.WriteUInt(0);
            writer.WriteByte((byte)type.Heap);
        }
    }

    private static ValType ReadValType(ref Reader reader, ModuleInfo module)
    {
        var code = reader.ReadByte();
        if (code > (byte)ValueCode.Bottom)
            throw new CodeCacheFormatException("Invalid value type");

        if ((ValueCode)code != ValueCode.Ref)
            return new ValType((ValueCode)code);

        var nullable = reader.ReadByte() != 0;
        var index = reader.ReadUInt();
        if (index == 0)
            return new ValType(nullable, (WasmHeapKind)reader.ReadByte());

        if (index > (uint)module.Types.Count)
            throw new CodeCacheFormatException("Invalid type index");

        return new ValType(nullable, module.Types[(int)index - 1]);
    }

    private struct Writer(int capacity)
    {
        private byte[] _buffer = new byte[Math.Max(capacity, 64)];
        private int _length;

        public readonly ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

        public void Clear() => _length = 0;

        public readonly byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

        public void WriteByte(byte value)
        {
            Ensure(1);
            _buffer[_length++] = value;
        }

        public void WriteBytes(ReadOnlySpan<byte> value)
        {
            Ensure(value.Length);
            value.CopyTo(_buffer.AsSpan(_length));
            _length += value.Length;
        }

        public void WriteInt32(int value)
        {
            Ensure(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_length), value);
            _length += 4;
        }

        public void WriteUInt(uint value) => WriteULong(value);

        public void WriteInt(int value) => WriteULong((uint)((value << 1) ^ (value >> 31)));

        private void WriteULong(ulong value)
        {
            Ensure(10);
            while (value >= 0x80)
            {
                _buffer[_length++] = (byte)(value | 0x80);
                value >>= 7;
            }

            _buffer[_length++] = (byte)value;
        }

        private void Ensure(int count)
        {
            if (_length + count > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
            }
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly bool AtEnd => _position == _data.Length;

        public byte ReadByte()
        {
            if (_position >= _data.Length)
                throw new CodeCacheFormatException("Unexpected end of the cache");

            return _data[_position++];
        }

        /// <summary>Skips bytes, and returns their position.</summary>
        public int Skip(int count)
        {
            var position = _position;
            _position += count;
            return position;
        }

        public uint ReadUInt()
        {
            var value = ReadULong();
            if (value > uint.MaxValue)
                throw new CodeCacheFormatException("Invalid number");

            return (uint)value;
        }

        /// <summary>Reads the number of items of a list: each item has at least one byte.</summary>
        public int ReadCount()
        {
            var value = ReadUInt();
            if (value > (uint)(_data.Length - _position))
                throw new CodeCacheFormatException("Invalid count");

            return (int)value;
        }

        public int ReadInt()
        {
            var value = ReadUInt();
            return (int)(value >> 1) ^ -(int)(value & 1);
        }

        private ulong ReadULong()
        {
            ulong result = 0;
            for (var shift = 0; shift < 70; shift += 7)
            {
                var b = ReadByte();
                if (shift == 63 && b > 1)
                    throw new CodeCacheFormatException("Invalid number");

                result |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                    return result;
            }

            throw new CodeCacheFormatException("Invalid number");
        }
    }
}

/// <summary>The position of the code of a function in the bytes of a code cache.</summary>
internal readonly record struct CachedCode(byte[] Payload, int Position, int Size);

/// <summary>A code cache is malformed or does not match its module: the module is compiled from its binary.</summary>
#pragma warning disable CA1032, CA1064 // Internal: the module is compiled from its binary instead
internal sealed class CodeCacheFormatException(string message) : Exception(message);
#pragma warning restore CA1032, CA1064
