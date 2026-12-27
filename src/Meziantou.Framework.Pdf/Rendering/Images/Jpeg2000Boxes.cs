using System.Buffers.Binary;

namespace Meziantou.Framework.Pdf.Rendering.Images;

/// <summary>Reads the boxes of a JP2 file (ISO/IEC 15444-1, annex I).</summary>
internal static class Jpeg2000Boxes
{
    private const uint ContiguousCodestream = 0x6A703263;

    /// <summary>Gets the codestream of a JP2 file, whose samples have neither the palette nor the color space of the file; <see langword="null"/> when the data has no box of a codestream.</summary>
    public static byte[]? GetCodestream(ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(data);
            var type = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            var header = 8;
            if (length == 1)
            {
                // The length is after the type, on 64 bits
                if (data.Length < 16)
                    return null;

                length = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(data[8..]), long.MaxValue);
                header = 16;
            }
            else if (length == 0)
            {
                // The last box goes to the end of the file
                length = data.Length;
            }

            if (length < header)
                return null;

            // A truncated file: the codestream is what is left of it
            var end = (int)Math.Min(length, data.Length);
            if (type == ContiguousCodestream)
                return data[header..end].ToArray();

            data = data[end..];
        }

        return null;
    }
}
