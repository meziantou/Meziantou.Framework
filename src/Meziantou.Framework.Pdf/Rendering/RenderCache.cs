using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Fonts;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.Typography;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Colors;
using Meziantou.Framework.Pdf.Rendering.Functions;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Rendering.Shadings;

namespace Meziantou.Framework.Pdf.Rendering;

/// <summary>
/// What the rendering of the pages of a document reads once and uses many times: the color spaces, functions, fonts,
/// images, contents and meshes of the document, kept from one page to the next, and the budget of the work of the page
/// being rendered.
/// </summary>
/// <remarks>
/// The objects are found by the objects of the document they are made from, and by the color spaces of the resources
/// for those that depend on them (<c>/DefaultRGB</c>, a named color space). When the caches hold more than
/// <c>maxCachedBytes</c>, they drop the images and the contents used the longest ago, and they are emptied between two
/// pages when this is not enough; what a page creates for itself (the images of its soft masks and of its patterns) is
/// released when the page is rendered.
/// </remarks>
/// <param name="options">The options of the rendering.</param>
/// <param name="maxCachedBytes">The largest size of the objects the caches keep, measured roughly.</param>
internal sealed partial class RenderCache(PdfRenderOptions options, long maxCachedBytes = 256L * 1024 * 1024) : IDisposable
{
    // The sides of the images of the documents: scans and strips are longer than the images Imaging reads by default, and
    // the number of pixels bounds the memory
    private const int MaxContentImageDimension = 1 << 20;

    // The pixels of a compressed image that is decoded at a reduced resolution
    private const long MaxReducedImagePixels = 1L << 30;

    // The samples of the functions a page reads
    private const long MaxFunctionBytes = 256L * 1024 * 1024;

    // The temporary buffers of the font code
    private const long MaxFontAllocationBytes = 64L * 1024 * 1024;

    // The images of the soft masks a page renders once for the drawings they mask, at the size of the device
    private const int MaxSoftMaskImages = 2;
    private const long MaxSoftMaskPixels = 16L * 1024 * 1024;

    // A rough cost of the objects whose size is not measured: a color space, a function, a font
    private const long ObjectCost = 1024;

    // The masks of the glyphs of PdfGlyphRendering.Cached, kept from one page to the next
    private const long MaxGlyphMaskBytes = 16L * 1024 * 1024;

    // The steps of the functions (an instruction of a calculator function, a sample of a table) that are one operation of
    // the page, and the ones done before they are charged: a step is much cheaper than the check of the budget
    private const int FunctionStepsPerOperation = 32;
    private const int MaxPendingFunctionSteps = 64 * 1024;

    // The pixels of a JBIG2 image that are one operation of the page
    private const int CodedPixelsPerOperation = 32;

    private readonly Dictionary<(PdfObject Value, PdfDictionary? ColorSpaces), RenderColorSpace> _colorSpaces = new(ReferenceKeyComparer.Instance);
    private readonly Dictionary<PdfObject, RenderFunction> _functions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfObject, object?> _objects = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfObject, Rgba32[]> _shadingColors = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfDictionary, bool> _blendModes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStream, Mesh> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SoftMaskKey, SoftMaskEntry> _softMasks = [];
    private readonly Dictionary<PdfObject, RenderHalftone?> _halftones = new(ReferenceEqualityComparer.Instance);
    private readonly List<IDisposable> _cachedDisposables = [];
    private readonly List<IDisposable> _pageDisposables = [];
    private int _creating;
    private int _softMaskImages;
    private long _operations;
    private long _cachedBytes;
    private long _functionBytes;
    private long _functionSteps;
    private CancellationToken _cancellationToken;

    public PdfRenderOptions Options { get; } = options;

    /// <summary>Gets or sets the colorant whose plate the page is rendered as, or <see langword="null"/> for the colors of the page.</summary>
    public string? Plate { get; set; } = options.Plate;

