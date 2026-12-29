namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>A square pattern of concentric rings found in an image, with the size of its modules in pixels.</summary>
internal sealed class PatternCenter(double x, double y, double moduleSize, int count)
{
    private PointD[]? _outerCorners;
    private bool _hasOuterCorners;
    private double? _squareness;

    public double X { get; } = x;

    public double Y { get; } = y;

    public double ModuleSize { get; } = moduleSize;

    public int Count { get; } = count;

    public PointD Point => new(X, Y);

    /// <summary>Gets the outer corners of the finder pattern in the image where it was found. They are searched once.</summary>
    public PointD[]? GetOuterCorners(BinaryImage image)
    {
        if (!_hasOuterCorners)
        {
            // The outer edge of the finder pattern: dark center, light ring, dark ring, then the light separator
            _outerCorners = PatternCorners.Find(image, Point, ModuleSize, transitions: 3);
            _hasOuterCorners = true;
        }

        return _outerCorners;
    }

    /// <summary>
    /// Gets how much the pattern looks like the concentric squares of a finder pattern in the image where it was found, from 0
    /// to 1. It is measured once.
    /// </summary>
    public double GetSquareness(BinaryImage image) => _squareness ??= PatternCorners.GetSquareness(image, Point, ModuleSize);
}
