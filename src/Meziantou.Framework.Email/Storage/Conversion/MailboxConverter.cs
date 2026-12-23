using System.Globalization;
using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Storage;

/// <summary>
/// Converts a mailbox from one format to another, with its tree of folders: an Outlook data file, a folder of mbox files
/// (Thunderbird) or a Maildir folder. The messages of mbox and Maildir folders are copied as they are between these formats
/// (an mbox file has LF line breaks), and converted through <see cref="EmailMessage"/> to and from Outlook data files. A mailbox
/// can also be exported to a directory of message files (<see cref="MailboxFormat.Eml"/>, <see cref="MailboxFormat.Msg"/>).
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../../tests/Meziantou.Framework.Email.Tests/MailboxConverterTests.cs" ref:region="MailboxConverter_Usage" ref:dedent="true">
/// // An Outlook data file to the folders of Thunderbird, then to a Maildir folder
/// var result = MailboxConverter.Convert(pstPath, mboxPath, MailboxFormat.Mbox);
/// Assert.Empty(result.Errors);
/// Assert.True(File.Exists(Path.Combine(mboxPath, "Inbox")));
///
/// var copy = MailboxConverter.Convert(mboxPath, maildirPath, MailboxFormat.Maildir);
/// Assert.Equal(result.MessageCount, copy.MessageCount);
/// Assert.Equal(MailboxFormat.Maildir, MailboxConverter.DetectFormat(maildirPath));
/// </code>
/// </example>
public static class MailboxConverter
{
    private const string InboxName = "Inbox";
    private const string SubfolderSuffix = ".sbd";

    /// <summary>The maximum size of a name in UTF-8, before its suffix and its extension: most file systems limit a name to 255 bytes, or to 255 characters.</summary>
    private const int MaxNameSize = 200;

    /// <summary>Returns the format of a mailbox: a directory with <c>cur</c>, <c>new</c> and <c>tmp</c> is a Maildir folder, another directory a folder of mbox files, and a file is detected from its content.</summary>
    /// <param name="path">The path of the file or of the directory.</param>
    /// <returns>The format, or <see langword="null"/> when the path is not a mailbox the converter reads.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static MailboxFormat? DetectFormat(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Directory.Exists(path))
        {
            return EmailFormatDetector.Detect(path) == EmailFileFormat.Maildir ? MailboxFormat.Maildir : MailboxFormat.Mbox;
        }

        if (!File.Exists(path))
        {
            return null;
        }

