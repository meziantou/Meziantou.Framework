using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>A leaf uniform of the default uniform block (a basic type, a sampler, or an array of one) and its addresses in the stages.</summary>
internal sealed class GlslUniformInfo
{
    public required string Name { get; init; }

    /// <summary>The type of an element.</summary>
    public required GlslType Type { get; init; }

    /// <summary>The length of an array, or 0.</summary>
    public int ArrayLength { get; init; }

    public int VertexAddress { get; set; } = -1;

    public int FragmentAddress { get; set; } = -1;
}

/// <summary>The compiled code and the memory of one stage of a program.</summary>
internal sealed class GlslStageProgram
{
    private readonly GlslCompiledFunction _main;
    private readonly GlslExec? _globalInitializer;
    private readonly (int Start, int Count)[] _clearRanges;
    private readonly List<(int Binding, (int Offset, int Address, bool IsBool)[] Slots)> _blockCopies = [];

    private GlslStageProgram(GlslTranslationUnit unit, GlslMachine machine, GlslCodeGenerator generator, GlslCompiledFunction main, GlslExec? globalInitializer, (int Start, int Count)[] clearRanges)
    {
        Unit = unit;
        Machine = machine;
        Generator = generator;
        _main = main;
        _globalInitializer = globalInitializer;
        _clearRanges = clearRanges;
    }

    public GlslTranslationUnit Unit { get; }

    public GlslMachine Machine { get; }

    public GlslCodeGenerator Generator { get; }

    public static GlslStageProgram Create(GlslTranslationUnit unit)
    {
        var machine = new GlslMachine();
        var generator = new GlslCodeGenerator(machine);
        var clear = new List<(int Start, int Count)>();
        foreach (var builtIn in unit.BuiltIns.Values)
        {
            var address = generator.GetAddress(builtIn);
            if (!builtIn.IsReadOnly)
                clear.Add((address, builtIn.Type.SlotCount));
        }

        foreach (var block in unit.Blocks)
        {
            if (block.Instance is { } instance)
            {
                var address = generator.GetAddress(instance);
                var fieldOffset = 0;
                foreach (var member in block.Members)
                {
                    generator.SetAddress(member, address + fieldOffset);
                    fieldOffset += member.Type.SlotCount;
                }
            }
            else
            {
                foreach (var member in block.Members)
                    generator.GetAddress(member);
            }
        }

        foreach (var global in unit.Globals)
        {
            var address = generator.GetAddress(global);
            if (global.Storage is GlslStorage.None or GlslStorage.VertexOutput or GlslStorage.FragmentOutput)
                clear.Add((address, global.Type.SlotCount));
        }

        GlslExec? initializer = null;
        var initializers = new List<GlslExec>();
        foreach (var declaration in unit.GlobalDeclarations)
        {
            if (generator.CompileDeclaration(declaration, zeroUninitialized: false) is { } exec)
                initializers.Add(exec);
        }

        if (initializers.Count > 0)
        {
            var array = initializers.ToArray();
            initializer = () =>
            {
                foreach (var exec in array)
                {
                    var flow = exec();
                    if (flow != GlslFlow.Normal)
                        return flow;
                }

                return GlslFlow.Normal;
            };
        }

        var main = generator.CompileEntryPoint(unit.Main!);
        machine.Memory = generator.CreateMemory();
        if (unit.BuiltIns.TryGetValue("gl_DepthRange", out var depthRange))
        {
            var address = generator.GetAddress(depthRange);
            machine.Memory[address] = 0f;
            machine.Memory[address + 1] = 1f;
            machine.Memory[address + 2] = 1f;
        }

        return new GlslStageProgram(unit, machine, generator, main, initializer, [.. clear]);
    }

    public int GetAddress(GlslVariable variable) => Generator.GetAddress(variable);

    public void AddBlockCopy(int binding, (int Offset, int Address, bool IsBool)[] slots) => _blockCopies.Add((binding, slots));

