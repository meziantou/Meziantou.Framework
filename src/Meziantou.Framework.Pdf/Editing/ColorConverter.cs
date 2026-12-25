using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf.Conformance;
using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Colors;
using Meziantou.Framework.Pdf.Rendering.Functions;
using Meziantou.Framework.Pdf.Rendering.Images;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// Converts the colors of a document to a device color space: the color operators of the content streams, the images, the
/// shadings, the blending spaces of the transparency groups and the colors of the annotations. The colors go to sRGB as the
/// renderer shows them, then to the target: sRGB, the sRGB gray profile, or the CMYK profile of <c>DeviceCMYK</c>.
/// </summary>
internal sealed class ColorConverter : ContentEditor, IDisposable
{
    // The samples of the sampled functions that replace the functions of the shadings: per input
    private const int OneInputSamples = 256;
    private const int TwoInputSamples = 64;

    private static readonly PdfName ShadingType = PdfName.Create("ShadingType");
    private static readonly PdfName PatternType = PdfName.Create("PatternType");
    private static readonly PdfName Function = PdfName.Create("Function");
    private static readonly PdfName FunctionType = PdfName.Create("FunctionType");
    private static readonly PdfName Domain = PdfName.Create("Domain");
    private static readonly PdfName Range = PdfName.Create("Range");
    private static readonly PdfName BitsPerSample = PdfName.Create("BitsPerSample");
    private static readonly PdfName Background = PdfName.Create("Background");
    private static readonly PdfName ColorSpaceAbbreviation = PdfName.Create("CS");
    private static readonly PdfName SMaskInData = PdfName.Create("SMaskInData");
    private static readonly PdfName Matte = PdfName.Create("Matte");
    private static readonly PdfName Separation = PdfName.Create("Separation");
    private static readonly PdfName DeviceN = PdfName.Create("DeviceN");
    private static readonly PdfName Indexed = PdfName.Create("Indexed");
    private static readonly PdfName Pattern = PdfName.Create("Pattern");
    private static readonly PdfName AppearanceCharacteristics = PdfName.Create("MK");
    private static readonly PdfName BorderColor = PdfName.Create("BC");
    private static readonly PdfName BackgroundColor = PdfName.Create("BG");
    private static readonly PdfName InteriorColor = PdfName.Create("IC");
    private static readonly PdfName Color = PdfName.Create("C");
    private static readonly PdfName CharProcs = PdfName.Create("CharProcs");
    private static readonly PdfName DefaultAppearance = PdfName.Create("DA");
    private static readonly PdfName SoftMaskGroup = PdfName.Create("G");
    private const int MaxSpaceDepth = 8;

    // The colors of the operators and of the functions kept with their inks
    private const int MaxCachedColors = 4096;

    // The entries of an image dictionary that describe its samples: the converted image has its own
    private static readonly HashSet<PdfName> SampleEntries =
    [
        PdfNames.Type, PdfNames.Subtype, PdfNames.Width, PdfNames.Height, PdfNames.ColorSpace, PdfNames.BitsPerComponent,
        PdfNames.Decode, PdfNames.Filter, PdfNames.DecodeParms, PdfNames.Length, SMaskInData,
    ];

    private readonly PdfDeviceColorSpace _target;
    private readonly PdfColorConversionOptions _options;
    private readonly RenderCache _cache = new(new PdfRenderOptions());
    private readonly IccColorTransform? _transform;
    private readonly SrgbToCmyk? _cmyk;
    private readonly Dictionary<(double Red, double Green, double Blue), double[]> _inks = [];
    private readonly HashSet<PdfStream> _images = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfDictionary> _shadings = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfDictionary> _groups = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _keptColorSet = new(StringComparer.Ordinal);
    private readonly Dictionary<EditRun, PdfName> _patternSpaceNames = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _keptColors = [];

    public ColorConverter(PdfDocument document, PdfDeviceColorSpace target, PdfColorConversionOptions options)
        : base(document)
    {
        _target = target;
        _options = options;
        _transform = target == PdfDeviceColorSpace.Gray ? IccColorTransform.Create(IccProfile.Srgb, IccProfile.SrgbGray) : null;
        _cmyk = target == PdfDeviceColorSpace.Cmyk ? SrgbToCmyk.Instance : null;
        TargetName = target switch
        {
            PdfDeviceColorSpace.Gray => PdfNames.DeviceGray,
            PdfDeviceColorSpace.Rgb => PdfNames.DeviceRGB,
            _ => PdfNames.DeviceCMYK,
        };
        TargetComponents = target switch
        {
            PdfDeviceColorSpace.Gray => 1,
            PdfDeviceColorSpace.Rgb => 3,
            _ => 4,
        };
    }

