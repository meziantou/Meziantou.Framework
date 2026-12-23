using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Inputs;

/// <summary>A page of an input: an encoded image, a page of a PDF document, or something to render as an image.</summary>
internal abstract class ConversionPage
{
    protected ConversionPage(int pageNumber)
    {
        PageNumber = pageNumber;
    }

    /// <summary>Gets the 1-based number of the page in its input.</summary>
    public int PageNumber { get; }

    /// <summary>Gets the input of the page, set when the page is selected.</summary>
    public InputDocument? Input { get; set; }

    /// <summary>Gets what the page is in its input, for the messages: the name of an entry, <c>page 3</c>, or null when the page is the whole input.</summary>
    public virtual string? Name => "page " + PageNumber.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets the path of the input and the name of the page, for the messages.</summary>
    public string Location => Name is null ? $"{Input?.Path}" : $"{Input?.Path}: {Name}";

    /// <summary>Gets the key of the document of the input the page is in, which the links of the other documents go to, or null (see <see cref="Layout.DocumentLinks"/>).</summary>
    public string? DocumentKey { get; init; }

    /// <summary>Gets the encoded image of the page, when the page is an image file, so that it can be copied without decoding it.</summary>
    public virtual EncodedImage? GetEncodedImage() => null;

    /// <summary>Gets the page as a PDF page, when the page is vector content that a PDF output imports as it is.</summary>
    public virtual PdfPage? GetPdfPage() => null;

    /// <summary>Gets the document of <see cref="GetPdfPage"/>.</summary>
    public virtual PdfPageSource? GetPdfSource() => null;

    /// <summary>Gets the page as an image. The caller owns the image.</summary>
    public abstract Image RenderImage(CancellationToken cancellationToken);

    /// <summary>Releases the resources of a page that is not written, such as the image of a page that was rendered in advance.</summary>
    public virtual void Discard()
    {
    }

    /// <summary>Adds the location of the page to an error.</summary>
    public ConversionException CreateError(Exception exception) => ConversionErrors.AddInput(exception, Input?.Path ?? default, Name);
}
