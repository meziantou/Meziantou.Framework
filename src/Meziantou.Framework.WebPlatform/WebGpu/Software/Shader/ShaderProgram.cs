#pragma warning disable MA0048 // File name must match type name: the compiled shaders
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>A compiled statement: it runs for the lanes of the mask.</summary>
internal delegate void ShaderStatement(ShaderExecution execution, ulong[] mask);

/// <summary>
/// A compiled expression: the register that holds its value, and the code that computes it (null for the constants and the
/// values of the <c>let</c> declarations and of the parameters, computed elsewhere).
/// </summary>
internal sealed record ShaderValue(int Register, WgslType Type, ShaderStatement? Evaluate)
{
    public void Run(ShaderExecution execution, ulong[] mask) => Evaluate?.Invoke(execution, mask);
}

/// <summary>An input or an output of an entry point, and the register components that hold it.</summary>
internal sealed record ShaderInterfaceVariable(WgslIoVariable Variable, int Register, int ComponentOffset);

/// <summary>A resource of the bind groups used by a shader: a buffer bound to a memory root, or a texture or a sampler.</summary>
internal sealed record ShaderBinding(WgslVariableDeclaration Variable, int Root);

/// <summary>
/// A shader compiled for the interpreter: an entry point, with the values of the overrides of its pipeline. The program is
/// immutable: each batch of lanes runs it with its own <see cref="ShaderExecution"/>.
/// </summary>
internal sealed class ShaderProgram
{
    /// <summary>The root of the private and function variables.</summary>
    public const int LaneRoot = 0;

    /// <summary>The root of the workgroup variables.</summary>
    public const int WorkgroupRoot = 1;

    /// <summary>The root of the immediate data.</summary>
    public const int ImmediateRoot = 2;

    /// <summary>The first root of the buffers bound to the shader.</summary>
    public const int FirstBindingRoot = 3;

    public List<int> RegisterSizes { get; } = [];

    /// <summary>The registers that hold constants: they are initialized when an execution is created.</summary>
    public List<(int Register, uint[] Components)> Constants { get; } = [];

    public List<ShaderBinding> Bindings { get; } = [];

    public List<ShaderInterfaceVariable> Inputs { get; } = [];

    public List<ShaderInterfaceVariable> Outputs { get; } = [];

    /// <summary>
    /// The maximum size of the memory of a lane: the private variables and the variables of every function that the entry point
    /// calls, each at its own offset. Each batch of lanes allocates this memory for each of its lanes, so a larger program
    /// loses the device instead of allocating gigabytes. It fits the private variables and the variables of 3 functions that
    /// use all the function address space they can declare.
    /// </summary>
    public const int MaxLaneMemorySize = 4 * WgslChecker.MaxFunctionVariableBytes;

    /// <summary>
    /// The maximum number of components of a value (a register of each lane): the largest value a const-expression can build
    /// fits. A larger value (e.g. a large array of a buffer loaded at once) loses the device instead of allocating gigabytes.
    /// </summary>
    public const int MaxValueComponents = WgslChecker.MaxConstructedConstComponents;

    /// <summary>The maximum number of components of the values (the registers) of a lane: each batch of lanes allocates them for each of its lanes.</summary>
    public const int MaxRegisterComponents = 4 * MaxValueComponents;

    private long _registerComponents;

    /// <summary>Loses the device when a value has more than <see cref="MaxValueComponents"/> components.</summary>
    public static void CheckValueSize(int componentCount)
    {
        if (componentCount > MaxValueComponents)
            throw new GpuBackendDeviceLostException($"A value of the shader has more than {MaxValueComponents} components.");
    }

    /// <summary>The size of the memory of a lane (the private and function variables).</summary>
    public int LaneMemorySize { get; set; }

    public int WorkgroupMemorySize { get; set; }

    /// <summary>The register of the result of the entry point, or -1.</summary>
    public int ResultRegister { get; set; } = -1;

    public ShaderStatement Body { get; set; } = static (_, _) => { };

    /// <summary>Initializes the private variables.</summary>
    public ShaderStatement Initialize { get; set; } = static (_, _) => { };

    public required WgslFunctionDeclaration EntryPoint { get; init; }