        return EmailFormatDetector.Detect(path) switch
        {
            EmailFileFormat.Pst or EmailFileFormat.Ost => MailboxFormat.Pst,
            EmailFileFormat.Mbox => MailboxFormat.Mbox,
            _ => new FileInfo(path).Length == 0 ? MailboxFormat.Mbox : null,
        };
    }

    /// <summary>Converts a mailbox, whose format is detected (see <see cref="DetectFormat"/>) unless <see cref="MailboxConversionOptions.SourceFormat"/> is set, to another format.</summary>
    /// <param name="sourcePath">The path of the mailbox to read.</param>
    /// <param name="destinationPath">The path of the mailbox to write: the file of an Outlook data file, or the directory of an mbox or a Maildir mailbox. It must not exist, or be an empty directory.</param>
    /// <param name="destinationFormat">The format of the mailbox to write.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <returns>The number of folders and messages written, and the folders and messages that could not be converted.</returns>
    /// <exception cref="InvalidOperationException">The source is not a mailbox the converter reads.</exception>
    /// <exception cref="IOException">The destination exists, or a file cannot be read or written.</exception>
    /// <exception cref="EmailException">The source is malformed, beyond the messages the converter skips.</exception>
    public static MailboxConversionResult Convert(string sourcePath, string destinationPath, MailboxFormat destinationFormat, MailboxConversionOptions? options = null)
        => Convert(sourcePath, destinationPath, destinationFormat, options, CancellationToken.None);

    /// <summary>Converts a mailbox, whose format is detected (see <see cref="DetectFormat"/>) unless <see cref="MailboxConversionOptions.SourceFormat"/> is set, to another format.</summary>
    /// <param name="sourcePath">The path of the mailbox to read.</param>
    /// <param name="destinationPath">The path of the mailbox to write: the file of an Outlook data file, or the directory of an mbox or a Maildir mailbox. It must not exist, or be an empty directory.</param>
    /// <param name="destinationFormat">The format of the mailbox to write.</param>
    /// <param name="options">The options, or <see langword="null"/> for the default options.</param>
    /// <param name="cancellationToken">The token to cancel the conversion between two messages. A canceled conversion leaves a partial mailbox in <paramref name="destinationPath"/>.</param>
    /// <returns>The number of folders and messages written, and the folders and messages that could not be converted.</returns>
    /// <exception cref="ArgumentException">The <see cref="MailboxConversionOptions.SourceFormat"/> is not a format the converter reads.</exception>
    /// <exception cref="InvalidOperationException">The source is not a mailbox the converter reads.</exception>
    /// <exception cref="IOException">The destination exists, or a file cannot be read or written.</exception>
    /// <exception cref="EmailException">The source is malformed, beyond the messages the converter skips.</exception>
    /// <exception cref="OperationCanceledException">The conversion is canceled.</exception>
    public static MailboxConversionResult Convert(string sourcePath, string destinationPath, MailboxFormat destinationFormat, MailboxConversionOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(destinationPath);
        options ??= new MailboxConversionOptions();
        if (options.SourceFormat is not (null or MailboxFormat.Pst or MailboxFormat.Mbox or MailboxFormat.Maildir))
        {
            throw new ArgumentException($"The converter does not read the format {options.SourceFormat}.", nameof(options));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var sourceFormat = options.SourceFormat ?? DetectFormat(sourcePath) ?? throw new InvalidOperationException($"'{sourcePath}' is not an Outlook data file, an mbox file, a folder of mbox files or a Maildir folder.");
        if (File.Exists(destinationPath) || (Directory.Exists(destinationPath) && Directory.EnumerateFileSystemEntries(destinationPath).Any()))
        {
            throw new IOException($"The destination '{destinationPath}' exists.");
        }

        var result = new MailboxConversionResult();
        using var destination = CreateDestination(destinationPath, destinationFormat, options);
        foreach (var folder in ReadSource(sourcePath, sourceFormat, options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                destination.EnsureFolder(folder.Path, folder.ContainerClass);
            }
            catch (PathTooLongException ex)
            {
                // The file system refuses the path of this folder: the others can be converted
                result.AddError(folder.Path, ex.Message);
                continue;
            }

            result.FolderCount++;
            foreach (var load in folder.Messages())
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A message that cannot be read is reported, and the next messages of the folder are converted
                SourceMessage? message;
                try
                {
                    message = load();
                }
                catch (Exception ex) when (ex is EmailException or InvalidOperationException)
                {
                    result.AddError(folder.Path, ex.Message);
                    continue;
                }

                if (message is null)
                {
                    continue;
                }

                if (message.IsDeleted && !options.IncludeDeletedMessages)
                {
                    result.DeletedMessageCount++;
                    continue;
                }

                if (message.Item is { } item && destinationFormat is not (MailboxFormat.Pst or MailboxFormat.Msg) && !options.IncludeNonMailItems && !IsMail(item))
                {
                    result.SkippedItemCount++;
                    continue;
                }

                try
                {
                    destination.Add(folder.Path, message);
                    result.MessageCount++;
                }
                catch (Exception ex) when (ex is EmailException or InvalidOperationException or PathTooLongException)
                {
                    result.AddError(folder.Path, ex.Message);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        destination.Complete();
        return result;
    }

    /// <summary>Returns the read state of an mbox message: the read flag of the X-Mozilla-Status header of Thunderbird, else the <c>R</c> of the Status header (mutt, Thunderbird), or <see langword="null"/> when the message has neither.</summary>
    internal static bool? GetMboxReadState(ReadOnlySpan<byte> content)
    {
        bool? status = null;
        while (!content.IsEmpty)
        {
            var end = content.IndexOf((byte)'\n');
            var line = (end < 0 ? content : content[..end]).TrimEnd((byte)'\r');
            content = end < 0 ? [] : content[(end + 1)..];
            if (line.IsEmpty)
            {
                break;
            }

            if (MboxMessage.TryGetHeaderValue(line, "X-Mozilla-Status"u8, out var mozillaStatus))
            {
                // Hexadecimal flags, where 0x0001 is read
                if (uint.TryParse(mozillaStatus, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var flags))
                {
                    return (flags & 1) != 0;
                }
            }
            else if (MboxMessage.TryGetHeaderValue(line, "Status"u8, out var value))
            {
                status = value.Contains((byte)'R');
            }
        }

        return status;
    }

    private static bool IsMail(MapiMessage item) => item.GetType() == typeof(MapiMessage) || item is MapiMeetingMessage;

    private static IEnumerable<SourceFolder> ReadSource(string path, MailboxFormat format, MailboxConversionOptions options) => format switch
    {
        MailboxFormat.Pst => ReadPst(path, options),
        MailboxFormat.Maildir => ReadMaildir(MaildirFolder.Open(path), options),
        _ => File.Exists(path) ? [ReadMboxFile(path, [Path.GetFileNameWithoutExtension(path)], options)] : ReadMboxDirectory(path, [], options),
    };

    private static IEnumerable<SourceFolder> ReadPst(string path, MailboxConversionOptions options)
    {
        using var file = PstFile.Open(path, options.PstReadOptions);
        var root = file.Store.IpmSubtree ?? file.RootFolder;
        if (root.ContentCount > 0)
        {
            yield return new SourceFolder([InboxName], ContainerClass: null, () => ReadPstItems(root));
        }

        foreach (var folder in EnumeratePstFolders(root, []))
        {
            yield return folder;
        }
    }

    private static IEnumerable<SourceFolder> EnumeratePstFolders(PstFolder folder, string[] path)
    {
        foreach (var child in folder.Folders)
        {
            if (child.IsSearchFolder)
            {
                continue;
            }

            string[] childPath = [.. path, child.DisplayName ?? "Folder"];
            yield return new SourceFolder(childPath, child.ContainerClass, () => ReadPstItems(child));
            foreach (var descendant in EnumeratePstFolders(child, childPath))
            {
                yield return descendant;
            }
        }
    }

    private static IEnumerable<Func<SourceMessage?>> ReadPstItems(PstFolder folder)
    {
        foreach (var load in folder.EnumerateItemLoaders())
        {
            yield return () => load() is { } item ? new SourceMessage(item, Content: null, item.IsRead, Sender: null, Date: null, MimeReadOptions.Default) : null;
        }
    }

    private static IEnumerable<SourceFolder> ReadMaildir(MaildirFolder root, MailboxConversionOptions options)
    {
        yield return new SourceFolder([InboxName], ContainerClass: null, () => ReadMaildirMessages(root, options));
        foreach (var (name, folder) in root.EnumerateFolders())
        {
            // Maildir++: the levels of the name are separated by dots
            var levels = name.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (options.MaildirFolderNameEncoding == MaildirFolderNameEncoding.ModifiedUtf7)
            {
                levels = [.. levels.Select(MaildirFolder.DecodeFolderName)];
            }

            yield return new SourceFolder(levels, ContainerClass: null, () => ReadMaildirMessages(folder, options));
        }
    }

    private static IEnumerable<Func<SourceMessage?>> ReadMaildirMessages(MaildirFolder folder, MailboxConversionOptions options)
    {
        foreach (var message in folder.EnumerateMessages())
        {
            yield return () => new SourceMessage(Item: null, () => File.ReadAllBytes(message.FullPath), message.Flags.HasFlag(MaildirFlags.Seen), Sender: null, Date: null, options.MimeReadOptions ?? MimeReadOptions.Default);
        }
    }

    private static IEnumerable<SourceFolder> ReadMboxDirectory(string directory, string[] path, MailboxConversionOptions options)
    {
        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
        {
            // The summaries (.msf) and the other files of a profile, such as the filters, are not folders
            var name = Path.GetFileName(file);
            if (name is ['.', ..] || !IsMboxFile(file))
            {
                continue;
            }

            string[] folderPath = [.. path, name];
            yield return ReadMboxFile(file, folderPath, options);
            var subfolders = file + SubfolderSuffix;
            if (Directory.Exists(subfolders))
            {
                foreach (var subfolder in ReadMboxDirectory(subfolders, folderPath, options))
                {
                    yield return subfolder;
                }
            }
        }
    }

    private static bool IsMboxFile(string path) => new FileInfo(path).Length == 0 || EmailFormatDetector.Detect(path) == EmailFileFormat.Mbox;

    private static SourceFolder ReadMboxFile(string path, string[] folderPath, MailboxConversionOptions options)
    {
        var readOptions = new MboxReadOptions { Format = options.MboxFormat, MessageOptions = options.MimeReadOptions ?? new MimeReadOptions() };
        return new SourceFolder(folderPath, ContainerClass: null, () => ReadMboxMessages(path, readOptions));
    }

    private static IEnumerable<Func<SourceMessage?>> ReadMboxMessages(string path, MboxReadOptions options)
    {
        foreach (var message in MboxReader.ReadMessages(path, options))
        {
            yield return () => new SourceMessage(Item: null, () => message.Content.ToArray(), GetMboxReadState(message.Content.Span), message.Sender, message.Date, options.MessageOptions, IsDeleted: message.ThunderbirdFlags?.HasFlag(ThunderbirdMessageFlags.Expunged) is true);
        }
    }

    private static Destination CreateDestination(string path, MailboxFormat format, MailboxConversionOptions options) => format switch
    {
        MailboxFormat.Pst => new PstDestination(path, options.PstWriterOptions),
        MailboxFormat.Maildir => new MaildirDestination(MaildirFolder.Create(path), options.MaildirFolderNameEncoding),
        MailboxFormat.Mbox => new MboxDestination(path, options.MboxFormat),
        MailboxFormat.Eml => new MessageFilesDestination(path, msg: false),
        MailboxFormat.Msg => new MessageFilesDestination(path, msg: true),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The format is not valid."),
    };

    /// <summary>Returns a name that is valid as a file name and as a level of a Maildir++ name.</summary>
    private static string GetFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) || c is '.' or '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? '_' : c).ToArray();
        var result = new string(chars);

        // The names of the devices of Windows (CON, NUL, COM1...) are not valid file names, even with an extension
        if (result.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or ['C', 'O', 'M', >= '1' and <= '9'] or ['L', 'P', 'T', >= '1' and <= '9'])
        {
            result = "_" + result;
        }

        return result.Length == 0 ? "_" : result;
    }

    /// <summary>Returns the start of a name that has at most a number of characters and of bytes in UTF-8, without cutting a character.</summary>
    private static string Truncate(string name, int maxLength, int maxSize)
    {
        var length = 0;
        var size = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            length += rune.Utf16SequenceLength;
            size += rune.Utf8SequenceLength;
            if (length > maxLength || size > maxSize)
            {
                return name[..(length - rune.Utf16SequenceLength)].TrimEnd();
            }
        }

        return name;
    }

    /// <summary>A message of a source: an item of an Outlook data file, or the bytes of a MIME message, with its read state when the source knows it, and whether it is a deleted message the source still has.</summary>
    private sealed record SourceMessage(MapiMessage? Item, Func<byte[]>? Content, bool? IsRead, string? Sender, DateTimeOffset? Date, MimeReadOptions MimeOptions, bool IsDeleted = false)
    {
        public MimeMessage GetMime() => Item is not null ? EmailMessage.FromMapi(Item).ToMime() : MimeMessage.Load(Content!(), MimeOptions);

        /// <summary>Returns the item as an Outlook item: a MIME message is read unless the source says it is unread.</summary>
        public MapiMessageBuilder GetMapiBuilder()
        {
            if (Item is not null)
            {
                return MapiMessageBuilder.FromMessage(Item);
            }

            var builder = EmailMessage.FromMime(GetMime()).ToMapiBuilder();
            builder.Flags = IsRead is false ? MapiMessageFlags.None : MapiMessageFlags.Read;
            return builder;
        }
    }

    /// <summary>A folder of a source: its path, its container class for a folder of an Outlook data file (<c>IPF.Contact</c>, <c>IPF.Appointment</c>...), and a function per message, which reads it, or returns <see langword="null"/> when there is no message.</summary>
    private sealed record SourceFolder(string[] Path, string? ContainerClass, Func<IEnumerable<Func<SourceMessage?>>> Messages);

    /// <summary>
    /// Names that are not used twice, ignoring case: the ones after the first get a suffix (<c>Hello</c>, <c>Hello_2</c>,
    /// <c>Hello_3</c>). The next suffix of each name is kept, so that many messages with the same subject take a linear time.
    /// </summary>
    private sealed class UniqueNames
    {
        private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _nextSuffixes = new(StringComparer.OrdinalIgnoreCase);

        public string Add(string name)
        {
            if (_used.Add(name))
            {
                return name;
            }

            var suffix = _nextSuffixes.GetValueOrDefault(name, 2);
            string result;
            do
            {
                result = name + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }
            while (!_used.Add(result));

            _nextSuffixes[name] = suffix;
            return result;
        }
    }

    /// <summary>
    /// The names of the folders of a destination, valid as file names: two folders whose names give the same file name, such as
    /// <c>Project.A</c> and <c>Project_A</c>, or that differ only in case, get different names (<c>Project_A</c> and <c>Project_A_2</c>).
    /// </summary>
    /// <param name="exists">Returns whether a folder exists in the destination, which was empty: the file system considers that its name is the one of another folder, such as the same name with decomposed characters on macOS.</param>
    private sealed class FolderNames(Func<string[], bool> exists)
    {
        private readonly Dictionary<string, string[]> _names = new(StringComparer.Ordinal);
        private readonly UniqueNames _uniqueNames = new();

        public string[] Get(string[] path)
        {
            if (path is [])
            {
                return [];
            }

            var key = string.Join('\0', path);
            if (_names.TryGetValue(key, out var names))
            {
                return names;
            }

            var parent = Get(path[..^1]);
            var prefix = string.Concat(parent.Select(name => name + "/"));
            var baseName = Truncate(GetFileName(path[^1]), int.MaxValue, MaxNameSize);
            do
            {
                names = [.. parent, _uniqueNames.Add(prefix + baseName)[prefix.Length..]];
            }
            while (exists(names));

            _names[key] = names;
            return names;
        }
    }

    private abstract class Destination : IDisposable
    {
        public abstract void EnsureFolder(string[] path, string? containerClass);

        public abstract void Add(string[] path, SourceMessage message);

        public virtual void Complete()
        {
        }

        public abstract void Dispose();
    }

    private sealed class PstDestination(string path, PstWriterOptions? options) : Destination
    {
        private const string MailContainerClass = "IPF.Note";

        private readonly PstWriter _writer = PstWriter.Create(path, options);
        private readonly Dictionary<string, PstWriterFolder> _folders = new(StringComparer.Ordinal);

        public override void EnsureFolder(string[] path, string? containerClass) => GetFolder(path, containerClass);

        public override void Add(string[] path, SourceMessage message) => GetFolder(path, containerClass: null).AddItem(message.GetMapiBuilder());

        public override void Complete() => _writer.Complete();

        public override void Dispose() => _writer.Dispose();

        /// <summary>Returns a folder, created with the container class of the source folder (a calendar stays a calendar), or as a folder of emails.</summary>
        private PstWriterFolder GetFolder(string[] path, string? containerClass)
        {
            var folder = _writer.RootFolder;
            var key = "";
            for (var i = 0; i < path.Length; i++)
            {
                key += "/" + path[i];
                if (!_folders.TryGetValue(key, out var child))
                {
                    child = folder.CreateFolder(path[i], i == path.Length - 1 && !string.IsNullOrEmpty(containerClass) ? containerClass : MailContainerClass);
                    _folders[key] = child;
                }

                folder = child;
            }

            return folder;
        }
    }

    private sealed class MaildirDestination(MaildirFolder root, MaildirFolderNameEncoding encoding) : Destination
    {
        /// <summary>The maximum size of the name of a directory, which has all the levels of the path of the folder, without its first dot and before its suffix.</summary>
        private const int MaxDirectoryNameSize = 240;

        /// <summary>The size that a level has at least: the last levels before it are removed to make room.</summary>
        private const int MinLevelSize = 32;

        private readonly Dictionary<string, MaildirFolder> _folders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private readonly UniqueNames _uniqueNames = new();

        public override void EnsureFolder(string[] path, string? containerClass) => GetFolder(path);

        public override void Add(string[] path, SourceMessage message)
        {
            // The bytes of a MIME message are copied as they are
            var flags = message.IsRead is true ? MaildirFlags.Seen : MaildirFlags.None;
            if (message.Content is { } content)
            {
                GetFolder(path).AddMessage(content(), flags);
            }
            else
            {
                GetFolder(path).AddMessage(message.GetMime(), flags);
            }
        }

        public override void Dispose()
        {
        }

        private MaildirFolder GetFolder(string[] path)
        {
            // Maildir++: the inbox is the root, and the levels of a subfolder are separated by dots
            if (path is [] || (path is [var single] && single.Equals(InboxName, StringComparison.OrdinalIgnoreCase)))
            {
                return root;
            }

            var name = GetName(path);
            if (!_folders.TryGetValue(name, out var folder))
            {
                folder = root.CreateFolder(name);
                _folders[name] = folder;
            }

            return folder;
        }

        /// <summary>Returns the name of the directory of a folder, without its first dot: the name of its parent, a dot, and its last level.</summary>
        private string GetName(string[] path)
        {
            var key = string.Join('\0', path);
            if (_names.TryGetValue(key, out var name))
            {
                return name;
            }

            var prefix = path.Length > 1 ? GetName(path[..^1]) + "." : "";
            while (Encoding.UTF8.GetByteCount(prefix) > MaxDirectoryNameSize - MinLevelSize)
            {
                prefix = prefix[..(prefix.LastIndexOf(".", prefix.Length - 2, StringComparison.Ordinal) + 1)];
            }

            var baseName = prefix + EncodeLevel(GetFileName(path[^1]), MaxDirectoryNameSize - Encoding.UTF8.GetByteCount(prefix));
            do
            {
                name = _uniqueNames.Add(baseName);
            }
            while (Directory.Exists(Path.Combine(root.FullPath, "." + name)));

            _names[key] = name;
            return name;
        }

        /// <summary>Encodes a level of a path, cut so that it has at most a number of bytes once encoded.</summary>
        private string EncodeLevel(string level, int maxSize)
        {
            level = Truncate(level, int.MaxValue, Math.Min(maxSize, MaxNameSize));
            if (encoding != MaildirFolderNameEncoding.ModifiedUtf7)
            {
                return level;
            }

            var encoded = MaildirFolder.EncodeFolderName(level);
            for (var size = Encoding.UTF8.GetByteCount(level) - 1; encoded.Length > maxSize; size--)
            {
                encoded = MaildirFolder.EncodeFolderName(Truncate(level, int.MaxValue, size));
            }

            return encoded;
        }
    }

    /// <summary>A directory per folder, and a file per message (<c>.eml</c>) or per item (<c>.msg</c>), named after its subject.</summary>
    private sealed class MessageFilesDestination : Destination
    {
        private const int MaxNameLength = 100;

        private readonly string _directory;
        private readonly bool _msg;
        private readonly FolderNames _names;
        private readonly Dictionary<string, UniqueNames> _usedNames = new(StringComparer.Ordinal);

        public MessageFilesDestination(string directory, bool msg)
        {
            _directory = directory;
            _msg = msg;
            _names = new FolderNames(names => Directory.Exists(Path.Combine([directory, .. names])));
            Directory.CreateDirectory(directory);
        }

        public override void EnsureFolder(string[] path, string? containerClass) => GetFolder(path);

        public override void Add(string[] path, SourceMessage message)
        {
            var folder = GetFolder(path);
            if (_msg)
            {
                var builder = message.GetMapiBuilder();
                WriteFile(folder, builder.Subject, ".msg", MsgFile.ToByteArray(builder));
            }
            else if (message.Content is { } content)
            {
                // The bytes of a MIME message are copied as they are
                var bytes = content();
                WriteFile(folder, MimeMessage.Load(bytes, message.MimeOptions).Subject, ".eml", bytes);
            }
            else
            {
                using var stream = new MemoryStream();
                message.GetMime().WriteTo(stream);
                WriteFile(folder, message.Item?.Subject, ".eml", stream.ToArray());
            }
        }

        public override void Dispose()
        {
        }

        private void WriteFile(string folder, string? subject, string extension, byte[] content)
        {
            var baseName = string.IsNullOrWhiteSpace(subject) ? "Message" : Truncate(GetFileName(subject), MaxNameLength, MaxNameSize);
            using var file = CreateFile(folder, baseName, extension);
            file.Write(content);
        }

        private FileStream CreateFile(string folder, string baseName, string extension)
        {
            while (true)
            {
                var path = Path.Combine(folder, _usedNames[folder].Add(baseName) + extension);
                try
                {
                    return new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // The file system considers that the name is the one of another message, such as the same name with decomposed
                    // characters, or with ss instead of ß, on macOS: try the next name
                }
            }
        }

        private string GetFolder(string[] path)
        {
            if (path is [])
            {
                path = [InboxName];
            }

            var folder = Path.Combine([_directory, .. _names.Get(path)]);
            if (!_usedNames.ContainsKey(folder))
            {
                Directory.CreateDirectory(folder);
                _usedNames[folder] = new UniqueNames();
            }

            return folder;
        }
    }

    private sealed class MboxDestination(string directory, MboxFormat format) : Destination
    {
        private readonly Dictionary<string, MboxWriter> _writers = new(StringComparer.Ordinal);
        private readonly FolderNames _names = new(names => Path.Combine([directory, .. names[..^1].Select(name => name + SubfolderSuffix), names[^1]]) is var path && (File.Exists(path) || Directory.Exists(path + SubfolderSuffix)));

        public override void EnsureFolder(string[] path, string? containerClass) => GetWriter(path);

        public override void Add(string[] path, SourceMessage message)
        {
            var mime = message.GetMime();
            var addStatus = message.IsRead is true && mime.Headers.Find("Status") is null;
            if (message.Content is not { } content)
            {
                if (addStatus)
                {
                    // The read state of mail clients that read mbox files (mutt, Thunderbird)
                    mime.Headers.Set("Status", MimeHeader.CreateRaw("Status", "RO"));
                }

                GetWriter(path).Write(mime, message.Sender, message.Date);
                return;
            }

            // The bytes of a MIME message are copied as they are, with the read state before its first header
            var bytes = content();
            if (addStatus)
            {
                if (bytes.AsSpan().StartsWith(MimeParser.ByteOrderMark))
                {
                    bytes = bytes[MimeParser.ByteOrderMark.Length..];
                }

                var newLine = bytes.AsSpan().IndexOf((byte)'\n');
                var lineBreak = newLine > 0 && bytes[newLine - 1] == '\r' ? "\r\n"u8 : "\n"u8;
                bytes = [.. "Status: RO"u8, .. lineBreak, .. bytes];
            }

            var sender = message.Sender ?? (mime.From.Count > 0 ? mime.From[0].Address : null);
            GetWriter(path).Write(bytes, sender, message.Date ?? mime.Date ?? DateTimeOffset.UtcNow);
        }

        public override void Dispose()
        {
            foreach (var writer in _writers.Values)
            {
                writer.Dispose();
            }
        }

        private MboxWriter GetWriter(string[] path)
        {
            // Thunderbird: a file per folder, and the subfolders of a folder in the directory "<name>.sbd"
            if (path is [])
            {
                path = [InboxName];
            }

            var names = _names.Get(path);
            var key = string.Join('/', names);
            if (!_writers.TryGetValue(key, out var writer))
            {
                var parent = directory;
                for (var i = 0; i < names.Length - 1; i++)
                {
                    parent = Path.Combine(parent, names[i] + SubfolderSuffix);
                }

                Directory.CreateDirectory(parent);
                writer = MboxWriter.Create(Path.Combine(parent, names[^1]), format);
                _writers[key] = writer;

                // A parent folder is a file too
                if (names.Length > 1)
                {
                    GetWriter(path[..^1]);
                }
            }

            return writer;
        }
    }
}
