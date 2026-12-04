using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Glsl;

internal sealed partial class GlslCodeGenerator
{
    private GlslValue CompileBuiltin(GlslBuiltinCallExpression call)
    {
        var overload = call.Builtin;
        if (overload.Texture != GlslTextureFlags.None)
            return CompileTexture(call);

        var name = overload.Name;
        if (name == "modf")
            return CompileModf(call);

        var arguments = call.Arguments.Select(Compile).ToArray();
        Action? pre = null;
        foreach (var argument in arguments)
            pre = Combine(pre, argument.Eval);

        var type = call.Type;
        if (name is "floatBitsToInt" or "floatBitsToUint" or "intBitsToFloat" or "uintBitsToFloat")
            return new GlslValue(pre, arguments[0].Address, type);

        var action = EmitBuiltin(name, arguments, type, out var destination);
        return new GlslValue(Combine(pre, action), destination, type);
    }

    private Action EmitBuiltin(string name, GlslValue[] arguments, GlslType type, out int destination)
    {
        var machine = _machine;
        var d = destination = Allocate(type.SlotCount);
        var n = type.SlotCount;
        var a = arguments.Length > 0 ? arguments[0].Address : 0;
        var b = arguments.Length > 1 ? arguments[1].Address : 0;
        var c = arguments.Length > 2 ? arguments[2].Address : 0;
        var sa = arguments.Length > 0 && arguments[0].Type.IsScalar ? 0 : 1;
        var sb = arguments.Length > 1 && arguments[1].Type.IsScalar ? 0 : 1;
        var sc = arguments.Length > 2 && arguments[2].Type.IsScalar ? 0 : 1;
        var argumentType = arguments.Length > 0 ? arguments[0].Type : GlslType.Float;
        var size = argumentType.ComponentCount;
        var baseType = argumentType.BaseType;

        Action Map1(Func<float, float> f) => () =>
        {
            var m = machine.Memory;
            for (var i = 0; i < n; i++)
                m[d + i] = f(m[a + i]);
        };

        Action Map2(Func<float, float, float> f) => () =>
        {
            var m = machine.Memory;
            for (var i = 0; i < n; i++)
                m[d + i] = f(m[a + (i * sa)], m[b + (i * sb)]);
        };

        Action Map3(Func<float, float, float, float> f) => () =>
        {
            var m = machine.Memory;
            for (var i = 0; i < n; i++)
                m[d + i] = f(m[a + (i * sa)], m[b + (i * sb)], m[c + (i * sc)]);
        };

        Action Reduce(Func<float[], int, int, float> f) => () =>
        {
            var m = machine.Memory;
            m[d] = f(m, a, b);
        };

        Action Compare(Func<float, float, bool> floats, Func<int, int, bool> ints, Func<uint, uint, bool> uints) => baseType switch
        {
            GlslBaseType.Float => () =>
            {
                var m = machine.Memory;
                for (var i = 0; i < n; i++)
                    m[d + i] = GlslBits.B(floats(m[a + i], m[b + i]));
            },
            GlslBaseType.UInt => () =>
            {
                var m = machine.Memory;
                for (var i = 0; i < n; i++)
                    m[d + i] = GlslBits.B(uints(GlslBits.U(m[a + i]), GlslBits.U(m[b + i])));
            },
            _ => () =>
            {
                var m = machine.Memory;
                for (var i = 0; i < n; i++)
                    m[d + i] = GlslBits.B(ints(GlslBits.I(m[a + i]), GlslBits.I(m[b + i])));
            },
        };

        switch (name)
        {
            case "radians":
                return Map1(x => x * (MathF.PI / 180f));
            case "degrees":
                return Map1(x => x * (180f / MathF.PI));
            case "sin":
                return Map1(MathF.Sin);
            case "cos":
                return Map1(MathF.Cos);
            case "tan":
                return Map1(MathF.Tan);
            case "asin":
                return Map1(MathF.Asin);
            case "acos":
                return Map1(MathF.Acos);
            case "atan":
                return arguments.Length == 1 ? Map1(MathF.Atan) : Map2(MathF.Atan2);
            case "sinh":
                return Map1(MathF.Sinh);
            case "cosh":
                return Map1(MathF.Cosh);
            case "tanh":
                return Map1(MathF.Tanh);
            case "asinh":
                return Map1(MathF.Asinh);
            case "acosh":
                return Map1(MathF.Acosh);
            case "atanh":
                return Map1(MathF.Atanh);
            case "pow":
                return Map2(MathF.Pow);
            case "exp":
                return Map1(MathF.Exp);
            case "log":
                return Map1(MathF.Log);
            case "exp2":
                return Map1(x => MathF.Pow(2f, x));
            case "log2":
                return Map1(MathF.Log2);
            case "sqrt":
                return Map1(MathF.Sqrt);
            case "inversesqrt":
                return Map1(x => 1f / MathF.Sqrt(x));
            case "abs":
                return baseType == GlslBaseType.Int ? Map1(AbsInt) : Map1(MathF.Abs);
            case "sign":
                return baseType == GlslBaseType.Int ? Map1(x => GlslBits.F(Math.Sign(GlslBits.I(x)))) : Map1(x => x > 0 ? 1f : x < 0 ? -1f : 0f);
            case "floor":
                return Map1(MathF.Floor);
            case "ceil":
                return Map1(MathF.Ceiling);
            case "fract":
                return Map1(x => x - MathF.Floor(x));
            case "trunc":
                return Map1(MathF.Truncate);
            case "round":
                return Map1(x => MathF.Round(x, MidpointRounding.AwayFromZero));
            case "roundEven":
                return Map1(x => MathF.Round(x, MidpointRounding.ToEven));
            case "mod":
                return Map2((x, y) => x - (y * MathF.Floor(x / y)));
            case "min":
                return baseType switch
                {
                    GlslBaseType.Int => Map2((x, y) => GlslBits.F(Math.Min(GlslBits.I(x), GlslBits.I(y)))),
                    GlslBaseType.UInt => Map2((x, y) => GlslBits.F(Math.Min(GlslBits.U(x), GlslBits.U(y)))),
                    _ => Map2((x, y) => y < x ? y : x),
                };
            case "max":
                return baseType switch
                {
                    GlslBaseType.Int => Map2((x, y) => GlslBits.F(Math.Max(GlslBits.I(x), GlslBits.I(y)))),
                    GlslBaseType.UInt => Map2((x, y) => GlslBits.F(Math.Max(GlslBits.U(x), GlslBits.U(y)))),
                    _ => Map2((x, y) => x < y ? y : x),
                };
            case "clamp":
                return baseType switch
                {
                    GlslBaseType.Int => Map3((x, lo, hi) => GlslBits.F(Math.Min(Math.Max(GlslBits.I(x), GlslBits.I(lo)), GlslBits.I(hi)))),
                    GlslBaseType.UInt => Map3((x, lo, hi) => GlslBits.F(Math.Min(Math.Max(GlslBits.U(x), GlslBits.U(lo)), GlslBits.U(hi)))),
                    _ => Map3((x, lo, hi) => MathF.Min(MathF.Max(x, lo), hi)),
                };
            case "mix":
                if (arguments[2].Type.BaseType == GlslBaseType.Bool)
                    return Map3((x, y, s) => GlslBits.IsTrue(s) ? y : x);

                return Map3((x, y, s) => (x * (1f - s)) + (y * s));
            case "step":
                return Map2((edge, x) => x < edge ? 0f : 1f);
            case "smoothstep":
                return Map3((edge0, edge1, x) =>
                {
                    var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
                    return t * t * (3f - (2f * t));
                });
            case "isnan":
                return Map1(x => GlslBits.B(float.IsNaN(x)));
            case "isinf":
                return Map1(x => GlslBits.B(float.IsInfinity(x)));
            case "packSnorm2x16":
                return Reduce((m, x, _) => GlslBits.F(PackSnorm(m[x]) | (PackSnorm(m[x + 1]) << 16)));
            case "packUnorm2x16":
                return Reduce((m, x, _) => GlslBits.F(PackUnorm(m[x]) | (PackUnorm(m[x + 1]) << 16)));
            case "packHalf2x16":
                return Reduce((m, x, _) => GlslBits.F((uint)(ushort)BitConverter.HalfToInt16Bits((Half)m[x]) | ((uint)(ushort)BitConverter.HalfToInt16Bits((Half)m[x + 1]) << 16)));
            case "unpackSnorm2x16":
                return () =>
                {
                    var m = machine.Memory;
                    var p = GlslBits.U(m[a]);
                    m[d] = Math.Clamp((short)(p & 0xFFFF) / 32767f, -1f, 1f);
                    m[d + 1] = Math.Clamp((short)(p >> 16) / 32767f, -1f, 1f);
                };
            case "unpackUnorm2x16":
                return () =>
                {
                    var m = machine.Memory;
                    var p = GlslBits.U(m[a]);
                    m[d] = (p & 0xFFFF) / 65535f;
                    m[d + 1] = (p >> 16) / 65535f;
                };
            case "unpackHalf2x16":
                return () =>
                {
                    var m = machine.Memory;
                    var p = GlslBits.U(m[a]);
                    m[d] = (float)BitConverter.Int16BitsToHalf((short)(p & 0xFFFF));
                    m[d + 1] = (float)BitConverter.Int16BitsToHalf((short)(p >> 16));
                };
            case "length":
                return Reduce((m, x, _) => MathF.Sqrt(Dot(m, x, x, size)));
            case "distance":
                return Reduce((m, x, y) =>
                {
                    var sum = 0f;
                    for (var i = 0; i < size; i++)
                    {
                        var delta = m[x + i] - m[y + i];
                        sum += delta * delta;
                    }

                    return MathF.Sqrt(sum);
                });
            case "dot":
                return Reduce((m, x, y) => Dot(m, x, y, size));
            case "cross":
                return () =>
                {
                    var m = machine.Memory;
                    float x0 = m[a], x1 = m[a + 1], x2 = m[a + 2], y0 = m[b], y1 = m[b + 1], y2 = m[b + 2];
                    m[d] = (x1 * y2) - (y1 * x2);
                    m[d + 1] = (x2 * y0) - (y2 * x0);
                    m[d + 2] = (x0 * y1) - (y0 * x1);
                };
            case "normalize":
                return () =>
                {
                    var m = machine.Memory;
                    var length = MathF.Sqrt(Dot(m, a, a, n));
                    for (var i = 0; i < n; i++)
                        m[d + i] = m[a + i] / length;
                };
            case "faceforward":
                return () =>
                {
                    var m = machine.Memory;
                    var sign = Dot(m, c, b, n) < 0 ? 1f : -1f;
                    for (var i = 0; i < n; i++)
                        m[d + i] = sign * m[a + i];
                };
            case "reflect":
                return () =>
                {
                    var m = machine.Memory;
                    var dot = Dot(m, b, a, n);
                    for (var i = 0; i < n; i++)
                        m[d + i] = m[a + i] - (2f * dot * m[b + i]);
                };
            case "refract":
                return () =>
                {
                    var m = machine.Memory;
                    var eta = m[c];
                    var dot = Dot(m, b, a, n);
                    var k = 1f - (eta * eta * (1f - (dot * dot)));
                    for (var i = 0; i < n; i++)
                        m[d + i] = k < 0 ? 0f : (eta * m[a + i]) - (((eta * dot) + MathF.Sqrt(k)) * m[b + i]);
                };
            case "matrixCompMult":
                return Map2((x, y) => x * y);
            case "outerProduct":
                {
                    var rows = arguments[0].Type.Rows;
                    var columns = arguments[1].Type.Rows;
                    return () =>
                    {
                        var m = machine.Memory;
                        for (var col = 0; col < columns; col++)
                        {
                            for (var row = 0; row < rows; row++)
                                m[d + (col * rows) + row] = m[a + row] * m[b + col];
                        }
                    };
                }

            case "transpose":
                {
                    var rows = argumentType.Rows;
                    var columns = argumentType.Columns;
                    return () =>
                    {
                        var m = machine.Memory;
                        for (var col = 0; col < columns; col++)
                        {
                            for (var row = 0; row < rows; row++)
                                m[d + (row * columns) + col] = m[a + (col * rows) + row];
                        }
                    };
                }

            case "determinant":
                {
                    var dimension = argumentType.Columns;
                    return () =>
                    {
                        var m = machine.Memory;
                        m[d] = Determinant(m, a, dimension);
                    };
                }

            case "inverse":
                {
                    var dimension = argumentType.Columns;
                    return () => Inverse(machine.Memory, a, d, dimension);
                }

            case "lessThan":
                return Compare((x, y) => x < y, (x, y) => x < y, (x, y) => x < y);
            case "lessThanEqual":
                return Compare((x, y) => x <= y, (x, y) => x <= y, (x, y) => x <= y);
            case "greaterThan":
                return Compare((x, y) => x > y, (x, y) => x > y, (x, y) => x > y);
            case "greaterThanEqual":
                return Compare((x, y) => x >= y, (x, y) => x >= y, (x, y) => x >= y);
            case "equal":
                return Compare((x, y) => x == y, (x, y) => x == y, (x, y) => x == y);
            case "notEqual":
                return Compare((x, y) => x != y, (x, y) => x != y, (x, y) => x != y);
            case "any":
                return () =>
                {
                    var m = machine.Memory;
                    var result = false;
                    for (var i = 0; i < size; i++)
                        result |= GlslBits.IsTrue(m[a + i]);

                    m[d] = GlslBits.B(result);
                };
            case "all":
                return () =>
                {
                    var m = machine.Memory;
                    var result = true;
                    for (var i = 0; i < size; i++)
                        result &= GlslBits.IsTrue(m[a + i]);

                    m[d] = GlslBits.B(result);
                };
            case "not":
                return Map1(x => GlslBits.B(!GlslBits.IsTrue(x)));
            case "dFdx":
            case "dFdy":
            case "fwidth":
                return Map1(_ => 0f);
            default:
                throw new InvalidOperationException("Unknown built-in function " + name);
        }
    }

