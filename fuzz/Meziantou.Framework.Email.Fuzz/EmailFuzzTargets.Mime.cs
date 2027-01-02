using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The MIME reader reads any input without throwing (except <see cref="EmailResourceLimitException"/>), a message written
/// without changes has the same bytes, and a message formatted again reads back the same. Converting the model to MIME and back is stable: the first conversion of a malformed
/// message can lose what MIME cannot express (an empty address, an invalid name), the next ones change nothing. The encoders
/// round trip.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string MimeSeedPrefix = "TestData/Mime/";

    private static readonly string[] MimeTokens =
    [
        "From: ", "To: ", "Cc: ", "Subject: ", "Date: ", "Message-ID: ", "In-Reply-To: ", "References: ", "MIME-Version: 1.0", "Content-Type: ", "Content-Transfer-Encoding: ", "Content-Disposition: ", "Content-ID: ",
        "multipart/mixed", "multipart/alternative", "multipart/related", "multipart/digest", "message/rfc822", "text/plain", "text/html", "application/octet-stream",
        "; boundary=", "; charset=", "; name=", "; filename=", "; start=\"<a>\"", "filename*0*=", "filename*=utf-8''", "base64", "quoted-printable", "x-uuencode", "8bit", "attachment", "inline",
        "=?utf-8?B?", "=?iso-8859-1?Q?", "?=", "=\r\n", "=E9", "\u00EF\u00BB\u00BF", "From - Thu Jan  1 00:00:00 2026\n", "Resent-To: ", "\r\n\r\n", "\r\n--", "--\r\n", "\r\n ", "<", ">", "\"", "(", ")", ":", ";", ",", "@", "begin 644 ", "end",
    ];

    private static readonly string[] MimeEncodingTokens = ["QUJD", "QQ==", "QUI=", "=", "==", "-", "_", "+", "/", "\r\n", "\n", " ", "\t", "=\r\n", "=E9", "=4", "=\r", "= \r\n", "=?utf-8?q?", "=?utf-8?B?", "=?shift_jis?B?", "?=", "?= =?utf-8?q?", "=C3", "=A9"];

    private static readonly string[] MimeContentTypes =
    [
        "text/plain", "text/plain; charset=utf-8", "text/plain; charset=utf-16", "text/plain; charset=utf-32", "text/plain; charset=shift_jis", "text/csv", "text/html; charset=us-ascii", "application/octet-stream", "image/png", "invalid",
        "multipart/mixed", "multipart/signed; boundary=b", "Multipart/Alternative; boundary=XYZ", "message/rfc822", "text/calendar", "application/pkcs7-mime",
    ];

    private static readonly string?[] MimeTransferEncodings = [null, "7bit", "8bit", "binary", "base64", "quoted-printable", "x-uuencode", "invalid"];

    private static readonly string[] MimeBoundaryTokens = ["XYZ", "-", "--", "--XYZ", "--XYZ--", "\r\n", "\n", "\r", " ", "\t"];

    private static readonly MimeReadOptions MimeOptions = new() { MaxDepth = 16, MaxParts = 256, MaxSize = 1024 * 1024 };

    [FuzzTarget("mime-read", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMimeSeeds))]
    [FuzzDictionary(nameof(MimeTokens))]
    internal static void MimeRead(ReadOnlySpan<byte> data)
    {
        MimeMessage message;
        try
        {
            message = MimeMessage.Load(data.ToArray(), MimeOptions);
        }
        catch (EmailResourceLimitException)
        {
            return;
        }

        // A message written without changes has the same bytes, without what a file can have before the message
        var content = data[MimeParser.GetFilePrefixLength(data)..];
        FuzzAssert.True(message.IsUnchanged, "A message that was read is changed");
        if (MimeParser.GetFilePrefixLength(content) == 0)
        {
            FuzzAssert.True(message.ToByteArray().AsSpan().SequenceEqual(content), "The message written without changes has different bytes");
        }

        CheckBodies(message);
        CheckIdentifiers(message);
        var description = DescribeMime(message);
        FuzzAssert.True(message.IsUnchanged, "Reading the members of a message changes it");
        FuzzAssert.Equal(string.Join('\n', description), string.Join('\n', DescribeMime(message)), "The values that were already read are different");

        // A message formatted again reads back the same
        MarkAsChanged(message, depth: 0);
        var written = message.ToByteArray();
        var reread = MimeMessage.Load(written, MimeOptions);
        FuzzAssert.Equal(string.Join('\n', description), string.Join('\n', DescribeMime(reread)), "The formatted message reads differently");

        // The writer normalizes the delimiter lines once: a formatted message is formatted byte for byte the same
        MarkAsChanged(reread, depth: 0);
        FuzzAssert.True(reread.ToByteArray().AsSpan().SequenceEqual(written), "The formatted message is not formatted byte for byte the same");
    }

    /// <summary>A body is not in a nested multipart that is an attachment, and it is the root of a <c>multipart/related</c> when its <c>start</c> parameter gives it.</summary>
    private static void CheckBodies(MimeMessage message)
    {
        // The depth of the parts is limited by the options
        var displayed = GetDisplayedTexts(message.Body).ToList();
        foreach (var (subtype, body) in new[] { ("plain", message.TextBody), ("html", message.HtmlBody), ("calendar", message.CalendarBody) })
        {
            var candidates = displayed.Where(part => part.ContentType.IsMimeType("text", subtype)).ToList();
            FuzzAssert.Equal(candidates.Count > 0, body is not null, "A displayed part is not read as a body, or an attachment is");
            FuzzAssert.True(body is null || candidates.Exists(part => part.GetText() == body), "The body is not a displayed part");
        }

        if (message.Body is MimeMultipart related && related.ContentType.IsMimeType("multipart", "related") && related.ContentType.Parameters.TryGetValue("start", out var start)
            && start.Trim().TrimStart('<').TrimEnd('>') is { Length: > 0 } id && related.Parts.FirstOrDefault(part => part.ContentId == id) is MimePart { IsAttachment: false } root && root.ContentType.IsMimeType("text", "html"))
        {
            FuzzAssert.Equal(root.GetText(), message.HtmlBody, "The HTML body is not the root of the multipart/related");
        }

        static IEnumerable<MimePart> GetDisplayedTexts(MimeEntity entity) => entity switch
        {
            MimePart { IsAttachment: false } part when part.ContentType.IsMimeType("text", "*") => [part],
            MimeMultipart multipart => multipart.Parts.Where(part => part is not MimeMultipart || part.ContentDisposition?.IsAttachment != true).SelectMany(GetDisplayedTexts),
            _ => [],
        };
    }

    /// <summary>A comment before the identifiers does not change them, even when it has one.</summary>
    private static void CheckIdentifiers(MimeMessage message)
    {
        foreach (var name in new[] { "Message-ID", "In-Reply-To", "References" })
        {
            if (message.Headers.FirstOrDefault(header => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } header)
            {
                continue;
            }

            var expected = new MimeMessage();
            expected.Headers.Add(MimeHeader.CreateRaw("References", header.RawValue));
            var actual = new MimeMessage();
            actual.Headers.Add(MimeHeader.CreateRaw("References", "(replaces <old@x> (\\) <a@x>)) " + header.RawValue));
            FuzzAssert.Equal(string.Join('|', expected.References), string.Join('|', actual.References), "A comment changes the identifiers");
        }
    }

    private static void MarkAsChanged(MimeMessage message, int depth)
    {
        message.Headers.MarkAsChanged();
        MarkAsChanged(message.Body, depth);
    }

    private static void MarkAsChanged(MimeEntity entity, int depth)
    {
        entity.Headers.MarkAsChanged();
        if (entity is MimeMultipart multipart && depth < 32)
        {
            foreach (var part in multipart.Parts)
            {
                MarkAsChanged(part, depth + 1);
            }
        }
        else if (entity is MimeMessagePart messagePart && depth < 32)
        {
            MarkAsChanged(messagePart.Message, depth + 1);
        }
    }

    /// <summary>
    /// The content of a part is read back with the same bytes, whatever its type and its encoding are: alone, in a multipart, and
    /// as an attachment of the model. The first byte is the type, the second the encoding, and the others the content.
    /// </summary>
    [FuzzTarget("mime-content")]
    [FuzzSeedSource(nameof(GetMimeContentSeeds))]
    [FuzzDictionary(nameof(MimeBoundaryTokens))]
    internal static void MimeContent(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        var type = FuzzReader.Pick(MimeContentTypes, data[0]);
        var encoding = FuzzReader.Pick(MimeTransferEncodings, data[1]);
        var content = data[2..].ToArray();
        var contentType = MimeContentType.Parse(type);
        if (!contentType.IsMimeType("multipart", "*") && !contentType.IsMimeType("message", "*"))
        {
            var part = new MimePart { ContentType = contentType, ContentTransferEncoding = encoding };
            part.SetContent(content);
            CheckContent(MimeMessage.Load(new MimeMessage { Body = part }.ToByteArray()).Body, content, "alone");

            var multipart = new MimeMultipart { ContentType = new MimeContentType("multipart", "mixed") { Boundary = "XYZ" } };
            multipart.Parts.Add(part);
            multipart.Parts.Add(part);
            var copy = MimeMessage.Load(new MimeMessage { Body = multipart }.ToByteArray()).Body as MimeMultipart;
            FuzzAssert.Equal(2, copy?.Parts.Count ?? 0, "A multipart does not have its parts");
            CheckContent(copy!.Parts[0], content, "in a multipart");
            CheckContent(copy.Parts[1], content, "at the end of a multipart");

            // An embedded message whose multipart has a boundary that starts with the one of the multipart that contains it
            var inner = new MimeMultipart { ContentType = new MimeContentType("multipart", "mixed") { Boundary = "XYZ-" } };
            inner.Parts.Add(part);
            var outer = new MimeMultipart { ContentType = new MimeContentType("multipart", "mixed") { Boundary = "XYZ" } };
            outer.Parts.Add(new MimeMessagePart(new MimeMessage { Body = inner }) { ContentDisposition = new MimeContentDisposition("inline") });
            outer.Parts.Add(part);
            var message = new MimeMessage { Body = outer };
            var bytes = message.ToByteArray();
            FuzzAssert.True(bytes.AsSpan().SequenceEqual(message.ToByteArray()), "A message is not written twice with the same bytes");
            var outerCopy = MimeMessage.Load(bytes).Body as MimeMultipart;
            FuzzAssert.Equal(2, outerCopy?.Parts.Count ?? 0, "A multipart with an embedded message does not have its parts");
            CheckContent(outerCopy!.Parts[1], content, "after an embedded message");
            var innerCopy = (outerCopy.Parts[0] as MimeMessagePart)?.Message.Body as MimeMultipart;
            FuzzAssert.Equal(1, innerCopy?.Parts.Count ?? 0, "An embedded message does not have its part");
            CheckContent(innerCopy!.Parts[0], content, "in an embedded message");
        }

        var email = new EmailMessage { TextBody = "Text" };
        email.Attachments.Add(new EmailAttachment { FileName = "first.bin", ContentType = type, Content = content });
        email.Attachments.Add(new EmailAttachment { FileName = "second.bin", ContentType = type, Content = content });
        var attachments = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray())).Attachments;
        FuzzAssert.Equal(2, attachments.Count, "The model does not have its attachments");
        foreach (var attachment in attachments.Where(attachment => attachment.EmbeddedMessage is null))
        {
            FuzzAssert.True(attachment.Content.Span.SequenceEqual(content), "The content of an attachment differs");
        }

        static void CheckContent(MimeEntity entity, byte[] content, string location) =>
            FuzzAssert.True(entity is MimePart part && part.GetContent().AsSpan().SequenceEqual(content), "The content of a part differs " + location);
    }

    [FuzzTarget("mime-roundtrip", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMimeSeeds))]
    [FuzzDictionary(nameof(MimeTokens))]
    internal static void MimeRoundTrip(ReadOnlySpan<byte> data)
    {
        // No entity is deeper than the limit, in the input (at most 32 KB) and in the written messages (an embedded message is written in
        // up to 4 entities): a deeper one is a part with its original bytes, which the next copy would be the first one to read
        const int MaxDepth = 1000;
        EmailMessage email;
        try
        {
            email = EmailMessage.FromMime(MimeMessage.Load(data.ToArray(), new MimeReadOptions { MaxDepth = MaxDepth, MaxParts = MimeOptions.MaxParts, MaxSize = MimeOptions.MaxSize }));
        }
        catch (EmailResourceLimitException)
        {
            return;
        }

        var options = new MimeReadOptions { MaxDepth = MaxDepth };
        var first = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray(), options));
        var second = EmailMessage.FromMime(MimeMessage.Load(first.ToMime().ToByteArray(), options));
        FuzzAssert.Equal(string.Join('\n', DescribeEmail(first)), string.Join('\n', DescribeEmail(second)), "The message written from the model reads differently");
        CheckOutlookAddresses(first);
        CheckOutlookHeaders(first);

        // The byte order mark or the mbox line before a message is not a part of it
        if (MimeParser.GetFilePrefixLength(data) == 0)
        {
            CheckDeepMessage(data);
        }
    }

    /// <summary>The model does not read a message nested deeper than its limit: it is an attachment with the same bytes, also once it is written and read again.</summary>
    private static void CheckDeepMessage(ReadOnlySpan<byte> data)
    {
        const int MaxDepth = 32;
        byte[] content = [.. Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Content-Type: message/rfc822\r\n\r\n", MaxDepth + 1))), .. data];
        var email = EmailMessage.FromMime(MimeMessage.Load(content, new MimeReadOptions { MaxDepth = MaxDepth + 1 }));
        FuzzAssert.True(GetDeepestContent(email).Span.SequenceEqual(data), "The content of the deepest message differs");
        var copy = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray(), new MimeReadOptions { MaxDepth = 1000 }));
        FuzzAssert.True(GetDeepestContent(copy).Span.SequenceEqual(data), "The content of the deepest message differs once it is written");

        static ReadOnlyMemory<byte> GetDeepestContent(EmailMessage message)
        {
            for (var depth = 0; depth < MaxDepth; depth++)
            {
                message = message.Attachments is [{ EmbeddedMessage: { } embedded }] ? embedded : throw new FuzzAssertionException("An embedded message is missing");
            }

            FuzzAssert.True(message.Attachments is [{ EmbeddedMessage: null }], "The deepest message is not an attachment");
            return message.Attachments[0].Content;
        }
    }

    /// <summary>The other headers of a message are kept in an Outlook item, and a value does not add a header.</summary>
    private static void CheckOutlookHeaders(EmailMessage email)
    {
        var source = new EmailMessage();
        foreach (var header in email.Headers)
        {
            source.Headers.Add(header);
        }

        var copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(source.ToMapiBuilder())));
        FuzzAssert.Equal(string.Join('|', email.Headers.Select(header => header.Key)), string.Join('|', copy.Headers.Select(header => header.Key)), "The headers differ in an Outlook item");
    }

    /// <summary>The author, the sender and the reply addresses of a message are kept in an Outlook item: the sender is dropped when it is the author.</summary>
    private static void CheckOutlookAddresses(EmailMessage email)
    {
        MailboxAddress?[] addresses = [email.From, email.Sender, .. email.ReplyTo];
        if (addresses.Any(address => address is not null && (!address.Address.Contains('@', StringComparison.Ordinal) || $"{address.Name}{address.Address}".Contains('\0', StringComparison.Ordinal))))
        {
            // An address without @ is compared by name with the sender, as the Exchange address of the sender; one-off entries end their strings with a null character
            return;
        }

        var source = new EmailMessage { From = email.From, Sender = email.Sender };
        foreach (var address in email.ReplyTo)
        {
            source.ReplyTo.Add(address);
        }

        var copy = EmailMessage.FromMapi(MsgFile.Load(MsgFile.ToByteArray(source.ToMapiBuilder())));
        var from = email.From ?? email.Sender;
        var sender = email.Sender is null || from is null || string.Equals(email.Sender.Address, from.Address, StringComparison.OrdinalIgnoreCase) ? null : email.Sender;
        var replyTo = email.ReplyTo.Select(address => new MailboxAddress(string.Equals(address.Name ?? address.Address, address.Address, StringComparison.OrdinalIgnoreCase) ? null : address.Name, address.Address).ToString());
        FuzzAssert.Equal(from?.ToString(), copy.From?.ToString(), "The author differs in an Outlook item");
        FuzzAssert.Equal(sender?.ToString(), copy.Sender?.ToString(), "The sender differs in an Outlook item");
        FuzzAssert.Equal(string.Join("|", replyTo), string.Join("|", copy.ReplyTo.Select(address => address.ToString())), "The reply addresses differ in an Outlook item");
    }

    [FuzzTarget("mime-encodings")]
    [FuzzSeedSource(nameof(GetMimeEncodingSeeds))]
    [FuzzDictionary(nameof(MimeTokens))]
    internal static void MimeEncodings(ReadOnlySpan<byte> data)
    {
        FuzzAssert.True(MimeEncoding.DecodeQuotedPrintable(MimeEncoding.EncodeQuotedPrintable(NormalizeLineBreaks(data))).AsSpan().SequenceEqual(NormalizeLineBreaks(data)), "Quoted-printable does not round trip");
        FuzzAssert.True(MimeEncoding.DecodeBase64(MimeEncoding.EncodeBase64(data)).AsSpan().SequenceEqual(data), "Base64 does not round trip");

        var text = FuzzText.Decode(data).ReplaceLineEndings(" ");
        if (IsWellFormed(text))
        {
            var encoded = MimeEncoding.EncodeHeaderText(text);
            FuzzAssert.True(MimeEncoding.IsPrintableAscii(encoded), "An encoded header is not printable ASCII");
            FuzzAssert.Equal(text, MimeEncoding.DecodeHeaderValue(encoded), "An encoded header does not decode to its text");

            var contentType = new MimeContentType("application", "octet-stream") { Name = text };
            FuzzAssert.Equal(text, MimeContentType.Parse(contentType.ToString()).Name, "A parameter does not round trip");
            var multipartType = new MimeContentType("multipart", "mixed") { Boundary = text };
            FuzzAssert.Equal(text, MimeContentType.Parse(multipartType.ToString()).Boundary, "A boundary does not round trip");

            var address = new MailboxAddress(text, "user@example.com");
            FuzzAssert.Equal(text.Length == 0 ? null : text, MailboxAddress.Parse(address.ToHeaderValue())?.Name, "A display name does not round trip");
        }

        // The parsers of structured values never throw
        _ = MimeDate.Parse(text);
        CheckDates(data);
        CheckAddresses(text);
        CheckTransferEncoding(text);
        _ = MimeContentDisposition.Parse(text).FileName;
        CheckNames(text);
    }

    /// <summary>A date with an offset is the instant of the date in UTC, or is not read when a <see cref="DateTimeOffset"/> cannot hold it, and the comments and the spaces around the colons of its time do not change it.</summary>
    private static void CheckDates(ReadOnlySpan<byte> data)
    {
        // The bytes are the number of seconds of the local date from the first one or to the last one, the offset, then the separator
        var fromEnd = FuzzReader.ReadByte(ref data) % 2 == 1;
        var seconds = 0L;
        for (var i = 0; i < 5; i++)
        {
            seconds = (seconds * 256) + FuzzReader.ReadByte(ref data);
        }

        var maxSeconds = DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond;
        seconds %= maxSeconds + 1;
        var local = new DateTime((fromEnd ? maxSeconds - seconds : seconds) * TimeSpan.TicksPerSecond);
        var isNegative = FuzzReader.ReadByte(ref data) % 2 == 1;
        var hours = FuzzReader.ReadByte(ref data) % 100;
        var minutes = FuzzReader.ReadByte(ref data) % 60;

        var utcTicks = local.Ticks - ((isNegative ? -1 : 1) * new TimeSpan(hours, minutes, 0).Ticks);
        DateTimeOffset? expected = utcTicks >= 0 && utcTicks <= DateTime.MaxValue.Ticks ? new DateTimeOffset(utcTicks, TimeSpan.Zero) : null;
        var date = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{local:d MMM yyyy} ");
        var time = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{local:HH':'mm':'ss}");
        var zone = string.Create(System.Globalization.CultureInfo.InvariantCulture, $" {(isNegative ? '-' : '+')}{hours:00}{minutes:00}");
        var actual = MimeDate.Parse(date + time + zone);
        FuzzAssert.Equal(expected, actual?.ToUniversalTime(), "A date with an offset is another instant");

        string[] separators = [":", " :", ": ", "(a (b):1) :", ": (\\):1)", " (:) : (:) "];
        var parts = time.Split(':');
        time = parts[0] + FuzzReader.Pick(separators, FuzzReader.ReadByte(ref data)) + parts[1] + FuzzReader.Pick(separators, FuzzReader.ReadByte(ref data)) + parts[2];
        FuzzAssert.Equal(actual, MimeDate.Parse(date + time + zone), "The comments of a time change the date");
    }

    /// <summary>A name of a parameter, a type or an identifier is refused, or is read back: its text does not add another parameter.</summary>
    private static void CheckNames(string text)
    {
        var contentType = new MimeContentType("application", "octet-stream");
        try
        {
            contentType.Parameters[text] = "value";
            var parameters = MimeContentType.Parse(contentType.ToString()).Parameters;
            FuzzAssert.True(parameters.Count == 1 && parameters.TryGetValue(text, out var value) && value == "value", "The name of a parameter does not round trip");
        }
        catch (ArgumentException)
        {
        }

        try
        {
            var disposition = MimeContentDisposition.Parse(new MimeContentDisposition(text) { FileName = "a" }.ToString());
            FuzzAssert.Equal(text, disposition.Disposition, "A disposition does not round trip");
            FuzzAssert.Equal("a", disposition.FileName, "The parameter of a disposition does not round trip");
        }
        catch (ArgumentException)
        {
        }

        var part = new MimePart { ContentId = text };
        var contentId = part.ContentId;
        part.ContentId = contentId;
        FuzzAssert.Equal(contentId, part.ContentId, "The identifier of a content does not round trip");
        FuzzAssert.True(contentId?.AsSpan().ContainsAny('<', '>') is not true, "The identifier of a content has an angle bracket");
    }

    /// <summary>The addresses written and read again are the same, and a valid address is read the same with and without angle brackets.</summary>
    private static void CheckAddresses(string text)
    {
        var formatted = MailboxAddress.FormatList(MailboxAddress.ParseList(text));
        FuzzAssert.Equal(formatted, MailboxAddress.FormatList(MailboxAddress.ParseList(formatted)), "The addresses written and read again differ");

        // A comment that does not end would have the closing angle bracket
        var tokenizer = new MimeTokenizer(text);
        if (MailboxAddress.ParseList(text + ",a@b").Count == 2 && tokenizer.TryReadAddress(inAngleBrackets: false, out var address) && tokenizer.IsAtEnd)
        {
            FuzzAssert.Equal(address, MailboxAddress.ParseList(text) is [var bare] ? bare.Address : null, "A valid address is read differently");
            FuzzAssert.Equal(address, MailboxAddress.ParseList("<" + text + ">") is [var angle] ? angle.Address : null, "A valid address is read differently in angle brackets");
            FuzzAssert.Equal(address, MailboxAddress.ParseList("<(" + new string('>', 2000) + ")" + text + ">") is [var commented] ? commented.Address : null, "A valid address is read differently after a long comment");
            FuzzAssert.Equal(address, MailboxAddress.ParseList(new MailboxAddress("Name", address).ToHeaderValue()) is [{ Name: "Name" } named] ? named.Address : null, "A valid address written with a name is read differently");
        }
    }

    /// <summary>The comments around a transfer encoding do not change it, and the header written with a content encoded again has the same encoding.</summary>
    private static void CheckTransferEncoding(string text)
    {
        var header = MimeHeader.CreateRaw("Content-Transfer-Encoding", text);
        FuzzAssert.Equal(header.TransferEncoding, header.GetValidTransferEncoding().TransferEncoding, "The valid header has another transfer encoding");
        foreach (var encoding in MimeTransferEncodings)
        {
            if (encoding is null)
            {
                continue;
            }

            // What follows the encoding is ignored: a comment, even one that does not end, or a parameter
            foreach (var value in new[] { $"(a \\) (b))\r\n {encoding} ({text}", $"\"{encoding}\" {text}", $"{encoding};{text}" })
            {
                var decorated = MimeHeader.CreateRaw("Content-Transfer-Encoding", value);
                FuzzAssert.Equal(encoding, decorated.TransferEncoding, "The transfer encoding is not read");
                FuzzAssert.Equal(encoding, decorated.GetValidTransferEncoding().TransferEncoding, "The valid header has another transfer encoding");
            }
        }
    }

    /// <summary>
    /// The fast paths of base64 and quoted-printable give the bytes of the scalar implementations they replace: the vectorized
    /// base64 decoder agrees with the lenient one on any input, whatever it falls back on. The encoded words of a header are the
    /// ones that a search of the end of each word finds.
    /// </summary>
    [FuzzTarget("mime-encodings-reference")]
    [FuzzSeedSource(nameof(GetMimeEncodingReferenceSeeds))]
    [FuzzDictionary(nameof(MimeEncodingTokens))]
    internal static void MimeEncodingsReference(ReadOnlySpan<byte> data)
    {
        var expected = MimeEncodingReference.DecodeBase64(data);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(MimeEncoding.DecodeBase64(data)), "Base64 decodes differently from the lenient decoder");
        FuzzAssert.True(expected.AsSpan().SequenceEqual(MimeEncoding.DecodeBase64Lenient(data)), "The lenient base64 decoder decodes differently from the reference");
        FuzzAssert.True(MimeEncodingReference.EncodeBase64(data).AsSpan().SequenceEqual(MimeEncoding.EncodeBase64(data)), "Base64 encodes differently from the reference");

        FuzzAssert.True(MimeEncodingReference.EncodeQuotedPrintable(data).AsSpan().SequenceEqual(MimeEncoding.EncodeQuotedPrintable(data)), "Quoted-printable encodes differently from the reference");
        FuzzAssert.True(MimeEncodingReference.DecodeQuotedPrintable(data).AsSpan().SequenceEqual(MimeEncoding.DecodeQuotedPrintable(data)), "Quoted-printable decodes differently from the reference");
        FuzzAssert.True(MimeEncodingReference.DecodeQuotedPrintable(data, encodedWord: true).AsSpan().SequenceEqual(MimeEncoding.DecodeQuotedPrintable(data, encodedWord: true)), "An encoded word decodes differently from the reference");

        var text = Encoding.Latin1.GetString(data);
        FuzzAssert.Equal(MimeEncodingReference.DecodeHeaderValue(text), MimeEncoding.DecodeHeaderValue(text), "A header decodes differently from the reference");
    }

    /// <summary>
    /// The search of the delimiter lines of a multipart finds the lines of the line-by-line search it replaced, and stops at
    /// the same position. The first byte is the length of the boundary (up to 63 bytes, longer than the bytes the parser searches), followed by the boundary, then the content.
    /// </summary>
    [FuzzTarget("mime-boundary-reference")]
    [FuzzSeedSource(nameof(GetMimeBoundarySeeds))]
    [FuzzDictionary(nameof(MimeBoundaryTokens))]
    internal static void MimeBoundary(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        var boundaryLength = Math.Min(data[0] % 64, data.Length - 1);
        byte[] delimiter = [.. "--"u8, .. data.Slice(1, boundaryLength)];
        var content = data[(1 + boundaryLength)..];

        var expected = MimeBoundaryReference.Scan(content, delimiter);
        var actual = MimeBoundaryReference.ScanWithParser(content, delimiter);
        FuzzAssert.Equal(string.Join(',', expected.Lines), string.Join(',', actual.Lines), "The delimiter lines differ from the line-by-line search");
        FuzzAssert.Equal(expected.Position, actual.Position, "The search of the delimiter lines stops at a different position");
    }

    private static List<string> DescribeMime(MimeMessage message)
    {
        var result = new List<string>
        {
            "headers: " + string.Join("|", message.Headers.Select(header => header.Name + "=" + header.Value)),
            "addresses: " + string.Join("|", message.From.Concat(message.To).Concat(message.Cc).Concat(message.Bcc).Concat(message.ReplyTo).Select(address => address.ToString())),
            "fields: " + message.Subject + "|" + message.Date + "|" + message.MessageId + "|" + message.InReplyTo + "|" + string.Join(' ', message.References) + "|" + message.Sender,
            "text: " + message.TextBody,
            "html: " + message.HtmlBody,
        };

        DescribeEntity(message.Body, result, "", 0);
        return result;
    }

    private static void DescribeEntity(MimeEntity entity, List<string> result, string indent, int depth)
    {
        var disposition = entity.ContentDisposition;
        var contentType = entity.ContentType;
        if (entity is MimeMultipart && contentType.Boundary is not null)
        {
            // The writer changes a boundary that starts a line of a part
            contentType.Boundary = "b";
        }

        result.Add(indent + contentType + "|" + disposition + "|" + entity.ContentId);
        switch (entity)
        {
            case MimePart part:
                result.Add(indent + "  " + part.FileName + "|" + Convert.ToHexString(part.GetContent()) + "|" + part.GetText().Length);
                break;
            case MimeMultipart multipart when depth < 32:
                foreach (var child in multipart.Parts)
                {
                    DescribeEntity(child, result, indent + "  ", depth + 1);
                }

                break;
            case MimeMessagePart messagePart when depth < 32:
                result.AddRange(DescribeMime(messagePart.Message).Select(line => indent + "  " + line));
                break;
        }
    }

    private static List<string> DescribeEmail(EmailMessage email)
    {
        var result = new List<string>
        {
            email.Subject + "|" + email.From + "|" + email.Sender + "|" + email.Date + "|" + email.MessageId + "|" + email.InReplyTo + "|" + string.Join(' ', email.References) + "|" + email.Importance,
            string.Join(", ", email.To) + "|" + string.Join(", ", email.Cc) + "|" + string.Join(", ", email.Bcc) + "|" + string.Join(", ", email.ReplyTo) + "|" + string.Join(", ", email.Categories),
            "text: " + email.TextBody?.ReplaceLineEndings("\n"),
            "html: " + email.HtmlBody?.ReplaceLineEndings("\n"),
        };

        foreach (var attachment in email.Attachments)
        {
            result.Add(attachment.FileName + "|" + attachment.ContentType + "|" + attachment.ContentId + "|" + attachment.IsInline + "|" + Convert.ToHexString(attachment.Content.Span));
            if (attachment.EmbeddedMessage is { } embedded)
            {
                result.AddRange(DescribeEmail(embedded).Select(line => "  " + line));
            }
        }

        return result;
    }

    /// <summary>Quoted-printable writes CRLF line breaks: a lone CR or LF of the input becomes CRLF.</summary>
    private static byte[] NormalizeLineBreaks(ReadOnlySpan<byte> data)
    {
        var text = Encoding.Latin1.GetString(data).ReplaceLineEndings("\r\n");
        return Encoding.Latin1.GetBytes(text);
    }

    /// <summary>A string without unpaired surrogates, which UTF-8 cannot encode.</summary>
    private static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeSeeds()
    {
        var assembly = typeof(EmailFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(MimeSeedPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[MimeSeedPrefix.Length..], memory.ToArray());
        }

        yield return FuzzSeed.FromText("byte-order-mark", "\uFEFFSubject: Hello\r\n\r\nText");
        yield return FuzzSeed.FromText("byte-order-mark-mbox", "\uFEFFFrom - Thu Jan  1 00:00:00 2026\nSubject: Hello\n\nText\n");
        yield return FuzzSeed.FromText("empty-preamble", "Subject: x\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n\r\n--b\r\n\r\nhi\r\n--b--\r\n");
        yield return FuzzSeed.FromText("encoded-word-boundary", "Content-Type: multipart/mixed; boundary=\"=?utf-8?q?b?=\"\r\n\r\n--b\r\n\r\npreamble\r\n--=?utf-8?q?b?=\r\nContent-Transfer-Encoding: =?utf-8?q?base64?=\r\n\r\naGVsbG8=\r\n--=?utf-8?q?b?=--\r\n");
        yield return FuzzSeed.FromText("content-type-first", "Content-Type: text/plain\r\nSubject: x\r\n\r\nhi\r\n");
        yield return FuzzSeed.FromText("embedded-8bit", "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: 8bit\r\n\r\nSubject: y\r\n\r\ncaf\u00E9\r\n--b--\r\n");
        yield return FuzzSeed.FromText("embedded-with-delimiter", "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nSubject: y\r\n\r\n=2D-b\r\nhidden\r\n--b--\r\n");
        yield return FuzzSeed.FromText("line-break-in-encoded-word", "X-Note: =?utf-8?B?SGVsbG8NClgtSW5qZWN0ZWQ6IDE=?=\r\n\r\nText");
        foreach (var (name, encoding) in new[] { ("comment", "(a (b)) base64\r\n (c)"), ("quoted", "\"base64\""), ("parameter", "base64; x=y"), ("unknown", "x-other (c)") })
        {
            yield return FuzzSeed.FromText("transfer-encoding-" + name, $"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Transfer-Encoding: {encoding}\r\n\r\naGVsbG8=\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: {encoding}\r\n\r\nU3ViamVjdDogeA==\r\n--b--\r\n");
        }

        yield return FuzzSeed.FromText("identifiers-comments", "Message-ID: (replaces <old@x>) <a@x>\r\nIn-Reply-To: \"Smith <smith@x>\" <b@x> (<c@x>)\r\nReferences: <d@x> (never ends <e@x>\r\n\r\nText");
        yield return FuzzSeed.FromText("identifiers-bare", "Message-ID: a@x (comment)\r\nReferences: (b) \"c\"@x\r\n\r\nText");
        const string Resource = "--b\r\nContent-Type: text/html\r\nContent-ID: <resource>\r\n\r\nResource\r\n";
        yield return FuzzSeed.FromText("related-start", $"Content-Type: multipart/related; boundary=b; start=\"<root>\"\r\n\r\n{Resource}--b\r\nContent-Type: text/html\r\nContent-ID: <root>\r\n\r\nRoot\r\n--b--\r\n");
        yield return FuzzSeed.FromText("related-start-alternative", $"Content-Type: multipart/related; boundary=b; start=root\r\n\r\n{Resource}--b\r\nContent-Type: multipart/alternative; boundary=c\r\nContent-ID: <root>\r\n\r\n--c\r\n\r\nText\r\n--c\r\nContent-Type: text/html\r\n\r\nRoot\r\n--c--\r\n--b--\r\n");
        yield return FuzzSeed.FromText("attached-multipart", "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: multipart/mixed; boundary=c\r\nContent-Disposition: attachment\r\n\r\n--c\r\n\r\nAttached\r\n--c--\r\n--b\r\n\r\nText\r\n--b--\r\n");
        yield return FuzzSeed.FromText("resent-to", "Resent-To: =?utf-8?Q?Smith=2C_J=C3=B6rg?= <joerg@example.com>, bob@example.com\r\n\r\nText");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeContentSeeds()
    {
        // The type, the encoding, then the content
        for (var type = 0; type < MimeContentTypes.Length; type++)
        {
            yield return FuzzSeed.FromText("type-" + type, [(byte)type, 0], "Caf\u00E9\r\nline\n\rend\r\n--XYZ--\r\n ");
        }

        for (var encoding = 0; encoding < MimeTransferEncodings.Length; encoding++)
        {
            yield return FuzzSeed.FromText("encoding-" + encoding, [1, (byte)encoding], "a;b\nc;d\n");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeEncodingSeeds()
    {
        yield return FuzzSeed.FromText("ascii", "Hello world");
        yield return FuzzSeed.FromText("accents", "Réunion à Zürich 😀 = ? _");
        yield return FuzzSeed.FromText("encoded-word", "=?utf-8?q?caf=C3=A9?=");
        yield return FuzzSeed.FromText("date", "Tue, 1 Jul 2003 10:52:37 +0200");
        yield return FuzzSeed.FromText("date-large-offset", "Tue, 1 Jul 2003 10:52:37 +1500");
        yield return FuzzSeed.FromText("date-comments", "Tue, 1 Jul 2003 10 (clock) : 52 : 37 (zone) +0200");
        yield return ("date-first-year", [0, 0, 0, 0, 0, 1, 0, 15, 0, 3, 4]);
        yield return ("date-last-year", [1, 0, 0, 0, 0, 1, 1, 99, 59, 5, 1]);
        yield return FuzzSeed.FromText("addresses", "\"Smith, John\" <john@example.com>, Team: a@example.com;");
        yield return FuzzSeed.FromText("address-quoted", "\"mallory@evil.example x\"@good.example");
        yield return FuzzSeed.FromText("address-comments", "a . \"b c\" (>) . d@example . com (work)");
        yield return FuzzSeed.FromText("address-invalid-quoted", "<\"a>b\" (>) c d>, e@example.com");
        yield return FuzzSeed.FromText("address-long", "<\"" + new string('a', 1100) + ">\"@example.com>, b@example.com");
        yield return FuzzSeed.FromText("transfer-encoding", "(a) \"Base64\"; x=y");
        yield return FuzzSeed.FromText("address-literal", "user@[IPv6:2001:db8::1]");
        yield return FuzzSeed.FromText("address-words", "a@good.example evil.example, b@good.example \"x\", c d@example.com");
        yield return FuzzSeed.FromText("parameter-name", "name;x=\"y");
        yield return FuzzSeed.FromText("address-route", "<@a,@b:\"x:y\"@example.com>, john doe@example.com");
        yield return ("binary", Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeEncodingReferenceSeeds()
    {
        foreach (var seed in GetMimeEncodingSeeds())
        {
            yield return seed;
        }

        yield return FuzzSeed.FromText("words-split-character", "=?utf-8?q?caf=C3?= =?UTF-8?q?=A9_ol=C3?=\r\n =?utf-8?q?=A9?= x =?utf-8?q?=C3?= =?iso-8859-1?q?=A9?=");
        yield return FuzzSeed.FromText("words-shift-jis", "=?shift_jis?B?k/o=?= =?shift_jis?B?lg==?= =?shift_jis?B?ew==?=");
        yield return FuzzSeed.FromText("words-unterminated", "=?utf-8?q?a?= =?utf-8?q?=?utf-8?q?=?utf-8?q?");

        var content = Enumerable.Range(0, 200).Select(i => (byte)(i * 7)).ToArray();
        yield return FuzzSeed.FromText("base64-lines", Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks) + "\r\n");
        yield return FuzzSeed.FromText("base64-padding", "QQ==\r\nQUI=\r\nQUJD\r\n");
        yield return FuzzSeed.FromText("base64-padding-inside", "QQ==QUJD QU=JD ====");
        yield return FuzzSeed.FromText("base64-trailing-bits", "QR==\r\nQUJ=");
        yield return FuzzSeed.FromText("base64-missing-padding", "QUJDQQ\r\nQU");
        yield return FuzzSeed.FromText("base64-url", "-_-_+/+/\r\n");
        yield return FuzzSeed.FromText("base64-garbage", "QUJD!QUJD\fQU\vJD.");
        yield return FuzzSeed.FromText("quoted-printable", "caf=C3=A9 =\r\nsoft = break= \r\nend=4 =4G a_b \t\r\nlast\t");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeBoundarySeeds()
    {
        // The length of the boundary, the boundary, then the content of the multipart
        yield return FuzzSeed.FromText("crlf", [3], "XYZpreamble\r\n--XYZ\r\nContent-Type: text/plain\r\n\r\nHello --XYZ\r\n--XYZ \t\r\n\r\nWorld\r\n--XYZx\r\n--XYZ--\r\nepilogue\r\n--XYZ\r\n");
        yield return FuzzSeed.FromText("lf", [3], "XYZ--XYZ\npart\n--XYZ--  \n");
        yield return FuzzSeed.FromText("unclosed", [3], "XYZ--XYZ\npart\n--XYZ-\n--XYZ");
        yield return FuzzSeed.FromText("nested", [5], "outer--outer\r\nContent-Type: multipart/mixed; boundary=inner\r\n\r\n--inner\r\n\r\na\r\n--inner--\r\n--outer--");
        yield return FuzzSeed.FromText("dashes", [2], "----------\n--- --\n------\n");
        yield return FuzzSeed.FromText("line-feed-in-boundary", [3], "a\nb--a\nb\n");

        // A boundary longer than the bytes the parser searches, and a line that starts with these bytes only
        const string LongBoundary = "XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ";
        yield return FuzzSeed.FromText("long-boundary", [(byte)LongBoundary.Length], $"{LongBoundary}--{LongBoundary[..31]}x\n--{LongBoundary}\npart\n--{LongBoundary}--\n");
    }
}
