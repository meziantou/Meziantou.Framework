namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The header of a JPEG XR codestream: IMAGE_HEADER, the headers of its planes and the index table (ITU-T T.832 clauses 8.3 to 8.5).</summary>
internal sealed class JpegXrCodestreamHeader
{
    private const int StandardVersion = 1;
    private const int SubversionLegacy = 0;
    private const int SubversionSoftTiles = 1;
    private const int SubversionHardTiles = 9;

    /// <summary>The number of bytes of the signature and of the image header with sizes of 16 bits.</summary>
    private const int MinLength = 16;

    /// <summary>The number of bytes that hold any header without its index table: at most 2 x 4095 tile sizes of 2 bytes, and the headers of two planes.</summary>
    public const int MaxLengthWithoutIndexTable = 32 * 1024;

    private bool _hasAlphaPlane;

    private JpegXrCodestreamHeader()
    {
    }

    public long Width { get; private set; }

    public long Height { get; private set; }

    public int LeftMargin { get; private set; }

    public int TopMargin { get; private set; }

    /// <summary>Gets the number of macroblocks of a row, margins included.</summary>
    public int MacroblockColumns { get; private set; }

    /// <summary>Gets the number of rows of macroblocks, margins included.</summary>
    public int MacroblockRows { get; private set; }

    /// <summary>Gets a value indicating whether the transform is the one of the files written before the standard (<see cref="JpegXrTransform"/>).</summary>
    public bool IsLegacyTransform { get; private set; }

    public bool HasHardTiles { get; private set; }

    public bool IsFrequencyOrder { get; private set; }

    /// <summary>Gets the transformation to apply to display the image, from 0 to 7.</summary>
    public int SpatialTransform { get; private set; }

    public bool HasIndexTable { get; private set; }

    /// <summary>Gets the number of transform levels whose blocks overlap: 0, 1 or 2.</summary>
    public int Overlap { get; private set; }

    public bool HasTrimmedFlexbits { get; private set; }

    /// <summary>Gets a value indicating whether the first component is the blue one, for the samples that are packed together.</summary>
    public bool IsBlueFirst { get; private set; }

    public bool IsPremultipliedAlpha { get; private set; }

    public JpegXrOutputColorFormat ColorFormat { get; private set; }

    public JpegXrBitDepth BitDepth { get; private set; }

    /// <summary>Gets the first macroblock of each column of tiles, followed by the number of macroblocks.</summary>
    public int[] TileColumns { get; private set; } = [];

    /// <summary>Gets the first macroblock of each row of tiles, followed by the number of macroblocks.</summary>
    public int[] TileRows { get; private set; } = [];

    public JpegXrPlaneHeader Plane { get; private set; } = null!;

    /// <summary>Gets the header of the interleaved alpha plane, or <see langword="null"/> without one.</summary>
    public JpegXrPlaneHeader? AlphaPlane { get; private set; }

    /// <summary>Gets the offset of each packet in the codestream; a codestream without an index table has one packet.</summary>
    public long[] PacketOffsets { get; private set; } = [];

    /// <summary>Gets the number of packets of a tile: the number of bands in frequency order, otherwise 1.</summary>
    public int PacketsPerTile => IsFrequencyOrder ? Plane.BandCount : 1;

    /// <summary>Creates the header of a codestream to write, in spatial order and with soft tiles.</summary>
    /// <param name="size">The size of the image.</param>
    /// <param name="colorFormat">The color format of the samples.</param>
    /// <param name="bitDepth">The type of the samples.</param>
    /// <param name="overlap">The number of transform levels whose blocks overlap.</param>
    /// <param name="tileColumns">The number of macroblocks of a row of a tile, or 0 for a single column of tiles.</param>
    /// <param name="tileRows">The number of rows of macroblocks of a tile, or 0 for a single row of tiles.</param>
    /// <param name="plane">The header of the plane.</param>
    public static JpegXrCodestreamHeader Create(Size size, JpegXrOutputColorFormat colorFormat, JpegXrBitDepth bitDepth, int overlap, int tileColumns, int tileRows, JpegXrPlaneHeader plane)
    {
        var header = new JpegXrCodestreamHeader
        {
            Width = size.Width,
            Height = size.Height,
            MacroblockColumns = ((size.Width - 1) / JpegXrFormat.MacroblockSize) + 1,
            MacroblockRows = ((size.Height - 1) / JpegXrFormat.MacroblockSize) + 1,
            ColorFormat = colorFormat,
            BitDepth = bitDepth,
            Overlap = overlap,
            Plane = plane,
        };
        header.TileColumns = CreateTiles(header.MacroblockColumns, tileColumns);
        header.TileRows = CreateTiles(header.MacroblockRows, tileRows);
        header.HasIndexTable = header.TileColumns.Length > 2 || header.TileRows.Length > 2;
        return header;
    }

