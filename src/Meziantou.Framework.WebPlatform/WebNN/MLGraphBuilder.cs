using System.Numerics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>
/// Builds a graph of operators (https://webmachinelearning.github.io/webnn/#mlgraphbuilder): the inputs, the constants and the
/// operators create operands whose data type and shape are validated when they are created, then <see cref="Build"/> creates
/// the graph that computes the outputs. A builder builds one graph.
/// </summary>
/// <remarks>
/// The operators accept the data types and the ranks of <see cref="MLContext.OpSupportLimits"/>: the ones the specification
/// requires of every implementation. An invalid argument throws a <see cref="TypeErrorException"/> whose message starts with
/// the label of the operator in brackets.
/// </remarks>
/// <seealso href="https://webmachinelearning.github.io/webnn/#mlgraphbuilder"/>
[IdlInterface("MLGraphBuilder", "https://webmachinelearning.github.io/webnn/#mlgraphbuilder")]
public sealed partial class MLGraphBuilder
{
    private bool _built;

    /// <summary>Creates a graph builder (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mlgraphbuilder).</summary>
    /// <param name="context">The context of the graph.</param>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the context is lost.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mlgraphbuilder"/>
    [IdlMember("constructor", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mlgraphbuilder")]
    public MLGraphBuilder(MLContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsLost)
            throw MLContext.CreateLostError();

        Context = context;
    }

    internal MLContext Context { get; }

    /// <summary>Creates an input of the graph (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-input).</summary>
    /// <param name="name">The name of the input, unique in the graph.</param>
    /// <param name="descriptor">The data type and the shape of the input.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="TypeErrorException">The name is empty or already used, or the descriptor is invalid.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the graph is built or the context is lost.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-input")]
    public MLOperand Input(string name, MLOperandDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(descriptor);
        ThrowIfCannotBuild();
        if (name.Length == 0)
            throw new TypeErrorException("The name of the input is empty");

        if (!WebNNValidation.TryValidateDescriptor(descriptor, WebNNLimits.Global, out var shape, out _, out var error))
            throw new TypeErrorException("Invalid input descriptor: " + error);

        return new MLOperand(this, descriptor.DataType, shape) { InputName = name };
    }

    /// <summary>Creates a constant from the content of a buffer (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant).</summary>
    /// <param name="descriptor">The data type and the shape of the constant.</param>
    /// <param name="buffer">
    /// The content: an <c>ArrayBuffer</c>, a <c>Uint8Array</c> or a typed array of the data type, whose size is the size of
    /// the constant. The content is copied.
    /// </param>
    /// <returns>The operand.</returns>
    /// <exception cref="TypeErrorException">The descriptor is invalid, or the buffer does not match it.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the graph is built or the context is lost.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant")]
    public MLOperand Constant(MLOperandDescriptor descriptor, object buffer)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ThrowIfCannotBuild();
        if (!WebNNValidation.TryValidateDescriptor(descriptor, WebNNLimits.Global, out var shape, out var byteLength, out var error))
            throw new TypeErrorException("Invalid constant descriptor: " + error);

        if (WebNNBuffers.GetKind(buffer) is { } kind && !WebNNValidation.IsCompatibleBuffer(kind, descriptor.DataType))
            throw new TypeErrorException($"A {JsBufferSource.GetName(kind)} cannot be the content of a {WebNNValidation.GetName(descriptor.DataType)} constant");

        var bytes = WebNNBuffers.GetBytes(buffer).Span;
        if (bytes.Length != byteLength)
            throw new TypeErrorException("The size of the buffer does not match the size of the constant");

        return new MLOperand(this, descriptor.DataType, shape) { ConstantValue = WebNNTensorData.FromBytes(descriptor.DataType, shape, bytes) };
    }

    /// <summary>Creates a scalar constant (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-type-value).</summary>
    /// <param name="dataType">The data type of the constant.</param>
    /// <param name="value">The value: a <see cref="double"/>, or a <see cref="BigInteger"/> for an integer data type.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="TypeErrorException">The data type is not supported, or the value is a big integer for a floating-point type.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the graph is built or the context is lost.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-type-value"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-type-value")]
    public MLOperand Constant(MLOperandDataType dataType, object? value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfCannotBuild();
        if (!WebNNLimits.Global.Supports(dataType))
            throw new TypeErrorException($"The data type {WebNNValidation.GetName(dataType)} is not supported");

        var number = WebNNValidation.ToNumber(value, dataType, "");
        return new MLOperand(this, dataType, []) { ConstantValue = WebNNTensorData.FromNumber(dataType, number) };
    }

