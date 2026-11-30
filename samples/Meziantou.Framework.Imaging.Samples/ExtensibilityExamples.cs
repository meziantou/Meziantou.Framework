using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Samples;

/// <summary>Examples of the documentation site (custom formats, custom operations, wrapped memory, buffer pool), run by DocumentationExampleTests.</summary>
internal static class ExtensibilityExamples
{
    /// <summary>Loads, edits and saves a format the library does not know through its usual entry points.</summary>
    #region Imaging_RegisterCustomCodec
    public static void ConvertFarbfeldToPng(string farbfeldPath, string pngPath, string copyPath)
    {
        // Every operation that receives this configuration reads farbfeld files, detected from their first bytes
        var configuration = new ImageConfiguration { Codecs = [new FarbfeldCodec()] };

        var info = Image.Identify(farbfeldPath, new ImageIdentifyOptions { Configuration = configuration });
        Console.WriteLine($"{info.FormatInfo.Name}: {info.Width}x{info.Height}"); // farbfeld: 64x48

        using var image = Image.Load(farbfeldPath, new ImageDecodeOptions { Configuration = configuration });
        image.Save(pngPath);

        // The image keeps its configuration: the ".ff" extension selects the encoder of the codec
        image.Save(copyPath);
    }
    #endregion

    // The codec and the encoder of farbfeld (https://tools.suckless.org/farbfeld/)
    #region Imaging_CustomCodec
    /// <summary>Reads farbfeld files: "farbfeld", the width and the height (32-bit big-endian), then 16-bit big-endian RGBA samples.</summary>
    public sealed class FarbfeldCodec() : CustomImageCodec(Format)
    {
        public static readonly ImageFormatInfo Format = new("farbfeld", ["image/x-farbfeld"], [".ff"]);

        public override bool IsMatch(ReadOnlySpan<byte> prefix) => prefix.StartsWith("farbfeld"u8);

        // Reads the header only; without this override, Identify decodes the whole file
        public override ImageInfo Identify(ReadOnlySpan<byte> data, CustomImageDecodeContext context)
        {
            var (width, height) = ReadHeader(data);
            return CreateImageInfo(width, height, PixelFormat.Rgba64);
        }

        public override Image Decode(ReadOnlySpan<byte> data, CustomImageDecodeContext context)
        {
            var (width, height) = ReadHeader(data);
            if (data.Length - 16 < (long)width * height * 8)
                throw new InvalidImageContentException("The farbfeld pixels are truncated.", ImageFormat.Custom);

            // The context applies the resource limits and charges the pixels to the load. A typed load
            // (Image.Load<Rgba32>) converts the returned image
            var image = context.CreateImage<Rgba64>(width, height);
            image.Frames[0].ProcessPixelRows(data[16..], static (pixels, samples) =>
            {
                for (var y = 0; y < pixels.Height; y++)
                {
                    var row = pixels.GetRowSpan(y);
                    var line = samples.Slice(y * row.Length * 8, row.Length * 8);
                    for (var x = 0; x < row.Length; x++)
                    {
                        var sample = line.Slice(x * 8, 8);
                        row[x] = new Rgba64(
                            BinaryPrimitives.ReadUInt16BigEndian(sample),
                            BinaryPrimitives.ReadUInt16BigEndian(sample[2..]),
                            BinaryPrimitives.ReadUInt16BigEndian(sample[4..]),
                            BinaryPrimitives.ReadUInt16BigEndian(sample[6..]));
                    }
                }
            });

            return image;
        }

        // Save(path) uses this encoder for the ".ff" extension
        public override CustomImageEncoder CreateEncoder() => new FarbfeldEncoder();

        private static (int Width, int Height) ReadHeader(ReadOnlySpan<byte> data)
        {
            if (data.Length < 16)
                throw new InvalidImageContentException("The farbfeld header is truncated.", ImageFormat.Custom);

            var width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
            var height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
            if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
                throw new InvalidImageContentException("The farbfeld size is not valid.", ImageFormat.Custom);

            return ((int)width, (int)height);
        }
    }

    /// <summary>Writes farbfeld files. The format stores one still image, without metadata.</summary>
    public sealed class FarbfeldEncoder() : CustomImageEncoder(FarbfeldCodec.Format)
    {
        public override void Encode(Image image, Stream destination)
        {
            // Like the built-in encoders, never drop what the format cannot store without being told to
            if (image.IsAnimated)
                throw new UnsupportedImageFeatureException("A farbfeld file stores one still image.", ImageFormat.Custom, "Animation");

            if (image.Metadata.IccProfile is not null && MetadataHandling == MetadataHandling.Strict)
                throw new UnsupportedImageFeatureException("A farbfeld file cannot store a color profile.", ImageFormat.Custom, "ICC profile");

            Span<byte> header = stackalloc byte[16];
            "farbfeld"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)image.Width);
            BinaryPrimitives.WriteUInt32BigEndian(header[12..], (uint)image.Height);
            destination.Write(header);