    public FontEnvironment FontEnvironment { get; } = new PooledFontEnvironment(FontResourceLimits.Default, MaxFontAllocationBytes);

    /// <summary>Gets the cache of the masks of the glyphs, or <see langword="null"/> when the glyphs are filled where they are (<see cref="PdfGlyphRendering.Exact"/>).</summary>
    public GlyphCache? GlyphMasks { get; } = options.GlyphRendering == PdfGlyphRendering.Cached ? new GlyphCache(MaxGlyphMaskBytes) : null;

    /// <summary>Gets or sets the resolution of the device of the page being rendered, in pixels per inch: the size of the cells of the halftones of type 1.</summary>
    public double DeviceResolution { get; set; } = 72;

    /// <summary>Gets the size of the objects the caches keep, measured roughly.</summary>
    public long CachedBytes => _cachedBytes + (DerivedObjects.Weight * DerivedObjectCache.BytesPerUnit);

    /// <summary>Gets what the fonts, the color spaces and the images share: CMaps, widths, font programs, profiles, color tables.</summary>
    public DerivedObjectCache DerivedObjects { get; } = new();

    /// <summary>Starts the rendering of a page: its work is counted from 0, and the caches are emptied when they hold too much.</summary>
    /// <param name="cancellationToken">The token of the rendering of the page, which <see cref="Charge"/> checks.</param>
    public void BeginPage(CancellationToken cancellationToken = default)
    {
        _operations = 0;
        _functionBytes = 0;
        _functionSteps = 0;
        _cancellationToken = cancellationToken;
        if (CachedBytes > maxCachedBytes)
        {
            ClearObjects();
        }
    }

    /// <summary>Ends the rendering of a page: what it created for itself is released.</summary>
    public void EndPage()
    {
        foreach (var entry in _softMasks.Values)
        {
            entry.Image?.Dispose();
        }

        _softMasks.Clear();
        _softMaskImages = 0;
        foreach (var halftone in _halftones.Values)
        {
            halftone?.Dispose();
        }

        _halftones.Clear();
        DropTiles();
        _cancellationToken = default;
        DisposeAll(_pageDisposables);
    }

    /// <summary>Gets a color space read from an array, which the color spaces of the resources it is read with may change (8.6.5.6).</summary>
    public RenderColorSpace GetColorSpace(PdfObject key, PdfDictionary? resources, Func<RenderColorSpace> create)
    {
        var cacheKey = (key, GetColorSpaces(resources));
        if (!_colorSpaces.TryGetValue(cacheKey, out var value))
        {
            value = create();
            _colorSpaces[cacheKey] = value;
            _cachedBytes += ObjectCost;
        }

        return value;
    }

    /// <summary>Gets the decoded data of a stream that several objects can refer to, such as the map of the glyphs of a font. It must not be changed.</summary>
    /// <exception cref="InvalidPdfContentException">The stream cannot be decoded.</exception>
    public byte[] GetSharedData(PdfStream stream)
    {
        return DerivedObjects.GetOrCreate(stream, Decode, static data => data.Length / DerivedObjectCache.BytesPerUnit) ?? throw new InvalidPdfContentException("The data of a stream cannot be decoded");

        byte[]? Decode()
        {
            try
            {
                return stream.GetDecodedData();
            }
            catch (Exception ex) when (IsContentError(ex))
            {
                return null;
            }
        }
    }

    /// <summary>Gets the ICC profile of a stream that several color spaces and images can refer to, or <see langword="null"/> when it cannot be read.</summary>
    public IccProfile? GetIccProfile(PdfStream stream)
    {
        return DerivedObjects.GetOrCreate(stream, Read, static profile => profile.Data.Length / DerivedObjectCache.BytesPerUnit);

        IccProfile? Read()
        {
            try
            {
                return new IccProfile(new MetadataBlob(stream.GetDecodedData()));
            }
            catch (Exception ex) when (ex is InvalidImageContentException or UnsupportedImageFeatureException or InvalidPdfContentException or ArgumentException)
            {
                return null;
            }
        }
    }

