namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>The computation of the operators on the CPU (https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder).</summary>
internal static class WebNNKernels
{
    // ----------------------------------------------------------------------------------------------------------------
    // Element-wise operators
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Applies a function to each element (the integer function is used for the integer data types).</summary>
    public static WebNNTensorData Map(WebNNTensorData x, Func<double, double> floatFunction, Func<Int128, Int128>? integerFunction = null)
    {
        if (x.Floats is { } floats)
        {
            var result = new double[floats.Length];
            for (var i = 0; i < floats.Length; i++)
            {
                result[i] = floatFunction(floats[i]);
            }

            return WebNNTensorData.FromFloats(x.DataType, x.Shape, result);
        }

        var integers = x.Integers!;
        var integerResult = new Int128[integers.Length];
        for (var i = 0; i < integers.Length; i++)
        {
            integerResult[i] = integerFunction is null ? WebNNTensorData.ToInteger(floatFunction((double)integers[i])) : integerFunction(integers[i]);
        }

        return WebNNTensorData.FromIntegers(x.DataType, x.Shape, integerResult);
    }

    /// <summary>Applies a function to the pairs of elements of two broadcast tensors of the same data type.</summary>
    public static WebNNTensorData Binary(WebNNTensorData a, WebNNTensorData b, int[] shape, Func<double, double, double> floatFunction, Func<Int128, Int128, Int128> integerFunction)
    {
        var indicesA = WebNNShapes.GetBroadcastIndices(a.Shape, shape);
        var indicesB = WebNNShapes.GetBroadcastIndices(b.Shape, shape);
        if (a.Floats is { } floatsA)
        {
            var floatsB = b.Floats!;
            var result = new double[indicesA.Length];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = floatFunction(floatsA[indicesA[i]], floatsB[indicesB[i]]);
            }

            return WebNNTensorData.FromFloats(a.DataType, shape, result);
        }

        var integersA = a.Integers!;
        var integersB = b.Integers!;
        var integerResult = new Int128[indicesA.Length];
        for (var i = 0; i < integerResult.Length; i++)
        {
            integerResult[i] = integerFunction(integersA[indicesA[i]], integersB[indicesB[i]]);
        }