    public int AddRegister(int componentCount)
    {
        CheckValueSize(componentCount);
        _registerComponents += Math.Max(1, componentCount);
        if (_registerComponents > MaxRegisterComponents)
            throw new GpuBackendDeviceLostException($"The values of the shader have more than {MaxRegisterComponents} components per invocation.");

        RegisterSizes.Add(Math.Max(1, componentCount));
        return RegisterSizes.Count - 1;
    }

    /// <summary>Whether the shader has a <c>discard</c> statement.</summary>
    public bool UsesDiscard { get; set; }

    /// <summary>Whether the shader calls a subgroup function: its results depend on the invocations that run with a lane.</summary>
    public bool UsesSubgroups { get; set; }

    /// <summary>Whether the shader uses a storage buffer or a storage texture that it can write.</summary>
    public bool HasWritableBindings => Bindings.Exists(static binding => binding.Variable switch
    {
        { AddressSpace: WgslAddressSpace.Storage } variable => variable.AccessMode != WgslAccessMode.Read,
        { StoreType: WgslTextureType { Kind: WgslTextureKind.Storage } texture } => texture.Access != WgslAccessMode.Read,
        _ => false,
    });

    /// <summary>The number of masks that the statements use.</summary>
    public int MaskCount { get; private set; }

    /// <summary>The loops (true) and the switches (false).</summary>
    public List<bool> ControlFrames { get; } = [];

    /// <summary>Allocates a mask of lanes for a statement or an expression; returns its number.</summary>
    public int AddMask() => MaskCount++;

    /// <summary>Allocates the state of a loop or a switch; returns its number.</summary>
    public int AddControlFrame(bool isLoop)
    {
        ControlFrames.Add(isLoop);
        return ControlFrames.Count - 1;
    }

    /// <summary>The mask of the lanes that returned from the entry point.</summary>
    public int ReturnedMask { get; set; }

    /// <summary>The executions released by the commands, reused by the next ones (a draw allocates the registers of the whole program).</summary>
    private readonly List<ShaderExecution> _releasedExecutions = [];

    private const int MaxReleasedExecutions = 16;

    /// <summary>
    /// Creates the state of a batch of lanes: the registers, and the memory of the lanes. The execution reuses one that a
    /// previous command released: the statements write a register before they read it, and the constants do not change.
    /// </summary>
    public ShaderExecution CreateExecution(int lanes, ShaderRoot[] roots, ShaderBudget budget)
    {
        lock (_releasedExecutions)
        {
            var index = _releasedExecutions.FindLastIndex(execution => execution.Lanes == lanes);
            if (index >= 0)
            {
                var released = _releasedExecutions[index];
                _releasedExecutions.RemoveAt(index);
                released.Reset(roots, budget);
                return released;
            }
        }

        var execution = new ShaderExecution(this, lanes, roots, budget);
        foreach (var (register, components) in Constants)
        {
            var values = execution.Registers[register];
            for (var c = 0; c < components.Length; c++)
            {
                Array.Fill(values, components[c], c * lanes, lanes);
            }
        }

        return execution;
    }

    /// <summary>Releases an execution at the end of a command, so that the next commands reuse its registers.</summary>
    public void ReleaseExecution(ShaderExecution execution)
    {
        // The roots and the resources reference the buffers and the textures of the command: they are not kept alive
        execution.Reset([], execution.Budget);
        lock (_releasedExecutions)
        {
            if (_releasedExecutions.Count < MaxReleasedExecutions)
            {
                _releasedExecutions.Add(execution);
            }
        }
    }

    /// <summary>Runs the entry point for the lanes of a mask: the inputs are in their registers.</summary>
    public void Run(ShaderExecution execution, ulong[] mask)
    {
        Initialize(execution, mask);
        execution.Returned = execution.Masks[ReturnedMask];
        Array.Clear(execution.Returned);
        Body(execution, mask);
        Array.Clear(execution.Dead);
    }
}

/// <summary>A compiled function: its body, the registers of its parameters and of its result.</summary>
internal sealed class ShaderFunction
{
    public required int[] ParameterRegisters { get; init; }

    public int ResultRegister { get; init; } = -1;

    /// <summary>The mask of the lanes that returned from the function.</summary>
    public required int ReturnedMask { get; init; }

    public ShaderStatement Body { get; set; } = static (_, _) => { };
}