    /// <summary>Gets a halftone of the page being rendered, reading it once: its screens depend on the resolution of the page, and its images on the size of the device.</summary>
    public RenderHalftone? GetHalftone(PdfObject value, Func<RenderHalftone?> create)
    {
        var key = PdfReference.ResolveIfReference(value);
        if (!_halftones.TryGetValue(key, out var halftone))
        {
            halftone = create();
            _halftones[key] = halftone;
        }

        return halftone;
    }

    public RenderFunction GetFunction(PdfObject value)
    {
        var key = PdfReference.ResolveIfReference(value);
        if (!_functions.TryGetValue(key, out var function))
        {
            function = RenderFunction.Read(key, this);
        }

        return function;
    }

    /// <summary>Gets a function that was already read, as a whole function or as a part of another one.</summary>
    public bool TryGetFunction(PdfObject value, [NotNullWhen(true)] out RenderFunction? function) => _functions.TryGetValue(value, out function);

    /// <summary>Keeps a function that was read.</summary>
    public void AddFunction(PdfObject value, RenderFunction function)
    {
        _functions[value] = function;
        _cachedBytes += ObjectCost;
    }

    /// <summary>Counts the memory a function needs, before it is allocated.</summary>
    /// <exception cref="PdfResourceLimitException">The functions of the page need more than <see cref="MaxFunctionBytes"/>.</exception>
    public void ChargeFunctionMemory(long bytes)
    {
        _functionBytes += bytes;
        if (_functionBytes > MaxFunctionBytes)
            throw new PdfResourceLimitException("The functions of the page have too many samples");

        _cachedBytes += bytes;
    }

    /// <summary>Gets the colors an axial or radial shading takes along its axis, computing them once: a shading is often painted many times.</summary>
    public Rgba32[] GetShadingColors(PdfDictionary shading, Func<Rgba32[]> create)
    {
        if (!_shadingColors.TryGetValue(shading, out var colors))
        {
            colors = create();
            _shadingColors[shading] = colors;
            _cachedBytes += colors.Length * 4L;
        }

        return colors;
    }

    /// <summary>
    /// Gets the triangles of a mesh shading, reading its stream once: a shading pattern is rasterized for each drawing
    /// it paints, each glyph of a text. The color space of a shading does not depend on resources.
    /// </summary>
    public Mesh GetMesh(PdfStream stream, Func<Mesh> create)
    {
        if (!_meshes.TryGetValue(stream, out var mesh))
        {
            mesh = create();
            _meshes[stream] = mesh;
            _cachedBytes += ObjectCost + (mesh.Triangles.Count * 256L);
        }

        return mesh;
    }

    /// <summary>Gets an object made from a PDF object (a font), creating it once; a failure is cached as <see langword="null"/>.</summary>
    public T? GetOrCreate<T>(PdfObject key, Func<T?> create)
        where T : class => GetOrCreate(key, create, static create => create());

    /// <summary>
    /// Gets an object made from a PDF object (a font), creating it once; a failure is cached as <see langword="null"/>.
    /// The state is given to the function, which then needs no closure: for the callers that get an object many times.
    /// </summary>
    public T? GetOrCreate<TState, T>(PdfObject key, TState state, Func<TState, T?> create)
        where T : class
    {
        if (_objects.TryGetValue(key, out var value))
            return value as T;

        T? result;
        _creating++;
        try
        {
            result = create(state);
        }
        catch (Exception ex) when (IsContentError(ex))
        {
            result = null;
        }
        finally
        {
            _creating--;
        }

        _objects[key] = result;
        _cachedBytes += ObjectCost;
        return result;
    }