    /// <summary>Creates a constant from a constant tensor (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-tensor).</summary>
    /// <param name="tensor">A constant tensor of the context, created by <see cref="MLContext.CreateConstantTensor"/>.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="TypeErrorException">The tensor is not a constant tensor of the context, or it is destroyed.</exception>
    /// <exception cref="DomException">An <c>InvalidStateError</c> when the graph is built or the context is lost.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-tensor"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-constant-tensor")]
    public MLOperand Constant(MLTensor tensor)
    {
        ArgumentNullException.ThrowIfNull(tensor);
        ThrowIfCannotBuild();
        if (tensor.Context != Context)
            throw new TypeErrorException("The tensor is not a tensor of the context");

        if (!tensor.Constant)
            throw new TypeErrorException("The tensor is not a constant tensor");

        if (tensor.IsDestroyed)
            throw new TypeErrorException("The tensor is destroyed");

        return new MLOperand(this, tensor.DataType, tensor.InternalShape) { ConstantValue = WebNNTensorData.FromBytes(tensor.DataType, tensor.InternalShape, tensor.Data) };
    }

    /// <summary>Builds the graph that computes the outputs (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-build).</summary>
    /// <param name="outputs">The outputs of the graph, by name: operands computed by operators of the builder.</param>
    /// <returns>
    /// A task that completes with the graph, or fails with a <see cref="TypeErrorException"/> for invalid outputs, or a
    /// <see cref="DomException"/> (<c>InvalidStateError</c>) when the builder already built a graph or the context is lost.
    /// </returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-build"/>
    [IdlMember("build", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-build")]
    public Task<MLGraph> Build(IEnumerable<KeyValuePair<string, MLOperand>> outputs)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (_built || Context.IsLost)
            return Task.FromException<MLGraph>(_built ? new DomException("The graph builder already built a graph", "InvalidStateError") : MLContext.CreateLostError());

        var outputList = outputs.ToList();
        if (outputList.Count == 0)
            return Task.FromException<MLGraph>(new TypeErrorException("The graph has no output"));

        foreach (var (name, operand) in outputList)
        {
            if (name.Length == 0)
                return Task.FromException<MLGraph>(new TypeErrorException("The name of an output is empty"));

            if (operand.Builder != this)
                return Task.FromException<MLGraph>(new TypeErrorException($"The output '{name}' is not an operand of the graph builder"));

            if (operand.IsInput || operand.IsConstant)
                return Task.FromException<MLGraph>(new TypeErrorException($"The output '{name}' is an input or a constant"));
        }

        // The inputs of the graph are the inputs the outputs depend on
        var inputs = new Dictionary<string, MLOperand>(StringComparer.Ordinal);
        var visited = new HashSet<MLOperand>();
        var stack = new Stack<MLOperand>(outputList.Select(o => o.Value));
        while (stack.TryPop(out var operand))
        {
            if (!visited.Add(operand))
                continue;

            if (operand.InputName is { } inputName)
            {
                // Several inputs may have the same name, but not the inputs of a graph
                if (!inputs.TryAdd(inputName, operand))
                    return Task.FromException<MLGraph>(new TypeErrorException($"The graph has several inputs named '{inputName}'"));
            }
            else if (operand.Operator is { } op)
            {
                foreach (var input in op.Inputs)
                {
                    stack.Push(input);
                }
            }
        }

        _built = true;
        var graph = new MLGraph(Context, inputs, outputList);
        var completion = new TaskCompletionSource<MLGraph>();
        Context.Global.QueueGlobalTask(() =>
        {
            if (Context.IsLost)
            {
                completion.TrySetException(MLContext.CreateLostError());
            }
            else
            {
                completion.TrySetResult(graph);
            }
        });
        return completion.Task;
    }

    private void ThrowIfCannotBuild()
    {
        if (Context.IsLost)
            throw MLContext.CreateLostError();

        if (_built)
            throw new DomException("The graph builder already built a graph", "InvalidStateError");
    }

    /// <summary>Checks that the builder can create an operator and that the operands are operands of the builder.</summary>
    private void ValidateOperands(params ReadOnlySpan<MLOperand?> operands)
    {
        ThrowIfCannotBuild();
        foreach (var operand in operands)
        {
            if (operand is not null && operand.Builder != this)
                throw new TypeErrorException("The operand is not an operand of the graph builder");
        }
    }

    /// <summary>Checks the data type and the rank of an operand of an operator against the limits of the operator.</summary>
    private static void CheckLimits(string op, string operandName, MLOperand operand, string label)
        => CheckLimits(op, operandName, operand.DataType, operand.Rank, label);

    private static void CheckLimits(string op, string operandName, MLOperandDataType dataType, int rank, string label)
    {
        var limit = WebNNLimits.Get(op, operandName) ?? throw new InvalidOperationException($"No limits for {op}.{operandName}");
        if (!limit.Supports(dataType))
            throw Error(label, $"The data type {WebNNValidation.GetName(dataType)} of the {operandName} of {op} is not supported");

        if (rank < limit.MinRank || rank > limit.MaxRank)
            throw Error(label, $"The rank {rank} of the {operandName} of {op} is not in the range [{limit.MinRank}, {limit.MaxRank}]");
    }

    /// <summary>Creates the error of an invalid argument of an operator: its message starts with the label of the operator.</summary>
    internal static TypeErrorException Error(string label, string message) => new($"[{label}] {message}");

    /// <summary>Creates the output operand of an operator, after the validation of its data type, its rank and its size.</summary>
    private MLOperand AddOperator(string op, string outputName, string label, MLOperandDataType dataType, int[] shape, MLOperand?[] inputs, Func<WebNNTensorData[], WebNNTensorData> compute)
    {
        ValidateOutput(op, outputName, label, dataType, shape);
        var operands = inputs.Where(i => i is not null).Cast<MLOperand>().ToArray();
        var output = new MLOperand(this, dataType, shape);
        output.Operator = new WebNNOperator(op, operands, values => [compute(values)]);
        return output;
    }

    private static void ValidateOutput(string op, string outputName, string label, MLOperandDataType dataType, int[] shape)
    {
        CheckLimits(op, outputName, dataType, shape.Length, label);
        if (!WebNNValidation.TryGetByteLength(dataType, shape, out _))
            throw Error(label, $"The output of {op} is larger than the maximum size of a tensor");
    }

    /// <summary>Creates the output operands of an operator with several outputs.</summary>
    private MLOperand[] AddOperator(string op, string outputName, string label, MLOperandDataType dataType, int[][] shapes, MLOperand[] inputs, Func<WebNNTensorData[], WebNNTensorData[]> compute)
    {
        foreach (var shape in shapes)
        {
            ValidateOutput(op, outputName, label, dataType, shape);
        }

        var outputs = new MLOperand[shapes.Length];
        var @operator = new WebNNOperator(op, inputs, compute);
        for (var i = 0; i < shapes.Length; i++)
        {
            outputs[i] = new MLOperand(this, dataType, shapes[i]) { Operator = @operator, OutputIndex = i };
        }

        return outputs;
    }

    private static string GetLabel(MLOperatorOptions? options) => options?.Label ?? "";
}

/// <summary>Computes the outputs of a graph on the CPU.</summary>
internal static class WebNNEvaluator
{
    public static List<WebNNTensorData> Evaluate(MLGraph graph, Func<string, WebNNTensorData> getInput, List<MLOperand> outputs)
    {
        _ = graph;
        var results = new Dictionary<WebNNOperator, WebNNTensorData[]>();
        var inputs = new Dictionary<string, WebNNTensorData>(StringComparer.Ordinal);
        var values = new List<WebNNTensorData>(outputs.Count);
        foreach (var output in outputs)
        {
            values.Add(Evaluate(output, getInput, inputs, results));
        }

        return values;
    }

