namespace Meziantou.Framework.Imaging;

/// <summary>
/// Immutable options of the Netpbm decoder (<see cref="ImageConfiguration.PnmDecoding"/>): what the samples of a file measure.
/// </summary>
/// <remarks>
/// They apply to every operation that reads a Netpbm file: identification, eager loads, sequential readers and
/// collections, which report the same color description.
/// </remarks>
public sealed class PnmDecodingOptions
{
    /// <summary>Gets the default options: sRGB samples.</summary>
    public static PnmDecodingOptions Default { get; } = new();

    /// <summary>
    /// Gets what the gray and color samples measure, which the files do not say. Defaults to
    /// <see cref="PnmColorInterpretation.Srgb"/>. The samples are decoded unchanged: only their label depends on the value.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="PnmColorInterpretation"/>.</exception>
    public PnmColorInterpretation ColorInterpretation
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The color interpretation is not valid.");

            field = value;
        }
    }
}
