using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.FileConversionTool.Inputs;

/// <summary>A page that is an image file.</summary>
/// <param name="pageNumber">The 1-based number of the page in its input.</param>
/// <param name="image">The image.</param>
/// <param name="name">The name of the image in its input, or null when the image is the input.</param>
internal sealed class EncodedImagePage(int pageNumber, EncodedImage image, string? name) : ConversionPage(pageNumber)
{
    public override string? Name => name;

    public override EncodedImage? GetEncodedImage() => image;

    public override Image RenderImage(CancellationToken cancellationToken) => Image.Load(image.Data.Span, options: null, cancellationToken);
}
