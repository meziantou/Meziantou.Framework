using System.Globalization;
using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Storage;

/// <summary>A Maildir folder: a directory with the subdirectories <c>tmp</c>, <c>new</c> and <c>cur</c>, and a file per message. The subfolders follow the Maildir++ convention: directories whose names start with a dot.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../../tests/Meziantou.Framework.Email.Tests/MboxTests.cs" ref:region="MaildirFolder_Usage" ref:dedent="true">
/// var folder = MaildirFolder.Create(path);
/// var message = new MimeMessage { Subject = "Hello" };
/// var body = new MimePart();
/// body.SetText("Hello from a Maildir folder.");
/// message.Body = body;
///
/// // A message without flags goes in "new", a message with flags in "cur" with the flags in its name
/// var added = folder.AddMessage(message);
/// Assert.True(added.IsNew);
/// var read = folder.SetFlags(added, MaildirFlags.Seen | MaildirFlags.Replied);
/// Assert.EndsWith("2,RS", read.FullPath, StringComparison.Ordinal);
///
/// var sent = folder.CreateFolder("Sent");
/// sent.AddMessage(message, MaildirFlags.Seen);
/// Assert.Equal(["Sent"], folder.EnumerateFolders().Select(subfolder =&gt; subfolder.Name));
/// Assert.Equal("Hello", folder.EnumerateMessages().Single().Load().Subject);
/// </code>
/// </example>
public sealed class MaildirFolder
{
    private static long s_counter;

    // The directory of the mailbox, whose links are followed inside it only: the folder that was opened or created. Null when all the links are followed.
    private readonly string? _mailboxPath;

    private MaildirFolder(string path, string? mailboxPath)
    {
        FullPath = path;
        _mailboxPath = mailboxPath;
    }

    /// <summary>Gets the path of the directory of the folder.</summary>
    public string FullPath { get; }

    /// <summary>Gets the character between the unique name of a message and its information when the folder writes a file name: <c>:</c>, or <c>!</c> on Windows, where a file name cannot contain <c>:</c>. The reader accepts <c>:</c>, <c>!</c> and <c>;</c>.</summary>
    public static char InfoSeparator => OperatingSystem.IsWindows() ? '!' : ':';

