using Meziantou.Framework.WebPlatform.Wgsl;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// The operations on the components of the registers: the integers and the booleans are stored as their 32 bits, the f32 and
/// the f16 values as the bits of a <see cref="float"/> (an f16 value is rounded after each operation).
/// </summary>
internal static class ShaderOperations
{
    public static float ToSingle(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    public static uint FromSingle(float value) => BitConverter.SingleToUInt32Bits(value);

    /// <summary>Rounds a value to f32, or to f16.</summary>
    public static uint FromDouble(double value, bool isHalf) => FromSingle(isHalf ? (float)(Half)value : (float)value);

    private static uint FromBool(bool value) => value ? 1u : 0u;

    /// <summary>
    /// Reads a component as a double (the integers by their sign). The arms are converted to double: the natural type of a
    /// switch expression with int, uint and float arms is float, which would round the integers of more than 24 bits.
    /// </summary>
    public static double ToDouble(uint bits, WgslScalarKind kind) => kind switch
    {
        WgslScalarKind.I32 => (double)(int)bits,
        WgslScalarKind.U32 or WgslScalarKind.Bool => (double)bits,
        _ => (double)ToSingle(bits),
    };

    /// <summary>Reads an integer component, by its sign.</summary>
    public static long ToInt64(uint bits, WgslScalarKind kind) => kind == WgslScalarKind.I32 ? (int)bits : bits;

    public static Func<uint, uint, uint> GetBinary(WgslBinaryOperator op, WgslScalarKind kind) => kind switch
    {
        WgslScalarKind.F32 => GetFloat(op, isHalf: false),
        WgslScalarKind.F16 => GetFloat(op, isHalf: true),
        WgslScalarKind.I32 => GetSigned(op),
        WgslScalarKind.U32 => GetUnsigned(op),
        _ => GetBool(op),
    };

    private static Func<uint, uint, uint> GetFloat(WgslBinaryOperator op, bool isHalf) => op switch
    {
        WgslBinaryOperator.Add => isHalf ? static (a, b) => Half(ToSingle(a) + ToSingle(b)) : static (a, b) => FromSingle(ToSingle(a) + ToSingle(b)),
        WgslBinaryOperator.Subtract => isHalf ? static (a, b) => Half(ToSingle(a) - ToSingle(b)) : static (a, b) => FromSingle(ToSingle(a) - ToSingle(b)),
        WgslBinaryOperator.Multiply => isHalf ? static (a, b) => Half(ToSingle(a) * ToSingle(b)) : static (a, b) => FromSingle(ToSingle(a) * ToSingle(b)),
        WgslBinaryOperator.Divide => isHalf ? static (a, b) => Half(ToSingle(a) / ToSingle(b)) : static (a, b) => FromSingle(ToSingle(a) / ToSingle(b)),

        // https://gpuweb.github.io/gpuweb/wgsl/#arithmetic-expr: e1 - e2 * trunc(e1 / e2)
        WgslBinaryOperator.Remainder => isHalf ? static (a, b) => Half(Remainder(ToSingle(a), ToSingle(b))) : static (a, b) => FromSingle(Remainder(ToSingle(a), ToSingle(b))),
        WgslBinaryOperator.Equal => static (a, b) => FromBool(ToSingle(a) == ToSingle(b)),
        WgslBinaryOperator.NotEqual => static (a, b) => FromBool(ToSingle(a) != ToSingle(b)),
        WgslBinaryOperator.Less => static (a, b) => FromBool(ToSingle(a) < ToSingle(b)),
        WgslBinaryOperator.LessEqual => static (a, b) => FromBool(ToSingle(a) <= ToSingle(b)),
        WgslBinaryOperator.Greater => static (a, b) => FromBool(ToSingle(a) > ToSingle(b)),
        WgslBinaryOperator.GreaterEqual => static (a, b) => FromBool(ToSingle(a) >= ToSingle(b)),
        _ => throw new InvalidOperationException($"The operator {op} does not apply to floating point numbers"),
    };

    private static uint Half(float value) => FromSingle((float)(Half)value);

    private static float Remainder(float a, float b) => a - (b * MathF.Truncate(a / b));

    private static Func<uint, uint, uint> GetSigned(WgslBinaryOperator op) => op switch
    {
        WgslBinaryOperator.Add => static (a, b) => unchecked(a + b),
        WgslBinaryOperator.Subtract => static (a, b) => unchecked(a - b),
        WgslBinaryOperator.Multiply => static (a, b) => unchecked((uint)((int)a * (int)b)),

        // A division by zero or an overflow returns the dividend, the remainder is then zero
        WgslBinaryOperator.Divide => static (a, b) => b == 0 || (a == 0x8000_0000u && b == uint.MaxValue) ? a : (uint)((int)a / (int)b),
        WgslBinaryOperator.Remainder => static (a, b) => b == 0 || (a == 0x8000_0000u && b == uint.MaxValue) ? 0 : (uint)((int)a % (int)b),
        WgslBinaryOperator.ShiftLeft => static (a, b) => a << (int)(b & 31),
        WgslBinaryOperator.ShiftRight => static (a, b) => (uint)((int)a >> (int)(b & 31)),
        WgslBinaryOperator.Less => static (a, b) => FromBool((int)a < (int)b),
        WgslBinaryOperator.LessEqual => static (a, b) => FromBool((int)a <= (int)b),
        WgslBinaryOperator.Greater => static (a, b) => FromBool((int)a > (int)b),
        WgslBinaryOperator.GreaterEqual => static (a, b) => FromBool((int)a >= (int)b),
        _ => GetBits(op),
    };

    private static Func<uint, uint, uint> GetUnsigned(WgslBinaryOperator op) => op switch
    {
        WgslBinaryOperator.Add => static (a, b) => unchecked(a + b),
        WgslBinaryOperator.Subtract => static (a, b) => unchecked(a - b),
        WgslBinaryOperator.Multiply => static (a, b) => unchecked(a * b),
        WgslBinaryOperator.Divide => static (a, b) => b == 0 ? a : a / b,
        WgslBinaryOperator.Remainder => static (a, b) => b == 0 ? 0 : a % b,
        WgslBinaryOperator.ShiftLeft => static (a, b) => a << (int)(b & 31),
        WgslBinaryOperator.ShiftRight => static (a, b) => a >> (int)(b & 31),
        WgslBinaryOperator.Less => static (a, b) => FromBool(a < b),
        WgslBinaryOperator.LessEqual => static (a, b) => FromBool(a <= b),
        WgslBinaryOperator.Greater => static (a, b) => FromBool(a > b),
        WgslBinaryOperator.GreaterEqual => static (a, b) => FromBool(a >= b),
        _ => GetBits(op),
    };

    private static Func<uint, uint, uint> GetBool(WgslBinaryOperator op) => op switch
    {
        WgslBinaryOperator.LogicalAnd => static (a, b) => a & b,
        WgslBinaryOperator.LogicalOr => static (a, b) => a | b,
        _ => GetBits(op),
    };

    private static Func<uint, uint, uint> GetBits(WgslBinaryOperator op) => op switch
    {
        WgslBinaryOperator.And => static (a, b) => a & b,
        WgslBinaryOperator.Or => static (a, b) => a | b,
        WgslBinaryOperator.Xor => static (a, b) => a ^ b,
        WgslBinaryOperator.Equal => static (a, b) => FromBool(a == b),
        WgslBinaryOperator.NotEqual => static (a, b) => FromBool(a != b),
        _ => throw new InvalidOperationException($"Unknown operator {op}"),
    };

    /// <summary>The value conversions (https://gpuweb.github.io/gpuweb/wgsl/#conversion-expr).</summary>
    public static Func<uint, uint> GetConversion(WgslScalarKind from, WgslScalarKind to) => (from, to) switch
    {
        (_, WgslScalarKind.Bool) when from is WgslScalarKind.F32 or WgslScalarKind.F16 => static value => FromBool(ToSingle(value) != 0),
        (_, WgslScalarKind.Bool) => static value => FromBool(value != 0),
        (WgslScalarKind.Bool, WgslScalarKind.F32 or WgslScalarKind.F16) => static value => FromSingle(value != 0 ? 1 : 0),
        (WgslScalarKind.Bool, _) => static value => value != 0 ? 1u : 0u,
        (WgslScalarKind.I32, WgslScalarKind.F32) => static value => FromSingle((int)value),
        (WgslScalarKind.U32, WgslScalarKind.F32) => static value => FromSingle(value),
        (WgslScalarKind.I32, WgslScalarKind.F16) => static value => Half((int)value),
        (WgslScalarKind.U32, WgslScalarKind.F16) => static value => Half(value),
        (WgslScalarKind.F32, WgslScalarKind.F16) => static value => Half(ToSingle(value)),
        (WgslScalarKind.F16, WgslScalarKind.F32) => static value => value,

        // A float is truncated, then clamped to the range of the integer type (NaN converts to zero)
        (_, WgslScalarKind.I32) when from is WgslScalarKind.F32 or WgslScalarKind.F16 => static value => (uint)FloatToInt32(ToSingle(value)),
        (_, WgslScalarKind.U32) when from is WgslScalarKind.F32 or WgslScalarKind.F16 => static value => FloatToUInt32(ToSingle(value)),

        // i32 <-> u32: the bits are kept
        _ => static value => value,
    };

    private static int FloatToInt32(float value)
    {
        if (float.IsNaN(value))
            return 0;

        // The largest f32 below 2^31
        if (value >= 2147483520f)
            return 2147483520;

        if (value <= int.MinValue)
            return int.MinValue;

        return (int)value;
    }

    private static uint FloatToUInt32(float value)
    {
        if (float.IsNaN(value) || value <= 0)
            return 0;

        // The largest f32 below 2^32
        if (value >= 4294967040f)
            return 4294967040;

        return (uint)value;
    }
}