    /// <summary>
    /// Prepares an invocation: resets the state, clears the outputs and the globals, copies the uniform blocks. The invocation
    /// may run <paramref name="loopBudget"/> loop iterations.
    /// </summary>
    public void Prepare(IGlslEnvironment environment, int[] bindings, int loopBudget)
    {
        var machine = Machine;
        var m = machine.Memory;
        machine.Halted = false;
        machine.Discarded = false;
        machine.Aborted = false;
        machine.Budget = loopBudget;
        machine.Environment = environment;
        foreach (var (start, count) in _clearRanges)
            Array.Clear(m, start, count);

        foreach (var (binding, slots) in _blockCopies)
        {
            var bindingPoint = binding < bindings.Length ? bindings[binding] : 0;
            var data = environment.GetUniformBlockData(bindingPoint);
            foreach (var (offset, address, isBool) in slots)
            {
                var value = offset >= 0 && offset + 4 <= data.Length ? BinaryPrimitives.ReadInt32LittleEndian(data[offset..]) : 0;
                m[address] = isBool ? GlslBits.B(value != 0) : GlslBits.F(value);
            }
        }
    }

    /// <summary>Runs the shader: the inputs are already in the memory (after <see cref="Prepare"/>).</summary>
    public void Execute()
    {
        var machine = Machine;
        if (_globalInitializer is not null && _globalInitializer() != GlslFlow.Normal)
            return;

        if (!machine.Halted)
            _main.Body();
    }

}

/// <summary>A linked program: the interface (attributes, uniforms, blocks, varyings, outputs) and the interpreter of both stages.</summary>
internal sealed class GlslProgram
{
    private static readonly GlslFragmentOutput FailedFragment = new() { Discarded = true };

    private readonly GlslStageProgram? _vertex;
    private readonly GlslStageProgram? _fragment;
    private readonly Dictionary<string, GlslUniformInfo> _uniformsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attributeLocations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _fragDataLocations = new(StringComparer.Ordinal);
    private readonly bool[] _varyingIsFlat = [];
    private readonly GlslFragmentOutput _fragmentOutput = new();
    private long _drawBudget = DefaultDrawBudget;

    internal GlslProgram(string infoLog)
    {
        Success = false;
        InfoLog = infoLog;
    }

    internal GlslProgram(GlslLinkResult result)
    {
        Success = true;
        InfoLog = result.InfoLog;
        _vertex = result.Vertex;
        _fragment = result.Fragment;
        ActiveAttributes = result.Attributes;
        ActiveUniforms = result.ActiveUniforms;
        UniformBlocks = result.Blocks;
        UniformBlockBindings = new int[result.Blocks.Count];
        TransformFeedbackVaryingCandidates = result.TransformFeedbackCandidates;
        FragmentOutputs = result.FragmentOutputs;
        VaryingComponentCount = result.VaryingComponentCount;
        _varyingIsFlat = result.VaryingIsFlat;
        WritesFragDepth = result.FragDepthAddress >= 0;
        BroadcastsFragColor = result.BroadcastsFragColor;
        UsesFragColor = result.UsesFragColor;
        UsesFragData = result.UsesFragData;
        Attributes = result.AttributeSlots;
        VertexOutputs = result.VertexOutputSlots;
        FragmentInputs = result.FragmentInputSlots;
        FragmentOutputSlots = result.FragmentOutputSlots;
        FragDepthAddress = result.FragDepthAddress;
        ColorCount = result.ColorCount;
        foreach (var uniform in result.Uniforms)
            _uniformsByName[uniform.Name] = uniform;

        foreach (var attribute in ActiveAttributes)
            _attributeLocations[attribute.Name] = attribute.Location;

        foreach (var output in FragmentOutputs)
        {
            if (output.Name is not ("gl_FragColor" or "gl_FragData"))
                _fragDataLocations[output.Name] = output.Location;
        }

        _fragmentOutput.Colors = new Vector4[ColorCount];
        _fragmentOutput.Written = new bool[ColorCount];
        foreach (var output in FragmentOutputSlots)
        {
            for (var i = 0; i < output.ArraySize && output.Location + i < ColorCount; i++)
                _fragmentOutput.Written[output.Location + i] = true;
        }
    }

