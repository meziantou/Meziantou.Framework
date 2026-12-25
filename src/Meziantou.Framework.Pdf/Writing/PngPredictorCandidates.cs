namespace Meziantou.Framework.Pdf.Writing;

/// <summary>The ways to compress the samples of an image that can give the smallest data.</summary>
[Flags]
internal enum PngPredictorCandidates
{
    /// <summary>The samples as they are.</summary>
    Unfiltered = 1,

    /// <summary>The samples after the PNG predictors.</summary>
    Png = 2,

    /// <summary>Only the compression of the whole image tells.</summary>
    Both = Unfiltered | Png,
}
