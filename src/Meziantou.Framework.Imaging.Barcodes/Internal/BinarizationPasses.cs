namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The binary images the readers search, in order, until one of them gives the symbols: each classification of the pixels,
/// then the same classification inverted for the symbols printed light on a dark background.
/// </summary>
internal static class BinarizationPasses
{
    /// <summary>
    /// Gets all the thresholds. The local threshold first: it follows the shadows and the gradients of photographs. The
    /// threshold of the whole image is for the symbols whose modules are larger than the blocks of the local threshold, and
    /// Sauvola for the remaining images of uneven lighting.
    /// </summary>
    public static ReadOnlySpan<BinarizationMethod> AllMethods => [BinarizationMethod.LocalBlocks, BinarizationMethod.Otsu, BinarizationMethod.Sauvola];

    /// <summary>Runs a locator on the binary images of the luminance of an image until it finds the symbols.</summary>
    /// <param name="luminance">The luminance of the image.</param>
    /// <param name="methods">The thresholds to try, in order.</param>
    /// <param name="tryInverted">Whether the inverted images are searched too.</param>
    /// <param name="locate">Searches a binary image and returns whether another one can give more symbols.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    public static void Run(Luminance luminance, ReadOnlySpan<BinarizationMethod> methods, bool tryInverted, Func<BinaryImage, LocateOutcome> locate, CancellationToken cancellationToken)
    {
        // The last image where no symbol was read
        BinaryImage? unread = null;
        try
        {
            var tryNormal = true;
            foreach (var method in methods)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The threshold of Otsu, which was tried before, gives the same image
                if (method is BinarizationMethod.Sauvola && unread is not null && luminance.IsBlackAndAnotherLevel(cancellationToken))
                    continue;

                BinaryImage? binary = Create(luminance, method, cancellationToken);
                try
                {
                    // The same image has the same symbols: none
                    if (unread is not null && binary.HasSamePixels(unread))
                        continue;

                    var hasResults = false;
                    if (tryNormal)
                    {
                        var outcome = locate(binary);
                        if (outcome is LocateOutcome.Complete)
                            return;

                        // The unread symbols are of the same colors as the ones that were read
                        if (outcome is LocateOutcome.Partial)
                        {
                            tryInverted = false;
                            hasResults = true;
                        }
                    }

                    if (tryInverted)
                    {
                        using var inverted = binary.Invert();
                        var outcome = locate(inverted);
                        if (outcome is LocateOutcome.Complete)
                            return;

                        if (outcome is LocateOutcome.Partial)
                        {
                            tryNormal = false;
                            hasResults = true;
                        }
                    }

                    unread?.Dispose();
                    unread = null;
                    if (!hasResults)
                    {
                        (unread, binary) = (binary, null);
                    }
                }
                finally
                {
                    binary?.Dispose();
                }
            }
        }
        finally
        {
            unread?.Dispose();
        }
    }

    private static BinaryImage Create(Luminance luminance, BinarizationMethod method, CancellationToken cancellationToken)
    {
        if (method is BinarizationMethod.LocalBlocks)
            return BinaryImage.CreateLocalBlocks(luminance, cancellationToken);

        if (method is BinarizationMethod.Otsu)
            return BinaryImage.CreateOtsu(luminance, cancellationToken);

        // The window spans a few modules of any reasonable size
        var window = Math.Clamp((Math.Min(luminance.Width, luminance.Height) / 8) | 1, 15, 201);
        return BinaryImage.Create(luminance, new ThresholdOptions { Method = ThresholdMethod.Sauvola, WindowSize = window }, cancellationToken);
    }
}
