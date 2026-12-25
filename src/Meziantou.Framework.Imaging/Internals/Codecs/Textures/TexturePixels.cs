using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The working samples of one surface of a texture: RGBA of 8 bits, 16 bits, halves or single-precision floats, row by row,
/// in a buffer charged to the allocation scope of the writer, or in the rows of the frame that is encoded, which are only
/// read while the lease of <see cref="AcquireLease"/> is held.
/// </summary>
internal sealed class TexturePixels : IDisposable
{
    private readonly PixelStorage? _storage;
    private PooledBuffer? _buffer;

    private TexturePixels(int width, int height, TexturePrecision precision, PooledBuffer buffer)
    {
        Width = width;
        Height = height;
        Precision = precision;
        _buffer = buffer;
    }

    private TexturePixels(int width, int height, TexturePrecision precision, PixelStorage storage)
    {
        Width = width;
        Height = height;
        Precision = precision;
        _storage = storage;
    }

    public int Width { get; }

    public int Height { get; }

    public TexturePrecision Precision { get; }

    /// <summary>Gets a value indicating whether the samples are in a buffer (<see cref="TryTakeBuffer"/>) rather than in the rows of a frame.</summary>
    public bool OwnsBuffer => _buffer is not null;

    /// <summary>Gets the length of a pixel, in bytes.</summary>
    public int BytesPerPixel => GetBytesPerPixel(Precision);

    private Span<byte> Data => (_buffer ?? throw new ObjectDisposedException(nameof(TexturePixels))).Span;

    public static int GetBytesPerPixel(TexturePrecision precision) => precision switch
    {
        TexturePrecision.Byte => 4,
        TexturePrecision.UInt16 or TexturePrecision.Half => 8,
        _ => 16,
    };

    /// <summary>Gets the pixel format of the working samples.</summary>
    public static PixelFormat GetPixelFormat(TexturePrecision precision) => precision switch
    {
        TexturePrecision.Byte => PixelFormat.Rgba32,
        TexturePrecision.UInt16 => PixelFormat.Rgba64,
        TexturePrecision.Half => PixelFormat.RgbaHalf,
        _ => PixelFormat.RgbaFloat,
    };

