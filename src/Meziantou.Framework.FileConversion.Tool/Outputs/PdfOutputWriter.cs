using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Outputs;

/// <summary>Writes the pages of the inputs to a PDF document: the PDF pages are imported as they are, and the images are placed one per page.</summary>
internal static class PdfOutputWriter
{
    // The size of a pixel when an image has no resolution: 96 DPI, the CSS pixel
    private const double DefaultDpi = 96;

    /// <summary>Writes pages to a new document, with the outlines, the links and the properties of the documents they come from.</summary>
    /// <param name="outputPath">The path of the document.</param>
    /// <param name="pages">The pages.</param>
    /// <param name="source">The only input of the output, whose title and author are copied, or null.</param>
    /// <param name="copyAttachments">Whether the attached files of the PDF inputs are copied.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="error">The writer of the warnings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public static void Write(FullPath outputPath, IEnumerable<ConversionPage> pages, InputDocument? source, bool copyAttachments, ConversionSettings settings, TextWriter error, CancellationToken cancellationToken)
    {
        var document = new PdfDocument();
        var navigation = new PdfNavigationCopier(document, outputPath);
        foreach (var page in pages)
        {
            try
            {
                var outputPage = page.GetPdfPage() is { } pdfPage ? document.Pages.Add(pdfPage) : AddImagePage(document, page, settings, error, cancellationToken);
                navigation.AddPage(page, outputPage);
            }
            catch (Exception ex) when (ConversionErrors.IsFileError(ex))
            {
                throw page.CreateError(ex);
            }
        }

        if (document.Pages.Count is 0)
            throw new InvalidOperationException("The inputs have no page to write");

        // PDF/A-2 only allows the attached files that are PDF/A documents
        if (copyAttachments && settings.PdfConformance is PdfConformance.PdfA2B or PdfConformance.PdfA2U)
        {
            copyAttachments = false;
            if (source is PdfInputDocument { Document.EmbeddedFiles.Count: > 0 })
            {
                error.WriteLine($"{source.Path}: the attached files are left out, because {GetName(settings.PdfConformance)} does not allow them. Use PDF/A-3 to keep them");
            }
        }

        document.Information.Title = source?.Title;
        document.Information.Author = source?.Author;
        navigation.Copy(copyAttachments);
        Save(document, outputPath, settings, cancellationToken);
    }

    /// <summary>
    /// Writes a document whose pages are all kept, without copying them to a new document: the output keeps everything the document
    /// has, such as its structure and its form. The signatures are removed: the output is not the document that was signed.
    /// </summary>
    public static void WriteDocument(FullPath outputPath, PdfDocument document, ConversionSettings settings, CancellationToken cancellationToken)
    {
        document.RemoveSignatures();
        document.Encryption = null;
        Save(document, outputPath, settings, cancellationToken);
    }

    private static void Save(PdfDocument document, FullPath outputPath, ConversionSettings settings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyOutputSettings(document, settings);
        ArchiveFiles.WriteAtomically(outputPath, stream => document.Save(stream, new PdfSaveOptions { Linearize = settings.PdfLinearize }), cancellationToken);
    }

    /// <summary>Optimizes the document, converts it to PDF/A, and sets its encryption, as the command line asks.</summary>
    private static void ApplyOutputSettings(PdfDocument document, ConversionSettings settings)
    {
        if (settings.PdfOptimize || settings.PdfMaxImageDpi is not null)
        {
            var plan = PdfOptimizer.CreatePlan(document, new PdfOptimizationOptions
            {
                PruneUnusedResources = settings.PdfOptimize,
                RemovePageThumbnails = settings.PdfOptimize,
                MaxImageResolution = settings.PdfMaxImageDpi,
            });
            PdfOptimizer.Apply(plan);
        }

        // The conversion comes after the optimization, so that it checks the content that is saved
        if (settings.PdfConformance is not PdfConformance.None)
        {
            var conformance = settings.PdfConformance switch
            {
                PdfConformance.PdfA2B => PdfAConformance.PdfA2B,
                PdfConformance.PdfA2U => PdfAConformance.PdfA2U,
                PdfConformance.PdfA3B => PdfAConformance.PdfA3B,
                PdfConformance.PdfA3U => PdfAConformance.PdfA3U,
                _ => throw new ArgumentOutOfRangeException(nameof(settings), settings.PdfConformance, "The PDF/A level is not supported"),
            };

            var options = settings.PdfOutputIntent is { } outputIntent ? new PdfAConversionOptions { OutputIntentProfile = File.ReadAllBytes(outputIntent) } : null;
            var result = document.ConvertToPdfA(conformance, options);
            if (!result.Succeeded)
                throw new ConversionException($"The output cannot be saved as {GetName(settings.PdfConformance)}:{Environment.NewLine}{string.Join(Environment.NewLine, result.Violations.Select(violation => "- " + violation))}");
        }

        if (settings.PdfOutputPassword is not null || settings.PdfOwnerPassword is not null)
        {
            document.Encryption = new PdfEncryption(settings.PdfOutputPassword ?? "", settings.PdfOwnerPassword ?? "")
            {
                Permissions = settings.PdfPermissions ?? PdfPermissions.All,
            };
        }
    }

