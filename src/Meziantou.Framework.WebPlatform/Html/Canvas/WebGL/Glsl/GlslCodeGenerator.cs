namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>A compiled expression: <see cref="Eval"/> (null when there is nothing to compute) stores the value at <see cref="Address"/>.</summary>
internal readonly record struct GlslValue(Action? Eval, int Address, GlslType Type);

/// <summary>A compiled l-value: the slots at <see cref="Base"/> plus the dynamic offset, through the swizzle components.</summary>
internal sealed class GlslLValue
{
    public required GlslType Type { get; init; }

    public int Base { get; init; }

    /// <summary>Computes the dynamic part of the address (it evaluates the index expressions), or null.</summary>
    public Func<int>? Offset { get; init; }

    /// <summary>The slots of a swizzle (relative to the address), or null for consecutive slots.</summary>
    public int[]? Components { get; init; }
}

/// <summary>A user function compiled for one stage: the addresses of its parameters and of its result, and its body.</summary>
internal sealed class GlslCompiledFunction
{
    public required int[] ParameterAddresses { get; init; }

    public required int ReturnAddress { get; init; }

    /// <summary>The cost of a call, without the loops and the functions that the body runs (see <see cref="GlslProgram.DefaultDrawBudget"/>).</summary>
    public int Cost { get; set; } = 1;

    public GlslExec Body { get; set; } = static () => GlslFlow.Normal;
}

/// <summary>
/// Compiles the checked tree of a shader to closures. Every variable and temporary has a fixed address in the memory of the
/// <see cref="GlslMachine"/> (the functions cannot be recursive), so an invocation does not allocate.
/// </summary>
internal sealed partial class GlslCodeGenerator
{
    /// <summary>The work of one unit of the budget of a draw call: small loops and functions cost 1.</summary>
    private const int WorkPerUnit = 8;

    /// <summary>
    /// The least work of the code that may not run (a branch, the statements after a <c>return</c>) for its cost to be charged when it
    /// runs: the cost of less work is a part of the cost of the code around it, whether it runs or not.
    /// </summary>
    private const int MinConditionalWork = 32;

    private readonly GlslMachine _machine;
    private readonly List<(int Address, float[] Values)> _constants = [];
    private readonly Dictionary<GlslVariable, int> _addresses = [];
    private readonly Dictionary<GlslFunction, GlslCompiledFunction> _functions = [];
    private readonly List<(GlslFunction Function, GlslCompiledFunction Compiled)> _pendingBodies = [];
    private GlslCompiledFunction? _currentFunction;
    private int _size;
    private int _zeroAddress = -1;
    private int _oneAddress = -1;
    private long _work;

    // The number of jump statements compiled so far: a statement that contains one may not continue to the next statement
    private int _jumpCount;

    public GlslCodeGenerator(GlslMachine machine)
    {
        _machine = machine;
    }

    public int MemorySize => _size;

    /// <summary>Allocates slots in the memory.</summary>
    public int Allocate(int slots)
    {
        var address = _size;
        _size += Math.Max(slots, 0);
        if (_size > GlslParser.MaxMemorySlots)
            throw new GlslCompileException("The program uses too much memory");

        return address;
    }

    /// <summary>Creates the initial memory: the constants at their addresses.</summary>
    public float[] CreateMemory()
    {
        var memory = new float[_size];
        foreach (var (address, values) in _constants)
            values.AsSpan().CopyTo(memory.AsSpan(address));

        return memory;
    }

    public int AddConstant(float[] values)
    {
        var address = Allocate(values.Length);
        _constants.Add((address, values));
        return address;
    }

    private int ZeroAddress => _zeroAddress >= 0 ? _zeroAddress : _zeroAddress = AddConstant([0f]);

    private int OneAddress => _oneAddress >= 0 ? _oneAddress : _oneAddress = AddConstant([1f]);

    /// <summary>Gets (or allocates) the address of a variable.</summary>
    public int GetAddress(GlslVariable variable)
    {
        if (_addresses.TryGetValue(variable, out var address))
            return address;

        address = variable.ConstantValue is not null ? AddConstant(variable.ConstantValue) : Allocate(variable.Type.SlotCount);
        _addresses.Add(variable, address);
        return address;
    }

    public bool TryGetAddress(GlslVariable variable, out int address) => _addresses.TryGetValue(variable, out address);

    /// <summary>Sets the address of a variable (the members of a uniform block with an instance name).</summary>
    public void SetAddress(GlslVariable variable, int address) => _addresses[variable] = address;

    /// <summary>Gets the compiled form of a function (its body is compiled by <see cref="CompilePendingFunctions"/>).</summary>
    private GlslCompiledFunction GetFunction(GlslFunction function)
    {
        if (_functions.TryGetValue(function, out var compiled))
            return compiled;

        var parameters = new int[function.Parameters.Count];
        for (var i = 0; i < parameters.Length; i++)
            parameters[i] = GetAddress(function.Parameters[i]);

        compiled = new GlslCompiledFunction { ParameterAddresses = parameters, ReturnAddress = Allocate(function.ReturnType.SlotCount) };
        _functions.Add(function, compiled);
        _pendingBodies.Add((function, compiled));
        return compiled;
    }

    /// <summary>Compiles the entry point of a shader.</summary>
    public GlslCompiledFunction CompileEntryPoint(GlslFunction main)
    {
        var compiled = GetFunction(main);
        CompilePendingFunctions();
        return compiled;
    }

    private void CompilePendingFunctions()
    {
        while (_pendingBodies.Count > 0)
        {
            var (function, compiled) = _pendingBodies[^1];
            _pendingBodies.RemoveAt(_pendingBodies.Count - 1);
            var previous = _currentFunction;
            var previousWork = _work;
            _currentFunction = compiled;
            _work = 0;
            compiled.Body = CompileStatement(function.Body) ?? (static () => GlslFlow.Normal);
            compiled.Cost = GetCost(_work);
            _currentFunction = previous;
            _work = previousWork;
        }
    }

    // The cost of the code. The invocations charge the cost of the code they run to the budget of the draw call: the code
    // generator sums the work of the expressions, about the number of scalar operations, for each function and each loop body

    /// <summary>Gets the cost of an amount of work in units of the budget of a draw call.</summary>
    public static int GetCost(long work) => (int)Math.Min(1 + (work / WorkPerUnit), int.MaxValue);

