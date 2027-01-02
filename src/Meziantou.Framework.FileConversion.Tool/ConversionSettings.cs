using System.IO.Compression;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Email.Storage;
using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool;

/// <summary>The settings of a conversion, bound from the command line.</summary>
internal sealed class ConversionSettings
{
    public IReadOnlyList<string> Inputs { get; init; } = [];

    public string? Output { get; init; }

    public FileFormat? InputFormat { get; init; }

    public FileFormat? OutputFormat { get; init; }

    public bool Overwrite { get; init; }

    public bool PerInput { get; init; }

    public bool PerPage { get; init; }

    public PageRange Pages { get; init; } = PageRange.All;

    // Images
    public int? MaxWidth { get; init; }

    public int? MaxHeight { get; init; }

    public Rgba64 Background { get; init; } = new(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue);

    public int? JpegQuality { get; init; }

    public int? WebPQuality { get; init; }

    public bool WebPLossless { get; init; }

    public int? AvifQuality { get; init; }

    public int? AvifEffort { get; init; }

    public bool AvifLossless { get; init; }

    public int? HeicQuality { get; init; }

    public int? JpegXlQuality { get; init; }

    public bool JpegXlLossless { get; init; }

    public int? PngEffort { get; init; }

    public TiffCompression? TiffCompression { get; init; }

    public int? GifMaxColors { get; init; }

    // SVG input
    /// <summary>Gets the width of the images of the SVG documents, in pixels, or null for the size of the document.</summary>
    public int? SvgWidth { get; init; }

    /// <summary>Gets the height of the images of the SVG documents, in pixels, or null for the size of the document.</summary>
    public int? SvgHeight { get; init; }

    // PDF input
    public double Dpi { get; init; } = 150;

    public string? PdfPassword { get; init; }

    public bool PdfRenderAnnotations { get; init; } = true;

    // PDF output
    public PageSize PageSize { get; init; } = PageSize.Fit;

    public double PageMargin { get; init; }

    public PageOrientation PageOrientation { get; init; }

    public PdfImageEncoding PdfImageEncoding { get; init; }

    public PdfConformance PdfConformance { get; init; }

    /// <summary>Gets the ICC profile of the output intent of a PDF/A output, or null for sRGB.</summary>
    public FullPath? PdfOutputIntent { get; init; }

    public double? PdfMaxImageDpi { get; init; }

    public bool PdfOptimize { get; init; }

    public bool PdfLinearize { get; init; }

    public string? PdfOutputPassword { get; init; }

    public string? PdfOwnerPassword { get; init; }

    public PdfPermissions? PdfPermissions { get; init; }

    public bool PdfFlattenForms { get; init; }

    // Layout of the text of EPUB, MOBI, Markdown and HTML documents
    /// <summary>Gets the size of the pages, or null for the default size of the format: A5 for EPUB and MOBI, A4 for Markdown and HTML.</summary>
    public PdfSize? LayoutPageSize { get; init; }

    public double LayoutMargin { get; init; } = 15;

    public double? LayoutFontSize { get; init; }

    /// <summary>Gets the folder whose files Markdown and HTML documents can load, or null for the folder of each document.</summary>
    public FullPath? HtmlRoot { get; init; }

    // EPUB input
    public EpubMode EpubMode { get; init; }

    // Markdown input
    public string MarkdownExtensions { get; init; } = "advanced";

    public bool MarkdownDisableHtml { get; init; }

    // HTML output
    public bool HtmlFragment { get; init; }

    public string? HtmlTitle { get; init; }

    public IReadOnlyList<string> HtmlStylesheets { get; init; } = [];

    // Markdown output
    public HtmlToMarkdownOptions MarkdownOutput { get; init; } = new();

    // Comic book archive output
    public ComicImageFormat ComicImageFormat { get; init; }

    // Archives
    public string? ArchivePassword { get; init; }

    public CompressionLevel? ArchiveCompressionLevel { get; init; }

    public ZipMethod? ZipMethod { get; init; }

    public string? ZipPassword { get; init; }

    public ZipEncryptionMethod ZipEncryption { get; init; }

    public SevenZipCompressionMethod? SevenZipMethod { get; init; }

    public bool SevenZipSolid { get; init; } = true;

    public string? SevenZipPassword { get; init; }

    public bool SevenZipEncryptHeaders { get; init; }

    // Mailboxes
    public MboxFormat MboxFormat { get; init; } = MboxFormat.Mboxrd;

    public bool EmailIncludeNonMailItems { get; init; }

    /// <summary>Gets the format of a PST output, or null for the default: Unicode for PST, Unicode4K for OST.</summary>
    public PstFormat? PstFileFormat { get; init; }

