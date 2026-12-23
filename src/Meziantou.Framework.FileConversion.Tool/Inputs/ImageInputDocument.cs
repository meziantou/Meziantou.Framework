using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.FileConversionTool.Inputs;

/// <summary>
/// An image file: one page (with its animation frames), or the pages of a TIFF document. The file is read when its pages are used,
/// and released after, so that many images can be open at the same time.
/// </summary>
internal sealed class ImageInputDocument : InputDocument
{
    private readonly int _pageCount;

    private ImageInputDocument(FullPath path, FileFormat format, int pageCount)
        : base(path, format)
    {
        _pageCount = pageCount;
    }

    public override int? PageCount => _pageCount;

    public static ImageInputDocument Open(FullPath path, FileFormat format)
    {
        // Only a TIFF file can have several pages
        var pageCount = 1;
        if (format.ImageFormat is ImageFormat.Tiff)
        {
            using var pages = ImageCollection.Load(File.ReadAllBytes(path));
            pageCount = Math.Max(1, pages.Count);
        }

        return new ImageInputDocument(path, format, pageCount);
    }

    public override IEnumerable<ConversionPage> GetPages(CancellationToken cancellationToken)
    {
        if (_pageCount is 1)
        {
            yield return new EncodedImagePage(1, new EncodedImage(File.ReadAllBytes(Path), Format.ImageFormat), name: null);
            yield break;
        }

        using var pages = ImageCollection.Load(File.ReadAllBytes(Path));
        for (var i = 0; i < pages.Count; i++)
        {
            yield return new CollectionEntryPage(i + 1, pages[i]);
        }
    }

    private sealed class CollectionEntryPage(int pageNumber, ImageCollectionEntry entry) : ConversionPage(pageNumber)
    {
        public override Image RenderImage(CancellationToken cancellationToken) => entry.Decode(cancellationToken: cancellationToken);
    }
}
