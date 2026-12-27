using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Email.Fuzz;
using Meziantou.Framework.Email.Internals.Cfb;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Reads the .msg files of TestData/Msg and the files the writer writes.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
public sealed class MsgFileTests
{
    static MsgFileTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static TheoryData<string> Files => [.. Directory.EnumerateFiles(GetPath(""), "*.msg").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Msg", fileName);

    [Theory]
    [MemberData(nameof(Files))]
    public void Rewritten_ReadsTheSame(string fileName)
    {
        // The library writes the item it read, and reads the file it writes as the original file
        var item = MsgFile.Load(File.ReadAllBytes(GetPath(fileName)));
        var bytes = MsgFile.ToByteArray(MapiMessageBuilder.FromMessage(item));
        Assert.Equal(Describe(item), Describe(MsgFile.Load(bytes)));
    }

    [Fact]
    public void TypedItems()
    {
        var appointment = Assert.IsType<MapiAppointment>(MsgFile.Load(GetPath("poi-msgClassAppointment.msg")));
        Assert.NotNull(appointment.Start);
        Assert.True(appointment.End >= appointment.Start);

        var contact = Assert.IsType<MapiContact>(MsgFile.Load(GetPath("poi-msgClassContact.msg")));
        Assert.False(string.IsNullOrEmpty(contact.DisplayName));

        Assert.IsType<MapiTask>(MsgFile.Load(GetPath("poi-msgClassTask.msg")));
    }

    [Fact]
    public void NamesOfRecipients_UseTheCodePageOfTheMessage()
    {
        // An ANSI file in the code page 950 (Traditional Chinese): the recipient is the sender
        var message = MsgFile.Load(GetPath("poi-chinese-traditional.msg"));
        Assert.Equal("Tests Chang@FT (張毓倫)", message.SenderName);
        Assert.Equal(message.SenderName, message.Recipients.Single().DisplayName);
    }

    [Fact]
    public void NamedProperties_AreRead()
    {
        // The categories are a multi-valued named property (PS_PUBLIC_STRINGS, "Keywords")
        var message = MsgFile.Load(GetPath("poi-keywords.msg"));
        Assert.NotEmpty(message.Categories);
    }

    [Fact]
    public void Save_Snippet()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".msg");
        try
        {
            #region MsgFile_Save
            var message = new MapiMessageBuilder
            {
                Subject = "Quarterly report",
                Body = "The report is attached.",
                SenderName = "Alice",
                SenderEmailAddress = "alice@example.com",
                SenderAddressType = "SMTP",
            };
            message.Recipients.Add(new MapiRecipientBuilder("Bob", "bob@example.com"));
            message.Attachments.Add(MapiAttachmentBuilder.FromContent("report.csv", "Quarter,Total\nQ1,42\n"u8.ToArray(), "text/csv"));
            MsgFile.Save(message, path);

            var item = MsgFile.Load(path);
            Assert.Equal("Quarterly report", item.Subject);
            Assert.Equal("bob@example.com", item.Recipients.Single().EmailAddress);
            Assert.Equal("report.csv", item.Attachments.Single().Name);
            #endregion
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Template_RoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".oft");
        try
        {
            #region MsgFile_Template
            var template = new MapiMessageBuilder
            {
                Subject = "Weekly status",
                Body = "Done:\r\nNext:\r\n",
            };
            MsgFile.Save(template, path, template: true);

            var bytes = File.ReadAllBytes(path);
            Assert.True(MsgFile.IsTemplate(bytes));
            Assert.Equal(EmailFileFormat.OutlookTemplate, EmailFormatDetector.Detect(bytes));
            Assert.Equal("Weekly status", MsgFile.Load(bytes).Subject);
            #endregion
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void File_IsNotTemplate(string fileName)
    {
        var bytes = File.ReadAllBytes(GetPath(fileName));
        Assert.False(MsgFile.IsTemplate(bytes));
        Assert.Equal(EmailFileFormat.Msg, EmailFormatDetector.Detect(bytes));
    }

    [Fact]
    public void Writer_ClassIdentifier()
    {
        // [MS-OXMSG]: the root storage of an .msg file has the class identifier CLSID_MailMessage, as Outlook writes it
        var bytes = MsgFile.ToByteArray(new MapiMessageBuilder { Subject = "x" });
        var file = Meziantou.Framework.Email.Internals.Cfb.CompoundFile.Read(bytes, maxStreamSize: 0);
        Assert.Equal(new Guid("00020D0B-0000-0000-C000-000000000046"), file.Root.Clsid);
        Assert.False(MsgFile.IsTemplate(bytes));
    }

    [Fact]
    public void PstItem_ToMsg()
    {
        var pstPath = Path.Combine(AppContext.BaseDirectory, "TestData", "Pst", "libyal-outlook.pst");
        var msgPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".msg");
        try
        {
            #region MsgFile_FromPst
            using (var file = PstFile.Open(pstPath))
            {
                var item = file.GetFolder("Inbox")!.EnumerateItems().First();
                MsgFile.Save(MapiMessageBuilder.FromMessage(item), msgPath);
            }

            var message = MsgFile.Load(msgPath);
            Assert.Equal("Welcome to Microsoft Office Outlook 2003", message.Subject);
            Assert.HasCount(11, message.Attachments);
            #endregion
        }
        finally
        {
            File.Delete(msgPath);
        }
    }

