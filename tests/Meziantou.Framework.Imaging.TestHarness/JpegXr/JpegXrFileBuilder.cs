using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.TestHarness.JpegXr;

/// <summary>
/// Assembles the container of a JPEG XR file (ITU-T T.832 annex A): the header, one image file directory, the values of its
/// entries, then the codestreams. It never uses the library under test, and writes what it is told to.
/// </summary>
public sealed class JpegXrFileBuilder
{
    private readonly SortedDictionary<ushort, (ushort Type, uint Count, byte[] Value)> _entries = [];
    private readonly HashSet<ushort> _removed = [];

    /// <summary>Creates a file.</summary>
    /// <param name="pixelFormat">The last byte of the GUID of the pixel format, which starts with <c>6fddc324-4e03-4bfe-b185-3d77768dc9</c>.</param>
    /// <param name="image">The codestream.</param>
    public JpegXrFileBuilder(byte pixelFormat, byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        Image = image;
        SetPixelFormat(new Guid("6fddc324-4e03-4bfe-b185-3d77768dc900"), pixelFormat);
    }

    public byte Version { get; set; } = 1;

    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "The tests edit the bytes in place to break a field.")]
    public byte[] Image { get; set; }

    /// <summary>Gets or sets the codestream of a separate alpha channel.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "The tests edit the bytes in place to break a field.")]
    public byte[]? Alpha { get; set; }

    /// <summary>Gets or sets the value of IMAGE_BYTE_COUNT; <see langword="null"/> writes the length of the codestream.</summary>
    public uint? ImageByteCount { get; set; }

    public JpegXrFileBuilder SetPixelFormat(Guid format, byte? last = null)
    {
        var bytes = format.ToByteArray();
        if (last is { } value)
        {
            bytes[15] = value;
        }

        return Set(0xBC01, 1, 16, bytes);
    }

    public JpegXrFileBuilder Set(ushort tag, ushort type, uint count, byte[] value)
    {
        _entries[tag] = (type, count, value);
        return this;
    }

    public JpegXrFileBuilder SetUInt32(ushort tag, uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return Set(tag, 4, 1, bytes);
    }

    public JpegXrFileBuilder SetSingle(ushort tag, float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return Set(tag, 11, 1, bytes);
    }

    public JpegXrFileBuilder Remove(ushort tag)
    {
        _ = _removed.Add(tag);
        return this;
    }

    public byte[] Build()
    {
        // The offsets are computed twice: the first time with zeros, to get the length of the directory
        var file = Write(0, 0);
        var imageOffset = (uint)file.Length;
        var result = Write(imageOffset, imageOffset + (uint)Image.Length);
        return [.. result, .. Image, .. Alpha ?? []];
    }

    private byte[] Write(uint imageOffset, uint alphaOffset)
    {
        SetUInt32(0xBCC0, imageOffset);
        SetUInt32(0xBCC1, ImageByteCount ?? (uint)Image.Length);
        if (Alpha is not null)
        {
            SetUInt32(0xBCC2, alphaOffset);
            SetUInt32(0xBCC3, (uint)Alpha.Length);
        }

        var entries = _entries.Where(entry => !_removed.Contains(entry.Key)).ToArray();
        var directory = new byte[2 + (entries.Length * 12) + 4];
        var values = new List<byte>();
        BinaryPrimitives.WriteUInt16LittleEndian(directory, (ushort)entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var (tag, (type, count, value)) = entries[i];
            var entry = directory.AsSpan(2 + (i * 12), 12);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], count);
            if (value.Length <= 4)
            {
                value.CopyTo(entry[8..]);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)(8 + directory.Length + values.Count));
                values.AddRange(value);
                if ((value.Length & 1) != 0)
                {
                    values.Add(0);
                }
            }
        }

        return [(byte)'I', (byte)'I', 0xBC, Version, 8, 0, 0, 0, .. directory, .. values];
    }
}