    /// <summary>
    /// Ends the compilation of two pieces of code of which only one runs, and sets the work to the one of the code around them.
    /// Returns what each one must charge when it runs, in units of the budget of a draw call.
    /// </summary>
    private (int First, int Second) EndBranches(long outerWork, long firstWork, long secondWork)
    {
        // (the pieces that charge nothing are a part of the code around them: the largest one)
        var first = GetConditionalCost(firstWork);
        var second = GetConditionalCost(secondWork);
        _work = outerWork + Math.Max(first == 0 ? firstWork : 0, second == 0 ? secondWork : 0);
        return (first, second);

        static int GetConditionalCost(long work) => work < MinConditionalWork ? 0 : (int)Math.Min(work / WorkPerUnit, int.MaxValue);
    }

    /// <summary>The work of the code compiled so far outside the functions (the initializers of the globals).</summary>
    public long Work => _work;

    /// <summary>The work of an operation on each slot of a value.</summary>
    private static long GetOperationWork(GlslType type) => 1 + (type.SlotCount / 4);

    /// <summary>The work of the copy of a value.</summary>
    public static long GetCopyWork(long slots) => 1 + (slots / 32);

    /// <summary>The work of an expression, without its operands.</summary>
    private static long GetWork(GlslExpression expression)
    {
        switch (expression)
        {
            case GlslVariableExpression or GlslFieldExpression or GlslSequenceExpression:
                return 0;
            case GlslAssignmentExpression assignment:
                return GetCopyWork(assignment.Type.SlotCount) + (assignment.Operator == GlslOperator.Assign ? 0 : GetOperationWork(assignment.Type));
            case GlslBinaryExpression { Operator: GlslOperator.Equal or GlslOperator.NotEqual } equality:
                return GetOperationWork(equality.Left.Type);
            case GlslBinaryExpression { Operator: GlslOperator.Multiply } product when product.Left.Type.IsMatrix || product.Right.Type.IsMatrix:
                return 1 + ((long)product.Left.Type.SlotCount * product.Right.Type.SlotCount / 16);
            case GlslConditionalExpression or GlslIndexExpression:
                return GetCopyWork(expression.Type.SlotCount);
            case GlslConstructorExpression { Type: { IsArray: true } or { Struct: not null } } constructor:
                return GetCopyWork(constructor.Type.SlotCount) + (constructor.Arguments.Length / 4);
            case GlslCallExpression call:
                var work = 2 + GetCopyWork(call.Type.SlotCount);
                foreach (var parameter in call.Function.Parameters)
                    work += 2 * GetCopyWork(parameter.Type.SlotCount);

                return work;
            case GlslBuiltinCallExpression { Builtin.Texture: not GlslTextureFlags.None } lookup:
                return lookup.Builtin.Texture.HasFlag(GlslTextureFlags.Sample) ? 32 : 4;
            case GlslBuiltinCallExpression builtin:
                var slots = builtin.Type.SlotCount;
                foreach (var argument in builtin.Arguments)
                    slots += argument.Type.SlotCount;

                return 1 + (slots / 2);
            default:
                return GetOperationWork(expression.Type);
        }
    }

    private static Action? Combine(Action? first, Action? second)
    {
        if (first is null)
            return second;

        if (second is null)
            return first;

        return () =>
        {
            first();
            second();
        };
    }

    /// <summary>Combines actions into one that runs them in order in a loop, so that the call depth does not grow with their count.</summary>
    private static Action? CombineAll(List<Action> actions)
    {
        if (actions.Count == 0)
            return null;

        if (actions.Count == 1)
            return actions[0];

        var array = actions.ToArray();
        return () =>
        {
            foreach (var action in array)
            {
                action();
            }
        };
    }

    /// <summary>Copies a value (the slots of an expression) to an address.</summary>
    private Action CopyTo(GlslValue value, int destination)
    {
        var machine = _machine;
        var source = value.Address;
        var count = value.Type.SlotCount;
        var eval = value.Eval;
        if (count == 1)
        {
            return () =>
            {
                eval?.Invoke();
                var m = machine.Memory;
                m[destination] = m[source];
            };
        }

        return () =>
        {
            eval?.Invoke();
            var m = machine.Memory;
            Array.Copy(m, source, m, destination, count);
        };
    }

    // Expressions

    public GlslValue Compile(GlslExpression expression)
    {
        if (expression.Constant is not null)
            return new GlslValue(null, AddConstant(expression.Constant), expression.Type);

        _work += GetWork(expression);
        return expression switch
        {
            GlslVariableExpression variable => new GlslValue(null, GetAddress(variable.Variable), expression.Type),
            GlslBinaryExpression binary => CompileBinary(binary),
            GlslUnaryExpression unary => CompileUnary(unary),
            GlslAssignmentExpression assignment => CompileAssignment(assignment),
            GlslConditionalExpression conditional => CompileConditional(conditional),
            GlslSequenceExpression sequence => CompileSequence(sequence),
            GlslIndexExpression index => CompileIndex(index),
            GlslFieldExpression field => CompileField(field),
            GlslSwizzleExpression swizzle => CompileSwizzle(swizzle),
            GlslConstructorExpression constructor => CompileConstructor(constructor),
            GlslCallExpression call => CompileCall(call),
            GlslBuiltinCallExpression builtin => CompileBuiltin(builtin),
            _ => throw new InvalidOperationException("Unknown expression " + expression.GetType().Name),
        };
    }

    private GlslValue CompileSequence(GlslSequenceExpression sequence)
    {
        var left = Compile(sequence.Left);
        var right = Compile(sequence.Right);
        return new GlslValue(Combine(left.Eval, right.Eval), right.Address, sequence.Type);
    }

    private GlslValue CompileField(GlslFieldExpression field)
    {
        var value = Compile(field.Base);
        var offset = field.Base.Type.Struct!.Fields[field.FieldIndex].SlotOffset;
        return new GlslValue(value.Eval, value.Address + offset, field.Type);
    }

    private GlslValue CompileSwizzle(GlslSwizzleExpression swizzle)
    {
        var value = Compile(swizzle.Base);
        var components = swizzle.Components;
        var consecutive = true;
        for (var i = 1; i < components.Length; i++)
            consecutive &= components[i] == components[0] + i;

        if (consecutive)
            return new GlslValue(value.Eval, value.Address + components[0], swizzle.Type);

        var machine = _machine;
        var destination = Allocate(components.Length);
        var source = value.Address;
        var eval = value.Eval;
        return new GlslValue(() =>
        {
            eval?.Invoke();
            var m = machine.Memory;
            for (var i = 0; i < components.Length; i++)
                m[destination + i] = m[source + components[i]];
        }, destination, swizzle.Type);
    }

    private static int ClampIndex(float value, bool unsigned, int length)
    {
        var index = GlslBits.I(value);
        if (unsigned)
            return (uint)index >= (uint)length ? length - 1 : index;

        return index < 0 ? 0 : index >= length ? length - 1 : index;
    }

    private static int GetLength(GlslType type) => type.IsArray ? type.ArrayLength : type.IsMatrix ? type.Columns : type.Rows;

