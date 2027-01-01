using Meziantou.Framework.Imaging.Internals.Deflate;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The zlib levels of the PNG encoder.</summary>
internal static class PngZlib
{
    /// <summary>The level that stores the data without compressing it.</summary>
    public const int StoredLevel = 0;

    /// <summary>The lowest level that the encoder compresses with.</summary>
    /// <remarks>
    /// zlib-ng, the zlib of .NET, maps level 1 to a "quick" strategy that writes fixed Huffman codes: filtered scanlines
    /// compress 25 to 35% worse than with level 2, which builds codes from the data for little more time.
    /// </remarks>
    public const int FastestLevel = 2;

    /// <summary>The default level of zlib, which the default effort uses.</summary>
    public const int DefaultLevel = 6;

    /// <summary>The highest level.</summary>
    public const int SmallestLevel = 9;

    /// <summary>The effort that searches the smallest file instead of compressing the image once.</summary>
    public const int SearchEffort = 9;

    /// <summary>The parameters of the encoder of the smallest files.</summary>
    /// <remarks>
    /// Measured on 48 images, for the last compression: a depth of 128 instead of 400 makes drawings 0.9% larger, and 2 split passes with 8 block
    /// passes save 0.1% for 20% more time. <see cref="DeflateEncoderSettings.TryLiterals"/> makes noisy photographs up to 5% smaller.
    /// </remarks>
    public static DeflateEncoderSettings OptimalSettings { get; } = new() { NiceLength = 258, Depth = 400, SplitPasses = 1, SplitUnitLength = 1 << 11, BlockPasses = 4, ContinueBlocks = true, TryLiterals = true };

    /// <summary>Gets the zlib level of an effort (<see cref="Formats.PngEncoder.Effort"/>).</summary>
    /// <param name="effort">The effort (0 to 9).</param>
    /// <returns>The zlib level: 0 for the effort 0, then 2 to 9, which the efforts 8 and 9 share.</returns>
    public static int GetLevel(int effort) => effort == 0 ? StoredLevel : Math.Min(effort + 1, SmallestLevel);
}