            using var samples = image.CloneAs<Rgba64>();
            var line = new byte[image.Width * 8];
            samples.Frames[0].ProcessPixelRows(pixels =>
            {
                for (var y = 0; y < pixels.Height; y++)
                {
                    var row = pixels.GetRowSpan(y);
                    for (var x = 0; x < row.Length; x++)
                    {
                        var sample = line.AsSpan(x * 8, 8);
                        BinaryPrimitives.WriteUInt16BigEndian(sample, row[x].R);
                        BinaryPrimitives.WriteUInt16BigEndian(sample[2..], row[x].G);
                        BinaryPrimitives.WriteUInt16BigEndian(sample[4..], row[x].B);
                        BinaryPrimitives.WriteUInt16BigEndian(sample[6..], row[x].A);
                    }

                    destination.Write(line);
                }
            });
        }
    }
    #endregion

    /// <summary>A custom per-pixel filter that works on every pixel format.</summary>
    #region Imaging_RowOperation
    public static void Solarize(Image image)
    {
        // Rgba64 rows: the rows of any integer pixel format are converted to them without loss, and back after the call
        image.ApplyRowOperation<Rgba64, SolarizeFilter>(new SolarizeFilter(threshold: 32768));
    }

    /// <summary>Inverts the samples above a threshold. A struct: the processing loop is compiled for it.</summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly struct SolarizeFilter(ushort threshold) : IPixelRowOperation<Rgba64>
    {
        // Called by several threads at once when MaxDegreeOfParallelism > 1: it only reads its fields
        public void Invoke(int y, Span<Rgba64> row)
        {
            foreach (ref var pixel in row)
            {
                pixel = new Rgba64(Solarize(pixel.R), Solarize(pixel.G), Solarize(pixel.B), pixel.A);
            }
        }

        private ushort Solarize(ushort sample) => sample > threshold ? (ushort)(ushort.MaxValue - sample) : sample;
    }
    #endregion

    /// <summary>A custom filter that reads the neighbors of each pixel.</summary>
    #region Imaging_NeighborhoodOperation
    public static void Emboss(Image image)
    {
        // RgbaFloat rows hold the samples of every pixel format; results outside [0, 1] are clipped when they are stored
        image.ApplyNeighborhoodOperation<RgbaFloat, EmbossFilter>(default);
    }

    public readonly struct EmbossFilter : IPixelNeighborhoodOperation<RgbaFloat>
    {
        public void Invoke(int y, PixelRowSource<RgbaFloat> source, Span<RgbaFloat> destination)
        {
            // The source holds the pixels before the operation, even those of the rows already written
            var above = source.GetRowClamped(y - 1);
            var below = source.GetRowClamped(y + 1);
            for (var x = 0; x < destination.Length; x++)
            {
                var left = above[Math.Max(x - 1, 0)];
                var right = below[Math.Min(x + 1, destination.Length - 1)];
                destination[x] = new RgbaFloat(
                    0.5f + right.R - left.R,
                    0.5f + right.G - left.G,
                    0.5f + right.B - left.B,
                    source.GetRow(y)[x].A);
            }
        }
    }
    #endregion

    /// <summary>A custom processor that changes the size of every frame.</summary>
    #region Imaging_Processor
    public static void UpscalePixelArt(Image image, int factor)
    {
        // Every frame and the poster are computed before they replace the old ones: a failure leaves the image unchanged
        image.ApplyProcessor<Rgba64, PixelArtUpscaler>(new PixelArtUpscaler(factor));
    }

    /// <summary>Repeats every pixel in a square of factor x factor pixels.</summary>
    public readonly struct PixelArtUpscaler(int factor) : IImageProcessor<Rgba64>
    {
        // Called once, before anything is allocated: the canvas limits apply to the result
        public Size GetOutputSize(Size size) => new(checked(size.Width * factor), checked(size.Height * factor));

        public void Process(int frameIndex, PixelRowSource<Rgba64> source, PixelAccessor<Rgba64> destination, CancellationToken cancellationToken)
        {
            for (var y = 0; y < destination.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceRow = source.GetRow(y / factor);
                var row = destination.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = sourceRow[x / factor];
                }
            }
        }

        // The hotspot of a cursor stays on the top-left pixel of its square
        public bool TryMapPoint(Point source, Size sourceSize, Size destinationSize, out Point destination)
        {
            destination = new Point(source.X * factor, source.Y * factor);
            return true;
        }
    }
    #endregion

    /// <summary>Processes a buffer owned by another component without copying it.</summary>
    #region Imaging_WrapMemory
    public static void BlurCameraFrame(byte[] bgraPixels, int width, int height, int stride)
    {
        // The image reads and writes the array: the blur changes the pixels of the caller in place
        using var image = Image.WrapMemory<Bgra32>(bgraPixels, width, height, stride);
        image.GaussianBlur(1.5);
    }
    #endregion

    /// <summary>Processes native memory and frees it when the image no longer uses it.</summary>
    #region Imaging_WrapNativeMemory
    public static void GrayscaleNativeBuffer(int width, int height)
    {
        nuint length = (nuint)(width * height * 4);
        unsafe
        {
            var pixels = NativeMemory.AllocZeroed(length);

            // The release callback frees the memory once the image no longer uses it: when it is disposed, or when an
            // operation that changes the size moves the frame to memory of the library
            using var image = Image.WrapMemory<Rgba32>(pixels, width, height, release: () => NativeMemory.Free(pixels));
            image.Grayscale();
        }
    }

    public static void ProcessRentedBuffer(int width, int height)
    {
        // The owner of pooled memory is disposed once the image no longer uses it
        var owner = MemoryPool<byte>.Shared.Rent(width * height * 3);
        using var image = Image.WrapMemory<Rgb24>(owner.Memory, width, height, release: owner.Dispose);
        image.Flip(FlipMode.Horizontal);
    }
    #endregion

    /// <summary>Limits the memory the library keeps between operations.</summary>
    #region Imaging_BufferPool
    public static void ConfigureForSmallContainer()
    {
        // At startup: keep at most 4 MiB of returned buffers for reuse (0 disables retention)
        ImageBufferPool.MaxRetainedBytes = 4 * 1024 * 1024;
    }
    #endregion

    /// <summary>Lets the library reuse the buffers of large images.</summary>
    #region Imaging_BufferPoolLargeImages
    public static void ConfigureForLargeImages()
    {
        // At startup: keep up to 128 MiB of returned buffers for reuse
        ImageBufferPool.MaxRetainedBytes = 128L * 1024 * 1024;
    }
    #endregion

    /// <summary>Exchanges pixels with an API that stores them in a layout of its own.</summary>
    #region Imaging_CustomPixel
    public static Yuv8[] ToYuv(string path)
    {
        // The pixels of any image are converted to Rgb24, the storage format of Yuv8, then to Yuv8
        using var image = Image.Load(path);
        var pixels = new Yuv8[image.Width * image.Height];
        image.Frames[0].CopyCustomPixelDataTo<Yuv8>(pixels, options: new PixelConversionOptions { BackgroundColor = new Rgba64(65535, 65535, 65535) });

        // An image is made from Yuv8 pixels, and its frames are edited as Yuv8 pixels, row by row
        using var copy = Image.ImportCustomPixelData<Yuv8>(pixels, image.Width, image.Height);
        copy.Frames[0].ProcessCustomPixelRows<Yuv8>(static (row, y) =>
        {
            foreach (ref var pixel in row)
            {
                pixel = pixel with { U = 128, V = 128 };
            }
        });

        return pixels;
    }

    /// <summary>A full-range BT.601 Y'CbCr pixel, converted from and to the 8-bit RGB of the library.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Yuv8(byte Y, byte U, byte V) : ICustomPixel<Yuv8>
    {
        public static PixelFormat StorageFormat => PixelFormat.Rgb24;

        public static void FromStorage(ReadOnlySpan<byte> source, Span<Yuv8> destination)
        {
            for (var i = 0; i < destination.Length; i++)
            {
                double r = source[3 * i], g = source[(3 * i) + 1], b = source[(3 * i) + 2];
                var y = (0.299 * r) + (0.587 * g) + (0.114 * b);
                destination[i] = new(Clamp(y), Clamp(128 + ((b - y) * 0.564)), Clamp(128 + ((r - y) * 0.713)));
            }
        }

        public static void ToStorage(ReadOnlySpan<Yuv8> source, Span<byte> destination)
        {
            for (var i = 0; i < source.Length; i++)
            {
                var (y, u, v) = (source[i].Y, source[i].U - 128.0, source[i].V - 128.0);
                destination[3 * i] = Clamp(y + (1.402 * v));
                destination[(3 * i) + 1] = Clamp(y - (0.344136 * u) - (0.714136 * v));
                destination[(3 * i) + 2] = Clamp(y + (1.772 * u));
            }
        }

        private static byte Clamp(double value) => (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    }
    #endregion

    /// <summary>Takes the memory of the images of a configuration from an allocator of the application.</summary>
    #region Imaging_BufferAllocator
    public static long ResizeWithPinnedMemory(string inputPath, string outputPath)
    {
        // Every buffer of the images and the operations of this configuration comes from the allocator; the resource
        // limits are charged before it is asked for an array
        var allocator = new PinnedBufferAllocator();
        var configuration = new ImageConfiguration { BufferAllocator = allocator };
        using (var image = Image.Load(inputPath, new ImageDecodeOptions { Configuration = configuration }))
        {
            image.Resize(new ResizeOptions(64, 64));
            image.Save(outputPath);
        }

        // Every array was returned when the image was disposed
        return allocator.LiveBytes; // 0
    }

    /// <summary>Gives pinned arrays (native code can read them without pinning them) and counts the bytes in use.</summary>
    public sealed class PinnedBufferAllocator : ImageBufferAllocator
    {
        private long _liveBytes;

        public long LiveBytes => Interlocked.Read(ref _liveBytes);

        public override byte[] Rent(int length)
        {
            Interlocked.Add(ref _liveBytes, length);
            return GC.AllocateArray<byte>(length, pinned: true);
        }

        public override void Return(byte[] buffer) => Interlocked.Add(ref _liveBytes, -buffer.Length);
    }
    #endregion
}
