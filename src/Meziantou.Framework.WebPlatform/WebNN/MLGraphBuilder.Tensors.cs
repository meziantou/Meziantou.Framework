namespace Meziantou.Framework.WebPlatform.WebNN;

// The operators that reshape, reorder or select the elements, the reductions and the matrix products.
public sealed partial class MLGraphBuilder
{
    /// <summary>The maximum number of outputs of split.</summary>
    private const int MaxSplitOutputs = 4096;

    private MLOperand PrepareSingle(string op, MLOperand input, MLOperatorOptions? options, out string label)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateOperands(input);
        label = GetLabel(options);
        CheckLimits(op, "input", input, label);
        return input;
    }

    private static int[] ToShape(IReadOnlyList<uint> dimensions, string label, string op)
    {
        var shape = new int[dimensions.Count];
        for (var i = 0; i < shape.Length; i++)
        {
            if (dimensions[i] == 0 || dimensions[i] > int.MaxValue)
                throw Error(label, $"A dimension of the new shape of {op} is 0 or too large");

            shape[i] = (int)dimensions[i];
        }

        return shape;
    }

    /// <summary>Changes the shape without changing the elements (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reshape).</summary>
    /// <param name="input">The input.</param>
    /// <param name="newShape">The new shape: it has the same number of elements.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reshape"/>
    [IdlMember("reshape", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reshape")]
    public MLOperand Reshape(MLOperand input, IReadOnlyList<uint> newShape, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(newShape);
        PrepareSingle("reshape", input, options, out var label);
        var shape = ToShape(newShape, label, "reshape");
        if (!WebNNValidation.TryGetByteLength(input.DataType, shape, out _) || WebNNShapes.GetElementCount(shape) != WebNNShapes.GetElementCount(input.InternalShape))
            throw Error(label, "The new shape of reshape does not have the number of elements of the input");

        return AddOperator("reshape", "output", label, input.DataType, shape, [input], v => v[0].WithShape(shape));
    }

    /// <summary>Broadcasts the input to a new shape (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-expand).</summary>
    /// <param name="input">The input.</param>
    /// <param name="newShape">The new shape.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-expand"/>
    [IdlMember("expand", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-expand")]
    public MLOperand Expand(MLOperand input, IReadOnlyList<uint> newShape, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(newShape);
        PrepareSingle("expand", input, options, out var label);
        var target = ToShape(newShape, label, "expand");
        var shape = WebNNShapes.BroadcastBidirectionally(input.InternalShape, target) ?? throw Error(label, "The input of expand cannot be broadcast to the new shape");
        return AddOperator("expand", "output", label, input.DataType, shape, [input], v =>
        {
            var indices = WebNNShapes.GetBroadcastIndices(v[0].Shape, shape);
            return WebNNKernels.Gather(v[0], shape, index => indices[WebNNKernels.Flatten(index, WebNNShapes.GetStrides(shape))]);
        });
    }

    /// <summary>Permutes the dimensions (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-transpose).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the permutation, reversed dimensions by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-transpose"/>
    [IdlMember("transpose", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-transpose")]
    public MLOperand Transpose(MLOperand input, MLTransposeOptions? options = null)
    {
        PrepareSingle("transpose", input, options, out var label);
        var rank = input.Rank;
        var permutation = options?.Permutation is { } p ? p.Select(a => (long)a).ToArray() : Enumerable.Range(0, rank).Reverse().Select(a => (long)a).ToArray();
        if (permutation.Length != rank || permutation.Any(a => a >= rank) || permutation.Distinct().Count() != rank)
            throw Error(label, "The permutation of transpose is not a permutation of the dimensions");

        var axes = Array.ConvertAll(permutation, a => (int)a);
        var shape = Array.ConvertAll(axes, a => input.InternalShape[a]);
        return AddOperator("transpose", "output", label, input.DataType, shape, [input], v =>
        {
            var strides = WebNNShapes.GetStrides(v[0].Shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var source = 0;
                for (var d = 0; d < index.Length; d++)
                {
                    source += index[d] * strides[axes[d]];
                }

                return source;
            });
        });
    }

    /// <summary>Concatenates tensors along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-concat).</summary>
    /// <param name="inputs">The inputs: the same data type, and the same dimensions except along the axis.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-concat"/>
    [IdlMember("concat", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-concat")]
    public MLOperand Concat(IReadOnlyList<MLOperand> inputs, uint axis, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ValidateOperands([.. inputs]);
        var label = GetLabel(options);
        if (inputs.Count == 0)
            throw Error(label, "The inputs of concat are empty");

        var first = inputs[0];
        foreach (var input in inputs)
        {
            CheckLimits("concat", "inputs", input, label);
        }

        if (axis >= first.Rank)
            throw Error(label, "The axis of concat is greater than the rank of the inputs");

        var a = (int)axis;
        long size = 0;
        foreach (var input in inputs)
        {
            if (input.DataType != first.DataType || input.Rank != first.Rank)
                throw Error(label, "The inputs of concat have different data types or ranks");

            for (var d = 0; d < first.Rank; d++)
            {
                if (d != a && input.InternalShape[d] != first.InternalShape[d])
                    throw Error(label, "The inputs of concat have different dimensions");
            }

            size += input.InternalShape[a];
        }

        if (size > int.MaxValue)
            throw Error(label, "The output of concat is too large");

        var shape = (int[])first.InternalShape.Clone();
        shape[a] = (int)size;
        var operands = inputs.ToArray();
        return AddOperator("concat", "output", label, first.DataType, shape, operands, v =>
        {
            var result = WebNNTensorData.Create(first.DataType, shape);
            var strides = WebNNShapes.GetStrides(shape);
            var offset = 0;
            foreach (var part in v)
            {
                var index = new int[shape.Length];
                for (var i = 0; i < part.Length; i++)
                {
                    index[a] += offset;
                    result.CopyElement(WebNNKernels.Flatten(index, strides), part, i);
                    index[a] -= offset;
                    WebNNShapes.Increment(index, part.Shape);
                }

                offset += part.Shape[a];
            }

            return result;
        });
    }

    /// <summary>Extracts a part of the input (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-slice).</summary>
    /// <param name="input">The input.</param>
    /// <param name="starts">The start of the part along each dimension.</param>
    /// <param name="sizes">The size of the part along each dimension.</param>
    /// <param name="options">The options: the strides.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-slice"/>
    [IdlMember("slice", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-slice")]
    public MLOperand Slice(MLOperand input, IReadOnlyList<uint> starts, IReadOnlyList<uint> sizes, MLSliceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(starts);
        ArgumentNullException.ThrowIfNull(sizes);
        PrepareSingle("slice", input, options, out var label);
        var rank = input.Rank;
        if (starts.Count != rank || sizes.Count != rank)
            throw Error(label, "The starts and the sizes of slice do not have the rank of the input");

        var strides = options?.Strides;
        if (strides is not null && strides.Count != rank)
            throw Error(label, "The strides of slice do not have the rank of the input");

        var shape = new int[rank];
        var startValues = new int[rank];
        var strideValues = new int[rank];
        for (var d = 0; d < rank; d++)
        {
            var stride = strides?[d] ?? 1;
            if (sizes[d] == 0 || stride == 0 || stride > sizes[d])
                throw Error(label, "A size or a stride of slice is 0, or a stride is greater than the size");

            if ((ulong)starts[d] + sizes[d] > (ulong)input.InternalShape[d])
                throw Error(label, "The part of slice is out of the input");

            startValues[d] = (int)starts[d];
            strideValues[d] = (int)stride;
            shape[d] = (int)((sizes[d] + stride - 1) / stride);
        }

        return AddOperator("slice", "output", label, input.DataType, shape, [input], v =>
        {
            var inputStrides = WebNNShapes.GetStrides(v[0].Shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var source = 0;
                for (var d = 0; d < index.Length; d++)
                {
                    source += (startValues[d] + (index[d] * strideValues[d])) * inputStrides[d];
                }

                return source;
            });
        });
    }

    /// <summary>Splits the input along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-split).</summary>
    /// <param name="input">The input.</param>
    /// <param name="splits">The number of parts of the same size (an <see cref="uint"/>), or the sizes of the parts (a list of <see cref="uint"/>).</param>
    /// <param name="options">The options: the axis.</param>
    /// <returns>The output operands.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-split"/>
    [IdlMember("split", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-split")]
    public IReadOnlyList<MLOperand> Split(MLOperand input, object? splits, MLSplitOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(splits);
        PrepareSingle("split", input, options, out var label);
        var axis = options?.Axis ?? 0;
        if (axis >= input.Rank)
            throw Error(label, "The axis of split is greater than the rank of the input");

        var a = (int)axis;
        var dimension = input.InternalShape[a];
        int[] sizes;
        if (splits is IEnumerable<uint> list)
        {
            sizes = [.. list.Select(s => s is 0 or > int.MaxValue ? -1 : (int)s)];
            if (sizes.Length == 0 || sizes.Any(s => s <= 0) || sizes.Sum(s => (long)s) != dimension)
                throw Error(label, "The sizes of split are 0 or their sum is not the dimension of the input");
        }
        else
        {
            var count = Convert.ToUInt32(splits, System.Globalization.CultureInfo.InvariantCulture);
            if (count == 0 || dimension % count != 0)
                throw Error(label, "The number of parts of split does not divide the dimension of the input");

            sizes = Enumerable.Repeat((int)(dimension / count), (int)count).ToArray();
        }

        if (sizes.Length > MaxSplitOutputs)
            throw Error(label, $"split cannot create more than {MaxSplitOutputs} outputs");

        var shapes = new int[sizes.Length][];
        var starts = new int[sizes.Length];
        var start = 0;
        for (var i = 0; i < sizes.Length; i++)
        {
            shapes[i] = (int[])input.InternalShape.Clone();
            shapes[i][a] = sizes[i];
            starts[i] = start;
            start += sizes[i];
        }

        return AddOperator("split", "outputs", label, input.DataType, shapes, [input], v =>
        {
            var strides = WebNNShapes.GetStrides(v[0].Shape);
            var results = new WebNNTensorData[shapes.Length];
            for (var i = 0; i < shapes.Length; i++)
            {
                var offset = starts[i];
                results[i] = WebNNKernels.Gather(v[0], shapes[i], index =>
                {
                    index[a] += offset;
                    var source = WebNNKernels.Flatten(index, strides);
                    index[a] -= offset;
                    return source;
                });
            }

            return results;
        });
    }

    /// <summary>Repeats the input along each dimension (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tile).</summary>
    /// <param name="input">The input.</param>
    /// <param name="repetitions">The number of repetitions along each dimension.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tile"/>
    [IdlMember("tile", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tile")]
    public MLOperand Tile(MLOperand input, IReadOnlyList<uint> repetitions, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(repetitions);
        PrepareSingle("tile", input, options, out var label);
        if (repetitions.Count != input.Rank)
            throw Error(label, "The repetitions of tile do not have the rank of the input");

        var shape = new int[input.Rank];
        for (var d = 0; d < shape.Length; d++)
        {
            var size = (long)input.InternalShape[d] * repetitions[d];
            if (repetitions[d] == 0 || size > int.MaxValue)
                throw Error(label, "A repetition of tile is 0 or too large");

            shape[d] = (int)size;
        }

        return AddOperator("tile", "output", label, input.DataType, shape, [input], v =>
        {
            var strides = WebNNShapes.GetStrides(v[0].Shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var source = 0;
                for (var d = 0; d < index.Length; d++)
                {
                    source += index[d] % v[0].Shape[d] * strides[d];
                }

                return source;
            });
        });
    }

    /// <summary>Reverses the order of the elements along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reverse).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reverse"/>
    [IdlMember("reverse", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reverse")]
    public MLOperand Reverse(MLOperand input, MLReverseOptions? options = null)
    {
        PrepareSingle("reverse", input, options, out var label);
        var reversed = GetAxes(options?.Axes, input.Rank, label, "reverse");
        var shape = input.InternalShape;
        return AddOperator("reverse", "output", label, input.DataType, shape, [input], v =>
        {
            var strides = WebNNShapes.GetStrides(shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var source = 0;
                for (var d = 0; d < index.Length; d++)
                {
                    source += (reversed[d] ? shape[d] - 1 - index[d] : index[d]) * strides[d];
                }

                return source;
            });
        });
    }

    /// <summary>Returns the axes as flags: all the axes when the list is null; throws for an axis out of range or repeated.</summary>
    private static bool[] GetAxes(IReadOnlyList<uint>? axes, int rank, string label, string op)
    {
        var result = new bool[rank];
        if (axes is null)
        {
            Array.Fill(result, true);
            return result;
        }

        foreach (var axis in axes)
        {
            if (axis >= rank || result[axis])
                throw Error(label, $"An axis of {op} is out of range or repeated");

            result[axis] = true;
        }

        return result;
    }

    /// <summary>Pads the input (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pad).</summary>
    /// <param name="input">The input.</param>
    /// <param name="beginningPadding">The padding before the elements along each dimension.</param>
    /// <param name="endingPadding">The padding after the elements along each dimension.</param>
    /// <param name="options">The options: the mode and the value of the constant padding.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pad"/>
    [IdlMember("pad", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pad")]
    public MLOperand Pad(MLOperand input, IReadOnlyList<uint> beginningPadding, IReadOnlyList<uint> endingPadding, MLPadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(beginningPadding);
        ArgumentNullException.ThrowIfNull(endingPadding);
        PrepareSingle("pad", input, options, out var label);
        var rank = input.Rank;
        if (beginningPadding.Count != rank || endingPadding.Count != rank)
            throw Error(label, "The paddings of pad do not have the rank of the input");

        var mode = options?.Mode ?? MLPaddingMode.Constant;
        var value = WebNNTensorData.FromNumber(input.DataType, options?.Value is { } v ? WebNNValidation.ToNumber(v, input.DataType, label) : 0d);
        var shape = new int[rank];
        var begin = new int[rank];
        for (var d = 0; d < rank; d++)
        {
            var size = (long)input.InternalShape[d] + beginningPadding[d] + endingPadding[d];
            if (size > int.MaxValue)
                throw Error(label, "The output of pad is too large");

            if (mode == MLPaddingMode.Reflection && (beginningPadding[d] >= input.InternalShape[d] || endingPadding[d] >= input.InternalShape[d]))
                throw Error(label, "The reflection padding of pad is larger than the input");

            shape[d] = (int)size;
            begin[d] = (int)beginningPadding[d];
        }

        return AddOperator("pad", "output", label, input.DataType, shape, [input], values =>
        {
            var x = values[0];
            var strides = WebNNShapes.GetStrides(x.Shape);
            var result = WebNNTensorData.Create(x.DataType, shape);
            var index = new int[rank];
            for (var i = 0; i < result.Length; i++)
            {
                var source = 0;
                var outside = false;
                for (var d = 0; d < rank; d++)
                {
                    var position = index[d] - begin[d];
                    var size = x.Shape[d];
                    if (position < 0 || position >= size)
                    {
                        switch (mode)
                        {
                            case MLPaddingMode.Edge:
                                position = Math.Clamp(position, 0, size - 1);
                                break;
                            case MLPaddingMode.Reflection:
                                position = position < 0 ? -position : (2 * (size - 1)) - position;
                                break;
                            default:
                                outside = true;
                                break;
                        }
                    }

                    source += position * strides[d];
                }

                if (outside)
                {
                    result.CopyElement(i, value, 0);
                }
                else
                {
                    result.CopyElement(i, x, source);
                }

                WebNNShapes.Increment(index, shape);
            }

            return result;
        });
    }

    /// <summary>Keeps the upper or the lower triangle of the last two dimensions (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-triangular).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the triangle and the diagonal.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-triangular"/>
    [IdlMember("triangular", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-triangular")]
    public MLOperand Triangular(MLOperand input, MLTriangularOptions? options = null)
    {
        PrepareSingle("triangular", input, options, out var label);
        var upper = options?.Upper ?? true;
        var diagonal = (long)(options?.Diagonal ?? 0);
        var shape = input.InternalShape;
        return AddOperator("triangular", "output", label, input.DataType, shape, [input], v =>
        {
            var result = WebNNTensorData.Create(v[0].DataType, shape);
            var index = new int[shape.Length];
            for (var i = 0; i < result.Length; i++)
            {
                var row = index[^2];
                var column = index[^1];
                var keep = upper ? column - row >= diagonal : column - row <= diagonal;
                if (keep)
                {
                    result.CopyElement(i, v[0], i);
                }

                WebNNShapes.Increment(index, shape);
            }

            return result;
        });
    }

    /// <summary>Selects the elements of two tensors from a condition, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-where).</summary>
    /// <param name="condition">The uint8 condition: an element that is not 0 selects the element of <paramref name="trueValue"/>.</param>
    /// <param name="trueValue">The values selected when the condition is true.</param>
    /// <param name="falseValue">The values selected when the condition is false, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-where"/>
    [IdlMember("where", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-where")]
    public MLOperand Where(MLOperand condition, MLOperand trueValue, MLOperand falseValue, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(trueValue);
        ArgumentNullException.ThrowIfNull(falseValue);
        ValidateOperands(condition, trueValue, falseValue);
        var label = GetLabel(options);
        CheckLimits("where", "condition", condition, label);
        CheckLimits("where", "trueValue", trueValue, label);
        CheckLimits("where", "falseValue", falseValue, label);
        if (trueValue.DataType != falseValue.DataType)
            throw Error(label, "The values of where have different data types");

        var valueShape = WebNNShapes.BroadcastBidirectionally(trueValue.InternalShape, falseValue.InternalShape) ?? throw Error(label, "The values of where cannot be broadcast");
        var shape = WebNNShapes.BroadcastBidirectionally(condition.InternalShape, valueShape) ?? throw Error(label, "The condition of where cannot be broadcast");
        return AddOperator("where", "output", label, trueValue.DataType, shape, [condition, trueValue, falseValue], v => WebNNKernels.Where(v[0], v[1], v[2], shape));
    }

    /// <summary>Gathers the slices of the input along an axis at indices (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gather).</summary>
    /// <param name="input">The input.</param>
    /// <param name="indices">The indices: a negative index counts from the end, and an index out of range is clamped.</param>
    /// <param name="options">The options: the axis.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gather"/>
    [IdlMember("gather", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gather")]
    public MLOperand Gather(MLOperand input, MLOperand indices, MLGatherOptions? options = null)
    {
        PrepareGather("gather", input, indices, options, out var label);
        var axis = options?.Axis ?? 0;
        if (axis >= input.Rank)
            throw Error(label, "The axis of gather is greater than the rank of the input");

        var a = (int)axis;
        int[] shape = [.. input.InternalShape[..a], .. indices.InternalShape, .. input.InternalShape[(a + 1)..]];
        var indicesRank = indices.Rank;
        return AddOperator("gather", "output", label, input.DataType, shape, [input, indices], v =>
        {
            var inputStrides = WebNNShapes.GetStrides(v[0].Shape);
            var indicesStrides = WebNNShapes.GetStrides(v[1].Shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var position = WebNNKernels.NormalizeIndex(v[1].Integers![WebNNKernels.Flatten(index.AsSpan(a, indicesRank), indicesStrides)], v[0].Shape[a]);
                var source = position * inputStrides[a];
                for (var d = 0; d < a; d++)
                {
                    source += index[d] * inputStrides[d];
                }

                for (var d = a + 1; d < v[0].Shape.Length; d++)
                {
                    source += index[d - 1 + indicesRank] * inputStrides[d];
                }

                return source;
            });
        });
    }

    /// <summary>Gathers the elements of the input along an axis at indices of the same rank (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gatherelements).</summary>
    /// <param name="input">The input.</param>
    /// <param name="indices">The indices: the same rank as the input, and the same dimensions except along the axis.</param>
    /// <param name="options">The options: the axis.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gatherelements"/>
    [IdlMember("gatherElements", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gatherelements")]
    public MLOperand GatherElements(MLOperand input, MLOperand indices, MLGatherOptions? options = null)
    {
        PrepareGather("gatherElements", input, indices, options, out var label);
        var axis = options?.Axis ?? 0;
        if (axis >= input.Rank)
            throw Error(label, "The axis of gatherElements is greater than the rank of the input");

        var a = (int)axis;
        if (indices.Rank != input.Rank)
            throw Error(label, "The indices of gatherElements do not have the rank of the input");

        for (var d = 0; d < input.Rank; d++)
        {
            if (d != a && indices.InternalShape[d] != input.InternalShape[d])
                throw Error(label, "The dimensions of the indices of gatherElements do not match the input");
        }

        var shape = indices.InternalShape;
        return AddOperator("gatherElements", "output", label, input.DataType, shape, [input, indices], v =>
        {
            var inputStrides = WebNNShapes.GetStrides(v[0].Shape);
            var indicesStrides = WebNNShapes.GetStrides(shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var position = WebNNKernels.NormalizeIndex(v[1].Integers![WebNNKernels.Flatten(index, indicesStrides)], v[0].Shape[a]);
                var source = 0;
                for (var d = 0; d < index.Length; d++)
                {
                    source += (d == a ? position : index[d]) * inputStrides[d];
                }

                return source;
            });
        });
    }

    /// <summary>Gathers the slices of the input at multi-dimensional indices (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gathernd).</summary>
    /// <param name="input">The input.</param>
    /// <param name="indices">The indices: the last dimension is the number of the first dimensions of the input it indexes.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gathernd"/>
    [IdlMember("gatherND", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gathernd")]
    public MLOperand GatherND(MLOperand input, MLOperand indices, MLOperatorOptions? options = null)
    {
        PrepareGather("gatherND", input, indices, options, out var label);
        var k = indices.InternalShape[^1];
        if (k > input.Rank)
            throw Error(label, "The last dimension of the indices of gatherND is greater than the rank of the input");

        int[] shape = [.. indices.InternalShape[..^1], .. input.InternalShape[k..]];
        var batchRank = indices.Rank - 1;
        return AddOperator("gatherND", "output", label, input.DataType, shape, [input, indices], v =>
        {
            var inputStrides = WebNNShapes.GetStrides(v[0].Shape);
            var indicesStrides = WebNNShapes.GetStrides(v[1].Shape);
            return WebNNKernels.Gather(v[0], shape, index =>
            {
                var indicesOffset = WebNNKernels.Flatten(index.AsSpan(0, batchRank), indicesStrides.AsSpan(0, batchRank));
                var source = 0;
                for (var d = 0; d < k; d++)
                {
                    source += WebNNKernels.NormalizeIndex(v[1].Integers![indicesOffset + d], v[0].Shape[d]) * inputStrides[d];
                }

                for (var d = k; d < v[0].Shape.Length; d++)
                {
                    source += index[batchRank + d - k] * inputStrides[d];
                }

                return source;
            });
        });
    }

    private void PrepareGather(string op, MLOperand input, MLOperand indices, MLOperatorOptions? options, out string label)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(indices);
        ValidateOperands(input, indices);
        label = GetLabel(options);
        CheckLimits(op, "input", input, label);
        CheckLimits(op, "indices", indices, label);
    }

    private MLOperand ReduceOperator(string op, MLOperand input, MLReduceOptions? options)
    {
        PrepareSingle(op, input, options, out var label);
        var reduced = GetAxes(options?.Axes, input.Rank, label, op);
        var shape = WebNNKernels.GetReducedShape(input.InternalShape, reduced, options?.KeepDimensions ?? false);
        return AddOperator(op, "output", label, input.DataType, shape, [input], v => WebNNKernels.Reduce(v[0], reduced, shape, op));
    }

#pragma warning disable CS1573 // The parameters of the reductions are the same
    /// <summary>Computes the sums of the absolute values along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel1).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel1"/>
    [IdlMember("reduceL1", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel1")]
    public MLOperand ReduceL1(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceL1", input, options);

    /// <summary>Computes the Euclidean norms along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel2).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel2"/>
    [IdlMember("reduceL2", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducel2")]
    public MLOperand ReduceL2(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceL2", input, options);

    /// <summary>Computes the logarithms of the sums along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsum).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsum"/>
    [IdlMember("reduceLogSum", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsum")]
    public MLOperand ReduceLogSum(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceLogSum", input, options);

    /// <summary>Computes the logarithms of the sums of the exponentials along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsumexp).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsumexp"/>
    [IdlMember("reduceLogSumExp", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducelogsumexp")]
    public MLOperand ReduceLogSumExp(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceLogSumExp", input, options);

    /// <summary>Computes the maximums along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemax).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemax"/>
    [IdlMember("reduceMax", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemax")]
    public MLOperand ReduceMax(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceMax", input, options);

    /// <summary>Computes the means along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemean).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemean"/>
    [IdlMember("reduceMean", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemean")]
    public MLOperand ReduceMean(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceMean", input, options);

    /// <summary>Computes the minimums along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemin).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemin"/>
    [IdlMember("reduceMin", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducemin")]
    public MLOperand ReduceMin(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceMin", input, options);

    /// <summary>Computes the products along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reduceproduct).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reduceproduct"/>
    [IdlMember("reduceProduct", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reduceproduct")]
    public MLOperand ReduceProduct(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceProduct", input, options);

    /// <summary>Computes the sums along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesum).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesum"/>
    [IdlMember("reduceSum", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesum")]
    public MLOperand ReduceSum(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceSum", input, options);

    /// <summary>Computes the sums of the squares along axes (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesumsquare).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the axes, all the axes by default.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesumsquare"/>
    [IdlMember("reduceSumSquare", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reducesumsquare")]
    public MLOperand ReduceSumSquare(MLOperand input, MLReduceOptions? options = null) => ReduceOperator("reduceSumSquare", input, options);
#pragma warning restore CS1573

    /// <summary>Returns the indices of the minimums along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmin).</summary>
    /// <param name="input">The input.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmin"/>
    [IdlMember("argMin", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmin")]
    public MLOperand ArgMin(MLOperand input, uint axis, MLArgMinMaxOptions? options = null) => ArgMinMax("argMin", input, axis, options, max: false);

    /// <summary>Returns the indices of the maximums along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmax).</summary>
    /// <param name="input">The input.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmax"/>
    [IdlMember("argMax", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-argmax")]
    public MLOperand ArgMax(MLOperand input, uint axis, MLArgMinMaxOptions? options = null) => ArgMinMax("argMax", input, axis, options, max: true);

    private MLOperand ArgMinMax(string op, MLOperand input, uint axis, MLArgMinMaxOptions? options, bool max)
    {
        PrepareSingle(op, input, options, out var label);
        if (axis >= input.Rank)
            throw Error(label, $"The axis of {op} is greater than the rank of the input");

        var a = (int)axis;
        var reduced = new bool[input.Rank];
        reduced[a] = true;
        var shape = WebNNKernels.GetReducedShape(input.InternalShape, reduced, options?.KeepDimensions ?? false);
        var outputDataType = options?.OutputDataType ?? MLOperandDataType.Int32;
        return AddOperator(op, "output", label, outputDataType, shape, [input], v => WebNNKernels.ArgMinMax(v[0], a, shape, outputDataType, max));
    }

    /// <summary>Computes the softmax along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softmax).</summary>
    /// <param name="input">The input.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softmax"/>
    [IdlMember("softmax", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softmax")]
    public MLOperand Softmax(MLOperand input, uint axis, MLOperatorOptions? options = null)
    {
        PrepareSingle("softmax", input, options, out var label);
        if (axis >= input.Rank)
            throw Error(label, "The axis of softmax is greater than the rank of the input");

        var a = (int)axis;
        return AddOperator("softmax", "output", label, input.DataType, input.InternalShape, [input], v => WebNNKernels.Softmax(v[0], a));
    }

    /// <summary>Computes the cumulative sums along an axis (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cumulativesum).</summary>
    /// <param name="input">The input.</param>
    /// <param name="axis">The axis.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cumulativesum"/>
    [IdlMember("cumulativeSum", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cumulativesum")]
    public MLOperand CumulativeSum(MLOperand input, uint axis, MLCumulativeSumOptions? options = null)
    {
        PrepareSingle("cumulativeSum", input, options, out var label);
        if (axis >= input.Rank)
            throw Error(label, "The axis of cumulativeSum is greater than the rank of the input");

        var a = (int)axis;
        var exclusive = options?.Exclusive ?? false;
        var reversed = options?.Reversed ?? false;
        return AddOperator("cumulativeSum", "output", label, input.DataType, input.InternalShape, [input], v => WebNNKernels.CumulativeSum(v[0], a, exclusive, reversed));
    }

    /// <summary>Multiplies matrices, with the broadcasting of the batch dimensions (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-matmul).</summary>
    /// <param name="a">The first matrices.</param>
    /// <param name="b">The second matrices, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-matmul"/>
    [IdlMember("matmul", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-matmul")]
    public MLOperand Matmul(MLOperand a, MLOperand b, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ValidateOperands(a, b);
        var label = GetLabel(options);
        CheckLimits("matmul", "a", a, label);
        CheckLimits("matmul", "b", b, label);
        if (a.DataType != b.DataType)
            throw Error(label, "The inputs of matmul have different data types");

        if (a.InternalShape[^1] != b.InternalShape[^2])
            throw Error(label, "The number of columns of the first input of matmul is not the number of rows of the second input");

        var batch = WebNNShapes.BroadcastBidirectionally(a.InternalShape.AsSpan(..^2), b.InternalShape.AsSpan(..^2)) ?? throw Error(label, "The batch dimensions of the inputs of matmul cannot be broadcast");
        int[] shape = [.. batch, a.InternalShape[^2], b.InternalShape[^1]];
        return AddOperator("matmul", "output", label, a.DataType, shape, [a, b], v => WebNNKernels.Matmul(v[0], v[1], shape));
    }

    /// <summary>Computes alpha × A × B + beta × C (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gemm).</summary>
    /// <param name="a">The first matrix.</param>
    /// <param name="b">The second matrix, of the same data type.</param>
    /// <param name="options">The options: the third operand, the coefficients and the transpositions.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gemm"/>
    [IdlMember("gemm", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gemm")]
    public MLOperand Gemm(MLOperand a, MLOperand b, MLGemmOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var c = options?.C;
        ValidateOperands(a, b, c);
        var label = GetLabel(options);
        CheckLimits("gemm", "a", a, label);
        CheckLimits("gemm", "b", b, label);
        if (c is not null)
        {
            CheckLimits("gemm", "c", c, label);
        }

        if (a.DataType != b.DataType || (c is not null && c.DataType != a.DataType))
            throw Error(label, "The inputs of gemm have different data types");

        var alpha = options?.Alpha ?? 1;
        var beta = options?.Beta ?? 1;
        if (!double.IsFinite(alpha) || !double.IsFinite(beta))
            throw Error(label, "The alpha and the beta of gemm must be finite");

        var aTranspose = options?.ATranspose ?? false;
        var bTranspose = options?.BTranspose ?? false;
        var m = aTranspose ? a.InternalShape[1] : a.InternalShape[0];
        var k = aTranspose ? a.InternalShape[0] : a.InternalShape[1];
        var kb = bTranspose ? b.InternalShape[1] : b.InternalShape[0];
        var n = bTranspose ? b.InternalShape[0] : b.InternalShape[1];
        if (k != kb)
            throw Error(label, "The number of columns of the first input of gemm is not the number of rows of the second input");

        int[] shape = [m, n];
        if (c is not null && !WebNNShapes.CanBroadcastTo(c.InternalShape, shape))
            throw Error(label, "The third input of gemm cannot be broadcast to the output");

        return AddOperator("gemm", "output", label, a.DataType, shape, [a, b, c], v =>
        {
            var x = v[0].Floats!;
            var y = v[1].Floats!;
            var cIndices = c is null ? null : WebNNShapes.GetBroadcastIndices(v[2].Shape, shape);
            var result = new double[m * n];
            for (var i = 0; i < m; i++)
            {
                for (var j = 0; j < n; j++)
                {
                    double sum = 0;
                    for (var p = 0; p < k; p++)
                    {
                        var valueA = aTranspose ? x[(p * m) + i] : x[(i * k) + p];
                        var valueB = bTranspose ? y[(j * k) + p] : y[(p * n) + j];
                        sum += valueA * valueB;
                    }

                    var value = alpha * sum;
                    if (cIndices is not null)
                    {
                        value += beta * v[2].Floats![cIndices[(i * n) + j]];
                    }

                    result[(i * n) + j] = value;
                }
            }

            return WebNNTensorData.FromFloats(a.DataType, shape, result);
        });
    }
}
