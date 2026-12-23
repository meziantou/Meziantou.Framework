using System.Numerics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>The operators of the language on any values (the interpreter has fast paths for the numbers).</summary>
internal static class Operators
{
    private static readonly JsString UndefinedString = JsString.Create("undefined");
    private static readonly JsString ObjectString = JsString.Create("object");
    private static readonly JsString BooleanString = JsString.Create("boolean");
    private static readonly JsString NumberString = JsString.Create("number");
    private static readonly JsString StringString = JsString.Create("string");
    private static readonly JsString SymbolString = JsString.Create("symbol");
    private static readonly JsString BigIntString = JsString.Create("bigint");
    private static readonly JsString FunctionString = JsString.Create("function");

    public static JsString TypeOf(JsValue value)
    {
        return value.Kind switch
        {
            JsValueKind.Undefined => UndefinedString,
            JsValueKind.Null => ObjectString,
            JsValueKind.Boolean => BooleanString,
            JsValueKind.Number => NumberString,
            JsValueKind.String => StringString,
            JsValueKind.Symbol => SymbolString,
            JsValueKind.BigInt => BigIntString,
            _ => value.AsObject() switch
            {
                { IsHtmlDda: true } => UndefinedString,
                { IsCallable: true } => FunctionString,
                _ => ObjectString,
            },
        };
    }

    /// <summary>ApplyStringOrNumericBinaryOperator for +.</summary>
    public static JsValue Add(JsValue left, JsValue right)
    {
        if (left.Cell is JsString leftString)
        {
            if (right.Cell is JsString rightString)
                return Concat(leftString, rightString);

            if (right.IsNumber && TryConcatNumber(leftString, right.NumberValue, numberFirst: false, out var result))
                return result;
        }
        else if (right.Cell is JsString rightString && left.IsNumber && TryConcatNumber(rightString, left.NumberValue, numberFirst: true, out var result))
        {
            return result;
        }

        if (left.Cell is JsBigInt leftBigInt && right.Cell is JsBigInt rightBigInt)
            return BigIntBinary(OpCode.Add, leftBigInt.Value, rightBigInt.Value);

        var leftPrimitive = JsOperations.ToPrimitive(left);
        var rightPrimitive = JsOperations.ToPrimitive(right);
        if (leftPrimitive.IsString || rightPrimitive.IsString)
            return Concat(JsOperations.ToJsString(leftPrimitive), JsOperations.ToJsString(rightPrimitive));

        var leftNumeric = JsOperations.ToNumeric(leftPrimitive);
        var rightNumeric = JsOperations.ToNumeric(rightPrimitive);
        if (leftNumeric.IsNumber && rightNumeric.IsNumber)
            return new JsValue(leftNumeric.NumberValue + rightNumeric.NumberValue);

        if (leftNumeric.IsBigInt && rightNumeric.IsBigInt)
            return BigIntBinary(OpCode.Add, leftNumeric.AsBigInt(), rightNumeric.AsBigInt());

        return ThrowHelper.ThrowTypeError<JsValue>("Cannot mix BigInt and other types, use explicit conversions");
    }

    /// <summary>
    /// A short string concatenated with a number ('item' + i): the digits are written in the result (no string for the
    /// number, no intermediate string value).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryConcatNumber(JsString str, double number, bool numberFirst, out JsValue result)
    {
        if (str.Length > 32)
        {
            result = default;
            return false;
        }

        Span<char> digits = stackalloc char[NumberFormatting.MaxLength];
        var digitCount = NumberFormatting.Format(number, digits);
        var text = str.ToString();
        var concatenated = numberFirst ? string.Concat(digits[..digitCount], text) : string.Concat(text, digits[..digitCount]);
        result = JsValue.FromJsString(JsString.Create(concatenated));
        return true;
    }

    private static JsValue Concat(JsString left, JsString right)
    {
        if (!JsString.CanConcat(left, right))
            return ThrowHelper.ThrowRangeError<JsValue>("Invalid string length");

        return JsValue.FromJsString(JsString.Concat(left, right));
    }

    /// <summary>ApplyStringOrNumericBinaryOperator for the numeric operators.</summary>
    public static JsValue Binary(OpCode op, JsValue left, JsValue right)
    {
        if (left.IsNumber && right.IsNumber)
            return new JsValue(NumberOperation(op, left.NumberValue, right.NumberValue));

        if (left.Cell is JsBigInt leftBigInt && right.Cell is JsBigInt rightBigInt)
            return BigIntBinary(op, leftBigInt.Value, rightBigInt.Value);

        var leftNumeric = JsOperations.ToNumeric(left);
        var rightNumeric = JsOperations.ToNumeric(right);
        if (leftNumeric.IsNumber && rightNumeric.IsNumber)
            return new JsValue(NumberOperation(op, leftNumeric.NumberValue, rightNumeric.NumberValue));

        if (leftNumeric.IsBigInt && rightNumeric.IsBigInt)
            return BigIntBinary(op, leftNumeric.AsBigInt(), rightNumeric.AsBigInt());

        return ThrowHelper.ThrowTypeError<JsValue>("Cannot mix BigInt and other types, use explicit conversions");
    }