    /// <summary>
    /// Gets the image of a soft mask rendered over the device, when the mask masks several drawings of the page (the
    /// glyphs of a text): the first drawing renders the mask itself (<see langword="null"/>), the next ones use the
    /// image, which <paramref name="render"/> draws once.
    /// </summary>
    public Image<Rgba32>? GetSoftMaskImage(SoftMaskKey key, DrawingAction render)
    {
        if (!_softMasks.TryGetValue(key, out var entry))
        {
            _softMasks[key] = new SoftMaskEntry();
            return null;
        }

        if (entry.Image is not null || entry.IsUncached)
            return entry.Image;

        entry.IsUncached = true;
        if (_softMaskImages >= MaxSoftMaskImages || (long)key.Width * key.Height > MaxSoftMaskPixels)
            return null;

        Charge(((long)key.Width * key.Height / 1024) + 1);
        var image = new Image<Rgba32>(key.Width, key.Height, Options.Configuration);
        try
        {
            image.Draw(render);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        entry.Image = image;
        entry.IsUncached = false;
        _softMaskImages++;
        return image;
    }

    /// <summary>
    /// Gets a value indicating whether the graphics states of resources, or of the forms they paint, set a blend mode
    /// other than Normal: an isolated group without them composites as its content does (11.4.8).
    /// </summary>
    public bool UsesBlendModes(PdfDictionary? resources) => UsesBlendModes(resources, depth: 0);

    private bool UsesBlendModes(PdfDictionary? resources, int depth)
    {
        if (resources is null)
            return false;

        if (_blendModes.TryGetValue(resources, out var value))
            return value;

        // Assumed while the resources are visited, so that a cycle of forms ends
        _blendModes[resources] = depth > 8;
        if (depth > 8)
            return true;

        var result = false;
        if (resources.Get<PdfDictionary>(PdfNames.ExtGState) is { } states)
        {
            foreach (var (_, state) in states)
            {
                if (PdfReference.ResolveIfReference(state) is PdfDictionary dictionary && dictionary.GetResolved(PdfName.Create("BM")) switch
                {
                    null => false,
                    PdfName { Value: "Normal" or "Compatible" } => false,
                    PdfArray { Count: > 0 } modes => modes.GetResolved(0) is not PdfName { Value: "Normal" or "Compatible" },
                    _ => true,
                })
                {
                    result = true;
                    break;
                }
            }
        }

        if (!result && resources.Get<PdfDictionary>(PdfNames.XObject) is { } xobjects)
        {
            foreach (var (_, xobject) in xobjects)
            {
                if (PdfReference.ResolveIfReference(xobject) is PdfStream { } form && form.Dictionary.GetName(PdfNames.Subtype) == PdfNames.Form
                    && UsesBlendModes(form.Dictionary.Get<PdfDictionary>(PdfNames.Resources), depth + 1))
                {
                    result = true;
                    break;
                }
            }
        }

        _blendModes[resources] = result;
        return result;
    }

    /// <summary>
    /// Indicates whether an exception is an error of the content of the document, which the rendering skips: a damaged
    /// object, or an image or a font beyond the limits of the libraries that decode it. The decoder of the images reports
    /// the limits of Imaging as a <see cref="PdfResourceLimitException"/> that wraps them, and marks its own
    /// (<see cref="PdfResourceLimitException.IsImageLimit"/>): the limits of the page (its
    /// operations, the memory of its functions) are not errors of the content.
    /// </summary>
    public static bool IsContentError(Exception exception) => exception is InvalidPdfContentException or UnsupportedPdfFeatureException or InvalidFontException or UnsupportedFontFeatureException or FontResourceLimitException or Imaging.InvalidImageContentException or Imaging.UnknownImageFormatException or Imaging.UnsupportedImageFeatureException or Imaging.ImageResourceLimitException or PdfResourceLimitException { InnerException: Imaging.ImageResourceLimitException } or PdfResourceLimitException { IsImageLimit: true };

    /// <summary>
    /// Keeps an object (an image) until it is not used anymore, then disposes of it: with the item of the cache it is
    /// created for (<see cref="RentImage"/>), with the caches when it is created for one of them
    /// (<see cref="GetOrCreate{T}(PdfObject, Func{T})"/>), else when the page is rendered.
    /// </summary>
    public T Track<T>(T value)
        where T : IDisposable
    {
        if (_itemDisposables is { } disposables)
        {
            disposables.Add(value);
        }
        else if (_creating > 0)
        {
            _cachedDisposables.Add(value);
        }
        else
        {
            _pageDisposables.Add(value);
        }

        return value;
    }

    public void Dispose()
    {
        EndPage();
        ClearObjects();
    }

    /// <summary>
    /// Gets the configuration of the images of the document: the one of the options, read leniently as viewers do (a JPEG
    /// file without its end marker, for instance). Without one, the sides of the images have a higher limit.
    /// </summary>
    public ImageConfiguration ContentImageConfiguration => field ??= CreateContentImageConfiguration(Options.Configuration, ImageResourceLimits.DefaultMaxFramePixels);

    /// <summary>
    /// Gets the configuration that reads a compressed image too large to be decoded at its full resolution, or
    /// <see langword="null"/> when such an image is an error: only the images that are drawn can lose their details, not the
    /// ones that are extracted, converted or redacted, and the limits the application sets apply to the full resolution.
    /// </summary>
    public ImageConfiguration? ReducedImageConfiguration => ReducesLargeImages && Options.Configuration is null
        ? field ??= CreateContentImageConfiguration(configuration: null, MaxReducedImagePixels)
        : null;

    /// <summary>Gets a value indicating whether the images are only drawn: the largest ones are decoded at a reduced resolution.</summary>
    public bool ReducesLargeImages { get; init; }

    private static ImageConfiguration CreateContentImageConfiguration(ImageConfiguration? configuration, long maxFramePixels)
    {
        if (configuration is null)
        {
            return new ImageConfiguration
            {
                DecodingStrictness = DecodingStrictness.Lenient,
                Limits = new ImageResourceLimits { MaxWidth = MaxContentImageDimension, MaxHeight = MaxContentImageDimension, MaxFramePixels = maxFramePixels },
            };
        }

        return new ImageConfiguration
        {
            DecodingStrictness = DecodingStrictness.Lenient,
            Limits = configuration.Limits,
            OpenExrDecoding = configuration.OpenExrDecoding,
            Jpeg2000Decoding = configuration.Jpeg2000Decoding,
            PnmDecoding = configuration.PnmDecoding,
            Codecs = configuration.Codecs,
            BufferAllocator = configuration.BufferAllocator,
            MaxDegreeOfParallelism = configuration.MaxDegreeOfParallelism,
        };
    }

    /// <summary>Creates the working storage of the outlines of a font, disposed of with the cache.</summary>
    public GlyphScratch CreateGlyphScratch(FontEnvironment environment, string name) => Track(new GlyphScratch(environment.CreateAllocator(name)));

    /// <summary>Charges the work of the page.</summary>
    /// <exception cref="PdfResourceLimitException">The page does more work than <see cref="PdfRenderOptions.MaxOperations"/>.</exception>
    /// <exception cref="OperationCanceledException">The rendering of the page was canceled.</exception>
    public void Charge(long count)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        _operations += Math.Max(count, 1);
        if (_operations > Options.MaxOperations)
            throw new PdfResourceLimitException($"The page does more than {Options.MaxOperations} operations");
    }

