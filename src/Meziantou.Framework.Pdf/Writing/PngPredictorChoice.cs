using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Pdf.Writing;

/// <summary>How to compress the samples of an image (see <see cref="PngPredictorSelector"/>).</summary>
/// <param name="Candidates">The ways that can give the smallest data.</param>
/// <param name="Strategy">The strategy of the compression of the samples after the PNG predictors.</param>
/// <param name="Bands">The bands that were compressed to decide.</param>
/// <param name="BandsLength">The compressed length of these bands, the way that was chosen. It is not set when only the compression of the whole image tells.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PngPredictorChoice(PngPredictorCandidates Candidates, ZLibCompressionStrategy Strategy, PngPredictorBands Bands, long BandsLength)
{
    public static PngPredictorChoice Undecided => new(PngPredictorCandidates.Both, ZLibCompressionStrategy.Default, Bands: default, BandsLength: 0);
}
