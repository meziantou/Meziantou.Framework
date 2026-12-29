namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Runs the locator of two-dimensional symbols on the binary images of an image, then on the ones of its smoothed, reduced and
/// enlarged versions.
/// </summary>
internal static class SymbolReader
{
    // The modules of 1 or 2 pixels are 3 to 6 pixels wide in the enlarged image
    private const int Enlargement = 3;

    // The modules of 6 pixels or more are still 3 pixels wide in the reduced image
    private const double Reduction = 0.5;

    /// <summary>Reads the symbols of an image.</summary>
    /// <param name="image">The image.</param>
    /// <param name="tryInverted">Whether the inverted images are searched too.</param>
    /// <param name="averagePixels">Whether the smoothed and reduced images are searched too, for the symbols that the noise hides.</param>
    /// <param name="maximumResults">The number of symbols to stop at.</param>
    /// <param name="locate">Adds the symbols of a binary image to the results.</param>
    /// <param name="scale">Gets a result in an image enlarged by a factor.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    public static List<T> Read<T>(Image image, bool tryInverted, bool averagePixels, int maximumResults, Func<BinaryImage, List<T>, UnreadSymbols> locate, Func<T, double, T> scale, CancellationToken cancellationToken)
    {
        using var luminance = Luminance.Create(image);
        var results = new List<T>();
        var outcome = LocateOutcome.None;
        var hasSmallModules = false;
        BinarizationPasses.Run(luminance, BinarizationPasses.AllMethods, tryInverted, Locate, cancellationToken);

        // The grain of a photograph breaks the runs of the finder patterns and the thresholds: the mean of a few pixels has less
        if (averagePixels && outcome is not LocateOutcome.Complete)
        {
            using var smoothed = luminance.Smooth(cancellationToken);
            BinarizationPasses.Run(smoothed, [BinarizationMethod.LocalBlocks], tryInverted, Locate, cancellationToken);
            using var reduced = outcome is LocateOutcome.Complete ? null : smoothed.Reduce(Reduction, cancellationToken);
            if (reduced is not null)
            {
                results = results.ConvertAll(result => scale(result, Reduction));
                BinarizationPasses.Run(reduced, [BinarizationMethod.LocalBlocks], tryInverted, LocateReduced, cancellationToken);
                results = results.ConvertAll(result => scale(result, 1 / Reduction));
            }
        }

        // The edges of the modules of an image out of focus are lost in the ones of their neighbors
        if (averagePixels && outcome is not LocateOutcome.Complete && luminance.IsBlurred())
        {
            using var sharpened = luminance.Sharpen(cancellationToken);
            BinarizationPasses.Run(sharpened, [BinarizationMethod.LocalBlocks], tryInverted, Locate, cancellationToken);
        }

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
            return GetOutcome(unread);
        }

        // The modules of a reduced image are small, which says nothing about the ones of the image. The symbols that the previous
        // images show are too small for the reduced one when it does not give them: they are still unread.
        LocateOutcome LocateReduced(BinaryImage binary)
        {
            var (previousOutcome, previousCount) = (outcome, results.Count);
            GetOutcome(locate(binary, results));
            if (previousOutcome is LocateOutcome.Partial && results.Count == previousCount)
            {
                outcome = LocateOutcome.Partial;
            }

            return outcome;
        }

        LocateOutcome GetOutcome(UnreadSymbols unread)
        {
            outcome = results.Count is 0 ? LocateOutcome.None
                : unread.HasFlag(UnreadSymbols.WithPatterns) && results.Count < maximumResults ? LocateOutcome.Partial
                : LocateOutcome.Complete;
            return outcome;
        }
    }
}
