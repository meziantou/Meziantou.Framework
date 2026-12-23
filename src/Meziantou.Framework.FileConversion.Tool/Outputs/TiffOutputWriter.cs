using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.FileConversionTool.Outputs;

/// <summary>Writes the pages of the inputs to a multi-page TIFF file.</summary>
internal static class TiffOutputWriter
{
    public static void Write(FullPath outputPath, IEnumerable<ConversionPage> pages, ConversionSettings settings, TextWriter error, CancellationToken cancellationToken)
    {
        var encoder = settings.CreateEncoder(ImageFormat.Tiff, outputPath.Extension);
        using var collection = ImageCollection.Create(ImageCollectionKind.Pages);
        foreach (var page in pages)
        {
            try
            {
                using var image = settings.RenderImage(page, encoder, error, cancellationToken);
                collection.Add(image);
            }
            catch (Exception ex) when (ConversionErrors.IsFileError(ex))
            {
                throw page.CreateError(ex);
            }
        }

        if (collection.Count is 0)
            throw new InvalidOperationException("The inputs have no page to write");

        ArchiveFiles.WriteAtomically(outputPath, stream => collection.Save(stream, encoder), cancellationToken);
    }
}
