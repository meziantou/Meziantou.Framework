namespace Meziantou.Framework.Imaging.TestHarness.JpegXr;

/// <summary>
/// Assembles JPEG XR codestreams (ITU-T T.832 clause 8) whose tiles have a flat color, for the tests and the fuzz seeds that
/// need files the reference tools do not write, and for malformed files. Only the DC coefficient of the first macroblock of a
/// tile differs from its prediction, so the samples can be computed by hand. It never uses the library under test, and writes
/// what it is told to: nothing is validated.
/// </summary>
public sealed class JpegXrCodestreamBuilder
{
    public int Version { get; set; } = 1;

    /// <summary>Gets or sets the subversion: 0 for the transform of the preliminary version, 1, or 9 for tiles that do not overlap.</summary>
    public int Subversion { get; set; } = 1;

    public int Width { get; set; } = 16;

    public int Height { get; set; } = 16;

    public bool FrequencyOrder { get; set; }

    public int SpatialTransform { get; set; }

    public int Overlap { get; set; }

    public bool TileStretching { get; set; }

    public bool RedFirst { get; set; } = true;

    public bool Premultiplied { get; set; }

    /// <summary>Gets or sets OUTPUT_CLR_FMT: 0 gray, 1 to 3 YUV, 4 CMYK, 5 CMYKDIRECT, 6 components, 7 RGB, 8 RGBE.</summary>
    public int ColorFormat { get; set; }

    /// <summary>Gets or sets OUTPUT_BITDEPTH: 1 for 8 bits, 2 for 16 bits, 4 for half, 7 for float.</summary>
    public int BitDepth { get; set; } = 1;

    /// <summary>Gets or sets the margins: top, left, bottom and right.</summary>
    public (int Top, int Left, int Bottom, int Right)? Window { get; set; }

    /// <summary>Gets the widths of the columns of tiles in macroblocks, without the last one.</summary>
    public IList<int> TileWidths { get; } = [];

    /// <summary>Gets the heights of the rows of tiles in macroblocks, without the last one.</summary>
    public IList<int> TileHeights { get; } = [];

    public JpegXrPlane Plane { get; set; } = new();

    public JpegXrPlane? AlphaPlane { get; set; }

    /// <summary>Gets or sets a value indicating whether the index table is written, which several tiles need.</summary>
    public bool? HasIndexTable { get; set; }

    public int IndexTableStartCode { get; set; } = 1;

    /// <summary>Gets or sets an action that changes the offsets of the index table.</summary>
    public Action<long[]>? EditOffsets { get; set; }

    /// <summary>Gets the quantized DC coefficients of each tile: those of the components, then the one of the alpha plane.</summary>
    public IList<int[]> Tiles { get; } = [];

    /// <summary>Sets the color of the next tile, in raster order.</summary>
    public JpegXrCodestreamBuilder AddTile(params int[] coefficients)
    {
        Tiles.Add(coefficients);
        return this;
    }

    public byte[] Build()
    {
        var packets = BuildPackets();
        var offsets = new long[packets.Count];
        for (var i = 1; i < offsets.Length; i++)
        {
            offsets[i] = offsets[i - 1] + packets[i - 1].Length;
        }

        EditOffsets?.Invoke(offsets);
        var writer = new JpegXrBitWriter();
        WriteHeader(writer, packets.Count);
        if (HasIndexTable ?? packets.Count > 1)
        {
            writer.Write((uint)IndexTableStartCode, 16);
            foreach (var offset in offsets)
            {
                writer.Write(0xFB, 8);
                writer.Write((uint)offset, 32);
            }
        }

        // SUBSEQUENT_BYTES: no profile
        writer.Write(0, 16);
        foreach (var packet in packets)
        {
            writer.Write(packet);
        }

        return writer.ToArray();
    }

