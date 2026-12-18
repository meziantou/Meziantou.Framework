#pragma warning disable MA0048 // File name must match type name: the runtime state of the shader interpreter
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// A memory a reference points into: the per-lane memory of the private and function variables (<see cref="LaneStride"/> is the
/// size of the memory of a lane), the workgroup memory, or the range of a buffer bound to the shader.
/// </summary>
internal sealed class ShaderRoot(byte[] data, int @base, int size, int laneStride = 0)
{
    public byte[] Data { get; } = data;

    public int Base { get; } = @base;

    /// <summary>The size of the range (of the memory of a lane for the per-lane memory).</summary>
    public int Size { get; } = size;

    public int LaneStride { get; } = laneStride;

    /// <summary>Whether the root can be written (false for the uniform buffers and the read-only storage buffers).</summary>
    public bool IsWritable { get; init; } = true;

    /// <summary>The offset in <see cref="Data"/> of an access, or -1 when the access is out of the bounds of the range.</summary>
    public int GetAddress(int lane, uint offset, int size) => (ulong)offset + (ulong)size <= (ulong)Size ? Base + (lane * LaneStride) + (int)offset : -1;
}

/// <summary>The kinds of the 32-bit components of the registers, and how they are stored in memory.</summary>
internal enum ShaderComponentKind : byte
{
    Bool,
    I32,
    U32,
    F32,

    /// <summary>An f16 value: a float in the registers, 2 bytes in memory.</summary>
    F16,
}

/// <summary>The components of a type: their kinds and their offsets in memory (https://gpuweb.github.io/gpuweb/wgsl/#memory-layouts).</summary>
internal sealed class ShaderTypeLayout
{
    private ShaderTypeLayout(int[] offsets, ShaderComponentKind[] kinds, int size)
    {
        Offsets = offsets;
        Kinds = kinds;
        Size = size;
    }

    public int[] Offsets { get; }

    public ShaderComponentKind[] Kinds { get; }

    public int ComponentCount => Offsets.Length;

    /// <summary>The size of the type in memory.</summary>
    public int Size { get; }

    public static ShaderComponentKind GetKind(WgslScalarType type) => type.Kind switch
    {
        WgslScalarKind.Bool => ShaderComponentKind.Bool,
        WgslScalarKind.I32 or WgslScalarKind.AbstractInt => ShaderComponentKind.I32,
        WgslScalarKind.U32 => ShaderComponentKind.U32,
        WgslScalarKind.F16 => ShaderComponentKind.F16,
        _ => ShaderComponentKind.F32,
    };

    public static ShaderTypeLayout Create(WgslType type)
    {
        var offsets = new List<int>();
        var kinds = new List<ShaderComponentKind>();
        Add(type, 0, offsets, kinds);
        return new ShaderTypeLayout([.. offsets], [.. kinds], WgslLayout.SizeOf(type));
    }

    private static void Add(WgslType type, int offset, List<int> offsets, List<ShaderComponentKind> kinds)
    {
        switch (type)
        {
            case WgslScalarType scalar:
                offsets.Add(offset);
                kinds.Add(GetKind(scalar));
                break;

            case WgslAtomicType atomic:
                for (var i = 0; i < atomic.ComponentCount; i++)
                {
                    offsets.Add(offset + (i * 4));
                    kinds.Add(GetKind(atomic.Element));
                }

                break;

            case WgslVectorType vector:
                for (var i = 0; i < vector.Size; i++)
                {
                    offsets.Add(offset + (i * vector.Element.ByteSize));
                    kinds.Add(GetKind(vector.Element));
                }

                break;

            case WgslMatrixType matrix:
            {
                var stride = WgslLayout.RoundUp(WgslLayout.AlignOf(matrix.ColumnType), WgslLayout.SizeOf(matrix.ColumnType));
                for (var column = 0; column < matrix.Columns; column++)
                {
                    Add(matrix.ColumnType, offset + (column * stride), offsets, kinds);
                }

                break;
            }

            case WgslArrayType array:
            {
                var stride = WgslLayout.StrideOf(array);
                var count = array.Count ?? 0;
                for (var i = 0; i < count; i++)
                {
                    Add(array.Element, offset + (i * stride), offsets, kinds);
                }

                break;
            }

            case WgslStructType structure:
                foreach (var member in structure.Members)
                {
                    Add(member.Type, offset + member.Offset, offsets, kinds);
                }

                break;
        }
    }