    /// <summary>Writes a header made by <see cref="Create"/>, up to the first packet.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="packetOffsets">The offset of each packet from the first one.</param>
    public void Write(JpegXrBitstreamWriter writer, ReadOnlySpan<long> packetOffsets)
    {
        foreach (var value in JpegXrFormat.CodestreamSignature)
        {
            writer.Write(value, 8);
        }

        writer.Write(StandardVersion, 4);
        writer.Write(SubversionSoftTiles, 4);
        writer.Write(HasIndexTable);

        // FREQUENCY_MODE_CODESTREAM_FLAG, and the spatial transformation, which a file gives in its container
        writer.Write(0, 4);
        writer.Write(HasIndexTable);
        writer.Write((uint)Overlap, 2);
        var isShortHeader = Width <= 65536 && Height <= 65536 && GetLargestTile(TileColumns) <= 255 && GetLargestTile(TileRows) <= 255;
        writer.Write(isShortHeader);

        // LONG_WORD_FLAG, WINDOWING_FLAG, TRIM_FLEXBITS_FLAG, then the reserved bit, the order of the packed samples, the
        // premultiplication and the interleaved alpha plane
        writer.Write(0b1000_000, 7);
        writer.Write((uint)ColorFormat, 4);
        writer.Write((uint)BitDepth, 4);
        writer.Write((uint)(Width - 1), isShortHeader ? 16 : 32);
        writer.Write((uint)(Height - 1), isShortHeader ? 16 : 32);
        if (HasIndexTable)
        {
            writer.Write((uint)(TileColumns.Length - 2), 12);
            writer.Write((uint)(TileRows.Length - 2), 12);
            foreach (var tiles in (ReadOnlySpan<int[]>)[TileColumns, TileRows])
            {
                for (var i = 1; i < tiles.Length - 1; i++)
                {
                    writer.Write((uint)(tiles[i] - tiles[i - 1]), isShortHeader ? 8 : 16);
                }
            }
        }

        writer.Align();
        Plane.Write(writer, BitDepth);
        if (HasIndexTable)
        {
            writer.Write(1, 16);
            foreach (var offset in packetOffsets)
            {
                WriteVariableLengthWord(writer, offset);
            }
        }

        // PROFILE_LEVEL_INFO: the advanced profile without limit, which has every feature, and the flag of the last entry
        WriteVariableLengthWord(writer, 4);
        writer.Write(111, 8);
        writer.Write(255, 8);
        writer.Write(1, 16);
        writer.Align();
    }

    private static int[] CreateTiles(int macroblocks, int tileSize)
    {
        if (tileSize == 0)
            return [0, macroblocks];

        var count = ((macroblocks - 1) / tileSize) + 1;
        var starts = new int[count + 1];
        for (var i = 1; i < count; i++)
        {
            starts[i] = i * tileSize;
        }

        starts[^1] = macroblocks;
        return starts;
    }

    /// <summary>Gets the size of the largest tile whose size is stored: every one but the last.</summary>
    private static int GetLargestTile(int[] starts) => starts.Length > 2 ? starts[1] : 0;

    private static void WriteVariableLengthWord(JpegXrBitstreamWriter writer, long value)
    {
        if (value < 0xFB00)
        {
            writer.Write((uint)value, 16);
        }
        else
        {
            writer.Write(0xFB, 8);
            writer.Write((uint)value, 32);
        }
    }

    /// <summary>Reads the header up to the planes: the size and the tile sizes are checked, the index table is not read.</summary>
    /// <param name="data">The codestream.</param>
    /// <param name="length">The number of bytes of the codestream.</param>
    /// <param name="scope">The scope that the tables are charged to, or <see langword="null"/> to skip the index table.</param>
    /// <param name="charge">The charge of the tables; the caller disposes it.</param>
    public static JpegXrCodestreamHeader Read(byte[] data, int length, AllocationScope? scope, out AllocationCharge? charge)
    {
        charge = null;
        if (length < MinLength)
            throw JpegXrFormat.Invalid("The JPEG XR codestream is truncated.");

        var reader = new JpegXrBitReader(data, 0, length);
        foreach (var value in JpegXrFormat.CodestreamSignature)
        {
            if (reader.Read(8) != value)
                throw JpegXrFormat.Invalid("The JPEG XR codestream does not start with the WMPHOTO signature.");
        }

        var header = new JpegXrCodestreamHeader();
        header.ReadImageHeader(reader);
        header.Plane = JpegXrPlaneHeader.Read(reader, header.BitDepth, isAlpha: false);
        if (header._hasAlphaPlane)
        {
            header.AlphaPlane = JpegXrPlaneHeader.Read(reader, header.BitDepth, isAlpha: true);
            if (header.IsFrequencyOrder && header.AlphaPlane.BandCount > header.Plane.BandCount)
                throw JpegXrFormat.Invalid("The alpha plane of the JPEG XR image has more bands than its color plane.");
        }

        Validate(header);
        reader.EnsureNotPastEnd();
        if (scope is null)
            return header;

        var packetCount = header.HasIndexTable ? checked((long)(header.TileColumns.Length - 1) * (header.TileRows.Length - 1) * header.PacketsPerTile) : 1;

        // An entry of the index table has at least one byte
        if (packetCount > length)
            throw JpegXrFormat.Invalid("The index table of the JPEG XR image is truncated.");

        charge = scope.Charge(packetCount * sizeof(long), AllocationKind.DecoderState);
        try
        {
            header.ReadIndexTable(reader, (int)packetCount, length);
        }
        catch
        {
            charge.Dispose();
            throw;
        }

        return header;
    }

