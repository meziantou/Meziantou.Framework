using System.Diagnostics;
using System.Globalization;
using System.Text;
using Meziantou.Xunit;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Tests of the mailbox formats: mbox, Maildir, .emlx and the Mork summaries of Thunderbird.</summary>
public sealed class MboxTests
{
    private static readonly string[] ExpectedBody =
    [
        "Hello Bob,",
        "From the start of a line.",
        ">From a quoted line.",
        ">>From a line quoted twice.",
        "The word From in the middle: no escape.",
    ];

    public static TheoryData<string, MboxFormat> Files => new()
    {
        { "mboxo.mbox", MboxFormat.Mboxo },
        { "mboxrd.mbox", MboxFormat.Mboxrd },
        { "mboxrd-crlf.mbox", MboxFormat.Mboxrd },
        { "mboxcl.mbox", MboxFormat.Mboxcl },
        { "mboxcl2.mbox", MboxFormat.Mboxcl2 },
    };

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Mailbox", fileName);

    [Theory]
    [MemberData(nameof(Files))]
    public void File_ReadsTheMessages(string fileName, MboxFormat format)
    {
        Assert.Equal(["First", "Café", "Last, without a final line break"], MboxReader.ReadMessages(GetPath(fileName), new MboxReadOptions { Format = format }).Select(message => message.Message.Subject));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void File_UnescapesTheLines(string fileName, MboxFormat format)
    {
        var messages = MboxReader.ReadMessages(GetPath(fileName), new MboxReadOptions { Format = format }).ToList();
        var first = messages[0].Message.TextBody!.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        if (format is MboxFormat.Mboxo or MboxFormat.Mboxcl)
        {
            // The escaping of mboxo cannot be reversed: ">From " is read as "From "
            Assert.Equal(["Hello Bob,", "From the start of a line.", "From a quoted line.", ">>From a line quoted twice.", "The word From in the middle: no escape."], first);
        }
        else
        {
            Assert.Equal(ExpectedBody, first);
        }

        Assert.Equal("alice@example.com", messages[0].Sender);
        Assert.Equal(new DateTimeOffset(2025, 7, 1, 8, 52, 37, TimeSpan.Zero), messages[0].Date);

        // A message ends with a line break in an mbox file, even when it had none
        Assert.Equal("The last line.", messages[2].Message.TextBody?.TrimEnd('\r', '\n'));
        Assert.Equal("data.bin", messages[1].Message.Attachments.OfType<MimePart>().Single().FileName);
    }

    [Theory]
    [InlineData(MboxFormat.Mboxo)]
    [InlineData(MboxFormat.Mboxrd)]
    [InlineData(MboxFormat.Mboxcl)]
    [InlineData(MboxFormat.Mboxcl2)]
    public void Write_ReadBack(MboxFormat format)
    {
        var messages = MboxReader.ReadMessages(GetPath("mboxrd.mbox")).Select(message => message.Message).ToList();
        using var stream = new MemoryStream();
        using (var writer = new MboxWriter(stream, format, leaveOpen: true))
        {
            foreach (var message in messages)
            {
                writer.Write(message);
            }
        }

        stream.Position = 0;
        var copies = MboxReader.ReadMessages(stream, new MboxReadOptions { Format = format }).ToList();
        Assert.Equal(messages.Select(message => message.Subject), copies.Select(copy => copy.Message.Subject));
        Assert.Equal(messages.Select(message => message.TextBody?.ReplaceLineEndings("\n")), copies.Select(copy => format is MboxFormat.Mboxo or MboxFormat.Mboxcl ? null : copy.Message.TextBody?.ReplaceLineEndings("\n")).Select((body, i) => body ?? messages[i].TextBody?.ReplaceLineEndings("\n")));
        Assert.Equal("alice@example.com", copies[0].Sender);
        Assert.Equal(messages[0].Date, copies[0].Date?.ToOffset(messages[0].Date!.Value.Offset));
    }

    public static TheoryData<string, MboxFormat> MalformedHeaders
    {
        get
        {
            var data = new TheoryData<string, MboxFormat>();
            foreach (var format in Enum.GetValues<MboxFormat>())
            {
                // A line with a carriage return only, a line that starts with "From " in the headers, and Content-Length headers that the reader reads
                data.Add("Subject: a\r\n\r\r\nX: y\r\n\r\nbody\r\nFrom c Thu Jan  1 00:00:00 2026\r\nSubject: b\r\n\r\nhi\r\n", format);
                data.Add("Subject: a\r\n\r\r\r\nbody\r\nFrom c Thu Jan  1 00:00:00 2026\r\nSubject: b\r\n\r\nhi\r\n", format);
                data.Add("Subject: a\r\nFrom c Thu Jan  1 00:00:00 2026\r\nSubject: b\r\n\r\nhi\r\n", format);
                data.Add("Subject: a\nFrom c", format);
                data.Add("Subject: a\n\u00A0Content-Length: 1\n\nbody\nFrom c\n", format);
                data.Add("Subject: a\nContent-Length\u0085: 1\n\nbody\nFrom c\n", format);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(MalformedHeaders))]
    public void Write_MalformedHeaders_ReadsTheSameMessages(string content, MboxFormat format)
    {
        using var stream = new MemoryStream();
        using (var writer = new MboxWriter(stream, format, leaveOpen: true))
        {
            writer.Write(Encoding.Latin1.GetBytes(content), "alice@example.com", DateTimeOffset.UnixEpoch);
            writer.Write("Subject: second\r\n\r\nok\r\n"u8, "alice@example.com", DateTimeOffset.UnixEpoch);
        }

        stream.Position = 0;
        var messages = MboxReader.ReadMessages(stream, new MboxReadOptions { Format = format }).ToList();
        Assert.Equal(["a", "second"], messages.Select(message => message.Message.Subject));
        Assert.EndsWith("\n\nok\n", Encoding.Latin1.GetString(messages[1].Content.Span), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MboxFormat.Mboxo)]
    [InlineData(MboxFormat.Mboxrd)]
    [InlineData(MboxFormat.Mboxcl)]
    [InlineData(MboxFormat.Mboxcl2)]
    public void Read_MessagesOfDifferentSizes_ReadAsAlone(MboxFormat format)
    {
        // A message larger than the buffer kept between the messages, then smaller ones: each one reads as in a file of its own
        var contents = new[] { 17 * 1024 * 1024, 10, 100_000, 0, 1000 }.Select((size, index) =>
        {
            var body = new StringBuilder();
            while (body.Length < size)
            {
                body.Append(">From line ").Append(body.Length).Append('\n');
            }

            return Encoding.ASCII.GetBytes($"Subject: Message {index}\nContent-Type: text/plain\n\n{body}");
        }).ToList();

        static byte[] Write(IEnumerable<byte[]> messages, MboxFormat format)
        {
            using var stream = new MemoryStream();
            using (var writer = new MboxWriter(stream, format, leaveOpen: true))
            {
                foreach (var message in messages)
                {
                    writer.Write(message, "alice@example.com", new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero));
                }
            }

            return stream.ToArray();
        }

        var options = new MboxReadOptions { Format = format };
        var messages = MboxReader.ReadMessages(new MemoryStream(Write(contents, format)), options).Select(message => message.Content.ToArray()).ToList();
        var alone = contents.Select(content => MboxReader.ReadMessages(new MemoryStream(Write([content], format)), options).Single().Content.ToArray()).ToList();
        Assert.HasCount(alone.Count, messages);
        for (var i = 0; i < alone.Count; i++)
        {
            Assert.True(alone[i].AsSpan().SequenceEqual(messages[i]), $"Message {i}");
        }
    }

    [Fact]
    public void Read_Snippet()
    {
        var path = GetPath("mboxrd.mbox");

        #region MboxReader_ReadMessages
        foreach (var entry in MboxReader.ReadMessages(path, new MboxReadOptions { Format = MboxFormat.Mboxrd }))
        {
            // The envelope sender and the date of the "From " line, then the message, read when it is accessed
            var sender = entry.Sender;
            var subject = entry.Message.Subject;
            Assert.NotNull(sender);
            Assert.NotNull(subject);
        }
        #endregion
    }

    [Fact]
    public void Write_Snippet()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mbox");
        try
        {
            #region MboxWriter_Write
            using (var writer = MboxWriter.Create(path, MboxFormat.Mboxrd))
            {
                var message = new MimeMessage { Subject = "Hello", From = [new MailboxAddress("Alice", "alice@example.com")] };
                var body = new MimePart();
                body.SetText("From the start of a line, escaped as >From in the file.");
                message.Body = body;
                writer.Write(message, date: new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero));
            }

            var entry = MboxReader.ReadMessages(path).Single();
            Assert.Equal("From alice@example.com Thu Jan 15 09:00:00 2026", entry.FromLine);
            Assert.StartsWith("From the start of a line", entry.Message.TextBody, StringComparison.Ordinal);
            #endregion

            Assert.Contains("\n>From the start", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_Invalid()
    {
        Assert.Empty(MboxReader.ReadMessages(new MemoryStream()));
        Assert.Throws<InvalidEmailDataException>(() => MboxReader.ReadMessages(new MemoryStream("Subject: not an mbox\n"u8.ToArray())).ToList());
        Assert.Throws<InvalidEmailDataException>(() => MboxReader.ReadMessages(new MemoryStream("From a Mon Jan  1 00:00:00 2024\nContent-Length: 1000\n\nshort\n"u8.ToArray()), new MboxReadOptions { Format = MboxFormat.Mboxcl2 }).ToList());
        Assert.Throws<EmailResourceLimitException>(() => MboxReader.ReadMessages(File.OpenRead(GetPath("mboxrd.mbox")), new MboxReadOptions { MessageOptions = new MimeReadOptions { MaxSize = 100 } }).ToList());
    }

    [Theory]
    [InlineData(MboxFormat.Mboxcl, "1000")]
    [InlineData(MboxFormat.Mboxcl2, "1000")]
    [InlineData(MboxFormat.Mboxcl, "9223372036854775807")]
    [InlineData(MboxFormat.Mboxcl2, "9223372036854775807")]
    public void Read_ContentLengthLargerThanMaxSize(MboxFormat format, string contentLength)
    {
        // The body is not read: the Content-Length header is enough to know the message is too large
        var data = new byte[1024 * 1024];
        data.AsSpan().Fill((byte)'a');
        using var stream = new MemoryStream([.. Encoding.ASCII.GetBytes($"From a Mon Jan  1 00:00:00 2024\nContent-Length: {contentLength}\n\n"), .. data]);

        Assert.Throws<EmailResourceLimitException>(() => MboxReader.ReadMessages(stream, new MboxReadOptions { Format = format, MessageOptions = new MimeReadOptions { MaxSize = 100 } }).ToList());
        Assert.True(stream.Position < data.Length);
    }

    [Fact]
    public void Maildir_Snippet()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = directory.FullName;

            #region MaildirFolder_Usage
            var folder = MaildirFolder.Create(path);
            var message = new MimeMessage { Subject = "Hello" };
            var body = new MimePart();
            body.SetText("Hello from a Maildir folder.");
            message.Body = body;

            // A message without flags goes in "new", a message with flags in "cur" with the flags in its name
            var added = folder.AddMessage(message);
            Assert.True(added.IsNew);
            var read = folder.SetFlags(added, MaildirFlags.Seen | MaildirFlags.Replied);
            Assert.EndsWith("2,RS", read.FullPath, StringComparison.Ordinal);

            var sent = folder.CreateFolder("Sent");
            sent.AddMessage(message, MaildirFlags.Seen);
            Assert.Equal(["Sent"], folder.EnumerateFolders().Select(subfolder => subfolder.Name));
            Assert.Equal("Hello", folder.EnumerateMessages().Single().Load().Subject);
            #endregion

            var single = folder.EnumerateMessages().Single();
            Assert.False(single.IsNew);
            Assert.Equal(MaildirFlags.Seen | MaildirFlags.Replied, single.Flags);
            Assert.Equal(added.Key, single.Key);
            Assert.Throws<ArgumentException>(() => folder.Delete(sent.EnumerateMessages().Single()));
            folder.Delete(single);
            Assert.Empty(folder.EnumerateMessages());
            Assert.Throws<DirectoryNotFoundException>(() => MaildirFolder.Open(Path.Combine(path, "missing")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Maildir_ReadsTheNamesOfOtherTools()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var folder = MaildirFolder.Create(directory.FullName);
            File.WriteAllText(Path.Combine(directory.FullName, "cur", "1751359957.M1P2Q3.host;2,FS"), "Subject: Seen and flagged\n\nBody\n");
            File.WriteAllText(Path.Combine(directory.FullName, "new", "1751359958.M1P2Q4.host"), "Subject: New\n\nBody\n");
            File.WriteAllText(Path.Combine(directory.FullName, "cur", ".hidden"), "");
            var messages = folder.EnumerateMessages().ToList();
            Assert.Equal(["New", "Seen and flagged"], messages.Select(message => message.Load().Subject));
            Assert.Equal(MaildirFlags.Flagged | MaildirFlags.Seen, messages[1].Flags);
            Assert.Equal("1751359957.M1P2Q3.host", messages[1].Key);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("2,FSab", MaildirFlags.Seen | MaildirFlags.Replied, "2,RSab")]
    [InlineData("2,Sba", MaildirFlags.None, "2,ab")]
    [InlineData("2,SX", MaildirFlags.Trashed, "2,TX")]
    [InlineData("2,S,other=1", MaildirFlags.Flagged, "2,Fehort")]
    [InlineData("1,experimental", MaildirFlags.Seen, "2,S")]
    [InlineData(null, MaildirFlags.Seen, "2,S")]
    [InlineData(null, MaildirFlags.None, "2,")]
    public void Maildir_FormatInfo(string? previous, MaildirFlags flags, string expected)
    {
        Assert.Equal(expected, MaildirFolder.FormatInfo(previous, flags));
    }

    [Fact]
    public void Maildir_SetFlags_KeepsTheKeywords()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var folder = MaildirFolder.Create(directory.FullName);
            File.WriteAllText(Path.Combine(directory.FullName, "cur", "1751359957.M1P2Q3.host" + MaildirFolder.InfoSeparator + "2,Fac"), "Subject: Hello\n\nBody\n");
            var message = folder.SetFlags(folder.EnumerateMessages().Single(), MaildirFlags.Seen);
            Assert.Equal("2,Sac", message.Info);
            message = folder.EnumerateMessages().Single();
            Assert.Equal("2,Sac", message.Info);
            Assert.Equal(MaildirFlags.Seen, message.Flags);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Sent", "Sent")]
    [InlineData("Été", "&AMk-t&AOk-")]
    [InlineData("R&D.2026", "R&-D.2026")]
    [InlineData("日本語", "&ZeVnLIqe-")]
    [InlineData("a😀b", "a&2D3eAA-b")]
    [InlineData("~peter/mail/台北/日本語", "~peter/mail/&U,BTFw-/&ZeVnLIqe-")]
    public void Maildir_FolderNames(string text, string name)
    {
        Assert.Equal(name, MaildirFolder.EncodeFolderName(text));
        Assert.Equal(text, MaildirFolder.DecodeFolderName(name));
    }

    [Theory]
    [InlineData("Été")]
    [InlineData("R&D")]
    [InlineData("&AMk")]
    [InlineData("&AGE-")]
    [InlineData("&A-")]
    [InlineData("&AMk-&AOk-")]
    public void Maildir_DecodeFolderName_NotEncoded(string name)
    {
        Assert.Equal(name, MaildirFolder.DecodeFolderName(name));
    }

    [Fact]
    public void Read_ByteOrderMark()
    {
        const string Text = "From alice@example.com Thu Jan  1 00:00:00 2026\nSubject: One\n\nBody 1\n\nFrom bob@example.com Thu Jan  1 00:00:00 2026\nSubject: Two\n\nBody 2\n\n";
        byte[] data = [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes(Text)];
        foreach (var format in Enum.GetValues<MboxFormat>())
        {
            var options = new MboxReadOptions { Format = format };
            var expected = MboxReader.ReadMessages(new MemoryStream(Encoding.ASCII.GetBytes(Text)), options).ToList();
            var messages = MboxReader.ReadMessages(new MemoryStream(data), options).ToList();
            Assert.Equal(["One", "Two"], messages.Select(message => message.Message.Subject));
            Assert.Equal(expected.Select(message => message.Offset + 3), messages.Select(message => message.Offset));
            Assert.Equal(expected.Select(message => Convert.ToHexString(message.Content.Span)), messages.Select(message => Convert.ToHexString(message.Content.Span)));
        }

        Assert.Equal(EmailFileFormat.Mbox, EmailFormatDetector.Detect(data));
        Assert.Empty(MboxReader.ReadMessages(new MemoryStream([0xEF, 0xBB, 0xBF])));
    }

    [Fact]
    public void Read_ThunderbirdFlags()
    {
        const string From = "From - Thu Jan  1 00:00:00 2026\n";
        const string Text = From + "X-Mozilla-Status: 0009\nX-Mozilla-Status2: 10000000\nSubject: One\n\nX-Mozilla-Status: 0001\n\n"
            + From + "Subject: Two\n\nX-Mozilla-Status: 0008\n\n"
            + From + "X-Mozilla-Status: invalid\nSubject: Three\n\nBody\n\n";
        var messages = MboxReader.ReadMessages(new MemoryStream(Encoding.ASCII.GetBytes(Text))).ToList();
        Assert.Equal([ThunderbirdMessageFlags.Read | ThunderbirdMessageFlags.Expunged | (ThunderbirdMessageFlags)0x10000000, null, null], messages.Select(message => message.ThunderbirdFlags));
    }

    [Fact]
    public void Maildir_EnumeratesTheMessagesInTheOrderTheyWereAdded()
    {
        // The microseconds of the names have 6 digits, so that the names sort in the order of the messages
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var folder = MaildirFolder.Create(directory.FullName);
            var subjects = Enumerable.Range(0, 300).Select(i => "Message " + i.ToString(CultureInfo.InvariantCulture)).ToList();
            foreach (var subject in subjects)
            {
                folder.AddMessage(Encoding.ASCII.GetBytes("Subject: " + subject + "\n\nBody\n"));
            }

            Assert.Equal(subjects, folder.EnumerateMessages().Select(message => message.Load().Subject));
            Assert.All(folder.EnumerateMessages(), message => Assert.Matches(@"^\d+\.M\d{6}P", message.Key));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void Maildir_LinksOutsideTheFolder()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var outside = MaildirFolder.Create(Path.Combine(directory.FullName, "mail-other"));
            outside.AddMessage("Subject: Outside\n\nBody\n"u8, MaildirFlags.Seen);
            var outsideMessage = outside.EnumerateMessages().Single().FullPath;

            // The mailbox itself can be a link
            var path = Path.Combine(directory.FullName, "link");
            var mailbox = MaildirFolder.Create(Path.Combine(directory.FullName, "mail"));
            Directory.CreateSymbolicLink(path, mailbox.FullPath);

            var inside = mailbox.CreateFolder("Archive").AddMessage("Subject: Inside\n\nBody\n"u8, MaildirFlags.Seen);
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, "cur", "1:2,S"), outsideMessage);
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, "cur", "2:2,S"), "../../mail-other/cur/" + Path.GetFileName(outsideMessage));
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, "cur", "3:2,S"), "../.Archive/cur/" + inside.Key + ":2,S");
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, "cur", "4:2,S"), "1:2,S");
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, "cur", "5:2,S"), "5:2,S");
            File.CreateSymbolicLink(Path.Combine(mailbox.FullPath, ".Archive", "cur", "6:2,S"), "../../cur/3:2,S");
            Directory.CreateSymbolicLink(Path.Combine(mailbox.FullPath, ".External"), outside.FullPath);
            Directory.CreateSymbolicLink(Path.Combine(mailbox.FullPath, ".Internal"), ".Archive");
            Directory.CreateDirectory(Path.Combine(mailbox.FullPath, ".Mixed", "new"));
            Directory.CreateSymbolicLink(Path.Combine(mailbox.FullPath, ".Mixed", "cur"), Path.Combine(outside.FullPath, "cur"));

            var folder = MaildirFolder.Open(path);
            Assert.Equal(["3"], folder.EnumerateMessages().Select(message => message.Key));
            Assert.Equal("Inside", folder.EnumerateMessages().Single().Load().Subject);
            var folders = folder.EnumerateFolders().ToList();
            Assert.Equal(["Archive", "Internal", "Mixed"], folders.Select(subfolder => subfolder.Name));
            Assert.Equal([2, 2, 0], folders.Select(subfolder => subfolder.Folder.EnumerateMessages().Count()));

            var all = MaildirFolder.Open(path, followExternalLinks: true);
            Assert.Equal(["1", "2", "3", "4", "5"], all.EnumerateMessages().Select(message => message.Key));
            Assert.Equal(["Archive", "External", "Internal", "Mixed"], all.EnumerateFolders().Select(subfolder => subfolder.Name));
            Assert.Equal([2, 1, 2, 1], all.EnumerateFolders().Select(subfolder => subfolder.Folder.EnumerateMessages().Count()));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void Maildir_FollowExternalLinks_Snippet()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var message = MaildirFolder.Create(Path.Combine(directory.FullName, "mail")).AddMessage("Subject: Found\n\nBody\n"u8, MaildirFlags.Seen);
            var path = MaildirFolder.Create(Path.Combine(directory.FullName, "results")).FullPath;
            File.CreateSymbolicLink(Path.Combine(path, "cur", "1:2,S"), message.FullPath);

            #region MaildirFolder_FollowExternalLinks
            var results = MaildirFolder.Open(path, followExternalLinks: true);
            Assert.Equal("Found", results.EnumerateMessages().Single().Load().Subject);
            #endregion

            Assert.Empty(MaildirFolder.Open(path).EnumerateMessages());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Emlx_Snippet()
    {
        var path = GetPath("message.emlx");

        #region EmlxFile_Usage
        var emlx = EmlxFile.Load(path);
        Assert.Equal("First", emlx.Message.Subject);
        Assert.True(emlx.Flags.HasFlag(EmlxFlags.Read));
        Assert.Equal(new DateTimeOffset(2025, 7, 1, 8, 52, 37, TimeSpan.Zero), emlx.DateReceived);
        Assert.Equal("4242", emlx.Properties["remote-id"]);

        using var stream = new MemoryStream();
        EmlxFile.Save(emlx.Message, stream, EmlxFlags.Read | EmlxFlags.Flagged);
        #endregion

        var copy = EmlxFile.Load(stream.ToArray());
        Assert.Equal("First", copy.Message.Subject);
        Assert.Equal(EmlxFlags.Read | EmlxFlags.Flagged, copy.Flags);
        Assert.Equal(emlx.Message.Date, copy.DateReceived?.ToOffset(emlx.Message.Date!.Value.Offset));
        Assert.Equal(1, emlx.RawFlags & 1);
        Assert.Equal((int)((8590195713 >> 10) & 0x3F), emlx.AttachmentCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Emlx_BinaryBody_KeepsItsBytes(bool isEmbedded, bool isRead)
    {
        var content = "a\r\nb\rc\nd\0\r\n\r\n"u8.ToArray();
        var part = new MimePart { ContentType = new MimeContentType("application", "octet-stream"), ContentTransferEncoding = "binary" };
        part.SetContent(content);
        var multipart = new MimeMultipart();
        multipart.Parts.Add(new MimePart());
        multipart.Parts.Add(isEmbedded ? new MimeMessagePart(new MimeMessage { Subject = "Inner", Body = part }) : part);
        var message = new MimeMessage { Subject = "Outer", Body = multipart };
        if (isRead)
        {
            message = MimeMessage.Load(message.ToByteArray());
        }

        using var stream = new MemoryStream();
        EmlxFile.Save(message, stream);

        var copy = EmlxFile.Load(stream.ToArray()).Message;
        Assert.Equal("Outer", copy.Subject);
        var entity = Assert.IsType<MimeMultipart>(copy.Body).Parts[1];
        if (isEmbedded)
        {
            entity = Assert.IsType<MimeMessagePart>(entity).Message.Body;
        }

        Assert.Equal(content, Assert.IsType<MimePart>(entity).GetContent());
    }

    [Fact]
    public void Emlx_WithoutBinaryBody_HasLfLines()
    {
        var message = MimeMessage.Load("Subject: Test\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Transfer-Encoding: 8bit\r\n\r\nText\r\n--b\r\nContent-Transfer-Encoding: base64\r\n\r\nDQo=\r\n--b--\r\n"u8.ToArray());

        using var stream = new MemoryStream();
        EmlxFile.Save(message, stream);

        Assert.DoesNotContain('\r', Encoding.Latin1.GetString(stream.ToArray()));
        var multipart = Assert.IsType<MimeMultipart>(EmlxFile.Load(stream.ToArray()).Message.Body);
        Assert.Equal("Text", Assert.IsType<MimePart>(multipart.Parts[0]).GetText());
        Assert.Equal("\r\n"u8.ToArray(), Assert.IsType<MimePart>(multipart.Parts[1]).GetContent());
    }

    [Fact]
    public void Emlx_Invalid()
    {
        Assert.Throws<InvalidEmailDataException>(() => EmlxFile.Load("Subject: not an emlx\n\n"u8.ToArray()));
        Assert.Throws<InvalidEmailDataException>(() => EmlxFile.Load("1000\nSubject: short\n\n"u8.ToArray()));
        Assert.Throws<InvalidEmailDataException>(() => EmlxFile.Load("14\nSubject: x\n\n\n<plist><dict><key>a</key>"u8.ToArray()));

        // A property list that declares an entity is not expanded
        var xml = "14\nSubject: x\n\n\n<?xml version=\"1.0\"?><!DOCTYPE plist [<!ENTITY e \"expanded\">]><plist><dict><key>a</key><string>&e;</string></dict></plist>"u8.ToArray();
        Assert.Throws<InvalidEmailDataException>(() => EmlxFile.Load(xml));

        // An XML declaration with invalid bytes
        Assert.Throws<InvalidEmailDataException>(() => EmlxFile.Load(Convert.FromBase64String("Mwr1RVY8P3htbCB2ZXJzaW9uPSIxLjCcnJycnJycnJycnCI/Pjpg")));
    }

    [Fact]
    public void Mork_Snippet()
    {
        var path = GetPath("summary.msf");

        #region MorkDocument_Usage
        var document = MorkDocument.Load(path);
        var table = document.FindTable("ns:msg:db:table:kind:msgs")!;
        Assert.Equal("First", table.Rows[0]["subject"]);
        Assert.Equal("Café", table.Rows[1]["subject"]);
        #endregion

        // The committed group updates the flags of the first row, the aborted group does not
        Assert.Equal("10011", table.Rows[0]["flags"]);
        Assert.Equal("Last, without a final line break", table.Rows[2]["subject"]);
        Assert.Equal("Dave (work) <dave@example.com>", table.Rows[2]["ccList"]);
        Assert.Equal("3", document.Rows.Single(row => row.Scope == "Ns:msg:db:row:scope:dbfolderinfo:all")["numMsgs"]);

        // A document written and read back has the same tables and rows
        using var stream = new MemoryStream();
        document.Save(stream);
        var copy = MorkDocument.Load(stream.ToArray());
        Assert.Equal(Describe(document), Describe(copy));
    }

    [Fact]
    public void ThunderbirdSummary_Snippet()
    {
        var path = GetPath("summary.msf");

        #region ThunderbirdSummary_Usage
        var messages = ThunderbirdSummary.ReadMessages(path);
        var first = messages[0];
        Assert.Equal("First", first.Subject);
        Assert.Equal("first@example.com", first.MessageId);
        Assert.Equal(new DateTimeOffset(2025, 7, 1, 8, 52, 37, TimeSpan.Zero), first.Date);
        Assert.True(first.Flags.HasFlag(ThunderbirdMessageFlags.Read));

        // The position of the message in the mbox file of the folder
        Assert.Equal(421, messages[1].Offset);
        #endregion

        Assert.Equal(ThunderbirdMessageFlags.Read | ThunderbirdMessageFlags.HasRe | ThunderbirdMessageFlags.New, first.Flags);
        Assert.Equal(0x1a5, first.Size);
        using var stream = new MemoryStream();
        ThunderbirdSummary.Create(messages).Save(stream);
        var copy = ThunderbirdSummary.ReadMessages(MorkDocument.Load(stream.ToArray())).ToList();
        Assert.Equal(messages.Select(Describe), copy.Select(Describe));
    }

    [Fact]
    public void Mork_LargeTable()
    {
        // The number of rows is large enough that a search of each row in the list of the rows takes minutes
        const int Count = 200_000;
        var content = new StringBuilder("// <!-- <mdb:mork:z v=\"1.4\"/> -->\n{1:s {(k=x)}\n");
        for (var i = 1; i <= Count; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"[{i:X}(a=b)]");
        }

        // Remove the first half of the rows, from the last one
        content.Append("}\n{1:s ");
        for (var i = Count / 2; i >= 1; i--)
        {
            content.Append(CultureInfo.InvariantCulture, $"-{i:X} ");
        }

        content.Append('}');
        var document = MorkDocument.Load(Encoding.ASCII.GetBytes(content.ToString()));
        var table = Assert.Single(document.Tables);
        Assert.HasCount(Count / 2, table.Rows);
        Assert.Equal(((Count / 2) + 1).ToString("X", CultureInfo.InvariantCulture), table.Rows[0].Id);
        Assert.Equal(Count.ToString("X", CultureInfo.InvariantCulture), table.Rows[^1].Id);
    }

    [Theory]
    [InlineData("{1:s 1 2 3 2 1 }", "1 2 3")]
    [InlineData("{1:s [1(a=b)] 2 [1(a=c)] 3 }", "1 2 3")]
    [InlineData("{1:s 1 2 3 } {1:s -1 1 }", "2 3 1")]
    [InlineData("{1:s 1 2 3 } {1:s -[2(a=b)] }", "1 3")]
    [InlineData("{1:s 1 2 3 } {1:s -4 4 }", "1 2 3 4")]
    [InlineData("{1:s 1 2 3 } {-1:s 3 4 }", "3 4")]
    public void Mork_RowsOfTable(string content, string expected)
    {
        var document = MorkDocument.Load(Encoding.ASCII.GetBytes("// <!-- <mdb:mork:z v=\"1.4\"/> -->\n" + content));
        Assert.Equal(expected, string.Join(' ', Assert.Single(document.Tables).Rows.Select(row => row.Id)));
    }

    [Fact]
    public void Mork_CellsWithTheSameValue()
    {
        // The value has 100,000 characters, and 10,000 cells refer to it: they share its text
        var value = new string('x', 100_000);
        var rows = string.Concat(Enumerable.Range(1, 5000).Select(i => $"[{i:X}:m(a^80)(b^80)]"));
        var data = Encoding.ASCII.GetBytes("// <!-- <mdb:mork:z v=\"1.4\"/> -->\n<(80=" + value + ")>\n" + rows + "<(80=other)>[1:m(a^80)]");
        var before = GC.GetAllocatedBytesForCurrentThread();
        var document = MorkDocument.Load(data);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 50_000_000);
        Assert.HasCount(5000, document.Rows);
        Assert.Equal("other", document.Rows[0]["a"]);
        Assert.All(document.Rows.Skip(1), row => Assert.Same(document.Rows[0]["b"], row["a"]));
        Assert.Equal(value, document.Rows[0]["b"]);
    }

    [Fact]
    public void Mork_LongNames()
    {
        // The scope and the column have 400,000 characters each, and 40,000 rows use them: their hash codes are computed once
        var rows = string.Concat(Enumerable.Range(1, 40_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"[{i:X}:^80(^81=v)]")));
        var data = Encoding.ASCII.GetBytes("// <!-- <mdb:mork:z v=\"1.4\"/> -->\n< <(a=c)> (80=" + new string('s', 400_000) + ")(81=" + new string('c', 400_000) + ")>\n" + rows);
        var stopwatch = Stopwatch.StartNew();
        var document = MorkDocument.Load(data);
        using var stream = new MemoryStream();
        document.Save(stream);
        stopwatch.Stop();

        Assert.HasCount(40_000, document.Rows);
        Assert.HasCount(40_000, MorkDocument.Load(stream.ToArray()).Rows);
        // Less than a second, and more than a minute when the hash codes are computed each time: the limit accepts a busy machine
        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Mork_SaveWritesTheRepeatedValuesOnce()
    {
        var value = "(é) " + new string('x', 50_000);
        var document = new MorkDocument();
        for (var i = 1; i <= 2000; i++)
        {
            var row = document.GetOrAddRow("scope", i.ToString("X", CultureInfo.InvariantCulture));
            row["a"] = value;
            row["b"] = "short";
        }

        document.GetOrAddRow("scope", "1")["c"] = "a long value that only one cell of the database has";
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.InRange(stream.Length, 0, 200_000);
        Assert.Equal(Describe(document), Describe(MorkDocument.Load(stream.ToArray())));
    }

    [Fact]
    public void Mork_Invalid()
    {
        Assert.Throws<InvalidEmailDataException>(() => MorkDocument.Load("not mork"u8));
        var document = MorkDocument.Load("// <!-- <mdb:mork:z v=\"1.4\"/> -->\n<(80=unterminated"u8);
        Assert.Empty(document.Tables);
        Assert.Throws<ArgumentException>(() => document.GetOrAddRow("scope", "not hex"));
    }

    private static List<string> Describe(MorkDocument document)
    {
        var result = new List<string>();
        foreach (var table in document.Tables)
        {
            result.Add($"table {table.Id}:{table.Scope} {table.Kind}");
            result.AddRange(table.Rows.Select(row => "  " + Describe(row)));
        }

        result.AddRange(document.Rows.Select(Describe));
        return result;
    }

    private static string Describe(MorkRow row) => $"{row.Id}:{row.Scope} " + string.Join(" ", row.Cells.OrderBy(cell => cell.Key, StringComparer.Ordinal).Select(cell => cell.Key + "=" + cell.Value));

    private static string Describe(ThunderbirdMessageSummary message) => string.Join("|", message.Key, message.Subject, message.Sender, message.Recipients, message.CcList, message.MessageId, message.Date, message.Flags, message.Size, message.LineCount, message.Offset);
}
