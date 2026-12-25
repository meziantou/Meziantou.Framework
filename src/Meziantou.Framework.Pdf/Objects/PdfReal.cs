using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Pdf.Objects;

/// <summary>
/// A real number (ISO 32000-2, 7.3.3). It is written without exponent: with at most six decimals when it was created with
/// <see cref="Get"/>, and with the digits that keep its value when it was read from a file.
/// </summary>
public sealed class PdfReal : PdfNumber, IEquatable<PdfReal>
{
    private PdfReal(double value, bool isExact)
    {
        Value = value;
        IsExact = isExact;
    }

    /// <summary>
    /// Gets a value indicating whether the number is written with its value rather than with six decimals: a file that is
    /// saved again keeps the numbers that were not changed, such as the small ones of a matrix.
    /// </summary>
    internal bool IsExact { get; }

    /// <summary>Gets the value.</summary>
    public double Value { get; }

    /// <inheritdoc/>
    public override double DoubleValue => Value;

    /// <inheritdoc/>
    public override PdfObjectKind Kind => PdfObjectKind.Real;

    /// <summary>Creates a real number.</summary>
    /// <param name="value">The value, a finite number.</param>
    /// <returns>The real number.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite.</exception>
    public static PdfReal Get(double value)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), value, "A PDF number must be finite");

        return new PdfReal(value, isExact: false);
    }

    /// <summary>Creates a number read from a file.</summary>
    internal static PdfReal FromFile(double value) => new(value, isExact: true);

    /// <inheritdoc/>
    public bool Equals([NotNullWhen(true)] PdfReal? other) => other is not null && other.Value.Equals(Value);

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as PdfReal);

    /// <inheritdoc/>
    public override int GetHashCode() => Value.GetHashCode();
}