    private static WebNNTensorData Evaluate(MLOperand operand, Func<string, WebNNTensorData> getInput, Dictionary<string, WebNNTensorData> inputs, Dictionary<WebNNOperator, WebNNTensorData[]> results)
    {
        if (operand.ConstantValue is { } constant)
            return constant;

        if (operand.InputName is { } name)
        {
            if (!inputs.TryGetValue(name, out var input))
            {
                input = getInput(name);
                inputs[name] = input;
            }

            return input;
        }

        // The operators are computed in the order of their dependencies, without recursion (a graph can be deep)
        var op = operand.Operator!;
        var stack = new Stack<WebNNOperator>();
        stack.Push(op);
        while (stack.TryPeek(out var current))
        {
            if (results.ContainsKey(current))
            {
                stack.Pop();
                continue;
            }

            var pending = false;
            foreach (var input in current.Inputs)
            {
                if (input.Operator is { } inputOperator && !results.ContainsKey(inputOperator))
                {
                    stack.Push(inputOperator);
                    pending = true;
                }
            }

            if (pending)
                continue;

            stack.Pop();
            var arguments = new WebNNTensorData[current.Inputs.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                var input = current.Inputs[i];
                arguments[i] = input.Operator is { } inputOperator ? results[inputOperator][input.OutputIndex] : Evaluate(input, getInput, inputs, results);
            }

            results[current] = current.Compute(arguments);
        }

        return results[op][operand.OutputIndex];
    }
}

/// <summary>The validation of the descriptors, of the buffers and of the numbers.</summary>
internal static class WebNNValidation
{
    public static string GetName(MLOperandDataType dataType) => dataType switch
    {
        MLOperandDataType.Float32 => "float32",
        MLOperandDataType.Float16 => "float16",
        MLOperandDataType.Int32 => "int32",
        MLOperandDataType.Uint32 => "uint32",
        MLOperandDataType.Int64 => "int64",
        MLOperandDataType.Uint64 => "uint64",
        MLOperandDataType.Int8 => "int8",
        MLOperandDataType.Uint8 => "uint8",
        MLOperandDataType.Bfloat16 => "bfloat16",
        _ => "float8e4m3",
    };