/// <summary>
/// Compiles a checked WGSL entry point to closures that run the lanes of a batch in lockstep (SIMT): the control flow
/// is handled with masks of lanes, the values are in registers, and the variables in memories addressed by pointers
/// (a register of 2 components: the memory root and the byte offset).
/// </summary>
internal sealed partial class ShaderCompiler
{
    private readonly ShaderProgram _program;
    private readonly WgslOverrideValues _overrides;
    private readonly Dictionary<WgslValueDeclaration, int> _values = [];
    private readonly Dictionary<WgslVariableDeclaration, (int Root, int Offset)> _variables = [];
    private readonly Dictionary<WgslFunctionDeclaration, ShaderFunction> _functions = [];
    private readonly Dictionary<WgslType, ShaderTypeLayout> _layouts = [];
    private readonly Dictionary<WgslCompositeConst, ShaderValue> _constants = [];
    private readonly Dictionary<(WgslCompositeConst Value, WgslType Type), WgslConst> _convertedConstants = [];
    private ShaderFunction? _currentFunction;

    /// <summary>
    /// The number of nested statements and expressions between two checks of the stack of the running shader: the closures
    /// recurse as deep as the syntax tree, and most shaders are too shallow to need a check.
    /// </summary>
    private const int StackCheckInterval = 32;

    /// <summary>The number of statements and expressions of the current function that contain the one being compiled.</summary>
    private int _nesting;

    /// <summary>
    /// The work that counts as a statement of the budget: the one of a statement such as <c>x += sin(y);</c>. A statement with a
    /// larger expression counts as several statements, so that the budget bounds the time and not the number of semicolons.
    /// </summary>
    private const int WorkPerStep = 8;

    // The work of each component of the results that cost much more than an operator
    private const int AtomicWork = 8;
    private const int EvaluationWork = 32;
    private const int TexelWork = 8;
    private const int SampleWork = 32;

    /// <summary>
    /// The work of an invocation that runs the statement being compiled, without the statements it contains: about 1 for each
    /// component read or written, 2 for each component computed by an operator.
    /// </summary>
    private long _work;

    private ShaderCompiler(WgslFunctionDeclaration entryPoint, WgslOverrideValues overrides)
    {
        _program = new ShaderProgram { EntryPoint = entryPoint };
        _overrides = overrides;
    }

    public static ShaderProgram Compile(WgslFunctionDeclaration entryPoint, WgslOverrideValues overrides)
    {
        var compiler = new ShaderCompiler(entryPoint, overrides);
        compiler.CompileEntryPoint(entryPoint);
        return compiler._program;
    }

    /// <summary>Allocates the register of the result of an expression, and counts the work of its evaluation.</summary>
    /// <param name="componentCount">The number of components of the result.</param>
    /// <param name="work">The work of each component.</param>
    private int AddResult(int componentCount, int work)
    {
        // The copies of the components of the large values are counted when they run (ShaderExecution.ChargeComponents)
        _work += (long)Math.Clamp(componentCount, 1, ShaderExecution.UncountedComponents) * work;
        return _program.AddRegister(componentCount);
    }

    /// <summary>
    /// Counts the work of the copies of many small values by an expression (the arguments of a call, the elements of an array):
    /// <see cref="ShaderExecution.ChargeComponents"/> does not count each of them when it runs.
    /// </summary>
    private void AddSmallCopies(IEnumerable<int> componentCounts)
    {
        var count = componentCounts.Where(static count => count <= ShaderExecution.UncountedComponents).Sum();
        _work += Math.Max(0, count - ShaderExecution.UncountedComponents);
    }

    /// <summary>The statements of the budget that <see cref="_work"/> counts as.</summary>
    private int GetSteps() => (int)Math.Clamp(_work / WorkPerStep, 1, int.MaxValue);

    private ShaderTypeLayout GetLayout(WgslType type)
    {
        if (!_layouts.TryGetValue(type, out var layout))
        {
            ShaderProgram.CheckValueSize(type.ComponentCount);
            layout = ShaderTypeLayout.Create(type);
            _layouts[type] = layout;
        }

        return layout;
    }

