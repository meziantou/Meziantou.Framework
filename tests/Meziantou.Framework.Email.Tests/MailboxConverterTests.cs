using Meziantou.Framework.Email.Fuzz;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Converts the mailboxes of TestData between Outlook data files, folders of mbox files and Maildir folders.</summary>
public sealed class MailboxConverterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mailbox-" + Guid.NewGuid().ToString("N"));

    public MailboxConverterTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Usage_Snippet()
    {
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "libyal-outlook.pst");
        var mboxPath = Path.Combine(_directory, "Thunderbird");
        var maildirPath = Path.Combine(_directory, "Maildir");

        #region MailboxConverter_Usage
        // An Outlook data file to the folders of Thunderbird, then to a Maildir folder
        var result = MailboxConverter.Convert(pstPath, mboxPath, MailboxFormat.Mbox);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(Path.Combine(mboxPath, "Inbox")));

        var copy = MailboxConverter.Convert(mboxPath, maildirPath, MailboxFormat.Maildir);
        Assert.Equal(result.MessageCount, copy.MessageCount);
        Assert.Equal(MailboxFormat.Maildir, MailboxConverter.DetectFormat(maildirPath));
        #endregion

        Assert.Equal(DescribePst(pstPath, includeNonMail: false), DescribeMbox(mboxPath));
        Assert.Equal(DescribeMbox(mboxPath), DescribeMaildir(maildirPath));
    }

    [Theory]
    [InlineData("libyal-outlook.pst")]
    [InlineData("tika-variousBodyTypes.pst")]
    [InlineData("java-libpst-dist-list.pst")]
    public void Pst_ToMbox_ToPst(string fileName)
    {
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", fileName);
        var mboxPath = Path.Combine(_directory, "mbox");
        var result = MailboxConverter.Convert(pstPath, mboxPath, MailboxFormat.Mbox);
        Assert.Empty(result.Errors);
        var expected = DescribePst(pstPath, includeNonMail: false);
        Assert.Equal(expected, DescribeMbox(mboxPath));

        var copyPath = Path.Combine(_directory, "copy.pst");
        var back = MailboxConverter.Convert(mboxPath, copyPath, MailboxFormat.Pst);
        Assert.Empty(back.Errors);
        Assert.Equal(result.MessageCount, back.MessageCount);
        Assert.Equal(expected, DescribePst(copyPath, includeNonMail: false));
        using var copy = PstFile.Open(copyPath);
        Assert.Empty(copy.Validate());
    }

    [Fact]
    public void Pst_ToPst_KeepsEveryItem()
    {
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst");
        var copyPath = Path.Combine(_directory, "copy.pst");
        var result = MailboxConverter.Convert(pstPath, copyPath, MailboxFormat.Pst);
        Assert.Equal(0, result.SkippedItemCount);
        Assert.Equal(DescribePst(pstPath, includeNonMail: true), DescribePst(copyPath, includeNonMail: true));
    }

    [Fact]
    public void Pst_ToPst_KeepsContainerClasses()
    {
        // The calendar and the contacts stay a calendar and contacts; the folders without a class are folders of emails
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst");
        var copyPath = Path.Combine(_directory, "copy.pst");
        MailboxConverter.Convert(pstPath, copyPath, MailboxFormat.Pst);
        using var source = PstFile.Open(pstPath);
        using var copy = PstFile.Open(copyPath);
        var expected = DescribeContainerClasses(source.Store.IpmSubtree!, "");
        Assert.Contains(expected, folder => folder.EndsWith("IPF.Appointment", StringComparison.Ordinal));
        var actual = DescribeContainerClasses(copy.Store.IpmSubtree!, "");
        Assert.Equal(expected, actual.Intersect(expected, StringComparer.Ordinal));
    }

    [Fact]
    public void SourceFormat_ReadsAFileThatIsNotRecognized()
    {
        var source = Path.Combine(_directory, "source.mbox");
        File.WriteAllText(source, "\n" + CreateMboxMessage("Hello", header: null));
        Assert.Null(MailboxConverter.DetectFormat(source));
        Assert.Throws<InvalidOperationException>(() => MailboxConverter.Convert(source, Path.Combine(_directory, "detected"), MailboxFormat.Eml));

        var result = MailboxConverter.Convert(source, Path.Combine(_directory, "messages"), MailboxFormat.Eml, new MailboxConversionOptions { SourceFormat = MailboxFormat.Mbox });
        Assert.Equal(1, result.MessageCount);
        Assert.True(File.Exists(Path.Combine(_directory, "messages", "source", "Hello.eml")));

        Assert.Throws<ArgumentException>("options", () => MailboxConverter.Convert(source, Path.Combine(_directory, "eml"), MailboxFormat.Mbox, new MailboxConversionOptions { SourceFormat = MailboxFormat.Eml }));
    }

    [Fact]
    public void Convert_Canceled()
    {
        var source = Path.Combine(_directory, "source.mbox");
        File.WriteAllText(source, CreateMboxMessage("Hello", header: null));
        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        Assert.Throws<OperationCanceledException>(() => MailboxConverter.Convert(source, Path.Combine(_directory, "messages"), MailboxFormat.Eml, options: null, cancellationTokenSource.Token));
        Assert.False(Directory.Exists(Path.Combine(_directory, "messages")));
    }

    [Fact]
    public void Mbox_FolderNames_ReadStates()
    {
        // "Project.A" and "Project_A" have the same file name in a Maildir++ tree; the read state is in Status or X-Mozilla-Status
        var source = Path.Combine(_directory, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Project.A"), CreateMboxMessage("Read", "Status: RO") + CreateMboxMessage("Old", "Status: O") + CreateMboxMessage("Thunderbird read", "X-Mozilla-Status: 0001"));
        File.WriteAllText(Path.Combine(source, "Project_A"), CreateMboxMessage("Thunderbird unread", "X-Mozilla-Status: 0000\nStatus: RO") + CreateMboxMessage("Unknown", header: null));

        var maildir = Path.Combine(_directory, "maildir");
        var result = MailboxConverter.Convert(source, maildir, MailboxFormat.Maildir);
        Assert.Equal(5, result.MessageCount);
        var folders = MaildirFolder.Open(maildir).EnumerateFolders().ToList();
        Assert.Equal(["Project_A", "Project_A_2"], folders.Select(folder => folder.Name));
        Assert.Equal([("Old", false), ("Read", true), ("Thunderbird read", true)], DescribeSeen(folders[0].Folder));
        Assert.Equal([("Thunderbird unread", false), ("Unknown", false)], DescribeSeen(folders[1].Folder));

        var mbox = Path.Combine(_directory, "mbox");
        MailboxConverter.Convert(source, mbox, MailboxFormat.Mbox);
        Assert.Equal(["Project_A", "Project_A_2"], Directory.EnumerateFiles(mbox).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var pst = Path.Combine(_directory, "mailbox.pst");
        MailboxConverter.Convert(source, pst, MailboxFormat.Pst);
        using var file = PstFile.Open(pst);
        Assert.Equal([("Old", false), ("Read", true), ("Thunderbird read", true)], file.GetFolder("Project.A")!.EnumerateItems().Select(item => (item.Subject!, item.IsRead)).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
        Assert.Equal([("Thunderbird unread", false), ("Unknown", true)], file.GetFolder("Project_A")!.EnumerateItems().Select(item => (item.Subject!, item.IsRead)).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
    }

    [Fact]
    public void NonMailItems()
    {
        // The contacts, appointments and distribution lists are skipped, or written as messages
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst");
        var skipped = MailboxConverter.Convert(pstPath, Path.Combine(_directory, "skipped"), MailboxFormat.Maildir);
        Assert.True(skipped.SkippedItemCount > 0);
        var included = MailboxConverter.Convert(pstPath, Path.Combine(_directory, "included"), MailboxFormat.Maildir, new MailboxConversionOptions { IncludeNonMailItems = true });
        Assert.Equal(0, included.SkippedItemCount);
        Assert.Equal(skipped.MessageCount + skipped.SkippedItemCount, included.MessageCount);
    }

    [Theory]
    [InlineData("mboxrd.mbox", MboxFormat.Mboxrd)]
    [InlineData("mboxo.mbox", MboxFormat.Mboxo)]
    [InlineData("mboxcl2.mbox", MboxFormat.Mboxcl2)]
    public void Mbox_ToMaildir_ToMbox_ByteForByte(string fileName, MboxFormat format)
    {
        // The messages of mbox and Maildir folders are copied byte for byte
        var source = Path.Combine(AppContext.BaseDirectory, "TestData", "Mailbox", fileName);
        var options = new MailboxConversionOptions { MboxFormat = format };
        var maildir = Path.Combine(_directory, "maildir");
        MailboxConverter.Convert(source, maildir, MailboxFormat.Maildir, options);
        var mbox = Path.Combine(_directory, "mbox");
        MailboxConverter.Convert(maildir, mbox, MailboxFormat.Mbox, options);

        var expected = MboxReader.ReadMessages(source, new MboxReadOptions { Format = format }).Select(message => Convert.ToHexString(message.Content.Span)).ToList();
        var folder = Path.GetFileNameWithoutExtension(fileName);
        var actual = MboxReader.ReadMessages(Path.Combine(mbox, folder), new MboxReadOptions { Format = format }).Select(message => Convert.ToHexString(message.Content.Span)).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FolderTree_ReadFlags()
    {
        // A Maildir++ tree: the root is the inbox, ".Archive.2026" a subfolder of "Archive"
        var root = MaildirFolder.Create(Path.Combine(_directory, "source"));
        root.AddMessage(CreateMessage("Read"), MaildirFlags.Seen);
        root.AddMessage(CreateMessage("Unread"));
        root.CreateFolder("Archive").AddMessage(CreateMessage("Archived"), MaildirFlags.Seen);
        root.CreateFolder("Archive.2026").AddMessage(CreateMessage("Archived in 2026"));

        var mbox = Path.Combine(_directory, "mbox");
        var result = MailboxConverter.Convert(root.FullPath, mbox, MailboxFormat.Mbox);
        Assert.Equal(3, result.FolderCount);
        Assert.Equal(4, result.MessageCount);
        Assert.True(File.Exists(Path.Combine(mbox, "Inbox")));
        Assert.True(File.Exists(Path.Combine(mbox, "Archive")));
        Assert.True(File.Exists(Path.Combine(mbox, "Archive.sbd", "2026")));
        Assert.Equal([("Read", "RO"), ("Unread", null)], MboxReader.ReadMessages(Path.Combine(mbox, "Inbox")).Select(message => (message.Message.Subject!, message.Message.Headers["Status"])).OrderBy(pair => pair.Item1, StringComparer.Ordinal));

        var pst = Path.Combine(_directory, "mailbox.pst");
        MailboxConverter.Convert(root.FullPath, pst, MailboxFormat.Pst);
        using (var file = PstFile.Open(pst))
        {
            Assert.Equal([("Read", true), ("Unread", false)], file.GetFolder("Inbox")!.EnumerateItems().Select(item => (item.Subject!, item.IsRead)).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
            Assert.Equal("Archived in 2026", file.GetFolder("Archive/2026")!.EnumerateItems().Single().Subject);
        }

        var maildir = Path.Combine(_directory, "maildir");
        MailboxConverter.Convert(pst, maildir, MailboxFormat.Maildir);
        var copy = MaildirFolder.Open(maildir);
        // The writer of Outlook data files creates the Deleted Items folder Outlook requires
        Assert.Equal(["Archive", "Archive.2026", "Deleted Items"], copy.EnumerateFolders().Select(folder => folder.Name));
        Assert.Equal([("Read", true), ("Unread", false)], copy.EnumerateMessages().Select(message => (message.Load().Subject!, message.Flags.HasFlag(MaildirFlags.Seen))).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("libyal-outlook.pst")]
    [InlineData("tika-variousBodyTypes.pst")]
    public void Pst_ToEml(string fileName)
    {
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", fileName);
        var eml = Path.Combine(_directory, "eml");
        var result = MailboxConverter.Convert(pstPath, eml, MailboxFormat.Eml);
        Assert.Empty(result.Errors);
        Assert.Equal(DescribePst(pstPath, includeNonMail: false), DescribeMessageFiles(eml, "*.eml", path => Normalize(MimeMessage.Load(path).Subject)));
        Assert.HasCount(result.MessageCount, Directory.EnumerateFiles(eml, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Mbox_ToEml_ByteForByte_FileNames()
    {
        // The messages are copied as they are, in a file named after the subject; "CON" is not a valid file name on Windows
        var source = Path.Combine(_directory, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Project.A"), CreateMboxMessage("Hello", header: null) + CreateMboxMessage("hello", header: null) + CreateMboxMessage("Re: v1.2 <draft>?", header: null) + CreateMboxMessage("CON", header: null) + CreateMboxMessage(" ", header: null));

        var eml = Path.Combine(_directory, "eml");
        var result = MailboxConverter.Convert(source, eml, MailboxFormat.Eml);
        Assert.Equal(5, result.MessageCount);
        var folder = Path.Combine(eml, "Project_A");
        Assert.Equal(["Hello.eml", "Message.eml", "Re_ v1_2 _draft__.eml", "_CON.eml", "hello_2.eml"], Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        var expected = MboxReader.ReadMessages(Path.Combine(source, "Project.A")).Select(message => Convert.ToHexString(message.Content.Span)).Order(StringComparer.Ordinal);
        Assert.Equal(expected, Directory.EnumerateFiles(folder).Select(path => Convert.ToHexString(File.ReadAllBytes(path))).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Mbox_ToEml_SameSubjects()
    {
        // The suffix of a name can be the subject of another message
        var source = Path.Combine(_directory, "source");
        File.WriteAllText(source, string.Concat(new[] { "Hello_2", "Hello", "Hello", "hello", "Hello_2" }.Select(subject => CreateMboxMessage(subject, header: null))));
        var eml = Path.Combine(_directory, "eml");
        Assert.Equal(5, MailboxConverter.Convert(source, eml, MailboxFormat.Eml).MessageCount);
        Assert.Equal(["Hello.eml", "Hello_2.eml", "Hello_2_2.eml", "Hello_3.eml", "hello_4.eml"], Directory.EnumerateFiles(Path.Combine(eml, "source")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("caf\u00e9", "cafe\u0301")]
    [InlineData("stra\u00dfe", "strasse")]
    [InlineData("\u6587", "\u6587")]
    public void Mbox_ToFiles_NamesOfTheFileSystem(string first, string second)
    {
        // The last subjects are 360 bytes in UTF-8, more than the 255 bytes of a name on Linux
        var longSubject = new string('\u6587', 120);
        string[] subjects = [first, second, longSubject, longSubject, "second"];
        var source = Path.Combine(_directory, "source");
        File.WriteAllText(source, string.Concat(subjects.Select(subject => CreateMboxMessage(subject, header: null))));
        foreach (var format in new[] { MailboxFormat.Eml, MailboxFormat.Msg })
        {
            var path = Path.Combine(_directory, format.ToString());
            var result = MailboxConverter.Convert(source, path, format);
            Assert.Empty(result.Errors);
            Assert.Equal(5, result.MessageCount);
            var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList();
            Assert.Equal(subjects.Order(StringComparer.Ordinal), files.Select(file => format is MailboxFormat.Eml ? MimeMessage.Load(file).Subject : MsgFile.Load(file).Subject).Order(StringComparer.Ordinal));
            Assert.All(files, file => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(file)), 1, 255));
        }
    }

    [Theory]
    [InlineData("Caf\u00e9", "Cafe\u0301")]
    [InlineData("stra\u00dfe", "strasse")]
    [InlineData("Projet", "PROJET")]
    [InlineData("a.b", "a_b")]
    public void Pst_FolderNames_AreNotMixed(string first, string second)
    {
        // The file system tells whether two names are the same: each folder has its own directory on all of them
        var pst = CreatePst([first], [second], [first, "Sub"], [second, "Sub"]);
        foreach (var format in new[] { MailboxFormat.Mbox, MailboxFormat.Maildir, MailboxFormat.Eml, MailboxFormat.Msg })
        {
            var path = Path.Combine(_directory, format.ToString());
            var result = MailboxConverter.Convert(pst, path, format);
            Assert.Empty(result.Errors);
            Assert.Equal(4, result.MessageCount);
            Assert.Equal(4, CountFoldersWithOneMessage(path, format));
        }
    }

    [Fact]
    public void Pst_LongFolderNames()
    {
        // 120 Chinese characters are 360 bytes, more than the 255 bytes of a name on Linux
        var chinese = new string('\u6587', 120);
        var pst = CreatePst([chinese + "1"], [chinese + "2"], [new string('a', 150), new string('b', 150), new string('c', 150)], [new string('a', 150), new string('b', 150), new string('d', 150)]);
        foreach (var options in new[] { new MailboxConversionOptions(), new MailboxConversionOptions { MaildirFolderNameEncoding = MaildirFolderNameEncoding.Utf8 } })
        {
            var path = Path.Combine(_directory, "maildir-" + options.MaildirFolderNameEncoding);
            var result = MailboxConverter.Convert(pst, path, MailboxFormat.Maildir, options);
            Assert.Empty(result.Errors);
            Assert.Equal(4, result.MessageCount);
            Assert.Equal(4, CountFoldersWithOneMessage(path, MailboxFormat.Maildir));
            Assert.All(Directory.EnumerateDirectories(path).Select(directory => Path.GetFileName(directory)), name => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(name), 1, 255));
        }
    }

    [Fact]
    public void Maildir_FolderNameEncoding()
    {
        var pst = CreatePst(["\u00c9t\u00e9"], ["\u00c9t\u00e9", "R&D"], ["Sent"]);
        var maildir = Path.Combine(_directory, "maildir");
        MailboxConverter.Convert(pst, maildir, MailboxFormat.Maildir);
        Assert.Equal(["&AMk-t&AOk-", "&AMk-t&AOk-.R&-D", "Sent"], GetFoldersWithMessages(maildir));

        // The names are decoded when the folder is read
        var eml = Path.Combine(_directory, "eml");
        MailboxConverter.Convert(maildir, eml, MailboxFormat.Eml);
        Assert.True(Directory.Exists(Path.Combine(eml, "\u00c9t\u00e9", "R&D")));

        var utf8 = Path.Combine(_directory, "utf8");
        var options = new MailboxConversionOptions { MaildirFolderNameEncoding = MaildirFolderNameEncoding.Utf8 };
        MailboxConverter.Convert(pst, utf8, MailboxFormat.Maildir, options);
        Assert.Equal(["Sent", "\u00c9t\u00e9", "\u00c9t\u00e9.R&D"], GetFoldersWithMessages(utf8));

        static IEnumerable<string> GetFoldersWithMessages(string path) => MaildirFolder.Open(path).EnumerateFolders().Where(folder => folder.Folder.EnumerateMessages().Any()).Select(folder => folder.Name);
    }

    [Theory]
    [InlineData("X-Mozilla-Status: 0008", true)]
    [InlineData("X-Mozilla-Status: 0009", true)]
    [InlineData("X-Mozilla-Status: 0001", false)]
    [InlineData("X-Mozilla-Status: 0000", false)]
    [InlineData(null, false)]
    public void Mbox_DeletedMessages(string? header, bool isDeleted)
    {
        var source = Path.Combine(_directory, "source");
        File.WriteAllText(source, CreateMboxMessage("Hello", header) + CreateMboxMessage("Other", header: null));
        foreach (var format in Enum.GetValues<MailboxFormat>())
        {
            var result = MailboxConverter.Convert(source, Path.Combine(_directory, format.ToString()), format);
            Assert.Equal(isDeleted ? 1 : 2, result.MessageCount);
            Assert.Equal(isDeleted ? 1 : 0, result.DeletedMessageCount);

            result = MailboxConverter.Convert(source, Path.Combine(_directory, format + "-all"), format, new MailboxConversionOptions { IncludeDeletedMessages = true });
            Assert.Equal(2, result.MessageCount);
            Assert.Equal(0, result.DeletedMessageCount);
        }
    }

    [Fact]
    public void Pst_ToMsg_KeepsEveryItem()
    {
        // As in an Outlook data file, the contacts, appointments and distribution lists are kept
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "java-libpst-dist-list.pst");
        var msg = Path.Combine(_directory, "msg");
        var result = MailboxConverter.Convert(pstPath, msg, MailboxFormat.Msg);
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.SkippedItemCount);
        Assert.Equal(DescribePst(pstPath, includeNonMail: true), DescribeMessageFiles(msg, "*.msg", path =>
        {
            var item = MsgFile.Load(path);
            return Normalize(item.Subject) + " " + item.MessageClass;
        }));
    }

    [Fact]
    public void Maildir_ToMsg_ReadFlags()
    {
        var root = MaildirFolder.Create(Path.Combine(_directory, "source"));
        root.AddMessage(CreateMessage("Read"), MaildirFlags.Seen);
        root.AddMessage(CreateMessage("Unread"));
        root.CreateFolder("Archive.2026").AddMessage(CreateMessage("Archived"));

        var msg = Path.Combine(_directory, "msg");
        MailboxConverter.Convert(root.FullPath, msg, MailboxFormat.Msg);
        Assert.Equal([("Read", true), ("Unread", false)], Directory.EnumerateFiles(Path.Combine(msg, "Inbox")).Select(path => MsgFile.Load(path)).Select(item => (item.Subject!, item.IsRead)).OrderBy(pair => pair.Item1, StringComparer.Ordinal));
        Assert.Equal("Archived", MsgFile.Load(Path.Combine(msg, "Archive", "2026", "Archived.msg")).Subject);
    }

    [Theory]
    [InlineData(MailboxFormat.Pst)]
    [InlineData(MailboxFormat.Mbox)]
    [InlineData(MailboxFormat.Maildir)]
    [InlineData(MailboxFormat.Eml)]
    [InlineData(MailboxFormat.Msg)]
    public void Pst_WithCyclicFolders(MailboxFormat format)
    {
        // The folder A/B has the subfolders of the parent of A: each folder is converted once
        var pstPath = Path.Combine(_directory, "cyclic.pst");
        File.WriteAllBytes(pstPath, MalformedFiles.PstWithCyclicFolders());
        var result = MailboxConverter.Convert(pstPath, Path.Combine(_directory, format is MailboxFormat.Pst ? "copy.pst" : "copy"), format);
        Assert.Equal(1, result.MessageCount);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("20260101T090000Z", "FREQ=DAILY;INTERVAL=134217728")]
    [InlineData("20260101T090000Z", "FREQ=YEARLY;INTERVAL=1073741824")]
    [InlineData("00010101T000000Z", "FREQ=WEEKLY;WKST=SU")]
    public void Mbox_InvitationWithUnsupportedRecurrence(string start, string rule)
    {
        // The recurrence that Outlook cannot represent does not stop the conversion of the mailbox
        var mboxPath = Path.Combine(_directory, "mbox");
        Directory.CreateDirectory(mboxPath);
        File.WriteAllText(Path.Combine(mboxPath, "Inbox"), "From - Thu Jan  1 09:00:00 2026\r\nSubject: First\r\n\r\nText\r\n\r\n"
            + "From - Thu Jan  1 09:00:00 2026\r\nSubject: Invitation\r\nMIME-Version: 1.0\r\nContent-Type: text/calendar; method=REQUEST\r\n\r\n"
            + $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:a\r\nSUMMARY:Invitation\r\nDTSTART:{start}\r\nRRULE:{rule}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n\r\n"
            + "From - Thu Jan  1 09:00:00 2026\r\nSubject: Last\r\n\r\nText\r\n");
        var msgPath = Path.Combine(_directory, "msg");
        var result = MailboxConverter.Convert(mboxPath, msgPath, MailboxFormat.Msg);
        Assert.Empty(result.Errors);
        Assert.Equal(3, result.MessageCount);
        var messages = Directory.EnumerateFiles(msgPath, "*.msg", SearchOption.AllDirectories).Select(path => MsgFile.Load(path)).OrderBy(message => message.Subject, StringComparer.Ordinal).ToList();
        Assert.Equal(["First", "Invitation", "Last"], messages.Select(message => message.Subject));
        Assert.Null(Assert.IsType<MapiMeetingMessage>(messages[1]).GetRecurrence());
    }

    [Fact]
    public void InvalidPaths()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "TestData", "Mailbox", "mboxrd.mbox");
        var existing = Path.Combine(_directory, "existing");
        File.WriteAllText(existing, "x");
        Assert.Throws<IOException>(() => MailboxConverter.Convert(source, existing, MailboxFormat.Maildir));
        Assert.Throws<InvalidOperationException>(() => MailboxConverter.Convert(existing, Path.Combine(_directory, "out"), MailboxFormat.Maildir));
        Assert.Null(MailboxConverter.DetectFormat(Path.Combine(_directory, "missing")));
        Assert.Equal(MailboxFormat.Mbox, MailboxConverter.DetectFormat(source));
        Assert.Equal(MailboxFormat.Pst, MailboxConverter.DetectFormat(Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "libyal-outlook.pst")));
    }

    /// <summary>Creates an Outlook data file with a message in each folder.</summary>
    private string CreatePst(params string[][] folders)
    {
        var path = Path.Combine(_directory, "source.pst");
        using var writer = PstWriter.Create(path);
        var created = new Dictionary<string, PstWriterFolder>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            var current = writer.RootFolder;
            for (var i = 0; i < folder.Length; i++)
            {
                var key = string.Join('/', folder[..(i + 1)]);
                if (!created.TryGetValue(key, out var child))
                {
                    child = current.CreateFolder(folder[i]);
                    created[key] = child;
                }

                current = child;
            }

            current.AddItem(EmailMessage.FromMime(CreateMessage("Message")).ToMapiBuilder());
        }

        writer.Complete();
        return path;
    }

    private static int CountFoldersWithOneMessage(string path, MailboxFormat format) => format switch
    {
        MailboxFormat.Mbox => Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count(file => MboxReader.ReadMessages(file).Count() == 1),
        MailboxFormat.Maildir => MaildirFolder.Open(path).EnumerateFolders().Count(folder => folder.Folder.EnumerateMessages().Count() == 1),
        _ => Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Count(directory => Directory.EnumerateFiles(directory).Count() == 1),
    };

    private static string CreateMboxMessage(string subject, string? header) =>
        "From alice@example.com Thu Jan  1 00:00:00 2026\n" + (header is null ? "" : header + "\n") + "From: alice@example.com\nSubject: " + subject + "\n\n" + subject + "\n\n";

    private static List<(string Subject, bool Seen)> DescribeSeen(MaildirFolder folder) =>
        [.. folder.EnumerateMessages().Select(message => (message.Load().Subject!, message.Flags.HasFlag(MaildirFlags.Seen))).OrderBy(pair => pair.Item1, StringComparer.Ordinal)];

    private static List<string> DescribeContainerClasses(PstFolder folder, string path)
    {
        var result = new List<string>();
        foreach (var child in folder.Folders.Where(child => !child.IsSearchFolder))
        {
            var childPath = path + "/" + child.DisplayName;
            if (!string.IsNullOrEmpty(child.ContainerClass))
            {
                result.Add(childPath + " " + child.ContainerClass);
            }

            result.AddRange(DescribeContainerClasses(child, childPath));
        }

        return result;
    }

    private static MimeMessage CreateMessage(string subject) =>new EmailMessage { Subject = subject, From = new MailboxAddress("Alice", "alice@example.com"), TextBody = subject }.ToMime();

    // The messages of each folder, by subject, of the items that are emails
    private static List<string> DescribePst(string path, bool includeNonMail)
    {
        var result = new List<string>();
        using var file = PstFile.Open(path);
        void Walk(PstFolder folder, string name)
        {
            if (folder.IsSearchFolder)
            {
                return;
            }

            foreach (var item in folder.EnumerateItems())
            {
                if (includeNonMail || item.GetType() == typeof(MapiMessage) || item is MapiMeetingMessage)
                {
                    result.Add(name + ": " + Normalize(item.Subject) + (includeNonMail ? " " + item.MessageClass : ""));
                }
            }

            foreach (var child in folder.Folders)
            {
                Walk(child, name.Length == 0 ? child.DisplayName! : name + "/" + child.DisplayName);
            }
        }

        var root = file.Store.IpmSubtree ?? file.RootFolder;
        foreach (var item in root.EnumerateItems())
        {
            if (includeNonMail || item.GetType() == typeof(MapiMessage) || item is MapiMeetingMessage)
            {
                result.Add("Inbox: " + Normalize(item.Subject) + (includeNonMail ? " " + item.MessageClass : ""));
            }
        }

        foreach (var child in root.Folders)
        {
            Walk(child, child.DisplayName!);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static List<string> DescribeMbox(string directory)
    {
        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var folder = Path.GetRelativePath(directory, file).Replace(".sbd" + Path.DirectorySeparatorChar, "/", StringComparison.Ordinal);
            foreach (var message in MboxReader.ReadMessages(file))
            {
                result.Add(folder + ": " + Normalize(message.Message.Subject));
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    // The messages of each folder of a directory of message files: a subdirectory per folder
    private static List<string> DescribeMessageFiles(string directory, string pattern, Func<string, string> describe)
    {
        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
        {
            var folder = Path.GetRelativePath(directory, Path.GetDirectoryName(file)!).Replace(Path.DirectorySeparatorChar, '/');
            result.Add(folder + ": " + describe(file));
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static List<string> DescribeMaildir(string path)
    {
        var root = MaildirFolder.Open(path);
        var result = root.EnumerateMessages().Select(message => "Inbox: " + Normalize(message.Load().Subject)).ToList();
        foreach (var (name, folder) in root.EnumerateFolders())
        {
            result.AddRange(folder.EnumerateMessages().Select(message => name.Replace('.', '/') + ": " + Normalize(message.Load().Subject)));
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    // A subject read back from a MIME header has its whitespace folded
    private static string Normalize(string? subject) => string.Join(' ', (subject ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
