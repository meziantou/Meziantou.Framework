namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>Runs the locator of two-dimensional symbols on the binary images of an image, then on the enlarged image.</summary>
internal static class SymbolReader
{
    // The modules of 1 or 2 pixels are 3 to 6 pixels wide in the enlarged image
    private const int Enlargement = 3;

    /// <summary>Reads the symbols of an image.</summary>
    /// <param name="image">The image.</param>
    /// <param name="tryInverted">Whether the inverted images are searched too.</param>
    /// <param name="maximumResults">The number of symbols to stop at.</param>
    /// <param name="locate">Adds the symbols of a binary image to the results.</param>
    /// <param name="scale">Gets a result in an image enlarged by a factor.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    public static List<T> Read<T>(Image image, bool tryInverted, int maximumResults, Func<BinaryImage, List<T>, UnreadSymbols> locate, Func<T, double, T> scale, CancellationToken cancellationToken)
    {
        using var luminance = Luminance.Create(image);
        var results = new List<T>();
        var outcome = LocateOutcome.None;
        var hasSmallModules = false;
        BinarizationPasses.Run(luminance, BinarizationPasses.AllMethods, tryInverted, Locate, cancellationToken);

        // The small symbols: only the images that show one are enlarged, which takes longer than all the previous passes
        if (outcome is LocateOutcome.Complete || !hasSmallModules)
            return results;

        using var enlarged = luminance.Enlarge(Enlargement, ResamplingFilter.Bicubic, cancellationToken);
        if (enlarged is null)
            return results;

        // The symbols already read are not read again
        results = results.ConvertAll(result => scale(result, Enlargement));
        BinarizationPasses.Run(enlarged, [BinarizationMethod.LocalBlocks], tryInverted, Locate, cancellationToken);
        return results.ConvertAll(result => scale(result, 1.0 / Enlargement));

        LocateOutcome Locate(BinaryImage binary)
        {
            var unread = locate(binary, results);
            hasSmallModules |= unread.HasFlag(UnreadSymbols.WithSmallModules);
            outcome = results.Count is 0 ? LocateOutcome.None
                : unread.HasFlag(UnreadSymbols.WithPatterns) && results.Count < maximumResults ? LocateOutcome.Partial
                : LocateOutcome.Complete;
            return outcome;
        }
    }
}