    private static float AbsInt(float value)
    {
        var integer = GlslBits.I(value);
        return GlslBits.F(integer < 0 ? unchecked(-integer) : integer);
    }

    private static uint PackSnorm(float value) => (uint)(ushort)(short)MathF.Round(Math.Clamp(value, -1f, 1f) * 32767f, MidpointRounding.AwayFromZero);

    private static uint PackUnorm(float value) => (uint)(ushort)MathF.Round(Math.Clamp(value, 0f, 1f) * 65535f, MidpointRounding.AwayFromZero);

    private static float Dot(float[] m, int x, int y, int count)
    {
        var sum = 0f;
        for (var i = 0; i < count; i++)
            sum += m[x + i] * m[y + i];

        return sum;
    }

    private static float Determinant(float[] m, int a, int n)
    {
        float At(int column, int row) => m[a + (column * n) + row];
        return n switch
        {
            2 => (At(0, 0) * At(1, 1)) - (At(1, 0) * At(0, 1)),
            3 => (At(0, 0) * ((At(1, 1) * At(2, 2)) - (At(2, 1) * At(1, 2))))
                - (At(1, 0) * ((At(0, 1) * At(2, 2)) - (At(2, 1) * At(0, 2))))
                + (At(2, 0) * ((At(0, 1) * At(1, 2)) - (At(1, 1) * At(0, 2)))),
            _ => Matrix4x4Determinant(m, a),
        };
    }