    private void CompileEntryPoint(WgslFunctionDeclaration entryPoint)
    {
        // The module-scope variables: the resources get a root, the private and workgroup variables an offset
        var initializers = new List<ShaderStatement>();
        var bindingRoot = ShaderProgram.FirstBindingRoot;
        foreach (var global in entryPoint.TransitiveUses.Globals.OfType<WgslVariableDeclaration>().OrderBy(static variable => variable.Offset))
        {
            var type = global.StoreType!;
            switch (global.AddressSpace)
            {
                case WgslAddressSpace.Uniform or WgslAddressSpace.Storage:
                    _program.Bindings.Add(new ShaderBinding(global, bindingRoot));
                    _variables[global] = (bindingRoot, 0);
                    bindingRoot++;
                    break;

                case WgslAddressSpace.Handle:
                    _program.Bindings.Add(new ShaderBinding(global, -1));
                    break;

                case WgslAddressSpace.Immediate:
                    _variables[global] = (ShaderProgram.ImmediateRoot, 0);
                    break;

                case WgslAddressSpace.Workgroup:
                    _variables[global] = (ShaderProgram.WorkgroupRoot, AllocateWorkgroup(type));
                    break;

                default:
                {
                    var offset = AllocateLane(type);
                    _variables[global] = (ShaderProgram.LaneRoot, offset);
                    initializers.Add(CompileVariableInitialization(global, ShaderProgram.LaneRoot, offset));
                    break;
                }
            }
        }

        var initialize = initializers.ToArray();
        var initializationSteps = _work / WorkPerStep;
        _program.Initialize = (execution, mask) =>
        {
            execution.Charge(ShaderMask.Count(mask) * initializationSteps);
            foreach (var initializer in initialize)
            {
                initializer(execution, mask);
            }
        };

        var function = CompileFunction(entryPoint);
        _program.Body = function.Body;
        _program.ResultRegister = function.ResultRegister;
        _program.ReturnedMask = function.ReturnedMask;
        foreach (var input in entryPoint.Inputs)
        {
            var register = function.ParameterRegisters[input.ParameterIndex];
            var offset = input.MemberIndex < 0 ? 0 : ((WgslStructType)entryPoint.Parameters[input.ParameterIndex].Type!).Members[input.MemberIndex].ComponentOffset;
            _program.Inputs.Add(new ShaderInterfaceVariable(input, register, offset));
        }

        foreach (var output in entryPoint.Outputs)
        {
            var offset = output.MemberIndex < 0 ? 0 : ((WgslStructType)entryPoint.ReturnType!).Members[output.MemberIndex].ComponentOffset;
            _program.Outputs.Add(new ShaderInterfaceVariable(output, function.ResultRegister, offset));
        }
    }

    private int AllocateLane(WgslType type)
    {
        var offset = WgslLayout.RoundUp(Math.Max(4, WgslLayout.AlignOf(type)), _program.LaneMemorySize);
        var end = (long)offset + WgslLayout.RoundUp(4, WgslLayout.SizeOf(type));
        if (end > ShaderProgram.MaxLaneMemorySize)
            throw new GpuBackendDeviceLostException($"The private and function variables of the shader use more than {ShaderProgram.MaxLaneMemorySize} bytes per invocation.");

        _program.LaneMemorySize = (int)end;
        return offset;
    }

    private int AllocateWorkgroup(WgslType type)
    {
        var offset = WgslLayout.RoundUp(Math.Max(4, WgslLayout.AlignOf(type)), _program.WorkgroupMemorySize);
        _program.WorkgroupMemorySize = offset + WgslLayout.RoundUp(4, GetWorkgroupVariableSize(type));
        return offset;
    }

    /// <summary>Stores the initializer of a variable, or its zero value.</summary>
    private ShaderStatement CompileVariableInitialization(WgslVariableDeclaration variable, int root, int offset)
    {
        var type = variable.StoreType!;
        var pointerType = new WgslPointerType(variable.AddressSpace, type, WgslAccessMode.ReadWrite);
        var pointer = AddConstant(pointerType, GetPointerComponents(pointerType, type, root, offset));
        var layout = GetLayout(type);
        var value = variable.Initializer is { } initializer ? CompileValue(initializer) : AddConstant(WgslConst.Zero(type));
        AddStoreWork(type);
        return (execution, mask) =>
        {
            value.Run(execution, mask);
            execution.Store(execution.Registers[pointer.Register], layout, execution.Registers[value.Register], 0, mask);
        };
    }

    /// <summary>Counts the work of a store in the statement being compiled.</summary>
    private void AddStoreWork(WgslType type) => _work += Math.Min(type.ComponentCount, ShaderExecution.UncountedComponents);

    private ShaderValue AddConstant(WgslType type, uint[] components)
    {
        var register = _program.AddRegister(components.Length);
        _program.Constants.Add((register, components));
        return new ShaderValue(register, type, null);
    }