    /// <summary>
    /// The work that the invocations of a draw call may do together: each invocation and each loop iteration costs 1. Every
    /// invocation also has its own budget of <see cref="GlslMachine.LoopBudget"/> iterations; this one bounds the time of a
    /// draw call that runs many invocations, as the watchdog of the GPU process of Chromium and the timeout detection of
    /// the GPU drivers do.
    /// </summary>
    public const long DefaultDrawBudget = 1_000_000_000;

    public bool Success { get; }

    public string InfoLog { get; }

    public IReadOnlyList<GlslActiveVariable> ActiveAttributes { get; } = [];

    public IReadOnlyList<GlslActiveUniform> ActiveUniforms { get; } = [];

    public IReadOnlyList<GlslUniformBlock> UniformBlocks { get; } = [];

    /// <summary>The binding point of each uniform block (<c>uniformBlockBinding</c>).</summary>
    public int[] UniformBlockBindings { get; } = [];

    public IReadOnlyList<GlslActiveVariable> TransformFeedbackVaryingCandidates { get; } = [];

    public IReadOnlyList<GlslFragmentOutputInfo> FragmentOutputs { get; } = [];

    /// <summary>The number of components of <see cref="GlslVertexOutput.Varyings"/>.</summary>
    public int VaryingComponentCount { get; }

    /// <summary>For each varying component, whether it is not interpolated (flat and integer varyings: the value of the provoking vertex).</summary>
    public ReadOnlySpan<bool> VaryingIsFlat => _varyingIsFlat;

    public bool WritesFragDepth { get; }

    /// <summary>Whether gl_FragColor is broadcast to all the draw buffers (ES 1.00 with GL_EXT_draw_buffers enabled).</summary>
    public bool BroadcastsFragColor { get; }

    public bool UsesFragColor { get; }

    public bool UsesFragData { get; }

    internal (int Address, GlslType Type, int Location)[] Attributes { get; } = [];

    internal (int Address, int Count, int Offset)[] VertexOutputs { get; } = [];

    internal (int Address, int Count, int Offset)[] FragmentInputs { get; } = [];

    internal (int Address, int Components, int Location, int ArraySize, bool IsInteger)[] FragmentOutputSlots { get; } = [];

    internal int FragDepthAddress { get; } = -1;

    internal int ColorCount { get; }

    public int GetAttributeLocation(string name) => _attributeLocations.TryGetValue(name, out var location) ? location : -1;

    public int GetFragDataLocation(string name) => _fragDataLocations.TryGetValue(name, out var location) ? location : -1;

    public int GetUniformBlockIndex(string name)
    {
        for (var i = 0; i < UniformBlocks.Count; i++)
        {
            if (UniformBlocks[i].Name == name)
                return i;
        }

        // "Block" names the first element of an array of blocks
        for (var i = 0; i < UniformBlocks.Count; i++)
        {
            if (UniformBlocks[i].Name == name + "[0]")
                return i;
        }

        return -1;
    }

    /// <summary>Gets the location of an active uniform: <c>a</c>, <c>a[3]</c>, <c>s.f</c>, <c>s[1].f</c>; null otherwise.</summary>
    public GlslUniformLocation? GetUniformLocation(string name)
    {
        if (_uniformsByName.TryGetValue(name, out var uniform))
            return new GlslUniformLocation(uniform, 0);

        if (!name.EndsWith("]", StringComparison.Ordinal))
            return null;

        var open = name.LastIndexOf("[", StringComparison.Ordinal);
        if (open <= 0)
            return null;

        var digits = name.AsSpan(open + 1, name.Length - open - 2);
        if (digits.Length == 0 || digits.Length > 9 || (digits.Length > 1 && digits[0] == '0'))
            return null;

        foreach (var c in digits)
        {
            if (!char.IsAsciiDigit(c))
                return null;
        }

        var index = int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
        if (!_uniformsByName.TryGetValue(name[..open], out uniform) || uniform.ArrayLength == 0 || index >= uniform.ArrayLength)
            return null;

        return new GlslUniformLocation(uniform, index);
    }

