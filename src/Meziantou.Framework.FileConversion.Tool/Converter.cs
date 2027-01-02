using System.Buffers;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Email;
using Meziantou.Framework.Email.Storage;
using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.FileConversionTool.Mobi;
using Meziantou.Framework.FileConversionTool.Outputs;
using Meziantou.Framework.FileConversionTool.Xps;
using Meziantou.Framework.Globbing;
using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.FileConversionTool;

/// <summary>Converts the input files to the output format, and names the output files.</summary>
internal sealed class Converter(ConversionSettings settings, TextWriter output, TextWriter error)
{
    private const string SingleOutputTemplate = "{dir}/{name}.{ext}";
    private const string PageOutputTemplate = "{dir}/{name}-{page}.{ext}";

    /// <summary>The number of leading bytes of a file that <see cref="DetectFormat"/> reads to recognize the image formats whose variant is not in the first bytes (DNG, AVIF, HEIC).</summary>
    internal const int ImageDetectionLength = 64 * 1024;

    private readonly HashSet<FullPath> _writtenPaths = [];
    private HashSet<FullPath> _inputPaths = [];
    private bool _hasErrors;

    /// <summary>Converts the inputs.</summary>
    /// <returns><see langword="false"/> when an input cannot be converted: its error is written, and the other inputs are converted.</returns>
    /// <exception cref="ConversionException">The command is not valid, or its only output cannot be written.</exception>
    /// <exception cref="OperationCanceledException">The conversion is canceled.</exception>
    public bool Convert(CancellationToken cancellationToken)
    {
        var paths = ResolveInputs(settings.Inputs);
        _inputPaths = [.. paths.Select(FileLinks.GetComparisonKey)];

        var template = settings.Output is null ? null : OutputNameTemplate.Parse(settings.Output);
        var outputFormat = settings.OutputFormat
            ?? (template is not null && !Path.GetExtension(template.Text).Contains('{', StringComparison.Ordinal) ? FileFormat.FromFileName(template.Text) : null)
            ?? throw new ConversionException("The output format is unknown: set --output-format, or end --output with the extension of the format");

        if (!outputFormat.CanWrite)
            throw new ConversionException($"The {outputFormat.Name} format cannot be written");

        if (settings.InputFormat is { CanRead: false } inputFormat)
            throw new ConversionException($"The {inputFormat.Name} format cannot be read");

        ValidateOutputPasswords(outputFormat);
        if (outputFormat.Kind is FileFormatKind.Pdf)
        {
            ValidatePdfOutputSettings();
        }

        var inputs = paths.ConvertAll(path => OpenInput(path, outputFormat));
        if (outputFormat.Kind is FileFormatKind.Mailbox or FileFormatKind.EmailMessage)
        {
            ConvertEmails(inputs, template, outputFormat, cancellationToken);
        }
        else if (outputFormat.Kind is FileFormatKind.Markdown or FileFormatKind.Html)
        {
            ConvertTextDocuments(inputs, template, outputFormat, cancellationToken);
        }
        else if (outputFormat.Kind is FileFormatKind.Archive)
        {
            ConvertArchives(inputs, template, outputFormat, cancellationToken);
        }
        else if (outputFormat.IsMultiPage)
        {
            ConvertToMultiPageFiles(inputs, template, outputFormat, cancellationToken);
        }
        else
        {
            ConvertToImageFiles(inputs, template, outputFormat, cancellationToken);
        }

        return !_hasErrors;
    }

