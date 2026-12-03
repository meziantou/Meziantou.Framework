using System.Collections.Frozen;

namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>The limits of an operator with one input (https://webmachinelearning.github.io/webnn/#dictdef-mlsingleinputsupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlsingleinputsupportlimits"/>
[IdlInterface("MLSingleInputSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlsingleinputsupportlimits")]
public sealed class MLSingleInputSupportLimits
{
    /// <summary>Gets the limits of the input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsingleinputsupportlimits-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlsingleinputsupportlimits-input")]
    public MLTensorLimits? Input { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsingleinputsupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlsingleinputsupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of an operator with two inputs (https://webmachinelearning.github.io/webnn/#dictdef-mlbinarysupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlbinarysupportlimits"/>
[IdlInterface("MLBinarySupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlbinarysupportlimits")]
public sealed class MLBinarySupportLimits
{
    /// <summary>Gets the limits of the first input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-a"/>
    [IdlMember("a", "https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-a")]
    public MLTensorLimits? A { get; init; }

    /// <summary>Gets the limits of the second input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-b"/>
    [IdlMember("b", "https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-b")]
    public MLTensorLimits? B { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlbinarysupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of logicalNot, isNaN and isInfinite (https://webmachinelearning.github.io/webnn/#dictdef-mllogicalnotsupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mllogicalnotsupportlimits"/>
[IdlInterface("MLLogicalNotSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mllogicalnotsupportlimits")]
public sealed class MLLogicalNotSupportLimits
{
    /// <summary>Gets the limits of the input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mllogicalnotsupportlimits-a"/>
    [IdlMember("a", "https://webmachinelearning.github.io/webnn/#dom-mllogicalnotsupportlimits-a")]
    public MLTensorLimits? A { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mllogicalnotsupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mllogicalnotsupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of concat (https://webmachinelearning.github.io/webnn/#dictdef-mlconcatsupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlconcatsupportlimits"/>
[IdlInterface("MLConcatSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlconcatsupportlimits")]
public sealed class MLConcatSupportLimits
{
    /// <summary>Gets the limits of the inputs.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlconcatsupportlimits-inputs"/>
    [IdlMember("inputs", "https://webmachinelearning.github.io/webnn/#dom-mlconcatsupportlimits-inputs")]
    public MLTensorLimits? Inputs { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlconcatsupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlconcatsupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of gather, gatherElements and gatherND (https://webmachinelearning.github.io/webnn/#dictdef-mlgathersupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlgathersupportlimits"/>
[IdlInterface("MLGatherSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlgathersupportlimits")]
public sealed class MLGatherSupportLimits
{
    /// <summary>Gets the limits of the input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-input")]
    public MLTensorLimits? Input { get; init; }

    /// <summary>Gets the limits of the indices.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-indices"/>
    [IdlMember("indices", "https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-indices")]
    public MLTensorLimits? Indices { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlgathersupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of gemm (https://webmachinelearning.github.io/webnn/#dictdef-mlgemmsupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlgemmsupportlimits"/>
[IdlInterface("MLGemmSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlgemmsupportlimits")]
public sealed class MLGemmSupportLimits
{
    /// <summary>Gets the limits of the first input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-a"/>
    [IdlMember("a", "https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-a")]
    public MLTensorLimits? A { get; init; }

    /// <summary>Gets the limits of the second input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-b"/>
    [IdlMember("b", "https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-b")]
    public MLTensorLimits? B { get; init; }

    /// <summary>Gets the limits of the third input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-c"/>
    [IdlMember("c", "https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-c")]
    public MLTensorLimits? C { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlgemmsupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of prelu (https://webmachinelearning.github.io/webnn/#dictdef-mlprelusupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlprelusupportlimits"/>
[IdlInterface("MLPreluSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlprelusupportlimits")]
public sealed class MLPreluSupportLimits
{
    /// <summary>Gets the limits of the input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-input")]
    public MLTensorLimits? Input { get; init; }

    /// <summary>Gets the limits of the slope.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-slope"/>
    [IdlMember("slope", "https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-slope")]
    public MLTensorLimits? Slope { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlprelusupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>The limits of split (https://webmachinelearning.github.io/webnn/#dictdef-mlsplitsupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlsplitsupportlimits"/>
[IdlInterface("MLSplitSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlsplitsupportlimits")]
public sealed class MLSplitSupportLimits
{
    /// <summary>Gets the limits of the input.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsplitsupportlimits-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlsplitsupportlimits-input")]
    public MLTensorLimits? Input { get; init; }

    /// <summary>Gets the limits of the outputs.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlsplitsupportlimits-outputs"/>
    [IdlMember("outputs", "https://webmachinelearning.github.io/webnn/#dom-mlsplitsupportlimits-outputs")]
    public MLTensorLimits? Outputs { get; init; }
}

/// <summary>The limits of where (https://webmachinelearning.github.io/webnn/#dictdef-mlwheresupportlimits).</summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlwheresupportlimits"/>
[IdlInterface("MLWhereSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlwheresupportlimits")]
public sealed class MLWhereSupportLimits
{
    /// <summary>Gets the limits of the condition.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-condition"/>
    [IdlMember("condition", "https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-condition")]
    public MLTensorLimits? Condition { get; init; }

    /// <summary>Gets the limits of the value selected when the condition is true.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-truevalue"/>
    [IdlMember("trueValue", "https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-truevalue")]
    public MLTensorLimits? TrueValue { get; init; }

    /// <summary>Gets the limits of the value selected when the condition is false.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-falsevalue"/>
    [IdlMember("falseValue", "https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-falsevalue")]
    public MLTensorLimits? FalseValue { get; init; }

    /// <summary>Gets the limits of the output.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlwheresupportlimits-output")]
    public MLTensorLimits? Output { get; init; }
}

/// <summary>
/// The data types and the ranks supported by a context (https://webmachinelearning.github.io/webnn/#dictdef-mlopsupportlimits):
/// the contexts of the library support the data types and the ranks that the specification requires of every implementation
/// for the operators they implement, and any data type for the tensors. The operators that are not implemented have no limits.
/// </summary>
/// <seealso href="https://webmachinelearning.github.io/webnn/#dictdef-mlopsupportlimits"/>
[IdlInterface("MLOpSupportLimits", "https://webmachinelearning.github.io/webnn/#dictdef-mlopsupportlimits")]
public sealed class MLOpSupportLimits
{
    /// <summary>Gets the maximum size in bytes of a tensor.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-maxtensorbytelength"/>
    [IdlMember("maxTensorByteLength", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-maxtensorbytelength")]
    public ulong MaxTensorByteLength { get; init; }

    /// <summary>Gets the limits of the inputs of the graphs.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-input"/>
    [IdlMember("input", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-input")]
    public MLTensorLimits? Input { get; init; }

    /// <summary>Gets the limits of the constants of the graphs.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-constant"/>
    [IdlMember("constant", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-constant")]
    public MLTensorLimits? Constant { get; init; }

    /// <summary>Gets the limits of the outputs of the graphs.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-output"/>
    [IdlMember("output", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-output")]
    public MLTensorLimits? Output { get; init; }

    /// <summary>Gets the data types and the ranks supported by the argMin operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-argmin"/>
    [IdlMember("argMin", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-argmin")]
    public MLSingleInputSupportLimits? ArgMin { get; init; }

    /// <summary>Gets the data types and the ranks supported by the argMax operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-argmax"/>
    [IdlMember("argMax", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-argmax")]
    public MLSingleInputSupportLimits? ArgMax { get; init; }

    /// <summary>Gets the data types and the ranks supported by the cast operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cast"/>
    [IdlMember("cast", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cast")]
    public MLSingleInputSupportLimits? Cast { get; init; }

    /// <summary>Gets the data types and the ranks supported by the clamp operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-clamp"/>
    [IdlMember("clamp", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-clamp")]
    public MLSingleInputSupportLimits? Clamp { get; init; }

    /// <summary>Gets the data types and the ranks supported by the concat operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-concat"/>
    [IdlMember("concat", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-concat")]
    public MLConcatSupportLimits? Concat { get; init; }

    /// <summary>Gets the data types and the ranks supported by the cumulativeSum operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cumulativesum"/>
    [IdlMember("cumulativeSum", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cumulativesum")]
    public MLSingleInputSupportLimits? CumulativeSum { get; init; }

    /// <summary>Gets the data types and the ranks supported by the add operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-add"/>
    [IdlMember("add", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-add")]
    public MLBinarySupportLimits? Add { get; init; }

    /// <summary>Gets the data types and the ranks supported by the sub operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sub"/>
    [IdlMember("sub", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sub")]
    public MLBinarySupportLimits? Sub { get; init; }

    /// <summary>Gets the data types and the ranks supported by the mul operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-mul"/>
    [IdlMember("mul", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-mul")]
    public MLBinarySupportLimits? Mul { get; init; }

    /// <summary>Gets the data types and the ranks supported by the div operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-div"/>
    [IdlMember("div", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-div")]
    public MLBinarySupportLimits? Div { get; init; }

    /// <summary>Gets the data types and the ranks supported by the max operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-max"/>
    [IdlMember("max", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-max")]
    public MLBinarySupportLimits? Max { get; init; }

    /// <summary>Gets the data types and the ranks supported by the min operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-min"/>
    [IdlMember("min", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-min")]
    public MLBinarySupportLimits? Min { get; init; }

    /// <summary>Gets the data types and the ranks supported by the pow operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-pow"/>
    [IdlMember("pow", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-pow")]
    public MLBinarySupportLimits? Pow { get; init; }

    /// <summary>Gets the data types and the ranks supported by the equal operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-equal"/>
    [IdlMember("equal", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-equal")]
    public MLBinarySupportLimits? Equal { get; init; }

    /// <summary>Gets the data types and the ranks supported by the notEqual operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-notequal"/>
    [IdlMember("notEqual", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-notequal")]
    public MLBinarySupportLimits? NotEqual { get; init; }

    /// <summary>Gets the data types and the ranks supported by the greater operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-greater"/>
    [IdlMember("greater", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-greater")]
    public MLBinarySupportLimits? Greater { get; init; }

    /// <summary>Gets the data types and the ranks supported by the greaterOrEqual operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-greaterorequal"/>
    [IdlMember("greaterOrEqual", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-greaterorequal")]
    public MLBinarySupportLimits? GreaterOrEqual { get; init; }

    /// <summary>Gets the data types and the ranks supported by the lesser operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-lesser"/>
    [IdlMember("lesser", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-lesser")]
    public MLBinarySupportLimits? Lesser { get; init; }

    /// <summary>Gets the data types and the ranks supported by the lesserOrEqual operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-lesserorequal"/>
    [IdlMember("lesserOrEqual", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-lesserorequal")]
    public MLBinarySupportLimits? LesserOrEqual { get; init; }

    /// <summary>Gets the data types and the ranks supported by the logicalNot operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalnot"/>
    [IdlMember("logicalNot", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalnot")]
    public MLLogicalNotSupportLimits? LogicalNot { get; init; }

    /// <summary>Gets the data types and the ranks supported by the logicalAnd operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicaland"/>
    [IdlMember("logicalAnd", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicaland")]
    public MLBinarySupportLimits? LogicalAnd { get; init; }

    /// <summary>Gets the data types and the ranks supported by the logicalOr operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalor"/>
    [IdlMember("logicalOr", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalor")]
    public MLBinarySupportLimits? LogicalOr { get; init; }

    /// <summary>Gets the data types and the ranks supported by the logicalXor operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalxor"/>
    [IdlMember("logicalXor", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-logicalxor")]
    public MLBinarySupportLimits? LogicalXor { get; init; }

    /// <summary>Gets the data types and the ranks supported by the isNaN operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-isnan"/>
    [IdlMember("isNaN", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-isnan")]
    public MLLogicalNotSupportLimits? IsNaN { get; init; }

    /// <summary>Gets the data types and the ranks supported by the isInfinite operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-isinfinite"/>
    [IdlMember("isInfinite", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-isinfinite")]
    public MLLogicalNotSupportLimits? IsInfinite { get; init; }

    /// <summary>Gets the data types and the ranks supported by the abs operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-abs"/>
    [IdlMember("abs", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-abs")]
    public MLSingleInputSupportLimits? Abs { get; init; }

    /// <summary>Gets the data types and the ranks supported by the ceil operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-ceil"/>
    [IdlMember("ceil", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-ceil")]
    public MLSingleInputSupportLimits? Ceil { get; init; }

    /// <summary>Gets the data types and the ranks supported by the cos operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cos"/>
    [IdlMember("cos", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-cos")]
    public MLSingleInputSupportLimits? Cos { get; init; }

    /// <summary>Gets the data types and the ranks supported by the erf operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-erf"/>
    [IdlMember("erf", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-erf")]
    public MLSingleInputSupportLimits? Erf { get; init; }

    /// <summary>Gets the data types and the ranks supported by the exp operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-exp"/>
    [IdlMember("exp", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-exp")]
    public MLSingleInputSupportLimits? Exp { get; init; }

    /// <summary>Gets the data types and the ranks supported by the floor operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-floor"/>
    [IdlMember("floor", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-floor")]
    public MLSingleInputSupportLimits? Floor { get; init; }

    /// <summary>Gets the data types and the ranks supported by the identity operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-identity"/>
    [IdlMember("identity", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-identity")]
    public MLSingleInputSupportLimits? Identity { get; init; }

    /// <summary>Gets the data types and the ranks supported by the log operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-log"/>
    [IdlMember("log", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-log")]
    public MLSingleInputSupportLimits? Log { get; init; }

    /// <summary>Gets the data types and the ranks supported by the neg operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-neg"/>
    [IdlMember("neg", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-neg")]
    public MLSingleInputSupportLimits? Neg { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reciprocal operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reciprocal"/>
    [IdlMember("reciprocal", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reciprocal")]
    public MLSingleInputSupportLimits? Reciprocal { get; init; }

    /// <summary>Gets the data types and the ranks supported by the roundEven operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-roundeven"/>
    [IdlMember("roundEven", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-roundeven")]
    public MLSingleInputSupportLimits? RoundEven { get; init; }

    /// <summary>Gets the data types and the ranks supported by the sin operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sin"/>
    [IdlMember("sin", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sin")]
    public MLSingleInputSupportLimits? Sin { get; init; }

    /// <summary>Gets the data types and the ranks supported by the sign operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sign"/>
    [IdlMember("sign", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sign")]
    public MLSingleInputSupportLimits? Sign { get; init; }

    /// <summary>Gets the data types and the ranks supported by the sqrt operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sqrt"/>
    [IdlMember("sqrt", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sqrt")]
    public MLSingleInputSupportLimits? Sqrt { get; init; }

    /// <summary>Gets the data types and the ranks supported by the tan operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tan"/>
    [IdlMember("tan", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tan")]
    public MLSingleInputSupportLimits? Tan { get; init; }

    /// <summary>Gets the data types and the ranks supported by the elu operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-elu"/>
    [IdlMember("elu", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-elu")]
    public MLSingleInputSupportLimits? Elu { get; init; }

    /// <summary>Gets the data types and the ranks supported by the expand operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-expand"/>
    [IdlMember("expand", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-expand")]
    public MLSingleInputSupportLimits? Expand { get; init; }

    /// <summary>Gets the data types and the ranks supported by the gather operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gather"/>
    [IdlMember("gather", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gather")]
    public MLGatherSupportLimits? Gather { get; init; }

    /// <summary>Gets the data types and the ranks supported by the gatherElements operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gatherelements"/>
    [IdlMember("gatherElements", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gatherelements")]
    public MLGatherSupportLimits? GatherElements { get; init; }

    /// <summary>Gets the data types and the ranks supported by the gatherND operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gathernd"/>
    [IdlMember("gatherND", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gathernd")]
    public MLGatherSupportLimits? GatherND { get; init; }

    /// <summary>Gets the data types and the ranks supported by the gelu operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gelu"/>
    [IdlMember("gelu", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gelu")]
    public MLSingleInputSupportLimits? Gelu { get; init; }

    /// <summary>Gets the data types and the ranks supported by the gemm operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gemm"/>
    [IdlMember("gemm", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-gemm")]
    public MLGemmSupportLimits? Gemm { get; init; }

    /// <summary>Gets the data types and the ranks supported by the hardSigmoid operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-hardsigmoid"/>
    [IdlMember("hardSigmoid", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-hardsigmoid")]
    public MLSingleInputSupportLimits? HardSigmoid { get; init; }

    /// <summary>Gets the data types and the ranks supported by the hardSwish operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-hardswish"/>
    [IdlMember("hardSwish", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-hardswish")]
    public MLSingleInputSupportLimits? HardSwish { get; init; }

    /// <summary>Gets the data types and the ranks supported by the leakyRelu operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-leakyrelu"/>
    [IdlMember("leakyRelu", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-leakyrelu")]
    public MLSingleInputSupportLimits? LeakyRelu { get; init; }

    /// <summary>Gets the data types and the ranks supported by the linear operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-linear"/>
    [IdlMember("linear", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-linear")]
    public MLSingleInputSupportLimits? Linear { get; init; }

    /// <summary>Gets the data types and the ranks supported by the matmul operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-matmul"/>
    [IdlMember("matmul", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-matmul")]
    public MLBinarySupportLimits? Matmul { get; init; }

    /// <summary>Gets the data types and the ranks supported by the pad operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-pad"/>
    [IdlMember("pad", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-pad")]
    public MLSingleInputSupportLimits? Pad { get; init; }

    /// <summary>Gets the data types and the ranks supported by the prelu operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-prelu"/>
    [IdlMember("prelu", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-prelu")]
    public MLPreluSupportLimits? Prelu { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceL1 operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducel1"/>
    [IdlMember("reduceL1", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducel1")]
    public MLSingleInputSupportLimits? ReduceL1 { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceL2 operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducel2"/>
    [IdlMember("reduceL2", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducel2")]
    public MLSingleInputSupportLimits? ReduceL2 { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceLogSum operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducelogsum"/>
    [IdlMember("reduceLogSum", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducelogsum")]
    public MLSingleInputSupportLimits? ReduceLogSum { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceLogSumExp operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducelogsumexp"/>
    [IdlMember("reduceLogSumExp", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducelogsumexp")]
    public MLSingleInputSupportLimits? ReduceLogSumExp { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceMax operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemax"/>
    [IdlMember("reduceMax", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemax")]
    public MLSingleInputSupportLimits? ReduceMax { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceMean operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemean"/>
    [IdlMember("reduceMean", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemean")]
    public MLSingleInputSupportLimits? ReduceMean { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceMin operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemin"/>
    [IdlMember("reduceMin", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducemin")]
    public MLSingleInputSupportLimits? ReduceMin { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceProduct operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reduceproduct"/>
    [IdlMember("reduceProduct", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reduceproduct")]
    public MLSingleInputSupportLimits? ReduceProduct { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceSum operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducesum"/>
    [IdlMember("reduceSum", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducesum")]
    public MLSingleInputSupportLimits? ReduceSum { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reduceSumSquare operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducesumsquare"/>
    [IdlMember("reduceSumSquare", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reducesumsquare")]
    public MLSingleInputSupportLimits? ReduceSumSquare { get; init; }

    /// <summary>Gets the data types and the ranks supported by the relu operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-relu"/>
    [IdlMember("relu", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-relu")]
    public MLSingleInputSupportLimits? Relu { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reshape operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reshape"/>
    [IdlMember("reshape", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reshape")]
    public MLSingleInputSupportLimits? Reshape { get; init; }

    /// <summary>Gets the data types and the ranks supported by the reverse operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reverse"/>
    [IdlMember("reverse", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-reverse")]
    public MLSingleInputSupportLimits? Reverse { get; init; }

    /// <summary>Gets the data types and the ranks supported by the sigmoid operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sigmoid"/>
    [IdlMember("sigmoid", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-sigmoid")]
    public MLSingleInputSupportLimits? Sigmoid { get; init; }

    /// <summary>Gets the data types and the ranks supported by the slice operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-slice"/>
    [IdlMember("slice", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-slice")]
    public MLSingleInputSupportLimits? Slice { get; init; }

    /// <summary>Gets the data types and the ranks supported by the softmax operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softmax"/>
    [IdlMember("softmax", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softmax")]
    public MLSingleInputSupportLimits? Softmax { get; init; }

    /// <summary>Gets the data types and the ranks supported by the softplus operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softplus"/>
    [IdlMember("softplus", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softplus")]
    public MLSingleInputSupportLimits? Softplus { get; init; }

    /// <summary>Gets the data types and the ranks supported by the softsign operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softsign"/>
    [IdlMember("softsign", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-softsign")]
    public MLSingleInputSupportLimits? Softsign { get; init; }

    /// <summary>Gets the data types and the ranks supported by the split operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-split"/>
    [IdlMember("split", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-split")]
    public MLSplitSupportLimits? Split { get; init; }

    /// <summary>Gets the data types and the ranks supported by the tanh operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tanh"/>
    [IdlMember("tanh", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tanh")]
    public MLSingleInputSupportLimits? Tanh { get; init; }

    /// <summary>Gets the data types and the ranks supported by the tile operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tile"/>
    [IdlMember("tile", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-tile")]
    public MLSingleInputSupportLimits? Tile { get; init; }

    /// <summary>Gets the data types and the ranks supported by the transpose operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-transpose"/>
    [IdlMember("transpose", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-transpose")]
    public MLSingleInputSupportLimits? Transpose { get; init; }

    /// <summary>Gets the data types and the ranks supported by the triangular operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-triangular"/>
    [IdlMember("triangular", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-triangular")]
    public MLSingleInputSupportLimits? Triangular { get; init; }

    /// <summary>Gets the data types and the ranks supported by the where operator.</summary>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-where"/>
    [IdlMember("where", "https://webmachinelearning.github.io/webnn/#dom-mlopsupportlimits-where")]
    public MLWhereSupportLimits? Where { get; init; }

    internal static MLOpSupportLimits Create()
    {
        static MLTensorLimits? L(string op, string operand) => WebNNLimits.Get(op, operand) is { } limit ? limit.ToTensorLimits() : null;
        static MLSingleInputSupportLimits S(string op) => new() { Input = L(op, "input"), Output = L(op, "output") };
        static MLBinarySupportLimits B(string op) => new() { A = L(op, "a"), B = L(op, "b"), Output = L(op, "output") };
        static MLLogicalNotSupportLimits N(string op) => new() { A = L(op, "a"), Output = L(op, "output") };
        static MLGatherSupportLimits G(string op) => new() { Input = L(op, "input"), Indices = L(op, "indices"), Output = L(op, "output") };

        var global = WebNNLimits.Global.ToTensorLimits();
        return new MLOpSupportLimits
        {
            MaxTensorByteLength = WebNNLimits.MaxTensorByteLength,
            Input = global,
            Constant = global,
            Output = global,
            ArgMin = S("argMin"),
            ArgMax = S("argMax"),
            Cast = S("cast"),
            Clamp = S("clamp"),
            Concat = new() { Inputs = L("concat", "inputs"), Output = L("concat", "output") },
            CumulativeSum = S("cumulativeSum"),
            Add = B("add"),
            Sub = B("sub"),
            Mul = B("mul"),
            Div = B("div"),
            Max = B("max"),
            Min = B("min"),
            Pow = B("pow"),
            Equal = B("equal"),
            NotEqual = B("notEqual"),
            Greater = B("greater"),
            GreaterOrEqual = B("greaterOrEqual"),
            Lesser = B("lesser"),
            LesserOrEqual = B("lesserOrEqual"),
            LogicalNot = N("logicalNot"),
            LogicalAnd = B("logicalAnd"),
            LogicalOr = B("logicalOr"),
            LogicalXor = B("logicalXor"),
            IsNaN = N("isNaN"),
            IsInfinite = N("isInfinite"),
            Abs = S("abs"),
            Ceil = S("ceil"),
            Cos = S("cos"),
            Erf = S("erf"),
            Exp = S("exp"),
            Floor = S("floor"),
            Identity = S("identity"),
            Log = S("log"),
            Neg = S("neg"),
            Reciprocal = S("reciprocal"),
            RoundEven = S("roundEven"),
            Sin = S("sin"),
            Sign = S("sign"),
            Sqrt = S("sqrt"),
            Tan = S("tan"),
            Elu = S("elu"),
            Expand = S("expand"),
            Gather = G("gather"),
            GatherElements = G("gatherElements"),
            GatherND = G("gatherND"),
            Gelu = S("gelu"),
            Gemm = new() { A = L("gemm", "a"), B = L("gemm", "b"), C = L("gemm", "c"), Output = L("gemm", "output") },
            HardSigmoid = S("hardSigmoid"),
            HardSwish = S("hardSwish"),
            LeakyRelu = S("leakyRelu"),
            Linear = S("linear"),
            Matmul = B("matmul"),
            Pad = S("pad"),
            Prelu = new() { Input = L("prelu", "input"), Slope = L("prelu", "slope"), Output = L("prelu", "output") },
            ReduceL1 = S("reduceL1"),
            ReduceL2 = S("reduceL2"),
            ReduceLogSum = S("reduceLogSum"),
            ReduceLogSumExp = S("reduceLogSumExp"),
            ReduceMax = S("reduceMax"),
            ReduceMean = S("reduceMean"),
            ReduceMin = S("reduceMin"),
            ReduceProduct = S("reduceProduct"),
            ReduceSum = S("reduceSum"),
            ReduceSumSquare = S("reduceSumSquare"),
            Relu = S("relu"),
            Reshape = S("reshape"),
            Reverse = S("reverse"),
            Sigmoid = S("sigmoid"),
            Slice = S("slice"),
            Softmax = S("softmax"),
            Softplus = S("softplus"),
            Softsign = S("softsign"),
            Split = new() { Input = L("split", "input"), Outputs = L("split", "outputs") },
            Tanh = S("tanh"),
            Tile = S("tile"),
            Transpose = S("transpose"),
            Triangular = S("triangular"),
            Where = new() { Condition = L("where", "condition"), TrueValue = L("where", "trueValue"), FalseValue = L("where", "falseValue"), Output = L("where", "output") },
        };
    }
}

/// <summary>The data types and the ranks supported by an operand of an operator.</summary>
internal sealed record WebNNLimit(MLOperandDataType[] DataTypes, int MinRank, int MaxRank)
{
    public bool Supports(MLOperandDataType dataType) => Array.IndexOf(DataTypes, dataType) >= 0;

    public MLTensorLimits ToTensorLimits() => new() { DataTypes = DataTypes, RankRange = new MLRankRange { Min = (uint)MinRank, Max = (uint)MaxRank } };
}

/// <summary>
/// The limits of the operators: the data types and the ranks that every implementation must support
/// (https://webmachinelearning.github.io/webnn/#api-mlcontext-opsupportlimits, and the table of the web-platform-tests in
/// webnn/resources/required_datatypes_ranks.json).
/// </summary>
internal static class WebNNLimits
{
    /// <summary>The maximum size of a tensor: 2 GiB.</summary>
    public const ulong MaxTensorByteLength = 1UL << 31;

    private const MLOperandDataType F32 = MLOperandDataType.Float32;
    private const MLOperandDataType F16 = MLOperandDataType.Float16;
    private const MLOperandDataType I32 = MLOperandDataType.Int32;
    private const MLOperandDataType I8 = MLOperandDataType.Int8;
    private const MLOperandDataType U8 = MLOperandDataType.Uint8;

    private static readonly MLOperandDataType[] Floats = [F32, F16];
    private static readonly MLOperandDataType[] FloatsAndInt32 = [F32, F16, I32];
    private static readonly MLOperandDataType[] AllTypes = [F32, F16, I32, MLOperandDataType.Uint32, MLOperandDataType.Int64, MLOperandDataType.Uint64, I8, U8];
    private static readonly MLOperandDataType[] Indices = [I32, MLOperandDataType.Uint32, MLOperandDataType.Int64];

    /// <summary>The limits of the inputs, the constants and the outputs of the graphs, and of the tensors.</summary>
    public static WebNNLimit Global { get; } = new([F32, F16, I32, MLOperandDataType.Uint32, MLOperandDataType.Int64, MLOperandDataType.Uint64, I8, U8], 0, 8);

    private static readonly FrozenDictionary<string, FrozenDictionary<string, WebNNLimit>> Operators = CreateOperators();

    public static WebNNLimit? Get(string op, string operand) => Operators.TryGetValue(op, out var operands) && operands.TryGetValue(operand, out var limit) ? limit : null;

    private static FrozenDictionary<string, FrozenDictionary<string, WebNNLimit>> CreateOperators()
    {
        var result = new Dictionary<string, FrozenDictionary<string, WebNNLimit>>(StringComparer.Ordinal);
        void Add(string op, params (string Operand, MLOperandDataType[] DataTypes, int Min, int Max)[] operands)
            => result.Add(op, operands.ToFrozenDictionary(o => o.Operand, o => new WebNNLimit(o.DataTypes, o.Min, o.Max), StringComparer.Ordinal));
        void Single(string op, MLOperandDataType[] dataTypes, int min = 0, int max = 5)
            => Add(op, ("input", dataTypes, min, max), ("output", dataTypes, min, max));
        void Binary(string op, MLOperandDataType[] dataTypes, MLOperandDataType[] outputDataTypes, int min = 0, int max = 5)
            => Add(op, ("a", dataTypes, min, max), ("b", dataTypes, min, max), ("output", outputDataTypes, min, max));

        // The data movement operators, argMin, argMax and cast support every data type: their kernels do not depend on it
        Add("argMin", ("input", AllTypes, 1, 5), ("output", [I32, MLOperandDataType.Int64], 0, 5));
        Add("argMax", ("input", AllTypes, 1, 5), ("output", [I32, MLOperandDataType.Int64], 0, 5));
        Single("cast", AllTypes);
        Single("clamp", Floats);
        Add("concat", ("inputs", AllTypes, 1, 5), ("output", AllTypes, 1, 5));
        Single("cumulativeSum", FloatsAndInt32, 1);
        foreach (var op in (string[])["add", "sub", "mul", "div", "max", "min", "pow"])
        {
            Binary(op, FloatsAndInt32, FloatsAndInt32);
        }

        foreach (var op in (string[])["equal", "notEqual", "greater", "greaterOrEqual", "lesser", "lesserOrEqual"])
        {
            Binary(op, FloatsAndInt32, [U8]);
        }

        Add("logicalNot", ("a", [U8], 0, 5), ("output", [U8], 0, 5));
        foreach (var op in (string[])["logicalAnd", "logicalOr", "logicalXor"])
        {
            Binary(op, [U8], [U8]);
        }

        Add("isNaN", ("a", Floats, 0, 5), ("output", [U8], 0, 5));
        Add("isInfinite", ("a", Floats, 0, 5), ("output", [U8], 0, 5));
        foreach (var op in (string[])["abs", "neg", "identity", "sign"])
        {
            Single(op, FloatsAndInt32);
        }

        foreach (var op in (string[])["ceil", "cos", "erf", "exp", "floor", "log", "reciprocal", "roundEven", "sin", "sqrt", "tan", "elu", "gelu", "hardSigmoid", "hardSwish", "leakyRelu", "linear", "relu", "sigmoid", "softplus", "softsign", "tanh", "pad", "reduceL2", "reduceLogSum", "reduceLogSumExp", "reduceMean", "reduceProduct"])
        {
            Single(op, Floats);
        }

        foreach (var op in (string[])["expand", "reverse", "tile", "transpose"])
        {
            Single(op, AllTypes);
        }

        foreach (var op in (string[])["reduceL1", "reduceSum", "reduceSumSquare", "reduceMax", "reduceMin"])
        {
            Single(op, FloatsAndInt32);
        }

        Add("gather", ("input", AllTypes, 1, 5), ("indices", Indices, 0, 5), ("output", AllTypes, 0, 5));
        Add("gatherElements", ("input", AllTypes, 1, 5), ("indices", Indices, 1, 5), ("output", AllTypes, 1, 5));
        Add("gatherND", ("input", AllTypes, 1, 5), ("indices", Indices, 1, 5), ("output", AllTypes, 0, 5));
        Add("gemm", ("a", Floats, 2, 2), ("b", Floats, 2, 2), ("c", Floats, 0, 2), ("output", Floats, 2, 2));
        Binary("matmul", Floats, Floats, 2, 5);
        Add("prelu", ("input", Floats, 0, 5), ("slope", Floats, 0, 5), ("output", Floats, 0, 5));
        Single("reshape", AllTypes);
        Single("slice", AllTypes);
        Single("softmax", Floats, 1);
        Add("split", ("input", AllTypes, 1, 5), ("outputs", AllTypes, 1, 5));
        Single("triangular", Floats, 2);
        Add("where", ("condition", [U8], 0, 5), ("trueValue", AllTypes, 0, 5), ("falseValue", AllTypes, 0, 5), ("output", AllTypes, 0, 5));
        return result.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