    private static string GetName(PdfConformance conformance) => conformance switch
    {
        PdfConformance.PdfA2B => "PDF/A-2b",
        PdfConformance.PdfA2U => "PDF/A-2u",
        PdfConformance.PdfA3B => "PDF/A-3b",
        PdfConformance.PdfA3U => "PDF/A-3u",
        _ => conformance.ToString(),
    };

    private static PdfPage AddImagePage(PdfDocument document, ConversionPage page, ConversionSettings settings, TextWriter error, CancellationToken cancellationToken)
    {
        PdfImage? pdfImage = null;
        var dpi = (Horizontal: DefaultDpi, Vertical: DefaultDpi);

        // A JPEG file is embedded as it is: no loss, no decoding
        if (settings.PdfImageEncoding is PdfImageEncoding.Auto && !settings.ResizesImages && page.GetEncodedImage() is { Format: ImageFormat.Jpeg } encoded)
        {
            try
            {
                // A PDF document has no orientation tag: a photo that must be turned is decoded and turned
                var metadata = Image.Identify(encoded.Data.Span).Metadata;
                if (metadata.Orientation is ExifOrientation.TopLeft)
                {
                    pdfImage = PdfImage.FromJpeg(encoded.Data.Span);
                    dpi = GetResolution(metadata.Resolution);
                }
            }
            catch (ArgumentException)
            {
                // A JPEG file the DCTDecode filter does not support (12-bit samples, lossless or arithmetic coding): decode it
                pdfImage = null;
            }
        }

        if (pdfImage is null)
        {
            using var image = page.RenderImage(cancellationToken);
            if (image.IsAnimated && image.Frames.Count > 1)
            {
                error.WriteLine($"{page.Location}: the image is animated, and only its first frame is converted: a PDF page shows a single image");
            }

            dpi = GetResolution(image.Metadata.Resolution);
            if (IsTurned(image.Metadata.Orientation))
            {
                dpi = (dpi.Vertical, dpi.Horizontal);
            }

            // The pixels are stored as the camera took them: the page shows them as the orientation tag says
            image.AutoOrient(cancellationToken);
            settings.ResizeImage(image, cancellationToken);
            pdfImage = settings.PdfImageEncoding is PdfImageEncoding.Jpeg
                ? PdfImage.FromImageAsJpeg(image, (JpegEncoder)settings.CreateEncoder(ImageFormat.Jpeg, extension: null))
                : PdfImage.FromImage(image);
        }

        // The size of the image in points: the resolution of a resized image is the one of the original image over its new size
        var imageWidth = pdfImage.Width * 72 / dpi.Horizontal;
        var imageHeight = pdfImage.Height * 72 / dpi.Vertical;
        if (settings.ResizesImages && page.GetEncodedImage() is { } original)
        {
            var originalInfo = Image.Identify(original.Data.Span);
            var (originalWidth, originalHeight) = IsTurned(originalInfo.Metadata.Orientation) ? (originalInfo.Size.Height, originalInfo.Size.Width) : (originalInfo.Size.Width, originalInfo.Size.Height);
            imageWidth = originalWidth * 72 / dpi.Horizontal;
            imageHeight = originalHeight * 72 / dpi.Vertical;
        }

        var margin = PageSize.MillimetersToPoints(settings.PageMargin);
        PdfSize pageSize;
        if (settings.PageSize.Size is { } size)
        {
            var landscape = settings.PageOrientation switch
            {
                PageOrientation.Landscape => true,
                PageOrientation.Portrait => false,
                _ => imageWidth > imageHeight,
            };

            pageSize = landscape ? size.ToLandscape() : ToPortrait(size);
        }
        else
        {
            pageSize = new PdfSize(imageWidth + (2 * margin), imageHeight + (2 * margin));
        }

        // The image is scaled to fit the area inside the margins, and centered
        var areaWidth = pageSize.Width - (2 * margin);
        var areaHeight = pageSize.Height - (2 * margin);
        if (areaWidth <= 0 || areaHeight <= 0)
            throw new ConversionException("The --page-margin is larger than the page: set a smaller margin, or a larger --page-size") { IsFatal = true };

        var scale = Math.Min(areaWidth / imageWidth, areaHeight / imageHeight);
        var width = imageWidth * scale;
        var height = imageHeight * scale;
        var x = (pageSize.Width - width) / 2;
        var y = (pageSize.Height - height) / 2;

        var pdfPage = document.Pages.Add(pageSize);
        pdfPage.CreateContentBuilder().DrawImage(pdfImage, x, y, width, height);
        return pdfPage;
    }

    /// <summary>Gets a value indicating whether an orientation turns the image by a quarter turn, which swaps its width and its height.</summary>
    private static bool IsTurned(ExifOrientation orientation) => orientation is ExifOrientation.LeftTop or ExifOrientation.RightTop or ExifOrientation.RightBottom or ExifOrientation.LeftBottom;

    private static PdfSize ToPortrait(PdfSize size) => size.Width > size.Height ? new PdfSize(size.Height, size.Width) : size;

    private static (double Horizontal, double Vertical) GetResolution(ImageResolution? resolution)
    {
        if (resolution is null || !double.IsFinite(resolution.HorizontalDpi) || !double.IsFinite(resolution.VerticalDpi) || resolution.HorizontalDpi < 1 || resolution.VerticalDpi < 1)
            return (DefaultDpi, DefaultDpi);

        return (resolution.HorizontalDpi, resolution.VerticalDpi);
    }
}