    private GlslValue CompileIndex(GlslIndexExpression index)
    {
        var value = Compile(index.Base);
        var stride = index.Type.SlotCount;
        if (index.Index.Constant is not null)
        {
            var element = GlslBits.I(index.Index.Constant[0]);
            return new GlslValue(value.Eval, value.Address + (element * stride), index.Type);
        }

        var indexValue = Compile(index.Index);
        var machine = _machine;
        var destination = Allocate(stride);
        var source = value.Address;
        var indexAddress = indexValue.Address;
        var length = GetLength(index.Base.Type);
        var unsigned = index.Index.Type.BaseType == GlslBaseType.UInt;
        var eval = Combine(value.Eval, indexValue.Eval);
        if (stride == 1)
        {
            return new GlslValue(() =>
            {
                eval?.Invoke();
                var m = machine.Memory;
                m[destination] = m[source + ClampIndex(m[indexAddress], unsigned, length)];
            }, destination, index.Type);
        }

        return new GlslValue(() =>
        {
            eval?.Invoke();
            var m = machine.Memory;
            Array.Copy(m, source + (ClampIndex(m[indexAddress], unsigned, length) * stride), m, destination, stride);
        }, destination, index.Type);
    }

    private GlslValue CompileConditional(GlslConditionalExpression conditional)
    {
        var condition = Compile(conditional.Condition);
        var outerWork = _work;
        _work = 0;
        var whenTrue = Compile(conditional.WhenTrue);
        var trueWork = _work;
        _work = 0;
        var whenFalse = Compile(conditional.WhenFalse);
        var (trueCost, falseCost) = EndBranches(outerWork, trueWork, _work);
        var machine = _machine;
        var count = conditional.Type.SlotCount;
        var destination = Allocate(count);
        var conditionEval = condition.Eval;
        var conditionAddress = condition.Address;
        var trueEval = whenTrue.Eval;
        var trueAddress = whenTrue.Address;
        var falseEval = whenFalse.Eval;
        var falseAddress = whenFalse.Address;
        return new GlslValue(() =>
        {
            conditionEval?.Invoke();
            var m = machine.Memory;
            if (GlslBits.IsTrue(m[conditionAddress]))
            {
                machine.DrawBudget.Charge(trueCost);
                trueEval?.Invoke();
                m = machine.Memory;
                Array.Copy(m, trueAddress, m, destination, count);
            }
            else
            {
                machine.DrawBudget.Charge(falseCost);
                falseEval?.Invoke();
                m = machine.Memory;
                Array.Copy(m, falseAddress, m, destination, count);
            }
        }, destination, conditional.Type);
    }

    // L-values

    private GlslLValue CompileLValue(GlslExpression expression)
    {
        switch (expression)
        {
            case GlslVariableExpression variable:
                return new GlslLValue { Type = expression.Type, Base = GetAddress(variable.Variable) };

            case GlslFieldExpression field:
                {
                    var target = CompileLValue(field.Base);
                    var offset = field.Base.Type.Struct!.Fields[field.FieldIndex].SlotOffset;
                    return new GlslLValue { Type = expression.Type, Base = target.Base + offset, Offset = target.Offset };
                }

            case GlslSwizzleExpression swizzle:
                {
                    var target = CompileLValue(swizzle.Base);
                    var components = target.Components is null ? swizzle.Components : swizzle.Components.Select(c => target.Components[c]).ToArray();
                    return new GlslLValue { Type = expression.Type, Base = target.Base, Offset = target.Offset, Components = components };
                }

            case GlslIndexExpression index:
                {
                    var target = CompileLValue(index.Base);
                    var stride = index.Type.SlotCount;
                    if (index.Index.Constant is not null)
                    {
                        var element = GlslBits.I(index.Index.Constant[0]);
                        if (target.Components is not null)
                            return new GlslLValue { Type = expression.Type, Base = target.Base, Offset = target.Offset, Components = [target.Components[element]] };

                        return new GlslLValue { Type = expression.Type, Base = target.Base + (element * stride), Offset = target.Offset };
                    }

                    var indexValue = Compile(index.Index);
                    var machine = _machine;
                    var length = GetLength(index.Base.Type);
                    var unsigned = index.Index.Type.BaseType == GlslBaseType.UInt;
                    var eval = indexValue.Eval;
                    var indexAddress = indexValue.Address;
                    var previous = target.Offset;
                    var components = target.Components;
                    Func<int> offset = components is not null
                        ? () =>
                        {
                            var baseOffset = previous?.Invoke() ?? 0;
                            eval?.Invoke();
                            return baseOffset + components[ClampIndex(machine.Memory[indexAddress], unsigned, length)];
                        }
                    : () =>
                        {
                            var baseOffset = previous?.Invoke() ?? 0;
                            eval?.Invoke();
                            return baseOffset + (ClampIndex(machine.Memory[indexAddress], unsigned, length) * stride);
                        };

                    return new GlslLValue { Type = expression.Type, Base = target.Base, Offset = offset };
                }

            default:
                throw new InvalidOperationException("Not an l-value");
        }
    }

    private static void Load(float[] m, GlslLValue target, int offset, int destination, int count)
    {
        var components = target.Components;
        if (components is null)
        {
            Array.Copy(m, target.Base + offset, m, destination, count);
            return;
        }

        for (var i = 0; i < components.Length; i++)
            m[destination + i] = m[target.Base + offset + components[i]];
    }

    private static void Store(float[] m, GlslLValue target, int offset, int source, int count)
    {
        var components = target.Components;
        if (components is null)
        {
            Array.Copy(m, source, m, target.Base + offset, count);
            return;
        }

        for (var i = 0; i < components.Length; i++)
            m[target.Base + offset + components[i]] = m[source + i];
    }

    private GlslValue CompileAssignment(GlslAssignmentExpression assignment)
    {
        var target = CompileLValue(assignment.Target);
        var value = Compile(assignment.Value);
        var machine = _machine;
        var count = assignment.Type.SlotCount;
        var eval = value.Eval;
        var source = value.Address;
        var targetOffset = target.Offset;
        if (assignment.Operator == GlslOperator.Assign)
        {
            if (targetOffset is null && target.Components is null)
            {
                var destination = target.Base;
                if (count == 1)
                {
                    return new GlslValue(() =>
                    {
                        eval?.Invoke();
                        var m = machine.Memory;
                        m[destination] = m[source];
                    }, destination, assignment.Type);
                }

                return new GlslValue(() =>
                {
                    eval?.Invoke();
                    var m = machine.Memory;
                    Array.Copy(m, source, m, destination, count);
                }, destination, assignment.Type);
            }

            // The index expressions of the target are evaluated before the value (GLSL ES 3.00, 5.8)
            return new GlslValue(() =>
            {
                var offset = targetOffset?.Invoke() ?? 0;
                eval?.Invoke();
                Store(machine.Memory, target, offset, source, count);
            }, source, assignment.Type);
        }

        // Compound assignment: load the target, apply the operator, store the result
        var current = Allocate(count);
        var operation = CompileBinaryOperation(assignment.Operator, new GlslValue(null, current, assignment.Target.Type), new GlslValue(null, source, assignment.Value.Type), assignment.Type);
        var apply = operation.Eval!;
        var result = operation.Address;
        return new GlslValue(() =>
        {
            var offset = targetOffset?.Invoke() ?? 0;
            eval?.Invoke();
            Load(machine.Memory, target, offset, current, count);
            apply();
            Store(machine.Memory, target, offset, result, count);
        }, result, assignment.Type);
    }

