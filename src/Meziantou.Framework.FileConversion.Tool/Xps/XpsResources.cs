using System.Xml;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>The fonts, the images and the resource dictionaries of an XPS document, which its pages share. A resource that cannot be read is left out, with a warning.</summary>
internal sealed class XpsResources(XpsPackage package, ConversionSettings settings, Action<string> warn)
{
    // The size of a pixel when an image has no resolution
    private const double DefaultDpi = 96;

    private readonly Dictionary<(string PartName, int FaceIndex), XpsFont?> _fonts = [];
    private readonly Dictionary<string, XpsImage?> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(double Fill, double Stroke), PdfExtGState> _alphaStates = [];
    private readonly Dictionary<string, XmlDocument?> _dictionaries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the graphics state of an opacity. The states are shared: a page can have thousands of transparent elements.</summary>
    public PdfExtGState GetAlphaState(double fillAlpha, double strokeAlpha)
    {
        if (!_alphaStates.TryGetValue((fillAlpha, strokeAlpha), out var state))
        {
            _alphaStates.Add((fillAlpha, strokeAlpha), state = new PdfExtGState { FillAlpha = fillAlpha, StrokeAlpha = strokeAlpha });
        }

        return state;
    }

    /// <summary>Gets a font, or null when it cannot be read.</summary>
    /// <param name="basePartName">The part that refers to the font.</param>
    /// <param name="uri">The URI of the font; its fragment is the index of the face in a collection.</param>
    public XpsFont? GetFont(string basePartName, string uri)
    {
        if (XpsPackage.ResolvePartName(basePartName, uri) is not { } partName)
            return null;

        var fragment = uri.IndexOf('#', StringComparison.Ordinal);
        var faceIndex = fragment >= 0 && int.TryParse(uri.AsSpan(fragment + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;
        if (_fonts.TryGetValue((partName, faceIndex), out var font))
            return font;

        try
        {
            var data = package.ReadPart(partName);
            XpsFont.Deobfuscate(data, partName);
            font = XpsFont.Load(data, faceIndex);
        }
        catch (Exception ex) when (ex is FontException or InvalidDataException)
        {
            warn($"The font '{partName}' cannot be read, and its text is left out: {ex.Message}");
        }

        _fonts.Add((partName, faceIndex), font);
        return font;
    }

    /// <summary>Checks that the fonts can be embedded: see <see cref="XpsFont.CheckEmbedding"/>.</summary>
    /// <returns><see langword="false"/> when the pages must be drawn again, without the fonts that cannot.</returns>
    public bool CheckFonts()
    {
        var result = true;
        foreach (var font in _fonts.Values)
        {
            result &= font?.CheckEmbedding() is not false;
        }

        return result;
    }

    /// <summary>Gets an image, or null when it cannot be read.</summary>
    public XpsImage? GetImage(string basePartName, string uri)
    {
        if (XpsPackage.ResolvePartName(basePartName, uri) is not { } partName)
            return null;

        if (_images.TryGetValue(partName, out var image))
            return image;

        try
        {
            image = LoadImage(package.ReadPart(partName));
        }
        catch (Exception ex) when (ex is ImageException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            warn($"The image '{partName}' cannot be read, and it is left out: {ConversionErrors.GetMessage(ex)}");
        }

        _images.Add(partName, image);
        return image;
    }

    /// <summary>Gets a resource dictionary that is in its own part, or null when it cannot be read.</summary>
    public XmlDocument? GetDictionary(string partName)
    {
        if (_dictionaries.TryGetValue(partName, out var dictionary))
            return dictionary;

        try
        {
            dictionary = package.ReadXml(partName);
        }
        catch (InvalidDataException ex)
        {
            warn($"The resources '{partName}' cannot be read: {ex.Message}");
        }

        _dictionaries.Add(partName, dictionary);
        return dictionary;
    }

    private XpsImage LoadImage(byte[] data)
    {
        var info = Image.Identify(data);
        PdfImage? pdfImage = null;
        if (info.Format is ImageFormat.Jpeg)
        {
            try
            {
                pdfImage = PdfImage.FromJpeg(data);
            }
            catch (ArgumentException)
            {
                // A JPEG file the DCTDecode filter does not support: decode it
            }
        }

        if (pdfImage is null)
        {
            using var image = Load(data);
            pdfImage = settings.PdfImageEncoding is PdfImageEncoding.Jpeg
                ? PdfImage.FromImageAsJpeg(image, (JpegEncoder)settings.CreateEncoder(ImageFormat.Jpeg, extension: null))
                : PdfImage.FromImage(image);
        }

        var (horizontal, vertical) = GetResolution(info.Metadata.Resolution);
        return new XpsImage(pdfImage, pdfImage.Width * 96 / horizontal, pdfImage.Height * 96 / vertical);
    }

    private static Image Load(byte[] data)
    {
        var image = Image.Load(data);
        if (!PixelFormats.IsFloatingPoint(image.PixelFormat))
            return image;

        // The samples of a JPEG XR image can be linear light values, which a PDF image cannot store
        image.Dispose();
        var converted = Image.Load<Rgba64>(data);
        converted.ConvertColorProfile(IccProfile.Srgb);
        return converted;
    }

    private static (double Horizontal, double Vertical) GetResolution(ImageResolution? resolution)
        => resolution is { HorizontalDpi: >= 1 and <= 1e6, VerticalDpi: >= 1 and <= 1e6 } ? (resolution.HorizontalDpi, resolution.VerticalDpi) : (DefaultDpi, DefaultDpi);
}