    /// <summary>
    /// Converts items (inputs, or groups of inputs) that each give their own files. When there are several, an item that cannot be
    /// converted does not prevent the conversion of the others: its error is written.
    /// </summary>
    /// <param name="count">The number of items.</param>
    /// <param name="getPath">Gets the path of the input of an item, added to its errors, or null when the item has several inputs, whose errors already name them.</param>
    /// <param name="convert">Converts an item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void ConvertEach(int count, Func<int, FullPath?> getPath, Action<int> convert, CancellationToken cancellationToken)
    {
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                convert(i);
            }
            catch (Exception ex) when (ConversionErrors.IsFileError(ex) && getPath(i) is not null)
            {
                var exception = ConversionErrors.AddInput(ex, getPath(i)!.Value);
                if (count is 1 || exception.IsFatal)
                    throw exception;

                error.WriteLine(exception.Message);
                _hasErrors = true;
            }
        }
    }

    /// <summary>Checks that the options that encrypt the output apply to its format: an output in clear must not be taken for an encrypted one.</summary>
    private void ValidateOutputPasswords(FileFormat outputFormat)
    {
        Validate("--zip-password", settings.ZipPassword, outputFormat.ArchiveType is ArchiveType.Zip, "a zip or CBZ");
        Validate("--7z-password", settings.SevenZipPassword, outputFormat.ArchiveType is ArchiveType.SevenZip, "a 7z or CB7");
        Validate("--pdf-output-password", settings.PdfOutputPassword, outputFormat.Kind is FileFormatKind.Pdf, "a PDF");
        Validate("--pdf-owner-password", settings.PdfOwnerPassword, outputFormat.Kind is FileFormatKind.Pdf, "a PDF");
        if (settings.SevenZipEncryptHeaders && settings.SevenZipPassword is null)
            throw new ConversionException("--7z-encrypt-headers needs --7z-password: the output would not be encrypted");

        void Validate(string option, string? password, bool applies, string formats)
        {
            if (password is null)
                return;

            if (!applies)
                throw new ConversionException($"{option} only encrypts {formats} output: the {outputFormat.Name} output would not be encrypted");

            if (password.Length is 0)
                throw new ConversionException($"The password of {option} is empty: the output would not be encrypted");
        }
    }

    private void ValidatePdfOutputSettings()
    {
        var encrypted = settings.PdfOutputPassword is not null || settings.PdfOwnerPassword is not null;
        if (encrypted && settings.PdfConformance is not PdfConformance.None)
            throw new ConversionException("PDF/A does not allow encryption: remove --pdf-conformance, or --pdf-output-password and --pdf-owner-password");

        if (encrypted && settings.PdfLinearize)
            throw new ConversionException("A linearized PDF file cannot be encrypted: remove --pdf-linearize, or --pdf-output-password and --pdf-owner-password");

        if (settings.PdfPermissions is not null && settings.PdfOwnerPassword is null)
            throw new ConversionException("--pdf-permissions needs --pdf-owner-password: without an owner password, the user password allows every operation");

        if (settings.PdfOutputIntent is { } outputIntent)
        {
            if (settings.PdfConformance is PdfConformance.None)
                throw new ConversionException("--pdf-output-intent needs --pdf-conformance");

            if (!File.Exists(outputIntent))
                throw new ConversionException($"The ICC profile '{outputIntent}' does not exist");
        }
    }

    /// <summary>Expands the glob patterns of the inputs, sorted in natural order (<c>page2</c> before <c>page10</c>), and keeps the files and the folders (mailboxes) as they are given.</summary>
    internal static List<FullPath> ResolveInputs(IReadOnlyList<string> inputs)
    {
        var result = new List<FullPath>();
        foreach (var input in inputs)
        {
            if (File.Exists(input) || Directory.Exists(input) || input.AsSpan().IndexOfAny("*?[{") < 0)
            {
                var path = FullPath.FromPath(input);
                if (!File.Exists(path) && !Directory.Exists(path))
                    throw new ConversionException($"The input file '{path}' does not exist");

                result.Add(path);
                continue;
            }

            // The base folder is the part of the pattern before the first segment with a wildcard
            var normalized = input.Replace('\\', '/');
            var wildcard = normalized.AsSpan().IndexOfAny("*?[{");
            var separator = normalized.AsSpan(0, wildcard).LastIndexOf('/');
            var directory = separator < 0 ? "." : normalized[..(separator + 1)];
            var pattern = separator < 0 ? normalized : normalized[(separator + 1)..];

            var directoryPath = FullPath.FromPath(directory);
            if (!Directory.Exists(directoryPath))
                throw new ConversionException($"The folder '{directoryPath}' of the input pattern '{input}' does not exist");

            if (!Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase, out var glob))
                throw new ConversionException($"The input pattern '{input}' is not valid");

            var matches = glob.EnumerateFiles(directoryPath).Select(FullPath.FromPath).OrderBy(path => path.Value, NaturalStringComparer.Instance).ToList();
            if (matches.Count is 0)
                throw new ConversionException($"No file matches the input pattern '{input}'");

            result.AddRange(matches);
        }

        if (result.Count is 0)
            throw new ConversionException("No input file");

        return result;
    }

    /// <summary>
    /// Detects the format of a file from its content: an image format, PDF, EPUB, XPS, MOBI, or an archive (zip, 7z, RAR, tar...). An archive
    /// whose extension is the one of a comic book archive (<c>.cbz</c>, <c>.cbr</c>...) is a comic book archive, whatever its
    /// container. A Markdown, HTML or SVG file is recognized by its extension, or an HTML file by its start (<c>&lt;!DOCTYPE html</c>,
    /// <c>&lt;html</c>) and an SVG file by its <c>&lt;svg</c> root. An email file (PST, OST, mbox, EML, MSG, OFT, EMLX, TNEF) is detected by <see cref="EmailFormatDetector"/>. The extension
    /// is used when the content is not recognized.
    /// </summary>
    internal static FileFormat? DetectFormat(Stream stream, string fileName)
    {
        Span<byte> prefix = stackalloc byte[68];
        var length = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        prefix = prefix[..length];
        stream.Position = 0;

        var extensionFormat = FileFormat.FromFileName(fileName);

        // The text formats have no signature, and their text can start like one ("BM" of BMP, "%PDF-" in a document about PDF)
        // An SVG document is text too, and an .svgz file is a gzip stream
        if (extensionFormat?.Kind is FileFormatKind.Markdown or FileFormatKind.Html or FileFormatKind.Svg)
            return extensionFormat;

        // A MOBI book is a Palm database: its signature follows its name, which can start like another signature
        if (MobiBook.HasSignature(prefix))
            return FileFormat.Mobi;

        if (prefix.StartsWith("%PDF-"u8))
            return FileFormat.Pdf;

        // An EPUB file starts with its uncompressed "mimetype" entry
        if (prefix.StartsWith("PK\x03\x04"u8) && ((prefix.Length >= 58 && prefix[30..].StartsWith("mimetypeapplication/epub+zip"u8)) || extensionFormat?.Kind is FileFormatKind.Epub))
            return FileFormat.Epub;

        // An XPS document is a zip archive too: it is found from the relationships of its package, whatever its extension
        if (prefix.StartsWith("PK\x03\x04"u8) && extensionFormat?.Kind is not FileFormatKind.Comic && (extensionFormat?.Kind is FileFormatKind.Xps || XpsPackage.IsXpsDocument(stream)))
            return FileFormat.Xps;

        var imageFormat = Image.DetectFormat(prefix);

        // A DNG file is a TIFF file whose first directory has a DNGVersion tag: the tag is usually among the last entries of
        // the directory, past the first bytes (fuzz regression). The brands of an ISO base media file (AVIF, HEIC) are in its first
        // box, which can be longer than the first bytes (fuzz regression)
        if (imageFormat is ImageFormat.Tiff || (prefix.Length >= 8 && prefix[4..].StartsWith("ftyp"u8)))
        {
            imageFormat = DetectImageFormat(stream);
        }

        if (imageFormat is not ImageFormat.Unknown and not ImageFormat.Custom)
            return FileFormat.FromImageFormat(imageFormat);

        ArchiveFormatInfo archiveFormat;
        try
        {
            archiveFormat = ArchiveFile.DetectFormat(stream);
        }
        catch (InvalidDataException)
        {
            // A compressed stream whose content is corrupted
            archiveFormat = default;
        }

        var archiveType = archiveFormat switch
        {
            { Format: ArchiveFormat.Zip } => ArchiveType.Zip,
            { Format: ArchiveFormat.SevenZip } => ArchiveType.SevenZip,
            { Format: ArchiveFormat.Rar } => ArchiveType.Rar,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.None } => ArchiveType.Tar,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.GZip } => ArchiveType.TarGzip,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.BZip2 } => ArchiveType.TarBzip2,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.Xz } => ArchiveType.TarXz,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.Lzma } => ArchiveType.TarLzma,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.LZip } => ArchiveType.TarLzip,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.Zstandard } => ArchiveType.TarZstandard,
            { Format: ArchiveFormat.Tar, CompressionFormat: CompressionFormat.UnixCompress } => ArchiveType.TarUnixCompress,
            _ => ArchiveType.None,
        };

        if (archiveType is not ArchiveType.None)
            return FileFormat.FromArchiveType(archiveType, comic: extensionFormat?.Kind is FileFormatKind.Comic);

        stream.Position = 0;
        var emailFormat = EmailFormatDetector.Detect(stream) switch
        {
            EmailFileFormat.Pst => FileFormat.Pst,
            EmailFileFormat.Ost => FileFormat.Ost,
            EmailFileFormat.Mbox => FileFormat.Mbox,
            EmailFileFormat.Msg => FileFormat.Msg,
            EmailFileFormat.OutlookTemplate => FileFormat.Oft,
            EmailFileFormat.Tnef => FileFormat.Tnef,
            EmailFileFormat.Emlx => FileFormat.Emlx,
            EmailFileFormat.Eml => FileFormat.Eml,
            _ => null,
        };
        stream.Position = 0;
        if (emailFormat is not null)
            return emailFormat;

        if (extensionFormat is not null)
            return extensionFormat;

        if (IsHtml(prefix))
            return FileFormat.Html;

        return IsSvg(prefix) ? FileFormat.Svg : null;
    }

    /// <summary>
    /// Detects the format of an image from its first <see cref="ImageDetectionLength"/> bytes, which hold the first directory of the
    /// TIFF files that cameras and raw converters write, and the brands of an ISO base media file.
    /// </summary>
    private static ImageFormat DetectImageFormat(Stream stream)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ImageDetectionLength);
        try
        {
            stream.Position = 0;
            var length = stream.ReadAtLeast(buffer.AsSpan(0, ImageDetectionLength), ImageDetectionLength, throwOnEndOfStream: false);
            return Image.DetectFormat(buffer.AsSpan(0, length));
        }
        finally
        {
            stream.Position = 0;
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Detects the format of a mailbox folder: a Maildir folder (with <c>cur</c>, <c>new</c> and <c>tmp</c>), else a folder of mbox files.</summary>
    internal static FileFormat DetectFolderFormat(string path) => MailboxConverter.DetectFormat(path) is Email.Storage.MailboxFormat.Maildir ? FileFormat.Maildir : FileFormat.Mbox;

    /// <summary>Gets the name of a format with its indefinite article: <c>a PNG</c>, <c>an EPUB</c>, <c>an HTML</c>.</summary>
    private static string WithArticle(string name) => (name is "HTML" or "MSG" or "Mbox" or "XPS" || "AEIOaeio".Contains(name[0], StringComparison.Ordinal) ? "an " : "a ") + name;

    private static bool IsHtml(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            prefix = prefix[3..];
        }

        prefix = prefix.TrimStart(" \t\r\n"u8);
        return StartsWithIgnoreCase(prefix, "<!doctype html"u8) || StartsWithIgnoreCase(prefix, "<html"u8);
    }

    /// <summary>Gets a value indicating whether a file starts like an SVG document: <c>&lt;svg</c>, or an XML declaration or a <c>&lt;!DOCTYPE svg</c> followed by <c>&lt;svg</c> in the prefix.</summary>
    private static bool IsSvg(ReadOnlySpan<byte> prefix)
    {
        if (prefix.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            prefix = prefix[3..];
        }

        prefix = prefix.TrimStart(" \t\r\n"u8);
        if (prefix.StartsWith("<svg"u8))
            return true;

        return (prefix.StartsWith("<?xml"u8) || StartsWithIgnoreCase(prefix, "<!doctype svg"u8)) && (prefix.IndexOf("<svg"u8) >= 0 || prefix.IndexOf("<!DOCTYPE svg"u8) >= 0);
    }

    private static bool StartsWithIgnoreCase(ReadOnlySpan<byte> value, ReadOnlySpan<byte> prefix)
        => value.Length >= prefix.Length && Ascii.EqualsIgnoreCase(value[..prefix.Length], prefix);

    /// <summary>Detects the format of an input. An input that cannot be converted to the output format has an error, reported when it is converted.</summary>
    private ConversionInput OpenInput(FullPath path, FileFormat outputFormat)
    {
        try
        {
            var format = DetectInputFormat(path);

            // Only a mailbox (Maildir, a folder of mbox files) is a folder
            if (outputFormat.Kind is not (FileFormatKind.Mailbox or FileFormatKind.EmailMessage) && Directory.Exists(path))
                throw new ConversionException($"The input '{path}' is a folder, which cannot be converted to {outputFormat.Name}: only a mailbox folder (Maildir, mbox) can be converted, to another mailbox or to message files");

            return new ConversionInput(path, format, Error: null);
        }
        catch (Exception ex) when (ConversionErrors.IsFileError(ex))
        {
            return new ConversionInput(path, DetectedFormat: null, ConversionErrors.AddInput(ex, path));
        }
    }

    private FileFormat DetectInputFormat(FullPath path)
    {
        var isDirectory = Directory.Exists(path);
        if (settings.InputFormat is { } format)
        {
            if (isDirectory && format != FileFormat.Mbox && format != FileFormat.Maildir)
                throw new ConversionException($"The input '{path}' is a folder, which is not {WithArticle(format.Name)} file: only a mailbox folder (Maildir, mbox) can be converted");

            return format;
        }

        if (isDirectory)
            return DetectFolderFormat(path);

        using var stream = File.OpenRead(path);
        return DetectFormat(stream, path.Name)
            ?? throw new ConversionException($"The format of '{path}' is not supported. Set --input-format if its content is in a supported format");
    }

    /// <summary>Converts each archive to its own archive of the output format, by copying its entries.</summary>
    private void ConvertArchives(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        template ??= OutputNameTemplate.Parse(SingleOutputTemplate);
        ConvertEach(inputs.Count, i => inputs[i].Path, i =>
        {
            var input = inputs[i];
            if (input.Format.Kind is not (FileFormatKind.Archive or FileFormatKind.Comic or FileFormatKind.Epub or FileFormatKind.Xps))
                throw new ConversionException($"The input '{input.Path}' is {WithArticle(input.Format.Name)} file, which cannot be converted to an archive: only archives can");

            var values = new OutputNameValues(input.Name, outputFormat.DefaultExtension[1..], input.Path.Parent, Page: 1, PageCount: 1, i + 1, inputs.Count);
            var outputPath = GetOutputPath(template, values, input.Path);
            outputPath.CreateParentDirectory();
            ArchiveOutputWriter.Write(outputPath, input.Path, outputFormat, settings, error, cancellationToken);
            output.WriteLine(outputPath);
        }, cancellationToken);
    }

    /// <summary>Converts each mailbox to another mailbox format or to a folder of message files (EML, MSG), and each message to another message format.</summary>
    private void ConvertEmails(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        if (outputFormat.Kind is FileFormatKind.Mailbox && inputs.Exists(input => input.DetectedFormat?.Kind is FileFormatKind.EmailMessage))
        {
            ConvertMessagesToMailboxes(inputs, template, outputFormat, cancellationToken);
            return;
        }

        template ??= OutputNameTemplate.Parse(SingleOutputTemplate);
        var extension = GetExtension(template, outputFormat);
        ConvertEach(inputs.Count, i => inputs[i].Path, i =>
        {
            var input = inputs[i];
            EnsureEmail(input, outputFormat);
            if (input.Format.Kind is FileFormatKind.Mailbox && outputFormat.MailboxFormat is null)
                throw new ConversionException($"The input '{input.Path}' is {WithArticle(input.Format.Name)} mailbox, which cannot be converted to {outputFormat.Name}: a mailbox can be converted to PST, OST, Mbox or Maildir, or to a folder of EML or MSG files");

            var values = new OutputNameValues(input.Name, extension[1..], input.Path.Parent, Page: 1, PageCount: 1, i + 1, inputs.Count);
            var outputPath = GetOutputPath(template, values, input.Path);
            if (input.Format.Kind is FileFormatKind.Mailbox)
            {
                // In the folder of an input mailbox, the output would be read as one of its folders
                if (inputs.Find(other => Directory.Exists(other.Path) && FileLinks.GetComparisonKey(outputPath).IsChildOf(FileLinks.GetComparisonKey(other.Path))) is { } folder)
                    throw new ConversionException($"The output '{outputPath}' is in the input folder '{folder.Path}'") { IsFatal = true };

                outputPath.CreateParentDirectory();
                EmailOutputWriter.WriteMailbox(input.Path, input.Format, outputPath, outputFormat, settings, error, cancellationToken);
            }
            else
            {
                outputPath.CreateParentDirectory();
                EmailOutputWriter.WriteMessage(input.Path, input.Format, outputPath, outputFormat, cancellationToken);
            }

            output.WriteLine(outputPath);
        }, cancellationToken);
    }

    private static void EnsureEmail(ConversionInput input, FileFormat outputFormat)
    {
        if (input.Format.Kind is not (FileFormatKind.Mailbox or FileFormatKind.EmailMessage))
            throw new ConversionException($"The input '{input.Path}' is {WithArticle(input.Format.Name)} file, which cannot be converted to {outputFormat.Name}: only mailboxes and email messages can");
    }

    /// <summary>
    /// Writes messages to a mailbox: an mbox file, or the inbox of an Outlook data file or of a Maildir folder. All the inputs go to
    /// one mailbox, or each input to its own mailbox with <c>--per-input</c>.
    /// </summary>
    private void ConvertMessagesToMailboxes(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        var groups = GetGroups(inputs);
        if (groups.Count is 1 && inputs.Count > 1 && template is null)
            throw new ConversionException($"The {inputs.Count.ToString(CultureInfo.InvariantCulture)} messages go to one {outputFormat.Name} mailbox: set its path with --output, or use --per-input to convert each message to its own mailbox");

        template ??= OutputNameTemplate.Parse(SingleOutputTemplate);
        var extension = GetExtension(template, outputFormat);
        ConvertEach(groups.Count, i => groups[i] is [var input] ? input.Path : null, i =>
        {
            var group = groups[i];
            foreach (var input in group)
            {
                EnsureEmail(input, outputFormat);
                if (input.Format.Kind is FileFormatKind.Mailbox)
                    throw new ConversionException($"The input '{input.Path}' is {WithArticle(input.Format.Name)} mailbox, which cannot be converted to {outputFormat.Name} with email messages: convert the mailboxes and the messages separately");
            }

            var first = group[0];
            var outputPath = GetOutputPath(template, new OutputNameValues(first.Name, extension[1..], first.Path.Parent, Page: 1, PageCount: 1, i + 1, groups.Count), first.Path);
            outputPath.CreateParentDirectory();
            EmailOutputWriter.WriteMessages([.. group.Select(input => (input.Path, input.Format))], outputPath, outputFormat, settings, error, cancellationToken);
            output.WriteLine(outputPath);
        }, cancellationToken);
    }

    /// <summary>Gets the inputs of each output: all the inputs go to one output, or each input to its own output with <c>--per-input</c>.</summary>
    private List<IReadOnlyList<ConversionInput>> GetGroups(List<ConversionInput> inputs)
        => settings.PerInput || inputs.Count is 1 ? inputs.ConvertAll(input => (IReadOnlyList<ConversionInput>)[input]) : [inputs];

    /// <summary>Converts each Markdown document to HTML, or each HTML document to Markdown.</summary>
    private void ConvertTextDocuments(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        var inputKind = outputFormat.Kind is FileFormatKind.Html ? FileFormatKind.Markdown : FileFormatKind.Html;
        template ??= OutputNameTemplate.Parse(SingleOutputTemplate);
        var extension = GetExtension(template, outputFormat);
        ConvertEach(inputs.Count, i => inputs[i].Path, i =>
        {
            var input = inputs[i];
            if (input.Format.Kind != inputKind)
                throw new ConversionException($"The input '{input.Path}' is {WithArticle(input.Format.Name)} file, which cannot be converted to {outputFormat.Name}: only {(inputKind is FileFormatKind.Markdown ? "Markdown" : "HTML")} documents can");

            var values = new OutputNameValues(input.Name, extension[1..], input.Path.Parent, Page: 1, PageCount: 1, i + 1, inputs.Count);
            var outputPath = GetOutputPath(template, values, input.Path);

            var result = outputFormat.Kind is FileFormatKind.Html
                ? TextDocumentConverter.MarkdownToHtml(File.ReadAllText(input.Path), input.Name, settings, settings.HtmlFragment).Html
                : TextDocumentConverter.HtmlToMarkdown(HtmlInputDocument.Parse(File.ReadAllBytes(input.Path)), settings);

            outputPath.CreateParentDirectory();
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(result);
            ArchiveFiles.WriteAtomically(outputPath, stream => stream.Write(bytes), cancellationToken);
            output.WriteLine(outputPath);
        }, cancellationToken);
    }

    private void ConvertToMultiPageFiles(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        if (settings.PerPage)
        {
            // Each page goes to its own file, named like the images of a conversion to single-image files
            ConvertPages(inputs, template, outputFormat, (outputPath, document, page) => WriteMultiPageFile(outputPath, outputFormat, document, [page], pageCount: 1, cancellationToken), cancellationToken);
            return;
        }

        var groups = GetGroups(inputs);
        if (groups.Count is 1 && inputs.Count > 1 && template is null)
            throw new ConversionException($"The {inputs.Count.ToString(CultureInfo.InvariantCulture)} inputs go to one {outputFormat.Name} file: set its path with --output, or use --per-input to convert each input to its own file");

        template ??= OutputNameTemplate.Parse(SingleOutputTemplate);
        ConvertEach(groups.Count, i => groups[i] is [var input] ? input.Path : null, i =>
        {
            var group = groups[i];
            var first = group[0];
            var inputPageCount = template.HasCount ? group.Sum(input => CountPages(input, outputFormat, cancellationToken)) : 1;
            var outputPath = GetOutputPath(template, new OutputNameValues(first.Name, outputFormat.DefaultExtension[1..], first.Path.Parent, Page: 1, inputPageCount, i + 1, groups.Count), first.Path);

            var documents = new List<InputDocument>();
            try
            {
                foreach (var input in group)
                {
                    documents.Add(OpenDocument(input, outputFormat, error, cancellationToken));
                }

                var pageCount = documents.All(document => document.PageCount is not null) ? documents.Sum(document => settings.Pages.Count(document.PageCount!.Value)) : (int?)null;

                // The metadata of a document is copied when it is the only input of the output
                var source = documents.Count is 1 ? documents[0] : null;
                if (outputFormat.Kind is FileFormatKind.Pdf && settings.PdfConformance is PdfConformance.None && source is PdfInputDocument { Document: { Pages.Count: > 0 } pdf } && pageCount == pdf.Pages.Count)
                {
                    // The whole document is kept. (The PDF/A outputs are made from the pages: PDF/A does not allow all that a document can have)
                    outputPath.CreateParentDirectory();
                    PdfOutputWriter.WriteDocument(outputPath, pdf, settings, cancellationToken);
                }
                else
                {
                    WriteMultiPageFile(outputPath, outputFormat, source, SelectPages(documents, cancellationToken), pageCount, cancellationToken);
                }
            }
            finally
            {
                foreach (var document in documents)
                {
                    document.Dispose();
                }
            }

            output.WriteLine(outputPath);
        }, cancellationToken);
    }

    private void ConvertToImageFiles(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        var encoder = settings.CreateEncoder(outputFormat.ImageFormat, GetExtension(template, outputFormat));
        ConvertPages(inputs, template, outputFormat, (outputPath, _, page) =>
        {
            using var image = settings.RenderImage(page, encoder, error, cancellationToken);
            outputPath.CreateParentDirectory();
            ArchiveFiles.WriteAtomically(outputPath, stream => image.Save(stream, encoder), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Writes each selected page of the inputs to its own file.</summary>
    private void ConvertPages(List<ConversionInput> inputs, OutputNameTemplate? template, FileFormat outputFormat, Action<FullPath, InputDocument, ConversionPage> write, CancellationToken cancellationToken)
    {
        var extension = GetExtension(template, outputFormat);

        // The documents are opened one at a time, but their page counts are needed first to number the output files
        var pageCounts = new (int? Total, int? Selected, bool IsValid)[inputs.Count];
        ConvertEach(inputs.Count, i => inputs[i].Path, i =>
        {
            int? count;
            if (template is { HasCount: true })
            {
                count = CountPages(inputs[i], outputFormat, cancellationToken);
            }
            else
            {
                // The warnings are written when the pages are converted
                using var document = OpenDocument(inputs[i], outputFormat, TextWriter.Null, cancellationToken);
                count = document.PageCount;
            }

            pageCounts[i] = (count, count is null ? null : settings.Pages.Count(count.Value), IsValid: true);
        }, cancellationToken);

        int? indexCount = pageCounts.All(count => count.Selected is not null || !count.IsValid) ? pageCounts.Sum(count => count.Selected ?? 0) : null;
        var index = 0;
        ConvertEach(inputs.Count, i => inputs[i].Path, i =>
        {
            // The error of the input is already reported
            if (!pageCounts[i].IsValid)
                return;

            var input = inputs[i];
            var inputTemplate = template ?? OutputNameTemplate.Parse(pageCounts[i].Selected is 1 ? SingleOutputTemplate : PageOutputTemplate);
            using var document = OpenDocument(input, outputFormat, error, cancellationToken);
            var written = 0;
            foreach (var page in SelectPages([document], cancellationToken))
            {
                index++;
                written++;
                try
                {
                    var values = new OutputNameValues(input.Name, extension[1..], input.Path.Parent, page.PageNumber, pageCounts[i].Total, index, indexCount);
                    var outputPath = GetOutputPath(inputTemplate, values, input.Path);
                    write(outputPath, document, page);
                    output.WriteLine(outputPath);
                }
                catch (Exception ex) when (ConversionErrors.IsFileError(ex))
                {
                    throw page.CreateError(ex);
                }
            }

            if (written is 0)
                throw new ConversionException($"The input '{input.Path}' has no page to convert");
        }, cancellationToken);
    }

    private InputDocument OpenDocument(ConversionInput input, FileFormat outputFormat, TextWriter warnings, CancellationToken cancellationToken)
    {
        try
        {
            return InputDocument.Open(input.Path, input.Format, settings, outputFormat, warnings, cancellationToken);
        }
        catch (Exception ex) when (ConversionErrors.IsFileError(ex))
        {
            throw ConversionErrors.AddInput(ex, input.Path);
        }
    }

    /// <summary>Gets the number of pages of an input, for <c>{count}</c>. A document whose page count is not known is laid out, as PDF pages: they are not rendered.</summary>
    private int CountPages(ConversionInput input, FileFormat outputFormat, CancellationToken cancellationToken)
    {
        using var document = OpenDocument(input, outputFormat, TextWriter.Null, cancellationToken);
        if (document.PageCount is { } count)
            return count;

        using var printedDocument = OpenDocument(input, FileFormat.Pdf, TextWriter.Null, cancellationToken);
        return printedDocument.GetPages(cancellationToken).Count();
    }

    /// <summary>Writes pages to a PDF, comic book archive or TIFF file. The title and the author of <paramref name="source"/> go to the metadata of a PDF file.</summary>
    private void WriteMultiPageFile(FullPath outputPath, FileFormat outputFormat, InputDocument? source, IEnumerable<ConversionPage> pages, int? pageCount, CancellationToken cancellationToken)
    {
        outputPath.CreateParentDirectory();
        switch (outputFormat.Kind)
        {
            case FileFormatKind.Pdf:
                PdfOutputWriter.Write(outputPath, pages, source, copyAttachments: !settings.PerPage, settings, error, cancellationToken);
                break;
            case FileFormatKind.Comic:
                ComicOutputWriter.Write(outputPath, outputFormat, pages, pageCount, settings, error, cancellationToken);
                break;
            case FileFormatKind.Image:
                TiffOutputWriter.Write(outputPath, pages, settings, error, cancellationToken);
                break;
            default:
                throw new ConversionException($"The {outputFormat.Name} format cannot be written");
        }
    }

    /// <summary>Gets the pages of the documents that <c>--pages</c> selects, in order. The pages after the last selected one are not produced.</summary>
    private IEnumerable<ConversionPage> SelectPages(List<InputDocument> documents, CancellationToken cancellationToken)
    {
        var lastPage = settings.Pages.Last;
        foreach (var document in documents)
        {
            var count = 0;
            using var pages = document.GetPages(cancellationToken).GetEnumerator();
            while (MoveNext(document, pages))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = pages.Current;
                page.Input = document;
                try
                {
                    if (settings.Pages.Contains(page.PageNumber))
                    {
                        count++;
                        yield return page;
                    }
                }
                finally
                {
                    page.Discard();
                }

                if (page.PageNumber >= lastPage)
                    break;
            }

            if (count is 0 && documents.Count > 1)
            {
                error.WriteLine($"{document.Path}: the input has no page to convert, and is not in the output");
            }
        }

        static bool MoveNext(InputDocument document, IEnumerator<ConversionPage> pages)
        {
            try
            {
                return pages.MoveNext();
            }
            catch (Exception ex) when (ConversionErrors.IsFileError(ex))
            {
                throw ConversionErrors.AddInput(ex, document.Path);
            }
        }
    }

    /// <summary>Gets the extension of the output files: the one of the output template when it is an extension of the output format (<c>.apng</c>, <c>.c7z</c>), or the default extension of the format.</summary>
    private static string GetExtension(OutputNameTemplate? template, FileFormat outputFormat)
        => template is not null && FileFormat.FromExtension(Path.GetExtension(template.Text)) == outputFormat ? Path.GetExtension(template.Text) : outputFormat.DefaultExtension;

    private FullPath GetOutputPath(OutputNameTemplate template, OutputNameValues values, FullPath input)
    {
        var path = FullPath.FromPath(template.Format(values));
        if (!_writtenPaths.Add(path))
        {
            var hint = template.HasPageNumber ? "" : ". Add {page} or {index} to the output template to name each page";
            throw new ConversionException($"Several outputs have the same path '{path}'{hint}") { IsFatal = true };
        }

        // A link (of the file or of a parent folder) can make an output path another name of an input
        if (_inputPaths.Contains(FileLinks.GetComparisonKey(path)))
            throw new ConversionException($"The output '{path}' is the input file '{input}'") { IsFatal = true };

        if (!settings.Overwrite && (File.Exists(path) || Directory.Exists(path)))
            throw new ConversionException(Directory.Exists(path) ? $"The output folder '{path}' already exists" : $"The output file '{path}' already exists. Use --overwrite to replace it") { NamesInput = true };

        return path;
    }

    /// <summary>An input and its format, or the error that prevents its conversion.</summary>
    private sealed record ConversionInput(FullPath Path, FileFormat? DetectedFormat, ConversionException? Error)
    {
        /// <summary>Gets the format of the input.</summary>
        /// <exception cref="ConversionException">The input cannot be converted.</exception>
        public FileFormat Format => DetectedFormat ?? throw Error!;

        /// <summary>Gets the name of the input, without the extension of its format. The name of a folder has no other extension: <c>john.doe</c>.</summary>
        public string Name => Directory.Exists(Path) && FileFormat.FromFileName(Path.Name) is null ? Path.Name : FileFormat.GetNameWithoutExtension(Path.Name);
    }
}