    /// <summary>Reads a component from memory, as the bits of a register.</summary>
    public static uint Read(ReadOnlySpan<byte> memory, ShaderComponentKind kind) => kind switch
    {
        ShaderComponentKind.F16 => BitConverter.SingleToUInt32Bits((float)BinaryPrimitives.ReadHalfLittleEndian(memory)),
        ShaderComponentKind.Bool => BinaryPrimitives.ReadUInt32LittleEndian(memory) != 0 ? 1u : 0u,
        _ => BinaryPrimitives.ReadUInt32LittleEndian(memory),
    };

    /// <summary>Writes the bits of a register component to memory.</summary>
    public static void Write(Span<byte> memory, ShaderComponentKind kind, uint value)
    {
        if (kind == ShaderComponentKind.F16)
        {
            BinaryPrimitives.WriteHalfLittleEndian(memory, (Half)BitConverter.UInt32BitsToSingle(value));
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory, value);
        }
    }

    public static int GetByteSize(ShaderComponentKind kind) => kind == ShaderComponentKind.F16 ? 2 : 4;
}

/// <summary>The innermost loop or switch of the statements being run: the lanes that left it.</summary>
internal sealed class ShaderControlFrame(ShaderControlFrame? parent, bool isLoop, int words)
{
    public ShaderControlFrame? Parent { get; } = parent;

    public bool IsLoop { get; } = isLoop;

    public ulong[] Break { get; } = new ulong[words];

    public ulong[] Continue { get; } = new ulong[words];
}

/// <summary>The function being run: the lanes that returned.</summary>
internal sealed class ShaderFunctionFrame(int words)
{
    public ulong[] Returned { get; } = new ulong[words];
}

/// <summary>The exception thrown when a command runs more shader statements than <see cref="SoftwareWebGpuBackend.ShaderStepBudget"/>.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal signal of the interpreter")]
internal sealed class ShaderBudgetExceededException(string message) : GpuBackendDeviceLostException(message);

/// <summary>
/// The state of the lanes running a shader together (a workgroup, the vertices of a batch, the fragments of quads): the
/// registers (component-major: the component c of the lane l is at <c>c * Lanes + l</c>), the memories, the lanes that left
/// the statements being run.
/// </summary>
internal sealed class ShaderExecution
{
    public ShaderExecution(ShaderProgram program, int lanes, ShaderRoot[] roots, ShaderBudget budget)
    {
        Program = program;
        Lanes = lanes;
        Words = ShaderMask.GetWordCount(lanes);
        Roots = roots;
        Budget = budget;
        Registers = new uint[program.RegisterSizes.Count][];
        for (var i = 0; i < Registers.Length; i++)
        {
            Registers[i] = new uint[program.RegisterSizes[i] * lanes];
        }

        Dead = new ulong[Words];
        Helpers = new ulong[Words];
    }

    public ShaderProgram Program { get; }

    public int Lanes { get; }

    public int Words { get; }

    public uint[][] Registers { get; }

    public ShaderRoot[] Roots { get; private set; }

    public ShaderBudget Budget { get; private set; }

    /// <summary>The lanes that do not run the current statement (they left a loop, a switch or a function).</summary>
    public ulong[] Dead { get; }

    /// <summary>The helper lanes (fragment shaders): they compute the derivatives but have no side effect.</summary>
    public ulong[] Helpers { get; }

    /// <summary>The textures and the samplers, indexed as the bindings of the program.</summary>
    public ShaderResource?[] Resources { get; set; } = [];

    /// <summary>The lanes are fragments in quads of 2×2 (lane 4q + i is the pixel (i % 2, i / 2) of the quad q): the derivatives are their differences.</summary>
    public bool IsQuad { get; set; }

    /// <summary>
    /// The number of invocations of a subgroup (https://gpuweb.github.io/gpuweb/wgsl/#subgroup): the lane L is the invocation
    /// L % size of the subgroup L / size. A multiple of 4, so that a subgroup holds whole quads.
    /// </summary>
    public int SubgroupSize { get; set; } = DefaultSubgroupSize;

    /// <summary>The size of the subgroups of the software backend.</summary>
    public const int DefaultSubgroupSize = 32;

    public ShaderControlFrame? Control { get; set; }

    public ShaderFunctionFrame? Function { get; set; }

    /// <summary>Prepares an execution released by a previous command for another one: the registers keep their values.</summary>
    public void Reset(ShaderRoot[] roots, ShaderBudget budget)
    {
        // The statements reserved and not run return to the budget: the other commands of the command buffer can run them
        Budget.Release(_reservedSteps);
        Roots = roots;
        Budget = budget;
        _reservedSteps = 0;
        Resources = [];
        IsQuad = false;
        SubgroupSize = DefaultSubgroupSize;
        Control = null;
        Function = null;
        Array.Clear(Dead);
        Array.Clear(Helpers);
    }