    private delegate float Converter<T>(T value, GlslBaseType target);

    private void SetUniformCore<T>(GlslUniformLocation location, ReadOnlySpan<T> values, Converter<T> convert)
    {
        var uniform = location.Uniform;
        var slots = uniform.Type.SlotCount;
        if (slots == 0)
            return;

        var count = Math.Min(values.Length / slots, location.RemainingArrayElements);
        var baseType = uniform.Type.BaseType;
        foreach (var (stage, address) in new[] { (_vertex, uniform.VertexAddress), (_fragment, uniform.FragmentAddress) })
        {
            if (stage is null || address < 0)
                continue;

            var m = stage.Machine.Memory;
            var start = address + (location.Element * slots);
            for (var i = 0; i < count * slots; i++)
                m[start + i] = convert(values[i], baseType);
        }
    }

    public void SetUniform(GlslUniformLocation location, ReadOnlySpan<float> values) => SetUniformCore(location, values, static (value, type) => type switch
    {
        GlslBaseType.Float => value,
        GlslBaseType.UInt => GlslBits.F(value < 0 ? 0u : (uint)value),
        GlslBaseType.Bool => GlslBits.B(value != 0),
        _ => GlslBits.F((int)value),
    });

    public void SetUniform(GlslUniformLocation location, ReadOnlySpan<int> values) => SetUniformCore(location, values, static (value, type) => type switch
    {
        GlslBaseType.Float => value,
        GlslBaseType.Bool => GlslBits.B(value != 0),
        _ => GlslBits.F(value),
    });

    public void SetUniform(GlslUniformLocation location, ReadOnlySpan<uint> values) => SetUniformCore(location, values, static (value, type) => type switch
    {
        GlslBaseType.Float => value,
        GlslBaseType.Bool => GlslBits.B(value != 0),
        _ => GlslBits.F(value),
    });

    /// <summary>Gets the value of one element of a uniform: float[], int[] (int and samplers), uint[] or bool[].</summary>
    public Array GetUniformValue(GlslUniformLocation location)
    {
        var uniform = location.Uniform;
        var slots = uniform.Type.SlotCount;
        var (stage, address) = uniform.VertexAddress >= 0 ? (_vertex, uniform.VertexAddress) : (_fragment, uniform.FragmentAddress);
        var m = stage?.Machine.Memory;
        var start = address + (location.Element * slots);
        float Read(int i) => m is null || address < 0 ? 0f : m[start + i];

        switch (uniform.Type.BaseType)
        {
            case GlslBaseType.Float:
                {
                    var result = new float[slots];
                    for (var i = 0; i < slots; i++)
                        result[i] = Read(i);

                    return result;
                }

            case GlslBaseType.UInt:
                {
                    var result = new uint[slots];
                    for (var i = 0; i < slots; i++)
                        result[i] = GlslBits.U(Read(i));

                    return result;
                }

            case GlslBaseType.Bool:
                {
                    var result = new bool[slots];
                    for (var i = 0; i < slots; i++)
                        result[i] = GlslBits.IsTrue(Read(i));

                    return result;
                }

            default:
                {
                    var result = new int[slots];
                    for (var i = 0; i < slots; i++)
                        result[i] = GlslBits.I(Read(i));

                    return result;
                }
        }
    }

