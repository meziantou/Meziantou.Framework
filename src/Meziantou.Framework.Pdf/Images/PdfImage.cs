using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// An image that <see cref="PdfContentBuilder.DrawImage"/> draws: an image XObject (ISO 32000-2, 8.9.5). A JPEG file is
/// kept as it is (<c>DCTDecode</c>); another image is stored as samples compressed with <c>FlateDecode</c>, or as JPEG
/// data with <see cref="FromImageAsJpeg"/>, its alpha channel as a soft mask (11.6.5.3). An ICC profile of the image
/// becomes an <c>ICCBased</c> color space. A bilevel image (<see cref="FromBilevel"/>) is compressed with
/// <c>CCITTFaxDecode</c>, <c>JBIG2Decode</c> or <c>FlateDecode</c>.
/// </summary>
/// <remarks>An image does not belong to a document: each document that uses it gets its own objects. Instances are immutable and thread-safe.</remarks>
public sealed partial class PdfImage
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly PdfName? _filter;
    private readonly PdfDeviceColorSpace _colorSpace;

    // The only color of an indexed image (see FromAlphaMask)
    private Rgb24? _paletteColor;
    private readonly int _bitsPerComponent;
    private readonly bool _invertedCmyk;
    private readonly byte[]? _iccProfile;
    private readonly PdfImage? _softMask;

    // The image data of the PNG file the samples come from (see FromImage)
    private PngImageData? _pngSource;

    internal PdfImage(int width, int height, PdfDeviceColorSpace colorSpace, int bitsPerComponent, ReadOnlyMemory<byte> data, PdfName? filter, byte[]? iccProfile, PdfImage? softMask, bool invertedCmyk = false)
    {
        Width = width;
        Height = height;
        _colorSpace = colorSpace;
        _bitsPerComponent = bitsPerComponent;
        _data = data;
        _filter = filter;
        _iccProfile = iccProfile;
        _softMask = softMask;
        _invertedCmyk = invertedCmyk;
    }

    /// <summary>Gets the width of the image, in samples.</summary>
    public int Width { get; }

    /// <summary>Gets the height of the image, in samples.</summary>
    public int Height { get; }

    /// <summary>Gets a value indicating whether the image has a soft mask (an alpha channel).</summary>
    public bool HasSoftMask => _softMask is not null;

    /// <summary>Creates an image from a JPEG file, kept as it is (<c>DCTDecode</c>).</summary>
    /// <param name="data">The JPEG file: gray, YCbCr or CMYK, 8 bits per sample.</param>
    /// <returns>The image.</returns>
    /// <exception cref="ArgumentException">The data is not a JPEG file the <c>DCTDecode</c> filter supports.</exception>
    public static PdfImage FromJpeg(ReadOnlySpan<byte> data)
    {
        ImageInfo info;
        try
        {
            info = Image.Identify(data);
        }
        catch (ImageException ex)
        {
            throw new ArgumentException("The data is not a valid JPEG file: " + ex.Message, nameof(data), ex);
        }

        if (info.Format != ImageFormat.Jpeg)
            throw new ArgumentException("The data is not a JPEG file", nameof(data));

        if (info.BitsPerComponent != 8)
            throw new ArgumentException("The DCTDecode filter supports JPEG files of 8 bits per sample only", nameof(data));

        var colorSpace = info.ColorModel switch
        {
            ImageColorModel.Grayscale => PdfDeviceColorSpace.Gray,
            ImageColorModel.Cmyk or ImageColorModel.Ycck => PdfDeviceColorSpace.Cmyk,
            _ => PdfDeviceColorSpace.Rgb,
        };

        // Adobe applications write the inks of CMYK JPEG files inverted, and say so in an APP14 segment
        var inverted = colorSpace == PdfDeviceColorSpace.Cmyk && HasAdobeSegment(data);
        return new PdfImage(info.Width, info.Height, colorSpace, 8, data.ToArray(), PdfNames.DCTDecode, GetIccProfile(info.Metadata.IccProfile, colorSpace), softMask: null, inverted);
    }

    /// <summary>Creates an image from the first frame of an image of <c>Meziantou.Framework.Imaging</c>, compressed without loss.</summary>
    /// <param name="image">The image. Its pixels are copied.</param>
    /// <returns>
    /// The image: 8 or 16 bits per component, gray, RGB or CMYK (<c>DeviceCMYK</c> for <see cref="PixelFormat.Cmyk32"/> and
    /// <see cref="PixelFormat.Cmyk64"/>), with a soft mask when the image has transparent pixels. The packed pixel formats
    /// get the precision of their widening: 8 bits for <see cref="PixelFormat.Bgr565"/>, 16 bits for
    /// <see cref="PixelFormat.Rgba1010102"/>. The samples are compressed with <c>FlateDecode</c> and a PNG predictor when
    /// the document is saved with <see cref="PdfSaveOptions.CompressStreams"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The image has floating-point pixels, which PDF samples cannot store: convert it to an integer pixel format first.</exception>
    public static PdfImage FromImage(Image image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var samples = GetSamples(image);
        return new PdfImage(samples.Width, samples.Height, samples.ColorSpace, samples.BitsPerComponent, samples.Data, filter: null, samples.IccProfile, samples.SoftMask);
    }

    /// <summary>
    /// Creates an image from the first frame of an image of <c>Meziantou.Framework.Imaging</c>, as <see cref="FromImage(Image)"/>,
    /// with the file it was decoded from: saving the document is faster when the compressed data of the file can be used.
    /// </summary>
    /// <param name="image">The image. Its pixels are copied.</param>
    /// <param name="source">
    /// The content of the file, which must not change until the last save of the documents that use the image. Only the PNG
    /// files without palette, alpha channel or interlacing are used; any other content is ignored.
    /// </param>
    /// <returns>
    /// The image, whose samples are the ones of <paramref name="image"/>. When the document is saved with
    /// <see cref="PdfSaveOptions.CompressStreams"/>, the compressed data of the file is stored as it is if it decodes to these
    /// samples and is about as small as what the library would write. Otherwise, the samples are compressed.
    /// </returns>
    /// <exception cref="ArgumentException">The image has floating-point pixels, which PDF samples cannot store: convert it to an integer pixel format first.</exception>
    public static PdfImage FromImage(Image image, ReadOnlyMemory<byte> source)
    {
        var result = FromImage(image);
        result._pngSource = result.FindPngSource(source);
        return result;
    }

    private PngImageData? FindPngSource(ReadOnlyMemory<byte> file)
        => _colorSpace == PdfDeviceColorSpace.Cmyk ? null : PngImageData.Find(file, Width, Height, _colorSpace == PdfDeviceColorSpace.Gray ? 1 : 3, _bitsPerComponent);

    /// <summary>
    /// Creates an image of a single color whose pixels only differ by their alpha, such as a shadow or a glow, compressed
    /// without loss.
    /// </summary>
    /// <param name="alpha">The alpha of the pixels, row by row from the top one: 0 is transparent and 255 opaque.</param>
    /// <param name="width">The width of the mask, in pixels.</param>
    /// <param name="height">The height of the mask, in pixels.</param>
    /// <param name="color">The color of the pixels.</param>
    /// <returns>
    /// The image: its color is stored once, in the palette of an image whose soft mask is <paramref name="alpha"/>.
    /// It draws the same pixels as <see cref="FromImage(Image)"/> with an image of this color, with less data. The mask is compressed with
    /// <c>FlateDecode</c> and a PNG predictor when this method is called.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ArgumentException"><paramref name="alpha"/> does not have one byte per pixel.</exception>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Pdf.Tests/PdfDocumentTests.cs" ref:region="PdfImage_FromAlphaMask" ref:dedent="true">
    /// // A black band that fades out to the right: only the alpha of its pixels changes
    /// const int Width = 256;
    /// const int Height = 32;
    /// var alpha = new byte[Width * Height];
    /// for (var i = 0; i &lt; alpha.Length; i++)
    /// {
    ///     alpha[i] = (byte)(255 - (i % Width));
    /// }
    ///
    /// var image = PdfImage.FromAlphaMask(alpha, Width, Height, new Rgb24(0, 0, 0));
    ///
    /// var document = new PdfDocument();
    /// document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(image, 50, 700, Width, Height);
    /// var data = document.ToByteArray();
    /// </code>
    /// </example>
    public static PdfImage FromAlphaMask(ReadOnlySpan<byte> alpha, int width, int height, Rgb24 color)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (alpha.Length != (long)width * height)
            throw new ArgumentException("The mask must have one byte per pixel.", nameof(alpha));

        // The mask is compressed now rather than when the document is saved: the samples of a page of shadows are not kept.
        // The PNG predictors make a gradual mask much smaller, and the level 4 takes less than half of the time of the default
        // one for a few percents of its size
        var options = new ZLibCompressionOptions { CompressionLevel = 4 };
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, options, leaveOpen: true))
        {
            Predictor.EncodePng(alpha, rowLength: width, bytesPerPixel: 1, zlib);
        }

        var predictor = new PdfPngPredictor(Colors: 1, BitsPerComponent: 8, Columns: width);
        var softMask = new PdfImage(width, height, compressed.ToArray(), PdfNames.FlateDecode, predictor.CreateParameters(), bitsPerComponent: 8);

        // Every pixel is the only color of the palette: bytes that are all 0. An image of a single pixel would be enough for the
        // format (the sizes can differ, ISO 32000-2, 11.6.5.2), but some readers then blend the edges of the image with
        // black, and an image of 1 bit per pixel has other edges than its mask. The runs of 128 bytes that RunLengthDecode reads
        // are much faster to compress than the bytes themselves.
        var pixels = new byte[checked((int)(((((long)width * height) + 127) / 128 * 2) + 1))];
        var remaining = (long)width * height;
        for (var i = 0; i < pixels.Length - 1; i += 2)
        {
            pixels[i] = (byte)(257 - Math.Min(remaining, 128));
            remaining -= 128;
        }

        pixels[^1] = 128; // the end of the data
        compressed.SetLength(0);
        using (var zlib = new ZLibStream(compressed, options, leaveOpen: true))
        {
            zlib.Write(pixels);
        }

        return new PdfImage(width, height, PdfDeviceColorSpace.Rgb, 8, compressed.ToArray(), PdfNames.FlateDecode, iccProfile: null, softMask) { _paletteColor = color };
    }

    /// <summary>
    /// Creates an image from the first frame of an image of <c>Meziantou.Framework.Imaging</c>, compressed as JPEG
    /// (<c>DCTDecode</c>): much smaller than the samples <see cref="FromImage(Image)"/> stores for photos, at the cost of the
    /// losses of JPEG.
    /// </summary>
    /// <param name="image">The image. Its pixels are copied.</param>
    /// <param name="encoder">
    /// The settings of the compression (<see cref="JpegEncoder.Quality"/>, <see cref="JpegEncoder.ChromaSubsampling"/>,
    /// <see cref="JpegEncoder.Process"/>...), or <see langword="null"/> for the default settings of <see cref="JpegEncoder"/>.
    /// </param>
    /// <returns>
    /// The image: gray or RGB (YCbCr in the JPEG data), or CMYK for the CMYK pixel formats, 8 bits per component; the
    /// samples of 16 bits are rounded to 8 bits. The transparent pixels give a soft mask compressed without loss, as with
    /// <see cref="FromImage(Image)"/>, and the ICC profile of the image becomes the color space of the image.
    /// </returns>
    /// <exception cref="ArgumentException">The image has floating-point pixels: convert it to an integer pixel format first.</exception>
    public static PdfImage FromImageAsJpeg(Image image, JpegEncoder? encoder = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (PixelFormats.IsCmyk(image.PixelFormat))
        {
            // A CMYK JPEG file (Adobe, inverted samples) with the profile of the image, read back like any JPEG file
            using var inks = image.PixelFormat == PixelFormat.Cmyk64 ? image.CloneAs<Cmyk32>() : null;
            using var cmyk = new MemoryStream();
            (inks ?? image).Save(cmyk, encoder ?? new JpegEncoder());
            return FromJpeg(cmyk.ToArray());
        }

        var samples = GetSamples(image);
        var data = samples.Data;
        if (samples.BitsPerComponent == 16)
        {
            // The samples are big-endian: rounded to the nearest value of 8 bits
            var reduced = new byte[data.Length / 2];
            for (var i = 0; i < reduced.Length; i++)
            {
                var value = (data[2 * i] << 8) | data[(2 * i) + 1];
                reduced[i] = (byte)(((value * 255) + 32767) / 65535);
            }

            data = reduced;
        }

        // An image without metadata: the ICC profile is the color space of the image object
        using var pixels = samples.ColorSpace == PdfDeviceColorSpace.Gray
            ? (Image)Image.ImportPixelBytes<Gray8>(data, samples.Width, samples.Height)
            : Image.ImportPixelBytes<Rgb24>(data, samples.Width, samples.Height);
        using var jpeg = new MemoryStream();
        pixels.Save(jpeg, encoder ?? new JpegEncoder());
        return new PdfImage(samples.Width, samples.Height, samples.ColorSpace, 8, jpeg.ToArray(), PdfNames.DCTDecode, samples.IccProfile, samples.SoftMask);
    }

    /// <summary>Creates an image from an image file: a JPEG file is kept as it is, another format is decoded by <c>Meziantou.Framework.Imaging</c>.</summary>
    /// <param name="data">The content of the file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="ArgumentException">The data is not an image the library can read.</exception>
    public static PdfImage Load(ReadOnlySpan<byte> data)
    {
        if (data.Length >= Image.FormatDetectionPrefixLength && Image.DetectFormat(data[..Image.FormatDetectionPrefixLength]) == ImageFormat.Jpeg)
        {
            try
            {
                return FromJpeg(data);
            }
            catch (ArgumentException)
            {
                // A JPEG file DCTDecode does not support (12 bits per sample): decode it
            }
        }

        try
        {
            using var image = Image.Load(data);
            return FromImage(image);
        }
        catch (ImageException ex)
        {
            throw new ArgumentException("The data is not an image the library can read: " + ex.Message, nameof(data), ex);
        }
    }

    /// <summary>Creates an image from an image file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The image.</returns>
    /// <exception cref="ArgumentException">The file is not an image the library can read.</exception>
    public static PdfImage Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Load(File.ReadAllBytes(path));
    }

    /// <summary>Gets the samples of the first frame of an image, as PDF stores them: gray or RGB, 8 or 16 bits big-endian, and the alpha channel as a soft mask.</summary>
    private static ImageSamples GetSamples(Image image)
    {
        // The formats whose samples are not whole bytes in RGB order are written from their lossless widening
        Image? widened = image.PixelFormat switch
        {
            PixelFormat.Argb32 or PixelFormat.Abgr32 => image.CloneAs<Rgba32>(),
            PixelFormat.Bgr565 => image.CloneAs<Rgb24>(),
            PixelFormat.Rgba1010102 => image.CloneAs<Rgba64>(),
            _ => null,
        };

        if (widened is not null)
        {
            using (widened)
            {
                return GetSamples(widened);
            }
        }

        var frame = image.Frames[0];
        var width = frame.Width;
        var height = frame.Height;
        var pixelFormat = frame.PixelFormat;
        if (PixelFormats.IsFloatingPoint(pixelFormat))
            throw new ArgumentException($"PDF image samples are integers of 8 or 16 bits: convert the {pixelFormat} pixels of the image first (Image.CloneAs<Rgba64> with the PixelConversionOptions that bring them into range).", nameof(image));

        // An alpha mask (A8) has no color: it is black gray samples with its alpha as the soft mask
        var hasColor = PixelFormats.HasColor(pixelFormat);
        var gray = PixelFormats.IsGrayscale(pixelFormat) || !hasColor;

        // CMYK pixels are ink amounts, which are the samples of DeviceCMYK (0 is no ink)
        var cmyk = PixelFormats.IsCmyk(pixelFormat);
        var colorSpace = gray ? PdfDeviceColorSpace.Gray : cmyk ? PdfDeviceColorSpace.Cmyk : PdfDeviceColorSpace.Rgb;
        var bitsPerComponent = PixelFormats.GetBitsPerComponent(pixelFormat);
        var bytesPerSample = bitsPerComponent / 8;
        var colorComponents = gray ? 1 : cmyk ? 4 : 3;
        var storedColorComponents = hasColor ? colorComponents : 0;
        var hasAlpha = PixelFormats.HasAlpha(pixelFormat);
        var components = storedColorComponents + (hasAlpha ? 1 : 0);

        // The pixels are read row by row: a copy of all of them would double the memory of a large image (fuzz regression)
        var samples = new byte[checked(width * height * colorComponents * bytesPerSample)];
        byte[]? alpha = null;
        frame.ProcessPixelBytes(rows =>
        {
            // An opaque image has no soft mask: its alpha is not copied
            if (hasAlpha && !IsOpaque(rows, height, components, bytesPerSample))
            {
                alpha = new byte[width * height * bytesPerSample];
            }

            var rowLength = width * colorComponents * bytesPerSample;
            for (var y = 0; y < height; y++)
            {
                var row = rows.GetRowSpan(y);
                var target = samples.AsSpan(y * rowLength, rowLength);
                var alphaRow = alpha is null ? [] : alpha.AsSpan(y * width * bytesPerSample, width * bytesPerSample);
                switch (pixelFormat)
                {
                    case PixelFormat.Rgba32:
                        CopyRgba32(row, target, alphaRow);
                        break;

                    case PixelFormat.Rgb24 or PixelFormat.Gray8 or PixelFormat.Cmyk32:
                        row[..rowLength].CopyTo(target);
                        break;

                    default:
                        CopyRow(row, target, alphaRow, width, storedColorComponents, components, bytesPerSample, isBgra: pixelFormat == PixelFormat.Bgra32);
                        break;
                }
            }
        });

        var softMask = alpha is not null ? new PdfImage(width, height, PdfDeviceColorSpace.Gray, bitsPerComponent, alpha, filter: null, iccProfile: null, softMask: null) : null;
        return new ImageSamples(width, height, colorSpace, bitsPerComponent, samples, GetIccProfile(image.Metadata.IccProfile, colorSpace), softMask);
    }

    internal PdfReference GetReference(PdfDocument document)
    {
        if (document.SharedResources.TryGetValue(this, out var reference))
            return reference;

        reference = document.Objects.Add(CreateStream(document));
        document.SharedResources[this] = reference;
        return reference;
    }

    /// <summary>Creates the stream of the image XObject, without adding it to the document; its soft mask is added to the document.</summary>
    internal PdfStream CreateStream(PdfDocument document)
    {
        var dictionary = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.XObject,
            [PdfNames.Subtype] = PdfNames.Image,
            [PdfNames.Width] = PdfInteger.Get(Width),
            [PdfNames.Height] = PdfInteger.Get(Height),
            [PdfNames.BitsPerComponent] = PdfInteger.Get(_bitsPerComponent),
        };
        if (IsStencilMask)
        {
            // A stencil mask has no color space: its samples say where to paint (8.9.6.2)
            dictionary[PdfNames.ImageMask] = PdfBoolean.True;
        }
        else
        {
            dictionary[PdfNames.ColorSpace] = GetColorSpace(document);
        }

        if (ExplicitMask is not null)
        {
            dictionary[PdfNames.Mask] = ExplicitMask.GetReference(document);
        }
        if (_invertedCmyk)
        {
            dictionary[PdfNames.Decode] = PdfArray.FromNumbers(1, 0, 1, 0, 1, 0, 1, 0);
        }

        if (_softMask is not null)
        {
            dictionary[PdfNames.SMask] = _softMask.GetReference(document);
        }

        var stream = new PdfStream(dictionary);
        if (_filter is not null)
        {
            dictionary[PdfNames.Filter] = _paletteColor is null ? _filter : new PdfArray(_filter, PdfNames.RunLengthDecode);
            AddDecodeParameters(dictionary);
            stream.SetData(_data, compressible: false);
        }
        else
        {
            // The samples are compressed with the PNG predictors (7.4.4.4), which make them smaller for most images
            stream.SetData(_data, compressible: true);
            stream.PngPredictor = new PdfPngPredictor(_colorSpace switch { PdfDeviceColorSpace.Gray => 1, PdfDeviceColorSpace.Rgb => 3, _ => 4 }, _bitsPerComponent, Width);
            stream.PngSource = _pngSource;
        }

        return stream;
    }

    private PdfObject GetColorSpace(PdfDocument document)
    {
        if (_paletteColor is { } color)
            return new PdfArray(PdfNames.Indexed, PdfNames.DeviceRGB, PdfInteger.Get(0), new PdfString([color.R, color.G, color.B], isHexadecimal: true));

        var deviceName = _colorSpace switch
        {
            PdfDeviceColorSpace.Gray => PdfNames.DeviceGray,
            PdfDeviceColorSpace.Rgb => PdfNames.DeviceRGB,
            _ => PdfNames.DeviceCMYK,
        };
        if (_iccProfile is null)
            return deviceName;

        var profile = new PdfStream(new PdfDictionary
        {
            [PdfNames.N] = PdfInteger.Get(_colorSpace switch { PdfDeviceColorSpace.Gray => 1, PdfDeviceColorSpace.Rgb => 3, _ => 4 }),
            [PdfNames.Alternate] = deviceName,
        });
        profile.SetData(_iccProfile, compressible: true);
        return new PdfArray(PdfNames.ICCBased, document.Objects.Add(profile));
    }

    private static byte[]? GetIccProfile(Imaging.Metadata.IccProfile? profile, PdfDeviceColorSpace colorSpace)
    {
        if (profile is null)
            return null;

        var matches = (profile.ColorSpace, colorSpace) switch
        {
            (Imaging.Metadata.IccProfileColorSpace.Gray, PdfDeviceColorSpace.Gray) => true,
            (Imaging.Metadata.IccProfileColorSpace.Rgb, PdfDeviceColorSpace.Rgb) => true,
            (Imaging.Metadata.IccProfileColorSpace.Cmyk, PdfDeviceColorSpace.Cmyk) => true,
            _ => false,
        };
        return matches ? profile.Data.ToArray() : null;
    }

    /// <summary>Returns whether the alpha, which is the last component of the pixels, has its largest value in every pixel.</summary>
    private static bool IsOpaque(PixelBytesAccessor rows, int height, int components, int bytesPerSample)
    {
        var pixelLength = components * bytesPerSample;
        for (var y = 0; y < height; y++)
        {
            var row = rows.GetRowSpan(y);
            if (pixelLength == 4 && bytesPerSample == 1)
            {
                // The alpha is the last byte of each group of 4 bytes, and the others are ignored
                var ignored = Vector128.Create((byte)0xFF, 0xFF, 0xFF, 0, 0xFF, 0xFF, 0xFF, 0, 0xFF, 0xFF, 0xFF, 0, 0xFF, 0xFF, 0xFF, 0);
                while (row.Length >= Vector128<byte>.Count)
                {
                    if ((Vector128.Create(row) | ignored) != Vector128<byte>.AllBitsSet)
                        return false;

                    row = row[Vector128<byte>.Count..];
                }
            }

            for (var offset = pixelLength - bytesPerSample; offset < row.Length; offset += pixelLength)
            {
                if (row.Slice(offset, bytesPerSample).ContainsAnyExcept((byte)0xFF))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Copies the colors of a row of RGBA pixels, and their alpha unless <paramref name="alpha"/> is empty.</summary>
    private static void CopyRgba32(ReadOnlySpan<byte> row, Span<byte> samples, Span<byte> alpha)
    {
        if (!alpha.IsEmpty)
        {
            for (var x = 0; x < alpha.Length; x++)
            {
                alpha[x] = row[(x * 4) + 3];
            }
        }

        // 4 pixels at once: the 4 bytes written after their 12 bytes of colors are overwritten by the next ones
        var colors = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 0xFF, 0xFF, 0xFF, 0xFF);
        while (samples.Length >= Vector128<byte>.Count)
        {
            Vector128.Shuffle(Vector128.Create(row), colors).CopyTo(samples);
            row = row[16..];
            samples = samples[12..];
        }

        for (; samples.Length >= 3; row = row[4..], samples = samples[3..])
        {
            row[..3].CopyTo(samples);
        }
    }

    /// <summary>Copies the samples of a row of pixels of any format, and their alpha unless <paramref name="alpha"/> is empty.</summary>
    private static void CopyRow(ReadOnlySpan<byte> row, Span<byte> samples, Span<byte> alpha, int width, int colorComponents, int components, int bytesPerSample, bool isBgra)
    {
        for (var x = 0; x < width; x++)
        {
            for (var c = 0; c < colorComponents; c++)
            {
                var source = isBgra ? 2 - c : c;
                CopySample(row, ((x * components) + source) * bytesPerSample, samples, ((x * colorComponents) + c) * bytesPerSample, bytesPerSample);
            }

            if (!alpha.IsEmpty)
            {
                CopySample(row, ((x * components) + colorComponents) * bytesPerSample, alpha, x * bytesPerSample, bytesPerSample);
            }
        }
    }

    private static void CopySample(ReadOnlySpan<byte> source, int sourceOffset, Span<byte> destination, int destinationOffset, int bytesPerSample)
    {
        if (bytesPerSample == 1)
        {
            destination[destinationOffset] = source[sourceOffset];
            return;
        }

        // The samples of Imaging are in the byte order of the machine, PDF samples are big-endian (8.9.5.2)
        var value = BitConverter.IsLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(source[sourceOffset..]) : BinaryPrimitives.ReadUInt16BigEndian(source[sourceOffset..]);
        BinaryPrimitives.WriteUInt16BigEndian(destination[destinationOffset..], value);
    }

    private static bool HasAdobeSegment(ReadOnlySpan<byte> data)
    {
        // The marker segments before the first frame header: APP14 (FFEE) with the identifier "Adobe"
        var position = 2;
        while (position + 4 <= data.Length && data[position] == 0xFF)
        {
            var marker = data[position + 1];
            if (marker == 0xFF)
            {
                // A fill byte before the marker (ITU-T T.81, B.1.1.2)
                position++;
                continue;
            }

            var length = (data[position + 2] << 8) | data[position + 3];
            if (marker == 0xEE && length >= 7 && data.Slice(position + 4).StartsWith("Adobe"u8))
                return true;

            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return false;

            position += 2 + length;
        }

        return false;
    }

    private sealed record ImageSamples(int Width, int Height, PdfDeviceColorSpace ColorSpace, int BitsPerComponent, byte[] Data, byte[]? IccProfile, PdfImage? SoftMask);
}
