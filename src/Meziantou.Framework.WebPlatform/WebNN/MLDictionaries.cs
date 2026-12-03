namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>The power preference of a context (https://webmachinelearning.github.io/webnn/#enumdef-mlpowerpreference).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#enumdef-mlpowerpreference"/>
[IdlInterface("MLPowerPreference", "https://webmachinelearning.github.io/webnn/#enumdef-mlpowerpreference")]
public enum MLPowerPreference
{
    /// <summary>The user agent selects the device.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-default"/>
    [IdlMember("default", "https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-default")]
    Default,

    /// <summary>The performance is preferred to the power consumption.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-high-performance"/>
    [IdlMember("high-performance", "https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-high-performance")]
    HighPerformance,

    /// <summary>The power consumption is preferred to the performance.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-low-power"/>
    [IdlMember("low-power", "https://webmachinelearning.github.io/webnn/#dom-mlpowerpreference-low-power")]
    LowPower,
}

/// <summary>The data type of an operand or of a tensor (https://webmachinelearning.github.io/webnn/#enumdef-mloperanddatatype).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#enumdef-mloperanddatatype"/>
[IdlInterface("MLOperandDataType", "https://webmachinelearning.github.io/webnn/#enumdef-mloperanddatatype")]
#pragma warning disable CA1720 // The names of the data types of the specification
public enum MLOperandDataType
{
    /// <summary>A 32-bit floating-point number.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float32"/>
    [IdlMember("float32", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float32")]
    Float32,

    /// <summary>A 16-bit floating-point number.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float16"/>
    [IdlMember("float16", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float16")]
    Float16,

    /// <summary>A 32-bit signed integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int32"/>
    [IdlMember("int32", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int32")]
    Int32,

    /// <summary>A 32-bit unsigned integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint32"/>
    [IdlMember("uint32", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint32")]
    Uint32,

    /// <summary>A 64-bit signed integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int64"/>
    [IdlMember("int64", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int64")]
    Int64,

    /// <summary>A 64-bit unsigned integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint64"/>
    [IdlMember("uint64", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint64")]
    Uint64,

    /// <summary>An 8-bit signed integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int8"/>
    [IdlMember("int8", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-int8")]
    Int8,

    /// <summary>An 8-bit unsigned integer.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint8"/>
    [IdlMember("uint8", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-uint8")]
    Uint8,

    /// <summary>A 16-bit brain floating-point number (not supported by the contexts of the library).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-bfloat16"/>
    [IdlMember("bfloat16", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-bfloat16")]
    Bfloat16,

    /// <summary>An 8-bit floating-point number (not supported by the contexts of the library).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float8e4m3"/>
    [IdlMember("float8e4m3", "https://webmachinelearning.github.io/webnn/#dom-mloperanddatatype-float8e4m3")]
    Float8e4m3,
}
#pragma warning restore CA1720

/// <summary>The padding mode of <see cref="MLGraphBuilder.Pad"/> (https://webmachinelearning.github.io/webnn/#enumdef-mlpaddingmode).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#enumdef-mlpaddingmode"/>
[IdlInterface("MLPaddingMode", "https://webmachinelearning.github.io/webnn/#enumdef-mlpaddingmode")]
public enum MLPaddingMode
{
    /// <summary>The padding is a constant value.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-constant"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-constant")]
    Constant,

    /// <summary>The padding repeats the values of the edges.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-edge"/>
    [IdlMember("edge", "https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-edge")]
    Edge,

    /// <summary>The padding mirrors the values, without the values of the edges.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-reflection"/>
    [IdlMember("reflection", "https://webmachinelearning.github.io/webnn/#dom-mlpaddingmode-reflection")]
    Reflection,
}

/// <summary>The options of <see cref="ML.CreateContext"/> (https://webmachinelearning.github.io/webnn/#dictdef-mlcontextoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlcontextoptions"/>
[IdlInterface("MLContextOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlcontextoptions")]
public sealed class MLContextOptions
{
    /// <summary>Gets the power preference.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontextoptions-powerpreference"/>
    [IdlMember("powerPreference", "https://webmachinelearning.github.io/webnn/#dom-mlcontextoptions-powerpreference")]
    public MLPowerPreference PowerPreference { get; init; }

    /// <summary>Gets whether an accelerated device is preferred. The contexts of the library always compute on the CPU.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontextoptions-accelerated"/>
    [IdlMember("accelerated", "https://webmachinelearning.github.io/webnn/#dom-mlcontextoptions-accelerated")]
    public bool Accelerated { get; init; } = true;
}

/// <summary>The reason why a context is lost (https://webmachinelearning.github.io/webnn/#dictdef-mlcontextlostinfo).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlcontextlostinfo"/>
[IdlInterface("MLContextLostInfo", "https://webmachinelearning.github.io/webnn/#dictdef-mlcontextlostinfo")]
public sealed class MLContextLostInfo
{
    /// <summary>Gets the message.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcontextlostinfo-message"/>
    [IdlMember("message", "https://webmachinelearning.github.io/webnn/#dom-mlcontextlostinfo-message")]
    public string? Message { get; init; }
}

/// <summary>The data type and the shape of an operand (https://webmachinelearning.github.io/webnn/#dictdef-mloperanddescriptor).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mloperanddescriptor"/>
[IdlInterface("MLOperandDescriptor", "https://webmachinelearning.github.io/webnn/#dictdef-mloperanddescriptor")]
public class MLOperandDescriptor
{
    /// <summary>Gets the data type.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddescriptor-datatype"/>
    [IdlMember("dataType", "https://webmachinelearning.github.io/webnn/#dom-mloperanddescriptor-datatype")]
    public required MLOperandDataType DataType { get; init; }

    /// <summary>Gets the dimensions (empty for a scalar).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperanddescriptor-shape"/>
    [IdlMember("shape", "https://webmachinelearning.github.io/webnn/#dom-mloperanddescriptor-shape")]
    public required IReadOnlyList<uint> Shape { get; init; }
}

/// <summary>The descriptor of a tensor (https://webmachinelearning.github.io/webnn/#dictdef-mltensordescriptor).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mltensordescriptor"/>
[IdlInterface("MLTensorDescriptor", "https://webmachinelearning.github.io/webnn/#dictdef-mltensordescriptor")]
public sealed class MLTensorDescriptor : MLOperandDescriptor
{
    /// <summary>Gets whether the content of the tensor can be read by <see cref="MLContext.ReadTensor(MLTensor)"/>.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensordescriptor-readable"/>
    [IdlMember("readable", "https://webmachinelearning.github.io/webnn/#dom-mltensordescriptor-readable")]
    public bool Readable { get; init; }

    /// <summary>Gets whether the content of the tensor can be written by <see cref="MLContext.WriteTensor"/>.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensordescriptor-writable"/>
    [IdlMember("writable", "https://webmachinelearning.github.io/webnn/#dom-mltensordescriptor-writable")]
    public bool Writable { get; init; }
}

/// <summary>The range of the ranks supported by an operand (https://webmachinelearning.github.io/webnn/#dictdef-mlrankrange).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlrankrange"/>
[IdlInterface("MLRankRange", "https://webmachinelearning.github.io/webnn/#dictdef-mlrankrange")]
public sealed class MLRankRange
{
    /// <summary>Gets the minimum rank.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlrankrange-min"/>
    [IdlMember("min", "https://webmachinelearning.github.io/webnn/#dom-mlrankrange-min")]
    public uint Min { get; init; }

    /// <summary>Gets the maximum rank.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlrankrange-max"/>
    [IdlMember("max", "https://webmachinelearning.github.io/webnn/#dom-mlrankrange-max")]
    public uint Max { get; init; }
}

/// <summary>The data types and the ranks supported by an operand (https://webmachinelearning.github.io/webnn/#dictdef-mltensorlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mltensorlimits"/>
[IdlInterface("MLTensorLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mltensorlimits")]
public sealed class MLTensorLimits
{
    /// <summary>Gets the supported data types.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensorlimits-datatypes"/>
    [IdlMember("dataTypes", "https://webmachinelearning.github.io/webnn/#dom-mltensorlimits-datatypes")]
    public IReadOnlyList<MLOperandDataType>? DataTypes { get; init; }

    /// <summary>Gets the supported ranks.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltensorlimits-rankrange"/>
    [IdlMember("rankRange", "https://webmachinelearning.github.io/webnn/#dom-mltensorlimits-rankrange")]
    public MLRankRange? RankRange { get; init; }
}

/// <summary>The options common to all the operators (https://webmachinelearning.github.io/webnn/#dictdef-mloperatoroptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mloperatoroptions"/>
[IdlInterface("MLOperatorOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mloperatoroptions")]
public class MLOperatorOptions
{
    /// <summary>Gets the label of the operator, used in the error messages.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mloperatoroptions-label"/>
    [IdlMember("label", "https://webmachinelearning.github.io/webnn/#dom-mloperatoroptions-label")]
    public string Label { get; init; } = "";
}

/// <summary>The options of argMin and argMax (https://webmachinelearning.github.io/webnn/#dictdef-mlargminmaxoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlargminmaxoptions"/>
[IdlInterface("MLArgMinMaxOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlargminmaxoptions")]
public sealed class MLArgMinMaxOptions : MLOperatorOptions
{
    /// <summary>Gets whether the reduced dimension is kept with a size of 1.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlargminmaxoptions-keepdimensions"/>
    [IdlMember("keepDimensions", "https://webmachinelearning.github.io/webnn/#dom-mlargminmaxoptions-keepdimensions")]
    public bool KeepDimensions { get; init; }

    /// <summary>Gets the data type of the indices.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlargminmaxoptions-outputdatatype"/>
    [IdlMember("outputDataType", "https://webmachinelearning.github.io/webnn/#dom-mlargminmaxoptions-outputdatatype")]
    public MLOperandDataType OutputDataType { get; init; } = MLOperandDataType.Int32;
}

/// <summary>The options of clamp (https://webmachinelearning.github.io/webnn/#dictdef-mlclampoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlclampoptions"/>
[IdlInterface("MLClampOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlclampoptions")]
public sealed class MLClampOptions : MLOperatorOptions
{
    /// <summary>Gets the minimum value (a <see cref="double"/> or a <see cref="System.Numerics.BigInteger"/>), or null.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlclampoptions-minvalue"/>
    [IdlMember("minValue", "https://webmachinelearning.github.io/webnn/#dom-mlclampoptions-minvalue")]
    public object? MinValue { get; init; }

    /// <summary>Gets the maximum value (a <see cref="double"/> or a <see cref="System.Numerics.BigInteger"/>), or null.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlclampoptions-maxvalue"/>
    [IdlMember("maxValue", "https://webmachinelearning.github.io/webnn/#dom-mlclampoptions-maxvalue")]
    public object? MaxValue { get; init; }
}

/// <summary>The options of cumulativeSum (https://webmachinelearning.github.io/webnn/#dictdef-mlcumulativesumoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlcumulativesumoptions"/>
[IdlInterface("MLCumulativeSumOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlcumulativesumoptions")]
public sealed class MLCumulativeSumOptions : MLOperatorOptions
{
    /// <summary>Gets whether the sum of an element excludes the element.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcumulativesumoptions-exclusive"/>
    [IdlMember("exclusive", "https://webmachinelearning.github.io/webnn/#dom-mlcumulativesumoptions-exclusive")]
    public bool Exclusive { get; init; }

    /// <summary>Gets whether the sums go from the end of the axis.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlcumulativesumoptions-reversed"/>
    [IdlMember("reversed", "https://webmachinelearning.github.io/webnn/#dom-mlcumulativesumoptions-reversed")]
    public bool Reversed { get; init; }
}

/// <summary>The options of elu (https://webmachinelearning.github.io/webnn/#dictdef-mleluoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mleluoptions"/>
[IdlInterface("MLEluOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mleluoptions")]
public sealed class MLEluOptions : MLOperatorOptions
{
    /// <summary>Gets the coefficient of the negative values.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mleluoptions-alpha"/>
    [IdlMember("alpha", "https://webmachinelearning.github.io/webnn/#dom-mleluoptions-alpha")]
    public double Alpha { get; init; } = 1;
}

/// <summary>The options of gather and gatherElements (https://webmachinelearning.github.io/webnn/#dictdef-mlgatheroptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlgatheroptions"/>
[IdlInterface("MLGatherOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlgatheroptions")]
public sealed class MLGatherOptions : MLOperatorOptions
{
    /// <summary>Gets the axis of the input indexed by the indices.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgatheroptions-axis"/>
    [IdlMember("axis", "https://webmachinelearning.github.io/webnn/#dom-mlgatheroptions-axis")]
    public uint Axis { get; init; }
}

/// <summary>The options of gemm (https://webmachinelearning.github.io/webnn/#dictdef-mlgemmoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlgemmoptions"/>
[IdlInterface("MLGemmOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlgemmoptions")]
public sealed class MLGemmOptions : MLOperatorOptions
{
    /// <summary>Gets the third operand, added to the product, or null.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-c"/>
    [IdlMember("c", "https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-c")]
    public MLOperand? C { get; init; }

    /// <summary>Gets the coefficient of the product.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-alpha"/>
    [IdlMember("alpha", "https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-alpha")]
    public double Alpha { get; init; } = 1;

    /// <summary>Gets the coefficient of the third operand.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-beta"/>
    [IdlMember("beta", "https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-beta")]
    public double Beta { get; init; } = 1;

    /// <summary>Gets whether the first operand is transposed.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-atranspose"/>
    [IdlMember("aTranspose", "https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-atranspose")]
    public bool ATranspose { get; init; }

    /// <summary>Gets whether the second operand is transposed.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-btranspose"/>
    [IdlMember("bTranspose", "https://webmachinelearning.github.io/webnn/#dom-mlgemmoptions-btranspose")]
    public bool BTranspose { get; init; }
}

/// <summary>The options of hardSigmoid (https://webmachinelearning.github.io/webnn/#dictdef-mlhardsigmoidoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlhardsigmoidoptions"/>
[IdlInterface("MLHardSigmoidOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlhardsigmoidoptions")]
public sealed class MLHardSigmoidOptions : MLOperatorOptions
{
    /// <summary>Gets the slope.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlhardsigmoidoptions-alpha"/>
    [IdlMember("alpha", "https://webmachinelearning.github.io/webnn/#dom-mlhardsigmoidoptions-alpha")]
    public double Alpha { get; init; } = 0.2;

    /// <summary>Gets the offset.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlhardsigmoidoptions-beta"/>
    [IdlMember("beta", "https://webmachinelearning.github.io/webnn/#dom-mlhardsigmoidoptions-beta")]
    public double Beta { get; init; } = 0.5;
}

/// <summary>The options of leakyRelu (https://webmachinelearning.github.io/webnn/#dictdef-mlleakyreluoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlleakyreluoptions"/>
[IdlInterface("MLLeakyReluOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlleakyreluoptions")]
public sealed class MLLeakyReluOptions : MLOperatorOptions
{
    /// <summary>Gets the coefficient of the negative values.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlleakyreluoptions-alpha"/>
    [IdlMember("alpha", "https://webmachinelearning.github.io/webnn/#dom-mlleakyreluoptions-alpha")]
    public double Alpha { get; init; } = 0.01;
}

/// <summary>The options of linear (https://webmachinelearning.github.io/webnn/#dictdef-mllinearoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mllinearoptions"/>
[IdlInterface("MLLinearOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mllinearoptions")]
public sealed class MLLinearOptions : MLOperatorOptions
{
    /// <summary>Gets the slope.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mllinearoptions-alpha"/>
    [IdlMember("alpha", "https://webmachinelearning.github.io/webnn/#dom-mllinearoptions-alpha")]
    public double Alpha { get; init; } = 1;

    /// <summary>Gets the offset.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mllinearoptions-beta"/>
    [IdlMember("beta", "https://webmachinelearning.github.io/webnn/#dom-mllinearoptions-beta")]
    public double Beta { get; init; }
}

/// <summary>The options of pad (https://webmachinelearning.github.io/webnn/#dictdef-mlpadoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlpadoptions"/>
[IdlInterface("MLPadOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlpadoptions")]
public sealed class MLPadOptions : MLOperatorOptions
{
    /// <summary>Gets the padding mode.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpadoptions-mode"/>
    [IdlMember("mode", "https://webmachinelearning.github.io/webnn/#dom-mlpadoptions-mode")]
    public MLPaddingMode Mode { get; init; }

    /// <summary>Gets the value of the constant padding (a <see cref="double"/> or a <see cref="System.Numerics.BigInteger"/>).</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlpadoptions-value"/>
    [IdlMember("value", "https://webmachinelearning.github.io/webnn/#dom-mlpadoptions-value")]
    public object? Value { get; init; }
}

/// <summary>The options of the reduction operators (https://webmachinelearning.github.io/webnn/#dictdef-mlreduceoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlreduceoptions"/>
[IdlInterface("MLReduceOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlreduceoptions")]
public sealed class MLReduceOptions : MLOperatorOptions
{
    /// <summary>Gets the reduced axes, or null for all the axes.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlreduceoptions-axes"/>
    [IdlMember("axes", "https://webmachinelearning.github.io/webnn/#dom-mlreduceoptions-axes")]
    public IReadOnlyList<uint>? Axes { get; init; }

    /// <summary>Gets whether the reduced dimensions are kept with a size of 1.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlreduceoptions-keepdimensions"/>
    [IdlMember("keepDimensions", "https://webmachinelearning.github.io/webnn/#dom-mlreduceoptions-keepdimensions")]
    public bool KeepDimensions { get; init; }
}

/// <summary>The options of reverse (https://webmachinelearning.github.io/webnn/#dictdef-mlreverseoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlreverseoptions"/>
[IdlInterface("MLReverseOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlreverseoptions")]
public sealed class MLReverseOptions : MLOperatorOptions
{
    /// <summary>Gets the reversed axes, or null for all the axes.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlreverseoptions-axes"/>
    [IdlMember("axes", "https://webmachinelearning.github.io/webnn/#dom-mlreverseoptions-axes")]
    public IReadOnlyList<uint>? Axes { get; init; }
}

/// <summary>The options of slice (https://webmachinelearning.github.io/webnn/#dictdef-mlsliceoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlsliceoptions"/>
[IdlInterface("MLSliceOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlsliceoptions")]
public sealed class MLSliceOptions : MLOperatorOptions
{
    /// <summary>Gets the strides of the axes, or null for strides of 1.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsliceoptions-strides"/>
    [IdlMember("strides", "https://webmachinelearning.github.io/webnn/#dom-mlsliceoptions-strides")]
    public IReadOnlyList<uint>? Strides { get; init; }
}

/// <summary>The options of split (https://webmachinelearning.github.io/webnn/#dictdef-mlsplitoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlsplitoptions"/>
[IdlInterface("MLSplitOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mlsplitoptions")]
public sealed class MLSplitOptions : MLOperatorOptions
{
    /// <summary>Gets the split axis.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsplitoptions-axis"/>
    [IdlMember("axis", "https://webmachinelearning.github.io/webnn/#dom-mlsplitoptions-axis")]
    public uint Axis { get; init; }
}

/// <summary>The options of transpose (https://webmachinelearning.github.io/webnn/#dictdef-mltransposeoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mltransposeoptions"/>
[IdlInterface("MLTransposeOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mltransposeoptions")]
public sealed class MLTransposeOptions : MLOperatorOptions
{
    /// <summary>Gets the permutation of the axes, or null to reverse them.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltransposeoptions-permutation"/>
    [IdlMember("permutation", "https://webmachinelearning.github.io/webnn/#dom-mltransposeoptions-permutation")]
    public IReadOnlyList<uint>? Permutation { get; init; }
}

/// <summary>The options of triangular (https://webmachinelearning.github.io/webnn/#dictdef-mltriangularoptions).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mltriangularoptions"/>
[IdlInterface("MLTriangularOptions", "https://webmachinelearning.github.io/webnn/#dictdef-mltriangularoptions")]
public sealed class MLTriangularOptions : MLOperatorOptions
{
    /// <summary>Gets whether the upper triangle is kept.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltriangularoptions-upper"/>
    [IdlMember("upper", "https://webmachinelearning.github.io/webnn/#dom-mltriangularoptions-upper")]
    public bool Upper { get; init; } = true;

    /// <summary>Gets the offset of the diagonal.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mltriangularoptions-diagonal"/>
    [IdlMember("diagonal", "https://webmachinelearning.github.io/webnn/#dom-mltriangularoptions-diagonal")]
    public int Diagonal { get; init; }
}