    /// <summary>Sets <c>gl_DepthRange</c>.</summary>
    public void SetDepthRange(float near, float far)
    {
        foreach (var stage in new[] { _vertex, _fragment })
        {
            if (stage is null || !stage.Unit.BuiltIns.TryGetValue("gl_DepthRange", out var variable))
                continue;

            var address = stage.GetAddress(variable);
            var m = stage.Machine.Memory;
            m[address] = near;
            m[address + 1] = far;
            m[address + 2] = far - near;
        }
    }

    /// <summary>
    /// Starts a draw call: its invocations share <paramref name="budget"/> (see <see cref="DefaultDrawBudget"/>), and the
    /// invocation that exceeds it throws <see cref="GlslDrawBudgetExceededException"/>.
    /// </summary>
    public void BeginDraw(long budget) => _drawBudget = budget;

    /// <summary>Charges work of the draw call that runs no shader (e.g. an instance whose primitives are discarded) to its budget.</summary>
    public void ChargeDraw(long work)
    {
        _drawBudget -= work;
        if (_drawBudget < 0)
            throw new GlslDrawBudgetExceededException();
    }

    private int GetInvocationLoopBudget() => (int)Math.Clamp(_drawBudget - 1, 0, GlslMachine.LoopBudget);

    /// <summary>Charges an invocation and its loop iterations to the budget of the draw call.</summary>
    private void ChargeInvocation(GlslMachine machine, int loopBudget)
    {
        _drawBudget -= 1L + loopBudget - machine.Budget;
        if (_drawBudget < 0)
            throw new GlslDrawBudgetExceededException();
    }

    /// <summary>Runs the vertex shader for one vertex. The attributes are indexed by location (missing ones are (0, 0, 0, 1)).</summary>
    public GlslVertexOutput RunVertex(ReadOnlySpan<GlslAttributeValue> attributesByLocation, int vertexId, int instanceId, IGlslEnvironment environment)
    {
        var output = new GlslVertexOutput { Varyings = new float[VaryingComponentCount] };
        if (_vertex is null)
            return output;

        var stage = _vertex;
        var m = stage.Machine.Memory;
        var loopBudget = GetInvocationLoopBudget();
        stage.Prepare(environment, UniformBlockBindings, loopBudget);
        foreach (var (address, type, location) in Attributes)
        {
            var columns = type.IsMatrix ? type.Columns : 1;
            var rows = type.Rows;
            for (var column = 0; column < columns; column++)
            {
                var index = location + column;
                var value = index < attributesByLocation.Length ? attributesByLocation[index] : new GlslAttributeValue(GlslScalarKind.Float, 0, 0, 0, 1, 0, 0, 0, 1);
                for (var row = 0; row < rows; row++)
                    m[address + (column * rows) + row] = ConvertAttribute(value, row, type.BaseType);
            }
        }

        if (stage.Unit.BuiltIns.TryGetValue("gl_VertexID", out var vertexIdVariable))
            m[stage.GetAddress(vertexIdVariable)] = GlslBits.F(vertexId);

        if (stage.Unit.BuiltIns.TryGetValue("gl_InstanceID", out var instanceIdVariable))
            m[stage.GetAddress(instanceIdVariable)] = GlslBits.F(instanceId);

        stage.Execute();
        ChargeInvocation(stage.Machine, loopBudget);
        if (stage.Machine.Aborted)
            return output;

        var position = stage.GetAddress(stage.Unit.BuiltIns["gl_Position"]);
        output.Position = new Vector4(m[position], m[position + 1], m[position + 2], m[position + 3]);
        output.PointSize = m[stage.GetAddress(stage.Unit.BuiltIns["gl_PointSize"])];
        foreach (var (address, count, offset) in VertexOutputs)
            Array.Copy(m, address, output.Varyings, offset, count);

        return output;
    }