    private GlslValue CompileUnary(GlslUnaryExpression unary)
    {
        var type = unary.Type;
        var count = type.SlotCount;
        var machine = _machine;
        switch (unary.Operator)
        {
            case GlslOperator.Plus:
                return Compile(unary.Operand);
            case GlslOperator.Negate:
            case GlslOperator.LogicalNot:
            case GlslOperator.BitwiseNot:
                {
                    var operand = Compile(unary.Operand);
                    var eval = operand.Eval;
                    var source = operand.Address;
                    var destination = Allocate(count);
                    if (unary.Operator == GlslOperator.LogicalNot)
                    {
                        return new GlslValue(() =>
                        {
                            eval?.Invoke();
                            var m = machine.Memory;
                            m[destination] = GlslBits.B(!GlslBits.IsTrue(m[source]));
                        }, destination, type);
                    }

                    if (unary.Operator == GlslOperator.BitwiseNot)
                    {
                        return new GlslValue(() =>
                        {
                            eval?.Invoke();
                            var m = machine.Memory;
                            for (var i = 0; i < count; i++)
                                m[destination + i] = GlslBits.F(~GlslBits.I(m[source + i]));
                        }, destination, type);
                    }

                    if (type.BaseType == GlslBaseType.Float)
                    {
                        return new GlslValue(() =>
                        {
                            eval?.Invoke();
                            var m = machine.Memory;
                            for (var i = 0; i < count; i++)
                                m[destination + i] = -m[source + i];
                        }, destination, type);
                    }

                    return new GlslValue(() =>
                    {
                        eval?.Invoke();
                        var m = machine.Memory;
                        for (var i = 0; i < count; i++)
                            m[destination + i] = GlslBits.F(unchecked(-GlslBits.I(m[source + i])));
                    }, destination, type);
                }

            default:
                {
                    var target = CompileLValue(unary.Operand);
                    var targetOffset = target.Offset;
                    var current = Allocate(count);
                    var updated = Allocate(count);
                    var isFloat = type.BaseType == GlslBaseType.Float;
                    var delta = unary.Operator is GlslOperator.PreIncrement or GlslOperator.PostIncrement ? 1 : -1;
                    var isPost = unary.Operator is GlslOperator.PostIncrement or GlslOperator.PostDecrement;
                    return new GlslValue(() =>
                    {
                        var offset = targetOffset?.Invoke() ?? 0;
                        var m = machine.Memory;
                        Load(m, target, offset, current, count);
                        for (var i = 0; i < count; i++)
                            m[updated + i] = isFloat ? m[current + i] + delta : GlslBits.F(unchecked(GlslBits.I(m[current + i]) + delta));

                        Store(m, target, offset, updated, count);
                    }, isPost ? current : updated, type);
                }
        }
    }

    private GlslValue CompileBinary(GlslBinaryExpression binary)
    {
        if (binary.Operator is GlslOperator.LogicalAnd or GlslOperator.LogicalOr)
        {
            var left = Compile(binary.Left);
            var outerWork = _work;
            _work = 0;
            var right = Compile(binary.Right);
            var (rightCost, _) = EndBranches(outerWork, _work, 0);
            var machine = _machine;
            var destination = Allocate(1);
            var leftEval = left.Eval;
            var leftAddress = left.Address;
            var rightEval = right.Eval;
            var rightAddress = right.Address;
            var isAnd = binary.Operator == GlslOperator.LogicalAnd;
            return new GlslValue(() =>
            {
                leftEval?.Invoke();
                var m = machine.Memory;
                var value = GlslBits.IsTrue(m[leftAddress]);
                if (value == isAnd)
                {
                    machine.DrawBudget.Charge(rightCost);
                    rightEval?.Invoke();
                    m = machine.Memory;
                    value = GlslBits.IsTrue(m[rightAddress]);
                }

                m[destination] = GlslBits.B(value);
            }, destination, binary.Type);
        }

        var leftValue = Compile(binary.Left);
        var rightValue = Compile(binary.Right);
        var operation = CompileBinaryOperation(binary.Operator, new GlslValue(null, leftValue.Address, binary.Left.Type), new GlslValue(null, rightValue.Address, binary.Right.Type), binary.Type);
        var pre = Combine(leftValue.Eval, rightValue.Eval);
        return new GlslValue(Combine(pre, operation.Eval), operation.Address, binary.Type);
    }

    private Action Emit<TOperation>(int left, int leftStride, int right, int rightStride, int destination, int count)
        where TOperation : struct, IGlslBinaryOperation
    {
        var machine = _machine;
        if (count == 1)
        {
            return () =>
            {
                var m = machine.Memory;
                m[destination] = TOperation.Apply(m[left], m[right]);
            };
        }

        return () =>
        {
            var m = machine.Memory;
            for (var i = 0; i < count; i++)
                m[destination + i] = TOperation.Apply(m[left + (i * leftStride)], m[right + (i * rightStride)]);
        };
    }

