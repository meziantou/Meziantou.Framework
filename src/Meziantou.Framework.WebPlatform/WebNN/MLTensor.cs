namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>
/// A tensor of a context (https://webmachinelearning.github.io/webnn/#mltensor): the inputs and the outputs of the graphs
/// computed by <see cref="MLContext.Dispatch"/>. Its content is initialized to zeros.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#mltensor"/>
[IdlInterface("MLTensor", "https://webmachinelearning.github.io/webnn/#mltensor")]
public sealed class MLTensor
{
    private IReadOnlyList<uint>? _publicShape;

    internal MLTensor(MLContext context, MLOperandDataType dataType, int[] shape, bool readable, bool writable, bool constant, byte[] data)
    {
        Context = context;
        DataType = dataType;
        InternalShape = shape;
        Readable = readable;
        Writable = writable;
        Constant = constant;
        Data = data;
    }

    /// <summary>Gets the data type.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-datatype"/>
    [IdlMember("dataType", "https://webmachinelearning.github.io/webnn/#dom-mltensor-datatype")]
    public MLOperandDataType DataType { get; }

    /// <summary>Gets the dimensions (empty for a scalar).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-shape"/>
    [IdlMember("shape", "https://webmachinelearning.github.io/webnn/#dom-mltensor-shape")]
    public IReadOnlyList<uint> Shape => _publicShape ??= WebNNShapes.ToPublic(InternalShape);

    /// <summary>Gets whether the content can be read by <see cref="MLContext.ReadTensor(MLTensor)"/>.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-readable"/>
    [IdlMember("readable", "https://webmachinelearning.github.io/webnn/#dom-mltensor-readable")]
    public bool Readable { get; }

    /// <summary>Gets whether the content can be written by <see cref="MLContext.WriteTensor"/>.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-writable"/>
    [IdlMember("writable", "https://webmachinelearning.github.io/webnn/#dom-mltensor-writable")]
    public bool Writable { get; }

    /// <summary>Gets whether the tensor is a constant created by <see cref="MLContext.CreateConstantTensor"/>.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-constant"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mltensor-constant")]
    public bool Constant { get; }

    internal MLContext Context { get; }

    internal int[] InternalShape { get; }

    /// <summary>The content of the tensor (little endian).</summary>
    internal byte[] Data { get; }

    internal bool IsDestroyed { get; private set; }

    /// <summary>Destroys the tensor (https://webmachinelearning.github.io/webnn/#dom-mltensor-destroy): the pending reads are rejected.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensor-destroy"/>
    [IdlMember("destroy", "https://webmachinelearning.github.io/webnn/#dom-mltensor-destroy")]
    public void Destroy()
    {
        if (IsDestroyed)
            return;

        IsDestroyed = true;
        Context.RejectPendingReads(this);
    }

    internal bool HasDescriptor(MLOperandDataType dataType, int[] shape) => DataType == dataType && InternalShape.AsSpan().SequenceEqual(shape);
}

/// <summary>
/// A compiled graph (https://webmachinelearning.github.io/webnn/#mlgraph), created by <see cref="MLGraphBuilder.Build"/> and
/// computed by <see cref="MLContext.Dispatch"/>.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#mlgraph"/>
[IdlInterface("MLGraph", "https://webmachinelearning.github.io/webnn/#mlgraph")]
public sealed class MLGraph
{
    internal MLGraph(MLContext context, IReadOnlyDictionary<string, MLOperand> inputs, IReadOnlyList<KeyValuePair<string, MLOperand>> outputs)
    {
        Context = context;
        Inputs = inputs;
        Outputs = outputs;
    }

    internal MLContext Context { get; }

    /// <summary>The inputs of the graph, by name.</summary>
    internal IReadOnlyDictionary<string, MLOperand> Inputs { get; }

    /// <summary>The outputs of the graph, by name.</summary>
    internal IReadOnlyList<KeyValuePair<string, MLOperand>> Outputs { get; }

    internal bool IsDestroyed { get; private set; }

    /// <summary>Destroys the graph (https://webmachinelearning.github.io/webnn/#dom-mlgraph-destroy): it cannot be dispatched anymore.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraph-destroy"/>
    [IdlMember("destroy", "https://webmachinelearning.github.io/webnn/#dom-mlgraph-destroy")]
    public void Destroy() => IsDestroyed = true;
}
