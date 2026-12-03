using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebNN;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The graphs of the Web Neural Network API (navigator.ml): the validation of the operators by MLGraphBuilder and their
// computation on the CPU
public static partial class WebPlatformFuzzTargets
{
    private const int WebNNMaxLines = 32;
    private const int WebNNMaxElements = 4096;

    /// <summary>The tokens of the webnn-graph target.</summary>
    private static string[] WebNNTokens =>
    [
        "input", "constant", "scalar", "float32", "float16", "int32", "uint32", "int64", "uint64", "int8", "uint8", "\n", " ", ",", "-", "_",
        "add", "sub", "mul", "div", "max", "min", "pow", "equal", "notEqual", "greater", "lesser", "logicalAnd", "logicalNot", "isNaN",
        "abs", "ceil", "cos", "erf", "exp", "floor", "identity", "log", "neg", "reciprocal", "roundEven", "sign", "sqrt", "relu", "sigmoid",
        "tanh", "gelu", "softplus", "hardSwish", "cast", "clamp", "reshape", "expand", "tile", "transpose", "slice", "split", "concat",
        "pad", "reverse", "triangular", "where", "gather", "gatherElements", "gatherND", "reduceSum", "reduceMean", "reduceMax",
        "reduceL2", "reduceLogSumExp", "argMin", "argMax", "softmax", "cumulativeSum", "matmul", "gemm", "prelu", "keep", "edge", "reflection",
        "NaN", "Infinity", "1e30", "0.5",
    ];

    /// <summary>
    /// Builds and computes a graph described by a line per operand: <c>input type dims</c>, <c>constant type dims values</c>,
    /// <c>scalar type value</c>, or an operator and its arguments (the operands by their index, the lists of numbers separated
    /// by commas, <c>_</c> for an empty list). The builder throws only <see cref="TypeErrorException"/> for an invalid
    /// operator; the output operands have the data type and the shape the operators reported, the computed values fit in
    /// their data type, and computing the graph twice gives the same values.
    /// </summary>
    public static void WebNNGraph(string input)
    {
        using var browsingContext = new BrowsingContext(new BrowsingContextOptions());
        var document = browsingContext.Navigate("https://example.com/", _ => "<!DOCTYPE html>");
        browsingContext.EventLoop.RunUntilIdle();
        var context = new MLContext(document.DefaultView!, MLPowerPreference.Default);
        var builder = new MLGraphBuilder(context);
        var operands = new List<MLOperand>();
        var inputs = new Dictionary<string, MLOperand>(StringComparer.Ordinal);
        foreach (var line in input.Split('\n').Take(WebNNMaxLines))
        {
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                continue;

            try
            {
                if (CreateWebNNOperand(builder, operands, tokens) is { } operand)
                {
                    FuzzAssert.True(operand.Shape.Aggregate(1L, (count, dimension) => count * dimension) <= int.MaxValue, "An operand has too many elements");
                    if (operand.Shape.Aggregate(1L, (count, dimension) => count * dimension) > WebNNMaxElements)
                        break;

                    operands.Add(operand);
                    if (tokens[0] is "input")
                    {
                        inputs.Add(operand.InputName!, operand);
                    }
                }
            }
            catch (TypeErrorException)
            {
            }
            catch (FormatException)
            {
            }
            catch (OverflowException)
            {
            }
        }

        var outputs = operands.Where(operand => !operand.IsInput && !operand.IsConstant).Select((operand, index) => KeyValuePair.Create("o" + index.ToString(CultureInfo.InvariantCulture), operand)).ToList();
        if (outputs.Count == 0)
            return;

        var build = builder.Build(outputs);
        browsingContext.EventLoop.RunUntilIdle();
        if (build.IsFaulted)
        {
            FuzzAssert.True(build.Exception!.InnerException is TypeErrorException, "Building the graph failed with an unexpected exception: " + build.Exception.InnerException);
            return;
        }

        var graph = build.Result;
        WebNNTensorData GetInput(string name)
        {
            var operand = inputs[name];
            var values = new double[operand.Shape.Aggregate(1, (count, dimension) => count * (int)dimension)];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (i % 7) - 3 + (0.25 * (i % 3));
            }

            var shape = operand.Shape.Select(dimension => (int)dimension).ToArray();
            return WebNNTensorData.IsFloatType(operand.DataType)
                ? WebNNTensorData.FromFloats(operand.DataType, shape, values)
                : WebNNTensorData.FromIntegers(operand.DataType, shape, Array.ConvertAll(values, value => (Int128)Math.Truncate(value)));
        }

