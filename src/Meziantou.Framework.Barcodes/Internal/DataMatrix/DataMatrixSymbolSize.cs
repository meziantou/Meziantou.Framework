namespace Meziantou.Framework.Barcodes.Internal.DataMatrix;

// ISO/IEC 16022:2006, Table 7: the ECC 200 symbol attributes, and ISO/IEC 21471:2020: the ones of the rectangular extension (DMRE)
internal sealed record DataMatrixSymbolSize(int Rows, int Columns, int RegionRows, int RegionColumns, int DataCodewords, int ErrorCorrectionCodewords, int Blocks)
{
    // The sizes of ISO/IEC 16022, ordered by the number of data codewords, then by the number of modules, and the ones of the
    // rectangular extension, ordered by height, then by width
    public static IReadOnlyList<DataMatrixSymbolSize> All { get; } =
    [
        new(10, 10, 8, 8, 3, 5, 1),
        new(12, 12, 10, 10, 5, 7, 1),
        new(8, 18, 6, 16, 5, 7, 1),
        new(14, 14, 12, 12, 8, 10, 1),
        new(8, 32, 6, 14, 10, 11, 1),
        new(16, 16, 14, 14, 12, 12, 1),
        new(12, 26, 10, 24, 16, 14, 1),
        new(18, 18, 16, 16, 18, 14, 1),
        new(20, 20, 18, 18, 22, 18, 1),
        new(12, 36, 10, 16, 22, 18, 1),
        new(22, 22, 20, 20, 30, 20, 1),
        new(16, 36, 14, 16, 32, 24, 1),
        new(24, 24, 22, 22, 36, 24, 1),
        new(26, 26, 24, 24, 44, 28, 1),
        new(16, 48, 14, 22, 49, 28, 1),
        new(32, 32, 14, 14, 62, 36, 1),
        new(36, 36, 16, 16, 86, 42, 1),
        new(40, 40, 18, 18, 114, 48, 1),
        new(44, 44, 20, 20, 144, 56, 1),
        new(48, 48, 22, 22, 174, 68, 1),
        new(52, 52, 24, 24, 204, 84, 2),
        new(64, 64, 14, 14, 280, 112, 2),
        new(72, 72, 16, 16, 368, 144, 4),
        new(80, 80, 18, 18, 456, 192, 4),
        new(88, 88, 20, 20, 576, 224, 4),
        new(96, 96, 22, 22, 696, 272, 4),
        new(104, 104, 24, 24, 816, 336, 6),
        new(120, 120, 18, 18, 1050, 408, 6),
        new(132, 132, 20, 20, 1304, 496, 8),
        new(144, 144, 22, 22, 1558, 620, 10),
        new(8, 48, 6, 22, 18, 15, 1) { IsExtension = true },
        new(8, 64, 6, 14, 24, 18, 1) { IsExtension = true },
        new(8, 80, 6, 18, 32, 22, 1) { IsExtension = true },
        new(8, 96, 6, 22, 38, 28, 1) { IsExtension = true },
        new(8, 120, 6, 18, 49, 32, 1) { IsExtension = true },
        new(8, 144, 6, 22, 63, 36, 1) { IsExtension = true },
        new(12, 64, 10, 14, 43, 27, 1) { IsExtension = true },
        new(12, 88, 10, 20, 64, 36, 1) { IsExtension = true },
        new(16, 64, 14, 14, 62, 36, 1) { IsExtension = true },
        new(20, 36, 18, 16, 44, 28, 1) { IsExtension = true },
        new(20, 44, 18, 20, 56, 34, 1) { IsExtension = true },
        new(20, 64, 18, 14, 84, 42, 1) { IsExtension = true },
        new(22, 48, 20, 22, 72, 38, 1) { IsExtension = true },
        new(24, 48, 22, 22, 80, 41, 1) { IsExtension = true },
        new(24, 64, 22, 14, 108, 46, 1) { IsExtension = true },
        new(26, 40, 24, 18, 70, 38, 1) { IsExtension = true },
        new(26, 48, 24, 22, 90, 42, 1) { IsExtension = true },
        new(26, 64, 24, 14, 118, 50, 1) { IsExtension = true },
    ];

    public bool IsSquare => Rows == Columns;

    /// <summary>Gets a value indicating whether the size is one of the rectangular extension (DMRE), which not every reader supports.</summary>
    public bool IsExtension { get; private init; }

    /// <summary>Gets the number of data regions in a column of regions (vertically).</summary>
    public int VerticalRegions => Rows / (RegionRows + 2);

    /// <summary>Gets the number of data regions in a row of regions (horizontally).</summary>
    public int HorizontalRegions => Columns / (RegionColumns + 2);

    public static bool IsHeight(int value) => All.Any(size => size.Rows == value);

    public static bool IsWidth(int value) => All.Any(size => size.Columns == value);

    public bool Matches(DataMatrixShape shape, int? height, int? width, bool allowExtension)
    {
        // The extension is an opt-in, or an exact height and width that no other size has
        if (IsExtension && !allowExtension && (height is null || width is null))
            return false;

        // An exact height or width takes precedence over the shape
        if (height is not null || width is not null)
            return (height is null || height == Rows) && (width is null || width == Columns);

        return shape switch
        {
            DataMatrixShape.Square => IsSquare,
            DataMatrixShape.Rectangle => !IsSquare,
            _ => true,
        };
    }
}
