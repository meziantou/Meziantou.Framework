using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

// An application that enables the QOI, AVIF, TIFF and JPEG decoders only (MeziantouFrameworkImagingDecoders in the project file).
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
CheckLoads(Encode(new JpegEncoder()), ImageFormat.Jpeg);

// Every save checks the XMP packet of the image, without the XML reader of .NET
using (var tagged = new Image<Rgb24>(16, 16))
{
    tagged.Metadata.XmpProfile = new XmpProfile(new MetadataBlob("""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:tiff="http://ns.adobe.com/tiff/1.0/" tiff:Orientation="6"/></rdf:RDF></x:xmpmeta>"""u8));
    using var stream = new MemoryStream();
    tagged.Save(stream, new TiffEncoder());
    using var loaded = Image.Load(stream.ToArray());
    Check(loaded.Metadata.XmpProfile is { } xmp && xmp.Data.Span.IndexOf("tiff:Orientation=\"1\""u8) >= 0, "The orientation of the XMP packet is the one of the image");
}

// The parameters of a gain map are merged into the XMP packets, and read from them, without it either
using (var gainMap = new Image<Rgb24>(8, 8))
{
    var parameters = new GainMapMetadata(0, 1, [new GainMapChannel(0, 1, 1, 0, 0)]);
    var auxiliaryImages = AuxiliaryImageCollection.Load(Encode(new JpegEncoder { GainMap = new GainMap(gainMap, parameters) }));
    Check(auxiliaryImages.Count == 1 && parameters.Equals(auxiliaryImages[0].GainMapMetadata), "The gain map of a JPEG file is read back");
}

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
    foreach (var name in (string[])["PngDecoder", "GifDecoder", "WebPDecoder", "HeicDecoder", "JpegXlDecoder", "Ktx2CollectionReader", "DdsEncoderCodec", "GifEncoderCodec", "WebPEncoderCodec", "JpegXlEncoderCodec", "Jpeg2000EncoderCodec", "JpegXrDecoder", "JpegXrEncoderCodec", "ExrEncoderCodec"])
    {
        CheckType(name, isPresent: false);
    }

    // The XMP packets, those of the gain maps included, are read without the XML reader of .NET
    CheckType("JpegEncoderCodec", isPresent: true);
    CheckType("XmlScanner", isPresent: true);
    CheckAssembly("System.Private.CoreLib", isPresent: true);
    CheckAssembly("System.Private.Xml", isPresent: false);
    CheckAssembly("System.Net.Http", isPresent: false);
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

// The executable has the metadata of the assemblies that have at least one type in it
void CheckAssembly(string name, bool isPresent)
{
    var isFound = true;
    try
    {
        _ = Assembly.Load(new AssemblyName(name));
    }
    catch (FileNotFoundException)
    {
        isFound = false;
    }

    Check(isFound == isPresent, $"{name} is {(isPresent ? "" : "not ")}in the executable");
}

void Check(bool condition, string description)
{
    if (!condition)
    {
        failures++;
    }

    Console.WriteLine($"  {(condition ? "ok  " : "FAIL")} {description}");
}