    /// <summary>The lanes of a mask that run the current statement.</summary>
    public ulong[] Alive(ulong[] mask) => ShaderMask.AndNot(mask, Dead);

    /// <summary>The statements that the execution reserved from <see cref="Budget"/> and did not run yet.</summary>
    private long _reservedSteps;

    /// <summary>
    /// Counts the statements run by the lanes of a mask. The execution reserves the statements from the budget by chunks: the
    /// batches of a command run in parallel, and a shared counter per statement is contended.
    /// </summary>
    public void Step(ulong[] mask) => Charge(ShaderMask.Count(mask));

    /// <summary>Counts work that is not a statement (e.g. a copy of many components, the setup of a workgroup) as a number of statements.</summary>
    public void Charge(long count)
    {
        if (count > _reservedSteps)
        {
            _reservedSteps += Budget.Reserve(count - _reservedSteps);
        }

        _reservedSteps -= count;
    }

    /// <summary>The number of components of a value that a statement copies without counting them.</summary>
    private const int UncountedComponents = 16;

    /// <summary>
    /// Counts the copy of a value of many components (an array, a structure) by the lanes of a mask: one statement per
    /// component, so that copying large values in a loop is bounded by the budget as the statements are.
    /// </summary>
    public void ChargeComponents(ulong[] mask, int componentCount)
    {
        if (componentCount > UncountedComponents)
        {
            Charge((long)ShaderMask.Count(mask) * componentCount);
        }
    }

    // ---- Memory accesses

    /// <summary>Loads a value of a type from the memory a pointer register points to.</summary>
    public void Load(uint[] pointer, ShaderTypeLayout layout, uint[] destination, ulong[] mask)
    {
        ChargeComponents(mask, layout.ComponentCount);
        var lanes = Lanes;
        foreach (var lane in ShaderMask.Lanes(mask))
        {
            var root = Roots[pointer[lane]];
            var offset = pointer[lanes + lane];
            for (var c = 0; c < layout.ComponentCount; c++)
            {
                var kind = layout.Kinds[c];
                var address = offset == uint.MaxValue ? -1 : root.GetAddress(lane, offset + (uint)layout.Offsets[c], ShaderTypeLayout.GetByteSize(kind));
                destination[(c * lanes) + lane] = address < 0 ? 0 : ShaderTypeLayout.Read(root.Data.AsSpan(address), kind);
            }
        }
    }

    /// <summary>Stores a value of a type to the memory a pointer register points to (the helper lanes do not write the buffers).</summary>
    public void Store(uint[] pointer, ShaderTypeLayout layout, uint[] value, int valueComponentOffset, ulong[] mask)
    {
        ChargeComponents(mask, layout.ComponentCount);
        var lanes = Lanes;
        foreach (var lane in ShaderMask.Lanes(mask))
        {
            var root = Roots[pointer[lane]];
            if (!root.IsWritable || (root.LaneStride == 0 && ShaderMask.Contains(Helpers, lane)))
                continue;

            var offset = pointer[lanes + lane];
            if (offset == uint.MaxValue)
                continue;

            for (var c = 0; c < layout.ComponentCount; c++)
            {
                var kind = layout.Kinds[c];
                var address = root.GetAddress(lane, offset + (uint)layout.Offsets[c], ShaderTypeLayout.GetByteSize(kind));
                if (address >= 0)
                {
                    ShaderTypeLayout.Write(root.Data.AsSpan(address), kind, value[((valueComponentOffset + c) * lanes) + lane]);
                }
            }
        }
    }
}

/// <summary>The number of shader statements a command can still run (shared by the batches of the command).</summary>
internal sealed class ShaderBudget(long remaining)
{
    /// <summary>The number of statements an execution reserves at once, when the budget has them.</summary>
    private const long Chunk = 65536;

    private long _remaining = remaining;

    /// <summary>
    /// Reserves at least <paramref name="needed"/> statements (up to <see cref="Chunk"/> when the budget has them) and returns
    /// their number, or throws when the budget has fewer than <paramref name="needed"/> statements left.
    /// </summary>
    public long Reserve(long needed)
    {
        while (true)
        {
            var current = Volatile.Read(ref _remaining);
            if (current < needed)
                throw new ShaderBudgetExceededException("The shader ran too many statements (the device is lost, as a GPU watchdog would do).");

            var reserved = Math.Min(Math.Max(needed, Chunk), current);
            if (Interlocked.CompareExchange(ref _remaining, current - reserved, current) == current)
                return reserved;
        }
    }

    /// <summary>Returns statements reserved by <see cref="Reserve"/> that were not run.</summary>
    public void Release(long unused)
    {
        if (unused > 0)
        {
            Interlocked.Add(ref _remaining, unused);
        }
    }
}