    /// <summary>
    /// Counts the steps of the evaluation of a function, which a shading or an image can evaluate for each of its pixels:
    /// they are charged together to the work of the page, once they are enough.
    /// </summary>
    /// <exception cref="PdfResourceLimitException">The page does more work than <see cref="PdfRenderOptions.MaxOperations"/>.</exception>
    /// <exception cref="OperationCanceledException">The rendering of the page was canceled.</exception>
    public void ChargeFunctionSteps(long count)
    {
        _functionSteps += count;
        if (_functionSteps >= MaxPendingFunctionSteps)
        {
            var operations = _functionSteps / FunctionStepsPerOperation;
            _functionSteps = 0;
            Charge(operations);
        }
    }

    /// <summary>
    /// Counts the pixels that a JBIG2 decoder codes one by one: they cost much more than the samples of the other images,
    /// and a few bytes of data can have many of them.
    /// </summary>
    /// <exception cref="PdfResourceLimitException">The page does more work than <see cref="PdfRenderOptions.MaxOperations"/>.</exception>
    /// <exception cref="OperationCanceledException">The rendering of the page was canceled.</exception>
    public void ChargeCodedPixels(long count) => Charge(count / CodedPixelsPerOperation);

    /// <summary>Checks that the rendering of the page is not canceled, in a loop whose work is charged before it.</summary>
    /// <exception cref="OperationCanceledException">The rendering of the page was canceled.</exception>
    public void ThrowIfCancellationRequested() => _cancellationToken.ThrowIfCancellationRequested();

