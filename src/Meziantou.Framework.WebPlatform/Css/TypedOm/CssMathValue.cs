using System.Collections;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.TypedOm;

/// <summary>https://drafts.css-houdini.org/css-typed-om-1/#enumdef-cssmathoperator</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#enumdef-cssmathoperator"/>
[IdlInterface("CSSMathOperator", "https://drafts.css-houdini.org/css-typed-om-1/#enumdef-cssmathoperator")]
public enum CssMathOperator
{
    /// <summary>The operator of a sum (<c>calc(a + b)</c>).</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-sum"/>
    [IdlMember("sum", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-sum")]
    Sum,

    /// <summary>The operator of a product (<c>calc(a * b)</c>).</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-product"/>
    [IdlMember("product", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-product")]
    Product,

    /// <summary>The operator of a negation.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-negate"/>
    [IdlMember("negate", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-negate")]
    Negate,

    /// <summary>The operator of an inversion (<c>calc(1 / a)</c>).</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-invert"/>
    [IdlMember("invert", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-invert")]
    Invert,

    /// <summary>The operator of a <c>min()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-min"/>
    [IdlMember("min", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-min")]
    Min,

    /// <summary>The operator of a <c>max()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-max"/>
    [IdlMember("max", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-max")]
    Max,

    /// <summary>The operator of a <c>clamp()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-clamp"/>
    [IdlMember("clamp", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathoperator-clamp")]
    Clamp,
}

/// <summary>
/// A math expression (https://drafts.css-houdini.org/css-typed-om-1/#cssmathvalue): a tree of math values whose leaves are
/// <see cref="CssUnitValue"/> objects, e.g. calc(1em + 5px) is a <see cref="CssMathSum"/> of 1em and 5px.
/// </summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathvalue"/>
[IdlInterface("CSSMathValue", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathvalue")]
public abstract class CssMathValue : CssNumericValue
{
    private protected CssMathValue(CssMathOperator @operator, NumericType type)
        : base(type)
    {
        Operator = @operator;
    }

    /// <summary>Gets the operator of the math expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathvalue-operator"/>
    [IdlMember("operator", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathvalue-operator")]
    public CssMathOperator Operator { get; }

    /// <summary>The values of a sum, a product, a min() or a max(); null for the other math values.</summary>
    internal virtual IReadOnlyList<CssNumericValue>? Operands => null;

    /// <summary>Rectifies the arguments of a constructor (https://drafts.css-houdini.org/css-typed-om-1/#rectify-a-numberish-value).</summary>
    private protected static List<CssNumericValue> RectifyArguments(ReadOnlySpan<CssNumberish> args)
    {
        var result = new List<CssNumericValue>(args.Length);
        foreach (var arg in args)
        {
            result.Add(arg.Rectify());
        }

        return result;
    }

    /// <summary>Returns the sum of the types of the values (https://drafts.css-houdini.org/css-typed-om-1/#cssnumericvalue-add-two-types), or throws a TypeError.</summary>
    private protected static NumericType AddTypes(IReadOnlyList<CssNumericValue> values)
    {
        if (values.Count == 0)
            throw DomException.Syntax("At least one value is required");

        var type = values[0].NumericType;
        for (var i = 1; i < values.Count; i++)
        {
            type = NumericType.Add(type, values[i].NumericType) ?? throw new TypeErrorException("The types of the values cannot be added");
        }

        return type;
    }

    /// <summary>Returns the product of the types of the values (https://drafts.css-houdini.org/css-typed-om-1/#cssnumericvalue-multiply-two-types), or throws a TypeError.</summary>
    private protected static NumericType MultiplyTypes(IReadOnlyList<CssNumericValue> values)
    {
        if (values.Count == 0)
            throw DomException.Syntax("At least one value is required");

        var type = values[0].NumericType;
        for (var i = 1; i < values.Count; i++)
        {
            type = NumericType.Multiply(type, values[i].NumericType) ?? throw new TypeErrorException("The types of the values cannot be multiplied");
        }

        return type;
    }

    /// <summary>
    /// The maximum length of the serialization of a math value. A script can make a math value use the same operand several
    /// times (e.g. a sum of a value with itself, repeated), so the serialization can be exponentially longer than the number
    /// of values: past this length, the serialization throws a RangeError, as a JavaScript engine does for a string that is too long.
    /// </summary>
    internal const int MaxSerializationLength = 1 << 24;

    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#cssmathvalue-serialization</summary>
    [NotInIdl("The stringifier of CSSStyleValue")]
    public override string ToString()
    {
        var builder = new StringBuilder();
        Serialize(builder, this);
        return builder.ToString();
    }

    /// <summary>
    /// Serializes a numeric value (https://drafts.css-houdini.org/css-typed-om-1/#cssnumericvalue-serialization). A script can
    /// nest math values deeply, so the values and the texts that remain to be written are kept on an explicit stack instead
    /// of the stack of the thread.
    /// </summary>
    private static void Serialize(StringBuilder builder, CssMathValue root)
    {
        var stack = new Stack<SerializationItem>();
        stack.Push(new(root, Text: null, Nested: false, ParenLess: false));
        while (stack.TryPop(out var item))
        {
            if (item.Text is not null)
            {
                builder.Append(item.Text);
            }
            else
            {
                SerializeValue(builder, stack, item.Value!, item.Nested, item.ParenLess);
            }

            if (builder.Length > MaxSerializationLength)
                throw new RangeErrorException("The serialization of the math value is too long");
        }

        // Writes the beginning of the value and pushes the rest, in reverse order
        static void SerializeValue(StringBuilder builder, Stack<SerializationItem> stack, CssNumericValue value, bool nested, bool parenLess)
        {
            switch (value)
            {
                case CssUnitValue unit:
                    builder.Append(unit.ToString());
                    break;

                case CssMathMin or CssMathMax or CssMathClamp:
                {
                    var math = (CssMathValue)value;
                    builder.Append(math.Operator switch
                    {
                        CssMathOperator.Min => "min(",
                        CssMathOperator.Max => "max(",
                        _ => "clamp(",
                    });

                    var operands = math.Operands ?? (value is CssMathClamp clamp ? [clamp.Lower, clamp.Value, clamp.Upper] : []);
                    stack.Push(new(Value: null, ")", Nested: false, ParenLess: false));
                    for (var i = operands.Count - 1; i >= 0; i--)
                    {
                        stack.Push(new(operands[i], Text: null, Nested: true, ParenLess: true));
                        if (i > 0)
                        {
                            stack.Push(new(Value: null, ", ", Nested: false, ParenLess: false));
                        }
                    }

                    break;
                }

                case CssMathSum or CssMathProduct:
                {
                    var isSum = value is CssMathSum;
                    OpenParenthesis(builder, nested, parenLess);
                    PushCloseParenthesis(stack, parenLess);
                    var operands = ((CssMathValue)value).Operands!;
                    for (var i = operands.Count - 1; i >= 1; i--)
                    {
                        var operand = operands[i];
                        if (isSum && operand is CssMathNegate negate)
                        {
                            stack.Push(new(negate.Value, Text: null, Nested: true, ParenLess: false));
                            stack.Push(new(Value: null, " - ", Nested: false, ParenLess: false));
                        }
                        else if (!isSum && operand is CssMathInvert invert)
                        {
                            stack.Push(new(invert.Value, Text: null, Nested: true, ParenLess: false));
                            stack.Push(new(Value: null, " / ", Nested: false, ParenLess: false));
                        }
                        else
                        {
                            stack.Push(new(operand, Text: null, Nested: true, ParenLess: false));
                            stack.Push(new(Value: null, isSum ? " + " : " * ", Nested: false, ParenLess: false));
                        }
                    }

                    stack.Push(new(operands[0], Text: null, Nested: true, ParenLess: false));
                    break;
                }

                case CssMathNegate negateValue:
                    OpenParenthesis(builder, nested, parenLess);
                    builder.Append('-');
                    PushCloseParenthesis(stack, parenLess);
                    stack.Push(new(negateValue.Value, Text: null, Nested: true, ParenLess: false));
                    break;

                case CssMathInvert invertValue:
                    OpenParenthesis(builder, nested, parenLess);
                    builder.Append("1 / ");
                    PushCloseParenthesis(stack, parenLess);
                    stack.Push(new(invertValue.Value, Text: null, Nested: true, ParenLess: false));
                    break;
            }
        }

        static void OpenParenthesis(StringBuilder builder, bool nested, bool parenLess)
        {
            if (!parenLess)
            {
                builder.Append(nested ? "(" : "calc(");
            }
        }

        static void PushCloseParenthesis(Stack<SerializationItem> stack, bool parenLess)
        {
            if (!parenLess)
            {
                stack.Push(new(Value: null, ")", Nested: false, ParenLess: false));
            }
        }
    }

    /// <summary>A value to serialize, or a text to write, of the serialization of a math value.</summary>
    private readonly record struct SerializationItem(CssNumericValue? Value, string? Text, bool Nested, bool ParenLess);
}

/// <summary>A sum of values (https://drafts.css-houdini.org/css-typed-om-1/#cssmathsum), e.g. calc(1em + 5px).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathsum"/>
[IdlInterface("CSSMathSum", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathsum")]
public sealed class CssMathSum : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathsum-cssmathsum</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathsum-cssmathsum"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathsum-cssmathsum")]
    public CssMathSum(params ReadOnlySpan<CssNumberish> args)
        : this(RectifyArguments(args))
    {
    }

    internal CssMathSum(List<CssNumericValue> values)
        : base(CssMathOperator.Sum, AddTypes(values))
    {
        Values = new CssNumericArray(values);
    }

    /// <summary>Gets the terms of the sum.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathsum-values"/>
    [IdlMember("values", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathsum-values")]
    public CssNumericArray Values { get; }

    internal override IReadOnlyList<CssNumericValue> Operands => Values;
}

/// <summary>A product of values (https://drafts.css-houdini.org/css-typed-om-1/#cssmathproduct), e.g. calc(2 * 1em).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathproduct"/>
[IdlInterface("CSSMathProduct", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathproduct")]
public sealed class CssMathProduct : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathproduct-cssmathproduct</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathproduct-cssmathproduct"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathproduct-cssmathproduct")]
    public CssMathProduct(params ReadOnlySpan<CssNumberish> args)
        : this(RectifyArguments(args))
    {
    }

    internal CssMathProduct(List<CssNumericValue> values)
        : base(CssMathOperator.Product, MultiplyTypes(values))
    {
        Values = new CssNumericArray(values);
    }

    /// <summary>Gets the factors of the product.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathproduct-values"/>
    [IdlMember("values", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathproduct-values")]
    public CssNumericArray Values { get; }

    internal override IReadOnlyList<CssNumericValue> Operands => Values;
}

/// <summary>The negation of a value (https://drafts.css-houdini.org/css-typed-om-1/#cssmathnegate), e.g. the right operand of a subtraction.</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathnegate"/>
[IdlInterface("CSSMathNegate", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathnegate")]
public sealed class CssMathNegate : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathnegate-cssmathnegate</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathnegate-cssmathnegate"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathnegate-cssmathnegate")]
    public CssMathNegate(CssNumberish arg)
        : this(arg.Rectify())
    {
    }

    internal CssMathNegate(CssNumericValue value)
        : base(CssMathOperator.Negate, value.NumericType)
    {
        Value = value;
    }

    /// <summary>Gets the negated value.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathnegate-value"/>
    [IdlMember("value", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathnegate-value")]
    public CssNumericValue Value { get; }
}

/// <summary>The inverse of a value (https://drafts.css-houdini.org/css-typed-om-1/#cssmathinvert), e.g. the right operand of a division.</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathinvert"/>
[IdlInterface("CSSMathInvert", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathinvert")]
public sealed class CssMathInvert : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathinvert-cssmathinvert</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathinvert-cssmathinvert"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathinvert-cssmathinvert")]
    public CssMathInvert(CssNumberish arg)
        : this(arg.Rectify())
    {
    }

    internal CssMathInvert(CssNumericValue value)
        : base(CssMathOperator.Invert, value.NumericType.Invert())
    {
        Value = value;
    }

    /// <summary>Gets the inverted value.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathinvert-value"/>
    [IdlMember("value", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathinvert-value")]
    public CssNumericValue Value { get; }
}

/// <summary>The min() function (https://drafts.css-houdini.org/css-typed-om-1/#cssmathmin).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathmin"/>
[IdlInterface("CSSMathMin", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathmin")]
public sealed class CssMathMin : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmin-cssmathmin</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmin-cssmathmin"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmin-cssmathmin")]
    public CssMathMin(params ReadOnlySpan<CssNumberish> args)
        : this(RectifyArguments(args))
    {
    }

    internal CssMathMin(List<CssNumericValue> values)
        : base(CssMathOperator.Min, AddTypes(values))
    {
        Values = new CssNumericArray(values);
    }

    /// <summary>Gets the arguments of the <c>min()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmin-values"/>
    [IdlMember("values", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmin-values")]
    public CssNumericArray Values { get; }

    internal override IReadOnlyList<CssNumericValue> Operands => Values;
}

/// <summary>The max() function (https://drafts.css-houdini.org/css-typed-om-1/#cssmathmax).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathmax"/>
[IdlInterface("CSSMathMax", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathmax")]
public sealed class CssMathMax : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmax-cssmathmax</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmax-cssmathmax"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmax-cssmathmax")]
    public CssMathMax(params ReadOnlySpan<CssNumberish> args)
        : this(RectifyArguments(args))
    {
    }

    internal CssMathMax(List<CssNumericValue> values)
        : base(CssMathOperator.Max, AddTypes(values))
    {
        Values = new CssNumericArray(values);
    }

    /// <summary>Gets the arguments of the <c>max()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmax-values"/>
    [IdlMember("values", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathmax-values")]
    public CssNumericArray Values { get; }

    internal override IReadOnlyList<CssNumericValue> Operands => Values;
}

/// <summary>The clamp() function (https://drafts.css-houdini.org/css-typed-om-1/#cssmathclamp).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssmathclamp"/>
[IdlInterface("CSSMathClamp", "https://drafts.css-houdini.org/css-typed-om-1/#cssmathclamp")]
public sealed class CssMathClamp : CssMathValue
{
    /// <summary>https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-cssmathclamp</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-cssmathclamp"/>
    [IdlMember("constructor", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-cssmathclamp")]
    public CssMathClamp(CssNumberish lower, CssNumberish value, CssNumberish upper)
        : this(lower.Rectify(), value.Rectify(), upper.Rectify())
    {
    }

    internal CssMathClamp(CssNumericValue lower, CssNumericValue value, CssNumericValue upper)
        : base(CssMathOperator.Clamp, AddTypes([lower, value, upper]))
    {
        Lower = lower;
        Value = value;
        Upper = upper;
    }

    /// <summary>Gets the lower bound (the minimum) of the <c>clamp()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-lower"/>
    [IdlMember("lower", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-lower")]
    public CssNumericValue Lower { get; }

    /// <summary>Gets the preferred value of the <c>clamp()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-value"/>
    [IdlMember("value", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-value")]
    public CssNumericValue Value { get; }

    /// <summary>Gets the upper bound (the maximum) of the <c>clamp()</c> expression.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-upper"/>
    [IdlMember("upper", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssmathclamp-upper")]
    public CssNumericValue Upper { get; }
}

/// <summary>The read-only list of the values of a math value (https://drafts.css-houdini.org/css-typed-om-1/#cssnumericarray).</summary>
/// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssnumericarray"/>
[IdlInterface("CSSNumericArray", "https://drafts.css-houdini.org/css-typed-om-1/#cssnumericarray")]
public sealed class CssNumericArray : IReadOnlyList<CssNumericValue>
{
    private readonly CssNumericValue[] _values;

    internal CssNumericArray(List<CssNumericValue> values)
    {
        _values = [.. values];
    }

    /// <summary>Gets the number of values in the list.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#dom-cssnumericarray-length"/>
    [IdlMember("length", "https://drafts.css-houdini.org/css-typed-om-1/#dom-cssnumericarray-length")]
    public uint Length => (uint)_values.Length;

    /// <summary>Gets the value at the given index.</summary>
    /// <seealso href="https://drafts.css-houdini.org/css-typed-om-1/#cssnumericarray-indexed-property-getter"/>
    [IdlMember("getter", "https://drafts.css-houdini.org/css-typed-om-1/#cssnumericarray-indexed-property-getter")]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public CssNumericValue this[uint index] => _values[index];

    /// <summary>Gets the value at the given index.</summary>
    [NotInIdl]
    [System.Runtime.CompilerServices.IndexerName("ItemAt")]
    public CssNumericValue this[int index] => _values[index];

    /// <summary>Gets the number of values in the list.</summary>
    [NotInIdl]
    public int Count => _values.Length;

    /// <inheritdoc/>
    [NotInIdl]
    public IEnumerator<CssNumericValue> GetEnumerator() => ((IEnumerable<CssNumericValue>)_values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
