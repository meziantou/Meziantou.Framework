using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Email.Internals.Tnef;

namespace Meziantou.Framework.Email.Tests;

/// <summary>Reads the TNEF streams of TestData/Tnef and the streams the writer writes.</summary>
public sealed class TnefFileTests
{
    static TnefFileTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static TheoryData<string> Files => [.. Directory.EnumerateFiles(GetPath(""), "*.dat").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Tnef", fileName);

    [Theory]
    [MemberData(nameof(Files))]
    public void Rewritten_ReadsTheSame(string fileName)
    {
        var item = TnefFile.Load(File.ReadAllBytes(GetPath(fileName)));
        var bytes = TnefFile.ToByteArray(MapiMessageBuilder.FromMessage(item));
        Assert.Equal(Describe(item), Describe(TnefFile.Load(bytes)));
    }

    [Theory]
    [MemberData(nameof(MsgFileTests.Files), MemberType = typeof(MsgFileTests))]
    public void MsgItem_ToTnef(string fileName)
    {
        // The items of .msg files, with their recipients, attachments, embedded messages and named properties, written as TNEF streams
        var item = MsgFile.Load(MsgFileTests.GetPath(fileName));
        var bytes = TnefFile.ToByteArray(MapiMessageBuilder.FromMessage(item));
        var copy = TnefFile.Load(bytes);
        Assert.Equal(item.GetType(), copy.GetType());
        Assert.Equal(MsgFileTests.Describe(item), MsgFileTests.Describe(copy));
        Assert.Equal(item.Categories, copy.Categories);
        Assert.Equal(item.Properties.Count(property => property.NamedProperty is not null), copy.Properties.Count(property => property.NamedProperty is not null));
    }

    [Fact]
    public void Load_Snippet()
    {
        var path = GetPath("poi-quick-winmail.dat");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            #region TnefFile_Load
            var message = TnefFile.Load(path);

            // The class of the old versions of Microsoft Mail (IPM.Microsoft Mail.Note) is read as its MAPI class
            Assert.Equal("IPM.Note", message.MessageClass);
            foreach (var attachment in message.Attachments)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, Path.GetFileName(attachment.Name ?? "attachment")), attachment.GetContent());
            }
            #endregion

            Assert.Equal(["quick.doc", "quick.html", "quick.pdf", "quick.txt", "quick.xml"], directory.EnumerateFiles().Select(file => file.Name).Order(StringComparer.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Save_Snippet()
    {
        #region TnefFile_Save
        var message = new MapiMessageBuilder
        {
            Subject = "Meeting notes",
            Body = "The notes are attached.",
            SenderName = "Alice",
            SenderEmailAddress = "alice@example.com",
            SenderAddressType = "SMTP",
        };
        message.Recipients.Add(new MapiRecipientBuilder("Bob", "bob@example.com"));
        message.Attachments.Add(MapiAttachmentBuilder.FromContent("notes.txt", "Notes"u8.ToArray(), "text/plain"));
        var winmail = TnefFile.ToByteArray(message);

        var item = TnefFile.Load(winmail);
        Assert.Equal("Meeting notes", item.Subject);
        Assert.Equal("notes.txt", item.Attachments.Single().Name);
        #endregion
    }

    [Fact]
    public void MimeMessage_WithWinmailDat()
    {
        var mime = new MimeMessage { Subject = "Forwarded by Exchange" };
        var body = new MimeMultipart("mixed");
        var text = new MimePart();
        text.SetText("See the attachments.");
        body.Parts.Add(text);
        var winmail = new MimePart
        {
            ContentType = new MimeContentType("application", "ms-tnef"),
            ContentDisposition = new MimeContentDisposition(MimeContentDisposition.Attachment) { FileName = "winmail.dat" },
        };
        winmail.SetContent(File.ReadAllBytes(GetPath("poi-quick-winmail.dat")));
        body.Parts.Add(winmail);
        mime.Body = body;

        #region EmailMessage_Tnef
        // The winmail.dat attachment is replaced by the attachments of the Outlook item it contains
        var email = EmailMessage.FromMime(MimeMessage.Load(mime.ToByteArray()));
        Assert.Equal(["quick.doc", "quick.html", "quick.pdf", "quick.txt", "quick.xml"], email.Attachments.Select(attachment => attachment.FileName).Order(StringComparer.Ordinal));
        #endregion

        Assert.Equal("See the attachments.", email.TextBody?.TrimEnd());

        // A malformed stream is kept as an attachment
        winmail.SetContent("not a TNEF stream"u8.ToArray());
        Assert.Equal("winmail.dat", EmailMessage.FromMime(mime).Attachments.Single().FileName);
    }

    [Fact]
    public void EmbeddedMessages_RoundTrip()
    {
        var inner = new MapiMessageBuilder { Subject = "Inner", Body = "The forwarded message" };
        inner.Attachments.Add(MapiAttachmentBuilder.FromContent("inner.txt", "inner"u8.ToArray()));
        var outer = new MapiMessageBuilder { Subject = "Outer", Body = "Body", Categories = ["Red", "Blue"] };
        outer.Attachments.Add(MapiAttachmentBuilder.FromMessage(inner));
        outer.Attachments.Add(MapiAttachmentBuilder.FromContent("data.bin", RandomNumberGenerator.GetBytes(10_001)));

        var bytes = TnefFile.ToByteArray(outer);
        var message = TnefFile.Load(bytes);
        Assert.Equal(["Red", "Blue"], message.Categories);
        var embedded = message.Attachments[0].GetEmbeddedMessage()!;
        Assert.Equal("Inner", embedded.Subject);
        Assert.Equal("inner"u8.ToArray(), embedded.Attachments.Single().GetContent());
        Assert.HasCount(10_001, message.Attachments[1].GetContent());
        Assert.Throws<EmailResourceLimitException>(() => TnefFile.Load(bytes, new PstReadOptions { MaxEmbeddedMessageDepth = 0 }).Attachments[0].GetEmbeddedMessage());
    }

    [Fact]
    public void TypedItems_RoundTrip()
    {
        var contact = new MapiContactBuilder { GivenName = "Bob", Surname = "Smith", Email1Address = "bob@example.com" };
        var copy = Assert.IsType<MapiContact>(TnefFile.Load(TnefFile.ToByteArray(contact)));
        Assert.Equal("Bob", copy.GivenName);
        Assert.Equal("bob@example.com", copy.Email1Address);
    }

    [Fact]
    public void InvalidStreams_Throw()
    {
        var bytes = File.ReadAllBytes(GetPath("poi-quick-winmail.dat"));
        Assert.Throws<InvalidEmailDataException>(() => TnefFile.Load("not a TNEF stream"u8));
        Assert.Throws<InvalidEmailDataException>(() => TnefFile.Load(bytes.AsSpan(0, bytes.Length / 2)));

        // A modified byte breaks the checksum of its attribute
        bytes[100] ^= 0xFF;
        Assert.Throws<InvalidEmailDataException>(() => TnefFile.Load(bytes));
        _ = TnefFile.Load(bytes, new PstReadOptions { VerifyChecksums = false });
    }

    [Fact]
    public void RepeatedAttributes_FirstWins()
    {
        // The number of attributes is large enough that a comparison of each attribute with all the others takes minutes
        var attributes = Enumerable.Range(0, 100_000).Select(i => (TnefAttributes.Body, Encoding.ASCII.GetBytes(i == 0 ? "first" : "other")));
        var message = TnefFile.Load(CreateStream([.. attributes]), new PstReadOptions { VerifyChecksums = false });
        Assert.Equal("first", message.Body);
    }

    [Fact]
    public void Property_WinsOverAttribute()
    {
        var subject = Encoding.Unicode.GetBytes("property");
        byte[] properties = [1, 0, 0, 0, 0x1F, 0x00, 0x37, 0x00, 1, 0, 0, 0, .. BitConverter.GetBytes(subject.Length), .. subject];
        var bytes = CreateStream((TnefAttributes.Subject, "attribute"u8.ToArray()), (TnefAttributes.MessageProperties, properties), (TnefAttributes.Body, "body"u8.ToArray()));
        var message = TnefFile.Load(bytes, new PstReadOptions { VerifyChecksums = false });
        Assert.Equal("property", message.Subject);
        Assert.Equal("body", message.Body);
    }

    [Fact]
    public void DefaultCodePage_IsUsedWithoutOemCodepage()
    {
        var bytes = CreateStream((TnefAttributes.Subject, [0xCF, 0xF0, 0xE8]));
        Assert.Equal("\u041F\u0440\u0438", TnefFile.Load(bytes, new PstReadOptions { VerifyChecksums = false, DefaultCodePage = 1251 }).Subject);
    }

    [Fact]
    public void EmbeddedMessages_OtherObjectsAreNotCounted()
    {
        var message = new MapiMessageBuilder { Subject = "Parent" };
        foreach (var name in new[] { "Object", "Message" })
        {
            message.Attachments.Add(new MapiAttachmentBuilder { FileName = name, EmbeddedMessage = new MapiMessageBuilder { Subject = name } });
        }

        // The first attachment has the interface of another object: two bytes are swapped, so that the checksum does not change
        var bytes = TnefFile.ToByteArray(message);
        var index = bytes.AsSpan().IndexOf(TnefAttributes.MessageInterface.ToByteArray());
        Assert.NotEqual(-1, index);
        (bytes[index], bytes[index + 1]) = (bytes[index + 1], bytes[index]);

        var item = TnefFile.Load(bytes, new PstReadOptions { MaxEmbeddedMessageCount = 1 });
        Assert.HasCount(2, item.Attachments);
        Assert.Null(item.Attachments[0].GetEmbeddedMessage());
        Assert.Null(item.Attachments[0].GetEmbeddedMessage());
        var embedded = item.Attachments[1].GetEmbeddedMessage();
        Assert.Equal("Message", embedded?.Subject);
        Assert.Same(embedded, item.Attachments[1].GetEmbeddedMessage());
    }

    /// <summary>Creates a stream with attributes of the message, without their checksums.</summary>
    private static byte[] CreateStream(params (uint Id, byte[] Value)[] attributes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(TnefAttributes.Signature);
        writer.Write((ushort)1);
        foreach (var (id, value) in attributes)
        {
            writer.Write(TnefAttributes.MessageLevel);
            writer.Write(id);
            writer.Write(value.Length);
            writer.Write(value);
            writer.Write((ushort)0);
        }

        return stream.ToArray();
    }

    private static List<string> Describe(MapiMessage message)
    {
        var result = new List<string>
        {
            "subject: " + message.Subject,
            "body: " + Normalize(message.Body),
        };

        foreach (var attachment in message.Attachments.Where(attachment => !attachment.IsEmbeddedMessage).OrderBy(attachment => attachment.Name, StringComparer.Ordinal))
        {
            result.Add($"attachment: {attachment.Name} {Hash(attachment.GetContent())}");
        }

        return result;
    }

    private static string? Normalize(string? text) => string.IsNullOrEmpty(text) ? null : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\0', '\n', ' ');

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..16];
}
