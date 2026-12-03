using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebNN;

// The element-wise operators (https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-binary,
// https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-logical, https://webmachinelearning.github.io/webnn/#api-mlgraphbuilder-unary)
// and the activations.
public sealed partial class MLGraphBuilder
{
    private MLOperand BinaryOperator(string op, MLOperand a, MLOperand b, MLOperatorOptions? options, Func<double, double, double> floatFunction, Func<Int128, Int128, Int128> integerFunction)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ValidateOperands(a, b);
        var label = GetLabel(options);
        CheckLimits(op, "a", a, label);
        CheckLimits(op, "b", b, label);
        if (a.DataType != b.DataType)
            throw Error(label, $"The inputs of {op} have different data types");

        var shape = WebNNShapes.BroadcastBidirectionally(a.InternalShape, b.InternalShape) ?? throw Error(label, $"The shapes of the inputs of {op} cannot be broadcast");
        return AddOperator(op, "output", label, a.DataType, shape, [a, b], v => WebNNKernels.Binary(v[0], v[1], shape, floatFunction, integerFunction));
    }

    private MLOperand ComparisonOperator(string op, MLOperand a, MLOperand b, MLOperatorOptions? options, Func<double, double, bool> floatFunction, Func<Int128, Int128, bool> integerFunction)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ValidateOperands(a, b);
        var label = GetLabel(options);
        CheckLimits(op, "a", a, label);
        CheckLimits(op, "b", b, label);
        if (a.DataType != b.DataType)
            throw Error(label, $"The inputs of {op} have different data types");

        var shape = WebNNShapes.BroadcastBidirectionally(a.InternalShape, b.InternalShape) ?? throw Error(label, $"The shapes of the inputs of {op} cannot be broadcast");
        return AddOperator(op, "output", label, MLOperandDataType.Uint8, shape, [a, b], v => WebNNKernels.Compare(v[0], v[1], shape, floatFunction, integerFunction));
    }

    private MLOperand UnaryOperator(string op, MLOperand input, MLOperatorOptions? options, Func<double, double> floatFunction, Func<Int128, Int128>? integerFunction = null, string inputName = "input")
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateOperands(input);
        var label = GetLabel(options);
        CheckLimits(op, inputName, input, label);
        return AddOperator(op, "output", label, input.DataType, input.InternalShape, [input], v => WebNNKernels.Map(v[0], floatFunction, integerFunction));
    }

    /// <summary>Adds two tensors element-wise, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-add).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-add"/>
    [IdlMember("add", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-add")]
    public MLOperand Add(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("add", a, b, options, (x, y) => x + y, (x, y) => x + y);

    /// <summary>Subtracts two tensors element-wise, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sub).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sub"/>
    [IdlMember("sub", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sub")]
    public MLOperand Sub(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("sub", a, b, options, (x, y) => x - y, (x, y) => x - y);

    /// <summary>Multiplies two tensors element-wise, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mul).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mul"/>
    [IdlMember("mul", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-mul")]
    public MLOperand Mul(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("mul", a, b, options, (x, y) => x * y, (x, y) => x * y);

    /// <summary>Divides two tensors element-wise, with broadcasting: an integer division truncates toward zero (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-div).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-div"/>
    [IdlMember("div", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-div")]
    public MLOperand Div(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("div", a, b, options, (x, y) => x / y, (x, y) => y == 0 ? 0 : x / y);

    /// <summary>Returns the maximum of two tensors element-wise, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-max).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-max"/>
    [IdlMember("max", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-max")]
    public MLOperand Max(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("max", a, b, options, Math.Max, Int128.Max);

    /// <summary>Returns the minimum of two tensors element-wise, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-min).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-min"/>
    [IdlMember("min", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-min")]
    public MLOperand Min(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("min", a, b, options, Math.Min, Int128.Min);

    /// <summary>Raises the elements of a tensor to the powers of another tensor, with broadcasting (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pow).</summary>
    /// <param name="a">The bases.</param>
    /// <param name="b">The exponents, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pow"/>
    [IdlMember("pow", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-pow")]
    public MLOperand Pow(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => BinaryOperator("pow", a, b, options, Math.Pow, IntegerPow);

    private static Int128 IntegerPow(Int128 x, Int128 y)
    {
        if (y < 0)
            return x == 1 ? 1 : x == -1 ? (y % 2 == 0 ? 1 : -1) : 0;

        Int128 result = 1;
        for (Int128 i = 0; i < y && i < 128; i++)
        {
            result = (long)(result * x);
        }

        return result;
    }

    /// <summary>Compares two tensors element-wise: the output is a uint8 tensor of 0 and 1 (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-equal).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-equal"/>
    [IdlMember("equal", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-equal")]
    public MLOperand Equal(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("equal", a, b, options, (x, y) => x == y, (x, y) => x == y);

    /// <summary>Compares two tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-notequal).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-notequal"/>
    [IdlMember("notEqual", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-notequal")]
    public MLOperand NotEqual(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("notEqual", a, b, options, (x, y) => x != y, (x, y) => x != y);

    /// <summary>Compares two tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greater).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greater"/>
    [IdlMember("greater", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greater")]
    public MLOperand Greater(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("greater", a, b, options, (x, y) => x > y, (x, y) => x > y);

    /// <summary>Compares two tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greaterorequal).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greaterorequal"/>
    [IdlMember("greaterOrEqual", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-greaterorequal")]
    public MLOperand GreaterOrEqual(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("greaterOrEqual", a, b, options, (x, y) => x >= y, (x, y) => x >= y);

    /// <summary>Compares two tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesser).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesser"/>
    [IdlMember("lesser", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesser")]
    public MLOperand Lesser(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("lesser", a, b, options, (x, y) => x < y, (x, y) => x < y);

    /// <summary>Compares two tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesserorequal).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input, of the same data type.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesserorequal"/>
    [IdlMember("lesserOrEqual", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-lesserorequal")]
    public MLOperand LesserOrEqual(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("lesserOrEqual", a, b, options, (x, y) => x <= y, (x, y) => x <= y);

    /// <summary>Computes the logical and of two uint8 tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicaland).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicaland"/>
    [IdlMember("logicalAnd", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicaland")]
    public MLOperand LogicalAnd(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("logicalAnd", a, b, options, (x, y) => x != 0 && y != 0, (x, y) => x != 0 && y != 0);

    /// <summary>Computes the logical or of two uint8 tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalor).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalor"/>
    [IdlMember("logicalOr", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalor")]
    public MLOperand LogicalOr(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("logicalOr", a, b, options, (x, y) => x != 0 || y != 0, (x, y) => x != 0 || y != 0);

    /// <summary>Computes the logical exclusive or of two uint8 tensors element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalxor).</summary>
    /// <param name="a">The first input.</param>
    /// <param name="b">The second input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalxor"/>
    [IdlMember("logicalXor", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalxor")]
    public MLOperand LogicalXor(MLOperand a, MLOperand b, MLOperatorOptions? options = null) => ComparisonOperator("logicalXor", a, b, options, (x, y) => (x != 0) != (y != 0), (x, y) => (x != 0) != (y != 0));

    /// <summary>Computes the logical not of a uint8 tensor element-wise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalnot).</summary>
    /// <param name="a">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalnot"/>
    [IdlMember("logicalNot", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-logicalnot")]
    public MLOperand LogicalNot(MLOperand a, MLOperatorOptions? options = null) => PredicateOperator("logicalNot", a, options, x => x == 0);

    /// <summary>Returns whether the elements are NaN: the output is a uint8 tensor (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isnan).</summary>
    /// <param name="a">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isnan"/>
    [IdlMember("isNaN", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isnan")]
    public MLOperand IsNaN(MLOperand a, MLOperatorOptions? options = null) => PredicateOperator("isNaN", a, options, double.IsNaN);

    /// <summary>Returns whether the elements are infinite: the output is a uint8 tensor (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isinfinite).</summary>
    /// <param name="a">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isinfinite"/>
    [IdlMember("isInfinite", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-isinfinite")]
    public MLOperand IsInfinite(MLOperand a, MLOperatorOptions? options = null) => PredicateOperator("isInfinite", a, options, double.IsInfinity);

    private MLOperand PredicateOperator(string op, MLOperand a, MLOperatorOptions? options, Func<double, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(a);
        ValidateOperands(a);
        var label = GetLabel(options);
        CheckLimits(op, "a", a, label);
        return AddOperator(op, "output", label, MLOperandDataType.Uint8, a.InternalShape, [a], v => WebNNKernels.Predicate(v[0], predicate));
    }

#pragma warning disable CS1573 // The parameters of the unary operators are the same
    /// <summary>Returns the absolute values (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-abs).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-abs"/>
    [IdlMember("abs", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-abs")]
    public MLOperand Abs(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("abs", input, options, Math.Abs, Int128.Abs);

    /// <summary>Rounds the values up (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-ceil).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-ceil"/>
    [IdlMember("ceil", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-ceil")]
    public MLOperand Ceil(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("ceil", input, options, Math.Ceiling);

    /// <summary>Returns the cosines (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cos).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cos"/>
    [IdlMember("cos", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cos")]
    public MLOperand Cos(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("cos", input, options, Math.Cos);

    /// <summary>Returns the values of the Gauss error function (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-erf).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-erf"/>
    [IdlMember("erf", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-erf")]
    public MLOperand Erf(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("erf", input, options, WebNNKernels.Erf);

    /// <summary>Returns the exponentials (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-exp).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-exp"/>
    [IdlMember("exp", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-exp")]
    public MLOperand Exp(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("exp", input, options, Math.Exp);

    /// <summary>Rounds the values down (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-floor).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-floor"/>
    [IdlMember("floor", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-floor")]
    public MLOperand Floor(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("floor", input, options, Math.Floor);

    /// <summary>Returns the values unchanged (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-identity).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-identity"/>
    [IdlMember("identity", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-identity")]
    public MLOperand Identity(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("identity", input, options, x => x, x => x);

    /// <summary>Returns the natural logarithms (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-log).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-log"/>
    [IdlMember("log", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-log")]
    public MLOperand Log(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("log", input, options, Math.Log);

    /// <summary>Returns the opposite values (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-neg).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-neg"/>
    [IdlMember("neg", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-neg")]
    public MLOperand Neg(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("neg", input, options, x => -x, x => -x);

    /// <summary>Returns the reciprocals (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reciprocal).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reciprocal"/>
    [IdlMember("reciprocal", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-reciprocal")]
    public MLOperand Reciprocal(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("reciprocal", input, options, x => 1 / x);

    /// <summary>Rounds the values to the nearest integer, the ties to even (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-roundeven).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-roundeven"/>
    [IdlMember("roundEven", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-roundeven")]
    public MLOperand RoundEven(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("roundEven", input, options, x => Math.Round(x, MidpointRounding.ToEven));

    /// <summary>Returns the sines (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sin).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sin"/>
    [IdlMember("sin", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sin")]
    public MLOperand Sin(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("sin", input, options, Math.Sin);

    /// <summary>Returns the signs: -1, 0 or 1 (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sign).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sign"/>
    [IdlMember("sign", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sign")]
    public MLOperand Sign(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("sign", input, options, x => double.IsNaN(x) ? x : Math.Sign(x), x => Int128.Sign(x));

    /// <summary>Returns the square roots (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sqrt).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sqrt"/>
    [IdlMember("sqrt", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sqrt")]
    public MLOperand Sqrt(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("sqrt", input, options, Math.Sqrt);

    /// <summary>Returns the tangents (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tan).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tan"/>
    [IdlMember("tan", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tan")]
    public MLOperand Tan(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("tan", input, options, Math.Tan);

    /// <summary>Computes the exponential linear unit: x when x ≥ 0, alpha × (exp(x) - 1) otherwise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-elu).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-elu"/>
    [IdlMember("elu", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-elu")]
    public MLOperand Elu(MLOperand input, MLEluOptions? options = null)
    {
        var alpha = options?.Alpha ?? 1;
        if (!double.IsFinite(alpha))
            throw Error(GetLabel(options), "The alpha of elu must be finite");

        return UnaryOperator("elu", input, options, x => x >= 0 ? x : alpha * (Math.Exp(x) - 1));
    }

    /// <summary>Computes the Gaussian error linear unit (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gelu).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gelu"/>
    [IdlMember("gelu", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-gelu")]
    public MLOperand Gelu(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("gelu", input, options, x => 0.5 * x * (1 + WebNNKernels.Erf(x / Math.Sqrt(2))));

    /// <summary>Computes max(0, min(1, alpha × x + beta)) (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardsigmoid).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardsigmoid"/>
    [IdlMember("hardSigmoid", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardsigmoid")]
    public MLOperand HardSigmoid(MLOperand input, MLHardSigmoidOptions? options = null)
    {
        var alpha = options?.Alpha ?? 0.2;
        var beta = options?.Beta ?? 0.5;
        if (!double.IsFinite(alpha) || !double.IsFinite(beta))
            throw Error(GetLabel(options), "The alpha and the beta of hardSigmoid must be finite");

        return UnaryOperator("hardSigmoid", input, options, x => Math.Max(0, Math.Min(1, (alpha * x) + beta)));
    }

    /// <summary>Computes x × max(0, min(6, x + 3)) / 6 (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardswish).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardswish"/>
    [IdlMember("hardSwish", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-hardswish")]
    public MLOperand HardSwish(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("hardSwish", input, options, x => x * Math.Max(0, Math.Min(6, x + 3)) / 6);

    /// <summary>Computes x when x ≥ 0, alpha × x otherwise (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-leakyrelu).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-leakyrelu"/>
    [IdlMember("leakyRelu", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-leakyrelu")]
    public MLOperand LeakyRelu(MLOperand input, MLLeakyReluOptions? options = null)
    {
        var alpha = options?.Alpha ?? 0.01;
        if (!double.IsFinite(alpha))
            throw Error(GetLabel(options), "The alpha of leakyRelu must be finite");

        return UnaryOperator("leakyRelu", input, options, x => x >= 0 ? x : alpha * x);
    }

    /// <summary>Computes alpha × x + beta (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-linear).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-linear"/>
    [IdlMember("linear", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-linear")]
    public MLOperand Linear(MLOperand input, MLLinearOptions? options = null)
    {
        var alpha = options?.Alpha ?? 1;
        var beta = options?.Beta ?? 0;
        if (!double.IsFinite(alpha) || !double.IsFinite(beta))
            throw Error(GetLabel(options), "The alpha and the beta of linear must be finite");

        return UnaryOperator("linear", input, options, x => (alpha * x) + beta);
    }

    /// <summary>Computes max(0, x) (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-relu).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-relu"/>
    [IdlMember("relu", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-relu")]
    public MLOperand Relu(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("relu", input, options, x => double.IsNaN(x) ? x : Math.Max(0, x), x => Int128.Max(0, x));

    /// <summary>Computes 1 / (1 + exp(-x)) (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sigmoid).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sigmoid"/>
    [IdlMember("sigmoid", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-sigmoid")]
    public MLOperand Sigmoid(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("sigmoid", input, options, x => 1 / (1 + Math.Exp(-x)));

    /// <summary>Computes ln(1 + exp(x)) (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softplus).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softplus"/>
    [IdlMember("softplus", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softplus")]
    public MLOperand Softplus(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("softplus", input, options, x => x > 30 ? x : Math.Log(1 + Math.Exp(x)));

    /// <summary>Computes x / (1 + |x|) (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softsign).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softsign"/>
    [IdlMember("softsign", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-softsign")]
    public MLOperand Softsign(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("softsign", input, options, x => x / (1 + Math.Abs(x)));

    /// <summary>Returns the hyperbolic tangents (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tanh).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tanh"/>
    [IdlMember("tanh", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-tanh")]
    public MLOperand Tanh(MLOperand input, MLOperatorOptions? options = null) => UnaryOperator("tanh", input, options, Math.Tanh);
#pragma warning restore CS1573

    /// <summary>Clamps the values to a range (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-clamp).</summary>
    /// <param name="input">The input.</param>
    /// <param name="options">The options: the minimum and the maximum values.</param>
    /// <returns>The output operand.</returns>
    /// <exception cref="TypeErrorException">The minimum is greater than the maximum.</exception>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-clamp"/>
    [IdlMember("clamp", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-clamp")]
    public MLOperand Clamp(MLOperand input, MLClampOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateOperands(input);
        var label = GetLabel(options);
        var min = options?.MinValue is { } minValue ? (double?)WebNNTensorData.FromNumber(input.DataType, WebNNValidation.ToNumber(minValue, input.DataType, label)).GetDouble(0) : null;
        var max = options?.MaxValue is { } maxValue ? (double?)WebNNTensorData.FromNumber(input.DataType, WebNNValidation.ToNumber(maxValue, input.DataType, label)).GetDouble(0) : null;
        // A NaN bound does not limit the values
        if (min is { } lower && double.IsNaN(lower))
        {
            min = null;
        }

        if (max is { } upper && double.IsNaN(upper))
        {
            max = null;
        }

        if (min > max)
            throw Error(label, "The minimum value of clamp is greater than the maximum value");

        return UnaryOperator("clamp", input, options, x => double.IsNaN(x) ? x : Math.Min(max ?? double.PositiveInfinity, Math.Max(min ?? double.NegativeInfinity, x)));
    }

    /// <summary>Converts the values to another data type (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cast).</summary>
    /// <param name="input">The input.</param>
    /// <param name="dataType">The data type of the output.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cast"/>
    [IdlMember("cast", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-cast")]
    public MLOperand Cast(MLOperand input, MLOperandDataType dataType, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateOperands(input);
        var label = GetLabel(options);
        CheckLimits("cast", "input", input, label);
        return AddOperator("cast", "output", label, dataType, input.InternalShape, [input], v => WebNNKernels.Cast(v[0], dataType));
    }

    /// <summary>Computes x when x ≥ 0, slope × x otherwise, with the broadcasting of the slope (https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-prelu).</summary>
    /// <param name="input">The input.</param>
    /// <param name="slope">The slopes, broadcast to the shape of the input.</param>
    /// <param name="options">The options.</param>
    /// <returns>The output operand.</returns>
    /// <seealso href="https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-prelu"/>
    [IdlMember("prelu", "https://webmachinelearning.github.io/webnn/#dom-mlgraphbuilder-prelu")]
    public MLOperand Prelu(MLOperand input, MLOperand slope, MLOperatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(slope);
        ValidateOperands(input, slope);
        var label = GetLabel(options);
        CheckLimits("prelu", "input", input, label);
        CheckLimits("prelu", "slope", slope, label);
        if (input.DataType != slope.DataType)
            throw Error(label, "The input and the slope of prelu have different data types");

        var shape = WebNNShapes.BroadcastBidirectionally(input.InternalShape, slope.InternalShape) ?? throw Error(label, "The slope of prelu cannot be broadcast to the input");
        return AddOperator("prelu", "output", label, input.DataType, shape, [input, slope], v => WebNNKernels.Binary(v[0], v[1], shape, (x, s) => x >= 0 ? x : s * x, (x, s) => x >= 0 ? x : s * x));
    }
}
