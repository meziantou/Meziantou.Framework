using System.Runtime.ExceptionServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The <see cref="ImageCollectionReader"/> of a TIFF or BigTIFF document: the pages are resolved from the directory chain
/// when the collection is loaded, and the pixels of a page are read only when that page is decoded.
/// </summary>
/// <remarks>
/// A page that uses a feature the decoder does not support (a transparency mask, premultiplied alpha, ...) is an entry that
/// only has a size (<see cref="ImageCollectionEntryDescriptor.Unsupported"/>) and whose decoding fails: the other pages of
/// the document keep their index. A document without any supported page is rejected with the exception of its first page.
/// </remarks>
internal sealed class TiffCollectionReader : ImageCollectionReader
{
    private readonly Entry[] _pages;
    private readonly TiffSharedValues _sharedValues;

    private TiffCollectionReader(RandomAccessInput input, ImageConfiguration configuration, Entry[] pages, TiffSharedValues sharedValues)
        : base(input, configuration)
    {
        _pages = pages;
        _sharedValues = sharedValues;
    }

    public override ImageFormat Format => ImageFormat.Tiff;

    /// <summary>Gets the kind: the directories of a TIFF are the pages of a document, never animation frames.</summary>
    public override ImageCollectionKind Kind => ImageCollectionKind.Pages;

    public override int Count => _pages.Length;

    /// <summary>Gets a value indicating that a page decodes only the strips or the tiles that an area meets (<see cref="ImageDecodeRequest.Region"/>).</summary>
    public override bool SupportsRegionDecoding => true;

    /// <summary>Reads the header and resolves every page of a document.</summary>
    /// <param name="input">The random-access input; the reader takes ownership.</param>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The reader.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The reader owns the directories of its pages; they are disposed when it is not created.")]
    public static TiffCollectionReader Create(RandomAccessInput input, ImageConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(configuration);
        var context = new ImageCodecContext(configuration, "TiffDocument", CancellationToken.None);
        var source = new RandomAccessSource(input, context, ImageFormat.Tiff);
        var header = TiffHeader.Read(source);
        var first = TiffDirectory.Read(source, header, header.FirstDirectoryOffset);
        var directories = new List<TiffDirectory> { first };
        var pages = new List<Entry>();
        var sharedValues = new TiffSharedValues(source.Scope);
        try
        {
            if (DngDocument.IsDng(first))
                throw new UnsupportedImageFeatureException("DNG stores a single raw image, not a collection of pages: use Image.Load to render it, and AuxiliaryImageCollection for its previews.", ImageFormat.Dng, "Image collection");

            // The first directory is read once: its bytes count toward the encoded-byte limit once
            foreach (var directory in TiffDirectoryChain.Enumerate(source, header, configuration.Limits, first))
            {
                directories.Add(directory);
                directory.SharedValues = sharedValues;
                try
                {
                    pages.Add(new Entry(TiffPage.Resolve(directory, pages.Count, context), Size: default, Unsupported: null));
                }
                catch (UnsupportedImageFeatureException exception)
                {
                    // Nothing of the directory is retained
                    pages.Add(new Entry(Page: null, TiffPage.ResolveSize(directory, pages.Count, context), exception));
                    directory.Dispose();
                }
            }

            if (pages.TrueForAll(static page => page.Page is null))
                ExceptionDispatchInfo.Throw(pages[0].Unsupported!);

            return new TiffCollectionReader(input, configuration, [.. pages], sharedValues);
        }
        catch
        {
            foreach (var directory in directories)
            {
                directory.Dispose();
            }

            sharedValues.Dispose();
            throw;
        }
    }

    public override ImageCollectionEntryDescriptor GetDescriptor(int index)
    {
        if (_pages[index] is not { Page: { } page })
        {
            return new ImageCollectionEntryDescriptor(
                _pages[index].Size,
                PixelFormat.Unknown,
                ImageColorModel.Unknown,
                BitsPerComponent: 0,
                MayHaveTransparency: false,
                PayloadFormat: ImageFormat.Tiff,
                Hotspot: null,
                new ImageMetadata(),
                Unsupported: _pages[index].Unsupported);
        }

        return new ImageCollectionEntryDescriptor(
            page.Size,
            page.DefaultPixelFormat,
            page.ColorModel,
            page.BitsPerSample,
            page.HasAlpha,
            PayloadFormat: ImageFormat.Tiff,
            Hotspot: null,
            page.Metadata);
    }

    protected override void DisposeCore()
    {
        foreach (var page in _pages)
        {
            page.Page?.Directory.Dispose();
        }

        _sharedValues.Dispose();
    }

    protected override Image DecodeCore(int index, RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context)
        => _pages[index] is { Page: { } page } ? TiffPageDecoder.Decode(source, page, request, context) : throw ImageCollectionEntryDescriptor.CopyException(_pages[index].Unsupported!);

    /// <summary>A page of the document.</summary>
    /// <param name="Page">The resolved page, or <see langword="null"/> when the decoder does not support it.</param>
    /// <param name="Size">The size of an unsupported page.</param>
    /// <param name="Unsupported">Why the page is not supported.</param>
    private sealed record Entry(TiffPage? Page, Size Size, UnsupportedImageFeatureException? Unsupported);
}