    private void ReadImageHeader(JpegXrBitReader reader)
    {
        var version = reader.Read(4);
        if (version != StandardVersion)
            throw JpegXrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The version {version} of the JPEG XR codestream is not supported."), string.Create(CultureInfo.InvariantCulture, $"JPEG XR codestream version: {version}"));

        var subversion = reader.Read(4);
        if (subversion is not (SubversionLegacy or SubversionSoftTiles or SubversionHardTiles))
            throw JpegXrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The subversion {subversion} of the JPEG XR codestream is not supported."), string.Create(CultureInfo.InvariantCulture, $"JPEG XR codestream subversion: {subversion}"));

        IsLegacyTransform = subversion == SubversionLegacy;
        HasHardTiles = subversion == SubversionHardTiles;
        var hasTiles = reader.ReadBoolean();
        IsFrequencyOrder = reader.ReadBoolean();
        SpatialTransform = (int)reader.Read(3);
        HasIndexTable = reader.ReadBoolean();
        Overlap = (int)reader.Read(2);
        if (Overlap == 3)
            throw JpegXrFormat.Invalid("The overlap mode 3 of the JPEG XR image is reserved.");

        var isShortHeader = reader.ReadBoolean();

        // LONG_WORD_FLAG: the decoder always computes with 32 bits
        _ = reader.ReadBoolean();
        var hasWindow = reader.ReadBoolean();
        HasTrimmedFlexbits = reader.ReadBoolean();
        if (reader.ReadBoolean())
            throw JpegXrFormat.Unsupported("The JPEG XR image uses a reserved feature (tile stretching).", "JPEG XR tile stretching");

        var isRedFirst = reader.ReadBoolean();
        IsPremultipliedAlpha = reader.ReadBoolean();
        _hasAlphaPlane = reader.ReadBoolean();
        var colorFormat = reader.Read(4);
        if (colorFormat > (uint)JpegXrOutputColorFormat.Rgbe)
            throw JpegXrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The color format {colorFormat} of the JPEG XR image is reserved."));

        ColorFormat = (JpegXrOutputColorFormat)colorFormat;
        var bitDepth = reader.Read(4);
        if (bitDepth is 5 or (> 10 and < 15))
            throw JpegXrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The bit depth {bitDepth} of the JPEG XR image is reserved."));

        BitDepth = (JpegXrBitDepth)bitDepth;

        // RED_BLUE_NOT_SWAPPED_FLAG, only for the samples that are packed together (clause 8.3.16)
        IsBlueFirst = !isRedFirst && BitDepth is JpegXrBitDepth.Rgb555 or JpegXrBitDepth.Rgb565 or JpegXrBitDepth.Rgb101010;
        Width = (long)reader.Read(isShortHeader ? 16 : 32) + 1;
        Height = (long)reader.Read(isShortHeader ? 16 : 32) + 1;
        var columns = 1;
        var rows = 1;
        if (hasTiles)
        {
            columns = (int)reader.Read(12) + 1;
            rows = (int)reader.Read(12) + 1;
        }

        if (!HasIndexTable && (IsFrequencyOrder || columns * rows > 1))
            throw JpegXrFormat.Invalid("The JPEG XR image has several packets and no index table.");

        // The sizes are read before the margins, which give the number of macroblocks
        TileColumns = ReadTileSizes(reader, columns, isShortHeader);
        TileRows = ReadTileSizes(reader, rows, isShortHeader);
        var width = Width;
        var height = Height;
        if (hasWindow)
        {
            TopMargin = (int)reader.Read(6);
            LeftMargin = (int)reader.Read(6);
            height += TopMargin + reader.Read(6);
            width += LeftMargin + reader.Read(6);
        }

        reader.AlignToByte();
        reader.EnsureNotPastEnd();
        MacroblockColumns = (int)((width + JpegXrFormat.MacroblockSize - 1) / JpegXrFormat.MacroblockSize);
        MacroblockRows = (int)((height + JpegXrFormat.MacroblockSize - 1) / JpegXrFormat.MacroblockSize);
        CompleteTiles(TileColumns, MacroblockColumns);
        CompleteTiles(TileRows, MacroblockRows);
    }