    private static float ConvertAttribute(GlslAttributeValue value, int component, GlslBaseType type)
    {
        var f = component switch
        {
            0 => value.X,
            1 => value.Y,
            2 => value.Z,
            _ => value.W,
        };

        var i = component switch
        {
            0 => value.IX,
            1 => value.IY,
            2 => value.IZ,
            _ => value.IW,
        };

        return (value.Kind, type) switch
        {
            (GlslScalarKind.Float, GlslBaseType.Float) => f,
            (GlslScalarKind.Float, GlslBaseType.UInt) => GlslBits.F(f < 0 ? 0u : (uint)f),
            (GlslScalarKind.Float, _) => GlslBits.F((int)f),
            (GlslScalarKind.Int, GlslBaseType.Float) => i,
            (GlslScalarKind.UInt, GlslBaseType.Float) => (uint)i,
            _ => GlslBits.F(i),
        };
    }

    /// <summary>
    /// Runs the fragment shader for one fragment. <paramref name="interpolatedVaryings"/> has <see cref="VaryingComponentCount"/> components.
    /// The returned object is reused by the next call: copy what is needed before running the shader again.
    /// </summary>
    public GlslFragmentOutput RunFragment(ReadOnlySpan<float> interpolatedVaryings, in GlslFragmentInput input, IGlslEnvironment environment)
    {
        if (_fragment is null)
            return FailedFragment;

        var stage = _fragment;
        var m = stage.Machine.Memory;
        var loopBudget = GetInvocationLoopBudget();
        stage.Prepare(environment, UniformBlockBindings, loopBudget);
        var builtIns = stage.Unit.BuiltIns;
        if (builtIns.TryGetValue("gl_FragCoord", out var fragCoord))
        {
            var address = stage.GetAddress(fragCoord);
            m[address] = input.FragCoord.X;
            m[address + 1] = input.FragCoord.Y;
            m[address + 2] = input.FragCoord.Z;
            m[address + 3] = input.FragCoord.W;
        }

        if (builtIns.TryGetValue("gl_FrontFacing", out var frontFacing))
            m[stage.GetAddress(frontFacing)] = GlslBits.B(input.FrontFacing);

        if (builtIns.TryGetValue("gl_PointCoord", out var pointCoord))
        {
            var address = stage.GetAddress(pointCoord);
            m[address] = input.PointCoord.X;
            m[address + 1] = input.PointCoord.Y;
        }

        foreach (var (address, count, offset) in FragmentInputs)
        {
            for (var i = 0; i < count; i++)
                m[address + i] = offset >= 0 && offset + i < interpolatedVaryings.Length ? interpolatedVaryings[offset + i] : 0f;
        }

        if (FragDepthAddress >= 0)
            m[FragDepthAddress] = input.FragCoord.Z;

        stage.Execute();
        ChargeInvocation(stage.Machine, loopBudget);
        return CollectFragmentOutput(stage);
    }

    private GlslFragmentOutput CollectFragmentOutput(GlslStageProgram stage)
    {
        var output = _fragmentOutput;
        var machine = stage.Machine;
        output.Discarded = machine.Discarded || machine.Aborted;
        output.FragDepth = null;
        if (output.Discarded)
            return output;

        var m = machine.Memory;
        foreach (var (address, components, location, arraySize, isInteger) in FragmentOutputSlots)
        {
            for (var element = 0; element < arraySize && location + element < output.Colors.Length; element++)
            {
                var start = address + (element * components);
                var w = components > 3 ? m[start + 3] : isInteger ? GlslBits.F(1) : 1f;
                output.Colors[location + element] = new Vector4(m[start], components > 1 ? m[start + 1] : 0f, components > 2 ? m[start + 2] : 0f, w);
            }
        }

        if (FragDepthAddress >= 0)
            output.FragDepth = m[FragDepthAddress];

        return output;
    }
}

/// <summary>The exception thrown when the invocations of a draw call do more work than the budget of the draw call (see <see cref="GlslProgram.DefaultDrawBudget"/>).</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal signal of the interpreter")]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "The draw call catches it and loses the context")]
internal sealed class GlslDrawBudgetExceededException() : Exception("The draw call ran longer than its budget.");
