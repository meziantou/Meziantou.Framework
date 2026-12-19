namespace Meziantou.Framework.Pdf;

/// <summary>How a replacement image fills the place of the image it replaces.</summary>
public enum PdfImageFit
{
    /// <summary>The image fills the place, and keeps its proportions: it is centered, with empty space on two sides when the proportions differ.</summary>
    Fit,

    /// <summary>The image fills the place, and is stretched when the proportions differ.</summary>
    Stretch,

    /// <summary>The image covers the place, and keeps its proportions: it is centered and cut on two sides when the proportions differ.</summary>
    Fill,
}
