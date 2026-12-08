using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Wgsl;

internal static partial class WgslBuiltins
{
    private static Dictionary<string, WgslBuiltinFunction> CreateFunctions()
    {
        var functions = new Dictionary<string, WgslBuiltinFunction>(StringComparer.Ordinal);

        WgslBuiltinFunction Add(WgslBuiltinFunction function, params WgslOverload[] overloads)
        {
            function.Overloads.AddRange(overloads);
            functions.Add(function.Name, function);
            return function;
        }

        static WgslOverload O(WgslScalarSet set, string? result, params string[] parameters) => new(parameters, result, set);

        // Component-wise functions of one argument on the floating point types
        void Float1(string name, Func<double, double> f)
        {
            var function = Add(new WgslBuiltinFunction { Name = name, Float1 = f }, O(WgslScalarSet.Float, "T", "T"));
            function.Evaluate = ComponentWise1(function);
        }

        Float1("acos", Math.Acos);
        Float1("acosh", Math.Acosh);
        Float1("asin", Math.Asin);
        Float1("asinh", Math.Asinh);
        Float1("atan", Math.Atan);
        Float1("atanh", Math.Atanh);
        Float1("ceil", Math.Ceiling);
        Float1("cos", Math.Cos);
        Float1("cosh", Math.Cosh);
        Float1("degrees", x => x * (180.0 / Math.PI));
        Float1("exp", Math.Exp);
        Float1("exp2", x => Math.Pow(2, x));
        Float1("floor", Math.Floor);
        Float1("fract", x => x - Math.Floor(x));
        Float1("inverseSqrt", x => 1 / Math.Sqrt(x));
        Float1("log", Math.Log);
        Float1("log2", Math.Log2);
        Float1("radians", x => x * (Math.PI / 180.0));
        Float1("round", x => Math.Round(x, MidpointRounding.ToEven));
        Float1("saturate", x => Math.Clamp(x, 0, 1));
        Float1("sin", Math.Sin);
        Float1("sinh", Math.Sinh);
        Float1("sqrt", Math.Sqrt);
        Float1("tan", Math.Tan);
        Float1("tanh", Math.Tanh);
        Float1("trunc", Math.Truncate);

        // quantizeToF16 is only defined on f32
        {
            var function = Add(new WgslBuiltinFunction { Name = "quantizeToF16", Float1 = x => (double)(Half)x }, O(WgslScalarSet.F32, "T", "T"));
            function.Evaluate = ComponentWise1(function);
        }

        // Numeric functions on the floats and the integers
        {
            var abs = Add(new WgslBuiltinFunction { Name = "abs", Float1 = Math.Abs, Int1 = (x, kind) => kind == WgslScalarKind.U32 ? x : Wrap(x == long.MinValue ? x : Math.Abs(x), kind) }, O(WgslScalarSet.Numeric, "T", "T"));
            abs.Evaluate = ComponentWise1(abs);

            var sign = Add(new WgslBuiltinFunction { Name = "sign", Float1 = x => Math.Sign(x), Int1 = (x, _) => Math.Sign(x) }, O(WgslScalarSet.SignedNumeric, "T", "T"));
            sign.Evaluate = ComponentWise1(sign);

            var max = Add(new WgslBuiltinFunction { Name = "max", Float2 = Math.Max, Int2 = (x, y, _) => Math.Max(x, y) }, O(WgslScalarSet.Numeric, "T", "T", "T"));
            max.Evaluate = ComponentWise2(max);

            var min = Add(new WgslBuiltinFunction { Name = "min", Float2 = Math.Min, Int2 = (x, y, _) => Math.Min(x, y) }, O(WgslScalarSet.Numeric, "T", "T", "T"));
            min.Evaluate = ComponentWise2(min);

            var clamp = Add(new WgslBuiltinFunction
            {
                Name = "clamp",
                Float3 = (e, low, high) => Math.Min(Math.Max(e, low), high),
                Int3 = (e, low, high, _) => Math.Min(Math.Max(e, low), high),
            }, O(WgslScalarSet.Numeric, "T", "T", "T", "T"));
            var clampEvaluate = ComponentWise3(clamp);
            clamp.Evaluate = (arguments, target) =>
            {
                // A const-expression clamp whose low bound is greater than its high bound is an error
                CheckLowHigh(arguments[1], arguments[2]);
                return clampEvaluate(arguments, target);
            };

            var atan2 = Add(new WgslBuiltinFunction { Name = "atan2", Float2 = Math.Atan2 }, O(WgslScalarSet.Float, "T", "T", "T"));
            atan2.Evaluate = ComponentWise2(atan2);

            var pow = Add(new WgslBuiltinFunction { Name = "pow", Float2 = Math.Pow }, O(WgslScalarSet.Float, "T", "T", "T"));
            var powEvaluate = ComponentWise2(pow);
            pow.Evaluate = (arguments, target) =>
            {
                // pow(e1, e2) is exp2(e2 * log2(e1)): a negative base, or a zero base with an exponent that is not positive, is an error
                if (Pairs(arguments[0], arguments[1]).Any(static pair => pair.Base < 0 || (pair.Base == 0 && pair.Exponent <= 0)))
                    throw new WgslConstEvalException("pow() of a negative base, or of zero with an exponent that is not positive, is undefined");

                return powEvaluate(arguments, target);
            };

            var step = Add(new WgslBuiltinFunction { Name = "step", Float2 = (edge, x) => edge <= x ? 1 : 0 }, O(WgslScalarSet.Float, "T", "T", "T"));
            step.Evaluate = ComponentWise2(step);

            var fma = Add(new WgslBuiltinFunction { Name = "fma", Float3 = Math.FusedMultiplyAdd }, O(WgslScalarSet.Float, "T", "T", "T", "T"));
            fma.Evaluate = ComponentWise3(fma);

            var smoothstep = Add(new WgslBuiltinFunction
            {
                Name = "smoothstep",
                Float3 = (low, high, x) =>
                {
                    var t = Math.Clamp((x - low) / (high - low), 0, 1);
                    return t * t * (3 - (2 * t));
                },
            }, O(WgslScalarSet.Float, "T", "T", "T", "T"));
            var smoothstepEvaluate = ComponentWise3(smoothstep);
            smoothstep.Evaluate = (arguments, target) =>
            {
                CheckLowHigh(arguments[0], arguments[1], strict: true);
                return smoothstepEvaluate(arguments, target);
            };

            var mix = Add(new WgslBuiltinFunction { Name = "mix", Float3 = (a, b, t) => (a * (1 - t)) + (b * t) }, O(WgslScalarSet.Float, "T", "T", "T", "T"), O(WgslScalarSet.Float, "vN", "vN", "vN", "S"));
            mix.IsComponentWise = true;

            // Every intermediate result must be representable: a * (1 - t) + b * t
            mix.Evaluate = (arguments, target) =>
            {
                var type = ElementOf(target.ReturnType!);
                return Map3(arguments[0], arguments[1], arguments[2], target.ReturnType!, (a, b, t) =>
                {
                    var left = Checked(type, a.Float * Checked(type, 1 - t.Float));
                    return WgslConstEvaluator.MakeFloat(type, left + Checked(type, b.Float * t.Float));
                });
            };
        }

        // Bit functions on i32 and u32
        {
            void Int1(string name, Func<long, WgslScalarKind, long> f)
            {
                var function = Add(new WgslBuiltinFunction { Name = name, Int1 = f }, O(WgslScalarSet.Integer, "T", "T"));
                function.Evaluate = ComponentWise1(function);
            }

            Int1("countLeadingZeros", (x, kind) => Wrap(BitOperations.LeadingZeroCount((uint)x), kind));
            Int1("countOneBits", (x, kind) => Wrap(BitOperations.PopCount((uint)x), kind));
            Int1("countTrailingZeros", (x, kind) => Wrap((uint)x == 0 ? 32 : BitOperations.TrailingZeroCount((uint)x), kind));
            Int1("reverseBits", (x, kind) => Wrap(ReverseBits((uint)x), kind));
            Int1("firstTrailingBit", (x, kind) => Wrap((uint)x == 0 ? -1 : BitOperations.TrailingZeroCount((uint)x), kind));
            Int1("firstLeadingBit", (x, kind) =>
            {
                if (kind == WgslScalarKind.U32)
                    return Wrap((uint)x == 0 ? -1 : 31 - BitOperations.LeadingZeroCount((uint)x), kind);

                // For i32: the most significant bit that differs from the sign bit
                var value = (int)x;
                if (value is 0 or -1)
                    return -1;

                var bits = value < 0 ? (uint)~value : (uint)value;
                return 31 - BitOperations.LeadingZeroCount(bits);
            });

            var extractBits = Add(new WgslBuiltinFunction { Name = "extractBits" }, O(WgslScalarSet.Integer, "T", "T", "u32", "u32"));
            extractBits.Evaluate = (arguments, target) => WgslConstEvaluator.Map(arguments[0], target.ReturnType!, x =>
                WgslScalarConst.CreateInt(x.Type, ExtractBits(x.Int, I(arguments[1]), I(arguments[2]), x.Type.Kind)));

            var insertBits = Add(new WgslBuiltinFunction { Name = "insertBits" }, O(WgslScalarSet.Integer, "T", "T", "T", "u32", "u32"));
            insertBits.Evaluate = (arguments, target) => WgslConstEvaluator.Map2(arguments[0], arguments[1], target.ReturnType!, (e, newBits) =>
                WgslScalarConst.CreateInt(e.Type, InsertBits(e.Int, newBits.Int, I(arguments[2]), I(arguments[3]), e.Type.Kind)));
        }

        // Vector and matrix functions
        {
            var dot = Add(new WgslBuiltinFunction { Name = "dot" }, O(WgslScalarSet.Numeric, "S", "vN", "vN"));
            dot.Evaluate = (arguments, target) => Dot(arguments[0], arguments[1], (WgslScalarType)target.ReturnType!);

            var cross = Add(new WgslBuiltinFunction { Name = "cross" }, O(WgslScalarSet.Float, "v3", "v3", "v3"));
            cross.Evaluate = (arguments, target) =>
            {
                var element = ElementOf(target.ReturnType!);
                var a = arguments[0];
                var b = arguments[1];

                // The intermediate products must be representable in the element type
                double Product(int i, int j) => Checked(element, F(a.GetElement(i)) * F(b.GetElement(j)));
                return new WgslCompositeConst(target.ReturnType!,
                [
                    WgslConstEvaluator.MakeFloat(element, Product(1, 2) - Product(2, 1)),
                    WgslConstEvaluator.MakeFloat(element, Product(2, 0) - Product(0, 2)),
                    WgslConstEvaluator.MakeFloat(element, Product(0, 1) - Product(1, 0)),
                ]);
            };

            var length = Add(new WgslBuiltinFunction { Name = "length" }, O(WgslScalarSet.Float, "S", "T"));
            length.Evaluate = (arguments, target) => WgslConstEvaluator.MakeFloat((WgslScalarType)target.ReturnType!, arguments[0] is WgslScalarConst scalar ? Math.Abs(scalar.Float) : Math.Sqrt(SumOfSquares(arguments[0])));

            var distance = Add(new WgslBuiltinFunction { Name = "distance" }, O(WgslScalarSet.Float, "S", "T", "T"));
            distance.Evaluate = (arguments, target) =>
            {
                var type = (WgslScalarType)target.ReturnType!;
                var difference = Subtract(arguments[0], arguments[1]);
                if (difference.Length == 1)
                    return WgslConstEvaluator.MakeFloat(type, Math.Abs(difference[0]));

                double sum = 0;
                foreach (var value in difference)
                {
                    sum = Checked(type, sum + Checked(type, value * value));
                }

                return WgslConstEvaluator.MakeFloat(type, Math.Sqrt(sum));
            };

            var normalize = Add(new WgslBuiltinFunction { Name = "normalize" }, O(WgslScalarSet.Float, "vN", "vN"));
            normalize.Evaluate = (arguments, target) =>
            {
                var norm = Math.Sqrt(SumOfSquares(arguments[0]));
                return WgslConstEvaluator.Map(arguments[0], target.ReturnType!, x => WgslConstEvaluator.MakeFloat(x.Type, x.Float / norm));
            };

            var faceForward = Add(new WgslBuiltinFunction { Name = "faceForward" }, O(WgslScalarSet.Float, "vN", "vN", "vN", "vN"));
            faceForward.Evaluate = (arguments, target) =>
            {
                var d = CheckedDot(arguments[1], arguments[2]);
                return d < 0 ? arguments[0] : WgslConstEvaluator.Unary(WgslUnaryOperator.Negate, arguments[0]);
            };

            var reflect = Add(new WgslBuiltinFunction { Name = "reflect" }, O(WgslScalarSet.Float, "vN", "vN", "vN"));
            reflect.Evaluate = (arguments, target) =>
            {
                var d = DotDouble(arguments[1], arguments[0]);
                return WgslConstEvaluator.Map2(arguments[0], arguments[1], target.ReturnType!, (e1, e2) => WgslConstEvaluator.MakeFloat(e1.Type, e1.Float - (2 * d * e2.Float)));
            };

            var refract = Add(new WgslBuiltinFunction { Name = "refract" }, O(WgslScalarSet.Float, "vN", "vN", "vN", "S"));
            refract.Evaluate = (arguments, target) =>
            {
                // Every intermediate result must be representable
                var type = ElementOf(target.ReturnType!);
                var eta = F(arguments[2]);
                var d = CheckedDot(arguments[1], arguments[0]);
                var k = Checked(type, 1 - Checked(type, Checked(type, eta * eta) * Checked(type, 1 - Checked(type, d * d))));
                if (k < 0)
                    return WgslConst.Zero(target.ReturnType!);

                var factor = Checked(type, Checked(type, eta * d) + Math.Sqrt(k));
                return WgslConstEvaluator.Map2(arguments[0], arguments[1], target.ReturnType!, (e1, e2) => WgslConstEvaluator.MakeFloat(type, Checked(type, eta * e1.Float) - Checked(type, factor * e2.Float)));
            };

            var determinant = Add(new WgslBuiltinFunction { Name = "determinant" }, O(WgslScalarSet.Float, "S", "MS"));
            determinant.Evaluate = (arguments, target) => WgslConstEvaluator.MakeFloat((WgslScalarType)target.ReturnType!, Determinant(ToMatrix(arguments[0])));

            var transpose = Add(new WgslBuiltinFunction { Name = "transpose" }, O(WgslScalarSet.Float, "MT", "M"));
            transpose.Evaluate = (arguments, target) =>
            {
                var resultType = (WgslMatrixType)target.ReturnType!;
                var columns = new WgslConst[resultType.Columns];
                for (var column = 0; column < resultType.Columns; column++)
                {
                    var values = new WgslConst[resultType.Rows];
                    for (var row = 0; row < resultType.Rows; row++)
                    {
                        values[row] = arguments[0].GetElement(row).GetElement(column);
                    }

                    columns[column] = new WgslCompositeConst(resultType.ColumnType, values);
                }

                return new WgslCompositeConst(resultType, columns);
            };
        }

        // frexp, modf, ldexp
        {
            var frexp = Add(new WgslBuiltinFunction { Name = "frexp" }, O(WgslScalarSet.Float, "frexp", "T"));
            frexp.Evaluate = (arguments, target) =>
            {
                var resultType = (WgslStructType)target.ReturnType!;
                var fractType = resultType.Members[0].Type;
                var expType = resultType.Members[1].Type;
                var fract = WgslConstEvaluator.Map(arguments[0], fractType, x => WgslConstEvaluator.MakeFloat(x.Type, Frexp(x.Float).Fraction));
                var exp = WgslConstEvaluator.Map(arguments[0], expType, x => WgslScalarConst.CreateInt(ElementOf(expType), Frexp(x.Float).Exponent));
                return new WgslCompositeConst(resultType, [fract, exp]);
            };

            var modf = Add(new WgslBuiltinFunction { Name = "modf" }, O(WgslScalarSet.Float, "modf", "T"));
            modf.Evaluate = (arguments, target) =>
            {
                var resultType = (WgslStructType)target.ReturnType!;
                var type = resultType.Members[0].Type;
                var fract = WgslConstEvaluator.Map(arguments[0], type, x => WgslConstEvaluator.MakeFloat(x.Type, x.Float - Math.Truncate(x.Float)));
                var whole = WgslConstEvaluator.Map(arguments[0], type, x => WgslConstEvaluator.MakeFloat(x.Type, Math.Truncate(x.Float)));
                return new WgslCompositeConst(resultType, [fract, whole]);
            };

            var ldexp = Add(new WgslBuiltinFunction { Name = "ldexp", IsComponentWise = true }, O(WgslScalarSet.Float, "T", "T", "I"));
            ldexp.Evaluate = (arguments, target) => WgslConstEvaluator.Map2(arguments[0], arguments[1], target.ReturnType!, (fraction, exponent) =>
            {
                var bias = fraction.Type.Kind switch
                {
                    WgslScalarKind.F16 => 15,
                    WgslScalarKind.F32 => 127,
                    _ => 1023,
                };

                if (exponent.Int > bias + 1)
                    throw new WgslConstEvalException($"the exponent {exponent.Int} is too large for {fraction.Type.Name}");

                return WgslConstEvaluator.MakeFloat(fraction.Type, Math.ScaleB(fraction.Float, (int)Math.Max(exponent.Int, -100_000)));
            });
        }

        // Logical functions
        {
            var all = Add(new WgslBuiltinFunction { Name = "all" }, O(WgslScalarSet.Bool, "bool", "T"));
            all.Evaluate = (arguments, _) => WgslScalarConst.CreateBool(arguments[0] is WgslScalarConst scalar ? scalar.Bool : Array.TrueForAll(((WgslCompositeConst)arguments[0]).Elements, e => ((WgslScalarConst)e).Bool));

            var any = Add(new WgslBuiltinFunction { Name = "any" }, O(WgslScalarSet.Bool, "bool", "T"));
            any.Evaluate = (arguments, _) => WgslScalarConst.CreateBool(arguments[0] is WgslScalarConst scalar ? scalar.Bool : Array.Exists(((WgslCompositeConst)arguments[0]).Elements, e => ((WgslScalarConst)e).Bool));

            var select = Add(new WgslBuiltinFunction { Name = "select", Resolver = ResolveSelect });
            select.Evaluate = (arguments, target) =>
            {
                if (arguments[2] is WgslScalarConst condition)
                    return condition.Bool ? arguments[1] : arguments[0];

                var conditions = (WgslCompositeConst)arguments[2];
                var elements = new WgslConst[conditions.Elements.Length];
                for (var i = 0; i < elements.Length; i++)
                {
                    elements[i] = ((WgslScalarConst)conditions.Elements[i]).Bool ? arguments[1].GetElement(i) : arguments[0].GetElement(i);
                }

                return new WgslCompositeConst(target.ReturnType!, elements);
            };
        }

        // Packing and unpacking (https://gpuweb.github.io/gpuweb/wgsl/#pack-builtin-functions)
        {
            void Pack(string name, string parameter, Func<double[], uint> pack)
            {
                var function = Add(new WgslBuiltinFunction { Name = name }, O(WgslScalarSet.None, "u32", parameter));
                function.Evaluate = (arguments, _) =>
                {
                    var values = Array.ConvertAll(((WgslCompositeConst)arguments[0]).Elements, element => ((WgslScalarConst)element).AsDouble);
                    return WgslScalarConst.CreateInt(WgslScalarType.U32, pack(values));
                };
            }

            void Unpack(string name, string result, Func<uint, double[]> unpack)
            {
                var function = Add(new WgslBuiltinFunction { Name = name }, O(WgslScalarSet.None, result, "u32"));
                function.Evaluate = (arguments, target) =>
                {
                    var values = unpack((uint)I(arguments[0]));
                    var element = ElementOf(target.ReturnType!);
                    // unpack2x16float of a NaN or an infinity is an error in a const-expression
                    return new WgslCompositeConst(target.ReturnType!, Array.ConvertAll(values, value => (WgslConst)(element.IsFloat ? WgslConstEvaluator.MakeFloat(element, value) : WgslScalarConst.Create(element, value))));
                };
            }

            Pack("pack4x8snorm", "vec4<f32>", WgslPacking.Pack4x8Snorm);
            Pack("pack4x8unorm", "vec4<f32>", WgslPacking.Pack4x8Unorm);
            Pack("pack4xI8", "vec4<i32>", WgslPacking.Pack4xI8);
            Pack("pack4xU8", "vec4<u32>", WgslPacking.Pack4xU8);
            Pack("pack4xI8Clamp", "vec4<i32>", WgslPacking.Pack4xI8Clamp);
            Pack("pack4xU8Clamp", "vec4<u32>", WgslPacking.Pack4xU8Clamp);
            Pack("pack2x16snorm", "vec2<f32>", WgslPacking.Pack2x16Snorm);
            Pack("pack2x16unorm", "vec2<f32>", WgslPacking.Pack2x16Unorm);
            Unpack("unpack4x8snorm", "vec4<f32>", WgslPacking.Unpack4x8Snorm);
            Unpack("unpack4x8unorm", "vec4<f32>", WgslPacking.Unpack4x8Unorm);
            Unpack("unpack4xI8", "vec4<i32>", WgslPacking.Unpack4xI8);
            Unpack("unpack4xU8", "vec4<u32>", WgslPacking.Unpack4xU8);
            Unpack("unpack2x16snorm", "vec2<f32>", WgslPacking.Unpack2x16Snorm);
            Unpack("unpack2x16unorm", "vec2<f32>", WgslPacking.Unpack2x16Unorm);
            Unpack("unpack2x16float", "vec2<f32>", WgslPacking.Unpack2x16Float);

            // pack2x16float: a value that overflows f16 is an error in a const-expression
            var pack2x16float = Add(new WgslBuiltinFunction { Name = "pack2x16float" }, O(WgslScalarSet.None, "u32", "vec2<f32>"));
            pack2x16float.Evaluate = (arguments, _) =>
            {
                var values = Array.ConvertAll(((WgslCompositeConst)arguments[0]).Elements, element => ((WgslScalarConst)element).Float);
                if (Array.Exists(values, value => Math.Abs(value) > (double)Half.MaxValue))
                    throw new WgslConstEvalException("the value cannot be represented as f16");

                return WgslScalarConst.CreateInt(WgslScalarType.U32, WgslPacking.Pack2x16Float(values));
            };

            var dot4U8Packed = Add(new WgslBuiltinFunction { Name = "dot4U8Packed" }, O(WgslScalarSet.None, "u32", "u32", "u32"));
            dot4U8Packed.Evaluate = (arguments, _) => WgslScalarConst.CreateInt(WgslScalarType.U32, WgslPacking.Dot4U8Packed((uint)I(arguments[0]), (uint)I(arguments[1])));

            var dot4I8Packed = Add(new WgslBuiltinFunction { Name = "dot4I8Packed" }, O(WgslScalarSet.None, "i32", "u32", "u32"));
            dot4I8Packed.Evaluate = (arguments, _) => WgslScalarConst.CreateInt(WgslScalarType.I32, WgslPacking.Dot4I8Packed((uint)I(arguments[0]), (uint)I(arguments[1])));
        }

        // bitcast
        {
            var bitcast = Add(new WgslBuiltinFunction { Name = "bitcast", Resolver = ResolveBitcast });
            bitcast.Evaluate = (arguments, target) => EvaluateBitcast(arguments[0], target.ReturnType!);
        }

        // Derivatives (fragment shaders only)
        foreach (var name in new[] { "dpdx", "dpdxCoarse", "dpdxFine", "dpdy", "dpdyCoarse", "dpdyFine", "fwidth", "fwidthCoarse", "fwidthFine" })
        {
            Add(new WgslBuiltinFunction { Name = name, Stages = [WgslShaderStage.Fragment] }, O(WgslScalarSet.F32, "T", "T"));
        }

        // Arrays, synchronization
        Add(new WgslBuiltinFunction { Name = "arrayLength", Resolver = ResolveArrayLength });
        Add(new WgslBuiltinFunction { Name = "bufferView", Resolver = (templateType, arguments, types) => ResolveBufferView("bufferView", templateType, types, sizeArgument: false) });
        Add(new WgslBuiltinFunction { Name = "bufferArrayView", Resolver = (templateType, arguments, types) => ResolveBufferView("bufferArrayView", templateType, types, sizeArgument: true) });
        Add(new WgslBuiltinFunction { Name = "bufferLength", Resolver = ResolveBufferLength });
        Add(new WgslBuiltinFunction { Name = "storageBarrier", Stages = [WgslShaderStage.Compute] }, O(WgslScalarSet.None, null));
        Add(new WgslBuiltinFunction { Name = "workgroupBarrier", Stages = [WgslShaderStage.Compute] }, O(WgslScalarSet.None, null));
        Add(new WgslBuiltinFunction { Name = "textureBarrier", Stages = [WgslShaderStage.Compute] }, O(WgslScalarSet.None, null));
        Add(new WgslBuiltinFunction { Name = "workgroupUniformLoad", Stages = [WgslShaderStage.Compute], Resolver = ResolveWorkgroupUniformLoad });

        // Subgroup and quad operations (https://gpuweb.github.io/gpuweb/wgsl/#subgroup-builtin-functions)
        {
            const WgslScalarSet ConcreteNumeric = WgslScalarSet.I32 | WgslScalarSet.U32 | WgslScalarSet.F32 | WgslScalarSet.F16;
            WgslBuiltinFunction Subgroup(string name, params WgslOverload[] overloads) => Add(new WgslBuiltinFunction { Name = name, Stages = FragmentAndCompute, Extension = "subgroups" }, overloads);

            foreach (var name in new[] { "subgroupAdd", "subgroupExclusiveAdd", "subgroupInclusiveAdd", "subgroupMul", "subgroupExclusiveMul", "subgroupInclusiveMul", "subgroupMax", "subgroupMin", "subgroupBroadcastFirst", "quadSwapX", "quadSwapY", "quadSwapDiagonal" })
            {
                Subgroup(name, O(ConcreteNumeric, "T", "T"));
            }

            foreach (var name in new[] { "subgroupAnd", "subgroupOr", "subgroupXor" })
            {
                Subgroup(name, O(WgslScalarSet.Integer, "T", "T"));
            }

            Subgroup("subgroupAll", O(WgslScalarSet.None, "bool", "bool"));
            Subgroup("subgroupAny", O(WgslScalarSet.None, "bool", "bool"));
            Subgroup("subgroupBallot", O(WgslScalarSet.None, "vec4<u32>", "bool"));
            Subgroup("subgroupElect", O(WgslScalarSet.None, "bool"));
            foreach (var name in new[] { "subgroupBroadcast", "subgroupShuffle", "quadBroadcast" })
            {
                Subgroup(name, O(ConcreteNumeric, "T", "T", "u32"), O(ConcreteNumeric, "T", "T", "i32"));
            }

            foreach (var name in new[] { "subgroupShuffleUp", "subgroupShuffleDown", "subgroupShuffleXor" })
            {
                Subgroup(name, O(ConcreteNumeric, "T", "T", "u32"));
            }
        }

        AddAtomicFunctions(functions);
        AddTextureFunctions(functions);
        return functions;
    }