    [Fact]
    public void EmbeddedMessages_RoundTrip()
    {
        var inner = new MapiMessageBuilder { Subject = "Inner", Body = "The forwarded message" };
        inner.Attachments.Add(MapiAttachmentBuilder.FromContent("inner.txt", "inner"u8.ToArray()));
        var middle = new MapiMessageBuilder { Subject = "Middle" };
        middle.Attachments.Add(MapiAttachmentBuilder.FromMessage(inner));
        var outer = new MapiMessageBuilder { Subject = "Outer", Body = new string('x', 10_000) };
        outer.Attachments.Add(MapiAttachmentBuilder.FromMessage(middle));
        outer.Attachments.Add(MapiAttachmentBuilder.FromContent("large.bin", RandomNumberGenerator.GetBytes(100_000)));
        outer.Categories = ["Red", "Blue"];

        var bytes = MsgFile.ToByteArray(outer);
        var message = MsgFile.Load(bytes);
        Assert.Equal(["Red", "Blue"], message.Categories);
        Assert.Equal(new string('x', 10_000), message.Body);
        var middleMessage = message.Attachments[0].GetEmbeddedMessage()!;
        Assert.Equal("Middle", middleMessage.Subject);
        var innerMessage = middleMessage.Attachments[0].GetEmbeddedMessage()!;
        Assert.Equal("Inner", innerMessage.Subject);
        Assert.Equal("inner"u8.ToArray(), innerMessage.Attachments[0].GetContent());
        Assert.HasCount(100_000, message.Attachments[1].GetContent());
    }