    public PstEncryption PstEncryption { get; init; } = PstEncryption.Permute;

    /// <summary>Gets the options of the conversion of a mailbox to <paramref name="outputFormat"/>.</summary>
    /// <param name="outputFormat">The format of the output.</param>
    /// <param name="inputFormat">The format of the mailbox, or null when the inputs are messages.</param>
    /// <exception cref="ConversionException">The <c>--pst-format</c> is not one of the output format.</exception>
    public MailboxConversionOptions CreateMailboxOptions(FileFormat outputFormat, FileFormat? inputFormat = null)
    {
        // The Unicode4K format is the format of the OST files: the writer writes the signature of an OST file
        var isOst = outputFormat == FileFormat.Ost;
        var pstFormat = PstFileFormat ?? (isOst ? PstFormat.Unicode4K : PstFormat.Unicode);
        if (isOst && pstFormat is not PstFormat.Unicode4K)
            throw new ConversionException("An OST file has the Unicode4K format: remove --pst-format") { IsFatal = true };

        if (!isOst && pstFormat is PstFormat.Unicode4K && outputFormat.MailboxFormat is Email.Storage.MailboxFormat.Pst)
            throw new ConversionException("The Unicode4K format is the format of the OST files: use --output-format ost, or --pst-format Ansi or Unicode") { IsFatal = true };

        return new MailboxConversionOptions
        {
            SourceFormat = inputFormat?.MailboxFormat,
            MboxFormat = MboxFormat,
            IncludeNonMailItems = EmailIncludeNonMailItems,
            PstWriterOptions = new PstWriterOptions { Format = pstFormat, Encryption = PstEncryption },
        };
    }

    /// <summary>Gets a value indicating whether the images are resized, so that the encoded images cannot be copied as they are.</summary>
    public bool ResizesImages => MaxWidth is not null || MaxHeight is not null;

    /// <summary>Creates the encoder of an image format with the settings of the command line.</summary>
    /// <param name="format">The image format.</param>
    /// <param name="extension">The extension of the output file, which selects a variant of some formats (<c>.apng</c>), or null.</param>
    public ImageEncoder CreateEncoder(ImageFormat format, string? extension)
    {
        ImageEncoder encoder;
        try
        {
            encoder = extension is not null && FileFormat.FromExtension(extension)?.ImageFormat == format ? ImageEncoder.FromFileExtension(extension) : ImageEncoder.Create(format);
        }
        catch (ArgumentException)
        {
            encoder = ImageEncoder.Create(format);
        }

        // The metadata the output format cannot store (the EXIF profile of a photo in a BMP file) are left out: they must not prevent
        // the conversion of the pixels
        const MetadataHandling Handling = MetadataHandling.DiscardUnsupported;
        return encoder switch
        {
            JpegEncoder jpeg => new JpegEncoder
            {
                MetadataHandling = Handling,
                Quality = JpegQuality ?? jpeg.Quality,
                BackgroundColor = Background,
            },
            WebPEncoder webp => new WebPEncoder
            {
                MetadataHandling = Handling,
                Compression = WebPLossless ? WebPCompression.Lossless : webp.Compression,
                Quality = WebPQuality ?? webp.Quality,
            },
            AvifEncoder avif => new AvifEncoder
            {
                MetadataHandling = Handling,
                Compression = AvifLossless ? AvifCompression.Lossless : avif.Compression,
                Quality = AvifQuality ?? avif.Quality,
                Effort = AvifEffort ?? avif.Effort,
            },
            HeicEncoder heic => new HeicEncoder
            {
                MetadataHandling = Handling,
                Quality = HeicQuality ?? heic.Quality,
            },
            JpegXlEncoder jxl => new JpegXlEncoder
            {
                MetadataHandling = Handling,
                Compression = JpegXlLossless ? JpegXlCompression.Lossless : jxl.Compression,
                Quality = JpegXlQuality ?? jxl.Quality,
            },
            PngEncoder png => new PngEncoder
            {
                MetadataHandling = Handling,
                AnimationMode = png.AnimationMode,
                Effort = PngEffort ?? png.Effort,
            },
            TiffEncoder tiff => new TiffEncoder
            {
                MetadataHandling = Handling,
                Compression = TiffCompression ?? tiff.Compression,
            },
            GifEncoder gif => new GifEncoder
            {
                MetadataHandling = Handling,
                Quantization = GifMaxColors is { } maxColors ? new QuantizeOptions { MaxColors = maxColors } : gif.Quantization,
            },

            // The formats without options in the command line, with the variant the extension selects
            PnmEncoder pnm => new PnmEncoder { MetadataHandling = Handling, PixelLayout = pnm.PixelLayout, ColorInterpretation = pnm.ColorInterpretation },
            Jpeg2000Encoder jpeg2000 => new Jpeg2000Encoder { MetadataHandling = Handling, Container = jpeg2000.Container, BlockCoder = jpeg2000.BlockCoder },
            JpegXrEncoder => new JpegXrEncoder { MetadataHandling = Handling },
            PsdEncoder psd => new PsdEncoder { MetadataHandling = Handling, LargeDocument = psd.LargeDocument },
            IcoEncoder ico => new IcoEncoder { MetadataHandling = Handling, Kind = ico.Kind },
            AniEncoder => new AniEncoder { MetadataHandling = Handling },
            BmpEncoder => new BmpEncoder { MetadataHandling = Handling },
            CineonEncoder => new CineonEncoder { MetadataHandling = Handling },
            DdsEncoder => new DdsEncoder { MetadataHandling = Handling },
            DngEncoder => new DngEncoder { MetadataHandling = Handling },
            DpxEncoder => new DpxEncoder { MetadataHandling = Handling },
            Ktx2Encoder => new Ktx2Encoder { MetadataHandling = Handling },
            OpenExrEncoder => new OpenExrEncoder { MetadataHandling = Handling },
            QoiEncoder => new QoiEncoder { MetadataHandling = Handling },
            RadianceEncoder => new RadianceEncoder { MetadataHandling = Handling },
            TgaEncoder => new TgaEncoder { MetadataHandling = Handling },
            _ => encoder,
        };
    }

