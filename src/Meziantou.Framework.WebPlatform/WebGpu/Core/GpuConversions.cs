using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The conversions of the union types of WebGPU (https://gpuweb.github.io/gpuweb/#dictionary-and-sequence-unions).</summary>
internal static class GpuConversions
{
    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-gpuextent3d-shape
    public static GpuExtent ToExtent(GpuExtent3D extent) => extent.Value switch
    {
        uint[] { Length: >= 1 and <= 3 } values => new(values[0], values.Length > 1 ? values[1] : 1, values.Length > 2 ? values[2] : 1),
        uint[] => throw new TypeErrorException("A GPUExtent3D sequence must have 1 to 3 elements."),
        GpuExtent3DDict dictionary => new(dictionary.Width, dictionary.Height, dictionary.DepthOrArrayLayers),
        _ => throw new TypeErrorException("The value is not a GPUExtent3D."),
    };

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-gpuorigin3d-shape
    public static GpuOrigin ToOrigin(GpuOrigin3D? origin) => origin?.Value switch
    {
        null => default,
        uint[] { Length: <= 3 } values => new(values.Length > 0 ? values[0] : 0, values.Length > 1 ? values[1] : 0, values.Length > 2 ? values[2] : 0),
        uint[] => throw new TypeErrorException("A GPUOrigin3D sequence must have at most 3 elements."),
        GpuOrigin3DDict dictionary => new(dictionary.X, dictionary.Y, dictionary.Z),
        _ => throw new TypeErrorException("The value is not a GPUOrigin3D."),
    };

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-gpuorigin2d-shape
    public static (uint X, uint Y) ToOrigin(GpuOrigin2D? origin) => origin?.Value switch
    {
        null => default,
        uint[] { Length: <= 2 } values => (values.Length > 0 ? values[0] : 0, values.Length > 1 ? values[1] : 0),
        uint[] => throw new TypeErrorException("A GPUOrigin2D sequence must have at most 2 elements."),
        GpuOrigin2DDict dictionary => (dictionary.X, dictionary.Y),
        _ => throw new TypeErrorException("The value is not a GPUOrigin2D."),
    };

    // https://gpuweb.github.io/gpuweb/#abstract-opdef-validate-gpucolor-shape
    public static double[] ToColor(GpuColor? color) => color?.Value switch
    {
        null => [0, 0, 0, 0],
        double[] { Length: 4 } values => [.. values],
        double[] => throw new TypeErrorException("A GPUColor sequence must have 4 elements."),
        GpuColorDict dictionary => [dictionary.R, dictionary.G, dictionary.B, dictionary.A],
        _ => throw new TypeErrorException("The value is not a GPUColor."),
    };

    /// <summary>The texture of a texture or of a view (https://gpuweb.github.io/gpuweb/#typedefdef-gputextureortextureview).</summary>
    public static GpuTextureView ToView(GpuTextureOrTextureView value) => value.Value switch
    {
        GpuTextureView view => view,
        GpuTexture texture => texture.GetDefaultView(),
        _ => throw new TypeErrorException("The value is not a GPUTexture or a GPUTextureView."),
    };
}
