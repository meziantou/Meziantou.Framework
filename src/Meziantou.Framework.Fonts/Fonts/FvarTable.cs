namespace Meziantou.Framework.Fonts;

/// <summary>Reads the <c>fvar</c> table: the axes a variable font varies along, and its named instances.</summary>
/// <remarks>OpenType specification, "fvar - Font Variations Table".</remarks>
internal sealed class FvarTable
{
    private const int AxisRecordLength = 20;

    private FvarTable(FontAxisRecord[] axes, FontInstanceRecord[] instances)
    {
        Axes = axes;
        Instances = instances;
    }

    /// <summary>Gets the axes, in the order every other variation table refers to them.</summary>
    public FontAxisRecord[] Axes { get; }

    /// <summary>Gets the named instances.</summary>
    public FontInstanceRecord[] Instances { get; }

    /// <summary>
    /// Reads the axes of a face, or returns <see langword="null"/> when it does not vary: the table is malformed, declares no
    /// axis or a version that is not known, or the outlines of the face cannot vary along its axes. The font is then
    /// used as the static font of its default instance.
    /// </summary>
    /// <param name="table">The <c>fvar</c> table.</param>
    /// <param name="gvarHeader">
    /// The start of the <c>gvar</c> table (<see cref="GvarTable.HeaderLength"/>) of a face with TrueType outlines; ignored
    /// when <paramref name="gvarLength"/> is <see langword="null"/>.
    /// </param>
    /// <param name="gvarLength">
    /// The length of the <c>gvar</c> table of a face with TrueType outlines, or <see langword="null"/> for a face that does
    /// not have the table: its outlines are the same in every instance, and other tables can vary.
    /// </param>
    /// <remarks>
    /// A face whose <c>gvar</c> table cannot be read has no axis: its instances would have the advances and the metrics of
    /// outlines that are not drawn.
    /// </remarks>
    public static FvarTable? ReadOptional(ReadOnlySpan<byte> table, ReadOnlySpan<byte> gvarHeader, long? gvarLength)
    {
        var fvar = ReadOptional(table);
        return fvar is null || (gvarLength is { } length && !GvarTable.IsValidHeader(gvarHeader, length, fvar.Axes.Length)) ? null : fvar;
    }

    /// <summary>
    /// Reads the axes the table declares, or returns <see langword="null"/> when it is malformed, declares no axis or a
    /// version that is not known. The outlines of the face may not vary along them.
    /// </summary>
    public static FvarTable? ReadOptional(ReadOnlySpan<byte> table)
    {
        try
        {
            return Read(table);
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }

    /// <summary>Reads the table, or returns <see langword="null"/> when it declares no axis or a version that is not known.</summary>
    /// <exception cref="InvalidFontException">The table is malformed.</exception>
    private static FvarTable? Read(ReadOnlySpan<byte> table)
    {
        if (table.Length < 16 || FontBinary.UInt16(table, 0) != 1)
            return null;

        var axesOffset = FontBinary.UInt16(table, 4);
        var axisCount = FontBinary.UInt16(table, 8);
        var axisSize = FontBinary.UInt16(table, 10);
        var instanceCount = FontBinary.UInt16(table, 12);
        var instanceSize = FontBinary.UInt16(table, 14);
        if (axisCount == 0)
            return null;

        if (axisSize < AxisRecordLength)
            throw FontErrors.InvalidTable(FontTags.Fvar, "has axis records shorter than their fields.");

        FontBinary.EnsureRange(table, axesOffset, (long)axisCount * axisSize);
        var axes = new FontAxisRecord[axisCount];
        for (var i = 0; i < axes.Length; i++)
        {
            var record = table.Slice(axesOffset + (i * axisSize), AxisRecordLength);
            if (record[..4].ContainsAnyExceptInRange((byte)' ', (byte)'~'))
                throw FontErrors.InvalidTable(FontTags.Fvar, "has an axis whose tag is not four printable characters.");

            var minimum = FontBinary.Int32(record, 4);
            var @default = FontBinary.Int32(record, 8);
            var maximum = FontBinary.Int32(record, 12);

            // The default is within the range of the axis; a range that does not contain it is widened.
            axes[i] = new FontAxisRecord(
                FontBinary.UInt32(record, 0),
                Math.Min(minimum, @default),
                @default,
                Math.Max(maximum, @default),
                isHidden: (FontBinary.UInt16(record, 16) & 0x0001) != 0,
                FontBinary.UInt16(record, 18));
        }

        // An instance: the identifier of its name, flags, a coordinate per axis, and optionally the identifier of its
        // PostScript name.
        var coordinatesLength = 4 + (axisCount * 4);
        if (instanceCount != 0 && instanceSize < coordinatesLength)
            throw FontErrors.InvalidTable(FontTags.Fvar, "has instance records shorter than a coordinate per axis.");

        var instancesOffset = axesOffset + ((long)axisCount * axisSize);
        FontBinary.EnsureRange(table, instancesOffset, (long)instanceCount * instanceSize);
        var instances = new FontInstanceRecord[instanceCount];
        for (var i = 0; i < instances.Length; i++)
        {
            var record = table.Slice((int)instancesOffset + (i * instanceSize), instanceSize);
            var coordinates = new int[axisCount];
            for (var axis = 0; axis < coordinates.Length; axis++)
            {
                coordinates[axis] = FontBinary.Int32(record, 4 + (axis * 4));
            }

            var postScriptNameId = instanceSize >= coordinatesLength + 2 ? FontBinary.UInt16(record, coordinatesLength) : 0xFFFF;
            instances[i] = new FontInstanceRecord(FontBinary.UInt16(record, 0), postScriptNameId, coordinates);
        }

        return new FvarTable(axes, instances);
    }
}