    /// <summary>
    /// Renders the image of a page for an encoder: turned as its EXIF orientation says, which many formats cannot store, and resized.
    /// Only the first frame of an animation is kept when the format stores a single image. The caller owns the image.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="encoder">The encoder of the output.</param>
    /// <param name="error">The writer of the warnings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public Image RenderImage(ConversionPage page, ImageEncoder encoder, TextWriter error, CancellationToken cancellationToken)
    {
        var image = page.RenderImage(cancellationToken);
        try
        {
            // Only a PNG output stores the image an animation shows to the readers that do not play it
            if (encoder is not PngEncoder)
            {
                image.RemovePosterFrame();
            }

            if (image.IsAnimated && !CanStoreAnimation(encoder, image.Frames.Count))
            {
                if (image.Frames.Count > 1)
                {
                    error.WriteLine($"{page.Location}: the image is animated, and only its first frame is converted: the {encoder.Format} output stores a single image");
                }

                var frame = image.CloneFrame(0);
                image.Dispose();
                image = frame;
            }

            // The limits of the size apply to the image as it is shown
            image.AutoOrient(cancellationToken);
            ResizeImage(image, cancellationToken);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static bool CanStoreAnimation(ImageEncoder encoder, int frameCount) => encoder switch
    {
        PngEncoder png => png.AnimationMode is not PngAnimationMode.Static,
        GifEncoder or WebPEncoder or JpegXlEncoder or AniEncoder => true,

        // An animation of one frame is a still image in these formats
        AvifEncoder or HeicEncoder => frameCount > 1,
        _ => false,
    };

    /// <summary>Gets a value indicating whether the command line sets an option of the encoder of an image format, so that an image of this format must be encoded again.</summary>
    public bool HasEncoderOptions(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => JpegQuality is not null,
        ImageFormat.WebP => WebPQuality is not null || WebPLossless,
        ImageFormat.Png => PngEffort is not null,
        ImageFormat.Avif => AvifQuality is not null || AvifEffort is not null || AvifLossless,
        ImageFormat.Heic => HeicQuality is not null,
        ImageFormat.JpegXl => JpegXlQuality is not null || JpegXlLossless,
        ImageFormat.Tiff => TiffCompression is not null,
        ImageFormat.Gif => GifMaxColors is not null,
        _ => false,
    };

    /// <summary>Resizes an image to fit <see cref="MaxWidth"/> x <see cref="MaxHeight"/>, keeping its aspect ratio. The image is never enlarged.</summary>
    public void ResizeImage(Image image, CancellationToken cancellationToken)
    {
        if (!ResizesImages)
            return;

        var width = MaxWidth ?? int.MaxValue;
        var height = MaxHeight ?? int.MaxValue;
        if (image.Size.Width <= width && image.Size.Height <= height)
            return;

        var scale = Math.Min((double)width / image.Size.Width, (double)height / image.Size.Height);
        var newWidth = Math.Max(1, (int)Math.Round(image.Size.Width * scale, MidpointRounding.AwayFromZero));
        var newHeight = Math.Max(1, (int)Math.Round(image.Size.Height * scale, MidpointRounding.AwayFromZero));
        image.Resize(new ResizeOptions(newWidth, newHeight) { Mode = ResizeMode.Stretch }, cancellationToken);
    }
}