    /// <summary>Compiles a binary operator on values already evaluated (the operands are not evaluated by the result).</summary>
    private GlslValue CompileBinaryOperation(GlslOperator op, GlslValue left, GlslValue right, GlslType resultType)
    {
        var leftType = left.Type;
        var rightType = right.Type;
        var a = left.Address;
        var b = right.Address;
        if (op == GlslOperator.Multiply && (leftType.IsMatrix || rightType.IsMatrix) && !leftType.IsScalar && !rightType.IsScalar)
            return CompileLinearAlgebra(left, right, resultType);

        if (op is GlslOperator.Equal or GlslOperator.NotEqual)
            return CompileEquality(op == GlslOperator.Equal, left, right);

        var count = resultType.SlotCount;
        var sa = leftType.IsScalar && !resultType.IsScalar ? 0 : 1;
        var sb = rightType.IsScalar && !resultType.IsScalar ? 0 : 1;
        if (op is GlslOperator.Less or GlslOperator.Greater or GlslOperator.LessEqual or GlslOperator.GreaterEqual)
        {
            count = 1;
            sa = 1;
            sb = 1;
        }

        var d = Allocate(count);
        var baseType = leftType.BaseType;
        var isFloat = baseType == GlslBaseType.Float;
        var isUnsigned = baseType == GlslBaseType.UInt;
        Action action = op switch
        {
            GlslOperator.Add => isFloat ? Emit<FAdd>(a, sa, b, sb, d, count) : Emit<IAdd>(a, sa, b, sb, d, count),
            GlslOperator.Subtract => isFloat ? Emit<FSubtract>(a, sa, b, sb, d, count) : Emit<ISubtract>(a, sa, b, sb, d, count),
            GlslOperator.Multiply => isFloat ? Emit<FMultiply>(a, sa, b, sb, d, count) : Emit<IMultiply>(a, sa, b, sb, d, count),
            GlslOperator.Divide => isFloat ? Emit<FDivide>(a, sa, b, sb, d, count) : isUnsigned ? Emit<UDivide>(a, sa, b, sb, d, count) : Emit<IDivide>(a, sa, b, sb, d, count),
            GlslOperator.Modulo => isUnsigned ? Emit<UModulo>(a, sa, b, sb, d, count) : Emit<IModulo>(a, sa, b, sb, d, count),
            GlslOperator.BitwiseAnd => Emit<BitAnd>(a, sa, b, sb, d, count),
            GlslOperator.BitwiseOr => Emit<BitOr>(a, sa, b, sb, d, count),
            GlslOperator.BitwiseXor => Emit<BitXor>(a, sa, b, sb, d, count),
            GlslOperator.ShiftLeft => Emit<ShiftLeft>(a, sa, b, sb, d, count),
            GlslOperator.ShiftRight => isUnsigned ? Emit<UShiftRight>(a, sa, b, sb, d, count) : Emit<IShiftRight>(a, sa, b, sb, d, count),
            GlslOperator.Less => isFloat ? Emit<FLess>(a, 1, b, 1, d, 1) : isUnsigned ? Emit<ULess>(a, 1, b, 1, d, 1) : Emit<ILess>(a, 1, b, 1, d, 1),
            GlslOperator.Greater => isFloat ? Emit<FGreater>(a, 1, b, 1, d, 1) : isUnsigned ? Emit<UGreater>(a, 1, b, 1, d, 1) : Emit<IGreater>(a, 1, b, 1, d, 1),
            GlslOperator.LessEqual => isFloat ? Emit<FLessEqual>(a, 1, b, 1, d, 1) : isUnsigned ? Emit<ULessEqual>(a, 1, b, 1, d, 1) : Emit<ILessEqual>(a, 1, b, 1, d, 1),
            GlslOperator.GreaterEqual => isFloat ? Emit<FGreaterEqual>(a, 1, b, 1, d, 1) : isUnsigned ? Emit<UGreaterEqual>(a, 1, b, 1, d, 1) : Emit<IGreaterEqual>(a, 1, b, 1, d, 1),
            GlslOperator.LogicalXor => Emit<LogicalXor>(a, 1, b, 1, d, 1),
            _ => throw new InvalidOperationException("Unknown operator " + op),
        };

        return new GlslValue(action, d, resultType);
    }

    private GlslValue CompileLinearAlgebra(GlslValue left, GlslValue right, GlslType resultType)
    {
        var machine = _machine;
        var a = left.Address;
        var b = right.Address;
        var d = Allocate(resultType.SlotCount);
        var leftType = left.Type;
        var rightType = right.Type;
        if (leftType.IsMatrix && rightType.IsMatrix)
        {
            var rows = leftType.Rows;
            var inner = leftType.Columns;
            var columns = rightType.Columns;
            return new GlslValue(() =>
            {
                var m = machine.Memory;
                for (var c = 0; c < columns; c++)
                {
                    for (var r = 0; r < rows; r++)
                    {
                        var sum = 0f;
                        for (var k = 0; k < inner; k++)
                            sum += m[a + (k * rows) + r] * m[b + (c * inner) + k];

                        m[d + (c * rows) + r] = sum;
                    }
                }
            }, d, resultType);
        }

        if (leftType.IsMatrix)
        {
            var rows = leftType.Rows;
            var inner = leftType.Columns;
            if (rows == 4 && inner == 4)
            {
                return new GlslValue(() =>
                {
                    var m = machine.Memory;
                    float x = m[b], y = m[b + 1], z = m[b + 2], w = m[b + 3];
                    m[d] = (m[a] * x) + (m[a + 4] * y) + (m[a + 8] * z) + (m[a + 12] * w);
                    m[d + 1] = (m[a + 1] * x) + (m[a + 5] * y) + (m[a + 9] * z) + (m[a + 13] * w);
                    m[d + 2] = (m[a + 2] * x) + (m[a + 6] * y) + (m[a + 10] * z) + (m[a + 14] * w);
                    m[d + 3] = (m[a + 3] * x) + (m[a + 7] * y) + (m[a + 11] * z) + (m[a + 15] * w);
                }, d, resultType);
            }

            return new GlslValue(() =>
            {
                var m = machine.Memory;
                for (var r = 0; r < rows; r++)
                {
                    var sum = 0f;
                    for (var k = 0; k < inner; k++)
                        sum += m[a + (k * rows) + r] * m[b + k];

                    m[d + r] = sum;
                }
            }, d, resultType);
        }

        var size = rightType.Rows;
        var resultColumns = rightType.Columns;
        return new GlslValue(() =>
        {
            var m = machine.Memory;
            for (var c = 0; c < resultColumns; c++)
            {
                var sum = 0f;
                for (var k = 0; k < size; k++)
                    sum += m[a + k] * m[b + (c * size) + k];

                m[d + c] = sum;
            }
        }, d, resultType);
    }

    /// <summary>Gets, for each slot of a type, whether it holds a float (compared as a float) or bits.</summary>
    private static bool[] GetFloatSlots(GlslType type)
    {
        var result = new bool[type.SlotCount];
        Fill(type, result, 0);
        return result;

        static void Fill(GlslType type, bool[] result, int offset)
        {
            if (type.IsArray)
            {
                for (var i = 0; i < type.ArrayLength; i++)
                    Fill(type.ElementType!, result, offset + (i * type.ElementType!.SlotCount));

                return;
            }

            if (type.Struct is not null)
            {
                foreach (var field in type.Struct.Fields)
                    Fill(field.Type, result, offset + field.SlotOffset);

                return;
            }

            if (type.BaseType == GlslBaseType.Float)
                result.AsSpan(offset, type.SlotCount).Fill(true);
        }
    }