    /// <summary>Creates an uninitialized surface.</summary>
    /// <exception cref="ImageResourceLimitException">The surface is larger than a buffer can be, or than the limits allow.</exception>
    public static TexturePixels Create(int width, int height, TexturePrecision precision, AllocationScope scope)
    {
        var length = (long)width * height * GetBytesPerPixel(precision);
        if (length > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        return new TexturePixels(width, height, precision, scope.Rent((int)length, AllocationKind.Temporary, clear: false));
    }

    /// <summary>
    /// Gets the working samples of a frame: its own rows, without a copy, when their format is the one of the working samples
    /// or when they are halves and the working samples floats, otherwise its pixels converted.
    /// </summary>
    /// <param name="frame">The frame, which must stay alive as long as the surface.</param>
    /// <param name="sourceFormat">The pixel format of the frame.</param>
    /// <param name="precision">The working samples of the target.</param>
    /// <param name="scope">The scope charged for the converted samples.</param>
    /// <param name="cancellationToken">Checked between rows.</param>
    /// <returns>The surface, owned by the caller.</returns>
    public static TexturePixels Load(ImageFrame frame, PixelFormat sourceFormat, TexturePrecision precision, AllocationScope scope, CancellationToken cancellationToken)
    {
        var storage = frame.GetStorage();
        if (sourceFormat == PixelFormat.RgbaHalf && precision == TexturePrecision.Float)
        {
            precision = TexturePrecision.Half;
        }

        var destinationFormat = GetPixelFormat(precision);
        if (sourceFormat == destinationFormat)
            return new TexturePixels(storage.Width, storage.Height, precision, storage);

        using var lease = storage.AcquireLease();
        var pixels = Create(lease.Width, lease.Height, precision, scope);
        try
        {
            var plan = PixelConversionPlan.Create(sourceFormat, destinationFormat);
            var sourceRowLength = lease.Width * PixelFormats.GetBytesPerPixel(sourceFormat);
            for (var y = 0; y < lease.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                plan.ConvertRow(lease.GetRowBytes(y)[..sourceRowLength], pixels.GetRow(y));
            }

            return pixels;
        }
        catch
        {
            pixels.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Acquires the lease of the rows of the frame, to hold while they are read. It is inert for a surface that has a buffer
    /// of its own.
    /// </summary>
    public PixelLease AcquireLease() => _storage is null ? default : _storage.AcquireLease();

    /// <summary>
    /// Takes the buffer of the samples, row by row, which the caller disposes; the surface is disposed. A surface of the rows
    /// of a frame has no buffer.
    /// </summary>
    /// <returns><see langword="false"/> when the surface has no buffer.</returns>
    public bool TryTakeBuffer([NotNullWhen(true)] out PooledBuffer? buffer)
    {
        buffer = _buffer;
        _buffer = null;
        return buffer is not null;
    }

    /// <summary>
    /// Converts a sample to the bits of a half: a not-a-number keeps the top bits of its payload and its signaling bit,
    /// which the conversion of <see cref="Half"/> quiets, so that the halves widened by <see cref="ToSingle"/> are stored
    /// back unchanged.
    /// </summary>
    public static ushort ToHalfBits(float value)
    {
        if (!float.IsNaN(value))
            return BitConverter.HalfToUInt16Bits((Half)value);

        var bits = BitConverter.SingleToUInt32Bits(value);
        var payload = (bits >> 13) & 0x3FF;
        return (ushort)(((bits >> 16) & 0x8000) | 0x7C00 | (payload == 0 ? 0x200 : payload));
    }

    /// <summary>Widens the bits of a half to a float: a not-a-number keeps its payload and its signaling bit, which the conversion of <see cref="Half"/> quiets.</summary>
    public static float ToSingle(ushort half)
    {
        if ((half & 0x7FFF) <= 0x7C00)
            return (float)BitConverter.UInt16BitsToHalf(half);

        return BitConverter.UInt32BitsToSingle(((half & 0x8000u) << 16) | 0x7F800000 | ((half & 0x3FFu) << 13));
    }

    /// <summary>Gets the bytes of a row.</summary>
    public Span<byte> GetRow(int y) => _storage is not null ? _storage.GetRowSpanCore(y)[..(Width * BytesPerPixel)] : Data.Slice(y * Width * BytesPerPixel, Width * BytesPerPixel);

    /// <summary>Reads a pixel as four floats: integer samples as fractions of their maximum.</summary>
    public void GetPixel(int x, int y, Span<float> rgba)
    {
        var row = GetRow(y);
        switch (Precision)
        {
            case TexturePrecision.Byte:
                for (var c = 0; c < 4; c++)
                {
                    rgba[c] = row[(x * 4) + c] / 255f;
                }

                break;

            case TexturePrecision.UInt16:
                var words = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                for (var c = 0; c < 4; c++)
                {
                    rgba[c] = words[(x * 4) + c] / 65535f;
                }

                break;

            case TexturePrecision.Half:
                var halves = unsafe(MemoryMarshal.Cast<byte, ushort>(row));
                for (var c = 0; c < 4; c++)
                {
                    rgba[c] = ToSingle(halves[(x * 4) + c]);
                }

                break;

            default:
                var floats = unsafe(MemoryMarshal.Cast<byte, float>(row));
                floats.Slice(x * 4, 4).CopyTo(rgba);
                break;
        }
    }

    /// <summary>Gets the 8-bit samples of a row (<see cref="TexturePrecision.Byte"/>).</summary>
    public Span<byte> GetBytes(int y) => GetRow(y);

    /// <summary>Gets the 16-bit samples of a row (<see cref="TexturePrecision.UInt16"/>), or the bits of its halves (<see cref="TexturePrecision.Half"/>).</summary>
    public Span<ushort> GetWords(int y)
    {
        var words = unsafe(MemoryMarshal.Cast<byte, ushort>(GetRow(y)));
        return words;
    }

    /// <summary>Gets the float samples of a row (<see cref="TexturePrecision.Float"/>).</summary>
    public Span<float> GetFloats(int y)
    {
        var floats = unsafe(MemoryMarshal.Cast<byte, float>(GetRow(y)));
        return floats;
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}
