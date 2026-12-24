namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>A threshold that classifies the pixels of an image as dark or light.</summary>
internal enum BinarizationMethod
{
    LocalBlocks,
    Otsu,
    Sauvola,
}
