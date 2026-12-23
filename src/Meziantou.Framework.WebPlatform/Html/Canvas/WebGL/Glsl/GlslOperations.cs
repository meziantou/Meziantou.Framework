using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>
/// The state of the interpreter of a shader stage: the memory (32-bit slots: floats, and the integers and booleans
/// bit-reinterpreted), the loop budget and the termination flags.
/// </summary>
internal sealed class GlslMachine
{
    /// <summary>The number of loop iterations an invocation may run before it is aborted.</summary>
    public const int LoopBudget = 1_000_000;

    /// <summary>The work that the invocations of the draw call may do together: see <see cref="GlslProgram.DefaultDrawBudget"/>.</summary>
    public WorkBudget DrawBudget = new(GlslProgram.DefaultDrawBudget, checkInterrupt: null);

    public float[] Memory = [];

    public int Budget = LoopBudget;

    /// <summary>The invocation stopped (discard or abort).</summary>
    public bool Halted;

    public bool Discarded;

    public bool Aborted;

    public IGlslEnvironment? Environment;

    public void Abort()
    {
        Halted = true;
        Aborted = true;
    }
}

/// <summary>The completion of a statement.</summary>
internal static class GlslFlow
{
    public const int Normal = 0;
    public const int Break = 1;
    public const int Continue = 2;
    public const int Return = 3;
    public const int Halt = 4;
}

/// <summary>A compiled statement: returns a <see cref="GlslFlow"/> value.</summary>
internal delegate int GlslExec();

/// <summary>A binary operation on two slots.</summary>
internal interface IGlslBinaryOperation
{
    static abstract float Apply(float left, float right);
}

internal static class GlslBits
{
    public static int I(float value) => BitConverter.SingleToInt32Bits(value);

    public static uint U(float value) => (uint)BitConverter.SingleToInt32Bits(value);

    public static float F(int value) => BitConverter.Int32BitsToSingle(value);

    public static float F(uint value) => BitConverter.Int32BitsToSingle((int)value);

    public static float B(bool value) => BitConverter.Int32BitsToSingle(value ? 1 : 0);

    public static bool IsTrue(float value) => BitConverter.SingleToInt32Bits(value) != 0;

    public static int DivideInt(int left, int right) => right switch
    {
        0 => 0,
        -1 => unchecked(-left),
        _ => left / right,
    };

    public static int ModuloInt(int left, int right) => right is 0 or -1 ? 0 : left % right;
}

#pragma warning disable MA0048, CA1812
internal readonly struct FAdd : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => left + right;
}

internal readonly struct FSubtract : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => left - right;
}

internal readonly struct FMultiply : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => left * right;
}

internal readonly struct FDivide : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => left / right;
}

internal readonly struct IAdd : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(unchecked(GlslBits.I(left) + GlslBits.I(right)));
}

internal readonly struct ISubtract : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(unchecked(GlslBits.I(left) - GlslBits.I(right)));
}

internal readonly struct IMultiply : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(unchecked(GlslBits.I(left) * GlslBits.I(right)));
}

internal readonly struct IDivide : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.DivideInt(GlslBits.I(left), GlslBits.I(right)));
}

internal readonly struct IModulo : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.ModuloInt(GlslBits.I(left), GlslBits.I(right)));
}

internal readonly struct UDivide : IGlslBinaryOperation
{
    public static float Apply(float left, float right)
    {
        var divisor = GlslBits.U(right);
        return divisor == 0 ? GlslBits.F(0) : GlslBits.F(GlslBits.U(left) / divisor);
    }
}

internal readonly struct UModulo : IGlslBinaryOperation
{
    public static float Apply(float left, float right)
    {
        var divisor = GlslBits.U(right);
        return divisor == 0 ? GlslBits.F(0) : GlslBits.F(GlslBits.U(left) % divisor);
    }
}

internal readonly struct BitAnd : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.I(left) & GlslBits.I(right));
}

internal readonly struct BitOr : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.I(left) | GlslBits.I(right));
}

internal readonly struct BitXor : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.I(left) ^ GlslBits.I(right));
}

internal readonly struct ShiftLeft : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.I(left) << GlslBits.I(right));
}

internal readonly struct IShiftRight : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.I(left) >> GlslBits.I(right));
}

internal readonly struct UShiftRight : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.F(GlslBits.U(left) >> GlslBits.I(right));
}

internal readonly struct FLess : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left < right);
}

internal readonly struct FGreater : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left > right);
}

internal readonly struct FLessEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left <= right);
}

internal readonly struct FGreaterEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left >= right);
}

internal readonly struct FEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left == right);
}

internal readonly struct FNotEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(left != right);
}

internal readonly struct ILess : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) < GlslBits.I(right));
}

internal readonly struct IGreater : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) > GlslBits.I(right));
}

internal readonly struct ILessEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) <= GlslBits.I(right));
}

internal readonly struct IGreaterEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) >= GlslBits.I(right));
}

internal readonly struct ULess : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.U(left) < GlslBits.U(right));
}

internal readonly struct UGreater : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.U(left) > GlslBits.U(right));
}

internal readonly struct ULessEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.U(left) <= GlslBits.U(right));
}

internal readonly struct UGreaterEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.U(left) >= GlslBits.U(right));
}

internal readonly struct BitsEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) == GlslBits.I(right));
}

internal readonly struct BitsNotEqual : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.I(left) != GlslBits.I(right));
}

internal readonly struct LogicalXor : IGlslBinaryOperation
{
    public static float Apply(float left, float right) => GlslBits.B(GlslBits.IsTrue(left) != GlslBits.IsTrue(right));
}
#pragma warning restore MA0048, CA1812