    /// <summary>The register of a constant: the uses of a composite constant share it (the shaders do not write the registers of the constants).</summary>
    private ShaderValue AddConstant(WgslConst value)
    {
        if (value is not WgslCompositeConst composite)
            return AddConstant(value.Type, value.ToComponents());

        if (!_constants.TryGetValue(composite, out var constant))
        {
            constant = AddConstant(value.Type, value.ToComponents());
            _constants.Add(composite, constant);
        }

        return constant;
    }

    private ShaderFunction CompileFunction(WgslFunctionDeclaration declaration)
    {
        if (_functions.TryGetValue(declaration, out var compiled))
            return compiled;

        var parameters = new int[declaration.Parameters.Count];
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = declaration.Parameters[i];
            parameters[i] = _program.AddRegister(parameter.Type!.ComponentCount);
            _values[parameter] = parameters[i];
        }

        compiled = new ShaderFunction
        {
            ParameterRegisters = parameters,
            ReturnedMask = _program.AddMask(),
            ResultRegister = declaration.ReturnType is { } returnType ? _program.AddRegister(returnType.ComponentCount) : -1,
        };

        _functions[declaration] = compiled;
        var outer = _currentFunction;
        var outerNesting = _nesting;
        _currentFunction = compiled;
        _nesting = 0;