    [Fact]
    public void EmbeddedMessages_DepthLimit()
    {
        var message = new MapiMessageBuilder { Subject = "0" };
        var current = message;
        for (var i = 1; i <= 5; i++)
        {
            var child = new MapiMessageBuilder { Subject = i.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            current.Attachments.Add(MapiAttachmentBuilder.FromMessage(child));
            current = child;
        }

        var item = MsgFile.Load(MsgFile.ToByteArray(message), new PstReadOptions { MaxEmbeddedMessageDepth = 3 });
        var embedded = item.Attachments[0].GetEmbeddedMessage()!.Attachments[0].GetEmbeddedMessage()!.Attachments[0].GetEmbeddedMessage()!;
        Assert.Equal("3", embedded.Subject);
        Assert.Throws<EmailResourceLimitException>(() => embedded.Attachments[0].GetEmbeddedMessage());
    }

    [Fact]
    public void EmbeddedMessages_CountLimit()
    {
        var message = new MapiMessageBuilder { Subject = "outer" };
        for (var i = 0; i < 3; i++)
        {
            var child = new MapiMessageBuilder { Subject = "child" };
            child.Attachments.Add(MapiAttachmentBuilder.FromMessage(new MapiMessageBuilder { Subject = "inner" }));
            message.Attachments.Add(MapiAttachmentBuilder.FromMessage(child));
        }

        // 3 messages that each have a message. A message that is read again is not counted again.
        var bytes = MsgFile.ToByteArray(message);
        var item = MsgFile.Load(bytes, new PstReadOptions { MaxEmbeddedMessageCount = 6 });
        Assert.HasCount(3, MapiMessageBuilder.FromMessage(item).Attachments);
        Assert.HasCount(3, MapiMessageBuilder.FromMessage(item).Attachments);
        Assert.HasCount(3, EmailMessage.FromMapi(item).Attachments);

        item = MsgFile.Load(bytes, new PstReadOptions { MaxEmbeddedMessageCount = 5 });
        Assert.Throws<EmailResourceLimitException>(() => MapiMessageBuilder.FromMessage(item));
    }

    [Fact]
    public void CompoundFile_StoragesWithTheSameChildren_Throws()
    {
        // 2^30 messages in a small file
        var item = MsgFile.Load(MalformedFiles.MsgWithSharedStorages(30));
        Assert.Throws<InvalidEmailDataException>(() => MapiMessageBuilder.FromMessage(item));

        item = MsgFile.Load(MalformedFiles.MsgWithSharedStorages(30));
        Assert.Throws<InvalidEmailDataException>(() => EmailMessage.FromMapi(item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NamedProperties_SharedNames(bool overlap)
    {
        // The names of the 7,000 entries would need 100 MB when each one is decoded
        var bytes = MalformedFiles.MsgWithSharedNames(count: 7000, nameLength: 4000, overlap);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("a", MsgFile.Load(bytes).Subject);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000_000);
    }

    /// <summary>[MS-OXMSG] 2.4.2.2: the size of a string is the size of its stream plus the size of a terminator that is not in the stream, and the reserved field of an embedded message is 1.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void PropertyStream_SizesAndReserved(string fileName)
    {
        var original = File.ReadAllBytes(GetPath(fileName));

        // This file has the terminators in its streams
        if (fileName is not "poi-simple_test_msg.msg")
        {
            AssertPropertyStreams(CompoundFile.Read(original, long.MaxValue).Root, headerSize: 32);
        }

        var written = MsgFile.ToByteArray(MapiMessageBuilder.FromMessage(MsgFile.Load(original)));
        Assert.True(AssertPropertyStreams(CompoundFile.Read(written, long.MaxValue).Root, headerSize: 32) > 0);
    }

    [Fact]
    public void PropertyStream_EmptyString()
    {
        // Outlook does not open a file with an empty stream for a string
        var root = CompoundFile.Read(MsgFile.ToByteArray(new MapiMessageBuilder { Subject = "a", Body = "" }), long.MaxValue).Root;
        Assert.Equal(new byte[2], root.GetChild("__substg1.0_1000001F")!.ReadStream());
        Assert.Equal("", MsgFile.Load(MsgFile.ToByteArray(new MapiMessageBuilder { Subject = "a", Body = "" })).Body);
        AssertPropertyStreams(root, headerSize: 32);
    }

    /// <summary>Checks the property streams of an object and of the objects it contains, and returns the number of strings.</summary>
    private static int AssertPropertyStreams(CfbEntry storage, int headerSize)
    {
        var count = 0;
        var properties = storage.GetChild("__properties_version1.0")!.ReadStream();
        for (var offset = headerSize; offset + 16 <= properties.Length; offset += 16)
        {
            var tag = BitConverter.ToUInt32(properties, offset);
            var size = BitConverter.ToInt32(properties, offset + 8);
            var type = (MapiPropertyType)(tag & 0xFFFF);
            var stream = storage.GetChild("__substg1.0_" + tag.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
            if (type is MapiPropertyType.Unicode or MapiPropertyType.String8)
            {
                Assert.Equal(size, stream!.ReadStream().Length + (type is MapiPropertyType.Unicode ? 2 : 1));
                count++;
            }
            else if (type is MapiPropertyType.ObjectReference)
            {
                Assert.Equal(1, BitConverter.ToInt32(properties, offset + 12));
            }
        }

        foreach (var child in storage.Children.Values.Where(child => child.IsStorage && child.Name != "__nameid_version1.0"))
        {
            count += AssertPropertyStreams(child, child.Name.StartsWith("__substg1.0_", StringComparison.Ordinal) ? 24 : 8);
        }

        return count;
    }

    [Fact]
    public void CompoundFile_InvalidMiniStreamCutoff_Throws()
    {
        var bytes = MsgFile.ToByteArray(new MapiMessageBuilder { Subject = "a" });
        Assert.Equal(4096, BitConverter.ToInt32(bytes, 56));
        BitConverter.GetBytes(int.MaxValue).CopyTo(bytes, 56);
        Assert.Throws<InvalidEmailDataException>(() => MsgFile.Load(bytes));
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(1_000)]
    public void CompoundFile_StreamsWithTheSameSectors_Throws(int size)
    {
        // The content of an attachment can be read again, and the one of another attachment is not in the same sectors
        var attachments = MsgFile.Load(MalformedFiles.MsgWithSharedContent(count: 3, size)).Attachments;
        Assert.Equal(new byte[size], attachments[0].GetContent());
        Assert.Equal(new byte[size], attachments[0].GetContent());
        Assert.Throws<InvalidEmailDataException>(() => attachments[1].GetContent());
        Assert.Throws<InvalidEmailDataException>(() => EmailMessage.FromMapi(MsgFile.Load(MalformedFiles.MsgWithSharedContent(count: 3, size))));
    }

    [Fact]
    public void CompoundFile_StreamLargerThanTheMiniStream_Throws()
    {
        var root = new CfbWriterStorage("Root Entry");
        root.AddStream("small", [1, 2, 3]);
        using var stream = new MemoryStream();
        CompoundFileWriter.Write(root, stream);
        var bytes = stream.ToArray();

        // The entry of the stream is after the one of the root storage: its size is at the offset 120
        var directory = (BitConverter.ToInt32(bytes, 48) + 1) * 512;
        Assert.Equal(3, BitConverter.ToInt32(bytes, directory + 128 + 120));
        BitConverter.GetBytes(4000).CopyTo(bytes, directory + 128 + 120);
        var entry = CompoundFile.Read(bytes, long.MaxValue).Root.GetChild("small")!;
        Assert.Throws<InvalidEmailDataException>(() => entry.ReadStream());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70_000)]
    public void BodyHtml_OfCopiedMessage(int padding)
    {
        // A value larger than 64 KB is copied from the source when the copy is written
        var html = "caf\u00E9" + new string('x', padding);
        var message = new MapiMessageBuilder { Subject = "a" };
        message.Properties.Set(new MapiPropertyTag(0x3FDE, MapiPropertyType.Integer32), 1252);
        message.Properties.Set(new MapiPropertyTag(0x1013, MapiPropertyType.Binary), Encoding.Latin1.GetBytes(html));
        Assert.Equal(html, message.BodyHtml);

        var copy = MapiMessageBuilder.FromMessage(MsgFile.Load(MsgFile.ToByteArray(message)));
        Assert.Equal(html, copy.BodyHtml);
        Assert.Equal(Encoding.Latin1.GetBytes(html), Assert.IsType<byte[]>(copy.Properties.Get(0x1013)));
        Assert.Equal(html, MsgFile.Load(MsgFile.ToByteArray(copy)).BodyHtml);

        copy.BodyHtml = "\u3053";
        Assert.Equal("\u3053", copy.BodyHtml);
    }

    [Fact]
    public void NotAnMsgFile_Throws()
    {
        Assert.Throws<InvalidEmailDataException>(() => MsgFile.Load("not a compound file"u8.ToArray()));
        Assert.Throws<InvalidEmailDataException>(() => MsgFile.Load(File.ReadAllBytes(GetPath("poi-quick.msg")).AsMemory(0, 1024)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 50)]
    [InlineData(3, 400)]
    public void CompoundFile_WrittenFile_ReadsTheSame(int seed, int entryCount)
    {
        // Nested storages and streams of every size class: empty, in the mini stream, in sectors
        var random = new Random(seed);
        var root = new CfbWriterStorage("Root Entry");
        var storages = new List<CfbWriterStorage> { root };
        for (var i = 0; i < entryCount; i++)
        {
            var parent = storages[random.Next(storages.Count)];
            var name = "e" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + new string('x', random.Next(20));
            if (random.Next(4) == 0)
            {
                storages.Add(parent.AddStorage(name));
            }
            else
            {
                var data = new byte[random.Next(3) switch { 0 => 0, 1 => random.Next(1, 4096), _ => random.Next(4096, 20_000) }];
                random.NextBytes(data);
                parent.AddStream(name, data);
            }
        }

        using var stream = new MemoryStream();
        CompoundFileWriter.Write(root, stream);
        var bytes = stream.ToArray();

        AssertSameContent(root, Internals.Cfb.CompoundFile.Read(bytes, long.MaxValue).Root);
    }

    [Fact]
    public void CompoundFile_LargeFile_UsesTheDifat()
    {
        // 8 MB of sectors need more than the 109 FAT sectors the header lists
        var root = new CfbWriterStorage("Root Entry");
        var data = new byte[8 * 1024 * 1024];
        new Random(4).NextBytes(data);
        root.AddStream("large", data);
        root.AddStream("small", [1, 2, 3]);
        using var stream = new MemoryStream();
        CompoundFileWriter.Write(root, stream);
        var bytes = stream.ToArray();
        Assert.NotEqual(0xFFFFFFFE, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(68)));

        AssertSameContent(root, Internals.Cfb.CompoundFile.Read(bytes, long.MaxValue).Root);
    }

    private static void AssertSameContent(CfbWriterStorage expected, Internals.Cfb.CfbEntry actual)
    {
        var names = expected.Storages.Select(storage => storage.Name).Concat(expected.Streams.Select(stream => stream.Name)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(names, actual.Children.Keys.Order(StringComparer.Ordinal).ToList());
        foreach (var (name, data) in expected.Streams)
        {
            Assert.Equal(data, actual.GetChild(name)!.ReadStream());
        }

        foreach (var storage in expected.Storages)
        {
            AssertSameContent(storage, actual.GetChild(storage.Name)!);
        }
    }

    internal static List<string> Describe(MapiMessage message)
    {
        var result = new List<string>
        {
            "class: " + message.MessageClass,
            "subject: " + message.Subject,
            "sender: " + message.SenderName + " <" + message.SenderEmailAddress + ">",
            "body: " + Normalize(message.Body),
            "html: " + Normalize(message.BodyHtml),
        };

        foreach (var recipient in message.Recipients)
        {
            result.Add($"recipient: {recipient.RecipientType} {recipient.DisplayName} <{recipient.EmailAddress}>");
        }

        foreach (var attachment in message.Attachments)
        {
            result.Add(attachment.GetEmbeddedMessage() is { } embedded
                ? "message: " + string.Join(" | ", Describe(embedded))
                : $"attachment: {attachment.Name} {Hash(attachment.GetContent())}");
        }

        return result;
    }

    [Theory]
    [InlineData(2958465.9999999995)]
    [InlineData(2958466)]
    [InlineData(-657435)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_FloatingTimeOutOfRange_ReturnsMinValue(double value)
    {
        var data = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleLittleEndian(data, value);

        Assert.Equal(DateTime.MinValue, Internals.Ltp.PropertyValueCodec.Decode(MapiPropertyType.FloatingTime, data, Encoding.Latin1));
    }

    [Fact]
    public void Decode_FloatingTimeLastMillisecond()
    {
        var data = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleLittleEndian(data, 2958465.99999);

        Assert.Equal(DateTime.FromOADate(2958465.99999), Internals.Ltp.PropertyValueCodec.Decode(MapiPropertyType.FloatingTime, data, Encoding.Latin1));
    }

    private static string? Normalize(string? text) => string.IsNullOrEmpty(text) ? null : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\0', '\n', ' ');

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..16];
}
