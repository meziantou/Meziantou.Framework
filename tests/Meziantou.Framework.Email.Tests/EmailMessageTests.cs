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
