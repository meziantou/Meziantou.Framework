using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;

// An application that enables the QOI, AVIF and TIFF decoders only (MeziantouFrameworkImagingDecoders in the project file).
// Exit code 0 when the decoders behave as configured and the unused codecs are not in the native executable, 1 otherwise.
var failures = 0;
using var image = new Image<Rgb24>(16, 16);

// The enabled decoders work
var qoi = Encode(new QoiEncoder());
var avif = Encode(new AvifEncoder());
var tiff = Encode(new TiffEncoder());
CheckLoads(qoi, ImageFormat.Qoi);
CheckLoads(avif, ImageFormat.Avif);
CheckLoads(tiff, ImageFormat.Tiff);
using (var collection = ImageCollection.Load(tiff))
{
    Check(collection.Count == 1, "The TIFF collection has one page");
}

// The disabled ones are recognized and rejected, and their encoders still work. HEIC shares its container with AVIF, and DNG with TIFF
CheckIsDisabled(Encode(new BmpEncoder()), ImageFormat.Bmp);
CheckIsDisabled(Encode(new HeicEncoder()), ImageFormat.Heic);
CheckIsDisabled(Encode(new DngEncoder()), ImageFormat.Dng);
CheckIsDisabled(Encode(new TgaEncoder()), ImageFormat.Tga);
var icon = Encode(new IcoEncoder());
CheckIsDisabled(icon, ImageFormat.Ico);
CheckThrows(ImageFormat.Ico, "ImageCollection.Load", () => ImageCollection.Load(icon).Dispose());

if (!RuntimeFeature.IsDynamicCodeSupported)
{
    // The names of the types that are created are in the metadata of the executable: the first ones check that this holds
    CheckType("AvifDecoder", isPresent: true);
    CheckType("QoiDecoder", isPresent: true);
    CheckType("AvifEncoderCodec", isPresent: true);
    CheckType("HeicEncoderCodec", isPresent: true);
    foreach (var name in (string[])["PngDecoder", "GifDecoder", "WebPDecoder", "HeicDecoder", "JpegXlDecoder", "Ktx2CollectionReader", "DdsEncoderCodec", "GifEncoderCodec", "WebPEncoderCodec", "JpegXlEncoderCodec", "Jpeg2000EncoderCodec", "ExrEncoderCodec"])
    {
        CheckType(name, isPresent: false);
    }
}

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} check(s) failed.");
return failures == 0 ? 0 : 1;

byte[] Encode(ImageEncoder encoder)
{
    using var stream = new MemoryStream();
    image.Save(stream, encoder);
    return stream.ToArray();
}

void CheckLoads(byte[] data, ImageFormat format)
{
    using var loaded = Image.Load(data);
    Check(loaded.Metadata.SourceFormat == format && loaded.Size == image.Size, $"{format} is loaded");
    Check(Image.Identify(data).Format == format, $"{format} is identified");
}

void CheckIsDisabled(byte[] data, ImageFormat format)
{
    Check(Image.DetectFormat(data) == format, $"{format} is detected");
    CheckThrows(format, "Image.Load", () => Image.Load(data).Dispose());
    CheckThrows(format, "Image.Load (stream)", () => Image.Load(new MemoryStream(data)).Dispose());
    CheckThrows(format, "Image.Identify", () => Image.Identify(data));
    CheckThrows(format, "Image.Identify (stream)", () => Image.Identify(new MemoryStream(data)));
}

void CheckThrows(ImageFormat format, string operation, Action action)
{
    try
    {
        action();
        Check(condition: false, $"{operation} rejects {format}");
    }
    catch (UnsupportedImageFeatureException exception)
    {
        Check(exception.Format == format && exception.Message.Contains("MeziantouFrameworkImagingDecoders", StringComparison.Ordinal), $"{operation} rejects {format}: {exception.Message}");
    }
}

[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The test looks for the types that the trimmer removed.")]
void CheckType(string name, bool isPresent)
    => Check(typeof(Image).Assembly.GetType("Meziantou.Framework.Imaging.Internals." + name) is not null == isPresent, $"{name} is {(isPresent ? "" : "not ")}in the executable");

void Check(bool condition, string description)
{
    if (!condition)
    {
        failures++;
    }

    Console.WriteLine($"  {(condition ? "ok  " : "FAIL")} {description}");
}