    private enum SpaceKind
    {
        /// <summary>The target color space: the colors stay.</summary>
        Target,

        /// <summary>A color space converted to the target.</summary>
        Convert,

        /// <summary>A color space whose colors stay: a spot color, or one that cannot be read.</summary>
        Keep,

        /// <summary>A pattern color space: its colors are those of the patterns, converted with their content.</summary>
        Pattern,
    }

    /// <summary>What becomes of the colors of a color space, with the color space that reads them, and the base of a pattern color space.</summary>
    private readonly record struct SpaceInfo(SpaceKind Kind, RenderColorSpace? Space, SpaceKind BaseKind = SpaceKind.Keep, RenderColorSpace? BaseSpace = null);

    public PdfName TargetName { get; }

    public int TargetComponents { get; }

    public int ContentStreamCount { get; private set; }

    public int ImageCount { get; private set; }

    public int ShadingCount { get; private set; }

    public int AnnotationCount { get; private set; }

    public IReadOnlyList<string> KeptColors => _keptColors;

    protected override bool EditsFormsInPlace => true;

    public void Dispose() => _cache.Dispose();

    /// <summary>Converts the colors of the document.</summary>
    public void Convert()
    {
        foreach (var page in Document.Pages)
        {
            // The limit of the work is the one of a page, not of the document
            _cache.BeginPage();
            if (EditPage(page))
            {
                ContentStreamCount++;
            }

            ConvertGroup(page.Dictionary);
            foreach (var annotation in page.Annotations)
            {
                if (ConvertAnnotation(annotation.Dictionary))
                {
                    AnnotationCount++;
                }
            }
        }

        // The colors of the soft masks are kept: they are not painted, their luminosity is an opacity.
        // The glyphs of the Type 3 fonts use the resources of their font, or those of the content that shows them (9.6.4)
        ConformanceWriter.ForEachResources(Document, ConvertType3Fonts, includeSoftMasks: false);

        // The content streams the pages do not paint directly: the patterns and the appearances
        foreach (var stream in ConformanceWriter.GetContentStreams(Document, includeSoftMasks: false))
        {
            _cache.BeginPage();
            if (EditStream(stream, stream.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary, PdfMatrix.Identity))
            {
                ContentStreamCount++;
            }

            ConvertGroup(stream.Dictionary);
        }

        ConformanceWriter.ForEachResources(Document, ConvertResources, includeSoftMasks: false);
        if (Document.Catalog.GetResolved(PdfNames.AcroForm) is PdfDictionary form)
        {
            CheckDefaultAppearance(form);
        }
    }

    private void ConvertType3Fonts(PdfDictionary resources)
    {
        if (resources.GetResolved(PdfNames.Font) is not PdfDictionary fonts)
            return;

        foreach (var (_, value) in fonts)
        {
            if (PdfReference.ResolveIfReference(value) is not PdfDictionary font || font.GetName(PdfNames.Subtype) != PdfNames.Type3 || font.GetResolved(CharProcs) is not PdfDictionary procedures)
                continue;

            foreach (var (_, procedure) in procedures)
            {
                // The resources are those of the font, not of the procedure (9.6.4): the ones an edit adds go there
                var fontResources = font.GetResolved(PdfNames.Resources) as PdfDictionary ?? resources;
                if (PdfReference.ResolveIfReference(procedure) is PdfStream stream && EditStream(stream, fontResources, PdfMatrix.Identity, font))
                {
                    ContentStreamCount++;
                }
            }
        }
    }