    private static double NumberOperation(OpCode op, double left, double right)
    {
        return op switch
        {
            OpCode.Subtract => left - right,
            OpCode.Multiply => left * right,
            OpCode.Divide => left / right,
            OpCode.Modulo => Modulo(left, right),
            OpCode.Exponentiate => Exponentiate(left, right),
            OpCode.LeftShift => JsOperations.DoubleToInt32(left) << (int)((uint)JsOperations.DoubleToInt32(right) & 0x1F),
            OpCode.RightShift => JsOperations.DoubleToInt32(left) >> (int)((uint)JsOperations.DoubleToInt32(right) & 0x1F),
            OpCode.UnsignedRightShift => (uint)JsOperations.DoubleToInt32(left) >> (int)((uint)JsOperations.DoubleToInt32(right) & 0x1F),
            OpCode.BitwiseAnd => JsOperations.DoubleToInt32(left) & JsOperations.DoubleToInt32(right),
            OpCode.BitwiseOr => JsOperations.DoubleToInt32(left) | JsOperations.DoubleToInt32(right),
            OpCode.BitwiseXor => JsOperations.DoubleToInt32(left) ^ JsOperations.DoubleToInt32(right),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Not a numeric operator"),
        };
    }

    /// <summary>Number::exponentiate (https://tc39.es/ecma262/#sec-numeric-types-number-exponentiate).</summary>
    public static double Exponentiate(double baseValue, double exponent)
    {
        if (double.IsNaN(exponent))
            return double.NaN;

        if (exponent == 0)
            return 1;

        if (double.IsNaN(baseValue))
            return double.NaN;

        if (double.IsInfinity(exponent) && Math.Abs(baseValue) == 1)
            return double.NaN;

        return Math.Pow(baseValue, exponent);
    }

    /// <summary>An operation on two BigInts: in 64-bit integers when they and the result fit in one (BigInteger works on arrays of digits).</summary>
    private static JsValue BigIntBinary(OpCode op, in BigInteger left, in BigInteger right)
    {
        if (TryGetInt64(left, out var leftInteger) && TryGetInt64(right, out var rightInteger))
        {
            long result;
            var isComputed = true;
            switch (op)
            {
                case OpCode.Add:
                    result = unchecked(leftInteger + rightInteger);
                    isComputed = ((leftInteger ^ result) & (rightInteger ^ result)) >= 0;
                    break;
                case OpCode.Subtract:
                    result = unchecked(leftInteger - rightInteger);
                    isComputed = ((leftInteger ^ rightInteger) & (leftInteger ^ result)) >= 0;
                    break;
                case OpCode.Multiply:
                    var high = Math.BigMul(leftInteger, rightInteger, out result);
                    isComputed = high == result >> 63;
                    break;
                case OpCode.BitwiseAnd:
                    result = leftInteger & rightInteger;
                    break;
                case OpCode.BitwiseOr:
                    result = leftInteger | rightInteger;
                    break;
                case OpCode.BitwiseXor:
                    result = leftInteger ^ rightInteger;
                    break;
                default:
                    result = 0;
                    isComputed = false;
                    break;
            }

            if (isComputed)
                return JsValue.FromBigInt(result);
        }

        return JsValue.FromBigInt(BigIntOperation(op, left, right));
    }

    private static bool TryGetInt64(in BigInteger value, out long result)
    {
        if (value.CompareTo(long.MinValue) < 0 || value.CompareTo(long.MaxValue) > 0)
        {
            result = 0;
            return false;
        }

        result = (long)value;
        return true;
    }

    private static BigInteger BigIntOperation(OpCode op, BigInteger left, BigInteger right)
    {
        return op switch
        {
            OpCode.Add => BigIntOperations.Add(left, right),
            OpCode.Subtract => BigIntOperations.Subtract(left, right),
            OpCode.Multiply => BigIntOperations.Multiply(left, right),
            OpCode.Divide => BigIntOperations.Divide(left, right),
            OpCode.Modulo => BigIntOperations.Remainder(left, right),
            OpCode.Exponentiate => BigIntOperations.Exponentiate(left, right),
            OpCode.LeftShift => BigIntOperations.LeftShift(left, right),
            OpCode.RightShift => BigIntOperations.SignedRightShift(left, right),
            OpCode.UnsignedRightShift => BigIntOperations.UnsignedRightShift(),
            OpCode.BitwiseAnd => BigIntOperations.BitwiseAnd(left, right),
            OpCode.BitwiseOr => BigIntOperations.BitwiseOr(left, right),
            OpCode.BitwiseXor => BigIntOperations.BitwiseXor(left, right),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Not a numeric operator"),
        };
    }