        return WebNNTensorData.FromIntegers(a.DataType, shape, integerResult);
    }

    /// <summary>Compares the pairs of elements of two broadcast tensors: the result is a uint8 tensor of 0 and 1.</summary>
    public static WebNNTensorData Compare(WebNNTensorData a, WebNNTensorData b, int[] shape, Func<double, double, bool> floatFunction, Func<Int128, Int128, bool> integerFunction)
    {
        var indicesA = WebNNShapes.GetBroadcastIndices(a.Shape, shape);
        var indicesB = WebNNShapes.GetBroadcastIndices(b.Shape, shape);
        var result = new Int128[indicesA.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var value = a.IsFloat ? floatFunction(a.Floats![indicesA[i]], b.Floats![indicesB[i]]) : integerFunction(a.Integers![indicesA[i]], b.Integers![indicesB[i]]);
            result[i] = value ? 1 : 0;
        }

        return WebNNTensorData.FromIntegers(MLOperandDataType.Uint8, shape, result);
    }

    /// <summary>Returns a uint8 tensor of 0 and 1 from a predicate of the elements.</summary>
    public static WebNNTensorData Predicate(WebNNTensorData x, Func<double, bool> predicate)
    {
        var result = new Int128[x.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = predicate(x.GetDouble(i)) ? 1 : 0;
        }

        return WebNNTensorData.FromIntegers(MLOperandDataType.Uint8, x.Shape, result);
    }

    /// <summary>Converts the elements to another data type (https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-cast).</summary>
    public static WebNNTensorData Cast(WebNNTensorData x, MLOperandDataType dataType)
    {
        if (WebNNTensorData.IsFloatType(dataType))
        {
            var result = new double[x.Length];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = x.GetDouble(i);
            }

            return WebNNTensorData.FromFloats(dataType, x.Shape, result);
        }

        var integers = new Int128[x.Length];
        for (var i = 0; i < integers.Length; i++)
        {
            // A floating-point value is truncated toward zero and saturated to the range of the integer type
            integers[i] = x.IsFloat ? Saturate(dataType, WebNNTensorData.ToInteger(x.Floats![i])) : x.Integers![i];
        }

        return WebNNTensorData.FromIntegers(dataType, x.Shape, integers);
    }

    private static Int128 Saturate(MLOperandDataType dataType, Int128 value)
    {
        var (min, max) = dataType switch
        {
            MLOperandDataType.Int8 => ((Int128)sbyte.MinValue, (Int128)sbyte.MaxValue),
            MLOperandDataType.Uint8 => (0, byte.MaxValue),
            MLOperandDataType.Int32 => (int.MinValue, int.MaxValue),
            MLOperandDataType.Uint32 => (0, uint.MaxValue),
            MLOperandDataType.Int64 => (long.MinValue, long.MaxValue),
            _ => ((Int128)0, (Int128)ulong.MaxValue),
        };
        return Int128.Clamp(value, min, max);
    }

    /// <summary>Selects the elements of two tensors from a condition (https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-where).</summary>
    public static WebNNTensorData Where(WebNNTensorData condition, WebNNTensorData trueValue, WebNNTensorData falseValue, int[] shape)
    {
        var indicesCondition = WebNNShapes.GetBroadcastIndices(condition.Shape, shape);
        var indicesTrue = WebNNShapes.GetBroadcastIndices(trueValue.Shape, shape);
        var indicesFalse = WebNNShapes.GetBroadcastIndices(falseValue.Shape, shape);
        var result = WebNNTensorData.Create(trueValue.DataType, shape);
        for (var i = 0; i < result.Length; i++)
        {
            if (condition.Integers![indicesCondition[i]] != 0)
            {
                result.CopyElement(i, trueValue, indicesTrue[i]);
            }
            else
            {
                result.CopyElement(i, falseValue, indicesFalse[i]);
            }
        }

        return result;
    }

    /// <summary>The Gauss error function, with the rational approximations of W. J. Cody (relative error below 1e-16).</summary>
    public static double Erf(double x)
    {
        if (double.IsNaN(x))
            return x;

        var ax = Math.Abs(x);
        if (ax < 0.5)
        {
            // erf(x) = x * P(x²) / Q(x²)
            ReadOnlySpan<double> p = [3.16112374387056560e00, 1.13864154151050156e02, 3.77485237685302021e02, 3.20937758913846947e03, 1.85777706184603153e-1];
            ReadOnlySpan<double> q = [2.36012909523441209e01, 2.44024637934444173e02, 1.28261652607737228e03, 2.84423683343917062e03];
            var z = x * x;
            var num = p[4] * z;
            var den = z;
            for (var i = 0; i < 3; i++)
            {
                num = (num + p[i]) * z;
                den = (den + q[i]) * z;
            }

            return x * (num + p[3]) / (den + q[3]);
        }

        double erfc;
        if (ax < 4)
        {
            ReadOnlySpan<double> c = [5.64188496988670089e-1, 8.88314979438837594e00, 6.61191906371416295e01, 2.98635138197400131e02, 8.81952221241769090e02, 1.71204761263407058e03, 2.05107837782607147e03, 1.23033935479799725e03, 2.15311535474403846e-8];
            ReadOnlySpan<double> d = [1.57449261107098347e01, 1.17693950891312499e02, 5.37181101862009858e02, 1.62138957456669019e03, 3.29079923573345963e03, 4.36261909014324716e03, 3.43936767414372164e03, 1.23033935480374942e03];
            var num = c[8] * ax;
            var den = ax;
            for (var i = 0; i < 7; i++)
            {
                num = (num + c[i]) * ax;
                den = (den + d[i]) * ax;
            }

            erfc = (num + c[7]) / (den + d[7]);
        }
        else
        {
            ReadOnlySpan<double> p = [3.05326634961232344e-1, 3.60344899949804439e-1, 1.25781726111229246e-1, 1.60837851487422766e-2, 6.58749161529837803e-4, 1.63153871373020978e-2];
            ReadOnlySpan<double> q = [2.56852019228982242e00, 1.87295284992346725e00, 5.27905102951428412e-1, 6.05183413124413191e-2, 2.33520497626869185e-3];
            var z = 1 / (ax * ax);
            var num = p[5] * z;
            var den = z;
            for (var i = 0; i < 4; i++)
            {
                num = (num + p[i]) * z;
                den = (den + q[i]) * z;
            }

            var r = z * (num + p[4]) / (den + q[4]);
            erfc = (0.56418958354775628695 - r) / ax;
        }

        // erfc(x) = exp(-x²) * R(x), with exp(-x²) computed in two parts to keep its precision
        var xsq = Math.Truncate(ax * 16) / 16;
        var del = (ax - xsq) * (ax + xsq);
        erfc = Math.Exp(-xsq * xsq) * Math.Exp(-del) * erfc;
        var result = 1 - erfc;
        return x < 0 ? -result : result;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Reductions
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Returns the shape of the output of a reduction, and the groups of the input elements reduced to each output element.</summary>
    public static int[] GetReducedShape(int[] shape, bool[] reduced, bool keepDimensions)
    {
        var result = new List<int>(shape.Length);
        for (var i = 0; i < shape.Length; i++)
        {
            if (!reduced[i])
            {
                result.Add(shape[i]);
            }
            else if (keepDimensions)
            {
                result.Add(1);
            }
        }

        return [.. result];
    }

    /// <summary>Returns, for each element of the input, the index of the output element it is reduced to.</summary>
    private static int[] GetReductionTargets(int[] shape, bool[] reduced)
    {
        var outputShape = GetReducedShape(shape, reduced, keepDimensions: true);
        var outputStrides = WebNNShapes.GetStrides(outputShape);
        var count = WebNNShapes.GetElementCount(shape);
        var result = new int[count];
        var index = new int[shape.Length];
        for (var i = 0; i < count; i++)
        {
            var target = 0;
            for (var d = 0; d < shape.Length; d++)
            {
                if (!reduced[d])
                {
                    target += index[d] * outputStrides[d];
                }
            }

            result[i] = target;
            WebNNShapes.Increment(index, shape);
        }

        return result;
    }

    /// <summary>Reduces the elements along axes (https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-reduce).</summary>
    public static WebNNTensorData Reduce(WebNNTensorData x, bool[] reduced, int[] outputShape, string op)
    {
        var targets = GetReductionTargets(x.Shape, reduced);
        var count = WebNNShapes.GetElementCount(outputShape);
        if (x.Integers is { } integers)
        {
            var accumulators = new Int128[count];
            var initialized = new bool[count];
            for (var i = 0; i < integers.Length; i++)
            {
                var t = targets[i];
                var value = integers[i];
                if (!initialized[t])
                {
                    initialized[t] = true;
                    accumulators[t] = op switch
                    {
                        "reduceL1" => Int128.Abs(value),
                        "reduceSumSquare" => value * value,
                        _ => value,
                    };
                    continue;
                }

                accumulators[t] = op switch
                {
                    "reduceL1" => accumulators[t] + Int128.Abs(value),
                    "reduceSumSquare" => accumulators[t] + (value * value),
                    "reduceMax" => Int128.Max(accumulators[t], value),
                    "reduceMin" => Int128.Min(accumulators[t], value),
                    "reduceProduct" => accumulators[t] * value,
                    _ => accumulators[t] + value,
                };
            }

            return WebNNTensorData.FromIntegers(x.DataType, outputShape, accumulators);
        }

        var floats = x.Floats!;
        var sums = new double[count];
        var counts = new int[count];
        var maxima = new double[count];
        if (op is "reduceMax" or "reduceMin" or "reduceProduct" or "reduceLogSumExp")
        {
            Array.Fill(maxima, op == "reduceMin" ? double.PositiveInfinity : double.NegativeInfinity);
            if (op == "reduceProduct")
            {
                Array.Fill(sums, 1);
            }
        }

        if (op == "reduceLogSumExp")
        {
            for (var i = 0; i < floats.Length; i++)
            {
                maxima[targets[i]] = Math.Max(maxima[targets[i]], floats[i]);
            }
        }

        for (var i = 0; i < floats.Length; i++)
        {
            var t = targets[i];
            var value = floats[i];
            counts[t]++;
            switch (op)
            {
                case "reduceL1":
                    sums[t] += Math.Abs(value);
                    break;
                case "reduceL2" or "reduceSumSquare":
                    sums[t] += value * value;
                    break;
                case "reduceLogSumExp":
                    sums[t] += Math.Exp(value - maxima[t]);
                    break;
                case "reduceMax":
                    maxima[t] = double.IsNaN(value) || double.IsNaN(maxima[t]) ? double.NaN : Math.Max(maxima[t], value);
                    break;
                case "reduceMin":
                    maxima[t] = double.IsNaN(value) || double.IsNaN(maxima[t]) ? double.NaN : Math.Min(maxima[t], value);
                    break;
                case "reduceProduct":
                    sums[t] *= value;
                    break;
                default:
                    sums[t] += value;
                    break;
            }
        }

        var result = new double[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = op switch
            {
                "reduceL2" => Math.Sqrt(sums[i]),
                "reduceLogSum" => Math.Log(sums[i]),
                "reduceLogSumExp" => double.IsInfinity(maxima[i]) ? maxima[i] : maxima[i] + Math.Log(sums[i]),
                "reduceMax" or "reduceMin" => maxima[i],
                "reduceMean" => sums[i] / counts[i],
                _ => sums[i],
            };
        }

        return WebNNTensorData.FromFloats(x.DataType, outputShape, result);
    }

    /// <summary>Returns the index of the minimum or of the maximum along an axis (the first one when there are several).</summary>
    public static WebNNTensorData ArgMinMax(WebNNTensorData x, int axis, int[] outputShape, MLOperandDataType outputDataType, bool max)
    {
        var reduced = new bool[x.Shape.Length];
        reduced[axis] = true;
        var targets = GetReductionTargets(x.Shape, reduced);
        var count = WebNNShapes.GetElementCount(outputShape);
        var best = new int[count];
        Array.Fill(best, -1);
        var strides = WebNNShapes.GetStrides(x.Shape);
        for (var i = 0; i < x.Length; i++)
        {
            var t = targets[i];
            if (best[t] < 0)
            {
                best[t] = i;
                continue;
            }

            int comparison;
            if (x.IsFloat)
            {
                comparison = x.Floats![i].CompareTo(x.Floats[best[t]]);
            }
            else
            {
                comparison = x.Integers![i].CompareTo(x.Integers[best[t]]);
            }

            if (max ? comparison > 0 : comparison < 0)
            {
                best[t] = i;
            }
        }

        var result = new Int128[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = best[i] / strides[axis] % x.Shape[axis];
        }

        return WebNNTensorData.FromIntegers(outputDataType, outputShape, result);
    }

    /// <summary>Computes the softmax along an axis.</summary>
    public static WebNNTensorData Softmax(WebNNTensorData x, int axis)
    {
        var reduced = new bool[x.Shape.Length];
        reduced[axis] = true;
        var targets = GetReductionTargets(x.Shape, reduced);
        var count = x.Length / x.Shape[axis];
        var maxima = new double[count];
        Array.Fill(maxima, double.NegativeInfinity);
        var floats = x.Floats!;
        for (var i = 0; i < floats.Length; i++)
        {
            maxima[targets[i]] = Math.Max(maxima[targets[i]], floats[i]);
        }

        var sums = new double[count];
        var exponentials = new double[floats.Length];
        for (var i = 0; i < floats.Length; i++)
        {
            exponentials[i] = Math.Exp(floats[i] - maxima[targets[i]]);
            sums[targets[i]] += exponentials[i];
        }

        for (var i = 0; i < floats.Length; i++)
        {
            exponentials[i] /= sums[targets[i]];
        }

        return WebNNTensorData.FromFloats(x.DataType, x.Shape, exponentials);
    }

    /// <summary>Computes the cumulative sums along an axis.</summary>
    public static WebNNTensorData CumulativeSum(WebNNTensorData x, int axis, bool exclusive, bool reversed)
    {
        var result = WebNNTensorData.Create(x.DataType, x.Shape);
        var strides = WebNNShapes.GetStrides(x.Shape);
        var size = x.Shape[axis];
        var stride = strides[axis];
        for (var i = 0; i < x.Length; i++)
        {
            // The first element of each line along the axis computes the line
            if (i / stride % size != 0)
                continue;

            double floatSum = 0;
            Int128 integerSum = 0;
            for (var k = 0; k < size; k++)
            {
                var position = reversed ? size - 1 - k : k;
                var index = i + (position * stride);
                if (x.IsFloat)
                {
                    if (exclusive)
                    {
                        result.Floats![index] = floatSum;
                    }

                    floatSum = WebNNTensorData.RoundFloat(x.DataType, floatSum + x.Floats![index]);
                    if (!exclusive)
                    {
                        result.Floats![index] = floatSum;
                    }
                }
                else
                {
                    if (exclusive)
                    {
                        result.Integers![index] = WebNNTensorData.WrapInteger(x.DataType, integerSum);
                    }

                    integerSum += x.Integers![index];
                    if (!exclusive)
                    {
                        result.Integers![index] = WebNNTensorData.WrapInteger(x.DataType, integerSum);
                    }
                }
            }
        }

        return result;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Data movement
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Creates a tensor whose elements are copied from the elements of another tensor at computed indices.</summary>
    public static WebNNTensorData Gather(WebNNTensorData x, int[] shape, Func<int[], int> getSourceIndex)
    {
        var result = WebNNTensorData.Create(x.DataType, shape);
        var index = new int[shape.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result.CopyElement(i, x, getSourceIndex(index));
            WebNNShapes.Increment(index, shape);
        }

        return result;
    }

    /// <summary>Returns the flat index of a multi-dimensional index.</summary>
    public static int Flatten(ReadOnlySpan<int> index, ReadOnlySpan<int> strides)
    {
        var result = 0;
        for (var d = 0; d < index.Length; d++)
        {
            result += index[d] * strides[d];
        }

        return result;
    }

    /// <summary>Normalizes an index along a dimension: a negative index counts from the end, and the index is clamped to the dimension.</summary>
    public static int NormalizeIndex(Int128 index, int size)
    {
        if (index < 0)
        {
            index += size;
        }

        return (int)Int128.Clamp(index, 0, size - 1);
    }

    /// <summary>Multiplies matrices, with the broadcasting of the batch dimensions.</summary>
    public static WebNNTensorData Matmul(WebNNTensorData a, WebNNTensorData b, int[] outputShape)
    {
        var rank = outputShape.Length;
        var m = outputShape[rank - 2];
        var n = outputShape[rank - 1];
        var k = a.Shape[^1];
        var batchShape = outputShape.AsSpan(..^2);
        var batchCount = WebNNShapes.GetElementCount(batchShape);
        var batchA = WebNNShapes.GetBroadcastIndices(a.Shape.AsSpan(..^2), batchShape);
        var batchB = WebNNShapes.GetBroadcastIndices(b.Shape.AsSpan(..^2), batchShape);
        var result = new double[batchCount * m * n];
        var floatsA = a.Floats!;
        var floatsB = b.Floats!;
        for (var batch = 0; batch < batchCount; batch++)
        {
            var offsetA = batchA[batch] * m * k;
            var offsetB = batchB[batch] * k * n;
            for (var i = 0; i < m; i++)
            {
                for (var j = 0; j < n; j++)
                {
                    double sum = 0;
                    for (var p = 0; p < k; p++)
                    {
                        sum += floatsA[offsetA + (i * k) + p] * floatsB[offsetB + (p * n) + j];
                    }

                    result[(batch * m * n) + (i * n) + j] = sum;
                }
            }
        }

        return WebNNTensorData.FromFloats(a.DataType, outputShape, result);
    }
}
