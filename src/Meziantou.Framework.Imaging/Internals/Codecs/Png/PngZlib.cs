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

    /// <summary>Gets the zlib level of an effort (<see cref="Formats.PngEncoder.Effort"/>).</summary>
    /// <param name="effort">The effort (0 to 9).</param>
    /// <returns>The zlib level: 0 for the effort 0, then 2 to 9, which the efforts 8 and 9 share.</returns>
    public static int GetLevel(int effort) => effort == 0 ? StoredLevel : Math.Min(effort + 1, SmallestLevel);
}