    /// <summary>Reports the colors of a default appearance string (12.7.4.3), which the conversion keeps, when they are not in the target.</summary>
    private void CheckDefaultAppearance(PdfDictionary dictionary)
    {
        if (dictionary.GetResolved(DefaultAppearance) is not PdfString value)
            return;

        var target = _target switch
        {
            PdfDeviceColorSpace.Gray => "g",
            PdfDeviceColorSpace.Rgb => "rg",
            _ => "k",
        };
        foreach (var token in value.ToText().Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token is "g" or "rg" or "k" && token != target)
            {
                Keep("Kept the colors of the default appearances (/DA) of the form fields");
                return;
            }
        }
    }

    protected override bool OnOperator(EditRun run, string name, List<PdfObject> operands)
    {
        switch (name)
        {
            case "g" or "G":
                return ConvertDeviceColor(run, name == "G", PdfDeviceColorSpace.Gray, operands);
            case "rg" or "RG":
                return ConvertDeviceColor(run, name == "RG", PdfDeviceColorSpace.Rgb, operands);
            case "k" or "K":
                return ConvertDeviceColor(run, name == "K", PdfDeviceColorSpace.Cmyk, operands);
            case "cs" or "CS" when operands.Count >= 1:
                return ConvertSetColorSpace(run, name, operands[^1]);
            case "sc" or "scn" or "SC" or "SCN":
                return ConvertSetColor(run, name, operands);
            case "sh" when operands.Count >= 1 && operands[^1] is PdfName shadingName && _options.ConvertShadings:
                if (run.Resources?.Get<PdfDictionary>(PdfNames.Shading)?[shadingName] is { } shading)
                {
                    ConvertShading(shading, run.Resources);
                }

                return false;
            default:
                return false;
        }
    }

    protected override bool OnPaintImage(EditRun run, ImagePaint image)
    {
        if (!image.IsInline || !_options.ConvertImages || image.Dictionary.GetBoolean(PdfNames.ImageMask, defaultValue: false))
            return false;

        var space = image.Dictionary.GetResolved(PdfNames.ColorSpace) is { } colorSpace ? GetSpace(colorSpace, run.Resources) : new SpaceInfo(SpaceKind.Keep, null);
        if (space.Kind != SpaceKind.Convert)
            return false;

        DecodedImage? decoded;
        try
        {
            var limits = Document.Reader?.DecodeLimits ?? PdfDecodeLimits.Default;
            decoded = PdfImageDecoder.DecodeInline((PdfDictionary)image.Operands[0], image.InlineData, run.Resources, limits, _cache);
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException or PdfResourceLimitException)
        {
            Keep("Kept an inline image that cannot be decoded");
            return false;
        }

        if (decoded is null)
            return false;

        var (samples, alpha) = ConvertPixels(decoded.Image, IsDeviceGray(image.Dictionary.GetResolved(PdfNames.ColorSpace) ?? PdfNull.Instance));
        if (alpha is not null)
        {
            // An inline image has no soft mask: the transparency of its color key mask would be lost
            Keep("Kept an inline image with a color key mask");
            return false;
        }

        var dictionary = new PdfDictionary
        {
            [PdfName.Create("W")] = PdfInteger.Get(decoded.Width),
            [PdfName.Create("H")] = PdfInteger.Get(decoded.Height),
            [PdfName.Create("BPC")] = PdfInteger.Get(8),
            [ColorSpaceAbbreviation] = _target switch
            {
                PdfDeviceColorSpace.Gray => PdfName.Create("G"),
                PdfDeviceColorSpace.Rgb => PdfName.Create("RGB"),
                _ => PdfName.Create("CMYK"),
            },
            [PdfName.Create("F")] = PdfName.Create("Fl"),
        };
        if (image.Dictionary.GetBoolean(PdfNames.Interpolate, defaultValue: false))
        {
            dictionary[PdfName.Create("I")] = PdfBoolean.True;
        }

        run.EmitInlineImage(dictionary, FlateFilter.Encode(samples));
        ImageCount++;
        return true;
    }

    private bool ConvertDeviceColor(EditRun run, bool stroke, PdfDeviceColorSpace source, List<PdfObject> operands)
    {
        var deviceName = source switch
        {
            PdfDeviceColorSpace.Gray => PdfNames.DeviceGray,
            PdfDeviceColorSpace.Rgb => PdfNames.DeviceRGB,
            _ => PdfNames.DeviceCMYK,
        };
        var (kind, space, _, _) = GetSpace(deviceName, run.Resources);
        if (kind != SpaceKind.Convert || !TryReadNumbers(operands, space!.ComponentCount, out var components))
            return false;

        EmitColor(run, stroke, ConvertColor(space, components, source == PdfDeviceColorSpace.Gray));
        return true;
    }

    private bool ConvertSetColorSpace(EditRun run, string name, PdfObject value)
    {
        var stroke = name == "CS";
        var (kind, space, baseKind, _) = GetSpace(value, run.Resources);
        switch (kind)
        {
            case SpaceKind.Convert:
                // The operator of the target sets the color space and the color: the initial color of the space, converted
                EmitColor(run, stroke, ConvertColor(space!, space!.GetInitialColor(), IsDeviceGray(value)));
                return true;
            case SpaceKind.Pattern when baseKind == SpaceKind.Convert:
                // An uncolored tiling pattern: its color is given in the base color space, converted to the target. The
                // operators take the name of a color space of the resources (8.6.8)
                if (!_patternSpaceNames.TryGetValue(run, out var patternSpace))
                {
                    patternSpace = run.AddResource(PdfNames.ColorSpace, new PdfArray { Pattern, TargetName });
                    _patternSpaceNames.Add(run, patternSpace);
                }

                run.Emit(name, patternSpace);
                return true;
            default:
                return false;
        }
    }

    private bool ConvertSetColor(EditRun run, string name, List<PdfObject> operands)
    {
        var stroke = name is "SC" or "SCN";
        var value = stroke ? run.State.StrokeColorSpace : run.State.FillColorSpace;
        if (stroke ? run.State.StrokeColorSpaceInherited : run.State.FillColorSpaceInherited)
        {
            run.UsesInheritedState = true;
        }
        var (kind, space, baseKind, baseSpace) = GetSpace(value, run.Resources);
        if (kind == SpaceKind.Convert)
        {
            if (!TryReadNumbers(operands, space!.ComponentCount, out var components))
                return false;

            EmitColor(run, stroke, ConvertColor(space, components, IsDeviceGray(value)));
            return true;
        }

        if (kind == SpaceKind.Pattern && baseKind == SpaceKind.Convert && baseSpace is not null && operands.Count >= 1 && operands[^1] is PdfName patternName)
        {
            if (!TryReadNumbers(operands.GetRange(0, operands.Count - 1), baseSpace.ComponentCount, out var components))
                return false;

            var converted = ConvertColor(baseSpace, components, deviceGray: false);
            var result = new PdfObject[converted.Length + 1];
            for (var i = 0; i < converted.Length; i++)
            {
                result[i] = Number(converted[i]);
            }

            result[^1] = patternName;
            run.Emit(name, result);
            return true;
        }

        return false;
    }

    private void EmitColor(EditRun run, bool stroke, double[] color)
    {
        var name = (_target, stroke) switch
        {
            (PdfDeviceColorSpace.Gray, false) => "g",
            (PdfDeviceColorSpace.Gray, true) => "G",
            (PdfDeviceColorSpace.Rgb, false) => "rg",
            (PdfDeviceColorSpace.Rgb, true) => "RG",
            (_, false) => "k",
            (_, true) => "K",
        };
        var operands = new PdfObject[color.Length];
        for (var i = 0; i < color.Length; i++)
        {
            operands[i] = Number(color[i]);
        }

        run.Emit(name, operands);
    }

    private static PdfNumber Number(double value)
    {
        var rounded = Math.Round(value, 4, MidpointRounding.AwayFromZero);
        return rounded == Math.Round(rounded, MidpointRounding.AwayFromZero) ? PdfInteger.Get((int)rounded) : PdfReal.Get(rounded);
    }

    private static bool TryReadNumbers(List<PdfObject> operands, int count, out double[] components)
    {
        components = new double[count];
        if (operands.Count < count)
            return false;

        var start = operands.Count - count;
        for (var i = 0; i < count; i++)
        {
            if (operands[start + i] is not PdfNumber number || !double.IsFinite(number.DoubleValue))
                return false;

            components[i] = number.DoubleValue;
        }

        return true;
    }

    private static bool IsDeviceGray(PdfObject value) => value is PdfName { Value: "DeviceGray" or "G" };

    /// <summary>Converts a color to the target, in its components.</summary>
    private double[] ConvertColor(RenderColorSpace space, ReadOnlySpan<double> components, bool deviceGray)
    {
        if (_target == PdfDeviceColorSpace.Cmyk && _options.PreserveBlack && deviceGray && components.Length >= 1)
            return [0, 0, 0, Math.Clamp(1 - components[0], 0, 1)];

        var rgb = space.ToRgb(components);
        return FromRgb(Math.Clamp(rgb.R, 0, 1), Math.Clamp(rgb.G, 0, 1), Math.Clamp(rgb.B, 0, 1));
    }

    private double[] FromRgb(double red, double green, double blue)
    {
        if (_target == PdfDeviceColorSpace.Rgb)
            return [red, green, blue];

        if (_target == PdfDeviceColorSpace.Cmyk && _options.PreserveBlack && red <= 1e-6 && green <= 1e-6 && blue <= 1e-6)
            return [0, 0, 0, 1];

        if (_cmyk is not null)
        {
            // A content uses a few colors many times
            var key = (red, green, blue);
            if (!_inks.TryGetValue(key, out var inks))
            {
                inks = new double[4];
                _cmyk.Convert(red, green, blue, inks);
                if (_inks.Count >= MaxCachedColors)
                {
                    _inks.Clear();
                }

                _inks.Add(key, inks);
            }

            return inks;
        }

        ReadOnlySpan<float> source = [(float)red, (float)green, (float)blue];
        Span<float> destination = stackalloc float[1];
        _transform!.Convert(source, destination);
        return [destination[0]];
    }

    /// <summary>Converts the pixels of a decoded image to 8-bit samples of the target, with the alpha when some pixels are not opaque.</summary>
    private (byte[] Samples, byte[]? Alpha) ConvertPixels(Image<Rgba32> image, bool deviceGray)
    {
        var count = image.Width * image.Height;
        var rgb = new byte[count * 3];
        byte[]? alpha = null;
        image.Frames[0].ProcessPixelRows(rows =>
        {
            var index = 0;
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    rgb[(3 * index) + 0] = pixel.R;
                    rgb[(3 * index) + 1] = pixel.G;
                    rgb[(3 * index) + 2] = pixel.B;
                    if (pixel.A != 255)
                    {
                        alpha ??= CreateOpaque(count);
                        alpha[index] = pixel.A;
                    }

                    index++;
                }
            }
        });

        if (_target == PdfDeviceColorSpace.Rgb)
            return (rgb, alpha);

        var samples = new byte[count * TargetComponents];

        // The grays of a DeviceGray image become the black ink alone, as the gray colors of the content
        if (_target == PdfDeviceColorSpace.Cmyk && _options.PreserveBlack && deviceGray)
        {
            for (var i = 0; i < count; i++)
            {
                samples[(4 * i) + 3] = (byte)(255 - rgb[3 * i]);
            }

            return (samples, alpha);
        }
        if (_cmyk is null)
        {
            _transform!.Convert(rgb, samples);
            return (samples, alpha);
        }

        // Each color of the image is converted once
        var indexes = new Dictionary<int, int>();
        var colors = new List<float>();
        var pixelColors = new int[count];
        for (var i = 0; i < count; i++)
        {
            var key = (rgb[3 * i] << 16) | (rgb[(3 * i) + 1] << 8) | rgb[(3 * i) + 2];
            if (!indexes.TryGetValue(key, out var index))
            {
                index = indexes.Count;
                indexes.Add(key, index);
                colors.Add(rgb[3 * i] / 255f);
                colors.Add(rgb[(3 * i) + 1] / 255f);
                colors.Add(rgb[(3 * i) + 2] / 255f);
            }

            pixelColors[i] = index;
        }

        var inks = new float[indexes.Count * 4];
        _cmyk.Convert(colors.ToArray(), inks);
        for (var i = 0; i < count; i++)
        {
            var index = pixelColors[i];
            if (_options.PreserveBlack && rgb[3 * i] == 0 && rgb[(3 * i) + 1] == 0 && rgb[(3 * i) + 2] == 0)
            {
                samples[(4 * i) + 3] = 255;
                continue;
            }

            for (var ink = 0; ink < 4; ink++)
            {
                samples[(4 * i) + ink] = RenderColorSpace.ToByte(inks[(4 * index) + ink]);
            }
        }

        return (samples, alpha);

        static byte[] CreateOpaque(int count)
        {
            var result = new byte[count];
            result.AsSpan().Fill(255);
            return result;
        }
    }

    /// <summary>Gets what becomes of the colors of a color space: its kind, the color space to read its colors, and the base of a pattern color space.</summary>
    private SpaceInfo GetSpace(PdfObject value, PdfDictionary? resources, int depth = 0)
    {
        // A color space can refer to itself, by a name of the resources or by the base of an array
        if (depth > MaxSpaceDepth)
        {
            Keep("Kept the colors of a color space nested too deeply");
            return new SpaceInfo(SpaceKind.Keep, null);
        }

        var resolved = PdfReference.ResolveIfReference(value);
        if (resolved is PdfName name)
        {
            switch (name.Value)
            {
                case "DeviceGray" or "G":
                    return GetDeviceSpace(PdfDeviceColorSpace.Gray, RenderColorSpace.Gray, resources);
                case "DeviceRGB" or "RGB":
                    return GetDeviceSpace(PdfDeviceColorSpace.Rgb, RenderColorSpace.Rgb, resources);
                case "DeviceCMYK" or "CMYK":
                    return GetDeviceSpace(PdfDeviceColorSpace.Cmyk, RenderColorSpace.Cmyk, resources);
                case "Pattern":
                    return new SpaceInfo(SpaceKind.Pattern, null);
            }

            // A named color space of the resources
            if (resources?.Get<PdfDictionary>(PdfNames.ColorSpace)?[name] is not { } named)
            {
                Keep("Kept the colors of the color space /" + name.Value + ", which the resources do not define");
                return new SpaceInfo(SpaceKind.Keep, null);
            }

            return GetSpace(named, resources, depth + 1);
        }

        if (resolved is not PdfArray { Count: > 0 } array || array.GetResolved(0) is not PdfName family)
        {
            Keep("Kept the colors of an invalid color space");
            return new SpaceInfo(SpaceKind.Keep, null);
        }

        if (family == Pattern)
        {
            if (array.Count < 2)
                return new SpaceInfo(SpaceKind.Pattern, null);

            var patternBase = GetSpace(array[1], resources, depth + 1);
            return new SpaceInfo(SpaceKind.Pattern, null, patternBase.Kind, patternBase.Space);
        }

        if (family == Separation && array.Count >= 2 && array.GetResolved(1) is PdfName { Value: "All" or "None" })
            return new SpaceInfo(SpaceKind.Keep, null);

        if (_options.PreserveSpotColors && (family == Separation || family == DeviceN))
        {
            Keep(family == Separation && array.GetResolved(1) is PdfName colorant ? "Kept the spot color /" + colorant.Value : "Kept the colors of a DeviceN color space");
            return new SpaceInfo(SpaceKind.Keep, null);
        }

        if (family == Indexed && array.Count >= 2 && GetSpace(array[1], resources, depth + 1).Kind == SpaceKind.Keep)
            return new SpaceInfo(SpaceKind.Keep, null);

        try
        {
            return new SpaceInfo(SpaceKind.Convert, RenderColorSpace.Read(array, resources, _cache));
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException or PdfResourceLimitException)
        {
            Keep("Kept the colors of a color space that cannot be read: /" + family.Value);
            return new SpaceInfo(SpaceKind.Keep, null);
        }
    }

    /// <summary>
    /// Gets what becomes of the colors of a device color space: a default color space of the resources replaces it (8.6.5.6),
    /// and its colors are converted even in the target, whose default color space the conversion removes.
    /// </summary>
    private SpaceInfo GetDeviceSpace(PdfDeviceColorSpace family, RenderColorSpace device, PdfDictionary? resources)
    {
        try
        {
            var space = RenderColorSpace.ResolveDevice(device, resources, _cache);
            if (!ReferenceEquals(space, device))
                return new SpaceInfo(SpaceKind.Convert, space);
        }
        catch (PdfResourceLimitException)
        {
            Keep("Kept the colors of a default color space that cannot be read");
            return new SpaceInfo(SpaceKind.Keep, null);
        }

        return new SpaceInfo(_target == family ? SpaceKind.Target : SpaceKind.Convert, device);
    }

    private void Keep(string description)
    {
        if (_keptColorSet.Add(description))
        {
            _keptColors.Add(description);
        }
    }

    private void ConvertResources(PdfDictionary resources)
    {
        _cache.BeginPage();

        // The colors of the target the conversion writes are not replaced by a default color space
        if (resources.GetResolved(PdfNames.ColorSpace) is PdfDictionary colorSpaces)
        {
            colorSpaces.Remove(PdfName.Create(_target switch
            {
                PdfDeviceColorSpace.Gray => "DefaultGray",
                PdfDeviceColorSpace.Rgb => "DefaultRGB",
                _ => "DefaultCMYK",
            }));
        }

        if (resources.GetResolved(PdfNames.ExtGState) is PdfDictionary states)
        {
            foreach (var (_, value) in states)
            {
                if (PdfReference.ResolveIfReference(value) is PdfDictionary state && state.GetResolved(PdfNames.SMask) is PdfDictionary softMask && softMask.ContainsKey(SoftMaskGroup))
                {
                    Keep("Kept the colors of the soft masks of the graphics states");
                }
            }
        }

        if (resources.GetResolved(PdfNames.XObject) is PdfDictionary xobjects)
        {
            foreach (var (_, value) in xobjects)
            {
                if (PdfReference.ResolveIfReference(value) is not PdfStream stream)
                    continue;

                if (stream.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Image)
                {
                    if (_options.ConvertImages && value is PdfReference reference)
                    {
                        ConvertImage(reference, stream, resources);
                    }
                }
                else
                {
                    ConvertGroup(stream.Dictionary);
                }
            }
        }

        if (!_options.ConvertShadings)
            return;

        if (resources.GetResolved(PdfNames.Shading) is PdfDictionary shadings)
        {
            foreach (var (_, value) in shadings)
            {
                ConvertShading(value, resources);
            }
        }

        if (resources.GetResolved(PdfNames.Pattern) is PdfDictionary patterns)
        {
            foreach (var (_, value) in patterns)
            {
                var pattern = PdfReference.ResolveIfReference(value) switch
                {
                    PdfStream stream => stream.Dictionary,
                    PdfDictionary dictionary => dictionary,
                    _ => null,
                };
                if (pattern?.GetInteger(PatternType, 0) == 2 && pattern[PdfNames.Shading] is { } shading)
                {
                    ConvertShading(shading, resources);
                }
            }
        }
    }

    /// <summary>Converts an image XObject: its object becomes a new image of the target, with the other entries of its dictionary.</summary>
    private void ConvertImage(PdfReference reference, PdfStream stream, PdfDictionary resources)
    {
        var dictionary = stream.Dictionary;
        if (!_images.Add(stream) || dictionary.GetBoolean(PdfNames.ImageMask, defaultValue: false))
            return;

        var filters = PdfFilterPipeline.GetFilterNames(dictionary);
        var isJpx = filters.Count > 0 && filters[^1] == PdfNames.JPXDecode;
        if (dictionary.GetResolved(PdfNames.ColorSpace) is { } colorSpace)
        {
            if (GetSpace(colorSpace, resources).Kind != SpaceKind.Convert)
                return;
        }
        else if (!isJpx)
        {
            return;
        }

        // The premultiplied colors of a soft mask with a matte color are in the color space of the image
        var softMask = dictionary.GetResolved(PdfNames.SMask) as PdfStream;
        if (softMask?.Dictionary.ContainsKey(Matte) == true)
        {
            Keep("Kept an image whose soft mask has a matte color");
            return;
        }

        // The image is decoded without its soft mask and its stencil mask, which it keeps: only the color key mask becomes a soft mask
        var mask = dictionary[PdfNames.Mask];
        var stencil = PdfReference.ResolveIfReference(mask ?? PdfNull.Instance) is PdfStream;
        var smask = dictionary[PdfNames.SMask];
        dictionary.Remove(PdfNames.SMask);
        if (stencil)
        {
            dictionary.Remove(PdfNames.Mask);
        }

        DecodedImage? decoded;
        try
        {
            decoded = PdfImageDecoder.Decode(stream, resources, _cache);
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException or PdfResourceLimitException)
        {
            decoded = null;
        }
        finally
        {
            if (smask is not null)
            {
                dictionary[PdfNames.SMask] = smask;
            }

            if (stencil)
            {
                dictionary[PdfNames.Mask] = mask;
            }
        }

        if (decoded is null)
        {
            Keep("Kept an image that cannot be decoded");
            return;
        }

        var (samples, alpha) = ConvertPixels(decoded.Image, IsDeviceGray(dictionary.GetResolved(PdfNames.ColorSpace) ?? PdfNull.Instance));
        var softMaskImage = alpha is not null && smask is null ? new PdfImage(decoded.Width, decoded.Height, PdfDeviceColorSpace.Gray, 8, alpha, filter: null, iccProfile: null, softMask: null) : null;
        PdfImage image;
        if (softMaskImage is null && filters.Count > 0 && filters[^1] == PdfNames.DCTDecode)
        {
            using Image pixels = _target switch
            {
                PdfDeviceColorSpace.Gray => Image.ImportPixelBytes<Gray8>(samples, decoded.Width, decoded.Height),
                PdfDeviceColorSpace.Rgb => Image.ImportPixelBytes<Rgb24>(samples, decoded.Width, decoded.Height),
                _ => Image.ImportPixelBytes<Cmyk32>(samples, decoded.Width, decoded.Height),
            };
            image = PdfImage.FromImageAsJpeg(pixels, new JpegEncoder { Quality = _options.JpegQuality });
        }
        else
        {
            image = new PdfImage(decoded.Width, decoded.Height, _target, 8, samples, filter: null, iccProfile: null, softMaskImage);
        }

        var converted = image.CreateStream(Document);
        foreach (var (key, value) in dictionary)
        {
            if (SampleEntries.Contains(key) || (key == PdfNames.Mask && !stencil) || (key == PdfNames.SMask && isJpx && smask is null))
                continue;

            converted.Dictionary[key] = value;
        }

        Document.Objects.Set(reference, converted);
        _images.Add(converted);
        ImageCount++;
    }

    /// <summary>Converts a shading in place: its function becomes a sampled function of the target, and its color space the target.</summary>
    private void ConvertShading(PdfObject value, PdfDictionary? resources)
    {
        var shading = PdfReference.ResolveIfReference(value) switch
        {
            PdfStream stream => stream.Dictionary,
            PdfDictionary dictionary => dictionary,
            _ => null,
        };
        if (shading is null || !_shadings.Add(shading) || shading.GetResolved(PdfNames.ColorSpace) is not { } colorSpace)
            return;

        var (kind, space, _, _) = GetSpace(colorSpace, resources);
        if (kind != SpaceKind.Convert)
            return;

        var type = shading.GetInteger(ShadingType, 0);
        if (shading[Function] is not { } functionObject)
        {
            Keep("Kept the colors of a mesh shading without a function");
            return;
        }

        PdfStream sampled;
        try
        {
            var function = RenderFunction.Read(functionObject, _cache);
            var inputs = type == 1 ? 2 : 1;
            if (function.InputCount != inputs)
            {
                Keep("Kept a shading whose function does not take the inputs of its type");
                return;
            }

            if (function.OutputCount < space!.ComponentCount)
            {
                Keep("Kept a shading whose function does not give the colors of its color space");
                return;
            }

            sampled = CreateSampledFunction(function, space, inputs);
        }
        catch (Exception ex) when (ex is InvalidPdfContentException or UnsupportedPdfFeatureException or PdfResourceLimitException)
        {
            Keep("Kept a shading whose function cannot be read");
            return;
        }

        if (RenderFunction.ReadNumbers(shading.Get<PdfArray>(Background)) is { } background && background.Length == space.ComponentCount)
        {
            shading[Background] = PdfArray.FromNumbers(ConvertColor(space, background, IsDeviceGray(colorSpace)));
        }

        shading[PdfNames.ColorSpace] = TargetName;
        shading[Function] = Document.Objects.Add(sampled);
        ShadingCount++;
    }

    /// <summary>Samples a function of one or two inputs that gives colors of a color space into a sampled function of the target (7.10.2).</summary>
    private PdfStream CreateSampledFunction(RenderFunction function, RenderColorSpace space, int inputs)
    {
        var size = inputs == 1 ? OneInputSamples : TwoInputSamples;
        var (start0, end0) = function.GetDomain(0);
        var (start1, end1) = inputs == 2 && function.InputCount >= 2 ? function.GetDomain(1) : (0d, 1d);
        var count = inputs == 1 ? size : size * size;
        var data = new byte[count * TargetComponents];
        Span<double> input = stackalloc double[2];
        var output = new double[Math.Max(function.OutputCount, space.ComponentCount)];
        for (var i = 0; i < count; i++)
        {
            input[0] = start0 + ((end0 - start0) * (i % size) / (size - 1));
            input[1] = start1 + ((end1 - start1) * (i / size) / (size - 1));
            function.Evaluate(input[..Math.Max(1, function.InputCount)], output);
            var color = ConvertColor(space, output.AsSpan(0, space.ComponentCount), deviceGray: false);
            for (var c = 0; c < color.Length; c++)
            {
                data[(i * TargetComponents) + c] = RenderColorSpace.ToByte(color[c]);
            }
        }

        var range = new double[TargetComponents * 2];
        for (var c = 0; c < TargetComponents; c++)
        {
            range[(2 * c) + 1] = 1;
        }

        var dictionary = new PdfDictionary
        {
            [FunctionType] = PdfInteger.Get(0),
            [Domain] = inputs == 1 ? PdfArray.FromNumbers(start0, end0) : PdfArray.FromNumbers(start0, end0, start1, end1),
            [Range] = PdfArray.FromNumbers(range),
            [PdfNames.Size] = inputs == 1 ? PdfArray.FromNumbers(size) : PdfArray.FromNumbers(size, size),
            [BitsPerSample] = PdfInteger.Get(8),
        };
        return new PdfStream(dictionary, data);
    }

    /// <summary>Sets the blending color space of a transparency group (11.4.7) to the target.</summary>
    private void ConvertGroup(PdfDictionary dictionary)
    {
        if (dictionary.GetResolved(PdfNames.Group) is not PdfDictionary group || !_groups.Add(group) || group.GetResolved(ColorSpaceAbbreviation) is not { } colorSpace)
            return;

        if (GetSpace(colorSpace, dictionary.GetResolved(PdfNames.Resources) as PdfDictionary).Kind == SpaceKind.Convert)
        {
            group[ColorSpaceAbbreviation] = TargetName;
        }
    }

    /// <summary>Converts the colors of an annotation: given by the number of their components, gray, RGB or CMYK (12.5.2).</summary>
    private bool ConvertAnnotation(PdfDictionary annotation)
    {
        CheckDefaultAppearance(annotation);
        var changed = ConvertColorArray(annotation, Color);
        changed |= ConvertColorArray(annotation, InteriorColor);
        if (annotation.GetResolved(AppearanceCharacteristics) is PdfDictionary characteristics)
        {
            changed |= ConvertColorArray(characteristics, BorderColor);
            changed |= ConvertColorArray(characteristics, BackgroundColor);
        }

        return changed;
    }

    private bool ConvertColorArray(PdfDictionary dictionary, PdfName key)
    {
        if (RenderFunction.ReadNumbers(dictionary.Get<PdfArray>(key)) is not { Length: 1 or 3 or 4 } components || components.Length == TargetComponents || !components.All(double.IsFinite))
            return false;

        var space = components.Length switch
        {
            1 => RenderColorSpace.Gray,
            3 => RenderColorSpace.Rgb,
            _ => RenderColorSpace.Cmyk,
        };
        dictionary[key] = PdfArray.FromNumbers(ConvertColor(space, components, components.Length == 1));
        return true;
    }
}