    private GlslValue CompileEquality(bool equal, GlslValue left, GlslValue right)
    {
        var machine = _machine;
        var a = left.Address;
        var b = right.Address;
        var d = Allocate(1);
        if (left.Type.IsScalar)
        {
            var action = left.Type.BaseType == GlslBaseType.Float
                ? (equal ? Emit<FEqual>(a, 1, b, 1, d, 1) : Emit<FNotEqual>(a, 1, b, 1, d, 1))
                : (equal ? Emit<BitsEqual>(a, 1, b, 1, d, 1) : Emit<BitsNotEqual>(a, 1, b, 1, d, 1));
            return new GlslValue(action, d, GlslType.Bool);
        }

        var floats = GetFloatSlots(left.Type);
        return new GlslValue(() =>
        {
            var m = machine.Memory;
            var same = true;
            for (var i = 0; i < floats.Length && same; i++)
                same = floats[i] ? m[a + i] == m[b + i] : GlslBits.I(m[a + i]) == GlslBits.I(m[b + i]);

            m[d] = GlslBits.B(same == equal);
        }, d, GlslType.Bool);
    }

    private enum Conversion : byte
    {
        Copy,
        IntToFloat,
        UIntToFloat,
        FloatToInt,
        FloatToUInt,
        BoolToFloat,
        FloatToBool,
        IntToBool,
    }

    private static Conversion GetConversion(GlslBaseType from, GlslBaseType to) => (from, to) switch
    {
        (GlslBaseType.Int, GlslBaseType.Float) => Conversion.IntToFloat,
        (GlslBaseType.UInt, GlslBaseType.Float) => Conversion.UIntToFloat,
        (GlslBaseType.Float, GlslBaseType.Int) => Conversion.FloatToInt,
        (GlslBaseType.Float, GlslBaseType.UInt) => Conversion.FloatToUInt,
        (GlslBaseType.Bool, GlslBaseType.Float) => Conversion.BoolToFloat,
        (GlslBaseType.Float, GlslBaseType.Bool) => Conversion.FloatToBool,
        (GlslBaseType.Int or GlslBaseType.UInt, GlslBaseType.Bool) => Conversion.IntToBool,
        _ => Conversion.Copy,
    };

    private static float Convert(float value, Conversion conversion) => conversion switch
    {
        Conversion.IntToFloat => GlslBits.I(value),
        Conversion.UIntToFloat => GlslBits.U(value),
        Conversion.FloatToInt => GlslBits.F((int)value),
        Conversion.FloatToUInt => GlslBits.F(value < 0 ? unchecked((uint)(int)value) : (uint)value),
        Conversion.BoolToFloat => GlslBits.IsTrue(value) ? 1f : 0f,
        Conversion.FloatToBool => GlslBits.B(value != 0f),
        Conversion.IntToBool => GlslBits.B(GlslBits.I(value) != 0),
        _ => value,
    };

    private GlslValue CompileConstructor(GlslConstructorExpression constructor)
    {
        var type = constructor.Type;
        var arguments = constructor.Arguments.Select(Compile).ToArray();
        var evals = new List<Action>();
        foreach (var argument in arguments)
        {
            if (argument.Eval is { } eval)
                evals.Add(eval);
        }

        var pre = CombineAll(evals);

        var machine = _machine;
        var destination = Allocate(type.SlotCount);
        if (type.IsArray || type.Struct is not null)
        {
            var sources = arguments.Select(a => a.Address).ToArray();
            var sizes = arguments.Select(a => a.Type.SlotCount).ToArray();
            return new GlslValue(() =>
            {
                pre?.Invoke();
                var m = machine.Memory;
                var offset = destination;
                for (var i = 0; i < sources.Length; i++)
                {
                    Array.Copy(m, sources[i], m, offset, sizes[i]);
                    offset += sizes[i];
                }
            }, destination, type);
        }

        var count = type.SlotCount;
        var sourceSlots = new int[count];
        var conversions = new Conversion[count];
        if (arguments.Length == 1 && arguments[0].Type.IsScalar)
        {
            var source = arguments[0].Address;
            var conversion = GetConversion(arguments[0].Type.BaseType, type.BaseType);
            for (var i = 0; i < count; i++)
            {
                var diagonal = !type.IsMatrix || (i / type.Rows) == (i % type.Rows);
                sourceSlots[i] = diagonal ? source : ZeroAddress;
                conversions[i] = diagonal ? conversion : Conversion.Copy;
            }
        }
        else if (arguments.Length == 1 && type.IsMatrix && arguments[0].Type.IsMatrix)
        {
            var sourceType = arguments[0].Type;
            for (var c = 0; c < type.Columns; c++)
            {
                for (var r = 0; r < type.Rows; r++)
                {
                    var i = (c * type.Rows) + r;
                    sourceSlots[i] = c < sourceType.Columns && r < sourceType.Rows ? arguments[0].Address + (c * sourceType.Rows) + r : c == r ? OneAddress : ZeroAddress;
                }
            }
        }
        else
        {
            var i = 0;
            foreach (var argument in arguments)
            {
                var conversion = GetConversion(argument.Type.BaseType, type.BaseType);
                for (var k = 0; k < argument.Type.SlotCount && i < count; k++, i++)
                {
                    sourceSlots[i] = argument.Address + k;
                    conversions[i] = conversion;
                }
            }
        }

        if (Array.TrueForAll(conversions, c => c == Conversion.Copy))
        {
            return new GlslValue(() =>
            {
                pre?.Invoke();
                var m = machine.Memory;
                for (var i = 0; i < sourceSlots.Length; i++)
                    m[destination + i] = m[sourceSlots[i]];
            }, destination, type);
        }

        return new GlslValue(() =>
        {
            pre?.Invoke();
            var m = machine.Memory;
            for (var i = 0; i < sourceSlots.Length; i++)
                m[destination + i] = Convert(m[sourceSlots[i]], conversions[i]);
        }, destination, type);
    }

    private GlslValue CompileCall(GlslCallExpression call)
    {
        var function = GetFunction(call.Function);
        var machine = _machine;
        var parameters = call.Function.Parameters;
        var inputs = new List<(Action? Eval, int Source, int Temporary, int Parameter, int Count)>();
        var outputs = new List<(GlslLValue Target, int Parameter, int Count, bool IsInOut)>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var address = function.ParameterAddresses[i];
            var count = parameter.Type.SlotCount;
            if (parameter.Storage == GlslStorage.ParameterIn)
            {
                var argument = Compile(call.Arguments[i]);
                inputs.Add((argument.Eval, argument.Address, Allocate(count), address, count));
            }
            else
            {
                outputs.Add((CompileLValue(call.Arguments[i]), address, count, parameter.Storage == GlslStorage.ParameterInOut));
            }
        }