    private static int[] ReadTileSizes(JpegXrBitReader reader, int count, bool isShortHeader)
    {
        var starts = new int[count + 1];
        for (var i = 1; i < count; i++)
        {
            var size = (int)reader.Read(isShortHeader ? 8 : 16);
            if (size == 0)
                throw JpegXrFormat.Invalid("A tile of the JPEG XR image is empty.");

            starts[i] = starts[i - 1] + size;
        }

        return starts;
    }

    private static void CompleteTiles(int[] starts, int macroblocks)
    {
        if (starts[^2] >= macroblocks)
            throw JpegXrFormat.Invalid("The tiles of the JPEG XR image are larger than the image.");

        starts[^1] = macroblocks;
    }

    private static void Validate(JpegXrCodestreamHeader header)
    {
        var format = header.Plane.ColorFormat;
        var isValid = header.ColorFormat switch
        {
            JpegXrOutputColorFormat.Gray => format is JpegXrInternalColorFormat.Gray,
            JpegXrOutputColorFormat.Yuv420 => format is JpegXrInternalColorFormat.Yuv420,
            JpegXrOutputColorFormat.Yuv422 => format is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422,
            JpegXrOutputColorFormat.Yuv444 or JpegXrOutputColorFormat.Rgb or JpegXrOutputColorFormat.Rgbe => format is JpegXrInternalColorFormat.Gray or JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444,
            JpegXrOutputColorFormat.Cmyk or JpegXrOutputColorFormat.CmykDirect => format is JpegXrInternalColorFormat.Yuvk,
            _ => format is JpegXrInternalColorFormat.Components,
        };
        if (!isValid)
            throw JpegXrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XR image codes its {header.ColorFormat} samples as {format}, which the format does not allow."));

        if (format is not (JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422) || header.Overlap != 2)
            return;

        // The corners of the subsampled chroma planes are filtered with the other block of their edge (T.832 clause 9.9.3.1):
        // the image, or each tile when they are independent, needs two macroblocks at least
        var isTooNarrow = header.MacroblockColumns < 2;
        for (var i = 1; header.HasHardTiles && i < header.TileColumns.Length; i++)
        {
            isTooNarrow |= header.TileColumns[i] - header.TileColumns[i - 1] < 2;
        }

        if (isTooNarrow)
            throw JpegXrFormat.Invalid("The JPEG XR image, or one of its tiles, is too narrow for its overlap mode and its chroma subsampling.");
    }

    private void ReadIndexTable(JpegXrBitReader reader, int packetCount, int length)
    {
        var offsets = new long[packetCount];
        if (HasIndexTable)
        {
            if (reader.Read(16) != 1)
                throw JpegXrFormat.Invalid("The index table of the JPEG XR image has an invalid start code.");

            for (var i = 0; i < offsets.Length; i++)
            {
                offsets[i] = ReadVariableLengthWord(reader);
                reader.EnsureNotPastEnd();
            }
        }

        // PROFILE_LEVEL_INFO
        var start = ReadVariableLengthWord(reader);
        reader.AlignToByte();
        reader.EnsureNotPastEnd();
        start += reader.BytePosition;
        for (var i = 0; i < offsets.Length; i++)
        {
            offsets[i] += start;
            if (offsets[i] < 0 || offsets[i] > length)
                throw JpegXrFormat.Invalid("The index table of the JPEG XR image locates a tile outside the codestream.");
        }

        PacketOffsets = offsets;
    }

    /// <summary>Reads a VLW_ESC value; the escape codes, which mark a packet that the encoder did not write, give 0.</summary>
    private static long ReadVariableLengthWord(JpegXrBitReader reader)
    {
        var first = reader.Read(8);
        switch (first)
        {
            case < 0xFB:
                return (first << 8) | reader.Read(8);
            case 0xFB:
                return reader.Read(32);
            case 0xFC:
                var high = reader.Read(32);
                var low = reader.Read(32);
                if (high != 0)
                    throw JpegXrFormat.Invalid("An offset of the JPEG XR codestream is outside the codestream.");

                return low;
            default:
                return 0;
        }
    }
}