    /// <summary>The remainder of two numbers (the integer remainder when both are positive 32-bit integers: the floating-point one is a call to fmod).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Modulo(double left, double right)
    {
        // A positive dividend: the result is not negative (a negative dividend or -0 may give -0)
        if (left > 0 && right > 0 && left <= int.MaxValue && right <= int.MaxValue)
        {
            var leftInteger = (int)left;
            var rightInteger = (int)right;
            if (leftInteger == left && rightInteger == right)
                return leftInteger % rightInteger;
        }

        return left % right;
    }

    public static JsValue Negate(JsValue value)
    {
        var numeric = JsOperations.ToNumeric(value);
        return numeric.IsBigInt ? JsValue.FromBigInt(BigIntOperations.UnaryMinus(numeric.AsBigInt())) : new JsValue(-numeric.NumberValue);
    }

    public static JsValue BitwiseNot(JsValue value)
    {
        var numeric = JsOperations.ToNumeric(value);
        return numeric.IsBigInt ? JsValue.FromBigInt(BigIntOperations.BitwiseNot(numeric.AsBigInt())) : new JsValue(~JsOperations.DoubleToInt32(numeric.NumberValue));
    }

    /// <summary>++ and -- on a numeric value (Number::add or BigInt::add with 1 or -1).</summary>
    public static JsValue Increment(JsValue numeric, int delta)
    {
        if (numeric.IsBigInt)
            return JsValue.FromBigInt(BigIntOperations.Add(numeric.AsBigInt(), delta));

        return new JsValue(JsOperations.ToNumber(numeric) + delta);
    }

    /// <summary>IsLessThan(x, y, LeftFirst): true, false, or null (undefined: a NaN is involved).</summary>
    public static bool? LessThan(JsValue x, JsValue y, bool leftFirst)
    {
        if (x.IsNumber && y.IsNumber)
        {
            var a = x.NumberValue;
            var b = y.NumberValue;
            if (double.IsNaN(a) || double.IsNaN(b))
                return null;

            return a < b;
        }

        JsValue px;
        JsValue py;
        if (leftFirst)
        {
            px = JsOperations.ToPrimitive(x, JsOperations.PreferredType.Number);
            py = JsOperations.ToPrimitive(y, JsOperations.PreferredType.Number);
        }
        else
        {
            py = JsOperations.ToPrimitive(y, JsOperations.PreferredType.Number);
            px = JsOperations.ToPrimitive(x, JsOperations.PreferredType.Number);
        }

        if (px.Cell is JsString sx && py.Cell is JsString sy)
            return StringOperations.Compare(sx.ToString(), sy.ToString()) < 0;

        if (px.IsBigInt && py.Cell is JsString syBigInt)
        {
            var parsed = JsOperations.StringToBigInt(syBigInt.ToString());
            return parsed is null ? null : BigIntOperations.Compare(px.AsBigInt(), parsed.Value) < 0;
        }

        if (px.Cell is JsString sxBigInt && py.IsBigInt)
        {
            var parsed = JsOperations.StringToBigInt(sxBigInt.ToString());
            return parsed is null ? null : BigIntOperations.Compare(parsed.Value, py.AsBigInt()) < 0;
        }

        var nx = JsOperations.ToNumeric(px);
        var ny = JsOperations.ToNumeric(py);
        if (nx.IsNumber && ny.IsNumber)
        {
            var a = nx.NumberValue;
            var b = ny.NumberValue;
            if (double.IsNaN(a) || double.IsNaN(b))
                return null;

            return a < b;
        }

        if (nx.IsBigInt && ny.IsBigInt)
            return BigIntOperations.Compare(nx.AsBigInt(), ny.AsBigInt()) < 0;

        // A BigInt and a Number
        if (nx.IsBigInt)
        {
            var number = ny.NumberValue;
            if (double.IsNaN(number))
                return null;

            if (double.IsInfinity(number))
                return number > 0;

            return CompareBigIntNumber(nx.AsBigInt(), number) < 0;
        }
        else
        {
            var number = nx.NumberValue;
            if (double.IsNaN(number))
                return null;

            if (double.IsInfinity(number))
                return number < 0;

            return CompareBigIntNumber(ny.AsBigInt(), number) > 0;
        }
    }

    /// <summary>Compares a BigInt and a finite number exactly.</summary>
    private static int CompareBigIntNumber(BigInteger bigint, double number)
    {
        var floor = Math.Floor(number);
        var integer = new BigInteger(floor);
        var comparison = bigint.CompareTo(integer);
        if (comparison != 0)
            return comparison;

        // Equal integer parts: the fraction of the number makes it greater
        return floor < number ? -1 : 0;
    }
}
