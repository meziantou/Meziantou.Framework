using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Colors;
using Meziantou.Framework.Pdf.Rendering.Functions;
using Meziantou.Framework.Pdf.Rendering.Images;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    // The number of components of the samples, and their color space, which is not one of theirs for the last ones
    private static readonly (int Components, Func<PdfObject> Create)[] ImageColorSpaces =
    [
        (1, () => PdfNames.DeviceGray),
        (1, () => CreateColorantSpace("Separation", 1)),
        (1, () => new PdfArray(PdfName.Create("Indexed"), PdfNames.DeviceRGB, PdfInteger.Get(200), new PdfString([.. Enumerable.Range(0, 600).Select(i => (byte)(i * 7))], isHexadecimal: true))),
        (1, () => new PdfArray(PdfName.Create("CalGray"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089), [PdfName.Create("Gamma")] = PdfInteger.Get(2) })),
        (3, () => PdfNames.DeviceRGB),
        (3, () => new PdfArray(PdfName.Create("Lab"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089), [PdfName.Create("Range")] = PdfArray.FromNumbers(-100, 100, -80, 90) })),
        (3, () => new PdfArray(PdfName.Create("CalRGB"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089), [PdfName.Create("Gamma")] = PdfArray.FromNumbers(1, 1.8, 2.2) })),
        (3, () => CreateColorantSpace("DeviceN", 3)),
        (4, () => PdfNames.DeviceCMYK),
        (4, () => CreateColorantSpace("DeviceN", 4)),
        (1, () => PdfNames.DeviceRGB),
        (3, () => PdfNames.DeviceCMYK),
        (4, () => PdfNames.DeviceGray),
    ];

    private static readonly string[] ShadingTokens = ["{", "}", "%", "\n", "\0", " exch", " dup", " pop", " copy", " index", " roll", " add", " sub", " mul", " div", " idiv", " mod", " cvi", " sqrt", " sin", " atan", " exp", " ln", " bitshift", " if", " ifelse", " gt", " eq", "2 ", "0.5 ", "-1 "];

    private static readonly byte[][] DamagedFlateTokens = FuzzDictionary.Binary("\0", "\0\0\0\0", "\u0001", "ÿ", "ÿÿÿÿ", "abcabcabc");

    /// <summary>
    /// The input is the number of times the data is repeated, then the data: compressed, and followed by a block that is not
    /// valid, it is decoded entirely, whatever the size of the reads of the decoder.
    /// </summary>
    [FuzzTarget("pdf-flate-damage", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetDamagedFlateSeeds))]
    [FuzzDictionary(nameof(DamagedFlateTokens))]
    internal static void DamagedFlate(byte repeatByte, ReadOnlySpan<byte> data)
    {
        var expected = new byte[data.Length * (1 + (repeatByte % 32))];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = data[i % data.Length];
        }

        using var stream = new MemoryStream();
        using var zlib = new ZLibStream(stream, repeatByte < 128 ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
        zlib.Write(expected);
        zlib.Flush();

        // The type 3 of a block does not exist (RFC 1951, 3.2.3)
        stream.Write([0x07, 0, 0, 0]);
        var encoded = stream.ToArray();
        byte[] decoded;
        bool isDamaged;
        try
        {
            decoded = FlateFilter.Decode(encoded, expected.Length, out isDamaged);
        }
        catch (InvalidPdfContentException)
        {
            FuzzAssert.Equal(0, expected.Length, "The data before the damage is lost");
            return;
        }

        FuzzAssert.True(isDamaged, "The damage is not reported");
        FuzzAssert.True(decoded.AsSpan().SequenceEqual(expected), $"{decoded.Length} bytes are decoded instead of the {expected.Length} bytes before the damage");
    }

    /// <summary>
    /// The input is the width of an alpha mask, its color, then its alpha: the image that <see cref="PdfImage.FromAlphaMask"/>
    /// creates has them all in the saved document.
    /// </summary>
    [FuzzTarget("pdf-alpha-mask", MaxLength = 4 * 1024)]
    [FuzzSeedSource(nameof(GetAlphaMaskSeeds))]
    internal static void AlphaMask(byte widthByte, byte red, byte green, byte blue, ReadOnlySpan<byte> alpha)
    {
        var width = 1 + widthByte;
        var height = alpha.Length / width;
        if (height == 0)
            return;

        alpha = alpha[..(width * height)];
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawImage(PdfImage.FromAlphaMask(alpha, width, height, new Rgb24(red, green, blue)), 0, 0, width, height);
        var xobjects = PdfDocument.Open(document.ToByteArray()).Pages[0].Resources!.Get<PdfDictionary>(PdfNames.XObject)!;
        var image = xobjects.Get<PdfStream>(PdfName.Create("Im1"))!;
        var mask = image.Dictionary.Get<PdfStream>(PdfNames.SMask)!;
        var palette = (PdfString)((PdfArray)image.Dictionary.GetResolved(PdfNames.ColorSpace)!)[3];
        FuzzAssert.True(palette.Bytes.Span.SequenceEqual([red, green, blue]), "The color of the image changed");
        var pixels = image.GetDecodedData();
        FuzzAssert.Equal(width * height, pixels.Length, "The number of pixels of the image changed");
        FuzzAssert.True(!pixels.AsSpan().ContainsAnyExcept((byte)0), "A pixel is not the color of the image");
        FuzzAssert.True(mask.GetDecodedData().AsSpan().SequenceEqual(alpha), "The alpha of the image changed");
        FuzzAssert.Equal(width, (int)mask.Dictionary.GetInteger(PdfName.Create("Width"))!, "The width of the mask changed");
        FuzzAssert.Equal(height, (int)mask.Dictionary.GetInteger(PdfName.Create("Height"))!, "The height of the mask changed");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAlphaMaskSeeds()
    {
        // The masks of the unit tests: a gradient, repeated and transparent rows
        yield return ("pixels", [1, 1, 2, 3, 0, 128, 255, 64]);
        yield return ("gradient", [15, 0, 0, 0, .. Enumerable.Range(0, 64).Select(i => (byte)(255 - (i % 16)))]);
        yield return ("rows", [2, 200, 40, 10, 7, 1, 9, 7, 1, 9, 0, 0, 0, 0, 0, 0, 7, 1, 9]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDamagedFlateSeeds()
    {
        yield return ("empty", [0]);
        yield return ("byte", [0, 0]);
        yield return ("short", [0, 1, 2, 3, 0]);
        yield return ("stored", [129, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))]);
        yield return ("repeated", [31, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * i))]);
        yield return ("zeros", [31, .. new byte[4000]]);
    }

    /// <summary>
    /// The first byte is the color space of an image, the second one its decode array (default, inverted, or a part of the
    /// range) and whether it has a color key mask, and the third one its size. The rest is its samples, of 8 bits: the image
    /// without compression, as JPEG 2000 without loss, and as JPEG (whose samples are those of its decoder), has the pixels
    /// that the color space gives for each sample.
    /// </summary>
    [FuzzTarget("pdf-compressed-images", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetCompressedImageSeeds))]
    internal static void CompressedImages(byte spaceByte, byte options, byte sizeByte, ReadOnlySpan<byte> data)
    {
        var (components, createSpace) = FuzzReader.Pick(ImageColorSpaces, spaceByte);
        var (width, height) = ((sizeByte & 15) + 1, (sizeByte >> 4) + 1);
        var samples = new byte[width * height * components];
        for (var i = 0; i < samples.Length && data.Length > 0; i++)
        {
            samples[i] = data[i % data.Length];
        }

        using var cache = new RenderCache(RenderOptions);
        var deviceSpace = components switch { 1 => RenderColorSpace.Gray, 3 => RenderColorSpace.Rgb, _ => RenderColorSpace.Cmyk };
        var colorSpaceObject = createSpace();
        var colorSpace = RenderColorSpace.Read(colorSpaceObject, resources: null, cache);
        var isSpaceOfSamples = colorSpace.ComponentCount == components;
        if (!isSpaceOfSamples)
        {
            colorSpace = deviceSpace;
        }

        var defaultDecode = colorSpace.GetDefaultDecode(8);
        double[] decode = [.. defaultDecode];
        for (var i = 0; i < decode.Length; i += 2)
        {
            (decode[i], decode[i + 1]) = (options & 3) switch
            {
                1 => (decode[i + 1], decode[i]),
                2 => (decode[i] + ((decode[i + 1] - decode[i]) * 0.25), decode[i + 1]),
                _ => (decode[i], decode[i + 1]),
            };
        }

        double[]? colorKey = (options & 4) != 0 ? [.. Enumerable.Range(0, components * 2).Select(i => i % 2 == 0 ? options & 0x70 : 192.0)] : null;

        if (isSpaceOfSamples)
        {
            Check("raw", samples, filter: null, samples, decode);
        }

        if (components != 4)
        {
            using Image image = components == 1 ? Image.ImportPixelBytes<Gray8>(samples, width, height) : Image.ImportPixelBytes<Rgb24>(samples, width, height);
            Check("JPEG 2000", Encode(image, new Jpeg2000Encoder { Compression = Jpeg2000Compression.Lossless }), PdfNames.JPXDecode, samples, defaultDecode);
            CheckJpeg(image);
        }
        else
        {
            // The encoder stores the inks inverted
            using var image = Image.ImportPixelBytes<Cmyk32>([.. samples.Select(sample => (byte)(255 - sample))], width, height);
            CheckJpeg(image);
        }

        void CheckJpeg(Image image)
        {
            var jpeg = Encode(image, new JpegEncoder());
            using Image decoded = components switch { 1 => Image.Load<Gray8>(jpeg), 3 => Image.Load<Rgb24>(jpeg), _ => Image.Load<Cmyk32>(jpeg) };
            var decodedSamples = new byte[samples.Length];
            decoded.Frames[0].CopyPixelBytesTo(decodedSamples);
            if (components == 4)
            {
                decodedSamples = [.. decodedSamples.Select(ink => (byte)(255 - ink))];
            }

            Check("JPEG", jpeg, PdfNames.DCTDecode, decodedSamples, decode);
        }

        void Check(string kind, byte[] imageData, PdfName? filter, byte[] imageSamples, double[] decodeArray)
        {
            var stream = new PdfStream(new PdfDictionary
            {
                [PdfNames.Width] = PdfInteger.Get(width),
                [PdfNames.Height] = PdfInteger.Get(height),
                [PdfNames.BitsPerComponent] = PdfInteger.Get(8),
                [PdfNames.ColorSpace] = colorSpaceObject,
                [PdfNames.Decode] = (options & 3) is 0 ? null : PdfArray.FromNumbers(decode),
                [PdfNames.Mask] = colorKey is null ? null : PdfArray.FromNumbers(colorKey),
            });
            if (filter is null)
            {
                stream.SetData(imageData);
            }
            else
            {
                stream.SetEncodedData(imageData, filter);
            }

            var image = PdfImageDecoder.Decode(stream, resources: null, cache);
            FuzzAssert.True(image is not null && image.Width == width && image.Height == height, $"The {kind} image is not decoded with its size");
            var pixels = new Rgba32[width * height];
            image.Image.Frames[0].CopyPixelDataTo(pixels);
            Span<double> values = stackalloc double[components];
            for (var i = 0; i < pixels.Length; i++)
            {
                var isKeyed = colorKey is not null;
                for (var component = 0; component < components; component++)
                {
                    var sample = imageSamples[(i * components) + component];
                    var (low, high) = (decodeArray[2 * component], decodeArray[(2 * component) + 1]);
                    values[component] = low + (sample * (high - low) / 255);
                    isKeyed = isKeyed && sample >= colorKey![2 * component] && sample <= colorKey[(2 * component) + 1];
                }

                var color = colorSpace.ToRgb(values);
                var expected = new Rgba32(RenderColorSpace.ToByte(color.R), RenderColorSpace.ToByte(color.G), RenderColorSpace.ToByte(color.B), isKeyed ? (byte)0 : (byte)255);
                FuzzAssert.True(expected == pixels[i], $"The pixel {i} of the {kind} image is {pixels[i]} instead of {expected}");
            }
        }

        static byte[] Encode(Image image, ImageEncoder encoder)
        {
            using var stream = new MemoryStream();
            image.Save(stream, encoder);
            return stream.ToArray();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompressedImageSeeds()
    {
        for (var i = 0; i < ImageColorSpaces.Length; i++)
        {
            yield return ($"space{i}", [(byte)i, 0, 0x77, 0, 200, 255, 230, 64]);
            yield return ($"space{i}-inverted", [(byte)i, 1, 0x3F, .. Enumerable.Range(0, 256).Select(value => (byte)value)]);
            yield return ($"space{i}-key", [(byte)i, 4 | 0x40, 0xF7, 100, 128, 150, 255, 0]);
        }
    }

    /// <summary>A color space whose tint transform is a calculator function: the colorants are mixed into the components of DeviceRGB.</summary>
    private static PdfArray CreateColorantSpace(string family, int components)
    {
        var code = components switch { 1 => "{ dup 1 exch sub exch 2 div 1 }", 3 => "{ 1 exch sub 3 1 roll exch }", _ => "{ mul 3 1 roll 1 exch sub }" };
        var function = new PdfStream(new PdfDictionary
        {
            [PdfName.Create("FunctionType")] = PdfInteger.Get(4),
            [PdfName.Create("Domain")] = CreateRanges(components, 0, 1),
            [PdfName.Create("Range")] = CreateRanges(3, 0, 1),
        });
        function.SetData(Encoding.ASCII.GetBytes(code));
        PdfObject names = family == "Separation" ? PdfName.Create("Spot") : new PdfArray([.. Enumerable.Range(0, components).Select(i => PdfName.Create("Ink" + (char)('A' + i)))]);
        return new PdfArray(PdfName.Create(family), names, PdfNames.DeviceRGB, function);
    }

    private static PdfArray CreateRanges(int count, double low, double high) => PdfArray.FromNumbers([.. Enumerable.Range(0, count * 2).Select(i => i % 2 == 0 ? low : high)]);

    /// <summary>
    /// The first byte is the number of inputs of a sampled function (1 to 10), the second one its number of outputs and the
    /// bits of its samples, the third one its domain. The rest is its samples, of a grid of two values per input (three
    /// for one or two inputs). The outputs are in the range; at a point of the grid, they are its samples; an array of
    /// functions of one output, of different domains, gives the outputs of its functions.
    /// </summary>
    [FuzzTarget("pdf-sampled-functions", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetSampledFunctionSeeds))]
    internal static void SampledFunctions(byte inputByte, byte outputByte, byte domainByte, ReadOnlySpan<byte> data)
    {
        var inputs = 1 + (inputByte % 10);
        var outputs = 1 + (outputByte % 4);
        var bytesPerSample = (outputByte & 0x80) == 0 ? 1 : 2;
        var low = (domainByte & 15) - 8.0;
        var high = low + 1 + (domainByte >> 4);
        var gridSize = inputs <= 2 ? 3 : 2;
        var points = (int)Math.Pow(gridSize, inputs);
        var samples = new byte[points * outputs * bytesPerSample];
        for (var i = 0; i < samples.Length && data.Length > 0; i++)
        {
            samples[i] = data[i % data.Length];
        }

        using var cache = new RenderCache(RenderOptions);
        var function = cache.GetFunction(CreateFunction(outputs, samples, low, high));
        FuzzAssert.Equal(outputs, function.OutputCount, "The function has not the outputs of its range");
        var arguments = new double[inputs];
        var values = new double[outputs];
        for (var i = 0; i < 64; i++)
        {
            // A point of the grid, then a point in the cell after it, or outside the domain
            var point = (i * 37) % points;
            for (int input = 0, position = point; input < inputs; input++, position /= gridSize)
            {
                arguments[input] = low + (position % gridSize * (high - low) / (gridSize - 1));
            }

            function.Evaluate(arguments, values);
            for (var output = 0; output < outputs; output++)
            {
                var index = ((point * outputs) + output) * bytesPerSample;
                var expected = bytesPerSample == 1 ? samples[index] / 255.0 : ((samples[index] << 8) | samples[index + 1]) / 65535.0;
                FuzzAssert.True(Math.Abs(values[output] - expected) < 1e-6, $"The output {output} at the point {point} of the grid is {values[output]} instead of {expected}");
            }

            for (var input = 0; input < inputs; input++)
            {
                arguments[input] += (high - low) * (data.Length > 0 ? (sbyte)data[(i + input) % data.Length] / 64.0 : 0);
            }

            function.Evaluate(arguments, values);
            FuzzAssert.True(values.All(value => value is >= 0 and <= 1), "An output is not in the range of the function");
        }

        if (inputs != 1)
            return;

        // The functions have domains that start at different points
        var functions = new PdfArray();
        for (var output = 0; output < outputs; output++)
        {
            functions.Add(CreateFunction(1, samples.AsSpan(output * bytesPerSample, points * bytesPerSample).ToArray(), low + output, high + output));
        }

        var array = cache.GetFunction(functions);
        FuzzAssert.Equal(outputs, array.OutputCount, "The array has not an output for each of its functions");
        for (var x = low - 1; x <= high + outputs; x += 0.375)
        {
            array.Evaluate([x], values);
            for (var output = 0; output < outputs; output++)
            {
                var value = new double[1];
                cache.GetFunction(functions[output]).Evaluate([x], value);
                FuzzAssert.Equal(value[0], values[output], "The output of an array of functions is not the one of its function");
            }
        }

        PdfStream CreateFunction(int outputCount, byte[] functionSamples, double from, double to)
        {
            var stream = new PdfStream(new PdfDictionary
            {
                [PdfName.Create("FunctionType")] = PdfInteger.Get(0),
                [PdfName.Create("Domain")] = CreateRanges(inputs, from, to),
                [PdfName.Create("Range")] = CreateRanges(outputCount, 0, 1),
                [PdfName.Create("Size")] = PdfArray.FromNumbers([.. Enumerable.Repeat((double)gridSize, inputs)]),
                [PdfName.Create("BitsPerSample")] = PdfInteger.Get(8 * bytesPerSample),
            });
            stream.SetData(functionSamples);
            return stream;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSampledFunctionSeeds()
    {
        yield return ("one-input", [0, 0, 0x08, 0, 255, 128]);
        yield return ("array", [0, 3, 0x25, 0, 255, 128, 10, 20, 30, 40]);
        yield return ("deep", [1, 0x82, 0x18, .. Enumerable.Range(0, 54).Select(i => (byte)(i * 41))]);
        yield return ("cmyk", [3, 2, 0x08, .. Enumerable.Range(0, 48).Select(i => (byte)(i * 97))]);
        yield return ("nine-inputs", [8, 2, 0x08, .. Enumerable.Range(0, 255).Select(i => (byte)(i * 31))]);
        yield return ("ten-inputs", [9, 0x81, 0xF0, 1, 2, 3, 250, 64, 192]);
    }

    /// <summary>
    /// The first byte is the type of a shading and its color space, the next three its bit depths, and the fifth one its
    /// number of vertices per row. The code of a calculator function follows, up to a null character (no function when it is
    /// empty, for the meshes), then the data of the mesh. The page is rendered, or refused with an exception of the
    /// library; a shading in DeviceGray over a white page gives gray pixels.
    /// </summary>
    [FuzzTarget("pdf-shadings", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetShadingSeeds))]
    [FuzzDictionary(nameof(ShadingTokens))]
    internal static void Shadings(ReadOnlySpan<byte> data)
    {
        var typeByte = FuzzReader.ReadByte(ref data);
        var coordinateByte = FuzzReader.ReadByte(ref data);
        var componentByte = FuzzReader.ReadByte(ref data);
        var flagByte = FuzzReader.ReadByte(ref data);
        var verticesPerRow = FuzzReader.ReadByte(ref data) % 8;
        var type = 1 + (typeByte % 7);
        var code = FuzzReader.ReadUntil(ref data, 0).ToArray();
        var hasFunction = type <= 3 || code.Length > 0;
        var space = (typeByte / 7) % 3;
        var components = space == 0 ? 1 : 3;
        PdfObject colorSpace = space switch
        {
            0 => PdfNames.DeviceGray,
            1 => PdfNames.DeviceRGB,
            _ => new PdfArray(PdfName.Create("Lab"), new PdfDictionary { [PdfName.Create("WhitePoint")] = PdfArray.FromNumbers(0.9505, 1, 1.089), [PdfName.Create("Range")] = PdfArray.FromNumbers(100, -100, -100, 100) }),
        };

        var document = new PdfDocument();
        var shading = new PdfDictionary
        {
            [PdfName.Create("ShadingType")] = PdfInteger.Get(type),
            [PdfNames.ColorSpace] = colorSpace,
        };
        if (hasFunction)
        {
            var function = new PdfStream(new PdfDictionary
            {
                [PdfName.Create("FunctionType")] = PdfInteger.Get(4),
                [PdfName.Create("Domain")] = CreateRanges(type == 1 ? 2 : 1, 0, 1),
                [PdfName.Create("Range")] = CreateRanges(components, 0, 1),
            });
            function.SetData(code);
            shading[PdfName.Create("Function")] = document.Objects.Add(function);
        }

        PdfObject shadingObject = shading;
        switch (type)
        {
            case 1:
                shading[PdfNames.Matrix] = PdfArray.FromNumbers(100, coordinateByte - 128, componentByte - 128, 100, 0, 0);
                break;

            case 2:
                shading[PdfName.Create("Coords")] = PdfArray.FromNumbers(0, 0, coordinateByte, componentByte);
                shading[PdfName.Create("Extend")] = new PdfArray(PdfBoolean.True, PdfBoolean.True);
                break;

            case 3:
                shading[PdfName.Create("Coords")] = PdfArray.FromNumbers(50, 50, coordinateByte, componentByte, 50, flagByte);
                shading[PdfName.Create("Extend")] = new PdfArray(PdfBoolean.True, PdfBoolean.True);
                break;

            default:
                shading[PdfName.Create("BitsPerCoordinate")] = PdfInteger.Get(FuzzReader.Pick([8, 16, 1, 2, 4, 12, 24, 32, 3], coordinateByte));
                shading[PdfNames.BitsPerComponent] = PdfInteger.Get(FuzzReader.Pick([8, 16, 1, 2, 4, 12, 3], componentByte));
                shading[PdfName.Create("BitsPerFlag")] = PdfInteger.Get(FuzzReader.Pick([8, 2, 4, 1, 3], flagByte));
                shading[PdfName.Create("VerticesPerRow")] = PdfInteger.Get(verticesPerRow);
                shading[PdfNames.Decode] = PdfArray.FromNumbers([0, 100, 0, 100, .. Enumerable.Range(0, hasFunction ? 2 : components * 2).Select(i => (double)(i % 2))]);
                var stream = new PdfStream(shading);
                stream.SetData(data.ToArray());
                shadingObject = stream;
                break;
        }

        var page = document.Pages.Add(new PdfSize(100, 100));
        page.CreateContentBuilder().AppendRawContent("/Sh1 sh"u8);
        var resources = page.Dictionary.Get<PdfDictionary>(PdfNames.Resources) ?? new PdfDictionary();
        page.Dictionary[PdfNames.Resources] = resources;
        resources[PdfName.Create("Shading")] = new PdfDictionary { [PdfName.Create("Sh1")] = document.Objects.Add(shadingObject) };
        try
        {
            using var image = PdfRenderer.RenderPage(page, RenderOptions);
            if (space == 0)
            {
                var pixels = new Rgba32[image.Width * image.Height];
                image.Frames[0].CopyPixelDataTo(pixels);
                FuzzAssert.True(pixels.All(pixel => pixel.R == pixel.G && pixel.G == pixel.B && pixel.A == 255), "A shading in DeviceGray gives a pixel that is not gray");
            }
        }
        catch (PdfException)
        {
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetShadingSeeds()
    {
        byte[] triangle = [0, 0, 0, 0, 0, 255, 0, 128, 0, 128, 255, 255];
        byte[] colors = [0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 255, 0, 0, 128, 255, 0, 0, 255];
        yield return ("function", [0, 128, 128, 0, 0, .. "{ mul }"u8, 0]);
        yield return ("function-rgb", [7, 100, 200, 0, 0, .. "{ 2 copy mul }"u8, 0]);
        yield return ("axial-comment", [1, 100, 100, 0, 0, .. "{ % a comment }\n 1 exch sub }"u8, 0]);
        yield return ("radial", [9, 20, 80, 40, 0, .. "{ dup dup 0.5 mul }"u8, 0]);
        yield return ("conditional", [1, 100, 0, 0, 0, .. "{ dup 0.5 gt { pop 1 } { 2 mul sqrt } ifelse }"u8, 0]);
        yield return ("triangles", [3, 0, 0, 0, 0, 0, .. triangle]);
        yield return ("triangles-rgb", [10, 0, 0, 0, 0, 0, .. colors]);
        yield return ("triangles-function", [3, 0, 0, 0, 0, .. "{ 2 exp }"u8, 0, .. triangle]);
        yield return ("triangles-lab-flag4", [17, 1, 1, 2, 0, 0, .. colors, .. colors]);
        yield return ("lattice", [4, 0, 0, 0, 2, 0, 0, 0, 0, 255, 0, 128, 0, 255, 255, 255, 255, 64]);
        yield return ("coons", [5, 0, 0, 0, 0, 0, 0, .. Enumerable.Range(0, 28).Select(i => (byte)(i * 37))]);
        yield return ("tensor", [6, 0, 0, 0, 0, 0, 0, .. Enumerable.Range(0, 36).Select(i => (byte)(i * 53))]);
        yield return ("coons-connected", [12, 0, 0, 0, 0, 0, 0, .. Enumerable.Range(0, 36).Select(i => (byte)(i * 37)), 2, .. Enumerable.Range(0, 22).Select(i => (byte)(i * 41))]);
    }
}