    private static void CheckLowHigh(WgslConst low, WgslConst high, bool strict = false)
    {
        var lows = low is WgslCompositeConst lowComposite ? lowComposite.Elements : [low];
        var highs = high is WgslCompositeConst highComposite ? highComposite.Elements : [high];
        for (var i = 0; i < lows.Length; i++)
        {
            var l = (WgslScalarConst)lows[i];
            var h = (WgslScalarConst)highs[i];
            var invalid = l.Type.IsFloat ? (strict ? l.Float == h.Float : l.Float > h.Float) : l.Int > h.Int;
            if (invalid)
                throw new WgslConstEvalException(strict ? "the low and the high bounds must be different" : "the low bound must not be greater than the high bound");
        }
    }

    internal static long ReverseBits(uint value)
    {
        uint result = 0;
        for (var i = 0; i < 32; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return result;
    }

    internal static long ExtractBits(long value, long offset, long count, WgslScalarKind kind)
    {
        var o = (int)Math.Min((ulong)(uint)offset, 32);
        var c = (int)Math.Min((ulong)(uint)count, (ulong)(32 - o));
        if (c == 0)
            return 0;

        var bits = ((uint)value >> o) & (c == 32 ? uint.MaxValue : (1u << c) - 1);
        if (kind == WgslScalarKind.I32 && c < 32 && (bits & (1u << (c - 1))) != 0)
        {
            // Sign extension
            bits |= ~((1u << c) - 1);
        }

        return Wrap(bits, kind);
    }

    internal static long InsertBits(long value, long newBits, long offset, long count, WgslScalarKind kind)
    {
        var o = (int)Math.Min((ulong)(uint)offset, 32);
        var c = (int)Math.Min((ulong)(uint)count, (ulong)(32 - o));
        if (c == 0)
            return Wrap(value, kind);

        var mask = (c == 32 ? uint.MaxValue : (1u << c) - 1) << o;
        var result = ((uint)value & ~mask) | (((uint)newBits << o) & mask);
        return Wrap(result, kind);
    }

    internal static (double Fraction, long Exponent) Frexp(double value)
    {
        if (value == 0 || !double.IsFinite(value))
            return (value, 0);

        var exponent = Math.ILogB(value) + 1;
        return (Math.ScaleB(value, -exponent), exponent);
    }

    private static WgslScalarConst Dot(WgslConst a, WgslConst b, WgslScalarType type)
    {
        if (type.IsFloat)
            return WgslConstEvaluator.MakeFloat(type, DotDouble(a, b));

        // The concrete integers wrap around (https://gpuweb.github.io/gpuweb/wgsl/#integer-types), the intermediate
        // results of an AbstractInt must not overflow (https://gpuweb.github.io/gpuweb/wgsl/#abstract-types)
        BigInteger sum = 0;
        var left = ((WgslCompositeConst)a).Elements;
        var right = ((WgslCompositeConst)b).Elements;
        for (var i = 0; i < left.Length; i++)
        {
            var product = (BigInteger)I(left[i]) * I(right[i]);
            if (type.Kind == WgslScalarKind.AbstractInt)
            {
                WgslConstEvaluator.MakeInt(type, product);
                WgslConstEvaluator.MakeInt(type, sum + product);
            }

            sum += product;
        }

        return WgslConstEvaluator.MakeWrappingInt(type, sum);
    }

    private static double DotDouble(WgslConst a, WgslConst b)
    {
        var left = ((WgslCompositeConst)a).Elements;
        var right = ((WgslCompositeConst)b).Elements;
        double sum = 0;
        for (var i = 0; i < left.Length; i++)
        {
            sum += F(left[i]) * F(right[i]);
        }

        return sum;
    }

    private static IEnumerable<(double Base, double Exponent)> Pairs(WgslConst a, WgslConst b) => a is WgslScalarConst
        ? [(F(a), F(b))]
        : ((WgslCompositeConst)a).Elements.Zip(((WgslCompositeConst)b).Elements, static (x, y) => (F(x), F(y)));

    /// <summary>Returns a value rounded to a float type, checking that it is representable (an intermediate result of a const-expression).</summary>
    /// <summary>The dot product of two vectors, checking that every intermediate result is representable.</summary>
    private static double CheckedDot(WgslConst a, WgslConst b)
    {
        var type = a.Type.ScalarType!;
        var left = ((WgslCompositeConst)a).Elements;
        var right = ((WgslCompositeConst)b).Elements;
        double sum = 0;
        for (var i = 0; i < left.Length; i++)
        {
            sum = Checked(type, sum + Checked(type, F(left[i]) * F(right[i])));
        }

        return sum;
    }

    private static double Checked(WgslScalarType type, double value) => WgslConstEvaluator.MakeFloat(type, value).Float;

    /// <summary>The sum of the squares of the components of a vector, checking that every intermediate result is representable.</summary>
    private static double SumOfSquares(WgslConst value)
    {
        var type = value.Type.ScalarType!;
        double sum = 0;
        foreach (var element in ((WgslCompositeConst)value).Elements)
        {
            sum = Checked(type, sum + Checked(type, F(element) * F(element)));
        }

        return sum;
    }

    private static double[] Subtract(WgslConst a, WgslConst b)
    {
        var type = a.Type.ScalarType!;
        if (a is WgslScalarConst scalar)
            return [Checked(type, scalar.Float - F(b))];

        var left = ((WgslCompositeConst)a).Elements;
        var right = ((WgslCompositeConst)b).Elements;
        var result = new double[left.Length];
        for (var i = 0; i < left.Length; i++)
        {
            result[i] = Checked(type, F(left[i]) - F(right[i]));
        }

        return result;
    }

    /// <summary>The components of a matrix: [column][row].</summary>
    private static double[][] ToMatrix(WgslConst matrix)
    {
        var columns = ((WgslCompositeConst)matrix).Elements;
        return Array.ConvertAll(columns, column => Array.ConvertAll(((WgslCompositeConst)column).Elements, F));
    }

    internal static double Determinant(double[][] m)
    {
        var n = m.Length;
        if (n == 2)
            return (m[0][0] * m[1][1]) - (m[1][0] * m[0][1]);

        // Laplace expansion along the first column
        double result = 0;
        for (var row = 0; row < n; row++)
        {
            var minor = new double[n - 1][];
            for (var column = 1; column < n; column++)
            {
                var values = new double[n - 1];
                for (int r = 0, k = 0; r < n; r++)
                {
                    if (r != row)
                    {
                        values[k++] = m[column][r];
                    }
                }

                minor[column - 1] = values;
            }

            var sign = row % 2 == 0 ? 1 : -1;
            result += sign * m[0][row] * Determinant(minor);
        }

        return result;
    }

    private static WgslBuiltinResolution ResolveSelect(WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] types)
    {
        if (templateType is not null)
            return Error("'select' does not take template arguments");

        if (types.Length != 3)
            return Error("'select' requires 3 arguments");

        if (types[0] is not (WgslScalarType or WgslVectorType) || types[1] is not (WgslScalarType or WgslVectorType))
            return Error($"no matching overload for select({WgslNames.FormatTypes(types)})");

        var common = WgslConversions.CommonType(types[0], types[1]);
        if (common is null)
            return Error($"no matching overload for select({WgslNames.FormatTypes(types)})");

        var condition = types[2];
        var valid = condition switch
        {
            WgslScalarType { Kind: WgslScalarKind.Bool } => true,
            WgslVectorType { Element.Kind: WgslScalarKind.Bool } vector => common is WgslVectorType commonVector && commonVector.Size == vector.Size,
            _ => false,
        };

        if (!valid)
            return Error($"no matching overload for select({WgslNames.FormatTypes(types)})");

        return Ok([common, common, condition], common);
    }