    /// <summary>Decodes the name of a subfolder from modified UTF-7 ([RFC 3501] 5.1.3), the encoding of the names in most mail servers: <c>&amp;AMk-t&amp;AOk-</c> is <c>Été</c>.</summary>
    /// <param name="name">The name of a subfolder, as <see cref="EnumerateFolders"/> returns it.</param>
    /// <returns>The text of the name, or <paramref name="name"/> when it is not in modified UTF-7, such as a name in UTF-8.</returns>
    public static string DecodeFolderName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ModifiedUtf7.TryDecode(name, out var text) ? text : name;
    }

    /// <summary>Encodes the name of a subfolder in modified UTF-7 ([RFC 3501] 5.1.3), the encoding of the names in most mail servers: <c>Été</c> is <c>&amp;AMk-t&amp;AOk-</c>.</summary>
    /// <param name="text">The text of the name.</param>
    /// <returns>The name, to use with <see cref="CreateFolder"/>. The dots, which separate the levels, and the other printable ASCII characters are kept as they are.</returns>
    public static string EncodeFolderName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ModifiedUtf7.Encode(text);
    }

    /// <summary>Opens a folder.</summary>
    /// <param name="path">The path of the directory.</param>
    /// <returns>The folder.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist, or has no <c>cur</c> or <c>new</c> subdirectory.</exception>
    /// <remarks>The messages and the subfolders that are symbolic links to something outside the directory are not enumerated. Use <see cref="Open(string, bool)"/> to enumerate them.</remarks>
    public static MaildirFolder Open(string path) => Open(path, followExternalLinks: false);

    /// <summary>Opens a folder.</summary>
    /// <param name="path">The path of the directory.</param>
    /// <param name="followExternalLinks"><see langword="true"/> to also enumerate the messages and the subfolders that are symbolic links to something outside the directory, such as the results of a search tool that links to the messages of other folders.</param>
    /// <returns>The folder.</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist, or has no <c>cur</c> or <c>new</c> subdirectory.</exception>
    public static MaildirFolder Open(string path, bool followExternalLinks)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Directory.Exists(Path.Combine(path, "cur")) || !Directory.Exists(Path.Combine(path, "new")))
        {
            throw new DirectoryNotFoundException($"The directory '{path}' is not a Maildir folder: it has no 'cur' and 'new' subdirectories.");
        }

        path = Path.GetFullPath(path);
        return new MaildirFolder(path, followExternalLinks ? null : path);
    }

    /// <summary>Creates a folder, or opens it when it exists.</summary>
    /// <param name="path">The path of the directory.</param>
    /// <returns>The folder.</returns>
    public static MaildirFolder Create(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        path = Path.GetFullPath(path);
        CreateDirectories(path);
        return new MaildirFolder(path, path);
    }

    private static void CreateDirectories(string path)
    {
        foreach (var name in new[] { "tmp", "new", "cur" })
        {
            Directory.CreateDirectory(Path.Combine(path, name));
        }
    }

    /// <summary>Returns the subfolders (Maildir++): the subdirectories whose names start with a dot, such as <c>.Sent</c> or <c>.Archive.2026</c>. The links to a directory outside the folder that was opened are skipped, unless it was opened with <see cref="Open(string, bool)"/> to follow them.</summary>
    /// <returns>The names of the subfolders, without their first dot, and their folders. The names are the ones of the directories: see <see cref="DecodeFolderName"/>.</returns>
    public IEnumerable<(string Name, MaildirFolder Folder)> EnumerateFolders()
    {
        var mailbox = GetMailboxTarget();
        foreach (var directory in Directory.EnumerateDirectories(FullPath, ".*").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (name.Length > 1 && Directory.Exists(Path.Combine(directory, "cur")) && (mailbox is null || IsInside(directory, mailbox)))
            {
                yield return (name[1..], new MaildirFolder(directory, _mailboxPath));
            }
        }
    }

    /// <summary>Creates a subfolder (Maildir++), or opens it when it exists.</summary>
    /// <param name="name">The name of the subfolder, such as <c>Sent</c>; the levels are separated by dots (<c>Archive.2026</c>). It is the name of the directory: use <see cref="EncodeFolderName"/> for a name that is not ASCII, as mail servers do.</param>
    /// <returns>The subfolder.</returns>
    public MaildirFolder CreateFolder(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.IndexOfAny(['/', '\\']) >= 0 || name[0] == '.')
        {
            throw new ArgumentException("The name of a subfolder cannot contain '/' or '\\', or start with a dot.", nameof(name));
        }

        var path = Path.Combine(FullPath, "." + name);
        CreateDirectories(path);
        return new MaildirFolder(path, _mailboxPath);
    }

    /// <summary>Returns the messages of the <c>new</c> and <c>cur</c> directories. The files whose names start with a dot are skipped, and so are the links to a file outside the folder that was opened, unless it was opened with <see cref="Open(string, bool)"/> to follow them.</summary>
    /// <returns>The messages.</returns>
    public IEnumerable<MaildirMessage> EnumerateMessages()
    {
        var mailbox = GetMailboxTarget();
        foreach (var (name, isNew) in new[] { ("new", true), ("cur", false) })
        {
            var directory = Path.Combine(FullPath, name);
            if (mailbox is not null && !IsInside(directory, mailbox))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
            {
                // The directory is inside the mailbox: only a file that is a link can be outside it
                if (Path.GetFileName(file) is not ['.', ..] && (mailbox is null || !new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint) || IsInside(file, mailbox)))
                {
                    yield return new MaildirMessage(this, file, isNew);
                }
            }
        }
    }

    /// <summary>Adds a message: writes it in <c>tmp</c>, then moves it to <c>new</c>, or to <c>cur</c> when it has flags.</summary>
    /// <param name="message">The message.</param>
    /// <param name="flags">The flags of the message.</param>
    /// <returns>The message added.</returns>
    public MaildirMessage AddMessage(MimeMessage message, MaildirFlags flags = MaildirFlags.None)
    {
        ArgumentNullException.ThrowIfNull(message);
        return AddMessage(message.ToByteArray(), flags);
    }

    /// <summary>Adds the bytes of a message: writes them in <c>tmp</c>, then moves the file to <c>new</c>, or to <c>cur</c> when the message has flags.</summary>
    /// <param name="content">The bytes of the message.</param>
    /// <param name="flags">The flags of the message.</param>
    /// <returns>The message added.</returns>
    public MaildirMessage AddMessage(ReadOnlySpan<byte> content, MaildirFlags flags = MaildirFlags.None)
    {
        var key = CreateKey();
        var temporary = Path.Combine(FullPath, "tmp", key);
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write(content);
        }

        var isNew = flags == MaildirFlags.None;
        var destination = isNew ? Path.Combine(FullPath, "new", key) : Path.Combine(FullPath, "cur", key + InfoSeparator + "2," + FormatFlags(flags));
        File.Move(temporary, destination);
        return new MaildirMessage(this, destination, isNew);
    }

    /// <summary>Sets the flags of a message: moves its file to <c>cur</c>, with the flags in its name. The letters that <see cref="MaildirFlags"/> does not have, such as the keywords (<c>a</c> to <c>z</c>) of Dovecot, are kept.</summary>
    /// <param name="message">The message.</param>
    /// <param name="flags">The flags.</param>
    /// <returns>The message, with its new path.</returns>
    public MaildirMessage SetFlags(MaildirMessage message, MaildirFlags flags)
    {
        CheckFolder(message);
        var destination = Path.Combine(FullPath, "cur", message.Key + InfoSeparator + FormatInfo(message.Info, flags));
        if (!string.Equals(destination, message.FullPath, StringComparison.Ordinal))
        {
            File.Move(message.FullPath, destination);
        }

        return new MaildirMessage(this, destination, isNew: false);
    }

    /// <summary>Deletes the file of a message.</summary>
    /// <param name="message">The message.</param>
    public void Delete(MaildirMessage message)
    {
        CheckFolder(message);
        File.Delete(message.FullPath);
    }

    private string? GetMailboxTarget() => _mailboxPath is null ? null : ResolveLinks(_mailboxPath) ?? _mailboxPath;

    /// <summary>Returns whether a path is in a directory once its links are followed.</summary>
    /// <param name="path">The path.</param>
    /// <param name="directory">The path of the directory, without links.</param>
    private static bool IsInside(string path, string directory)
    {
        // As the file systems of Windows and macOS usually do, the case is ignored there
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var target = ResolveLinks(path);
        return target is not null && target.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>Returns a full path with the links of its directories and of its last segment followed, or <see langword="null"/> when they cannot be: a cycle, or a link that cannot be read.</summary>
    private static string? ResolveLinks(string path)
    {
        // The limit of Linux
        const int MaxLinks = 40;

        var root = Path.GetPathRoot(path)!;
        var current = root;
        var segments = new Stack<string>(Split(path[root.Length..]));
        var linkCount = 0;
        while (segments.TryPop(out var segment))
        {
            if (segment is ".")
            {
                continue;
            }

            if (segment is "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, segment);
            string? target;
            try
            {
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                target = info.LinkTarget;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            if (target is null)
            {
                current = next;
                continue;
            }

            if (++linkCount > MaxLinks)
            {
                return null;
            }

            // The target can have other links, and ".." segments that apply to the target of the links before them
            if (Path.IsPathRooted(target))
            {
                target = OperatingSystem.IsWindows() ? Path.GetFullPath(target, current) : target;
                current = Path.GetPathRoot(target)!;
                target = target[current.Length..];
            }

            foreach (var targetSegment in Split(target))
            {
                segments.Push(targetSegment);
            }
        }

        return current;

        static IEnumerable<string> Split(string path) => path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse();
    }

    private void CheckFolder(MaildirMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!string.Equals(message.Folder.FullPath, FullPath, StringComparison.Ordinal))
        {
            throw new ArgumentException("The message is not a message of this folder.", nameof(message));
        }
    }

    /// <summary>Returns the position of the separator of the information in the name of a file, or -1.</summary>
    internal static int FindInfo(string name)
    {
        var index = name.LastIndexOfAny([':', '!', ';']);
        if (index < 0)
        {
            return -1;
        }

        var info = name.AsSpan(index + 1);
        return info.StartsWith("2,", StringComparison.Ordinal) || info.StartsWith("1,", StringComparison.Ordinal) ? index : -1;
    }

    internal static MaildirFlags ParseFlags(ReadOnlySpan<char> value)
    {
        var flags = MaildirFlags.None;
        foreach (var c in value)
        {
            flags |= c switch
            {
                'D' => MaildirFlags.Draft,
                'F' => MaildirFlags.Flagged,
                'P' => MaildirFlags.Passed,
                'R' => MaildirFlags.Replied,
                'S' => MaildirFlags.Seen,
                'T' => MaildirFlags.Trashed,
                _ => MaildirFlags.None,
            };
        }

        return flags;
    }

    /// <summary>Returns the letters of the flags, in ASCII order as the specification requires.</summary>
    internal static string FormatFlags(MaildirFlags flags)
    {
        var builder = new StringBuilder(6);
        if (flags.HasFlag(MaildirFlags.Draft))
        {
            builder.Append('D');
        }

        if (flags.HasFlag(MaildirFlags.Flagged))
        {
            builder.Append('F');
        }

        if (flags.HasFlag(MaildirFlags.Passed))
        {
            builder.Append('P');
        }

        if (flags.HasFlag(MaildirFlags.Replied))
        {
            builder.Append('R');
        }

        if (flags.HasFlag(MaildirFlags.Seen))
        {
            builder.Append('S');
        }

        if (flags.HasFlag(MaildirFlags.Trashed))
        {
            builder.Append('T');
        }

        return builder.ToString();
    }

    /// <summary>Returns the information of the name of a file with new flags: the letters of the previous one that are not flags the library knows are kept, in ASCII order as the specification requires.</summary>
    internal static string FormatInfo(string? previous, MaildirFlags flags)
    {
        IEnumerable<char> letters = FormatFlags(flags);
        if (previous is not null && previous.StartsWith("2,", StringComparison.Ordinal))
        {
            letters = letters.Concat(previous.Skip(2).Where(c => char.IsAsciiLetter(c) && ParseFlags([c]) == MaildirFlags.None)).Distinct().Order();
        }

        return "2," + string.Concat(letters);
    }

    /// <summary>Returns a unique name: the time, the microseconds (6 digits, so that the names sort in the order of the messages), the process and a counter, then the host (<c>1767254400.M012345P4242Q1.host</c>).</summary>
    private static string CreateKey()
    {
        var now = DateTimeOffset.UtcNow;
        var host = new StringBuilder();
        foreach (var c in Environment.MachineName)
        {
            // '/' and ':' cannot appear in the host part ("\057" and "\072" in the specification)
            host.Append(c switch { '/' => "\\057", ':' => "\\072", '!' or ';' or '\\' => "_", _ => c.ToString() });
        }

        var micro = (now.Ticks / 10) % 1_000_000;
        return string.Create(CultureInfo.InvariantCulture, $"{now.ToUnixTimeSeconds()}.M{micro:D6}P{Environment.ProcessId}Q{Interlocked.Increment(ref s_counter)}.{host}");
    }
}