        var inputArray = inputs.ToArray();
        var outputArray = outputs.ToArray();
        var offsets = new int[outputArray.Length];
        var returnCount = call.Type.SlotCount;
        var result = Allocate(returnCount);
        var returnAddress = function.ReturnAddress;
        return new GlslValue(() =>
        {
            // The arguments are evaluated before any parameter is written: they may call the same function
            foreach (var (eval, source, temporary, _, count) in inputArray)
            {
                eval?.Invoke();
                var memory = machine.Memory;
                Array.Copy(memory, source, memory, temporary, count);
            }

            for (var i = 0; i < outputArray.Length; i++)
                offsets[i] = outputArray[i].Target.Offset?.Invoke() ?? 0;

            var m = machine.Memory;
            foreach (var (_, _, temporary, parameter, count) in inputArray)
                Array.Copy(m, temporary, m, parameter, count);

            for (var i = 0; i < outputArray.Length; i++)
            {
                var (target, parameter, count, isInOut) = outputArray[i];
                if (isInOut)
                    Load(m, target, offsets[i], parameter, count);
                else
                    Array.Clear(m, parameter, count);
            }

            machine.DrawBudget.Charge(function.Cost);
            if (function.Body() != GlslFlow.Return && returnCount > 0)
            {
                // The result is undefined when the function ends without a return statement: it is zero, as the uninitialized
                // variables, not the result of the previous call, which may be the one of another invocation
                Array.Clear(m, returnAddress, returnCount);
            }

            for (var i = 0; i < outputArray.Length; i++)
            {
                var (target, parameter, count, _) = outputArray[i];
                Store(m, target, offsets[i], parameter, count);
            }

            if (returnCount > 0)
                Array.Copy(m, returnAddress, m, result, returnCount);
        }, result, call.Type);
    }

    // Statements

    /// <summary>Compiles a statement; null when it does nothing.</summary>
    public GlslExec? CompileStatement(GlslStatement? statement)
    {
        switch (statement)
        {
            case null:
                return null;
            case GlslBlockStatement block:
                {
                    var statements = CompileBlock(block);
                    return statements.Count switch
                    {
                        0 => null,
                        1 => statements[0],
                        _ => CreateSequence([.. statements]),
                    };
                }

            case GlslExpressionStatement expression:
                return CompileExpressionStatement(expression.Expression);
            case GlslDeclarationStatement declaration:
                return CompileDeclaration(declaration, zeroUninitialized: true);
            case GlslIfStatement ifStatement:
                return CompileIf(ifStatement);
            case GlslForStatement forStatement:
                return CompileLoop(CompileStatement(forStatement.Initializer), forStatement.Condition, forStatement.Step, forStatement.Body, isDoWhile: false);
            case GlslWhileStatement whileStatement:
                return CompileLoop(null, whileStatement.Condition, null, whileStatement.Body, whileStatement.IsDoWhile);
            case GlslSwitchStatement switchStatement:
                return CompileSwitch(switchStatement);
            case GlslCaseStatement:
                return null;
            case GlslJumpStatement jump:
                return CompileJump(jump);
            default:
                throw new InvalidOperationException("Unknown statement " + statement.GetType().Name);
        }
    }

    /// <summary>
    /// Compiles the statements of a block. The statements after one that may jump out of the block (an early <c>return</c> or
    /// <c>discard</c>) are charged when they are reached.
    /// </summary>
    private List<GlslExec> CompileBlock(GlslBlockStatement block)
    {
        var result = new List<GlslExec>();
        var outerWork = _work;
        var start = -1;
        foreach (var child in block.Statements)
        {
            var jumpCount = _jumpCount;
            if (CompileStatement(child) is { } exec)
            {
                result.Add(exec);
            }

            if (jumpCount != _jumpCount)
            {
                EndPart();
                outerWork = _work;
                _work = 0;
                start = result.Count;
                result.Add(static () => GlslFlow.Normal);
            }
        }

        EndPart();
        return result;

        // The first statement of a part charges it
        void EndPart()
        {
            if (start < 0)
                return;

            var (cost, _) = EndBranches(outerWork, _work, 0);
            if (cost > 0)
            {
                result[start] = CreateCharge(cost);
            }
            else
            {
                result.RemoveAt(start);
            }
        }
    }

    private GlslExec CreateCharge(int cost)
    {
        var machine = _machine;
        return () =>
        {
            machine.DrawBudget.Charge(cost);
            return GlslFlow.Normal;
        };
    }

    private static GlslExec CreateSequence(GlslExec[] statements) => () =>
    {
        foreach (var statement in statements)
        {
            var flow = statement();
            if (flow != GlslFlow.Normal)
                return flow;
        }

        return GlslFlow.Normal;
    };

    private GlslExec? CompileExpressionStatement(GlslExpression expression)
    {
        var value = Compile(expression);
        if (value.Eval is not { } eval)
            return null;

        var machine = _machine;
        if (expression.HasCall)
        {
            return () =>
            {
                eval();
                return machine.Halted ? GlslFlow.Halt : GlslFlow.Normal;
            };
        }

        return () =>
        {
            eval();
            return GlslFlow.Normal;
        };
    }

    /// <summary>Compiles the declarations of variables: the initializers, and the zeroing of the uninitialized locals.</summary>
    public GlslExec? CompileDeclaration(GlslDeclarationStatement declaration, bool zeroUninitialized)
    {
        var machine = _machine;
        var actions = new List<Action>();
        var hasCall = false;
        foreach (var (variable, initializer) in declaration.Declarations)
        {
            if (variable.ConstantValue is not null)
                continue;

            var address = GetAddress(variable);
            _work += GetCopyWork(variable.Type.SlotCount);
            if (initializer is not null)
            {
                actions.Add(CopyTo(Compile(initializer), address));
                hasCall |= initializer.HasCall;
            }
            else if (zeroUninitialized)
            {
                var count = variable.Type.SlotCount;
                actions.Add(() => Array.Clear(machine.Memory, address, count));
            }
        }

        if (CombineAll(actions) is not { } action)
            return null;

        return () =>
        {
            action();
            return hasCall && machine.Halted ? GlslFlow.Halt : GlslFlow.Normal;
        };
    }

    private GlslExec? CompileIf(GlslIfStatement statement)
    {
        var condition = Compile(statement.Condition);
        var outerWork = _work;
        _work = 0;
        var then = CompileStatement(statement.Then);
        var thenWork = _work;
        _work = 0;
        var otherwise = CompileStatement(statement.Else);
        var (thenCost, otherwiseCost) = EndBranches(outerWork, thenWork, _work);
        var machine = _machine;
        var eval = condition.Eval;
        var address = condition.Address;
        var checkHalt = statement.Condition.HasCall;
        return () =>
        {
            eval?.Invoke();
            if (checkHalt && machine.Halted)
                return GlslFlow.Halt;

            if (GlslBits.IsTrue(machine.Memory[address]))
            {
                machine.DrawBudget.Charge(thenCost);
                return then?.Invoke() ?? GlslFlow.Normal;
            }

            machine.DrawBudget.Charge(otherwiseCost);
            return otherwise?.Invoke() ?? GlslFlow.Normal;
        };
    }

    private GlslExec CompileLoop(GlslExec? initializer, GlslExpression? conditionExpression, GlslExpression? stepExpression, GlslStatement bodyStatement, bool isDoWhile)
    {
        var machine = _machine;
        var outerWork = _work;
        _work = 0;
        var condition = conditionExpression is null ? (GlslValue?)null : Compile(conditionExpression);
        var conditionEval = condition?.Eval;
        var conditionAddress = condition?.Address ?? -1;
        var step = stepExpression is null ? null : Compile(stepExpression).Eval;
        var body = CompileStatement(bodyStatement);
        var cost = GetCost(_work);
        _work = outerWork + 1;
        return () =>
        {
            if (initializer is not null)
            {
                var flow = initializer();
                if (flow != GlslFlow.Normal)
                    return flow;
            }

            var first = true;
            while (true)
            {
                if (--machine.Budget < 0)
                {
                    machine.Abort();
                    return GlslFlow.Halt;
                }

                machine.DrawBudget.Charge(cost);
                if (conditionAddress >= 0 && !(isDoWhile && first))
                {
                    conditionEval?.Invoke();
                    if (machine.Halted)
                        return GlslFlow.Halt;

                    if (!GlslBits.IsTrue(machine.Memory[conditionAddress]))
                        break;
                }

                first = false;
                if (body is not null)
                {
                    var flow = body();
                    if (flow == GlslFlow.Break)
                        break;

                    if (flow is GlslFlow.Return or GlslFlow.Halt)
                        return flow;
                }

                step?.Invoke();
                if (machine.Halted)
                    return GlslFlow.Halt;
            }

            return GlslFlow.Normal;
        };
    }

    private GlslExec CompileSwitch(GlslSwitchStatement statement)
    {
        var selector = Compile(statement.Selector);
        var statements = new List<GlslExec>();
        var labels = new Dictionary<int, int>();

        // The variables declared in the switch, without the ones of its nested blocks: a label after a declaration jumps over it
        var skippedVariables = new List<(int Address, int Count)>();
        var declaredVariables = new List<(int Address, int Count)>();
        var defaultIndex = -1;
        var outerWork = _work;
        _work = 0;
        var chargeIndex = -1;
        var remainder = 0L;
        foreach (var child in statement.Body)
        {
            if (child is GlslCaseStatement label)
            {
                BeginPart();
                skippedVariables.AddRange(declaredVariables);
                declaredVariables.Clear();
                if (label.Value is { } value)
                    labels.TryAdd(value, chargeIndex);
                else
                    defaultIndex = chargeIndex;

                continue;
            }

            var jumpCount = _jumpCount;
            statements.Add(CompileStatement(child) ?? (static () => GlslFlow.Normal));
            if (child is GlslDeclarationStatement declaration)
            {
                foreach (var (variable, _) in declaration.Declarations)
                {
                    if (variable.ConstantValue is null)
                    {
                        declaredVariables.Add((GetAddress(variable), variable.Type.SlotCount));
                    }
                }
            }

            if (jumpCount != _jumpCount)
            {
                BeginPart();
            }
        }

        EndPart();
        _work = outerWork + 1;
        foreach (var (_, count) in skippedVariables)
            _work += GetCopyWork(count);

        var machine = _machine;
        var execs = statements.ToArray();
        var skipped = skippedVariables.ToArray();
        var eval = selector.Eval;
        var address = selector.Address;
        return () =>
        {
            eval?.Invoke();
            if (machine.Halted)
                return GlslFlow.Halt;

            if (!labels.TryGetValue(GlslBits.I(machine.Memory[address]), out var start))
                start = defaultIndex;

            if (start < 0)
                return GlslFlow.Normal;

            // (they are zero, as the uninitialized variables, not the values of the previous invocation)
            foreach (var (variableAddress, count) in skipped)
                Array.Clear(machine.Memory, variableAddress, count);

            for (var i = start; i < execs.Length; i++)
            {
                var flow = execs[i]();
                if (flow == GlslFlow.Break)
                    return GlslFlow.Normal;

                if (flow != GlslFlow.Normal)
                    return flow;
            }

            return GlslFlow.Normal;
        };

        // The code of a label, and the code after a statement that may jump out of the switch, are charged when they are reached
        void BeginPart()
        {
            if (chargeIndex >= 0 && chargeIndex == statements.Count - 1)
                return;

            EndPart();
            chargeIndex = statements.Count;
            statements.Add(static () => GlslFlow.Normal);
        }

        void EndPart()
        {
            // (what is less than a unit is charged with the next part, so that the labels without break cost as much as one label)
            _work += remainder;
            remainder = _work % WorkPerUnit;
            if (chargeIndex >= 0 && _work >= WorkPerUnit)
            {
                statements[chargeIndex] = CreateCharge((int)Math.Min(_work / WorkPerUnit, int.MaxValue));
            }

            _work = 0;
        }
    }

    private GlslExec CompileJump(GlslJumpStatement jump)
    {
        _jumpCount++;
        var machine = _machine;
        switch (jump.Kind)
        {
            case "break":
                return static () => GlslFlow.Break;
            case "continue":
                return static () => GlslFlow.Continue;
            case "discard":
                return () =>
                {
                    machine.Halted = true;
                    machine.Discarded = true;
                    return GlslFlow.Halt;
                };
        }

        if (jump.Value is null)
            return static () => GlslFlow.Return;

        var value = Compile(jump.Value);
        _work += GetCopyWork(value.Type.SlotCount);
        var copy = CopyTo(value, _currentFunction!.ReturnAddress);
        var checkHalt = jump.Value.HasCall;
        return () =>
        {
            copy();
            return checkHalt && machine.Halted ? GlslFlow.Halt : GlslFlow.Return;
        };
    }
}

/// <summary>Folds the constant expressions with the code generator, so that they have the semantics of the interpreter.</summary>
internal static class GlslConstantFolder
{
    /// <summary>Evaluates an expression whose operands are constant.</summary>
    public static float[] Evaluate(GlslExpression expression)
    {
        var machine = new GlslMachine();
        var generator = new GlslCodeGenerator(machine);
        var value = generator.Compile(expression);
        machine.Memory = generator.CreateMemory();
        value.Eval?.Invoke();
        return machine.Memory.AsSpan(value.Address, expression.Type.SlotCount).ToArray();
    }
}
