using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Small JPEG XL files written by the reference tools (libjxl 0.12.0, the version pinned by Meziantou.Prebuilt 3.3.0), with
/// the command that produced each of them. Their content is described by <c>jxlinfo</c> and by the input given to the
/// tool: the tests never derive an expectation from the library.
/// </summary>
internal static class JpegXlTestFiles
{
    /// <summary>The XMP packet of the files that have one (38 bytes).</summary>
    public static ReadOnlySpan<byte> XmpPacket => "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>\n"u8;

    /// <summary>
    /// A bare codestream: 5x3, 8-bit RGB, lossless Modular. <c>cjxl rgb.ppm rgb.jxl -d 0 --num_threads=0</c>, where sample
    /// <c>i</c> of the PPM file (row by row, R then G then B) is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] Rgb => Convert.FromBase64String("/woQUBBQXAgIAAEAHAFLGJOOg4OkuC58v7k/iInS8vaO449OCZkXiAeAwGdWfv3KAgKO8+CkgN2m7TZNQMBxwkkBkYqUgIBz3D+PC4zWW7n63WqpAw==");

    /// <summary>
    /// A container with one <c>jxlc</c> box: 5x3, 8-bit RGB with alpha, lossless. <c>cjxl rgba.pam rgba.jxl -d 0
    /// --container=1 --num_threads=0</c>, where sample <c>i</c> of the PAM file (R, G, B, A) is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] RgbaContainer => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAABpanhsY/8KEFCwoLgQCAAQAEwBSxiTjoODGUiUloAbywOt8wAABGV4rQvIA1C/5wd6Dt41+F3PD/Q0hCGiRFn9cPUwohjCEFGiEGX14d" +
        "WHDWGI1YdXHyYKUaKGMMQQIG7UIBQ3KQA=");

    /// <summary>
    /// A container with a level box (<c>jxll</c>) and one <c>jxlc</c> box: 5x3, 16-bit grayscale, lossless.
    /// <c>cjxl gray16.pgm gray16.jxl -d 0 --num_threads=0</c>, where sample <c>i</c> is <c>(i * 3701 + 11) mod 65536</c>.
    /// </summary>
    public static byte[] Gray16Container => Convert.FromBase64String("AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAAA9anhsY/8KEFD8AMWFCAABAJwASxiLFQESHhh0Y/xg0l1TiE4Z6vw6ukH4S7AZ0ojOLurcrOFrNhYH");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: a 4x4 animation at 10 ticks per second that repeats forever, of
    /// three coded frames. The first one (3 ticks) fills the image with 100; the second one has no duration: it is a layer
    /// that adds 20 to the 2x2 samples at (0, 0); the third one (5 ticks) replaces the 2x2 samples at (2, 2) with 200.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 4  Height 4  Bitdepth 8  Animation  AnimationFPS 10 1  Duration 3  NotLast  - Set 100
    /// Width 2  Height 2  FramePos 0 0  BlendMode kAdd  Duration 0  NotLast  - Set 20
    /// FramePos 2 2  BlendMode kReplace  Duration 5  - Set 200
    /// </code>
    /// </remarks>
    public static byte[] LayeredAnimation => Convert.FromBase64String("/woYEEETAIAJCAYOCAAAHABLOChAIhEMCCYAACCAQCEAABwASygWTIRgAAgmBBAggABZEAAcAEs4KUhCIhg=");

    /// <summary>
    /// A container whose codestream is split in two <c>jxlp</c> boxes around an <c>xml </c> box (<see cref="XmpPacket"/>):
    /// the first part holds the image header only. The image is the one of <see cref="Rgb"/>.
    /// <c>cjxl rgb.ppm meta.jxl -d 0 -x xmp=x.xml --compress_boxes=0 --num_threads=0</c>.
    /// </summary>
    public static byte[] SplitCodestreamWithXmp => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAUanhscAAAAAD/ChBQEFBcCAAAAC54bWwgPHg6eG1wbWV0YSB4bWxuczp4PSJhZG9iZTpuczptZXRhLyIvPgoAAABZanhscIAAAAEIAA" +
        "EAHAFLGJOOg4OkuC58v7k/iInS8vaO449OCZkXiAeAwGdWfv3KAgKO8+CkgN2m7TZNQMBxwkkBkYqUgIBz3D+PC4zWW7n63WqpAw==");

    /// <summary>
    /// Like <see cref="SplitCodestreamWithXmp"/> for the image of <see cref="RgbaContainer"/>, the XMP packet being
    /// compressed in a <c>brob</c> box. <c>cjxl rgba.pam rgba-meta.jxl -d 0 -x xmp=x.xml --compress_boxes=1 --num_threads=0</c>.
    /// </summary>
    public static byte[] SplitCodestreamWithCompressedXmp => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAUanhscAAAAAD/ChBQsKC4EAAAADZicm9ieG1sIIsSgDx4OnhtcG1ldGEgeG1sbnM6eD0iYWRvYmU6bnM6bWV0YS8iLz4KAwAAAGVqeG" +
        "xwgAAAAQgAEABMAUsYk46DgxlIlJaAG8sDrfMAAARleK0LyANQv+cHeg7eNfhdzw/0NIQhokRZ/XD1MKIYwhBRohBl9eHVhw1hiNWHVx8mClGihjDEECBu1CAUNykA");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, 12-bit RGB with alpha, every sample equal to 7, and the
    /// orientation 6 (rotated 90 degrees clockwise for display).
    /// <c>Width 3  Height 2  Bitdepth 12  Orientation 6  Alpha  - Set 7</c>.
    /// </summary>
    public static byte[] Oriented12Bit => Convert.FromBase64String("/woIQAsKBCYIGBAAGABLKBRIIxg=");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the color space of Adobe RGB (1998): custom primaries, the D65 white
    /// point and a power function. <c>cjxl rgb.ppm adobe.jxl -d 0 -x "color_space=RGB_D65_0.64;0.33;0.21;0.71;0.15;0.06_Rel_g0.4547" --num_threads=0</c>.
    /// </summary>
    public static byte[] CustomPrimariesAndGamma => Convert.FromBase64String(
        "/woQUBCQIADiBCIhQNEsuGoBPkmAqRM3rCgCCAABABwBSxiTjoODpLgufL+5P4iJ0vL2juOPTgmZF4gHgMBnVn79ygICjvPgpIDdpu02TUDAccJJAZGKlICAc9w/jwuM1lu5+t1qqQM=");

    /// <summary>
    /// 5x3, 8-bit grayscale, lossless, with a custom white point (x = 0.34, y = 0.35), a power function of exponent 0.5 and
    /// the perceptual rendering intent. <c>cjxl gray.pgm gamma-gray.jxl -d 0 -x "color_space=Gra_0.34;0.35_Per_g0.5" --num_threads=0</c>,
    /// where sample <c>i</c> of the PGM file is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] GrayCustomWhitePointAndGamma => Convert.FromBase64String("/woQUBAkBASmwFwVaIkJAggAAQCAAEsYixVSXBd0YyG9GJLMJoJwECcihJBl+oTqW10uU28A");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the P3 primaries, the white point E, the transfer function of BT.709 and
    /// the saturation rendering intent (as <c>jxlinfo</c> reports them).
    /// <c>cjxl rgb.ppm e.jxl -d 0 -x "color_space=RGB_0.3333;0.3333_DCI_Sat_709" --num_threads=0</c>.
    /// </summary>
    public static byte[] WhitePointE => Convert.FromBase64String("/woQUBAgmhIICAABABwBSxiTjoODpLgufL+5P4iJ0vL2juOPTgmZF4gHgMBnVn79ygICjvPgpIDdpu02TUDAccJJAZGKlICAc9w/jwuM1lu5+t1qqQM=");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the Rec. 2100 primaries, the white point E and the PQ transfer function
    /// (as <c>jxlinfo</c> reports them). <c>cjxl rgb.ppm pq.jxl -d 0 -x "color_space=RGB_0.3333;0.3333_202_Rel_PeQ" --num_threads=0</c>.
    /// </summary>
    public static byte[] PqWithWhitePointE => Convert.FromBase64String("/woQUAEEiB494nAAAAAACAgAAQAcAUsYk46Dg6S4Lny/uT+IidLy9o7jj04JmReIB4DAZ1Z+/coCAo7z4KSA3abtNk1AwHHCSQGRipSAgHPcP48LjNZbufrdaqkD");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: a 4x4 still image of two coded frames. The first one fills the
    /// image with 100 and is not shown; the second one, of 6x6 samples at (-1, -1), adds 20 to it: <c>djxl</c> gives 120
    /// for every sample.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 4  Height 4  Bitdepth 8  NotLast  - Set 100
    /// Width 6  Height 6  FramePos -1 -1  BlendMode kAdd  - Set 20
    /// </code>
    /// </remarks>
    public static byte[] FrameLargerThanTheImage => Convert.FromBase64String("/woYEAAJCAYCABwASzgoQCIRDAgmAQRggEEFABwASygWTIRgAA==");

    /// <summary>
    /// A container: 2x2, RGB of 32-bit floating-point samples, lossless, in sRGB. <c>cjxl float.pfm float.jxl -d 0 --num_threads=0</c>,
    /// where the PFM file holds, row by row from the top, (0, 0.5, 1), (-0.25, 2.5, 0.001), (100, -3, 0.75) and (1, 1, 1):
    /// <c>djxl</c> returns these numbers.
    /// </summary>
    public static byte[] Float32 => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAABPanhsY/8KCBByAMWFCAABAOQASxiLFcICsHEDAAD4qYn///8CAQC0TdItwi0AAADwCwCAyv8X4T7A8UU9AAAA/0O2izMUAhKOyeIM");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, RGB of half-precision samples (16 bits, 5 of exponent). The
    /// samples are the bits of the numbers: <c>djxl</c> returns 1, 5, 5 on the first row and -1, -1, 2^-24 on the second one.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 3  Height 2  Bitdepth 16  FloatExpBits 5
    /// if y > 0 (if x > 1 - Set 1 - Set 48128) (if x > 0 - Set 17664 - Set 15360)
    /// </code>
    /// </remarks>
    public static byte[] HalfFloat => Convert.FromBase64String("/woIQEaQCAYBAFgAS0iBzJsCQH8qURDwAHhwAAoYAI4EAw==");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, 24-bit RGB; every row holds 1, 8388609 and 16777215 (the
    /// largest sample). <c>Width 3  Height 2  Bitdepth 24  if x > 1 (- Set 16777215) (if x > 0 - Set 8388609 - Set 1)</c>.
    /// </summary>
    public static byte[] Integer24Bit => Convert.FromBase64String("/woIQHxBAggGAQBIAEtI2UCMfIT7//8zcAEAAAgSDA==");

    /// <summary>A bare codestream written by <c>jxl_from_tree</c>: 3x2, 25-bit RGB. <c>Width 3  Height 2  Bitdepth 25  - Set 7</c>.</summary>
    public static byte[] Integer25Bit => Convert.FromBase64String("/woIQIxBAggGAQAYAEsoFEgjGA==");

    /// <summary>
    /// A container: 3x2, 8-bit CMYK with alpha, lossless, without ICC profile. <c>cjxl cmyka.pam cmyka.jxl -d 0 --num_threads=0</c>,
    /// where the PAM file has the tuple types <c>RGB</c>, <c>Black</c> and <c>Alpha</c>; its samples, in the convention of
    /// JPEG XL where 255 is no ink, are (C, M, Y, K, A) = (255, 255, 255, 255, 255), (0, 255, 255, 255, 128),
    /// (255, 0, 255, 255, 255), (255, 255, 0, 255, 0), (255, 255, 255, 0, 255) and (245, 195, 135, 55, 200).
    /// </summary>
    public static byte[] CmykWithAlpha => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAABLanhsY/8KCEBQoACC4kIIAAABAMgASxiLFcIRuDOwugtMADAA8L85pP/BSL6zgU+ytTYo+mGj/zbgEBHRy3Gr9PlEb9WrpgY=");

    /// <summary>
    /// A bare codestream: 8x8 sRGB with 300 extra channels, all 8-bit alpha channels, more than the 256 of level 10. No
    /// reference tool writes it: <c>JpegXlDecoderTests.FramesAreBlendedWithManyExtraChannels</c> assembles it bit by
    /// bit. A red frame (200, 0, 0) is kept as a reference, then a blue frame (0, 0, 200) is blended over it with the second
    /// alpha channel, 64. <c>djxl 0.13.0</c> decodes it to (150, 0, 50) with the first alpha channel, 255.
    /// </summary>
    public static byte[] ManyExtraChannels => Convert.FromBase64String(
        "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");

    /// <summary>Wraps a bare codestream in a container, in <c>jxlp</c> boxes that end at the given offsets of the codestream.</summary>
    /// <param name="codestream">The codestream.</param>
    /// <param name="splits">The offsets where a part ends, in increasing order; a last part holds the rest.</param>
    /// <returns>The container.</returns>
    public static byte[] WrapInParts(ReadOnlySpan<byte> codestream, params int[] splits)
    {
        using var stream = new MemoryStream();
        stream.Write(ContainerStart);
        var start = 0;
        for (var i = 0; i <= splits.Length; i++)
        {
            var end = i < splits.Length ? splits[i] : codestream.Length;
            var index = (uint)i | (i == splits.Length ? 0x80000000 : 0);
            Span<byte> payload = new byte[4 + end - start];
            BinaryPrimitives.WriteUInt32BigEndian(payload, index);
            codestream[start..end].CopyTo(payload[4..]);
            stream.Write(Box("jxlp", payload));
            start = end;
        }

        return stream.ToArray();
    }

    /// <summary>Gets the signature box and the file type box that start every container.</summary>
    public static byte[] ContainerStart => [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A, .. Box("ftyp", "jxl \0\0\0\0jxl "u8)];

    /// <summary>Builds a box: its size, its type and its payload.</summary>
    public static byte[] Box(string type, ReadOnlySpan<byte> payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        System.Text.Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        payload.CopyTo(box.AsSpan(8));
        return box;
    }
}

