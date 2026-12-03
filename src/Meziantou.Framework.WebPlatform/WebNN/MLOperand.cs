namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>
/// An operand of a graph under construction (https://webmachinelearning.github.io/webnn/#mloperand): an input, a constant, or
/// the output of an operator. Its data type and its shape are known when it is created.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#mloperand"/>
[IdlInterface("MLOperand", "https://webmachinelearning.github.io/webnn/#mloperand")]
public sealed class MLOperand
{
    private IReadOnlyList<uint>? _publicShape;

    internal MLOperand(MLGraphBuilder builder, MLOperandDataType dataType, int[] shape)
    {
        Builder = builder;
        DataType = dataType;
        InternalShape = shape;
    }

    /// <summary>Gets the data type.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperand-datatype"/>
    [IdlMember("dataType", "https://webmachinelearning.github.io/webnn/#dom-mloperand-datatype")]
    public MLOperandDataType DataType { get; }

    /// <summary>Gets the dimensions (empty for a scalar).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperand-shape"/>
    [IdlMember("shape", "https://webmachinelearning.github.io/webnn/#dom-mloperand-shape")]
    public IReadOnlyList<uint> Shape => _publicShape ??= WebNNShapes.ToPublic(InternalShape);

    internal MLGraphBuilder Builder { get; }

    internal int[] InternalShape { get; }

    internal int Rank => InternalShape.Length;

    /// <summary>The name of an input operand, or null.</summary>
    internal string? InputName { get; init; }

    /// <summary>The values of a constant operand, or null.</summary>
    internal WebNNTensorData? ConstantValue { get; init; }

    /// <summary>The operator that computes the operand, or null for an input or a constant.</summary>
    internal WebNNOperator? Operator { get; set; }

    /// <summary>The index of the operand in the outputs of <see cref="Operator"/>.</summary>
    internal int OutputIndex { get; set; }

    internal bool IsInput => InputName is not null;

    internal bool IsConstant => ConstantValue is not null;
}

/// <summary>An operator of a graph: its inputs, and the computation of its outputs from the values of its inputs.</summary>
internal sealed class WebNNOperator(string name, MLOperand[] inputs, Func<WebNNTensorData[], WebNNTensorData[]> compute)
{
    public string Name { get; } = name;

    public MLOperand[] Inputs { get; } = inputs;

    public Func<WebNNTensorData[], WebNNTensorData[]> Compute { get; } = compute;
}