        // The length of a chain of function calls is not limited: each call checks the stack
        compiled.Body = GuardStack(CompileStatement(declaration.Body));
        _currentFunction = outer;
        _nesting = outerNesting;
        return compiled;
    }

    // ---- Stack of the running shader

    /// <summary>Enters a statement or an expression; returns whether its closure must check the stack.</summary>
    private bool EnterNesting()
    {
        _nesting++;
        return _nesting % StackCheckInterval == 0;
    }

    private void LeaveNesting() => _nesting--;

    /// <summary>Runs a closure on another stack when the stack of the current thread is nearly exhausted.</summary>
    private static ShaderStatement GuardStack(ShaderStatement statement) => (execution, mask) =>
    {
        if (StackGuard.HasSufficientStack)
        {
            statement(execution, mask);
        }
        else
        {
            RunOnNewStack(statement, execution, mask);
        }
    };

    private static void RunOnNewStack(ShaderStatement statement, ShaderExecution execution, ulong[] mask)
        => StackGuard.RunOnNewStack(() =>
        {
            statement(execution, mask);
            return true;
        });

    // ---- Statements

    private ShaderStatement CompileStatementOnNewStack(WgslStatement statement) => StackGuard.RunOnNewStack(() => CompileStatement(statement));

    private ShaderStatement CompileStatement(WgslStatement statement)
    {
        if (!StackGuard.HasSufficientStack)
            return CompileStatementOnNewStack(statement);

        var guardsStack = EnterNesting();
        var compiled = CompileStatementCore(statement);
        LeaveNesting();
        return guardsStack ? GuardStack(compiled) : compiled;
    }

    private ShaderStatement CompileStatementCore(WgslStatement statement) => statement switch
    {
        WgslCompoundStatement compound => CompileCompound(compound.Statements),
        WgslReturnStatement returnStatement => CompileReturn(returnStatement),
        WgslIfStatement ifStatement => CompileIf(ifStatement),
        WgslSwitchStatement switchStatement => CompileSwitch(switchStatement),
        WgslLoopStatement loop => CompileLoop(loop.Body, loop.Continuing, loop.BreakIf, condition: null),
        WgslForStatement forStatement => CompileFor(forStatement),
        WgslWhileStatement whileStatement => CompileLoop(whileStatement.Body, continuing: null, breakIf: null, whileStatement.Condition),
        WgslBreakStatement => static (execution, mask) =>
        {
            var frame = execution.Control!;
            ShaderMask.OrInPlace(frame.Break, mask);
            ShaderMask.OrInPlace(execution.Dead, mask);
        },
        WgslContinueStatement => static (execution, mask) =>
        {
            var frame = execution.Control!;
            while (!frame.IsLoop)
            {
                frame = frame.Parent!;
            }

            ShaderMask.OrInPlace(frame.Continue, mask);
            ShaderMask.OrInPlace(execution.Dead, mask);
        },

        // The invocation becomes a helper invocation (https://gpuweb.github.io/gpuweb/wgsl/#discard-statement)
        WgslDiscardStatement => CompileDiscard(),
        WgslCallStatement call => CompileValue(call.Call).Evaluate ?? (static (_, _) => { }),
        WgslDeclarationStatement declaration => CompileDeclaration(declaration.Declaration),
        WgslAssignmentStatement assignment => CompileAssignment(assignment),
        WgslIncrementStatement increment => CompileIncrement(increment),
        WgslConstAssertStatement => static (_, _) => { },
        _ => throw new InvalidOperationException($"Unknown statement {statement.GetType().Name}"),
    };

    private ShaderStatement CompileDiscard()
    {
        _program.UsesDiscard = true;
        return static (execution, mask) => ShaderMask.OrInPlace(execution.Helpers, mask);
    }

    private ShaderStatement CompileCompound(List<WgslStatement> statements)
    {
        // The statements of the block are counted when they run, and not in the statement that contains the block
        var outerWork = _work;
        var compiled = new (ShaderStatement Run, int Steps)[statements.Count];
        for (var i = 0; i < compiled.Length; i++)
        {
            _work = 0;
            var run = CompileStatement(statements[i]);
            compiled[i] = (run, GetSteps());
        }

        _work = outerWork;
        var aliveMask = _program.AddMask();
        return (execution, mask) =>
        {
            var alive = execution.Masks[aliveMask];
            foreach (var (statement, steps) in compiled)
            {
                if (!execution.TryGetAlive(mask, alive))
                    return;

                execution.Step(alive, steps);
                statement(execution, alive);
            }
        };
    }

    private ShaderStatement CompileReturn(WgslReturnStatement statement)
    {
        var function = _currentFunction!;
        if (statement.Value is not { } value)
        {
            return static (execution, mask) =>
            {
                ShaderMask.OrInPlace(execution.Returned, mask);
                ShaderMask.OrInPlace(execution.Dead, mask);
            };
        }

        var compiled = CompileValue(value);
        var result = function.ResultRegister;
        var count = WgslChecker.ValueType(value).ComponentCount;
        return (execution, mask) =>
        {
            compiled.Run(execution, mask);
            CopyComponents(execution, mask, compiled.Register, 0, result, 0, count);
            ShaderMask.OrInPlace(execution.Returned, mask);
            ShaderMask.OrInPlace(execution.Dead, mask);
        };
    }

    /// <summary>Copies components of a register to another register for the lanes of a mask.</summary>
    internal static void CopyComponents(ShaderExecution execution, ulong[] mask, int source, int sourceOffset, int destination, int destinationOffset, int count)
    {
        execution.ChargeComponents(mask, count);
        var lanes = execution.Lanes;
        var from = execution.Registers[source];
        var to = execution.Registers[destination];
        for (var c = 0; c < count; c++)
        {
            var sourceBase = (sourceOffset + c) * lanes;
            var destinationBase = (destinationOffset + c) * lanes;
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                to[destinationBase + lane] = from[sourceBase + lane];
            }
        }
    }

    private ShaderStatement CompileIf(WgslIfStatement statement)
    {
        var condition = CompileValue(statement.Condition);
        var then = CompileStatement(statement.Then);
        var otherwise = statement.Else is { } elseStatement ? CompileStatement(elseStatement) : null;
        var branch = _program.AddMask();
        return (execution, mask) =>
        {
            condition.Run(execution, mask);
            var register = execution.Registers[condition.Register];
            var branchMask = execution.Masks[branch];
            ShaderMask.Where(mask, register, value: true, branchMask);
            if (!ShaderMask.IsEmpty(branchMask))
            {
                then(execution, branchMask);
            }

            if (otherwise is not null)
            {
                ShaderMask.AndNot(mask, branchMask, branchMask);
                if (!ShaderMask.IsEmpty(branchMask))
                {
                    otherwise(execution, branchMask);
                }
            }
        };
    }

    private ShaderStatement CompileSwitch(WgslSwitchStatement statement)
    {
        var selector = CompileValue(statement.Selector);
        var clauses = statement.Clauses.ConvertAll(clause => (Values: clause.SelectorValues.Where(static value => value is not null).Select(static value => unchecked((uint)value!.Value)).ToArray(), clause.IsDefault, Body: CompileStatement(clause.Body))).ToArray();
        var frameIndex = _program.AddControlFrame(isLoop: false);
        var (remainingIndex, clauseIndex) = (_program.AddMask(), _program.AddMask());
        return (execution, mask) =>
        {
            selector.Run(execution, mask);
            var register = execution.Registers[selector.Register];
            var frame = execution.ControlFrames[frameIndex];
            frame.Enter(execution.Control);
            execution.Control = frame;
            var remaining = execution.Masks[remainingIndex];
            mask.CopyTo(remaining, 0);
            var clauseMask = execution.Masks[clauseIndex];
            var defaultIndex = -1;
            for (var i = 0; i < clauses.Length; i++)
            {
                var clause = clauses[i];
                if (clause.IsDefault)
                {
                    defaultIndex = i;
                }

                Array.Clear(clauseMask);
                foreach (var lane in ShaderMask.Lanes(remaining))
                {
                    if (Array.IndexOf(clause.Values, register[lane]) >= 0)
                    {
                        ShaderMask.Set(clauseMask, lane);
                    }
                }

                ShaderMask.AndNotInPlace(remaining, clauseMask);
                if (!ShaderMask.IsEmpty(clauseMask))
                {
                    clause.Body(execution, clauseMask);
                }
            }

            if (defaultIndex >= 0 && !ShaderMask.IsEmpty(remaining))
            {
                clauses[defaultIndex].Body(execution, remaining);
            }

            execution.Control = frame.Parent;
            ShaderMask.AndNotInPlace(execution.Dead, frame.Break);
        };
    }

    private ShaderStatement CompileFor(WgslForStatement statement)
    {
        var initializer = statement.Initializer is { } init ? CompileStatement(init) : null;
        var loop = CompileLoop(statement.Body, statement.Update is { } update ? new WgslCompoundStatement { Statements = { update } } : null, breakIf: null, statement.Condition);
        if (initializer is null)
            return loop;

        // The initializer is a declaration, an assignment or a call: all the lanes run the loop
        return (execution, mask) =>
        {
            initializer(execution, mask);
            loop(execution, mask);
        };
    }

    /// <summary>A loop: <c>loop</c>, <c>for</c> (with its update in the continuing block) or <c>while</c> (with a condition checked before the body).</summary>
    private ShaderStatement CompileLoop(WgslCompoundStatement body, WgslCompoundStatement? continuing, WgslExpression? breakIf, WgslExpression? condition)
    {
        var compiledBody = CompileStatement(body);
        var compiledContinuing = continuing is not null ? CompileStatement(continuing) : null;

        // The conditions are counted by each iteration
        var outerWork = _work;
        _work = 0;
        var compiledBreakIf = breakIf is not null ? CompileValue(breakIf) : null;
        var compiledCondition = condition is not null ? CompileValue(condition) : null;
        var iterationSteps = GetSteps();
        _work = outerWork;
        var frameIndex = _program.AddControlFrame(isLoop: true);
        var (runningIndex, exitIndex) = (_program.AddMask(), _program.AddMask());
        return (execution, mask) =>
        {
            var frame = execution.ControlFrames[frameIndex];
            frame.Enter(execution.Control);
            execution.Control = frame;
            var running = execution.Masks[runningIndex];
            var exit = execution.Masks[exitIndex];
            mask.CopyTo(running, 0);
            while (execution.TryGetAlive(running, running))
            {
                execution.Step(running, iterationSteps);
                if (compiledCondition is not null)
                {
                    compiledCondition.Run(execution, running);
                    ShaderMask.Where(running, execution.Registers[compiledCondition.Register], value: false, exit);
                    ShaderMask.OrInPlace(frame.Break, exit);
                    ShaderMask.OrInPlace(execution.Dead, exit);
                    ShaderMask.AndNotInPlace(running, exit);
                    if (ShaderMask.IsEmpty(running))
                        break;
                }

                compiledBody(execution, running);

                // The lanes that continued run the continuing block
                ShaderMask.AndNotInPlace(execution.Dead, frame.Continue);
                Array.Clear(frame.Continue);
                if (compiledContinuing is not null && execution.TryGetAlive(running, running))
                {
                    compiledContinuing(execution, running);
                }

                if (compiledBreakIf is not null && execution.TryGetAlive(running, running))
                {
                    compiledBreakIf.Run(execution, running);
                    ShaderMask.Where(running, execution.Registers[compiledBreakIf.Register], value: true, exit);
                    ShaderMask.OrInPlace(frame.Break, exit);
                    ShaderMask.OrInPlace(execution.Dead, exit);
                }
            }

            execution.Control = frame.Parent;
            ShaderMask.AndNotInPlace(execution.Dead, frame.Break);
        };
    }

    private ShaderStatement CompileDeclaration(WgslDeclaration declaration)
    {
        switch (declaration)
        {
            case WgslVariableDeclaration variable:
            {
                var offset = AllocateLane(variable.StoreType!);
                _variables[variable] = (ShaderProgram.LaneRoot, offset);
                return CompileVariableInitialization(variable, ShaderProgram.LaneRoot, offset);
            }

            case WgslValueDeclaration { Kind: WgslValueKind.Let, Initializer: { } initializer } let:
            {
                var value = CompileValue(initializer);
                _values[let] = value.Register;
                return value.Evaluate ?? (static (_, _) => { });
            }

            default:
                return static (_, _) => { };
        }
    }

    private ShaderStatement CompileAssignment(WgslAssignmentStatement statement)
    {
        if (statement.Target is null)
            return CompileValue(statement.Value).Evaluate ?? (static (_, _) => { });

        if (statement.Target.Type is WgslSwizzleViewType)
            return CompileSwizzleAssignment(statement);

        var reference = (WgslReferenceType)statement.Target.Type!;
        var pointer = CompileReference(statement.Target);
        var layout = GetLayout(reference.StoreType);
        ShaderValue value;
        if (statement.Operator is { } op)
        {
            // The memory view is evaluated once: the load uses the pointer computed by the assignment
            var current = Load(pointer with { Evaluate = null }, reference.StoreType);
            var operand = CompileValue(statement.Value);
            value = CompileBinary(WgslPartialEvaluation.GetCompoundOperator(op), current, operand, reference.StoreType, shortCircuit: false);
        }
        else
        {
            value = CompileValue(statement.Value);
        }

        AddStoreWork(reference.StoreType);
        return (execution, mask) =>
        {
            pointer.Run(execution, mask);
            value.Run(execution, mask);
            execution.Store(execution.Registers[pointer.Register], layout, execution.Registers[value.Register], 0, mask);
        };
    }

    /// <summary>
    /// A swizzle assignment (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-assignment-section): the pointer is evaluated, then the
    /// value, then the vector is read and written with the components of the view replaced.
    /// </summary>
    private ShaderStatement CompileSwizzleAssignment(WgslAssignmentStatement statement)
    {
        var target = statement.Target!;
        var view = (WgslSwizzleViewType)target.Type!;
        var components = WgslChecker.GetSwizzleViewComponents(target);
        var pointer = CompileSwizzleViewPointer(target);
        var evaluated = pointer with { Evaluate = null };
        ShaderValue value;
        if (statement.Operator is { } op)
        {
            var current = CompileSelect(Load(evaluated, view.Vector), view.ValueType, components);
            var operand = CompileValue(statement.Value);
            value = CompileBinary(WgslPartialEvaluation.GetCompoundOperator(op), current, operand, view.ValueType, shortCircuit: false);
        }
        else
        {
            value = CompileValue(statement.Value);
        }

        var vector = Load(evaluated, view.Vector);
        var layout = GetLayout(view.Vector);
        AddStoreWork(view.Vector);
        return (execution, mask) =>
        {
            pointer.Run(execution, mask);
            value.Run(execution, mask);
            vector.Run(execution, mask);
            for (var i = 0; i < components.Length; i++)
            {
                CopyComponents(execution, mask, value.Register, i, vector.Register, components[i], 1);
            }

            execution.Store(execution.Registers[pointer.Register], layout, execution.Registers[vector.Register], 0, mask);
        };
    }

    private ShaderStatement CompileIncrement(WgslIncrementStatement statement)
    {
        var reference = (WgslReferenceType)statement.Target.Type!;
        var pointer = CompileReference(statement.Target);
        var current = Load(pointer with { Evaluate = null }, reference.StoreType);
        var one = AddConstant(WgslScalarConst.CreateInt((WgslScalarType)reference.StoreType, 1));
        var value = CompileBinary(statement.Increment ? WgslBinaryOperator.Add : WgslBinaryOperator.Subtract, current, one, reference.StoreType, shortCircuit: false);
        var layout = GetLayout(reference.StoreType);
        AddStoreWork(reference.StoreType);
        return (execution, mask) =>
        {
            pointer.Run(execution, mask);
            value.Run(execution, mask);
            execution.Store(execution.Registers[pointer.Register], layout, execution.Registers[value.Register], 0, mask);
        };
    }
}
