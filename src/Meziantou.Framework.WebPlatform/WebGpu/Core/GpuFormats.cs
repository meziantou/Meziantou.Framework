#pragma warning disable MA0048 // File name must match type name: the texture format table and its types
namespace Meziantou.Framework.WebPlatform.WebGpu;

internal enum GpuFormatKind
{
    Color,
    Depth,
    Stencil,
    DepthStencil,
    Compressed,
}

/// <summary>The sample type of the texels of a format (https://gpuweb.github.io/gpuweb/#texture-format-caps).</summary>
internal enum GpuFormatSampleType
{
    Float,
    UnfilterableFloat,
    Uint,
    Sint,
    Depth,
}

/// <summary>Whether the depth aspect of a format can be copied (https://gpuweb.github.io/gpuweb/#depth-formats).</summary>
internal enum GpuDepthCopy
{
    None,
    Source,
    SourceAndDestination,
}

/// <summary>A capability of a format: always supported, or supported when the device has a feature.</summary>
internal sealed class GpuFormatSupport
{
    private GpuFormatSupport(GpuFeatureName? feature) => Feature = feature;

    public static GpuFormatSupport Core { get; } = new(null);

    public GpuFeatureName? Feature { get; }

    public static GpuFormatSupport Requires(GpuFeatureName feature) => new(feature);

    public bool IsSupported(IReadOnlySet<GpuFeatureName> features) => Feature is not { } feature || features.Contains(feature);
}

/// <summary>The capabilities of a texture format (https://gpuweb.github.io/gpuweb/#texture-format-caps).</summary>
internal sealed record GpuFormatInfo(
    GpuTextureFormat Format,
    GpuFormatKind Kind,
    GpuFormatSampleType SampleType,
    int BlockBytes,
    int BlockWidth,
    int BlockHeight,
    int Components,
    GpuFeatureName? RequiredFeature,
    GpuFormatSupport? Renderable,
    GpuFormatSupport? Blendable,
    GpuFormatSupport? Multisample,
    GpuFormatSupport? Resolve,
    GpuFormatSupport? Storage,
    GpuFormatSupport? ReadWriteStorage,
    int RenderTargetByteCost,
    int RenderTargetAlignment,
    int DepthBytes,
    GpuDepthCopy DepthCopy,
    bool HasStencil,
    bool IsSrgb,
    GpuTextureFormat? SrgbPair)
{
    public bool IsColor => Kind is GpuFormatKind.Color or GpuFormatKind.Compressed;

    public bool HasDepth => Kind is GpuFormatKind.Depth or GpuFormatKind.DepthStencil;

    public bool IsDepthOrStencil => Kind is GpuFormatKind.Depth or GpuFormatKind.Stencil or GpuFormatKind.DepthStencil;

    public bool IsCompressed => Kind == GpuFormatKind.Compressed;

    public bool IsInteger => SampleType is GpuFormatSampleType.Uint or GpuFormatSampleType.Sint && IsColor;

    /// <summary>
    /// Whether the format is a "filterable float" format (https://gpuweb.github.io/gpuweb/#texture-format-caps): the
    /// float32-filterable feature applies to the 32-bit float formats only, not to the 16-bit normalized ones.
    /// </summary>
    public bool IsFilterable(IReadOnlySet<GpuFeatureName> features)
        => SampleType == GpuFormatSampleType.Float || (SampleType == GpuFormatSampleType.UnfilterableFloat && BlockBytes == 4 * Components && features.Contains(GpuFeatureName.Float32Filterable));

    public bool IsRenderable(IReadOnlySet<GpuFeatureName> features) => Renderable?.IsSupported(features) == true;

    public bool IsBlendable(IReadOnlySet<GpuFeatureName> features) => Blendable?.IsSupported(features) == true;

    public bool IsMultisampleCapable(IReadOnlySet<GpuFeatureName> features) => Multisample?.IsSupported(features) == true;

    public bool IsResolvable(IReadOnlySet<GpuFeatureName> features) => Resolve?.IsSupported(features) == true;

    public bool IsStorageCapable(IReadOnlySet<GpuFeatureName> features) => Storage?.IsSupported(features) == true;

    public bool IsReadWriteStorageCapable(IReadOnlySet<GpuFeatureName> features) => ReadWriteStorage?.IsSupported(features) == true;
}

/// <summary>The texture formats and their capabilities.</summary>
internal static partial class GpuFormats
{
    private static readonly GpuFormatInfo[] Table = CreateTable();

    public static GpuFormatInfo Get(GpuTextureFormat format) => Table[(int)format];

    /// <summary>Whether two formats are equal, or differ only in whether they are sRGB (https://gpuweb.github.io/gpuweb/#texture-view-format-compatible).</summary>
    public static bool AreViewCompatible(GpuTextureFormat format, GpuTextureFormat viewFormat)
        => format == viewFormat || Get(format).SrgbPair == viewFormat;

    /// <summary>The block size in bytes of an aspect of a format, when the aspect can be copied, or 0.</summary>
    public static int GetCopyBlockBytes(GpuFormatInfo info, GpuTextureAspect aspect, bool destination)
    {
        switch (info.Kind)
        {
            case GpuFormatKind.Color or GpuFormatKind.Compressed:
                return aspect == GpuTextureAspect.All ? info.BlockBytes : 0;

            case GpuFormatKind.Stencil:
                return aspect is GpuTextureAspect.All or GpuTextureAspect.StencilOnly ? 1 : 0;

            case GpuFormatKind.Depth:
                if (aspect is not (GpuTextureAspect.All or GpuTextureAspect.DepthOnly))
                    return 0;

                return info.DepthCopy == GpuDepthCopy.SourceAndDestination || (info.DepthCopy == GpuDepthCopy.Source && !destination) ? info.DepthBytes : 0;

            default:
                return aspect switch
                {
                    GpuTextureAspect.StencilOnly => 1,
                    GpuTextureAspect.DepthOnly when info.DepthCopy == GpuDepthCopy.SourceAndDestination || (info.DepthCopy == GpuDepthCopy.Source && !destination) => info.DepthBytes,
                    _ => 0,
                };
        }
    }

    /// <summary>Whether the format has the aspect (https://gpuweb.github.io/gpuweb/#aspect-specific-format).</summary>
    public static bool HasAspect(GpuFormatInfo info, GpuTextureAspect aspect) => aspect switch
    {
        GpuTextureAspect.All => true,
        GpuTextureAspect.DepthOnly => info.HasDepth,
        GpuTextureAspect.StencilOnly => info.HasStencil,
        _ => false,
    };

    /// <summary>The format of the aspect of a texture view (https://gpuweb.github.io/gpuweb/#abstract-opdef-resolving-gputextureaspect).</summary>
    public static GpuTextureFormat? ResolveAspect(GpuTextureFormat format, GpuTextureAspect aspect)
    {
        var info = Get(format);
        return aspect switch
        {
            GpuTextureAspect.All => format,
            GpuTextureAspect.DepthOnly when info.HasDepth => info.Kind == GpuFormatKind.Depth ? format : format switch
            {
                GpuTextureFormat.Depth24plusStencil8 => GpuTextureFormat.Depth24plus,
                GpuTextureFormat.Depth32floatStencil8 => GpuTextureFormat.Depth32float,
                _ => null,
            },
            GpuTextureAspect.StencilOnly when info.HasStencil => GpuTextureFormat.Stencil8,
            _ => null,
        };
    }
}
