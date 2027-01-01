namespace Meziantou.Framework.Email.Tests;

public sealed class EmailMessageTests
{
    [Fact]
    public void Convert_Snippet()
    {
        var pstPath = PstOracleTests.GetPath("libyal-outlook.pst");
        var emlPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".eml");
        try
        {
            #region EmailMessage_Convert
            // An item of an Outlook data file, saved as an .eml file
            using (var file = PstFile.Open(pstPath))
            {
                var item = file.GetFolder("Inbox")!.EnumerateItems().First();
                EmailMessage.FromMapi(item).ToMime().WriteTo(emlPath);
            }

            // The .eml file, read back
            var email = EmailMessage.FromMime(MimeMessage.Load(emlPath));
            Assert.Equal("Welcome to Microsoft Office Outlook 2003", email.Subject);
            Assert.HasCount(11, email.Attachments);
            #endregion
        }
        finally
        {
            File.Delete(emlPath);
        }
    }

    [Theory]
    [MemberData(nameof(MimeMessageTests.Files), MemberType = typeof(MimeMessageTests))]
    public void Mime_RoundTrip(string fileName)
    {
        var email = EmailMessage.FromMime(MimeMessage.Load(File.ReadAllBytes(MimeMessageTests.GetPath(fileName))));
        var copy = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray()));
        Assert.Equal(Describe(email), Describe(copy));
    }

    [Theory]
    [MemberData(nameof(MimeMessageTests.Files), MemberType = typeof(MimeMessageTests))]
    public void Pst_RoundTrip(string fileName)
    {
        // An .eml file, written to a PST file and read back
        var email = EmailMessage.FromMime(MimeMessage.Load(File.ReadAllBytes(MimeMessageTests.GetPath(fileName))));
        using var stream = new MemoryStream();
        using (var writer = PstWriter.Create(stream, leaveOpen: true))
        {
            writer.RootFolder.CreateFolder("Inbox").AddItem(email.ToMapiBuilder());
        }

        using var file = PstFile.Open(stream.ToArray());
        var copy = EmailMessage.FromMapi(file.GetFolder("Inbox")!.EnumerateItems().Single());
        Assert.Equal(Describe(email, rtf: false), Describe(copy, rtf: false));
    }

    [Fact]
    public void SentOnBehalf_ReplyTo()
    {
        // The author (From), the user who sent the message for them (Sender) and the reply address are kept in Outlook items
        var email = new EmailMessage
        {
            Subject = "On behalf",
            From = new MailboxAddress("Manager", "manager@example.com"),
            Sender = new MailboxAddress("Assistant", "assistant@example.com"),
            TextBody = "Text",
        };
        email.ReplyTo.Add(new MailboxAddress("Team", "team@example.com"));
        email.ReplyTo.Add(new MailboxAddress(null, "archive@example.com"));

        var item = MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder()));
        Assert.Equal("assistant@example.com", item.SenderEmailAddress);
        Assert.Equal("manager@example.com", item.SentRepresentingSmtpAddress);
        Assert.Equal(["Team <team@example.com>", "archive@example.com <archive@example.com>"], item.ReplyRecipients.Select(recipient => recipient.ToString()));
        Assert.Equal("Team; archive@example.com", item.Properties.GetValueOrDefault<string>(0x0050));

        var copy = EmailMessage.FromMapi(item);
        Assert.Equal(email.From, copy.From);
        Assert.Equal(email.Sender, copy.Sender);
        Assert.Equal(email.ReplyTo, copy.ReplyTo);
        var mime = MimeMessage.Load(copy.ToMime().ToByteArray());
        Assert.Equal("assistant@example.com", mime.Sender?.Address);
        Assert.Equal(["team@example.com", "archive@example.com"], mime.ReplyTo.Select(mailbox => mailbox.Address));

        // Without a Sender, the author is the sender
        var direct = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(new EmailMessage { Subject = "Direct", From = email.From }.ToMapiBuilder())));
        Assert.Equal(email.From, direct.From);
        Assert.Null(direct.Sender);
    }

    [Fact]
    public void FromMime_AttachedMultipart_IsReadAsAttachments()
    {
        var message = MimeMessage.Load("Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: multipart/mixed; boundary=c\r\nContent-Disposition: attachment\r\n\r\n--c\r\nContent-Type: text/plain\r\n\r\nAttached\r\n--c\r\nContent-Type: text/html\r\n\r\n<p>Attached</p>\r\n--c--\r\n--b--\r\n"u8.ToArray());

        var email = EmailMessage.FromMime(message);
        foreach (var item in new[] { email, EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray())) })
        {
            Assert.True(string.IsNullOrEmpty(item.TextBody));
            Assert.Null(item.HtmlBody);
            Assert.Equal(["Attached", "<p>Attached</p>"], item.Attachments.Select(attachment => Encoding.ASCII.GetString(attachment.Content.Span)));
            Assert.Equal(["text/plain", "text/html"], item.Attachments.Select(attachment => attachment.ContentType));
        }
    }

    [Theory]
    [InlineData("multipart/mixed")]
    [InlineData("multipart/signed; boundary=b")]
    [InlineData("Multipart/Alternative")]
    public void ToMime_MultipartAttachment_IsKept(string contentType)
    {
        var content = "--b\r\n\r\nHello\r\n--b--\r\n"u8.ToArray();
        var email = new EmailMessage { Subject = "Attachment", TextBody = "Text" };
        email.Attachments.Add(new EmailAttachment { FileName = "smime.p7m", ContentType = contentType, Content = content });
        foreach (var source in new[] { email, EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder()))) })
        {
            var copy = EmailMessage.FromMime(MimeMessage.Load(source.ToMime().ToByteArray()));
            var attachment = Assert.Single(copy.Attachments);
            Assert.Equal("smime.p7m", attachment.FileName);
            Assert.Equal("application/octet-stream", attachment.ContentType);
            Assert.Equal(content, attachment.Content.ToArray());
            Assert.Equal("Text", copy.TextBody);
        }
    }

    [Theory]
    [InlineData("Hello\r\nX-Injected: 1")]
    [InlineData("Hello\rX-Injected: 1")]
    [InlineData("Hello\nX-Injected: 1")]
    [InlineData("Hello\r\n\r\nX-Injected: 1")]
    public void Headers_LineBreaks_DoNotAddHeaders(string value)
    {
        // As a value of the model, and in an encoded word of a message
        var email = new EmailMessage { TextBody = "Text" };
        email.Headers.Add(new("X-Note", value));
        var encoded = EmailMessage.FromMime(MimeMessage.Load(System.Text.Encoding.ASCII.GetBytes("X-Note: =?utf-8?B?" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value)) + "?=\r\n\r\nText")));
        foreach (var message in new[] { email, encoded })
        {
            var copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(message.ToMapiBuilder())));
            var header = Assert.Single(copy.Headers);
            Assert.Equal("X-Note", header.Key);
            Assert.Equal(["Hello", "X-Injected:", "1"], header.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

            header = Assert.Single(EmailMessage.FromMime(MimeMessage.Load(message.ToMime().ToByteArray())).Headers);
            Assert.Equal("X-Note", header.Key);
        }
    }

    [Fact]
    public void Headers_Addresses_KeepTheirNames()
    {
        // The decoded name has a comma, which separates the addresses
        var email = EmailMessage.FromMime(MimeMessage.Load("Resent-To: =?utf-8?Q?Smith=2C_J=C3=B6rg?= <joerg@example.com>, bob@example.com\r\n\r\nText"u8.ToArray()));
        var header = Assert.Single(email.Headers);
        Assert.Equal("\"Smith, J\u00f6rg\" <joerg@example.com>, bob@example.com", header.Value);
        foreach (var copy in new[] { EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray())), EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder()))) })
        {
            var addresses = MailboxAddress.ParseList(Assert.Single(copy.Headers).Value);
            Assert.Equal([("Smith, J\u00f6rg", "joerg@example.com"), (null, "bob@example.com")], addresses.Select(address => (address.Name, address.Address)));
        }
    }

    [Theory]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(40)]
    public void FromMime_NestedMessages_KeepTheContentOfTheLastOne(int depth)
    {
        const string LastMessage = "Subject: last\r\nContent-Type: application/octet-stream; name=a.bin\r\nContent-Disposition: attachment\r\n\r\nPAYLOAD";
        var source = string.Concat(Enumerable.Repeat("Content-Type: message/rfc822\r\n\r\n", depth)) + LastMessage;

        var email = EmailMessage.FromMime(MimeMessage.Load(System.Text.Encoding.ASCII.GetBytes(source)));
        CheckAttachments(email);

        // Nothing is lost when the message is written and read again. Each message is written in a multipart: the MIME entities are deeper.
        CheckAttachments(EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray(), new MimeReadOptions { MaxDepth = 200 })));

        void CheckAttachments(EmailMessage message)
        {
            var level = 0;
            var attachment = Assert.Single(message.Attachments);
            while (attachment.EmbeddedMessage is { } embedded)
            {
                level++;
                attachment = Assert.Single(embedded.Attachments);
            }

            Assert.Equal(Math.Min(depth, 32), level);
            if (depth <= 32)
            {
                Assert.Equal("a.bin", attachment.FileName);
                Assert.Equal("PAYLOAD"u8.ToArray(), attachment.Content.ToArray());
            }
            else
            {
                Assert.Equal("message/rfc822", attachment.ContentType);
                var content = System.Text.Encoding.ASCII.GetString(attachment.Content.Span);
                Assert.EndsWith(LastMessage, content, StringComparison.Ordinal);
                Assert.Equal(depth - 33, content.Split("message/rfc822").Length - 1);
            }
        }
    }

    [Fact]
    public void ToMime_MessagesNestedDeeperThanTheLimit_Throws()
    {
        var email = new EmailMessage { TextBody = "Text" };
        for (var i = 0; i < 32; i++)
        {
            email = new EmailMessage { Attachments = { new EmailAttachment { EmbeddedMessage = email } } };
        }

        Assert.NotEmpty(email.ToMime().ToByteArray());

        email = new EmailMessage { Attachments = { new EmailAttachment { EmbeddedMessage = email } } };
        Assert.Throws<InvalidOperationException>(() => email.ToMime());
    }

    [Fact]
    public void ToMime_InlineCalendar_IsNotReadAsCalendarBody()
    {
        var email = new EmailMessage { Subject = "Inline", HtmlBody = "<p>Hello</p>", CalendarBody = "Invitation" };
        email.Attachments.Add(new EmailAttachment { ContentType = "text/calendar", ContentId = "resource", IsInline = true, Content = "Resource"u8.ToArray() });
        email.Attachments.Add(new EmailAttachment { ContentType = "image/png", ContentId = "image", IsInline = true, Content = "png"u8.ToArray() });

        var copy = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray()));

        Assert.Equal("<p>Hello</p>", copy.HtmlBody);
        Assert.Equal("Invitation", copy.CalendarBody);
        Assert.Equal(["image", "resource"], copy.Attachments.Select(attachment => attachment.ContentId).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<>")]
    [InlineData("\u0084")]
    public void ToMime_InlineAttachmentWithoutUsableContentId_IsNotRelatedToHtmlBody(string contentId)
    {
        // The identifier has no character that can be written: the HTML body cannot reference the attachment
        var email = new EmailMessage { HtmlBody = "<img src='cid:image'>" };
        email.Attachments.Add(new EmailAttachment { ContentType = "image/gif", ContentId = contentId, IsInline = true, Content = "gif"u8.ToArray() });
        email.Attachments.Add(new EmailAttachment { ContentType = "image/png", ContentId = "image", IsInline = true, Content = "png"u8.ToArray() });

        var message = email.ToMime();

        var mixed = Assert.IsType<MimeMultipart>(message.Body);
        Assert.True(mixed.ContentType.IsMimeType("multipart", "mixed"));
        var related = Assert.IsType<MimeMultipart>(mixed.Parts[0]);
        Assert.True(related.ContentType.IsMimeType("multipart", "related"));
        Assert.Equal([null, "image"], related.Parts.Select(part => part.ContentId));
        Assert.Null(Assert.Single(mixed.Parts.Skip(1)).ContentId);

        // The attachments keep their order when the message is read and written again
        var first = EmailMessage.FromMime(MimeMessage.Load(message.ToByteArray()));
        var second = EmailMessage.FromMime(MimeMessage.Load(first.ToMime().ToByteArray()));
        Assert.Equal(["image/png", "image/gif"], first.Attachments.Select(attachment => attachment.ContentType));
        Assert.Equal(["image/png", "image/gif"], second.Attachments.Select(attachment => attachment.ContentType));
    }

    [Fact]
    public void FromMapi_SenderWithAddressOfAuthor_KeepsNameOfAuthor()
    {
        // The sender is the author: it is dropped, and the author keeps its name
        var email = new EmailMessage { Subject = "Same", From = new MailboxAddress("Alice", "alice@example.com"), Sender = new MailboxAddress("Other name", "alice@example.com") };

        var copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder())));

        Assert.Equal(email.From, copy.From);
        Assert.Null(copy.Sender);

        // The addresses are compared without case: the author keeps its address
        email.From = new MailboxAddress("Alice", "alice@EXAMPLE.com");
        copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder())));
        Assert.Equal("Alice <alice@EXAMPLE.com>", copy.From?.ToString());
        Assert.Null(copy.Sender);
    }

    [Fact]
    public void FromMapi_SenderWithSameNameAndAddressInOtherCase_KeepsAddressOfAuthor()
    {
        // https://github.com/meziantou/Meziantou.Framework/issues/6749
        var email = new EmailMessage { Subject = "Same", From = new MailboxAddress("Alice", "Alice@example.com"), Sender = new MailboxAddress("Alice", "alice@example.com") };

        var copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(email.ToMapiBuilder())));

        Assert.Equal("Alice <Alice@example.com>", copy.From?.ToString());
        Assert.Null(copy.Sender);
    }

    internal static List<string> Describe(EmailMessage email, bool rtf = true)
    {
        var result = new List<string>
        {
            $"{email.Subject}|{email.From}|{email.Date?.UtcDateTime:O}|{email.MessageId}|{email.InReplyTo}|{string.Join(' ', email.References)}|{email.Importance}",
            "sender: " + email.Sender,
            "reply-to: " + string.Join(", ", email.ReplyTo),
            "to: " + string.Join(", ", email.To),
            "cc: " + string.Join(", ", email.Cc),
            "bcc: " + string.Join(", ", email.Bcc),
            "categories: " + string.Join(", ", email.Categories),
            "text: " + email.TextBody?.ReplaceLineEndings("\n").TrimEnd(),
            "html: " + email.HtmlBody?.ReplaceLineEndings("\n").TrimEnd(),
        };

        if (rtf)
        {
            result.Add("rtf: " + email.RtfBody);
        }

        foreach (var attachment in email.Attachments)
        {
            result.Add($"attachment: {attachment.FileName}|{attachment.ContentType}|{attachment.ContentId}|{attachment.IsInline}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(attachment.Content.Span))}");
            if (attachment.EmbeddedMessage is { } embedded)
            {
                result.AddRange(Describe(embedded, rtf).Select(line => "  " + line));
            }
        }

        return result;
    }
}
