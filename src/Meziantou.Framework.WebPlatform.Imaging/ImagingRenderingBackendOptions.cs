namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Options of an <see cref="ImagingRenderingBackend"/>: the quality of the rasterization. The rasterizer is fully managed:
/// the same options give the same pixels on every platform, so that screenshots can be compared across machines.
/// </summary>
public sealed class ImagingRenderingBackendOptions
{
    /// <summary>
    /// Gets whether the edges of the shapes and of the glyphs are antialiased (unless the painting asks for aliased edges). The
    /// default is true: the coverage of a pixel is the exact area of the pixel inside of the shape.
    /// </summary>
    public bool AntiAlias { get; init; } = true;

    /// <summary>
    /// Gets the maximum number of threads that draw a page or a canvas, the calling thread included. The default is 1: only the
    /// calling thread. Use -1 for as many threads as there are processors (<see cref="Environment.ProcessorCount"/>). The pixels
    /// are the same for all the values.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the shapes, the images, the layers and the effects (blurs, shadows, filters) that cover at least 131,072 pixels are
    /// shared between threads: a page of text or a small bitmap does not gain anything. The texts, the decoding of the images and
    /// the encoding of the screenshots stay on the calling thread. Each thread needs working memory of its own.
    /// </para>
    /// <para>
    /// The limit applies to each drawing: keep the default in a service that renders several pages at the same time. The value is
    /// ignored on the browser (WebAssembly), where the drawings stay on the calling thread.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less than -1.</exception>
    public int MaxDegreeOfParallelism
    {
        get => ImageConfiguration.MaxDegreeOfParallelism;
        init => ImageConfiguration = new Meziantou.Framework.Imaging.ImageConfiguration { MaxDegreeOfParallelism = value };
    }

    /// <summary>The configuration that holds, and validates, <see cref="MaxDegreeOfParallelism"/>.</summary>
    internal Meziantou.Framework.Imaging.ImageConfiguration ImageConfiguration { get; private set; } = Meziantou.Framework.Imaging.ImageConfiguration.Default;
}