    /// <summary>Gets what a color space read with resources depends on: their dictionary of color spaces, with its named and default color spaces.</summary>
    private static PdfDictionary? GetColorSpaces(PdfDictionary? resources) => resources?.Get<PdfDictionary>(PdfNames.ColorSpace);

    private static void DisposeAll(List<IDisposable> disposables)
    {
        foreach (var disposable in disposables)
        {
            disposable.Dispose();
        }

        disposables.Clear();
    }

    private void ClearObjects()
    {
        _colorSpaces.Clear();
        _functions.Clear();
        _objects.Clear();
        DerivedObjects.Clear();
        _shadingColors.Clear();
        _blendModes.Clear();
        _meshes.Clear();
        DropItems();
        GlyphMasks?.Clear();
        DisposeAll(_cachedDisposables);
        _cachedBytes = 0;
    }

    /// <summary>The key of the image of a soft mask: the mask, the matrix it was set with, the resources of its group, the device and the nesting it is rendered at.</summary>
    internal readonly struct SoftMaskKey(PdfDictionary mask, PdfMatrix matrix, PdfDictionary? resources, int width, int height, int depth) : IEquatable<SoftMaskKey>
    {
        public PdfDictionary Mask { get; } = mask;

        public PdfMatrix Matrix { get; } = matrix;

        public PdfDictionary? Resources { get; } = resources;

        public int Width { get; } = width;

        public int Height { get; } = height;

        public int Depth { get; } = depth;

        public bool Equals(SoftMaskKey other) => ReferenceEquals(Mask, other.Mask) && Matrix.Equals(other.Matrix) && ReferenceEquals(Resources, other.Resources) && Width == other.Width && Height == other.Height && Depth == other.Depth;

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is SoftMaskKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Mask), Matrix, Width, Height, Depth);
    }

    private sealed class SoftMaskEntry
    {
        public Image<Rgba32>? Image { get; set; }

        public bool IsUncached { get; set; }
    }

    /// <summary>Compares the keys of the caches by the identity of their objects.</summary>
    private sealed class ReferenceKeyComparer : IEqualityComparer<(PdfObject Value, PdfDictionary? ColorSpaces)>
    {
        public static ReferenceKeyComparer Instance { get; } = new();

        public bool Equals((PdfObject Value, PdfDictionary? ColorSpaces) x, (PdfObject Value, PdfDictionary? ColorSpaces) y) => ReferenceEquals(x.Value, y.Value) && ReferenceEquals(x.ColorSpaces, y.ColorSpaces);

        public int GetHashCode((PdfObject Value, PdfDictionary? ColorSpaces) obj) => HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Value), obj.ColorSpaces is null ? 0 : RuntimeHelpers.GetHashCode(obj.ColorSpaces));
    }
}
