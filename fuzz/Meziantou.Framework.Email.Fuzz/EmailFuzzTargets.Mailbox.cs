using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The mbox reader reads any input or throws an <see cref="EmailException"/>; the messages it reads, written in an mboxrd file
/// and read back, have the same bytes (with LF line breaks). Any messages written in an mbox file of any variant read back as the
/// same number of messages, with the same lines. The .emlx reader reads any input or throws a
/// <see cref="EmailException"/>, and a message it writes reads back with the same parts. The Mork reader reads any database that starts with its
/// header, and a database written and read back has the same tables and rows.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string MailboxSeedPrefix = "TestData/Mailbox/";

    private static readonly MimeReadOptions MailboxMimeOptions = new() { MaxDepth = 16, MaxParts = 256, MaxSize = 1024 * 1024 };

    private static readonly string[] MailboxTokens =
    [
        "Content-Type: ", "multipart/mixed; boundary=b", "message/rfc822", "Content-Transfer-Encoding: ", "binary", "--b\r\n", "\r",
        "From ", ">From ", ">>From ", "\nFrom a@b Mon Jan  1 00:00:00 2024\n", "Content-Length: ", "\n\n", "\r\n",
        "<?xml version=\"1.0\"?>", "<plist version=\"1.0\">", "<dict>", "</dict>", "<key>flags</key>", "<integer>", "</integer>", "<string>", "<array>", "<true/>", "<data>", "<date>",
        "// <!-- <mdb:mork:z v=\"1.4\"/> -->\n", "< <(a=c)>", "(80=", "(^80=", "(^80^81)", "[1:^80", "{1:^80 {(k^81:c)(s=9)}", "@$${1{@", "@$$}1}@", "@$$}~~}@", "$C3$A9", "\\)", "\\\n",
    ];

    private static readonly string[] MaildirNameTokens = ["2,", "1,", "2,FS", "&", "&-", "-", "&AMk-", "&ZeVnLIqe-", ",", "\u00C9", "\u65E5", "."];

    private static IEnumerable<(string Name, byte[] Data)> GetMailboxMboxSeeds() =>
    [
        .. GetMailboxSeeds(".mbox", prefix: true),
        FuzzSeed.FromText("byte-order-mark", [0], "\uFEFFFrom alice@example.com Thu Jan  1 00:00:00 2026\nSubject: One\n\nBody\n\nFrom - Thu Jan  1 00:00:00 2026\nX-Mozilla-Status: 0009\nX-Mozilla-Status2: 10000000\nSubject: Two\n\nBody\n"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetMailboxEmlxSeeds()
    {
        foreach (var seed in GetMailboxSeeds(".emlx", prefix: false))
        {
            yield return seed;
        }

        const string BinaryPart = "Content-Transfer-Encoding: binary\r\n\r\na\r\nb\rc\nd\0\r\n";
        foreach (var (name, message) in new[]
        {
            ("binary", BinaryPart),
            ("binary-in-multipart", $"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n\r\nText\r\n--b\r\n{BinaryPart}\r\n--b--\r\n"),
            ("binary-in-message", $"Content-Type: message/rfc822\r\n\r\n{BinaryPart}"),
            ("lines", "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Transfer-Encoding: 8bit\r\n\r\na\r\nb\r\n--b\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\na=\r\nb=0D=0A\r\n--b--\r\n"),
        })
        {
            yield return FuzzSeed.FromText(name, $"{message.Length}\n{message}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMailboxMsfSeeds() =>
    [
        .. GetMailboxSeeds(".msf", prefix: false),
        FuzzSeed.FromText("repeated-values", "// <!-- <mdb:mork:z v=\"1.4\"/> -->\n< <(a=c)> (80=scope)(81=column)>\n<(80=a value of more than thirty characters \\) $C3$A9)>\n{1:^80 {(k=kind)} [1:^80(^81^80)] [2:^80(^81^80)(b=short)] }\n[3:^80(^81^80)(80=a value that only one cell of the rows has)]"),
    ];

    [FuzzTarget("mbox-read")]
    [FuzzSeedSource(nameof(GetMailboxMboxSeeds))]
    [FuzzDictionary(nameof(MailboxTokens))]
    internal static void MboxRead(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var format = FuzzReader.Pick(Enum.GetValues<MboxFormat>(), data[0]);
        var options = new MboxReadOptions { Format = format, MessageOptions = MailboxMimeOptions };
        List<MboxMessage> messages;
        try
        {
            messages = [.. MboxReader.ReadMessages(new MemoryStream(data[1..].ToArray()), options)];
            foreach (var message in messages)
            {
                FuzzAssert.True(message.Offset >= 0 && message.Offset < data.Length, "The offset of a message is outside the file");
                _ = message.Message.Subject;
                _ = message.ThunderbirdFlags;
            }
        }
        catch (EmailException)
        {
            return;
        }

        // The messages written in an mboxrd file read back with the same bytes, with LF line breaks
        using var stream = new MemoryStream();
        using (var writer = new MboxWriter(stream, MboxFormat.Mboxrd, leaveOpen: true))
        {
            foreach (var message in messages)
            {
                writer.Write(message.Content.Span, message.Sender, message.Date ?? DateTimeOffset.UnixEpoch);
            }
        }

        stream.Position = 0;
        var copies = MboxReader.ReadMessages(stream, new MboxReadOptions { MessageOptions = new MimeReadOptions() }).ToList();
        FuzzAssert.Equal(messages.Count, copies.Count, "The mbox file written has a different number of messages");
        for (var i = 0; i < messages.Count; i++)
        {
            FuzzAssert.True(copies[i].Content.Span.SequenceEqual(NormalizeMboxLines(messages[i].Content.Span)), "A message written in an mbox file reads back differently");
        }
    }

    /// <summary>
    /// The first byte is the format, and the others the messages, separated by a byte 0xFF. Each one reads back with the same lines,
    /// apart from the <c>Content-Length</c> header, the escapes of the lines that start with <c>From </c>, and the last blank lines.
    /// </summary>
    [FuzzTarget("mbox-write")]
    [FuzzSeedSource(nameof(GetMboxWriteSeeds))]
    [FuzzDictionary(nameof(MailboxTokens))]
    internal static void MboxWrite(ReadOnlySpan<byte> data)
    {
        var format = FuzzReader.Pick(Enum.GetValues<MboxFormat>(), FuzzReader.ReadByte(ref data));
        var contents = new List<byte[]>();
        while (!data.IsEmpty && contents.Count < 16)
        {
            contents.Add(FuzzReader.ReadUntil(ref data, 0xFF).ToArray());
        }

        using var stream = new MemoryStream();
        using (var writer = new MboxWriter(stream, format, leaveOpen: true))
        {
            foreach (var content in contents)
            {
                writer.Write(content, "user@example.com", DateTimeOffset.UnixEpoch);
            }
        }

        stream.Position = 0;
        var messages = MboxReader.ReadMessages(stream, new MboxReadOptions { Format = format }).ToList();
        FuzzAssert.Equal(contents.Count, messages.Count, $"The {format} file written has a different number of messages");
        for (var i = 0; i < contents.Count; i++)
        {
            FuzzAssert.Equal(GetMboxLines(contents[i]), GetMboxLines(messages[i].Content.Span), $"A message written in an {format} file reads back differently");
        }

        static string GetMboxLines(ReadOnlySpan<byte> content)
        {
            var lines = Encoding.Latin1.GetString(content).Split('\n').Select(line => line.TrimEnd('\r')).Select(line => line.TrimStart('>').StartsWith("From ", StringComparison.Ordinal) ? line.TrimStart('>') : line).ToList();

            // The writer replaces the header, with its continuation lines
            var headers = lines.FindIndex(line => line.Length == 0);
            for (var i = (headers < 0 ? lines.Count : headers) - 1; i >= 0; i--)
            {
                if (lines[i].Split(':') is [var name, _, ..] && name.Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    lines.RemoveAt(i);
                    while (i < lines.Count && lines[i] is [' ' or '\t', ..])
                    {
                        lines.RemoveAt(i);
                    }
                }
            }

            return string.Join('\n', lines).TrimEnd('\n');
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMboxWriteSeeds()
    {
        string[] contents =
        [
            "Subject: a\r\n\r\nbody\r\nFrom b\r\n>From c\r\n",
            "Subject: a\r\n\r\r\nX: y\r\n\r\nbody\r\nFrom b\r\n",
            "Subject: a\nFrom b\nX: y\n\nbody\n",
            "From b\nSubject: a\n\nbody",
            "Subject: a\nContent-Length: 1\n b\n\nbody\nFrom b\n",
            "Subject: a\n\u00A0Content-Length: 1\n\nbody\nFrom b\n",
        ];
        for (var i = 0; i < contents.Length; i++)
        {
            foreach (var format in Enum.GetValues<MboxFormat>())
            {
                yield return ($"{format}-{i}", [(byte)format, .. Encoding.Latin1.GetBytes(contents[i]), 0xFF, .. "Subject: b\n\nbody\n"u8]);
            }
        }
    }

    /// <summary>
    /// The names of a Maildir folder: new flags keep the letters the library does not know, and the name of a folder is encoded
    /// and decoded without loss. The first byte is the flags, and the others the information of a file and the name of a folder.
    /// </summary>
    [FuzzTarget("maildir-names")]
    [FuzzSeedSource(nameof(GetMaildirNameSeeds))]
    [FuzzDictionary(nameof(MaildirNameTokens))]
    internal static void MaildirNames(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        const string FlagLetters = "DFPRST";
        var text = FuzzText.Decode(data[1..]);
        var flags = (MaildirFlags)(data[0] % 64);
        var info = MaildirFolder.FormatInfo(text, flags);
        FuzzAssert.True(info.StartsWith("2,", StringComparison.Ordinal), "The information of a file has no version");
        FuzzAssert.Equal(flags, MaildirFolder.ParseFlags(info.AsSpan(2)), "The flags of a file differ");
        FuzzAssert.Equal(string.Concat(info.Skip(2).Distinct().Order()), info[2..], "The letters of a file are not sorted, or one is repeated");
        IEnumerable<char> expected = text.StartsWith("2,", StringComparison.Ordinal) ? text[2..].Where(char.IsAsciiLetter).Except(FlagLetters).Order() : [];
        FuzzAssert.Equal(string.Concat(expected), string.Concat(info.Skip(2).Except(FlagLetters)), "The other letters of a file differ");
        FuzzAssert.Equal(info, MaildirFolder.FormatInfo(info, flags), "The same flags change the information of a file");

        var name = MaildirFolder.EncodeFolderName(text);
        FuzzAssert.True(name.All(c => c is >= ' ' and <= '~'), "The name of a folder is not printable ASCII");
        FuzzAssert.Equal(text, MaildirFolder.DecodeFolderName(name), "The name of a folder does not round trip");
        var decoded = MaildirFolder.DecodeFolderName(text);
        FuzzAssert.True(decoded == text || MaildirFolder.EncodeFolderName(decoded) == text, "The decoded name of a folder has another encoding");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMaildirNameSeeds()
    {
        yield return FuzzSeed.FromText("keywords", [16], "2,FSab");
        yield return FuzzSeed.FromText("experimental", [1], "1,experimental");
        yield return FuzzSeed.FromText("accents", [0], "\u00C9t\u00E9.R&D");
        yield return FuzzSeed.FromText("encoded", [0], "~peter/mail/&U,BTFw-/&ZeVnLIqe-");
        yield return FuzzSeed.FromText("invalid", [0], "&AMk&-&AGE-&A-");
        yield return FuzzSeed.FromText("emoji", [63], "a\U0001F600b");
    }

    [FuzzTarget("emlx-read")]
    [FuzzSeedSource(nameof(GetMailboxEmlxSeeds))]
    [FuzzDictionary(nameof(MailboxTokens))]
    internal static void EmlxRead(ReadOnlySpan<byte> data)
    {
        EmlxMessage message;
        try
        {
            message = EmlxFile.Load(data.ToArray(), MailboxMimeOptions);
            _ = message.Flags;
            _ = message.DateReceived;
            _ = message.AttachmentCount;
        }
        catch (EmailException)
        {
            return;
        }

        var written = message.Message.ToByteArray();
        using var stream = new MemoryStream();
        EmlxFile.Save(message.Message, stream, message.Flags);
        var copy = EmlxFile.Load(stream.ToArray(), MailboxMimeOptions);
        FuzzAssert.Equal(message.Flags, copy.Flags, "The flags of a message written in an .emlx file read back differently");
        FuzzAssert.Equal(message.Message.Subject, copy.Message.Subject, "The subject of a message written in an .emlx file reads back differently");

        // The lines end with LF, except in a message with a binary part, which is written as it is. A CR before a CRLF becomes a
        // part of the line break: a line that has only a CR would then be the empty line that ends the headers.
        var parts = GetEmlxParts(message.Message.Body).ToList();
        var hasBinaryPart = parts.Exists(part => part.ContentTransferEncoding is "binary");
        if (hasBinaryPart || written.AsSpan().IndexOf("\r\r\n"u8) < 0)
        {
            var copies = GetEmlxParts(copy.Message.Body).ToList();
            FuzzAssert.Equal(parts.Count, copies.Count, "A message written in an .emlx file has a different number of parts");
            for (var i = 0; i < parts.Count; i++)
            {
                FuzzAssert.Equal(GetContent(parts[i]), GetContent(copies[i]), "The content of a part written in an .emlx file reads back differently");
            }
        }

        // An encoded CR can precede a line break
        string GetContent(MimePart part)
        {
            var content = Encoding.Latin1.GetString(part.GetContent());
            return hasBinaryPart ? content : string.Join('\n', content.Split('\n').Select(line => line.TrimEnd('\r')));
        }
    }

    private static IEnumerable<MimePart> GetEmlxParts(MimeEntity entity) => entity switch
    {
        MimePart part => [part],
        MimeMultipart multipart => multipart.Parts.SelectMany(GetEmlxParts),
        MimeMessagePart messagePart => GetEmlxParts(messagePart.Message.Body),
        _ => [],
    };

    [FuzzTarget("mork-read")]
    [FuzzSeedSource(nameof(GetMailboxMsfSeeds))]
    [FuzzDictionary(nameof(MailboxTokens))]
    internal static void MorkRead(ReadOnlySpan<byte> data)
    {
        MorkDocument document;
        try
        {
            document = MorkDocument.Load(data);
        }
        catch (EmailException)
        {
            return;
        }

        _ = ThunderbirdSummary.ReadMessages(document).Count();

        using var stream = new MemoryStream();
        document.Save(stream);
        var copy = MorkDocument.Load(stream.ToArray());
        FuzzAssert.Equal(DescribeMork(document), DescribeMork(copy), "A Mork database written and read back differs");
    }

    private static string DescribeMork(MorkDocument document)
    {
        var builder = new StringBuilder();
        foreach (var table in document.Tables)
        {
            builder.Append("table ").Append(table.Id).Append(':').Append(table.Scope).Append(' ').Append(table.Kind).Append('\n');
            foreach (var row in table.Rows)
            {
                builder.Append("  ").Append(row.Id).Append(':').Append(row.Scope).Append('\n');
            }
        }

        // The writer writes the rows of the tables first: the order of the rows of the database can change
        foreach (var row in document.Rows.OrderBy(row => row.Scope, StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal))
        {
            builder.Append(row.Id).Append(':').Append(row.Scope);
            foreach (var (column, value) in row.Cells.OrderBy(cell => cell.Key, StringComparer.Ordinal))
            {
                builder.Append(' ').Append(column).Append('=').Append(value);
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Returns the bytes of a message as the mbox writer writes them: each line ends with LF.</summary>
    private static byte[] NormalizeMboxLines(ReadOnlySpan<byte> content)
    {
        using var result = new MemoryStream();
        var position = 0;
        while (position < content.Length)
        {
            var end = content[position..].IndexOf((byte)'\n');
            var line = end < 0 ? content[position..] : content.Slice(position, end);
            if (line is [.., (byte)'\r'])
            {
                line = line[..^1];
            }

            result.Write(line);
            result.WriteByte((byte)'\n');
            position = end < 0 ? content.Length : position + end + 1;
        }

        return result.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMailboxSeeds(string extension, bool prefix)
    {
        var assembly = typeof(EmailFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(MailboxSeedPrefix, StringComparison.Ordinal) && name.EndsWith(extension, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            if (prefix)
            {
                // The format of mbox-read, from the name of the file
                var format = Enum.GetValues<MboxFormat>().LastOrDefault(value => name.Contains(value.ToString().ToLowerInvariant(), StringComparison.Ordinal));
                memory.WriteByte((byte)format);
            }

            stream.CopyTo(memory);
            yield return (name[MailboxSeedPrefix.Length..], memory.ToArray());
        }
    }
}
