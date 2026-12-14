using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Fuzz;

/// <summary>
/// The MIME reader reads any input without throwing (except <see cref="EmailResourceLimitException"/>), and a message written
/// without changes reads back the same. Converting the model to MIME and back is stable: the first conversion of a malformed
/// message can lose what MIME cannot express (an empty address, an invalid name), the next ones change nothing. The encoders
/// round trip.
/// </summary>
public static partial class EmailFuzzTargets
{
    private const string MimeSeedPrefix = "TestData/Mime/";

    private static readonly string[] MimeTokens =
    [
        "From: ", "To: ", "Cc: ", "Subject: ", "Date: ", "Message-ID: ", "MIME-Version: 1.0", "Content-Type: ", "Content-Transfer-Encoding: ", "Content-Disposition: ", "Content-ID: ",
        "multipart/mixed", "multipart/alternative", "multipart/related", "multipart/digest", "message/rfc822", "text/plain", "text/html", "application/octet-stream",
        "; boundary=", "; charset=", "; name=", "; filename=", "filename*0*=", "filename*=utf-8''", "base64", "quoted-printable", "x-uuencode", "8bit", "attachment", "inline",
        "=?utf-8?B?", "=?iso-8859-1?Q?", "?=", "=\r\n", "=E9", "\r\n\r\n", "\r\n--", "--\r\n", "\r\n ", "<", ">", "\"", "(", ")", ":", ";", ",", "@", "begin 644 ", "end",
    ];

    private static readonly string[] MimeEncodingTokens = ["QUJD", "QQ==", "QUI=", "=", "==", "-", "_", "+", "/", "\r\n", "\n", " ", "\t", "=\r\n", "=E9", "=4", "=\r", "= \r\n"];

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

        var description = DescribeMime(message);

        // A message written without changes reads back the same
        var written = message.ToByteArray();
        var reread = MimeMessage.Load(written, MimeOptions);
        FuzzAssert.Equal(string.Join('\n', description), string.Join('\n', DescribeMime(reread)), "The message written without changes reads differently");

        // The writer normalizes the delimiter lines once: a written message is written back byte for byte
        FuzzAssert.True(reread.ToByteArray().AsSpan().SequenceEqual(written), "The written message is not written back byte for byte");
    }

    [FuzzTarget("mime-roundtrip", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetMimeSeeds))]
    [FuzzDictionary(nameof(MimeTokens))]
    internal static void MimeRoundTrip(ReadOnlySpan<byte> data)
    {
        EmailMessage email;
        try
        {
            email = EmailMessage.FromMime(MimeMessage.Load(data.ToArray(), MimeOptions));
        }
        catch (EmailResourceLimitException)
        {
            return;
        }

        var first = EmailMessage.FromMime(MimeMessage.Load(email.ToMime().ToByteArray(), new MimeReadOptions()));
        var second = EmailMessage.FromMime(MimeMessage.Load(first.ToMime().ToByteArray(), new MimeReadOptions()));
        FuzzAssert.Equal(string.Join('\n', DescribeEmail(first)), string.Join('\n', DescribeEmail(second)), "The message written from the model reads differently");
        CheckOutlookAddresses(first);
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

            var address = new MailboxAddress(text, "user@example.com");
            FuzzAssert.Equal(text.Length == 0 ? null : text, MailboxAddress.Parse(address.ToHeaderValue())?.Name, "A display name does not round trip");
        }

        // The parsers of structured values never throw
        _ = MimeDate.Parse(text);
        _ = MailboxAddress.ParseList(text);
        _ = MimeContentDisposition.Parse(text).FileName;
    }

    /// <summary>
    /// The fast paths of base64 and quoted-printable give the bytes of the scalar implementations they replace: the vectorized
    /// base64 decoder agrees with the lenient one on any input, whatever it falls back on.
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
        result.Add(indent + entity.ContentType + "|" + disposition + "|" + entity.ContentId);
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
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeEncodingSeeds()
    {
        yield return FuzzSeed.FromText("ascii", "Hello world");
        yield return FuzzSeed.FromText("accents", "Réunion à Zürich 😀 = ? _");
        yield return FuzzSeed.FromText("encoded-word", "=?utf-8?q?caf=C3=A9?=");
        yield return FuzzSeed.FromText("date", "Tue, 1 Jul 2003 10:52:37 +0200");
        yield return FuzzSeed.FromText("addresses", "\"Smith, John\" <john@example.com>, Team: a@example.com;");
        yield return ("binary", Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMimeEncodingReferenceSeeds()
    {
        foreach (var seed in GetMimeEncodingSeeds())
        {
            yield return seed;
        }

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
