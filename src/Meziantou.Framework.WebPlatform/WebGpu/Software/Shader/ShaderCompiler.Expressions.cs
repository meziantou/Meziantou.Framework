using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class ShaderCompiler
{
    private ShaderValue CompileValueOnNewStack(WgslExpression expression) => StackGuard.RunOnNewStack(() => CompileValue(expression));

    /// <summary>Compiles an expression to the register of its value (a memory view is loaded).</summary>
    private ShaderValue CompileValue(WgslExpression expression)
    {
        if (expression.Constant is { } constant)
            return AddConstant(Concretize(constant));

        if (!StackGuard.HasSufficientStack)
            return CompileValueOnNewStack(expression);

        var guardsStack = EnterNesting();
        var value = CompileValueCore(expression);
        LeaveNesting();
        return guardsStack && value.Evaluate is { } evaluate ? value with { Evaluate = GuardStack(evaluate) } : value;
    }

    private ShaderValue CompileValueCore(WgslExpression expression)
    {
        if (expression.Type is WgslReferenceType reference)
        {
            if (reference.AddressSpace == WgslAddressSpace.Handle)
                return CompileHandle(expression);

            return Load(CompileReference(expression), reference.StoreType);
        }

        // The swizzle view load rule: the whole vector is read (https://gpuweb.github.io/gpuweb/wgsl/#swizzle-view-load-rule)
        if (expression.Type is WgslSwizzleViewType view)
            return CompileSelect(Load(CompileSwizzleViewPointer(expression), view.Vector), view.ValueType, WgslChecker.GetSwizzleViewComponents(expression));

        if (expression.IsOverride)
            return AddConstant(Concretize(_overrides.Evaluate(expression)));

        return expression switch
        {
            WgslParenthesizedExpression parenthesized => CompileValue(parenthesized.Inner),
            WgslIdentifierExpression { Resolved: WgslValueDeclaration declaration } => CompileIdentifier(declaration),
            WgslUnaryExpression unary => CompileUnary(unary),
            WgslBinaryExpression binary => CompileBinary(binary.Operator, CompileValue(binary.Left), CompileValue(binary.Right), binary.Type!, shortCircuit: true),
            WgslCallExpression call => CompileCall(call),
            WgslIndexExpression index => CompileIndexValue(index),
            WgslMemberExpression member => CompileMemberValue(member),
            _ => throw new InvalidOperationException($"Unknown expression {expression.GetType().Name}"),
        };
    }

    private WgslConst Concretize(WgslConst value) => value.Type.IsAbstract ? WgslConstEvaluator.Convert(value, WgslConversions.Concretize(value.Type), _convertedConstants) : value;

    private ShaderValue CompileIdentifier(WgslValueDeclaration declaration) => declaration.Kind switch
    {
        WgslValueKind.Let or WgslValueKind.Parameter => new ShaderValue(_values[declaration], declaration.Type!, null),
        WgslValueKind.Override => AddConstant(Concretize(_overrides.Get(declaration) ?? throw new InvalidOperationException($"The override '{declaration.Name}' has no value"))),
        _ => AddConstant(Concretize(declaration.Constant!)),
    };

    /// <summary>A texture or a sampler: the index of its binding.</summary>
    private ShaderValue CompileHandle(WgslExpression expression)
    {
        while (expression is WgslParenthesizedExpression parenthesized)
        {
            expression = parenthesized.Inner;
        }

        var variable = (WgslVariableDeclaration)((WgslIdentifierExpression)expression).Resolved!;
        var index = _program.Bindings.FindIndex(binding => binding.Variable == variable);
        return AddConstant(variable.StoreType!, [(uint)index]);
    }

    private ShaderValue Load(ShaderValue pointer, WgslType type)
    {
        var layout = GetLayout(type);
        var register = AddResult(type.ComponentCount, work: 2);
        return new ShaderValue(register, type, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            execution.Load(execution.Registers[pointer.Register], layout, execution.Registers[register], mask);
        });
    }

    // ---- Memory views

    private ShaderValue CompileReferenceOnNewStack(WgslExpression expression) => StackGuard.RunOnNewStack(() => CompileReference(expression));

    /// <summary>Compiles a memory view to a pointer register (the root and the byte offset).</summary>
    private ShaderValue CompileReference(WgslExpression expression)
    {
        if (!StackGuard.HasSufficientStack)
            return CompileReferenceOnNewStack(expression);

        var guardsStack = EnterNesting();
        var pointer = CompileReferenceCore(expression);
        LeaveNesting();
        return guardsStack && pointer.Evaluate is { } evaluate ? pointer with { Evaluate = GuardStack(evaluate) } : pointer;
    }

    private ShaderValue CompileReferenceCore(WgslExpression expression)
    {
        switch (expression)
        {
            case WgslParenthesizedExpression parenthesized:
                return CompileReference(parenthesized.Inner);

            case WgslIdentifierExpression { Resolved: WgslVariableDeclaration variable }:
            {
                var (root, offset) = _variables[variable];
                return AddConstant(expression.Type!, GetPointerComponents(expression.Type!, variable.StoreType!, root, offset));
            }

            case WgslUnaryExpression { Operator: WgslUnaryOperator.Dereference } unary:
                return CompileValue(unary.Operand);

            case WgslIndexExpression index:
                return CompileIndexReference(index);

            case WgslMemberExpression member:
            {
                var (pointer, composite) = CompileBasePointer(member.Base);
                var offset = composite switch
                {
                    WgslStructType structure => structure.Members[member.MemberIndex].Offset,
                    WgslVectorType vector => (member.ViewComponents ?? member.Swizzle!)[0] * vector.Element.ByteSize,
                    _ => throw new InvalidOperationException($"Unknown member access on {composite.Name}"),
                };

                return OffsetPointer(pointer, expression.Type!, offset);
            }

            default:
                throw new InvalidOperationException($"The expression {expression.GetType().Name} is not a memory view");
        }
    }

    /// <summary>The pointer of the base of an index or a member access (a memory view, a pointer or a swizzle view), and the type it points to.</summary>
    private (ShaderValue Pointer, WgslType StoreType) CompileBasePointer(WgslExpression expression) => expression.Type switch
    {
        WgslPointerType pointer => (CompileValue(expression), pointer.StoreType),
        WgslReferenceType reference => (CompileReference(expression), reference.StoreType),
        WgslSwizzleViewType view => (CompileSwizzleViewPointer(expression), view.Vector),
        _ => throw new InvalidOperationException("The base is not a memory view"),
    };

    /// <summary>The pointer to the vector of a swizzle view.</summary>
    private ShaderValue CompileSwizzleViewPointer(WgslExpression expression) => CompileBasePointer(WgslChecker.GetSwizzleViewVector(expression)).Pointer;

    /// <summary>The registers of a pointer to a variable: the root, the offset, and the end of a buffer or a runtime-sized array (the end of the root).</summary>
    private uint[] GetPointerComponents(WgslType pointerType, WgslType storeType, int root, int offset)
    {
        if (pointerType.ComponentCount == 2)
            return [(uint)root, (uint)offset];

        var end = storeType is WgslBufferType { IsRuntimeSized: false } buffer ? (uint)(offset + GetBufferSize(buffer)) : uint.MaxValue;
        return [(uint)root, (uint)offset, end];
    }

    /// <summary>The size of a fixed-size buffer, an override-expression evaluated with the values of the pipeline.</summary>
    private int GetBufferSize(WgslBufferType buffer)
    {
        if (buffer.Size is { } size)
            return size;

        var value = (WgslScalarConst)_overrides.Evaluate(buffer.OverrideSize!);
        return (int)Math.Clamp(value.Int, 0, int.MaxValue);
    }

    /// <summary>
    /// The element count of an array: its constant count, the override-expression of an override-sized array evaluated with
    /// the values of the pipeline (the module is shared by the pipelines), or null for a runtime-sized array.
    /// </summary>
    private int? GetArrayCount(WgslArrayType array)
    {
        if (array.OverrideCount is not { } countExpression)
            return array.Count;

        var value = (WgslScalarConst)_overrides.Evaluate(countExpression);
        return (int)Math.Clamp(value.Int, 0, int.MaxValue);
    }

    /// <summary>The size of the store type of a workgroup variable, with the override-sized arrays and buffers sized by the values of the pipeline.</summary>
    private int GetWorkgroupVariableSize(WgslType type) => type switch
    {
        WgslArrayType { OverrideCount: not null } array => (int)Math.Min((long)GetArrayCount(array).GetValueOrDefault() * WgslLayout.StrideOf(array), int.MaxValue),
        WgslBufferType { OverrideSize: not null } buffer => GetBufferSize(buffer),
        _ => WgslLayout.SizeOf(type),
    };

    private ShaderValue OffsetPointer(ShaderValue pointer, WgslType type, int offset)
    {
        var hasEnd = type.ComponentCount == 3;
        if (offset == 0 && (!hasEnd || pointer.Type.ComponentCount == 3))
            return pointer with { Type = type };

        var sourceHasEnd = pointer.Type.ComponentCount == 3;
        var register = AddResult(type.ComponentCount, work: 1);
        return new ShaderValue(register, type, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                result[lane] = source[lane];
                var baseOffset = source[lanes + lane];
                result[lanes + lane] = baseOffset == uint.MaxValue ? uint.MaxValue : baseOffset + (uint)offset;
                if (hasEnd)
                {
                    result[(2 * lanes) + lane] = sourceHasEnd ? source[(2 * lanes) + lane] : uint.MaxValue;
                }
            }
        });
    }

    /// <summary>The end of the memory view of a pointer register: its third component, bounded by the size of the root.</summary>
    internal static uint GetPointerEnd(ShaderExecution execution, uint[] pointer, int lane, bool hasEnd)
    {
        var size = (uint)execution.Roots[pointer[lane]].Size;
        return hasEnd ? Math.Min(size, pointer[(2 * execution.Lanes) + lane]) : size;
    }

    private ShaderValue CompileIndexReference(WgslIndexExpression expression)
    {
        if (expression.Base.Type is WgslSwizzleViewType)
            return CompileSwizzleViewIndexReference(expression);

        var (pointer, composite) = CompileBasePointer(expression.Base);
        var index = CompileValue(expression.Index);
        int stride;
        int? count;
        switch (composite)
        {
            case WgslVectorType vector:
                stride = vector.Element.ByteSize;
                count = vector.Size;
                break;
            case WgslMatrixType matrix:
                stride = WgslLayout.RoundUp(WgslLayout.AlignOf(matrix.ColumnType), WgslLayout.SizeOf(matrix.ColumnType));
                count = matrix.Columns;
                break;
            case WgslArrayType array:
                stride = WgslLayout.StrideOf(array);
                count = GetArrayCount(array);
                break;
            default:
                throw new InvalidOperationException($"Cannot index {composite.Name}");
        }

        var hasEnd = pointer.Type.ComponentCount == 3;
        var register = AddResult(2, work: 2);
        return new ShaderValue(register, expression.Type!, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            index.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var indices = execution.Registers[index.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var root = source[lane];
                var baseOffset = source[lanes + lane];
                result[lane] = root;
                if (baseOffset == uint.MaxValue)
                {
                    result[lanes + lane] = uint.MaxValue;
                    continue;
                }

                // Robust access (https://gpuweb.github.io/gpuweb/wgsl/#out-of-bounds-access-sec): the index of a fixed-size
                // composite is clamped, an access outside a runtime-sized array is invalid (reads zero, writes nothing)
                var position = (ulong)indices[lane];
                if (count is { } fixedCount)
                {
                    result[lanes + lane] = baseOffset + (uint)(Math.Min(position, (ulong)Math.Max(0, fixedCount - 1)) * (ulong)stride);
                }
                else
                {
                    var size = GetPointerEnd(execution, source, lane, hasEnd);
                    var elements = size > baseOffset ? ((ulong)size - baseOffset) / (ulong)stride : 0;
                    result[lanes + lane] = position < elements ? baseOffset + (uint)(position * (ulong)stride) : uint.MaxValue;
                }
            }
        });
    }

    /// <summary>A component of a swizzle view: the index selects a component of the view, an index out of the view is invalid.</summary>
    private ShaderValue CompileSwizzleViewIndexReference(WgslIndexExpression expression)
    {
        var view = (WgslSwizzleViewType)expression.Base.Type!;
        var pointer = CompileSwizzleViewPointer(expression.Base);
        var components = WgslChecker.GetSwizzleViewComponents(expression.Base);
        var stride = (uint)view.Vector.Element.ByteSize;
        var index = CompileValue(expression.Index);
        var register = AddResult(2, work: 2);
        return new ShaderValue(register, expression.Type!, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            index.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var indices = execution.Registers[index.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                result[lane] = source[lane];
                var baseOffset = source[lanes + lane];
                var position = indices[lane];
                result[lanes + lane] = baseOffset == uint.MaxValue || position >= (uint)components.Length ? uint.MaxValue : baseOffset + ((uint)components[position] * stride);
            }
        });
    }

    // ---- Composite values

    private ShaderValue CompileIndexValue(WgslIndexExpression expression)
    {
        var composite = CompileValue(expression.Base);
        var (elementType, count) = composite.Type switch
        {
            WgslVectorType vector => ((WgslType)vector.Element, vector.Size),
            WgslMatrixType matrix => (matrix.ColumnType, matrix.Columns),
            WgslArrayType array => (array.Element, GetArrayCount(array) ?? 0),
            _ => throw new InvalidOperationException($"Cannot index {composite.Type.Name}"),
        };

        var size = elementType.ComponentCount;
        var index = CompileValue(expression.Index);
        var register = AddResult(size, work: 1);
        return new ShaderValue(register, elementType, (execution, mask) =>
        {
            composite.Run(execution, mask);
            index.Run(execution, mask);
            execution.ChargeComponents(mask, size);
            var lanes = execution.Lanes;
            var source = execution.Registers[composite.Register];
            var indices = execution.Registers[index.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var position = (int)Math.Min(indices[lane], (uint)Math.Max(0, count - 1));
                for (var c = 0; c < size; c++)
                {
                    result[(c * lanes) + lane] = source[(((position * size) + c) * lanes) + lane];
                }
            }
        });
    }

    private ShaderValue CompileMemberValue(WgslMemberExpression expression)
    {
        // A swizzle of several components through a pointer (p.xy) is a value: the vector is loaded first
        var composite = expression.Base.Type is WgslPointerType pointer
            ? Load(CompileValue(expression.Base), pointer.StoreType)
            : CompileValue(expression.Base);
        if (composite.Type is WgslStructType structure)
        {
            _ = structure.ComponentCount;
            var member = structure.Members[expression.MemberIndex];
            return CompileSelect(composite, member.Type, Enumerable.Range(member.ComponentOffset, member.Type.ComponentCount).ToArray());
        }

        return CompileSelect(composite, expression.Type!, expression.Swizzle!);
    }

    /// <summary>Selects components of a value (a member, a swizzle).</summary>
    private ShaderValue CompileSelect(ShaderValue source, WgslType type, int[] components)
    {
        var register = AddResult(components.Length, work: 1);
        return new ShaderValue(register, type, (execution, mask) =>
        {
            source.Run(execution, mask);
            execution.ChargeComponents(mask, components.Length);
            var lanes = execution.Lanes;
            var from = execution.Registers[source.Register];
            var to = execution.Registers[register];
            for (var c = 0; c < components.Length; c++)
            {
                var sourceBase = components[c] * lanes;
                var destinationBase = c * lanes;
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    to[destinationBase + lane] = from[sourceBase + lane];
                }
            }
        });
    }

    // ---- Operators

    private ShaderValue CompileUnary(WgslUnaryExpression expression)
    {
        if (expression.Operator == WgslUnaryOperator.AddressOf)
            return CompileReference(expression.Operand) with { Type = expression.Type! };

        var operand = CompileValue(expression.Operand);
        var kind = operand.Type.ScalarType!.Kind;
        Func<uint, uint> operation = expression.Operator switch
        {
            WgslUnaryOperator.Negate when kind is WgslScalarKind.F32 or WgslScalarKind.F16 => static value => value ^ 0x8000_0000u,
            WgslUnaryOperator.Negate => static value => unchecked((uint)-(int)value),
            WgslUnaryOperator.LogicalNot => static value => value ^ 1,
            WgslUnaryOperator.BitwiseNot => static value => ~value,
            _ => throw new InvalidOperationException($"Unknown operator {expression.Operator}"),
        };

        return CompileMap(operand, expression.Type!, operation);
    }

    private ShaderValue CompileMap(ShaderValue operand, WgslType type, Func<uint, uint> operation)
    {
        var count = type.ComponentCount;
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, type, (execution, mask) =>
        {
            operand.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[operand.Register];
            var result = execution.Registers[register];
            for (var c = 0; c < count; c++)
            {
                var offset = c * lanes;
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    result[offset + lane] = operation(source[offset + lane]);
                }
            }
        });
    }

    private ShaderValue CompileBinary(WgslBinaryOperator op, ShaderValue left, ShaderValue right, WgslType resultType, bool shortCircuit)
    {
        if (shortCircuit && op is WgslBinaryOperator.LogicalAnd or WgslBinaryOperator.LogicalOr)
            return CompileShortCircuit(op == WgslBinaryOperator.LogicalAnd, left, right);

        if (op == WgslBinaryOperator.Multiply && (left.Type is WgslMatrixType || right.Type is WgslMatrixType) && left.Type.ComponentCount > 1 && right.Type.ComponentCount > 1)
            return CompileMatrixMultiply(left, right, resultType);

        var kind = left.Type.ScalarType!.Kind;
        return CompileZip(left, right, resultType, ShaderOperations.GetBinary(op, kind));
    }

    /// <summary>A component-wise operation on two operands; a scalar operand is used for all the components.</summary>
    private ShaderValue CompileZip(ShaderValue left, ShaderValue right, WgslType resultType, Func<uint, uint, uint> operation)
    {
        var count = resultType.ComponentCount;
        var leftScalar = left.Type.ComponentCount == 1;
        var rightScalar = right.Type.ComponentCount == 1;
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            left.Run(execution, mask);
            right.Run(execution, mask);
            var lanes = execution.Lanes;
            var a = execution.Registers[left.Register];
            var b = execution.Registers[right.Register];
            var result = execution.Registers[register];
            for (var c = 0; c < count; c++)
            {
                var offset = c * lanes;
                var leftOffset = leftScalar ? 0 : offset;
                var rightOffset = rightScalar ? 0 : offset;
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    result[offset + lane] = operation(a[leftOffset + lane], b[rightOffset + lane]);
                }
            }
        });
    }

    /// <summary><c>&amp;&amp;</c> and <c>||</c>: the right operand is evaluated only by the lanes that need it.</summary>
    private ShaderValue CompileShortCircuit(bool isAnd, ShaderValue left, ShaderValue right)
    {
        var register = AddResult(1, work: 2);
        var rightIndex = _program.AddMask();
        return new ShaderValue(register, WgslScalarType.Bool, (execution, mask) =>
        {
            left.Run(execution, mask);
            var a = execution.Registers[left.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                result[lane] = a[lane];
            }

            var rightMask = execution.Masks[rightIndex];
            ShaderMask.Where(mask, a, isAnd, rightMask);
            if (ShaderMask.IsEmpty(rightMask))
                return;

            right.Run(execution, rightMask);
            var b = execution.Registers[right.Register];
            foreach (var lane in ShaderMask.Lanes(rightMask))
            {
                result[lane] = b[lane];
            }
        });
    }

    /// <summary>The products of a matrix and a vector, a vector and a matrix, or two matrices (the matrices are column-major).</summary>
    private ShaderValue CompileMatrixMultiply(ShaderValue left, ShaderValue right, WgslType resultType)
    {
        var element = resultType.ScalarType!;
        var isHalf = element.Kind == WgslScalarKind.F16;

        // result[k * R + i] = sum over c of left[c * R + i] * right[k * C + c]
        int rows, inner, columns;
        switch (left.Type, right.Type)
        {
            case (WgslMatrixType matrix, WgslVectorType):
                rows = matrix.Rows;
                inner = matrix.Columns;
                columns = 1;
                break;
            case (WgslVectorType vector, WgslMatrixType matrix):
                // The vector is a row: result[k] = sum over c of vector[c] * matrix[k * R + c]
                rows = 1;
                inner = vector.Size;
                columns = matrix.Columns;
                break;
            case (WgslMatrixType a, WgslMatrixType b):
                rows = a.Rows;
                inner = a.Columns;
                columns = b.Columns;
                break;
            default:
                throw new InvalidOperationException("Invalid matrix multiplication");
        }

        var register = AddResult(resultType.ComponentCount, work: 2 * inner);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            left.Run(execution, mask);
            right.Run(execution, mask);
            var lanes = execution.Lanes;
            var a = execution.Registers[left.Register];
            var b = execution.Registers[right.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                for (var k = 0; k < columns; k++)
                {
                    for (var i = 0; i < rows; i++)
                    {
                        var sum = 0.0;
                        for (var c = 0; c < inner; c++)
                        {
                            sum += (double)ShaderOperations.ToSingle(a[(((c * rows) + i) * lanes) + lane]) * ShaderOperations.ToSingle(b[(((k * inner) + c) * lanes) + lane]);
                        }

                        result[(((k * rows) + i) * lanes) + lane] = ShaderOperations.FromDouble(sum, isHalf);
                    }
                }
            }
        });
    }

    // ---- Calls

    private ShaderValue CompileCall(WgslCallExpression call) => call.Target switch
    {
        WgslFunctionCallTarget function => CompileFunctionCall(function.Function, call),
        WgslConstructorCallTarget constructor => CompileConstructor(constructor, call),
        WgslBuiltinCallTarget builtin => CompileBuiltin(builtin, call),
        _ => throw new InvalidOperationException("Unknown call target"),
    };

    private ShaderValue CompileFunctionCall(WgslFunctionDeclaration declaration, WgslCallExpression call)
    {
        var function = CompileFunction(declaration);
        var arguments = call.Arguments.ConvertAll(CompileValue).ToArray();
        var counts = Array.ConvertAll(arguments, static argument => argument.Type.ComponentCount);
        var bufferSizes = declaration.Parameters.ConvertAll(parameter => parameter.Type is WgslPointerType { StoreType: WgslBufferType { IsRuntimeSized: false } buffer } ? GetBufferSize(buffer) : (int?)null).ToArray();
        var returnType = declaration.ReturnType;
        var resultCount = returnType?.ComponentCount ?? 0;
        var register = AddResult(resultCount, work: 1);
        AddSmallCopies(counts);
        return new ShaderValue(register, returnType ?? WgslScalarType.Bool, (execution, mask) =>
        {
            foreach (var argument in arguments)
            {
                argument.Run(execution, mask);
            }

            for (var i = 0; i < arguments.Length; i++)
            {
                CopyComponents(execution, mask, arguments[i].Register, 0, function.ParameterRegisters[i], 0, counts[i]);
                if (bufferSizes[i] is { } bufferSize)
                {
                    // A pointer to a smaller fixed-size buffer parameter views the start of the buffer
                    var lanes = execution.Lanes;
                    var parameter = execution.Registers[function.ParameterRegisters[i]];
                    foreach (var lane in ShaderMask.Lanes(mask))
                    {
                        var offset = parameter[lanes + lane];
                        if (offset != uint.MaxValue)
                        {
                            parameter[(2 * lanes) + lane] = (uint)Math.Min(parameter[(2 * lanes) + lane], (ulong)offset + (ulong)bufferSize);
                        }
                    }
                }
            }

            var outerReturned = execution.Returned;
            var outerControl = execution.Control;
            var returned = execution.Masks[function.ReturnedMask];
            Array.Clear(returned);
            execution.Returned = returned;
            execution.Control = null;
            function.Body(execution, mask);
            ShaderMask.AndNotInPlace(execution.Dead, returned);
            execution.Returned = outerReturned;
            execution.Control = outerControl;
            if (resultCount > 0)
            {
                CopyComponents(execution, mask, function.ResultRegister, 0, register, 0, resultCount);
            }
        });
    }

    private ShaderValue CompileConstructor(WgslConstructorCallTarget target, WgslCallExpression call)
    {
        var type = target.Type;
        switch (target.Kind)
        {
            case WgslConstructorKind.Zero:
                return AddConstant(WgslConst.Zero(type));

            case WgslConstructorKind.Splat:
            {
                var value = CompileValue(call.Arguments[0]);
                return CompileZip(value, value, type, static (a, _) => a);
            }

            case WgslConstructorKind.Conversion:
            {
                var value = CompileValue(call.Arguments[0]);
                var from = value.Type.ScalarType!.Kind;
                var to = type.ScalarType!.Kind;
                if (from == to)
                    return value with { Type = type };

                return CompileMap(value, type, ShaderOperations.GetConversion(from, to));
            }

            default:
            {
                // The components of the arguments, in order, are the components of the value
                var arguments = call.Arguments.ConvertAll(CompileValue).ToArray();
                var register = AddResult(type.ComponentCount, work: 1);
                AddSmallCopies(arguments.Select(static argument => argument.Type.ComponentCount));
                return new ShaderValue(register, type, (execution, mask) =>
                {
                    var offset = 0;
                    foreach (var argument in arguments)
                    {
                        argument.Run(execution, mask);
                        var count = argument.Type.ComponentCount;
                        CopyComponents(execution, mask, argument.Register, 0, register, offset, count);
                        offset += count;
                    }
                });
            }
        }
    }
}