    /// <summary>
    /// Validates a descriptor (https://webmachinelearning.github.io/webnn/#valid-descriptor): a supported data type, a supported
    /// rank, dimensions greater than 0, and a size of at most <see cref="WebNNLimits.MaxTensorByteLength"/>.
    /// </summary>
    public static bool TryValidateDescriptor(MLOperandDescriptor descriptor, WebNNLimit limit, out int[] shape, out long byteLength, out string? error)
    {
        shape = [];
        byteLength = 0;
        if (!limit.Supports(descriptor.DataType))
        {
            error = $"the data type {GetName(descriptor.DataType)} is not supported";
            return false;
        }

        if (descriptor.Shape.Count > limit.MaxRank)
        {
            error = $"the rank {descriptor.Shape.Count} is greater than {limit.MaxRank}";
            return false;
        }

        var dimensions = new int[descriptor.Shape.Count];
        for (var i = 0; i < dimensions.Length; i++)
        {
            var dimension = descriptor.Shape[i];
            if (dimension == 0)
            {
                error = "a dimension is 0";
                return false;
            }

            if (dimension > int.MaxValue)
            {
                error = "a dimension is too large";
                return false;
            }

            dimensions[i] = (int)dimension;
        }

        if (!TryGetByteLength(descriptor.DataType, dimensions, out byteLength))
        {
            error = "the tensor is larger than the maximum size of a tensor";
            return false;
        }

        shape = dimensions;
        error = null;
        return true;
    }

    /// <summary>Returns the size in bytes of a tensor, or false when it is larger than <see cref="WebNNLimits.MaxTensorByteLength"/>.</summary>
    public static bool TryGetByteLength(MLOperandDataType dataType, ReadOnlySpan<int> shape, out long byteLength)
    {
        BigInteger size = WebNNTensorData.GetElementSize(dataType);
        foreach (var dimension in shape)
        {
            size *= dimension;
        }

        if (size > WebNNLimits.MaxTensorByteLength)
        {
            byteLength = 0;
            return false;
        }

        byteLength = (long)size;
        return true;
    }

    /// <summary>
    /// Returns whether a typed array can be the content of a constant of a data type
    /// (https://webmachinelearning.github.io/webnn/#validate-buffer-with-descriptor): the buffers, the <c>Uint8Array</c> and the
    /// typed array of the data type (a <c>Float16Array</c> or a <c>Uint16Array</c> for float16).
    /// </summary>
    public static bool IsCompatibleBuffer(JsBufferKind kind, MLOperandDataType dataType) => kind switch
    {
        JsBufferKind.ArrayBuffer or JsBufferKind.SharedArrayBuffer or JsBufferKind.Uint8Array => true,
        JsBufferKind.Float32Array => dataType == MLOperandDataType.Float32,
        JsBufferKind.Float16Array or JsBufferKind.Uint16Array => dataType == MLOperandDataType.Float16,
        JsBufferKind.Int32Array => dataType == MLOperandDataType.Int32,
        JsBufferKind.Uint32Array => dataType == MLOperandDataType.Uint32,
        JsBufferKind.BigInt64Array => dataType == MLOperandDataType.Int64,
        JsBufferKind.BigUint64Array => dataType == MLOperandDataType.Uint64,
        JsBufferKind.Int8Array => dataType == MLOperandDataType.Int8,
        _ => false,
    };

    /// <summary>
    /// Converts an <c>MLNumber</c> (a <see cref="double"/> or a <see cref="BigInteger"/>) for an operand of a data type
    /// (https://webmachinelearning.github.io/webnn/#convert-an-mlnumber-to-a-data-type): a big integer is only allowed for the
    /// integer data types.
    /// </summary>
    public static object ToNumber(object value, MLOperandDataType dataType, string label) => value switch
    {
        BigInteger when WebNNTensorData.IsFloatType(dataType) => throw MLGraphBuilder.Error(label, "A BigInt cannot be converted to a floating-point data type"),
        BigInteger => value,
        double => value,
        IConvertible convertible => convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
        _ => throw MLGraphBuilder.Error(label, "The value is not a number"),
    };

    /// <summary>Converts an <c>MLNumber</c> to a <see cref="double"/>, or null when the value is null.</summary>
    public static double? ToDouble(object? value) => value switch
    {
        null => null,
        BigInteger big => (double)big,
        double d => d,
        IConvertible convertible => convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };
}
