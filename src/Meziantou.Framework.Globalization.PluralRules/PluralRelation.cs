using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization;

/// <summary>A relation of a plural rule, e.g. <c>n % 100 != 11..19</c>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PluralRelation(char Operand, ulong Modulus, bool Negated, (ulong Start, ulong End)[] Ranges)
{
    public bool Matches(in PluralOperands operands)
    {
        var (value, isLarge, isInteger) = Operand switch
        {
            'n' => (operands.I, operands.IsLargeInteger, operands.T == 0 && !operands.IsLargeT),
            'i' => (operands.I, operands.IsLargeInteger, true),
            'v' => ((ulong)operands.V, false, true),
            'w' => ((ulong)operands.W, false, true),
            'f' => (operands.F, operands.IsLargeF, true),
            't' => (operands.T, operands.IsLargeT, true),
            _ => ((ulong)operands.E, false, true),
        };

        if (Modulus != 0)
        {
            value %= Modulus;
            isLarge = false;
        }

        var result = false;
        if (isInteger && !isLarge)
        {
            foreach (var (start, end) in Ranges)
            {
                if (value >= start && value <= end)
                {
                    result = true;
                    break;
                }
            }
        }

        return result != Negated;
    }
}
