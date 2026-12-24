using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class ShaderCompiler
{
    private ShaderValue CompileBuiltin(WgslBuiltinCallTarget target, WgslCallExpression call)
    {
        var function = target.Function;
        var name = function.Name;
        var resultType = target.ReturnType;
        switch (name)
        {
            case "storageBarrier" or "workgroupBarrier" or "textureBarrier":
                // A batch runs a whole workgroup in lockstep: the statements before the barrier already ran for all the invocations
                return new ShaderValue(AddResult(1, work: 1), WgslScalarType.Bool, static (_, _) => { });

            case "workgroupUniformLoad":
            {
                var pointer = CompileValue(call.Arguments[0]);
                return Load(pointer, resultType!);
            }

            case "arrayLength":
                return CompileArrayLength(call);

            case "bufferView" or "bufferArrayView":
                return CompileBufferView(call, target.TemplateType!);

            case "bufferLength":
                return CompileBufferLength(call);

            case "select":
                return CompileSelect(call, resultType!);

            case "all" or "any":
                return CompileReduceBool(CompileValue(call.Arguments[0]), name == "all");

            case "dot":
                return CompileDot(CompileValue(call.Arguments[0]), CompileValue(call.Arguments[1]), resultType!);

            case "faceForward":
                return CompileFaceForward(CompileValue(call.Arguments[0]), CompileValue(call.Arguments[1]), CompileValue(call.Arguments[2]));

            case "reflect":
                return CompileReflect(CompileValue(call.Arguments[0]), CompileValue(call.Arguments[1]));

            case "cross":
                return CompileCross(CompileValue(call.Arguments[0]), CompileValue(call.Arguments[1]));

            case "length":
                return CompileLength(CompileValue(call.Arguments[0]), resultType!);

            case "distance":
            {
                var left = CompileValue(call.Arguments[0]);
                var right = CompileValue(call.Arguments[1]);
                var difference = CompileBinary(WgslBinaryOperator.Subtract, left, right, left.Type, shortCircuit: false);
                return CompileLength(difference, resultType!);
            }

            case "normalize":
            {
                var value = CompileValue(call.Arguments[0]);
                var length = CompileLength(value, value.Type.ScalarType!);
                return CompileBinary(WgslBinaryOperator.Divide, value, length, resultType!, shortCircuit: false);
            }

            // A bitcast keeps the bits: the registers of the f16 values hold f32 values, which are repacked two by 32-bit word
            case "bitcast" when (!UsesHalf(call.Arguments[0].Type!) && !UsesHalf(resultType!)) || ValueType(call.Arguments[0].Type!).Equals(resultType):
            {
                var value = CompileValue(call.Arguments[0]);
                return value with { Type = resultType! };
            }

            case "bitcast":
                return CompileHalfBitcast(CompileValue(call.Arguments[0]), resultType!);

            case "atomicLoad" or "atomicStore" or "atomicAdd" or "atomicSub" or "atomicMax" or "atomicMin" or "atomicAnd" or "atomicOr" or "atomicXor" or "atomicExchange" or "atomicCompareExchangeWeak":
                return CompileAtomic(name, call, resultType);

            case "atomicStoreMin" or "atomicStoreMax":
                return CompileAtomicStoreMinMax(name == "atomicStoreMax", call);
        }

        if (name.StartsWith("subgroup", StringComparison.Ordinal) || name.StartsWith("quad", StringComparison.Ordinal))
            return CompileSubgroup(name, call, resultType!);

        if (name.StartsWith("texture", StringComparison.Ordinal) || name.StartsWith("dpdx", StringComparison.Ordinal) || name.StartsWith("dpdy", StringComparison.Ordinal) || name.StartsWith("fwidth", StringComparison.Ordinal))
            return CompileTextureOrDerivative(target, call);

        var arguments = call.Arguments.ConvertAll(CompileValue).ToArray();
        if (resultType is not null && IsComponentWise(function, target, arguments.Length))
            return CompileComponentWise(function, arguments, resultType);

        if (resultType is not null && CompileComponentFunction(target, arguments) is { } componentFunction)
            return componentFunction;

        return CompileEvaluation(target, arguments);
    }

    /// <summary>
    /// A bitcast from or to f16 values. The result keeps the infinities and the NaNs: the constant evaluator rejects them, but a
    /// value that is not finite is an indeterminate value at runtime (https://gpuweb.github.io/gpuweb/wgsl/#bitcast-builtin).
    /// </summary>
    private ShaderValue CompileHalfBitcast(ShaderValue value, WgslType resultType)
    {
        var sourceIsHalf = UsesHalf(value.Type);
        var targetIsHalf = UsesHalf(resultType);
        var sourceCount = value.Type.ComponentCount;
        var count = resultType.ComponentCount;
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            value.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[value.Register];
            var result = execution.Registers[register];
            Span<byte> bytes = stackalloc byte[16];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                for (var c = 0; c < sourceCount; c++)
                {
                    var bits = source[(c * lanes) + lane];
                    if (sourceIsHalf)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteHalfLittleEndian(bytes[(c * 2)..], (Half)ShaderOperations.ToSingle(bits));
                    }
                    else
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes[(c * 4)..], bits);
                    }
                }

                for (var c = 0; c < count; c++)
                {
                    result[(c * lanes) + lane] = targetIsHalf
                        ? ShaderOperations.FromSingle((float)System.Buffers.Binary.BinaryPrimitives.ReadHalfLittleEndian(bytes[(c * 2)..]))
                        : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes[(c * 4)..]);
                }
            }
        });
    }

    private static bool UsesHalf(WgslType type) => ValueType(type).ScalarType?.Kind == WgslScalarKind.F16;

    private static WgslType ValueType(WgslType type) => type switch
    {
        WgslReferenceType reference => reference.StoreType,
        WgslSwizzleViewType view => view.ValueType,
        _ => type,
    };

    /// <summary>The functions whose native implementation applies to each component, with parameters of the type of the result.</summary>
    private static bool IsComponentWise(WgslBuiltinFunction function, WgslBuiltinCallTarget target, int argumentCount)
    {
        if (target.ReturnType!.ScalarType is not { } element || element.Kind == WgslScalarKind.Bool)
            return false;

        if (target.ParameterTypes.Any(type => type.ScalarType != element || type is WgslMatrixType))
            return false;

        return (argumentCount, element.IsFloat) switch
        {
            (1, true) => function.Float1 is not null,
            (2, true) => function.Float2 is not null,
            (3, true) => function.Float3 is not null,
            (1, false) => function.Int1 is not null,
            (2, false) => function.Int2 is not null,
            (3, false) => function.Int3 is not null,
            _ => false,
        };
    }

    private ShaderValue CompileComponentWise(WgslBuiltinFunction function, ShaderValue[] arguments, WgslType resultType)
    {
        var element = resultType.ScalarType!;
        var kind = element.Kind;
        var isHalf = kind == WgslScalarKind.F16;
        var count = resultType.ComponentCount;
        var scalars = Array.ConvertAll(arguments, static argument => argument.Type.ComponentCount == 1);
        var register = AddResult(count, work: 4);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            foreach (var argument in arguments)
            {
                argument.Run(execution, mask);
            }

            var lanes = execution.Lanes;
            var result = execution.Registers[register];
            var a = execution.Registers[arguments[0].Register];
            var b = arguments.Length > 1 ? execution.Registers[arguments[1].Register] : a;
            var c = arguments.Length > 2 ? execution.Registers[arguments[2].Register] : a;
            for (var component = 0; component < count; component++)
            {
                var offset = component * lanes;
                var aOffset = scalars[0] ? 0 : offset;
                var bOffset = arguments.Length > 1 && !scalars[1] ? offset : 0;
                var cOffset = arguments.Length > 2 && !scalars[2] ? offset : 0;
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    var x = a[aOffset + lane];
                    var y = b[bOffset + lane];
                    var z = c[cOffset + lane];
                    if (element.IsFloat)
                    {
                        var value = arguments.Length switch
                        {
                            1 => function.Float1!(ShaderOperations.ToSingle(x)),
                            2 => function.Float2!(ShaderOperations.ToSingle(x), ShaderOperations.ToSingle(y)),
                            _ => function.Float3!(ShaderOperations.ToSingle(x), ShaderOperations.ToSingle(y), ShaderOperations.ToSingle(z)),
                        };

                        result[offset + lane] = ShaderOperations.FromDouble(value, isHalf);
                    }
                    else
                    {
                        var value = arguments.Length switch
                        {
                            1 => function.Int1!(ShaderOperations.ToInt64(x, kind), kind),
                            2 => function.Int2!(ShaderOperations.ToInt64(x, kind), ShaderOperations.ToInt64(y, kind), kind),
                            _ => function.Int3!(ShaderOperations.ToInt64(x, kind), ShaderOperations.ToInt64(y, kind), ShaderOperations.ToInt64(z, kind), kind),
                        };

                        result[offset + lane] = unchecked((uint)value);
                    }
                }
            }
        });
    }

    /// <summary>
    /// A function of the components of the arguments, one after the other. As with the constant evaluation, the result is zero when the
    /// function returns false, or when a floating point component is not finite.
    /// </summary>
    private delegate bool ComponentFunction(ReadOnlySpan<double> arguments, Span<double> result);

    /// <summary>
    /// The functions that are not component-wise, on the registers: a fragment shader calls them for each pixel, so they must not
    /// allocate. The results are the ones of the constant evaluation (see <see cref="CompileEvaluation"/>).
    /// </summary>
    private ShaderValue? CompileComponentFunction(WgslBuiltinCallTarget target, ShaderValue[] arguments)
    {
        var resultType = target.ReturnType!;
        var count = target.ParameterTypes.Length > 0 ? target.ParameterTypes[0].ComponentCount : 0;
        var isHalf = target.ParameterTypes.Length > 0 && target.ParameterTypes[0].ScalarType?.Kind == WgslScalarKind.F16;
        switch (target.Function.Name)
        {
            case "transpose":
            {
                var type = (WgslMatrixType)resultType;
                return Compile(EvaluationWork / 4, checkFinite: false, (values, result) =>
                {
                    for (var column = 0; column < type.Columns; column++)
                    {
                        for (var row = 0; row < type.Rows; row++)
                        {
                            result[(column * type.Rows) + row] = values[(row * type.Columns) + column];
                        }
                    }

                    return true;
                });
            }

            case "determinant":
            {
                var size = ((WgslMatrixType)target.ParameterTypes[0]).Columns;
                return Compile(EvaluationWork, checkFinite: true, (values, result) =>
                {
                    result[0] = WgslBuiltins.Determinant(values, size);
                    return true;
                });
            }

            case "refract":
                return Compile(EvaluationWork / 2, checkFinite: true, (values, result) =>
                {
                    // Every intermediate result must be representable
                    var isFinite = true;
                    var e1 = values[..count];
                    var e2 = values.Slice(count, count);
                    var eta = values[2 * count];
                    var d = 0.0;
                    for (var c = 0; c < count; c++)
                    {
                        d = Round(d + Round(e2[c] * e1[c], ref isFinite), ref isFinite);
                    }

                    var k = Round(1 - Round(Round(eta * eta, ref isFinite) * Round(1 - Round(d * d, ref isFinite), ref isFinite), ref isFinite), ref isFinite);
                    if (!isFinite || k < 0)
                        return false;

                    var factor = Round(Round(eta * d, ref isFinite) + Math.Sqrt(k), ref isFinite);
                    for (var c = 0; c < count; c++)
                    {
                        result[c] = Round(eta * e1[c], ref isFinite) - Round(factor * e2[c], ref isFinite);
                    }

                    return isFinite;
                });

            case "frexp":
                return Compile(EvaluationWork / 4, checkFinite: true, (values, result) =>
                {
                    for (var c = 0; c < count; c++)
                    {
                        var (fraction, exponent) = WgslBuiltins.Frexp(values[c]);
                        result[c] = fraction;
                        result[count + c] = exponent;
                    }

                    return true;
                });

            case "modf":
                return Compile(EvaluationWork / 4, checkFinite: true, (values, result) =>
                {
                    for (var c = 0; c < count; c++)
                    {
                        var whole = Math.Truncate(values[c]);
                        result[c] = values[c] - whole;
                        result[count + c] = whole;
                    }

                    return true;
                });

            case "extractBits":
            {
                var kind = resultType.ScalarType!.Kind;
                return Compile(EvaluationWork / 4, checkFinite: false, (values, result) =>
                {
                    for (var c = 0; c < count; c++)
                    {
                        result[c] = WgslBuiltins.ExtractBits((long)values[c], (long)values[count], (long)values[count + 1], kind);
                    }

                    return true;
                });
            }

            case "insertBits":
            {
                var kind = resultType.ScalarType!.Kind;
                return Compile(EvaluationWork / 4, checkFinite: false, (values, result) =>
                {
                    for (var c = 0; c < count; c++)
                    {
                        result[c] = WgslBuiltins.InsertBits((long)values[c], (long)values[count + c], (long)values[2 * count], (long)values[(2 * count) + 1], kind);
                    }

                    return true;
                });
            }

            case "dot4U8Packed":
                return Compile(EvaluationWork / 4, checkFinite: false, static (values, result) =>
                {
                    result[0] = WgslPacking.Dot4U8Packed((uint)values[0], (uint)values[1]);
                    return true;
                });

            case "dot4I8Packed":
                return Compile(EvaluationWork / 4, checkFinite: false, static (values, result) =>
                {
                    result[0] = WgslPacking.Dot4I8Packed((uint)values[0], (uint)values[1]);
                    return true;
                });

            case "pack2x16float":
                return Compile(EvaluationWork / 4, checkFinite: false, static (values, result) =>
                {
                    if (Math.Abs(values[0]) > (double)Half.MaxValue || Math.Abs(values[1]) > (double)Half.MaxValue)
                        return false;

                    result[0] = WgslPacking.Pack2x16Float(values);
                    return true;
                });

            default:
                if (target.Function.Pack is { } pack)
                {
                    return Compile(EvaluationWork / 4, checkFinite: false, (values, result) =>
                    {
                        result[0] = pack(values);
                        return true;
                    });
                }

                if (target.Function.Unpack is { } unpack)
                {
                    return Compile(EvaluationWork / 4, checkFinite: true, (values, result) =>
                    {
                        unpack((uint)values[0], result);
                        return true;
                    });
                }

                return null;
        }

        double Round(double value, ref bool isFinite)
        {
            var rounded = isHalf ? (double)(Half)value : (float)value;
            isFinite &= double.IsFinite(rounded);
            return rounded;
        }

        ShaderValue Compile(int work, bool checkFinite, ComponentFunction function)
        {
            var argumentKinds = target.ParameterTypes.SelectMany(GetComponentKinds).ToArray();
            var resultKinds = GetComponentKinds(resultType).ToArray();
            var register = AddResult(resultKinds.Length, work);
            return new ShaderValue(register, resultType, (execution, mask) =>
            {
                foreach (var argument in arguments)
                {
                    argument.Run(execution, mask);
                }

                var lanes = execution.Lanes;
                var result = execution.Registers[register];

                // (the largest arguments are a 4x4 matrix, and two vectors with two scalars)
                Span<double> values = stackalloc double[16];
                Span<double> output = stackalloc double[16];
                values = values[..argumentKinds.Length];
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    var index = 0;
                    foreach (var argument in arguments)
                    {
                        var source = execution.Registers[argument.Register];
                        for (var c = 0; c < argument.Type.ComponentCount; c++)
                        {
                            values[index] = ShaderOperations.ToDouble(source[(c * lanes) + lane], argumentKinds[index]);
                            index++;
                        }
                    }

                    var isValid = function(values, output);
                    for (var c = 0; isValid && c < resultKinds.Length; c++)
                    {
                        var kind = resultKinds[c];
                        if (kind is WgslScalarKind.F32 or WgslScalarKind.F16)
                        {
                            var bits = ShaderOperations.FromDouble(output[c], kind == WgslScalarKind.F16);
                            isValid = !checkFinite || float.IsFinite(ShaderOperations.ToSingle(bits));
                            result[(c * lanes) + lane] = bits;
                        }
                        else
                        {
                            result[(c * lanes) + lane] = unchecked((uint)(long)output[c]);
                        }
                    }

                    for (var c = 0; !isValid && c < resultKinds.Length; c++)
                    {
                        result[(c * lanes) + lane] = 0;
                    }
                }
            });
        }

        static IEnumerable<WgslScalarKind> GetComponentKinds(WgslType type) => type is WgslStructType structure
            ? structure.Members.SelectMany(static member => GetComponentKinds(member.Type))
            : Enumerable.Repeat(type.ScalarType!.Kind, type.ComponentCount);
    }

    /// <summary>Evaluates a built-in function for each lane with its constant evaluation; a result that cannot be represented is zero.</summary>
    private ShaderValue CompileEvaluation(WgslBuiltinCallTarget target, ShaderValue[] arguments)
    {
        var evaluate = target.Function.Evaluate ?? throw new NotSupportedException($"The built-in function '{target.Function.Name}' is not supported");
        var resultType = target.ReturnType!;
        var count = resultType.ComponentCount;
        var parameterTypes = target.ParameterTypes;
        var register = AddResult(count, work: EvaluationWork);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            foreach (var argument in arguments)
            {
                argument.Run(execution, mask);
            }

            var lanes = execution.Lanes;
            var result = execution.Registers[register];
            var values = new WgslConst[arguments.Length];
            var components = new uint[16];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                for (var i = 0; i < arguments.Length; i++)
                {
                    var type = parameterTypes[i];
                    var size = type.ComponentCount;
                    if (components.Length < size)
                    {
                        components = new uint[size];
                    }

                    var source = execution.Registers[arguments[i].Register];
                    for (var c = 0; c < size; c++)
                    {
                        components[c] = source[(c * lanes) + lane];
                    }

                    values[i] = WgslConst.FromComponents(type, components.AsSpan(0, size));
                }

                uint[] output;
                try
                {
                    output = evaluate(values, target).ToComponents();
                }
                catch (Exception ex) when (ex is WgslConstEvalException or ArithmeticException or ArgumentException)
                {
                    // A component that cannot be represented must not change the others: they are evaluated one by one
                    output = target.Function.IsComponentWise && count > 1 ? EvaluateComponents(evaluate, target, values, count) : new uint[count];
                }

                for (var c = 0; c < count && c < output.Length; c++)
                {
                    result[(c * lanes) + lane] = output[c];
                }
            }
        });
    }

    /// <summary>Evaluates a component-wise built-in function on each component of the vector arguments; a component that cannot be represented is zero.</summary>
    private static uint[] EvaluateComponents(Func<WgslConst[], WgslBuiltinCallTarget, WgslConst> evaluate, WgslBuiltinCallTarget target, WgslConst[] values, int count)
    {
        var output = new uint[count];
        var scalarTarget = new WgslBuiltinCallTarget
        {
            Function = target.Function,
            ParameterTypes = Array.ConvertAll(target.ParameterTypes, type => (WgslType)type.ScalarType!),
            ReturnType = target.ReturnType!.ScalarType,
        };

        var scalars = new WgslConst[values.Length];
        for (var c = 0; c < count; c++)
        {
            for (var i = 0; i < values.Length; i++)
            {
                scalars[i] = values[i] is WgslCompositeConst composite ? composite.Elements[c] : values[i];
            }

            try
            {
                output[c] = evaluate(scalars, scalarTarget).ToComponents()[0];
            }
            catch (Exception ex) when (ex is WgslConstEvalException or ArithmeticException or ArgumentException)
            {
                output[c] = 0;
            }
        }

        return output;
    }

    private ShaderValue CompileSelect(WgslCallExpression call, WgslType resultType)
    {
        var whenFalse = CompileValue(call.Arguments[0]);
        var whenTrue = CompileValue(call.Arguments[1]);
        var condition = CompileValue(call.Arguments[2]);
        var count = resultType.ComponentCount;
        var scalarCondition = condition.Type.ComponentCount == 1;
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            whenFalse.Run(execution, mask);
            whenTrue.Run(execution, mask);
            condition.Run(execution, mask);
            var lanes = execution.Lanes;
            var f = execution.Registers[whenFalse.Register];
            var t = execution.Registers[whenTrue.Register];
            var conditions = execution.Registers[condition.Register];
            var result = execution.Registers[register];
            for (var c = 0; c < count; c++)
            {
                var offset = c * lanes;
                var conditionOffset = scalarCondition ? 0 : offset;
                foreach (var lane in ShaderMask.Lanes(mask))
                {
                    result[offset + lane] = conditions[conditionOffset + lane] != 0 ? t[offset + lane] : f[offset + lane];
                }
            }
        });
    }

    private ShaderValue CompileReduceBool(ShaderValue value, bool all)
    {
        var count = value.Type.ComponentCount;
        var register = AddResult(1, work: 2);
        return new ShaderValue(register, WgslScalarType.Bool, (execution, mask) =>
        {
            value.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[value.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var any = false;
                var every = true;
                for (var c = 0; c < count; c++)
                {
                    var component = source[(c * lanes) + lane] != 0;
                    any |= component;
                    every &= component;
                }

                result[lane] = (all ? every : any) ? 1u : 0u;
            }
        });
    }

    private ShaderValue CompileDot(ShaderValue left, ShaderValue right, WgslType resultType)
    {
        var kind = resultType.ScalarType!.Kind;
        var count = left.Type.ComponentCount;
        var register = AddResult(1, work: 2 * count);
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
                if (kind is WgslScalarKind.F32 or WgslScalarKind.F16)
                {
                    var sum = 0.0;
                    for (var c = 0; c < count; c++)
                    {
                        sum += (double)ShaderOperations.ToSingle(a[(c * lanes) + lane]) * ShaderOperations.ToSingle(b[(c * lanes) + lane]);
                    }

                    result[lane] = ShaderOperations.FromDouble(sum, kind == WgslScalarKind.F16);
                }
                else
                {
                    var sum = 0u;
                    for (var c = 0; c < count; c++)
                    {
                        sum = unchecked(sum + (a[(c * lanes) + lane] * b[(c * lanes) + lane]));
                    }

                    result[lane] = sum;
                }
            }
        });
    }

    /// <summary>
    /// faceForward(e1, e2, e3) returns e1 when dot(e2, e3) is negative, -e1 otherwise. The dot product can overflow at runtime: the
    /// constant evaluator rejects it, but the result is still e1 or -e1 (https://gpuweb.github.io/gpuweb/wgsl/#faceForward-builtin).
    /// </summary>
    private ShaderValue CompileFaceForward(ShaderValue e1, ShaderValue e2, ShaderValue e3)
    {
        var dot = CompileDot(e2, e3, e1.Type.ScalarType!);
        var count = e1.Type.ComponentCount;
        var register = AddResult(count, work: 2);
        return new ShaderValue(register, e1.Type, (execution, mask) =>
        {
            e1.Run(execution, mask);
            dot.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[e1.Register];
            var products = execution.Registers[dot.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                // The registers of the f16 values hold f32 values: flipping the sign bit negates both
                var sign = ShaderOperations.ToSingle(products[lane]) < 0 ? 0u : 0x8000_0000u;
                for (var c = 0; c < count; c++)
                {
                    result[(c * lanes) + lane] = source[(c * lanes) + lane] ^ sign;
                }
            }
        });
    }

    /// <summary>reflect(e1, e2) is e1 - 2 * dot(e2, e1) * e2 (https://gpuweb.github.io/gpuweb/wgsl/#reflect-builtin).</summary>
    private ShaderValue CompileReflect(ShaderValue e1, ShaderValue e2)
    {
        var count = e1.Type.ComponentCount;
        return CompileVectorFunction(e1, e2, work: 4, (a, b, result) =>
        {
            var dot = 0.0;
            for (var c = 0; c < count; c++)
            {
                dot += b[c] * a[c];
            }

            for (var c = 0; c < count; c++)
            {
                result[c] = a[c] - (2 * dot * b[c]);
            }
        });
    }

    /// <summary>cross(e1, e2) (https://gpuweb.github.io/gpuweb/wgsl/#cross-builtin): the products are rounded to the type of the components.</summary>
    private ShaderValue CompileCross(ShaderValue e1, ShaderValue e2)
    {
        var isHalf = e1.Type.ScalarType!.Kind == WgslScalarKind.F16;
        double Multiply(double x, double y) => ShaderOperations.ToSingle(ShaderOperations.FromDouble(x * y, isHalf));
        return CompileVectorFunction(e1, e2, work: 4, (a, b, result) =>
        {
            result[0] = Multiply(a[1], b[2]) - Multiply(a[2], b[1]);
            result[1] = Multiply(a[2], b[0]) - Multiply(a[0], b[2]);
            result[2] = Multiply(a[0], b[1]) - Multiply(a[1], b[0]);
        });
    }

    private delegate void VectorFunction(ReadOnlySpan<double> e1, ReadOnlySpan<double> e2, Span<double> result);

    /// <summary>
    /// A function of two floating point vectors of the type of the result. As with the constant evaluation, the result is zero
    /// when one of its components cannot be represented.
    /// </summary>
    private ShaderValue CompileVectorFunction(ShaderValue e1, ShaderValue e2, int work, VectorFunction function)
    {
        var isHalf = e1.Type.ScalarType!.Kind == WgslScalarKind.F16;
        var count = e1.Type.ComponentCount;
        var register = AddResult(count, work);
        return new ShaderValue(register, e1.Type, (execution, mask) =>
        {
            e1.Run(execution, mask);
            e2.Run(execution, mask);
            var lanes = execution.Lanes;
            var left = execution.Registers[e1.Register];
            var right = execution.Registers[e2.Register];
            var result = execution.Registers[register];
            Span<double> a = stackalloc double[4];
            Span<double> b = stackalloc double[4];
            Span<double> values = stackalloc double[4];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                for (var c = 0; c < count; c++)
                {
                    a[c] = ShaderOperations.ToSingle(left[(c * lanes) + lane]);
                    b[c] = ShaderOperations.ToSingle(right[(c * lanes) + lane]);
                }

                function(a, b, values);
                var isFinite = true;
                for (var c = 0; c < count; c++)
                {
                    var bits = ShaderOperations.FromDouble(values[c], isHalf);
                    isFinite &= float.IsFinite(ShaderOperations.ToSingle(bits));
                    result[(c * lanes) + lane] = bits;
                }

                for (var c = 0; !isFinite && c < count; c++)
                {
                    result[(c * lanes) + lane] = 0;
                }
            }
        });
    }

    private ShaderValue CompileLength(ShaderValue value, WgslType resultType)
    {
        var isHalf = resultType.ScalarType!.Kind == WgslScalarKind.F16;
        var count = value.Type.ComponentCount;
        var register = AddResult(1, work: 2 * count);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            value.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[value.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var sum = 0.0;
                for (var c = 0; c < count; c++)
                {
                    var component = (double)ShaderOperations.ToSingle(source[(c * lanes) + lane]);
                    sum += component * component;
                }

                result[lane] = ShaderOperations.FromDouble(Math.Sqrt(sum), isHalf);
            }
        });
    }

    /// <summary><c>arrayLength</c>: the number of elements of a runtime-sized array, from the size of the binding.</summary>
    private ShaderValue CompileArrayLength(WgslCallExpression call)
    {
        var pointer = CompileValue(call.Arguments[0]);
        var array = (WgslArrayType)((WgslPointerType)call.Arguments[0].Type!).StoreType;
        var stride = (uint)WgslLayout.StrideOf(array);
        var hasEnd = pointer.Type.ComponentCount == 3;
        var register = AddResult(1, work: 2);
        return new ShaderValue(register, WgslScalarType.U32, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var size = GetPointerEnd(execution, source, lane, hasEnd);
                var offset = source[lanes + lane];
                result[lane] = size > offset && offset != uint.MaxValue ? (size - offset) / stride : 0;
            }
        });
    }

    /// <summary>
    /// <c>bufferView</c> and <c>bufferArrayView</c> (https://gpuweb.github.io/gpuweb/wgsl/#buffer-view-builtin-functions): a pointer
    /// at an offset of the buffer, aligned down, whose end is the end of the buffer or the offset plus the size; the pointer is
    /// invalid when the view does not fit in the buffer.
    /// </summary>
    private ShaderValue CompileBufferView(WgslCallExpression call, WgslType viewType)
    {
        var pointer = CompileValue(call.Arguments[0]);
        var offsetValue = CompileValue(call.Arguments[1]);
        var sizeValue = call.Arguments.Count > 2 ? CompileValue(call.Arguments[2]) : null;
        var minSize = (ulong)WgslLayout.MinTypeSizeOf(viewType);
        var alignment = (uint)WgslLayout.AlignOf(viewType);
        var arrayOffset = (ulong)WgslLayout.ArrayOffsetOf(viewType);
        var stride = WgslLayout.RuntimeSizedArrayOf(viewType) is { } array ? (ulong)WgslLayout.StrideOf(array) : 1;
        var resultType = new WgslPointerType(((WgslPointerType)pointer.Type).AddressSpace, viewType, ((WgslPointerType)pointer.Type).AccessMode);
        var hasEnd = resultType.ComponentCount == 3;
        var register = AddResult(resultType.ComponentCount, work: 2);
        return new ShaderValue(register, resultType, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            offsetValue.Run(execution, mask);
            sizeValue?.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var offsets = execution.Registers[offsetValue.Register];
            var sizes = sizeValue is null ? null : execution.Registers[sizeValue.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var root = source[lane];
                var start = source[lanes + lane];
                var end = (ulong)GetPointerEnd(execution, source, lane, hasEnd: true);
                var offset = (ulong)(offsets[lane] & ~(alignment - 1));
                var valid = start != uint.MaxValue && end >= start;
                ulong viewEnd = end;
                if (sizes is not null)
                {
                    var size = (ulong)sizes[lane];
                    size = size >= arrayOffset ? ((size - arrayOffset) / stride * stride) + arrayOffset : size;
                    valid &= size >= minSize && start + offset + size <= end;
                    viewEnd = start + offset + size;
                }
                else
                {
                    valid &= start + offset + minSize <= end;
                }

                result[lane] = root;
                result[lanes + lane] = valid ? (uint)(start + offset) : uint.MaxValue;
                if (hasEnd)
                {
                    result[(2 * lanes) + lane] = valid ? (uint)viewEnd : 0;
                }
            }
        });
    }

    /// <summary><c>bufferLength</c>: the bytes of the buffer, the smallest buffer of the call stack.</summary>
    private ShaderValue CompileBufferLength(WgslCallExpression call)
    {
        var pointer = CompileValue(call.Arguments[0]);
        var register = AddResult(1, work: 2);
        return new ShaderValue(register, WgslScalarType.U32, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            var lanes = execution.Lanes;
            var source = execution.Registers[pointer.Register];
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var start = source[lanes + lane];
                var end = GetPointerEnd(execution, source, lane, hasEnd: true);
                result[lane] = start != uint.MaxValue && end > start ? end - start : 0;
            }
        });
    }

    /// <summary>
    /// atomicStoreMin and atomicStoreMax on an <c>atomic&lt;vec2&lt;u32&gt;&gt;</c>: the minimum or the maximum of the 64-bit unsigned
    /// integers whose component 0 holds the 32 least significant bits (https://gpuweb.github.io/gpuweb/wgsl/#atomic-store-min-max).
    /// </summary>
    private ShaderValue CompileAtomicStoreMinMax(bool max, WgslCallExpression call)
    {
        var pointer = CompileValue(call.Arguments[0]);
        var value = CompileValue(call.Arguments[1]);
        return new ShaderValue(AddResult(1, work: AtomicWork), WgslScalarType.Bool, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            value.Run(execution, mask);
            var lanes = execution.Lanes;
            var pointers = execution.Registers[pointer.Register];
            var values = execution.Registers[value.Register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var root = execution.Roots[pointers[lane]];
                var offset = pointers[lanes + lane];
                var address = offset == uint.MaxValue ? -1 : root.GetAddress(lane, offset, 8);
                if (address < 0 || !root.IsWritable || root.LaneStride == 0 && ShaderMask.Contains(execution.Helpers, lane))
                    continue;

                var candidate = ((ulong)values[lanes + lane] << 32) | values[lane];
                lock (root)
                {
                    var data = root.Data.AsSpan(address, 8);
                    var current = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data);
                    if (max ? candidate > current : candidate < current)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(data, candidate);
                    }
                }
            }
        });
    }

    /// <summary>The atomic functions: the lanes run one after the other, the roots shared by the batches are locked.</summary>
    private ShaderValue CompileAtomic(string name, WgslCallExpression call, WgslType? resultType)
    {
        var pointer = CompileValue(call.Arguments[0]);
        var atomic = (WgslAtomicType)((WgslPointerType)call.Arguments[0].Type!).StoreType;
        var signed = atomic.Element.Kind == WgslScalarKind.I32;
        var arguments = call.Arguments.Skip(1).Select(CompileValue).ToArray();
        var register = AddResult(resultType?.ComponentCount ?? 1, work: AtomicWork);
        Func<uint, uint, uint>? operation = name switch
        {
            "atomicAdd" => static (current, value) => unchecked(current + value),
            "atomicSub" => static (current, value) => unchecked(current - value),
            "atomicMax" => signed ? static (current, value) => (uint)Math.Max((int)current, (int)value) : Math.Max,
            "atomicMin" => signed ? static (current, value) => (uint)Math.Min((int)current, (int)value) : Math.Min,
            "atomicAnd" => static (current, value) => current & value,
            "atomicOr" => static (current, value) => current | value,
            "atomicXor" => static (current, value) => current ^ value,
            "atomicExchange" or "atomicStore" => static (_, value) => value,
            _ => null,
        };

        return new ShaderValue(register, resultType ?? WgslScalarType.Bool, (execution, mask) =>
        {
            pointer.Run(execution, mask);
            foreach (var argument in arguments)
            {
                argument.Run(execution, mask);
            }

            var lanes = execution.Lanes;
            var pointers = execution.Registers[pointer.Register];
            var values = arguments.Length > 0 ? execution.Registers[arguments[0].Register] : null;
            var comparands = arguments.Length > 1 ? execution.Registers[arguments[1].Register] : null;
            var result = execution.Registers[register];
            foreach (var lane in ShaderMask.Lanes(mask))
            {
                var root = execution.Roots[pointers[lane]];
                var offset = pointers[lanes + lane];
                var address = offset == uint.MaxValue ? -1 : root.GetAddress(lane, offset, 4);
                var writable = address >= 0 && root.IsWritable && !(root.LaneStride == 0 && ShaderMask.Contains(execution.Helpers, lane));

                // An aligned atomic is updated with an interlocked operation: the workgroups run in parallel, and a lock taken
                // for each lane serialized the workgroups that update the same buffer (an unaligned one, which the layout
                // rules of WGSL do not produce, is still locked: an interlocked operation needs an aligned address)
                if (BitConverter.IsLittleEndian && address >= 0 && (address & 3) == 0)
                {
                    // GetAddress checked that the 4 bytes are in the range of the root. The 64-bit atomicStoreMin/Max, which
                    // locks the root, never accesses these bytes: WGSL accepts an atomic<vec2u> only in these functions, a
                    // bufferView cannot contain an atomic, and the writable bindings of a dispatch cannot overlap
                    unsafe
                    {
                        RunInterlocked(ref Unsafe.As<byte, uint>(ref root.Data[address]), lane, lanes, writable, operation, values, comparands, result);
                    }

                    continue;
                }

                lock (root)
                {
                    var current = address >= 0 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(root.Data.AsSpan(address)) : 0u;
                    uint next;
                    if (operation is not null)
                    {
                        next = operation(current, values![lane]);
                        result[lane] = current;
                    }
                    else if (comparands is not null)
                    {
                        // atomicCompareExchangeWeak(p, cmp, value): { old_value, exchanged }
                        var exchanged = current == values![lane];
                        next = exchanged ? comparands[lane] : current;
                        result[lane] = current;
                        result[lanes + lane] = exchanged && writable ? 1u : 0u;
                    }
                    else
                    {
                        next = current;
                        result[lane] = current;
                    }

                    if (writable && next != current)
                    {
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(root.Data.AsSpan(address), next);
                    }
                }
            }
        });
    }

    /// <summary>An atomic function on an aligned 32-bit value, as the locked steps of <see cref="CompileAtomic"/>.</summary>
    private static void RunInterlocked(ref uint cell, int lane, int lanes, bool writable, Func<uint, uint, uint>? operation, uint[]? values, uint[]? comparands, uint[] result)
    {
        if (operation is not null)
        {
            var current = Volatile.Read(ref cell);
            if (writable)
            {
                while (true)
                {
                    var next = operation(current, values![lane]);
                    if (next == current)
                        break;

                    var original = Interlocked.CompareExchange(ref cell, next, current);
                    if (original == current)
                        break;

                    current = original;
                }
            }

            result[lane] = current;
        }
        else if (comparands is not null)
        {
            // atomicCompareExchangeWeak(p, cmp, value): { old_value, exchanged }
            var expected = values![lane];
            var current = writable ? Interlocked.CompareExchange(ref cell, comparands[lane], expected) : Volatile.Read(ref cell);
            result[lane] = current;
            result[lanes + lane] = current == expected && writable ? 1u : 0u;
        }
        else
        {
            result[lane] = Volatile.Read(ref cell);
        }
    }
}
