namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Options of an <see cref="ImagingRenderingBackend"/>: the quality of the rasterization, its threads and the limits of the images. The rasterizer is fully managed:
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

    /// <summary>
    /// Gets the maximum number of pixels (width x height) of an image that the backend decodes. The default is 268,435,456
    /// (16,384 x 16,384), which is also the largest value.
    /// </summary>
    /// <remarks>
    /// The size is read from the header of the image: a file of a few bytes can declare an image that needs 1 GiB of memory. A
    /// larger image is a broken image, which is not decoded: an <c>img</c> element fires its <c>error</c> event and shows its
    /// alternative text, and the rest of the page is drawn.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1 or greater than 268,435,456.</exception>
    public int MaxPixelsPerImage
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, ImagingImageDecoder.MaxPixelCount);
            field = value;
        }
    } = ImagingImageDecoder.MaxPixelCount;

    /// <summary>
    /// Gets the maximum number of bytes of the decoded images that the rendering of a page uses together, the images of its
    /// frames included. The default is 2 GiB: about 45 photos of 12 megapixels, or 250 images of 1920 x 1080.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An image is decoded at its full size, whatever the size of its box: 4 bytes per pixel, or 8 for a PNG image of 16 bits per
    /// component. An image that does not fit with the ones that the same rendering (a screenshot, a page printed as an image, a PDF
    /// document) already uses is not drawn, and the rest of the page is.
    /// </para>
    /// <para>
    /// The page keeps its decoded images between two renderings. When a new image does not fit, the images that the current rendering
    /// does not use are released first, and decoded again when they are needed: the number of images that a page shows one after
    /// the other is not limited. The JPEG images embedded as they are in a PDF document are not decoded, and the bitmaps of the
    /// canvases are not counted.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or 0.</exception>
    public long MaxImageBytesPerPage
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 2L * 1024 * 1024 * 1024;

    /// <summary>The configuration that holds, and validates, <see cref="MaxDegreeOfParallelism"/>.</summary>
    internal Meziantou.Framework.Imaging.ImageConfiguration ImageConfiguration { get; private set; } = Meziantou.Framework.Imaging.ImageConfiguration.Default;
}