    private static WgslBuiltinResolution ResolveArrayLength(WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] types)
    {
        // The runtime-sized arrays of the uniform and workgroup address spaces are the views of buffers (bufferView, bufferArrayView)
        if (types.Length != 1 || types[0] is not WgslPointerType { AddressSpace: WgslAddressSpace.Storage or WgslAddressSpace.Uniform or WgslAddressSpace.Workgroup, StoreType: WgslArrayType { IsRuntimeSized: true } })
            return Error($"no matching overload for arrayLength({WgslNames.FormatTypes(types)})");

        return Ok([types[0]], WgslScalarType.U32);
    }

    // ---- The buffer_view built-in functions (https://gpuweb.github.io/gpuweb/wgsl/#buffer-view-builtin-functions)

    private static bool IsBufferPointer(WgslType type) => type is WgslPointerType { StoreType: WgslBufferType, AddressSpace: WgslAddressSpace.Storage or WgslAddressSpace.Uniform or WgslAddressSpace.Workgroup };

    private static bool IsBufferIndexType(WgslType type) => type is WgslScalarType { Kind: WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.AbstractInt };

    private static WgslBuiltinResolution ResolveBufferView(string name, WgslType? templateType, WgslType[] types, bool sizeArgument)
    {
        if (templateType is null || types.Length != (sizeArgument ? 3 : 2) || !IsBufferPointer(types[0]) || !IsBufferIndexType(types[1]) || (sizeArgument && !IsBufferIndexType(types[2])))
            return Error($"no matching overload for {name}({WgslNames.FormatTypes(types)})");

        if (!templateType.IsHostShareable || templateType is WgslBufferType || WgslChecker.ContainsAtomic(templateType))
            return Error($"the type {templateType.Name} cannot be the view of a buffer");

        if (sizeArgument && templateType.HasFixedFootprint)
            return Error($"the type of bufferArrayView must be a runtime-sized array or a structure that ends with one, found {templateType.Name}");

        var pointer = (WgslPointerType)types[0];
        var parameters = new WgslType[types.Length];
        parameters[0] = pointer;
        for (var i = 1; i < types.Length; i++)
        {
            parameters[i] = WgslConversions.Concretize(types[i]);
        }

        return Ok(parameters, new WgslPointerType(pointer.AddressSpace, templateType, pointer.AccessMode), templateType);
    }

    private static WgslBuiltinResolution ResolveBufferLength(WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] types)
    {
        if (types.Length != 1 || !IsBufferPointer(types[0]))
            return Error($"no matching overload for bufferLength({WgslNames.FormatTypes(types)})");

        return Ok([types[0]], WgslScalarType.U32);
    }

    private static WgslBuiltinResolution ResolveWorkgroupUniformLoad(WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] types)
    {
        if (types.Length != 1 || types[0] is not WgslPointerType { AddressSpace: WgslAddressSpace.Workgroup } pointer || !pointer.StoreType.IsConstructible && pointer.StoreType is not WgslAtomicType { IsVector: false })
            return Error($"no matching overload for workgroupUniformLoad({WgslNames.FormatTypes(types)})");

        var resultType = pointer.StoreType is WgslAtomicType atomic ? atomic.Element : pointer.StoreType;
        return Ok([types[0]], resultType);
    }

    // ---- bitcast (https://gpuweb.github.io/gpuweb/wgsl/#bitcast-builtin)

    private static WgslBuiltinResolution ResolveBitcast(WgslType? templateType, IReadOnlyList<WgslExpression> arguments, WgslType[] types)
    {
        if (templateType is null)
            return Error("'bitcast' requires a template argument");

        if (types.Length != 1)
            return Error("'bitcast' requires 1 argument");

        var source = types[0];
        if (source.IsAbstract)
        {
            // An abstract argument is concretized (abstract-int to i32 or u32, abstract-float to f32)
            source = WgslConversions.Concretize(source);
            if (templateType.ScalarType is { Kind: WgslScalarKind.U32 } && source.ScalarType is { Kind: WgslScalarKind.I32 } && GetBitWidth(templateType) == GetBitWidth(source))
            {
                // A value in [2^31, 2^32) fits u32 but not i32: the identity overload is a better match
                if (arguments[0].Constant is { } constant && AllNonNegativeFitU32(constant))
                {
                    source = WgslConversions.WithElement(source, WgslScalarType.U32);
                }
            }
        }

        if (GetBitWidth(source) is not { } sourceBits || GetBitWidth(templateType) is not { } targetBits || sourceBits != targetBits)
            return Error($"cannot bitcast from {types[0].Name} to {templateType.Name}");

        return Ok([source], templateType, templateType);
    }

    private static bool AllNonNegativeFitU32(WgslConst value) => value is WgslScalarConst scalar
        ? scalar.Int is >= 0 and <= uint.MaxValue && scalar.Int > int.MaxValue
        : Array.Exists(((WgslCompositeConst)value).Elements, element => AllNonNegativeFitU32(element)) && Array.TrueForAll(((WgslCompositeConst)value).Elements, element => ((WgslScalarConst)element).Int is >= 0 and <= uint.MaxValue);

    private static int? GetBitWidth(WgslType type) => type switch
    {
        WgslScalarType { Kind: WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.F32 } => 32,
        WgslScalarType { Kind: WgslScalarKind.F16 } => 16,
        WgslVectorType { Element.Kind: WgslScalarKind.I32 or WgslScalarKind.U32 or WgslScalarKind.F32 } vector => 32 * vector.Size,
        WgslVectorType { Element.Kind: WgslScalarKind.F16 } vector => 16 * vector.Size,
        _ => null,
    };

    /// <summary>Reinterprets the bits of a value (the f16 values are packed two by 32-bit word).</summary>
    internal static WgslConst EvaluateBitcast(WgslConst value, WgslType target)
    {
        var bits = ToBitPattern(value);
        var result = FromBitPattern(bits, target);
        if (result is WgslScalarConst { Type.IsFloat: true } scalar && !double.IsFinite(scalar.Float))
            throw new WgslConstEvalException("the result of the bitcast is not a finite value");

        if (result is WgslCompositeConst composite && Array.Exists(composite.Elements, element => element is WgslScalarConst { Type.IsFloat: true } s && !double.IsFinite(s.Float)))
            throw new WgslConstEvalException("the result of the bitcast is not a finite value");

        return result;
    }

    /// <summary>The bits of a scalar or a vector, as a little-endian byte sequence.</summary>
    internal static byte[] ToBitPattern(WgslConst value)
    {
        var scalars = value is WgslCompositeConst composite ? composite.Elements : [value];
        var element = ElementOf(value.Type);
        var size = element.Kind == WgslScalarKind.F16 ? 2 : 4;
        var bytes = new byte[scalars.Length * size];
        for (var i = 0; i < scalars.Length; i++)
        {
            var scalar = (WgslScalarConst)scalars[i];
            if (size == 2)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(i * 2), (Half)scalar.Float);
            }
            else
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), scalar.ToBits());
            }
        }

        return bytes;
    }

    internal static WgslConst FromBitPattern(byte[] bytes, WgslType target)
    {
        var element = ElementOf(target);
        var size = element.Kind == WgslScalarKind.F16 ? 2 : 4;
        var count = bytes.Length / size;
        var scalars = new WgslConst[count];
        for (var i = 0; i < count; i++)
        {
            scalars[i] = size == 2
                ? WgslScalarConst.Create(element, (double)System.Buffers.Binary.BinaryPrimitives.ReadHalfLittleEndian(bytes.AsSpan(i * 2)))
                : WgslScalarConst.FromBits(element, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4)));
        }

        return target is WgslVectorType ? new WgslCompositeConst(target, scalars) : scalars[0];
    }
}