    private void WriteHeader(JpegXrBitWriter writer, int packetCount)
    {
        var isShort = Width <= 65536 && Height <= 65536;
        writer.Write("WMPHOTO\0"u8);
        writer.Write((uint)Version, 4);
        writer.Write((uint)Subversion, 4);
        var hasTiles = TileWidths.Count + TileHeights.Count > 0;
        writer.Write(hasTiles);
        writer.Write(FrequencyOrder);
        writer.Write((uint)SpatialTransform, 3);
        writer.Write(HasIndexTable ?? packetCount > 1);
        writer.Write((uint)Overlap, 2);
        writer.Write(isShort);
        writer.Write(true); // LONG_WORD_FLAG
        writer.Write(Window is not null);
        writer.Write(false); // TRIM_FLEXBITS_FLAG
        writer.Write(TileStretching);
        writer.Write(RedFirst);
        writer.Write(Premultiplied);
        writer.Write(AlphaPlane is not null);
        writer.Write((uint)ColorFormat, 4);
        writer.Write((uint)BitDepth, 4);
        writer.Write((uint)(Width - 1), isShort ? 16 : 32);
        writer.Write((uint)(Height - 1), isShort ? 16 : 32);
        if (hasTiles)
        {
            writer.Write((uint)TileWidths.Count, 12);
            writer.Write((uint)TileHeights.Count, 12);
            foreach (var size in TileWidths.Concat(TileHeights))
            {
                writer.Write((uint)size, isShort ? 8 : 16);
            }
        }

        if (Window is { } window)
        {
            writer.Write((uint)window.Top, 6);
            writer.Write((uint)window.Left, 6);
            writer.Write((uint)window.Bottom, 6);
            writer.Write((uint)window.Right, 6);
        }

        writer.Align();
        Plane.WriteHeader(writer, BitDepth);
        AlphaPlane?.WriteHeader(writer, BitDepth);
    }

    private List<byte[]> BuildPackets()
    {
        var columns = GetTileSizes(TileWidths, Width + (Window?.Left ?? 0) + (Window?.Right ?? 0));
        var rows = GetTileSizes(TileHeights, Height + (Window?.Top ?? 0) + (Window?.Bottom ?? 0));
        var packets = new List<byte[]>();
        foreach (var height in rows)
        {
            foreach (var width in columns)
            {
                var writer = new JpegXrBitWriter();
                writer.Write([0, 0, 1, (byte)packets.Count]);
                var coefficients = packets.Count < Tiles.Count ? Tiles[packets.Count] : new int[Plane.ComponentCount + 1];
                for (var i = 0; i < width * height; i++)
                {
                    WriteMacroblock(writer, Plane, i, coefficients);
                    if (AlphaPlane is not null)
                    {
                        WriteMacroblock(writer, AlphaPlane, i, coefficients.AsSpan(Plane.ComponentCount));
                    }
                }

                writer.Align();
                packets.Add(writer.ToArray());
            }
        }

        return packets;
    }

    private static int[] GetTileSizes(IList<int> sizes, int length)
    {
        var total = (length + 15) / 16;
        return [.. sizes, Math.Max(total - sizes.Sum(), 0)];
    }

    /// <summary>Writes the DC coefficients of a macroblock (MB_DC, clause 8.7.14): the first one gives the color, the others have no residual.</summary>
    private static void WriteMacroblock(JpegXrBitWriter writer, JpegXrPlane plane, int index, ReadOnlySpan<int> coefficients)
    {
        // The number of bits that are not entropy coded starts at 8 and decreases by 1 after each macroblock without a larger value
        var bits = Math.Max(8 - index, 0);
        if (plane.HasPresenceCode)
        {
            // The code of 3 components without an entropy coded value
            writer.Write(0b10, 2);
        }

        for (var i = 0; i < plane.ComponentCount; i++)
        {
            var value = index == 0 ? coefficients[i] : 0;
            if (!plane.HasPresenceCode)
            {
                writer.Write(false);
            }

            writer.Write((uint)Math.Abs(value), bits);
            if (value != 0)
            {
                writer.Write(value < 0);
            }
        }
    }
}