/// <summary>
/// Codestreams written field by field, for structures that no encoder writes: large trees, long splines, many transforms,
/// frames or coefficient orders in a few bytes. Every value is coded with one prefix code of 256 symbols of 8 bits, whose
/// last symbols are the LZ77 copies that repeat the values already written.
/// </summary>
internal sealed class JpegXlHandwrittenCodestream
{
    private const uint FirstCopySymbol = 224;
    private const uint MinCopyLength = 3;

    private readonly List<byte> _bytes = [];
    private int _bitPosition;

    /// <summary>An image of 8-bit sRGB samples.</summary>
    public static JpegXlHandwrittenCodestream CreateImage(int width, int height, int extraChannelCount = 0)
    {
        var result = new JpegXlHandwrittenCodestream();
        result.WriteBits(0x0AFF, 16);
        result.WriteBits(0, 1);
        result.WriteU32(3, (uint)height - 1, 30);
        result.WriteBits(0, 3);
        result.WriteU32(3, (uint)width - 1, 30);

        // Not the default header: no extra field, 8-bit integers, 16-bit buffers, extra channels of the default type
        result.WriteBits(0b1_00_0_0_0, 6);
        if (extraChannelCount < 2)
        {
            result.WriteBits((uint)extraChannelCount, 2);
        }
        else
        {
            result.WriteU32(3, (uint)extraChannelCount - 1, 12);
        }

        result.WriteOnes(extraChannelCount);

        // Not XYB, sRGB, no extension, the default transform
        result.WriteBits(0b1_00_1_0, 5);
        result.Align();
        return result;
    }

