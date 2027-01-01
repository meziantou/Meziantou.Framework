using System.IO.Compression;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>How the scanlines of a PNG datastream are filtered and compressed.</summary>
/// <param name="Filter">The filter strategy; <see cref="PngFilter.Adaptive"/> chooses the filter type of each scanline.</param>
/// <param name="Level">The zlib compression level.</param>
/// <param name="Strategy">The zlib strategy.</param>
/// <param name="ByEntropy">Whether <see cref="PngFilter.Adaptive"/> compares the entropy of the filtered scanlines (<see cref="PngRowEntropy"/>), and not their sum of magnitudes.</param>
/// <param name="Optimal">Whether the scanlines are compressed with the encoder of the library (<see cref="PngZlib.OptimalSettings"/>) instead of zlib: the level and the strategy are not used.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PngDataSettings(PngFilter Filter, int Level, ZLibCompressionStrategy Strategy = ZLibCompressionStrategy.Default, bool ByEntropy = false, bool Optimal = false);
