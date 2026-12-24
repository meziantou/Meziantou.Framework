using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Diagrams;

/// <summary>Validates the sizes of the model, in pixels.</summary>
internal static class SizeValidation
{
    /// <summary>The largest size. A few sizes of this order still give a drawing whose size is a finite number, written without losing its decimals.</summary>
    public const double Maximum = 1_000_000;

    public static double Validate(double value, [CallerMemberName] string propertyName = "")
    {
        if (!(value is >= 0 and <= Maximum))
            throw new ArgumentOutOfRangeException(nameof(value), value, $"{propertyName} must be a number between 0 and {Maximum}.");

        return value;
    }

    public static double? Validate(double? value, [CallerMemberName] string propertyName = "") => value is { } size ? Validate(size, propertyName) : null;
}