    private static Matrix4x4 ReadMatrix4x4(float[] m, int a) => new(
        m[a], m[a + 1], m[a + 2], m[a + 3],
        m[a + 4], m[a + 5], m[a + 6], m[a + 7],
        m[a + 8], m[a + 9], m[a + 10], m[a + 11],
        m[a + 12], m[a + 13], m[a + 14], m[a + 15]);

    private static float Matrix4x4Determinant(float[] m, int a) => ReadMatrix4x4(m, a).GetDeterminant();

    private static void Inverse(float[] m, int a, int d, int n)
    {
        if (n == 4)
        {
            // Matrix4x4 holds the transpose (its rows are the columns): the inverse of the transpose is the transpose of the inverse
            _ = Matrix4x4.Invert(ReadMatrix4x4(m, a), out var inverse);

            m[d] = inverse.M11;
            m[d + 1] = inverse.M12;
            m[d + 2] = inverse.M13;
            m[d + 3] = inverse.M14;
            m[d + 4] = inverse.M21;
            m[d + 5] = inverse.M22;
            m[d + 6] = inverse.M23;
            m[d + 7] = inverse.M24;
            m[d + 8] = inverse.M31;
            m[d + 9] = inverse.M32;
            m[d + 10] = inverse.M33;
            m[d + 11] = inverse.M34;
            m[d + 12] = inverse.M41;
            m[d + 13] = inverse.M42;
            m[d + 14] = inverse.M43;
            m[d + 15] = inverse.M44;
            return;
        }

        var determinant = Determinant(m, a, n);
        float At(int column, int row) => m[a + (column * n) + row];
        if (n == 2)
        {
            float a00 = At(0, 0), a01 = At(0, 1), a10 = At(1, 0), a11 = At(1, 1);
            m[d] = a11 / determinant;
            m[d + 1] = -a01 / determinant;
            m[d + 2] = -a10 / determinant;
            m[d + 3] = a00 / determinant;
            return;
        }

        // 3x3: the adjugate (cofactors transposed) divided by the determinant; column-major: result(c, r) = cofactor(r, c) / det
        Span<float> result = stackalloc float[9];
        for (var column = 0; column < 3; column++)
        {
            for (var row = 0; row < 3; row++)
            {
                // Cofactor of the element (column = row', row = column') of the source
                int c0 = row == 0 ? 1 : 0, c1 = row == 2 ? 1 : 2;
                int r0 = column == 0 ? 1 : 0, r1 = column == 2 ? 1 : 2;
                var minor = (At(c0, r0) * At(c1, r1)) - (At(c1, r0) * At(c0, r1));
                var sign = ((row + column) & 1) == 0 ? 1f : -1f;
                result[(column * 3) + row] = sign * minor / determinant;
            }
        }

        result.CopyTo(m.AsSpan(d, 9));
    }