    public byte[] ToArray() => [.. _bytes];

    public void WriteBits(uint value, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (_bitPosition == 0)
            {
                _bytes.Add(0);
            }

            _bytes[^1] |= (byte)(((value >> i) & 1) << _bitPosition);
            _bitPosition = (_bitPosition + 1) & 7;
        }
    }

    public void WriteU32(uint selector, uint value, int bits)
    {
        WriteBits(selector, 2);
        WriteBits(value, bits);
    }

    /// <summary>Writes the header of an entropy-coded stream.</summary>
    public void WriteCode()
    {
        // LZ77 with the smallest first symbol and length, whose lengths have no token of their own; one cluster of contexts
        // (the distances of the copies are a context); prefix codes; values below 128 are their symbol
        WriteBits(1, 1);
        WriteBits(0, 8);
        WriteBits(0b001, 3);
        WriteBits(1, 1);
        WriteBits(7, 4 + 3 + 3);

        // 256 symbols, whose code lengths are all 8
        WriteBits(1, 1);
        WriteBits(7, 4);
        WriteBits(127, 7);
        WriteBits(0, 2);
        for (var i = 0; i < 18; i++)
        {
            WriteBits(i == 10 ? 1u : 0u, 2);
        }
    }

    public void WriteValue(uint value)
    {
        if (value < 128)
        {
            WriteSymbol(value);
            return;
        }

        var bits = System.Numerics.BitOperations.Log2(value);
        WriteSymbol(128 + (uint)bits - 7);
        WriteBits(value - (1u << bits), bits);
    }

    public void WriteValues(params ReadOnlySpan<uint> values)
    {
        foreach (var value in values)
        {
            WriteValue(value);
        }
    }

    /// <summary>Repeats the values already written.</summary>
    /// <param name="length">The number of values: at least 3.</param>
    /// <param name="distance">The value of the distance: one less than the distance, or, for samples, the index of a special distance (1 for the previous sample).</param>
    public void WriteCopy(uint length, uint distance)
    {
        length -= MinCopyLength;
        if (length == 0)
        {
            WriteSymbol(FirstCopySymbol);
        }
        else
        {
            var bits = System.Numerics.BitOperations.Log2(length);
            WriteSymbol(FirstCopySymbol + (uint)bits + 1);
            WriteBits(length - (1u << bits), bits);
        }

        WriteValue(distance);
    }

    /// <summary>
    /// Writes a complete tree whose decisions compare a property with 0, a property per level from <paramref name="firstProperty"/>,
    /// and whose leaves do not predict the samples, then the header of the stream of the samples.
    /// </summary>
    public void WriteTree(int depth, uint firstProperty = 2)
    {
        WriteCode();
        for (var level = 0; level < depth; level++)
        {
            var property = firstProperty + (uint)level + 1;
            WriteValues(property, 0);
            var rest = 2 * ((1u << level) - 1);
            if (rest == 2)
            {
                WriteValues(property, 0);
            }
            else if (rest != 0)
            {
                WriteCopy(rest, distance: 1);
            }
        }

        WriteValue(0);
        WriteCopy((5 * (1u << depth)) - 1, distance: 0);
        WriteCode();
    }

    /// <summary>
    /// Writes a tree that compares properties with decreasing values one after the other, each decision having a leaf for the
    /// larger values, then the header of the stream of the samples.
    /// </summary>
    public void WriteChain(int length, params ReadOnlySpan<uint> properties)
    {
        WriteCode();
        for (var i = 0; i < length; i++)
        {
            if (i > 0)
            {
                WriteLeaf();
            }

            // The value -20 (i + 1), as a packed signed integer
            WriteValues(properties[i % properties.Length] + 1, (40 * ((uint)i + 1)) - 1);
        }

        WriteLeaf();
        WriteLeaf();
        WriteCode();

        void WriteLeaf()
        {
            WriteValue(0);
            WriteCopy(4, distance: 0);
        }
    }

    /// <summary>Writes the start of a Modular frame of one section: the default LF dequantization, and no global tree.</summary>
    public void BeginModularSection()
    {
        WriteBits(1, 1);
        WriteBits(0, 1);
        WriteBits(0, 1);
        WriteBits(1, 1);
    }

    /// <summary>Writes a stream of samples of the same value.</summary>
    public void WriteSamples(uint packedValue, long count)
    {
        WriteValue(packedValue);
        if (count > MinCopyLength)
        {
            WriteCopy((uint)count - 1, distance: 1);
            return;
        }

        for (var i = 1; i < count; i++)
        {
            WriteValue(packedValue);
        }
    }

    /// <summary>Writes a Modular frame of groups of 1024 samples a side, of one section, that replaces the image or is added to a part of it.</summary>
    /// <param name="section">The section.</param>
    /// <param name="isLast">Whether the frame is the last one: the others are not shown.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="flags">The flags of the frame.</param>
    /// <param name="sampleAdded">The position, below 128, of the only sample of a frame that is added to the image; <see langword="null"/> for a frame that replaces it.</param>
    public void WriteFrame(JpegXlHandwrittenCodestream section, bool isLast, int extraChannelCount = 0, ulong flags = 0, (uint X, uint Y)? sampleAdded = null)
    {
        Align();
        WriteBits(0b1_00_0, 4);
        if (flags == 0)
        {
            WriteBits(0, 2);
        }
        else
        {
            WriteU32(1, (uint)flags - 1, 4);
        }

        // Not YCbCr, no upsampling, groups of 1024 samples, one pass
        WriteBits(0, 1);
        WriteBits(0, 2);
        WriteZeros(2 * extraChannelCount);
        WriteBits(3, 2);
        WriteBits(0, 2);
        if (sampleAdded is { } position)
        {
            WriteBits(1, 1);
            WriteU32(0, 2 * position.X, 8);
            WriteU32(0, 2 * position.Y, 8);
            WriteU32(0, 1, 8);
            WriteU32(0, 1, 8);
            WriteBits(1, 2);
            WriteBits(0, 2);
        }
        else
        {
            WriteBits(0, 1);
            WriteBits(0, 2);
        }

        WriteZeros(2 * extraChannelCount);
        WriteBits(isLast ? 1u : 0u, 1);
        if (!isLast)
        {
            // Saved in the slot 0, after its color transform
            WriteBits(0, 2);
            if (sampleAdded is null)
            {
                WriteBits(0, 1);
            }
        }

        // No name, no restoration filter, no extension, then the table of contents
        WriteBits(0, 2);
        WriteBits(0, 1 + 1 + 2 + 2);
        WriteBits(0, 2);
        WriteBits(0, 1);
        Align();
        WriteSize(section);
        Align();
        Append(section);
    }

    public void WriteSize(JpegXlHandwrittenCodestream section)
    {
        var size = (uint)section._bytes.Count;
        if (size < 1024)
        {
            WriteU32(0, size, 10);
        }
        else
        {
            WriteU32(1, size - 1024, 14);
        }
    }

    public void Append(JpegXlHandwrittenCodestream section)
    {
        Align();
        _bytes.AddRange(section._bytes);
    }

    public void Align() => _bitPosition = 0;

    private void WriteSymbol(uint symbol)
    {
        // The codes of a prefix code are stored from their most significant bit
        for (var i = 7; i >= 0; i--)
        {
            WriteBits((symbol >> i) & 1, 1);
        }
    }

    private void WriteOnes(int count)
    {
        for (var i = 0; i < count; i++)
        {
            WriteBits(1, 1);
        }
    }

    private void WriteZeros(int count)
    {
        for (var i = 0; i < count; i++)
        {
            WriteBits(0, 1);
        }
    }
}