        var outputOperands = outputs.Select(output => output.Value).ToList();
        var first = WebNNEvaluator.Evaluate(graph, GetInput, outputOperands);
        var second = WebNNEvaluator.Evaluate(graph, GetInput, outputOperands);
        for (var i = 0; i < outputOperands.Count; i++)
        {
            var operand = outputOperands[i];
            var result = first[i];
            FuzzAssert.Equal(operand.DataType, result.DataType, "The data type of an output differs from the one of its operand");
            FuzzAssert.True(result.Shape.SequenceEqual(operand.Shape.Select(dimension => (int)dimension)), "The shape of an output differs from the one of its operand");
            FuzzAssert.Equal(result.Shape.Aggregate(1, (count, dimension) => count * dimension), result.Length, "The number of values of an output differs from its shape");
            if (result.Integers is { } integers)
            {
                FuzzAssert.True(Array.TrueForAll(integers, value => WebNNTensorData.WrapInteger(result.DataType, value) == value), "An integer value is out of the range of its data type");
                FuzzAssert.True(integers.AsSpan().SequenceEqual(second[i].Integers), "Computing the graph twice gives different values");
            }
            else
            {
                var floats = result.Floats!;
                FuzzAssert.True(Array.TrueForAll(floats, value => double.IsNaN(value) || WebNNTensorData.RoundFloat(result.DataType, value).Equals(value)), "A floating-point value is not rounded to its data type");
                FuzzAssert.True(floats.AsSpan().SequenceEqual(second[i].Floats), "Computing the graph twice gives different values");
            }

            var bytes = new byte[result.Length * WebNNTensorData.GetElementSize(result.DataType)];
            result.WriteBytes(bytes);
            var roundTrip = WebNNTensorData.FromBytes(result.DataType, result.Shape, bytes);
            FuzzAssert.True(result.Integers is null ? roundTrip.Floats.AsSpan().SequenceEqual(result.Floats) : roundTrip.Integers.AsSpan().SequenceEqual(result.Integers), "The bytes of an output do not read back to its values");
        }
    }

    private static MLOperand? CreateWebNNOperand(MLGraphBuilder builder, List<MLOperand> operands, string[] tokens)
    {
        MLOperand Operand(int index) => index < tokens.Length && int.TryParse(tokens[index], NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < operands.Count ? operands[i] : throw new FormatException();
        uint[] List(int index) => index >= tokens.Length || tokens[index] == "_" ? [] : tokens[index].Split(',').Select(value => uint.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        uint[]? OptionalList(int index) => index < tokens.Length ? List(index) : null;
        uint Number(int index, uint defaultValue = 0) => index < tokens.Length ? uint.Parse(tokens[index], NumberStyles.None, CultureInfo.InvariantCulture) : defaultValue;
        bool Flag(string name) => tokens.Contains(name, StringComparer.Ordinal);
        MLOperandDataType Type(int index) => index < tokens.Length ? tokens[index] switch
        {
            "float32" => MLOperandDataType.Float32,
            "float16" => MLOperandDataType.Float16,
            "int32" => MLOperandDataType.Int32,
            "uint32" => MLOperandDataType.Uint32,
            "int64" => MLOperandDataType.Int64,
            "uint64" => MLOperandDataType.Uint64,
            "int8" => MLOperandDataType.Int8,
            "uint8" => MLOperandDataType.Uint8,
            _ => throw new FormatException(),
        } : throw new FormatException();

        switch (tokens[0])
        {
            case "input":
                return builder.Input("i" + operands.Count.ToString(CultureInfo.InvariantCulture), new MLOperandDescriptor { DataType = Type(1), Shape = List(2) });

            case "constant":
            {
                var dataType = Type(1);
                var shape = List(2);
                var count = shape.Aggregate(1L, (total, dimension) => total * dimension);
                if (count > WebNNMaxElements)
                    return null;

                var values = (tokens.Length > 3 ? tokens[3].Split(',') : ["0"]).Select(value => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                var data = WebNNTensorData.IsFloatType(dataType)
                    ? WebNNTensorData.FromFloats(dataType, shape.Select(d => (int)d).ToArray(), Enumerable.Range(0, (int)count).Select(i => values[i % values.Length]).ToArray())
                    : WebNNTensorData.FromIntegers(dataType, shape.Select(d => (int)d).ToArray(), Enumerable.Range(0, (int)count).Select(i => WebNNTensorData.ToInteger(values[i % values.Length])).ToArray());
                var bytes = new byte[count * WebNNTensorData.GetElementSize(dataType)];
                data.WriteBytes(bytes);
                return builder.Constant(new MLOperandDescriptor { DataType = dataType, Shape = shape }, bytes);
            }

            case "scalar":
                return builder.Constant(Type(1), double.Parse(tokens.Length > 2 ? tokens[2] : "0", NumberStyles.Float, CultureInfo.InvariantCulture));

            case "add": return builder.Add(Operand(1), Operand(2));
            case "sub": return builder.Sub(Operand(1), Operand(2));
            case "mul": return builder.Mul(Operand(1), Operand(2));
            case "div": return builder.Div(Operand(1), Operand(2));
            case "max": return builder.Max(Operand(1), Operand(2));
            case "min": return builder.Min(Operand(1), Operand(2));
            case "pow": return builder.Pow(Operand(1), Operand(2));
            case "equal": return builder.Equal(Operand(1), Operand(2));
            case "notEqual": return builder.NotEqual(Operand(1), Operand(2));
            case "greater": return builder.Greater(Operand(1), Operand(2));
            case "lesser": return builder.Lesser(Operand(1), Operand(2));
            case "logicalAnd": return builder.LogicalAnd(Operand(1), Operand(2));
            case "logicalNot": return builder.LogicalNot(Operand(1));
            case "isNaN": return builder.IsNaN(Operand(1));
            case "abs": return builder.Abs(Operand(1));
            case "ceil": return builder.Ceil(Operand(1));
            case "cos": return builder.Cos(Operand(1));
            case "erf": return builder.Erf(Operand(1));
            case "exp": return builder.Exp(Operand(1));
            case "floor": return builder.Floor(Operand(1));
            case "identity": return builder.Identity(Operand(1));
            case "log": return builder.Log(Operand(1));
            case "neg": return builder.Neg(Operand(1));
            case "reciprocal": return builder.Reciprocal(Operand(1));
            case "roundEven": return builder.RoundEven(Operand(1));
            case "sign": return builder.Sign(Operand(1));
            case "sqrt": return builder.Sqrt(Operand(1));
            case "relu": return builder.Relu(Operand(1));
            case "sigmoid": return builder.Sigmoid(Operand(1));
            case "tanh": return builder.Tanh(Operand(1));
            case "gelu": return builder.Gelu(Operand(1));
            case "softplus": return builder.Softplus(Operand(1));
            case "hardSwish": return builder.HardSwish(Operand(1));
            case "prelu": return builder.Prelu(Operand(1), Operand(2));
            case "cast": return builder.Cast(Operand(1), Type(2));
            case "clamp": return builder.Clamp(Operand(1), new MLClampOptions { MinValue = -1d, MaxValue = 1d });
            case "reshape": return builder.Reshape(Operand(1), List(2));
            case "expand": return builder.Expand(Operand(1), List(2));
            case "tile": return builder.Tile(Operand(1), List(2));
            case "transpose": return builder.Transpose(Operand(1), new MLTransposeOptions { Permutation = OptionalList(2) });
            case "slice": return builder.Slice(Operand(1), List(2), List(3), new MLSliceOptions { Strides = OptionalList(4) });
            case "split": return builder.Split(Operand(1), Number(2, 1), new MLSplitOptions { Axis = Number(3) })[0];
            case "concat": return builder.Concat([Operand(2), Operand(3)], Number(1));
            case "pad": return builder.Pad(Operand(1), List(2), List(3), new MLPadOptions { Mode = Flag("edge") ? MLPaddingMode.Edge : Flag("reflection") ? MLPaddingMode.Reflection : MLPaddingMode.Constant });
            case "reverse": return builder.Reverse(Operand(1), new MLReverseOptions { Axes = OptionalList(2) });
            case "triangular": return builder.Triangular(Operand(1), new MLTriangularOptions { Upper = !Flag("lower"), Diagonal = (int)Number(2) - 1 });
            case "where": return builder.Where(Operand(1), Operand(2), Operand(3));
            case "gather": return builder.Gather(Operand(1), Operand(2), new MLGatherOptions { Axis = Number(3) });
            case "gatherElements": return builder.GatherElements(Operand(1), Operand(2), new MLGatherOptions { Axis = Number(3) });
            case "gatherND": return builder.GatherND(Operand(1), Operand(2));
            case "reduceSum": return builder.ReduceSum(Operand(1), new MLReduceOptions { Axes = OptionalList(2), KeepDimensions = Flag("keep") });
            case "reduceMean": return builder.ReduceMean(Operand(1), new MLReduceOptions { Axes = OptionalList(2), KeepDimensions = Flag("keep") });
            case "reduceMax": return builder.ReduceMax(Operand(1), new MLReduceOptions { Axes = OptionalList(2), KeepDimensions = Flag("keep") });
            case "reduceL2": return builder.ReduceL2(Operand(1), new MLReduceOptions { Axes = OptionalList(2), KeepDimensions = Flag("keep") });
            case "reduceLogSumExp": return builder.ReduceLogSumExp(Operand(1), new MLReduceOptions { Axes = OptionalList(2), KeepDimensions = Flag("keep") });
            case "argMin": return builder.ArgMin(Operand(1), Number(2), new MLArgMinMaxOptions { KeepDimensions = Flag("keep") });
            case "argMax": return builder.ArgMax(Operand(1), Number(2), new MLArgMinMaxOptions { KeepDimensions = Flag("keep") });
            case "softmax": return builder.Softmax(Operand(1), Number(2));
            case "cumulativeSum": return builder.CumulativeSum(Operand(1), Number(2), new MLCumulativeSumOptions { Exclusive = Flag("exclusive"), Reversed = Flag("reversed") });
            case "matmul": return builder.Matmul(Operand(1), Operand(2));
            case "gemm": return builder.Gemm(Operand(1), Operand(2), new MLGemmOptions { ATranspose = Flag("at"), BTranspose = Flag("bt") });
            default: return null;
        }
    }

    private static IEnumerable<FuzzSeed> GetWebNNGraphSeeds()
    {
        string[] seeds =
        [
            "input float32 2,2\nconstant float32 2,2 1,2,3,4\nadd 0 1\nmatmul 2 1\nscalar float32 20\nsub 3 4\nrelu 5\nreduceMax 3 1",
            "constant int32 2,3 1,2,3,4,5,6\ntranspose 0\nslice 0 0,1 2,2\nconstant int32 1 -1\ngather 0 3 1\nargMax 0 1\nconstant float32 3 1.9,-1.9,3e10\ncast 6 int32",
            "input float32 2,3\ninput float32 4\nadd 0 1\nabs 0",
            "input float32 3\nscalar float32 2\nmul 0 1\nsigmoid 2",
            "input int8 2,3\nconstant int8 3 127,-128,1\nadd 0 1\nmul 0 1\ndiv 0 1\npow 1 1",
            "input uint64 2,2\nconstant uint64 2 18446744073709551615,1\nsub 0 1\nreduceSum 2 _ keep",
            "input float16 1,4\nexp 0\nsoftmax 1 1\ncumulativeSum 0 1 exclusive reversed\nreduceLogSumExp 0 1",
            "input float32 2,3,4\nreshape 0 4,6\nexpand 0 2,2,3,4\ntile 0 1,2,1\nreverse 0 0,2\npad 0 1,0,1 0,1,2 reflection\npad 0 1,1,1 1,1,1 edge",
            "input float32 4,4\ntriangular 0 2\ntriangular 0 0 lower\nsplit 0 2 1\nconcat 1 0 0",
            "input uint8 2,2\ninput float32 2,2\ninput float32 1\nwhere 0 1 2\nequal 1 2\nlogicalNot 4",
            "input float32 2,3\nconstant int32 2,3 0,1,2,-1,-2,5\ngatherElements 0 1 1\nconstant uint32 2,1 1,0\ngatherND 0 3",
            "input float32 2,3\ninput float32 3,2\ngemm 0 1\ngemm 0 0 bt\nmatmul 0 1",
            "input float32 2,2,3\ninput float32 3\nprelu 0 1\nclamp 0\ngelu 0\nerf 0\nhardSwish 0",
            "input float32 0\ninput float32 1,1,1,1,1,1,1,1,1,1\ninput float32 4294967295,4294967295",
        ];

        for (var i = 0; i < seeds.Length; i++)
        {
            yield return FuzzSeed.FromText("webnn-graph-" + i.ToString(CultureInfo.InvariantCulture), seeds[i]);
        }
    }
}