    private GlslValue CompileModf(GlslBuiltinCallExpression call)
    {
        var argument = Compile(call.Arguments[0]);
        var target = CompileLValue(call.Arguments[1]);
        var machine = _machine;
        var n = call.Type.SlotCount;
        var whole = Allocate(n);
        var destination = Allocate(n);
        var eval = argument.Eval;
        var source = argument.Address;
        return new GlslValue(() =>
        {
            eval?.Invoke();
            var offset = target.Offset?.Invoke() ?? 0;
            var m = machine.Memory;
            for (var i = 0; i < n; i++)
            {
                var value = m[source + i];
                var integer = MathF.Truncate(value);
                m[whole + i] = integer;
                m[destination + i] = value - integer;
            }

            Store(m, target, offset, whole, n);
        }, destination, call.Type);
    }

    private GlslValue CompileTexture(GlslBuiltinCallExpression call)
    {
        var overload = call.Builtin;
        var flags = overload.Texture;
        var arguments = call.Arguments.Select(Compile).ToArray();
        Action? pre = null;
        foreach (var argument in arguments)
            pre = Combine(pre, argument.Eval);

        var machine = _machine;
        var samplerType = overload.Parameters[0].SamplerType;
        var sampler = arguments[0].Address;
        var p = arguments[1].Address;
        var pSize = arguments[1].Type.Rows;
        var destination = Allocate(call.Type.SlotCount);
        var resultSize = call.Type.SlotCount;

        if (flags.HasFlag(GlslTextureFlags.Size))
        {
            var lodAddress = arguments[1].Address;
            return new GlslValue(Combine(pre, () =>
            {
                var m = machine.Memory;
                var environment = machine.Environment;
                var (width, height, depth) = environment is null ? (0, 0, 0) : environment.TextureSize(GlslBits.I(m[sampler]), samplerType, GlslBits.I(m[lodAddress]));
                m[destination] = GlslBits.F(width);
                m[destination + 1] = GlslBits.F(height);
                if (resultSize > 2)
                    m[destination + 2] = GlslBits.F(depth);
            }), destination, call.Type);
        }

        int[] GetOffset(int index)
        {
            var constant = call.Arguments[index].Constant;
            return constant is null ? [] : constant.Select(GlslBits.I).ToArray();
        }

        if (flags.HasFlag(GlslTextureFlags.Fetch))
        {
            var lodAddress = arguments[2].Address;
            var offset = flags.HasFlag(GlslTextureFlags.Offset) ? GetOffset(3) : [];
            return new GlslValue(Combine(pre, () =>
            {
                var m = machine.Memory;
                var x = GlslBits.I(m[p]) + (offset.Length > 0 ? offset[0] : 0);
                var y = GlslBits.I(m[p + 1]) + (offset.Length > 1 ? offset[1] : 0);
                var z = pSize > 2 ? GlslBits.I(m[p + 2]) + (offset.Length > 2 ? offset[2] : 0) : 0;
                var texel = machine.Environment?.TexelFetch(GlslBits.I(m[sampler]), samplerType, x, y, z, GlslBits.I(m[lodAddress])) ?? default;
                m[destination] = texel.X;
                m[destination + 1] = texel.Y;
                m[destination + 2] = texel.Z;
                m[destination + 3] = texel.W;
            }), destination, call.Type);
        }

        var coordinateCount = GlslGLTypes.GetSamplerCoordinateCount(samplerType);
        var shadow = GlslGLTypes.IsShadowSampler(samplerType);
        var projective = flags.HasFlag(GlslTextureFlags.Projective);
        var next = 2;
        var lod = -1;
        if (flags.HasFlag(GlslTextureFlags.Lod))
            lod = arguments[next++].Address;

        if (flags.HasFlag(GlslTextureFlags.Gradient))
            next += 2;

        var offsets = flags.HasFlag(GlslTextureFlags.Offset) ? GetOffset(next++) : [];
        var bias = flags.HasFlag(GlslTextureFlags.Bias) ? arguments[next].Address : -1;
        return new GlslValue(Combine(pre, () =>
        {
            var m = machine.Memory;
            Span<float> coordinates = stackalloc float[3];
            var q = projective ? m[p + pSize - 1] : 1f;
            for (var i = 0; i < coordinateCount; i++)
                coordinates[i] = projective ? m[p + i] / q : m[p + i];

            float? compare = null;
            if (shadow)
                compare = projective ? m[p + 2] / q : m[p + coordinateCount];

            float? lodValue = lod >= 0 ? m[lod] : null;
            var biasValue = bias >= 0 ? m[bias] : 0f;
            var texel = machine.Environment?.Sample(GlslBits.I(m[sampler]), samplerType, coordinates[..coordinateCount], lodValue, biasValue, compare, offsets) ?? default;
            m[destination] = texel.X;
            if (resultSize == 4)
            {
                m[destination + 1] = texel.Y;
                m[destination + 2] = texel.Z;
                m[destination + 3] = texel.W;
            }
        }), destination, call.Type);
    }
}
