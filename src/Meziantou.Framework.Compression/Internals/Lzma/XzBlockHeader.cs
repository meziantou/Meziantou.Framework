using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.Filters;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>The header of an XZ block: the sizes of the block when they are declared, and its chain of filters.</summary>
internal sealed class XzBlockHeader
{
    private const int MaxFilters = 4;

    private readonly Filter[] _filters;
    private readonly byte _dictionaryProperty;

    private XzBlockHeader(int size, long compressedSize, long uncompressedSize, Filter[] filters, byte dictionaryProperty)
    {
        Size = size;
        CompressedSize = compressedSize;
        UncompressedSize = uncompressedSize;
        _filters = filters;
        _dictionaryProperty = dictionaryProperty;
    }

    /// <summary>Gets the size of the header.</summary>
    public int Size { get; }

    /// <summary>Gets the declared size of the compressed data, or -1.</summary>
    public long CompressedSize { get; }

    /// <summary>Gets the declared size of the decompressed data, or -1.</summary>
    public long UncompressedSize { get; }

    /// <summary>Gets the size of the dictionary of the LZMA2 data.</summary>
    public uint DictionarySize => LzmaConstants.GetLzma2DictionarySize(_dictionaryProperty);

    /// <summary>Gets the size of a header from its first byte, which is not 0.</summary>
    public static int GetSize(byte firstByte) => (firstByte + 1) * 4;

    /// <summary>Parses a header.</summary>
    /// <exception cref="InvalidDataException">The header is corrupt.</exception>
    /// <exception cref="NotSupportedException">The header uses a filter or an option that is not supported.</exception>
    public static XzBlockHeader Parse(ReadOnlySpan<byte> header)
    {
        if (Crc32.HashToUInt32(header[..^4]) != BinaryPrimitives.ReadUInt32LittleEndian(header[^4..]))
            throw new InvalidDataException("The XZ data is corrupt: the CRC32 of a block header does not match.");

        var flags = header[1];
        if ((flags & 0x3C) != 0)
            throw new NotSupportedException("The XZ block header uses unsupported options.");

        var content = header[..^4];
        var position = 2;
        long compressedSize = -1;
        long uncompressedSize = -1;
        if ((flags & 0x40) != 0)
        {
            var value = XzFormat.ReadVarInt(content, ref position);
            if (value == 0 || value > long.MaxValue)
                throw new InvalidDataException("The XZ data is corrupt: the compressed size of a block is invalid.");

            compressedSize = (long)value;
        }

        if ((flags & 0x80) != 0)
        {
            var value = XzFormat.ReadVarInt(content, ref position);
            if (value > long.MaxValue)
                throw new InvalidDataException("The XZ data is corrupt: the uncompressed size of a block is invalid.");

            uncompressedSize = (long)value;
        }

        var filterCount = (flags & 3) + 1;
        Span<ulong> ids = stackalloc ulong[MaxFilters];
        Span<int> propertiesStarts = stackalloc int[MaxFilters];
        Span<int> propertiesLengths = stackalloc int[MaxFilters];
        for (var i = 0; i < filterCount; i++)
        {
            ids[i] = XzFormat.ReadVarInt(content, ref position);
            var size = XzFormat.ReadVarInt(content, ref position);
            if (size > (ulong)(content.Length - position))
                throw new InvalidDataException("The XZ data is corrupt: the properties of a filter are truncated.");

            propertiesStarts[i] = position;
            propertiesLengths[i] = (int)size;
            position += (int)size;
        }

        if (content[position..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The XZ data is corrupt: the padding of a block header is not zero.");

        // The last filter is LZMA2, the others are the delta and BCJ filters
        if (ids[filterCount - 1] != XzFormat.FilterLzma2)
        {
            if (ids[filterCount - 1] is XzFormat.FilterDelta or (>= XzFormat.FilterX86 and <= XzFormat.FilterRiscV))
                throw new InvalidDataException("The XZ data is corrupt: the last filter of a block is not LZMA2.");

            throw new NotSupportedException($"The XZ filter 0x{ids[filterCount - 1]:X} is not supported.");
        }

        var lzma2Properties = content.Slice(propertiesStarts[filterCount - 1], propertiesLengths[filterCount - 1]);
        if (lzma2Properties.Length != 1 || lzma2Properties[0] > 40)
            throw new InvalidDataException("The XZ data is corrupt: the properties of the LZMA2 filter are invalid.");

        var filters = filterCount == 1 ? [] : new Filter[filterCount - 1];
        for (var i = filterCount - 2; i >= 0; i--)
        {
            var properties = content.Slice(propertiesStarts[i], propertiesLengths[i]);
            filters[i] = ids[i] switch
            {
                XzFormat.FilterDelta => properties.Length == 1 ? new Filter(BranchFilter: null, properties[0] + 1u) : throw new InvalidDataException("The XZ data is corrupt: the properties of the delta filter are invalid."),
                XzFormat.FilterX86 => CreateBranchFilter(BranchFilterKind.X86, properties),
                XzFormat.FilterPowerPC => CreateBranchFilter(BranchFilterKind.PowerPC, properties),
                XzFormat.FilterIA64 => CreateBranchFilter(BranchFilterKind.IA64, properties),
                XzFormat.FilterArm => CreateBranchFilter(BranchFilterKind.Arm, properties),
                XzFormat.FilterArmThumb => CreateBranchFilter(BranchFilterKind.ArmThumb, properties),
                XzFormat.FilterSparc => CreateBranchFilter(BranchFilterKind.Sparc, properties),
                XzFormat.FilterArm64 => CreateBranchFilter(BranchFilterKind.Arm64, properties),
                XzFormat.FilterRiscV => CreateBranchFilter(BranchFilterKind.RiscV, properties),
                XzFormat.FilterLzma2 => throw new InvalidDataException("The XZ data is corrupt: LZMA2 is not the last filter of a block."),
                _ => throw new NotSupportedException($"The XZ filter 0x{ids[i]:X} is not supported."),
            };
        }

        return new XzBlockHeader(header.Length, compressedSize, uncompressedSize, filters, lzma2Properties[0]);
    }

    private static Filter CreateBranchFilter(BranchFilterKind kind, ReadOnlySpan<byte> properties)
    {
        return properties.Length switch
        {
            0 => new Filter(kind, 0),
            4 => new Filter(kind, BinaryPrimitives.ReadUInt32LittleEndian(properties)),
            _ => throw new InvalidDataException("The XZ data is corrupt: the properties of a BCJ filter are invalid."),
        };
    }

    /// <summary>Creates the decoder of the LZMA2 data at the position of <paramref name="input"/>, and the filters over it.</summary>
    public Stream CreateDecoder(LzmaInputBuffer input, long maxMemoryUsage, out Lzma2DecoderStream lzma2)
    {
        lzma2 = new Lzma2DecoderStream(input, _dictionaryProperty, ownsInput: false, UncompressedSize, maxMemoryUsage);
        Stream stream = lzma2;
        for (var i = _filters.Length - 1; i >= 0; i--)
        {
            var filter = _filters[i];
            stream = filter.BranchFilter is { } kind
                ? new BranchFilterDecoderStream(stream, kind, filter.Parameter, leaveOpen: false)
                : new DeltaDecoderStream(stream, (int)filter.Parameter, leaveOpen: false);
        }

        return stream;
    }

    /// <param name="BranchFilter">The BCJ filter, or <see langword="null"/> for the delta filter.</param>
    /// <param name="Parameter">The start offset of the BCJ filter, or the distance of the delta filter.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Filter(BranchFilterKind? BranchFilter, uint Parameter);
}
