using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.FileConversionTool;

/// <summary>The errors of the files of a conversion: invalid or unsupported content, files that cannot be read or written.</summary>
internal static class ConversionErrors
{
    /// <summary>Gets a value indicating whether an exception is an error of a file, reported to the user without a stack trace, rather than a defect of the tool.</summary>
    public static bool IsFileError(Exception exception)
        => exception is ConversionException or IOException or InvalidDataException or FormatException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or ImageException or Pdf.PdfException or Email.EmailException or InsufficientExecutionStackException;

    /// <summary>Adds the name of the file an error comes from, and the entry or the page of this file, to its message.</summary>
    /// <param name="exception">The error.</param>
    /// <param name="path">The path of the input file.</param>
    /// <param name="part">The part of the file the error comes from (<c>page 3</c>, the name of an entry), or null.</param>
    /// <returns>The error to report: <paramref name="exception"/> itself when it is an error of the command, or when it already names its input.</returns>
    public static ConversionException AddInput(Exception exception, FullPath path, string? part = null)
    {
        if (exception is ConversionException { IsFatal: true } or ConversionException { NamesInput: true })
            return (ConversionException)exception;

        var message = GetMessage(exception);
        if (part is not null && !message.Contains(part, StringComparison.Ordinal))
        {
            message = $"{part}: {message}";
        }

        if (!message.Contains(path.Value, StringComparison.Ordinal))
        {
            message = $"{path}: {message}";
        }

        return new ConversionException(message, exception) { NamesInput = true };
    }

    /// <summary>Gets the message of an error. The messages of the libraries that name their API are replaced.</summary>
    public static string GetMessage(Exception exception)
    {
        if (exception is InsufficientExecutionStackException)
            return "The elements of the document are nested too deeply";

        if (exception is not ImageResourceLimitException { Kind: not ImageResourceLimitKind.Unknown } limit)
            return exception.Message;

        var maximum = limit.Limit.ToString("N0", CultureInfo.InvariantCulture);
        return limit.Kind switch
        {
            ImageResourceLimitKind.Width => $"The image is too large: its width is more than {maximum} pixels",
            ImageResourceLimitKind.Height => $"The image is too large: its height is more than {maximum} pixels",
            ImageResourceLimitKind.FramePixels => $"The image is too large: it has more than {maximum} pixels",
            ImageResourceLimitKind.Frames => $"The image has more than {maximum} frames",
            ImageResourceLimitKind.TotalPixels => $"The image is too large: its frames have more than {maximum} pixels in total",
            ImageResourceLimitKind.EncodedBytes => $"The image file is larger than {maximum} bytes",
            ImageResourceLimitKind.MetadataBytes => $"The metadata of the image are larger than {maximum} bytes",
            ImageResourceLimitKind.LiveAllocationBytes => $"The image needs more than {maximum} bytes of memory",
            _ => exception.Message,
        };
    }
}
