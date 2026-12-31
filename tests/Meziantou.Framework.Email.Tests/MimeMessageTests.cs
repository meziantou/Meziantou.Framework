using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Tests;

public sealed class MimeMessageTests
{
    public static TheoryData<string> Files => [.. Directory.EnumerateFiles(GetPath(""), "*.eml").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    internal static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Mime", fileName);

    // The messages of mime4j that the reader reads differently. Remove a message from the list when the reader reads it as mime4j does.
    private static readonly Dictionary<string, string> Mime4jDifferences = new(StringComparer.Ordinal)
    {
        // mime4j reads the same messages in two modes, which these files expect: the reader keeps the lines that are not headers in the body
        ["malformedHeader-nocrlfcrlf"] = "mime4j drops the lines that are not headers, in its strict mode",
        ["malformedHeader-noheader"] = "mime4j drops the lines that are not headers, in its strict mode",
        ["malformedHeaderStartsBody-nocrlfcrlf"] = "mime4j drops the header that follows the first line that is not a header",
        ["malformedHeaderStartsBody-noheader"] = "mime4j keeps only the first line in the body",
        ["basic-plain-with-bad-header-separator"] = "the reader ends the header at a line of white space, which RFC 5322 reads as a folded line",
        ["obsolete"] = "the reader ends the header at an invalid line, and does not read the white space before the colon of the obsolete syntax (RFC 5322 4.5.3)",
        ["ending-boundaries"] = "the reader does not recognize a boundary followed by text on its line (the note to implementors of RFC 2046 5.1.1)",
    };

    public static TheoryData<string> Mime4jFiles => [.. Directory.EnumerateFiles(GetPath("Mime4j"), "*.eml").Select(path => Path.GetFileNameWithoutExtension(path)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Mime4jFiles))]
    public void Mime4j_MatchesExpectedStructure(string name)
    {
        // The messages of mime4j, with the structure and the decoded content of each part that mime4j expects.
        // The headers are compared as sets: the reader keeps the content headers of a message in its body.
        var directory = GetPath("Mime4j");
        var expected = new List<string>();
        DescribeExpected(XDocument.Load(Path.Combine(directory, name + "_decoded.xml")).Root!, directory, expected, "");
        var actual = new List<string>();
        DescribeMessage(MimeMessage.Load(File.ReadAllBytes(Path.Combine(directory, name + ".eml"))), actual, "");
        if (Mime4jDifferences.TryGetValue(name, out var difference))
        {
            Assert.NotEqual(expected, actual, "The message is read as mime4j expects: remove it from the differences (" + difference + ")");
        }
        else
        {
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Load_Snippet()
    {
        var path = GetPath("attachments.eml");

        #region MimeMessage_Load
        var message = MimeMessage.Load(path);
        Assert.Equal("Attachments", message.Subject);
        Assert.Equal("alice@example.com", message.From[0].Address);
        Assert.Equal("See the attachments.", message.TextBody?.TrimEnd());

        foreach (var attachment in message.Attachments.OfType<MimePart>())
        {
            // The file name is decoded (RFC 2047 and RFC 2231), and the content is decoded from base64 or quoted-printable
            var fileName = attachment.FileName;
            var content = attachment.GetContent();
            Assert.NotNull(content);
            _ = fileName;
        }
        #endregion

        Assert.Equal(["résumé très long nom.txt", "datá.csv", "report.pdf"], message.Attachments.OfType<MimePart>().Select(part => part.FileName));
    }

    [Fact]
    public void Create_Snippet()
    {
        #region MimeMessage_Create
        var message = new MimeMessage
        {
            From = [new MailboxAddress("Alice", "alice@example.com")],
            To = [new MailboxAddress("Bob", "bob@example.com")],
            Subject = "Réunion à 10 h",
            Date = new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(1)),
            MessageId = "meeting-1@example.com",
        };

        var body = new MimeMultipart("mixed");
        var text = new MimePart();
        text.SetText("Bonjour Bob,\nÀ demain.");
        body.Parts.Add(text);

        var attachment = new MimePart
        {
            ContentType = new MimeContentType("application", "pdf"),
            ContentDisposition = new MimeContentDisposition(MimeContentDisposition.Attachment) { FileName = "ordre du jour.pdf" },
        };
        attachment.SetContent("%PDF-1.4"u8.ToArray());
        body.Parts.Add(attachment);
        message.Body = body;

        var bytes = message.ToByteArray();
        #endregion

        var read = MimeMessage.Load(bytes);
        Assert.Equal("Réunion à 10 h", read.Subject);
        Assert.Equal("Bonjour Bob,\r\nÀ demain.", read.TextBody);
        Assert.Equal("ordre du jour.pdf", Assert.IsType<MimePart>(read.Attachments.Single()).FileName);
        Assert.Equal("%PDF-1.4"u8.ToArray(), ((MimePart)read.Attachments.Single()).GetContent());
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(1)), read.Date);

        // Every line is short enough, and the headers are ASCII
        var written = Encoding.Latin1.GetString(bytes);
        Assert.DoesNotContain(written.Split("\r\n"), line => line.Length > 998);
        Assert.True(MimeEncoding.IsPrintableAscii(written[..written.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Replace("\r\n", "", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void WriteTo_UnchangedMessage_IsIdentical(string fileName)
    {
        var bytes = File.ReadAllBytes(GetPath(fileName));
        var message = MimeMessage.Load(bytes);
        Assert.Equal(Encoding.Latin1.GetString(bytes), Encoding.Latin1.GetString(message.ToByteArray()));

        // A modified message is formatted again: its multiparts write CRLF before their delimiters
        var before = Describe(message.Body);
        MarkAsChanged(message);
        Assert.Equal(before, Describe(MimeMessage.Load(message.ToByteArray()).Body));
    }

    private static void MarkAsChanged(MimeMessage message)
    {
        message.Headers.MarkAsChanged();
        MarkAsChanged(message.Body);

        static void MarkAsChanged(MimeEntity entity)
        {
            entity.Headers.MarkAsChanged();
            if (entity is MimeMultipart multipart)
            {
                foreach (var part in multipart.Parts)
                {
                    MarkAsChanged(part);
                }
            }
            else if (entity is MimeMessagePart messagePart)
            {
                MimeMessageTests.MarkAsChanged(messagePart.Message);
            }
        }
    }

    private static string Describe(MimeEntity entity) => entity switch
    {
        MimeMultipart multipart => multipart.ContentType.MimeType + "(" + string.Join(", ", multipart.Parts.Select(Describe)) + ")",
        MimeMessagePart part => "message(" + part.Message.Subject + ": " + Describe(part.Message.Body) + ")",
        MimePart part => part.ContentType + ":" + Convert.ToHexString(part.GetContent()),
        _ => "",
    };

    [Theory]
    [InlineData("Subject: x\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n\r\n--b\r\n\r\nhi\r\n--b--\r\n")]
    [InlineData("Content-Type: text/plain\r\nSubject: x\r\n\r\nhi\r\n")]
    [InlineData("Subject: x\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: 8bit\r\n\r\nSubject: y\r\n\r\ncafé\r\n--b--\r\n")]
    [InlineData("Subject: x\r\n")]
    [InlineData("Subject: x")]
    [InlineData("")]
    [InlineData("Content-Type: multipart/mixed; boundary=b\n\npreamble\n--b \n\nhi\n--b--\nepilogue")]
    public void WriteTo_UnchangedMessage_IsByteIdentical(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var message = MimeMessage.Load(bytes);
        Assert.Equal(text, Encoding.UTF8.GetString(message.ToByteArray()));

        // Reading the members does not change the message
        _ = message.Attachments.Count();
        _ = message.TextBody;
        _ = message.Body.ContentType.Boundary;
        Assert.Equal(text, Encoding.UTF8.GetString(message.ToByteArray()));
    }

    [Fact]
    public void WriteTo_ModifiedMessage_KeepsTheUnchangedParts()
    {
        const string SignedPart = "Content-Type: multipart/mixed; boundary=inner\r\n\r\n\r\n--inner \r\n\r\nhi\r\n--inner--\t";
        const string TextPart = "Content-Type: text/plain\r\n\r\nHello";
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Subject:   x\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n{SignedPart}\r\n--b\r\n{TextPart}\r\n--b--\r\n"));
        message.Headers.Add("X-Note", "added");
        Assert.Equal($"Subject:   x\r\nX-Note: added\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n{SignedPart}\r\n--b\r\n{TextPart}\r\n--b--\r\n", Encoding.ASCII.GetString(message.ToByteArray()));

        ((MimePart)((MimeMultipart)message.Body).Parts[1]).SetText("Bye");
        var written = Encoding.ASCII.GetString(message.ToByteArray());
        Assert.Contains($"\r\n\r\n--b\r\n{SignedPart}\r\n--b\r\n", written, StringComparison.Ordinal);
        Assert.Equal("Bye", ((MimePart)((MimeMultipart)MimeMessage.Load(message.ToByteArray()).Body).Parts[1]).GetText());

        ((MimeMultipart)message.Body).Parts.RemoveAt(1);
        Assert.EndsWith($"--b\r\n{SignedPart}\r\n--b--\r\n", Encoding.ASCII.GetString(message.ToByteArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("7bit", "caf\u00e9", "8bit")]
    [InlineData(null, "caf\u00e9", "8bit")]
    [InlineData("8bit", "cafe", "8bit")]
    [InlineData("7bit", "cafe", "7bit")]
    [InlineData("binary", "caf\u00e9", "binary")]
    [InlineData(null, "cafe", null)]
    [InlineData("invalid", "cafe", null)]
    [InlineData("invalid", "caf\u00e9", "8bit")]
    public void WriteTo_ModifiedEmbeddedMessage_HasTheEncodingOfItsContent(string? encoding, string text, string? expected)
    {
        var header = encoding is null ? "" : $"Content-Transfer-Encoding: {encoding}\r\n";
        var message = MimeMessage.Load(Encoding.UTF8.GetBytes($"Content-Type: message/rfc822\r\n{header}\r\nSubject: y\r\n\r\n{text}\r\n"));
        Assert.IsType<MimeMessagePart>(message.Body).Message.Headers.Add("X-Note", "added");
        var copy = Assert.IsType<MimeMessagePart>(MimeMessage.Load(message.ToByteArray()).Body);
        Assert.Equal(expected, copy.Headers["Content-Transfer-Encoding"]);
        Assert.Equal("added", copy.Message.Headers["X-Note"]);
        Assert.Equal(text + "\r\n", copy.Message.TextBody);
    }

    [Theory]
    [InlineData("Hello\r\n--b\r\nContent-Type: text/html\r\n\r\n<b>injected</b>")]
    [InlineData("--b--")]
    [InlineData("a\r\n--b2")]
    public void WriteTo_ContentWithTheBoundary_WritesAnotherBoundary(string text)
    {
        var message = MimeMessage.Load("Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n\r\nTemplate\r\n--b--\r\n"u8.ToArray());
        Assert.IsType<MimePart>(Assert.IsType<MimeMultipart>(message.Body).Parts[0]).SetText(text);
        var copy = MimeMessage.Load(message.ToByteArray());
        Assert.NotEqual("b", copy.Body.ContentType.Boundary);
        Assert.Single(Assert.IsType<MimeMultipart>(copy.Body).Parts);
        Assert.Equal(text, copy.TextBody);
        Assert.Null(copy.HtmlBody);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("base64")]
    public void WriteTo_NestedMultiparts_WriteOtherBoundaries(string? encoding)
    {
        // Each multipart has the boundary of the one that contains it, and a text with its delimiter, 40 levels deep
        var text = new MimePart();
        text.SetText("--b\r\ntext\r\n--b--");
        MimeEntity entity = text;
        for (var i = 0; i < 20; i++)
        {
            var multipart = new MimeMultipart { ContentType = new MimeContentType("multipart", "mixed") { Boundary = "b" }, Preamble = "--b"u8.ToArray() };
            multipart.Parts.Add(entity);
            entity = new MimeMessagePart(new MimeMessage { Subject = "Level " + i, Body = multipart });
            if (encoding is not null)
            {
                entity.Headers.Add(MimeHeader.Create("Content-Transfer-Encoding", encoding));
            }

            // Base64 adds a third to the size at each level
            if (encoding is not null && i == 5)
            {
                break;
            }
        }

        var bytes = new MimeMessage { Body = entity }.ToByteArray();
        entity = MimeMessage.Load(bytes, new MimeReadOptions { MaxDepth = 100 }).Body;
        while (entity is MimeMessagePart part)
        {
            entity = Assert.Single(Assert.IsType<MimeMultipart>(part.Message.Body).Parts);
        }

        Assert.Equal("--b\r\ntext\r\n--b--", Assert.IsType<MimePart>(entity).GetText());
    }

    [Fact]
    public void WriteTo_DelimiterWrittenInSeveralWrites_WritesAnotherBoundary()
    {
        // The line that starts with the delimiter is the header of an embedded message, then a line break written apart
        var message = MimeMessage.Load("Content-Type: multipart/mixed; boundary=\"b: c\"\r\n\r\n--b: c\r\n\r\nText\r\n--b: c--\r\n"u8.ToArray());
        var multipart = Assert.IsType<MimeMultipart>(message.Body);
        var embedded = new MimeMessage();
        embedded.Headers.Add(MimeHeader.CreateRaw("--b", "c"));
        multipart.Parts.Add(new MimeMessagePart(embedded));
        var copy = Assert.IsType<MimeMultipart>(MimeMessage.Load(message.ToByteArray()).Body);
        Assert.NotEqual("b: c", copy.ContentType.Boundary);
        Assert.HasCount(2, copy.Parts);
    }

    [Fact]
    public void WriteTo_Stream_DoesNotKeepTheMultipartInMemory()
    {
        // Each part is written alone, also in an embedded message
        const int PartSize = 100_000;
        var inner = new MimeMultipart();
        var outer = new MimeMultipart();
        foreach (var multipart in new[] { inner, outer })
        {
            for (var i = 0; i < 10; i++)
            {
                var part = new MimePart { ContentTransferEncoding = "binary" };
                part.SetContent(new byte[PartSize]);
                multipart.Parts.Add(part);
            }
        }

        outer.Parts.Add(new MimeMessagePart(new MimeMessage { Body = inner }));
        using var stream = new LargestWriteStream();
        var message = new MimeMessage { Body = outer };
        message.WriteTo(stream);
        Assert.Equal(PartSize, stream.LargestWrite);
        Assert.Equal(message.ToByteArray(), stream.ToArray());
    }

    private sealed class LargestWriteStream : MemoryStream
    {
        public int LargestWrite { get; private set; }

        // The other overload calls this one in a class derived from MemoryStream
        public override void Write(byte[] buffer, int offset, int count)
        {
            LargestWrite = Math.Max(LargestWrite, count);
            base.Write(buffer, offset, count);
        }
    }

    [Theory]
    [InlineData("text/csv", "a;b\nc;d\n")]
    [InlineData("text/csv", "a;b\rc;d\r")]
    [InlineData("text/csv", "a;b\r\nc;d\r\n")]
    [InlineData("text/plain; charset=utf-8", "\u00e9\r\nb\nc\rd\n\r\n\r ")]
    [InlineData("text/plain; charset=utf-16", "a\0\n\0b\0")]
    [InlineData("text/plain; charset=utf-32", "a\0\0\0\n\0\0\0")]
    [InlineData("application/octet-stream", "a\nb\r\n\0")]
    public void SetContent_KeepsTheBytes(string type, string text)
    {
        var content = Encoding.Latin1.GetBytes(text);
        foreach (var encoding in new[] { null, "7bit", "8bit", "binary", "base64", "quoted-printable", "x-uuencode" })
        {
            var part = new MimePart { ContentType = MimeContentType.Parse(type), ContentTransferEncoding = encoding };
            part.SetContent(content);
            Assert.Equal(content, Assert.IsType<MimePart>(MimeMessage.Load(new MimeMessage { Body = part }.ToByteArray()).Body).GetContent());

            var multipart = new MimeMultipart();
            multipart.Parts.Add(part);
            var copy = MimeMessage.Load(new MimeMessage { Body = multipart }.ToByteArray());
            Assert.Equal(content, Assert.IsType<MimePart>(Assert.IsType<MimeMultipart>(copy.Body).Parts.Single()).GetContent());
        }
    }

    [Fact]
    public void SetText_WritesCanonicalLineBreaks()
    {
        var part = new MimePart();
        part.SetText("a\nb\r\nc");
        var copy = MimeMessage.Load(new MimeMessage { Body = part }.ToByteArray());
        Assert.Equal("quoted-printable", Assert.IsType<MimePart>(copy.Body).ContentTransferEncoding);
        Assert.Equal("a\r\nb\r\nc", copy.TextBody);
    }

    [Theory]
    [InlineData("Subject: Hello\r\n\r\nText")]
    [InlineData("From alice@example.com Thu Jan 15 09:00:00 2026\r\nSubject: Hello\r\n\r\nText")]
    public void Load_ByteOrderMark(string text)
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes(text)];
        var message = MimeMessage.Load(bytes);
        Assert.Equal("Hello", message.Subject);
        Assert.Equal("Text", message.TextBody);
        Assert.Equal("Subject: Hello\r\n\r\nText", Encoding.ASCII.GetString(message.ToByteArray()));
    }

    [Fact]
    public void Load_MaxHeaders()
    {
        var headers = string.Concat(Enumerable.Range(0, 11).Select(i => $"X-{i}: 1\r\n"));
        var options = new MimeReadOptions { MaxHeaders = 10 };
        foreach (var text in new[]
        {
            headers + "\r\nText",
            "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n" + headers + "\r\nText\r\n--b--",
            "Content-Type: message/rfc822\r\n\r\n" + headers + "\r\nText",
        })
        {
            Assert.Throws<EmailResourceLimitException>(() => MimeMessage.Load(Encoding.ASCII.GetBytes(text), options));
            Assert.NotNull(MimeMessage.Load(Encoding.ASCII.GetBytes(text), new MimeReadOptions { MaxHeaders = 11 }));
        }
    }

    [Fact]
    public void Load_DefaultLimits()
    {
        Assert.Throws<EmailResourceLimitException>(() => MimeMessage.Load(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("a:\n", 875_000)))));

        // 100 multiparts of 9,900 parts, fewer than the limit of each multipart
        var inner = "--b\nContent-Type: multipart/mixed; boundary=i\n\n" + string.Concat(Enumerable.Repeat("--i\n\n", 9_900)) + "--i--\n";
        var text = "Content-Type: multipart/mixed; boundary=b\n\n" + string.Concat(Enumerable.Repeat(inner, 100)) + "--b--\n";
        Assert.Throws<EmailResourceLimitException>(() => MimeMessage.Load(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void Load_MaxTotalParts()
    {
        // Two multiparts of three parts, one of them in an embedded message: 8 parts with the message and the multipart
        const string Inner = "Content-Type: multipart/mixed; boundary=i\r\n\r\n--i\r\n\r\n1\r\n--i\r\n\r\n2\r\n--i\r\n\r\n3\r\n--i--";
        const string Text = "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n" + Inner + "\r\n--b\r\nContent-Type: message/rfc822\r\n\r\n" + Inner + "\r\n--b--";
        var bytes = Encoding.ASCII.GetBytes(Text);
        Assert.Throws<EmailResourceLimitException>(() => MimeMessage.Load(bytes, new MimeReadOptions { MaxTotalParts = 8 }));
        Assert.HasCount(2, Assert.IsType<MimeMultipart>(MimeMessage.Load(bytes, new MimeReadOptions { MaxTotalParts = 9, MaxParts = 3 }).Body).Parts);
    }

    [Theory]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed--")]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed--\r\n")]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed-- \t\r\n")]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed-- \t")]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed--\r\nepilogue\r\n")]
    [InlineData("--mixed\r\nContent-Type: text/plain\r\n\r\nHello\r\n--mixed--\r\n\r\n")]
    [InlineData("--mixed\r\nContent-Type: multipart/alternative; boundary=\"alt\"\r\n\r\n--alt\r\nContent-Type: text/plain\r\n\r\nHello\r\n--alt\r\nContent-Type: text/html\r\n\r\n<p>Hello</p>\r\n--alt--\r\n\r\n--mixed\r\nContent-Type: text/plain\r\n\r\nAttachment\r\n--mixed--")]
    [InlineData("--mixed\r\nContent-Type: multipart/alternative; boundary=\"alt\"\r\n\r\n--alt\r\nContent-Type: text/plain\r\n\r\nHello\r\n--alt--\r\n\r\n--mixed\r\nContent-Type: text/plain\r\n\r\nAttachment\r\n--mixed--\r\n")]
    [InlineData("--mixed\r\nContent-Type: multipart/alternative; boundary=\"alt\"\r\n\r\n--alt\r\nContent-Type: text/plain\r\n\r\nHello\r\n--alt--\r\n--mixed--\r\n")]
    public void WriteTo_UnchangedMultipartWithCrLf_IsByteIdentical(string body)
    {
        var bytes = Encoding.ASCII.GetBytes("From: a@example.com\r\nTo: b@example.com\r\nSubject: test\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"mixed\"\r\n\r\n" + body);

        var written = MimeMessage.Load(bytes).ToByteArray();

        Assert.Equal(Encoding.ASCII.GetString(bytes), Encoding.ASCII.GetString(written));
    }

    [Theory]
    [InlineData("--mixed--\n", "--mixed--\r\n")]
    [InlineData("--mixed-- \n", "--mixed-- \r\n")]
    [InlineData("--mixed--\nepilogue\n", "--mixed--\r\nepilogue\n")]
    public void WriteTo_CloseDelimiterWithLf_WritesCrLf(string closeDelimiter, string expected)
    {
        var bytes = Encoding.ASCII.GetBytes("Content-Type: multipart/mixed; boundary=mixed\n\n--mixed\nContent-Type: text/plain\n\nHello\n" + closeDelimiter);

        var message = MimeMessage.Load(bytes);
        Assert.IsType<MimeMultipart>(message.Body).Parts[0].ContentId = "text";
        var written = Encoding.ASCII.GetString(message.ToByteArray());

        Assert.EndsWith("Hello\r\n" + expected, written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("=?utf-8?q?abc?=")]
    [InlineData("=?utf-8?B?YWJj?=")]
    [InlineData("x =?utf-8?q?abc?= y")]
    public void Load_BoundaryWithAnEncodedWord_IsReadAsWritten(string boundary)
    {
        // RFC 2047, section 5: an encoded word is not decoded in a parameter. The delimiters have the text of the parameter
        var text = $"Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\n--abc\r\n\r\nPreamble\r\n--{boundary}\r\n\r\nHello\r\n--{boundary}\r\nContent-Type: application/octet-stream; name=\"=?utf-8?q?caf=C3=A9?=.bin\"\r\n\r\nData\r\n--{boundary}--\r\n";
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(text));

        var multipart = Assert.IsType<MimeMultipart>(message.Body);
        Assert.Equal(boundary, multipart.ContentType.Boundary);
        Assert.HasCount(2, multipart.Parts);
        Assert.Equal("Hello", message.TextBody);
        Assert.Equal("caf\u00e9.bin", Assert.IsType<MimePart>(multipart.Parts[1]).FileName);

        multipart.Parts[0].ContentId = "text";
        var copy = Assert.IsType<MimeMultipart>(MimeMessage.Load(message.ToByteArray()).Body);
        Assert.Equal(boundary, copy.ContentType.Boundary);
        Assert.HasCount(2, copy.Parts);
    }

    [Fact]
    public void ToString_BoundaryWithAnEncodedWord_IsWrittenAsTheDelimiters()
    {
        var contentType = new MimeContentType("multipart", "mixed") { Boundary = "=?utf-8?q?abc?=" };

        Assert.Equal("multipart/mixed; boundary=\"=?utf-8?q?abc?=\"", contentType.ToString());
        Assert.Equal(contentType.Boundary, MimeContentType.Parse(contentType.ToString()).Boundary);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("message/rfc822")]
    public void Load_ContentTransferEncodingWithAnEncodedWord_IsNotApplied(string mimeType)
    {
        // "Subject: x" in base64
        const string Content = "U3ViamVjdDogeA==";
        var entity = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: {mimeType}\r\nContent-Transfer-Encoding: =?utf-8?q?base64?=\r\n\r\n{Content}")).Body;

        if (entity is MimeMessagePart part)
        {
            Assert.Null(part.Message.Subject);
        }
        else
        {
            var text = Assert.IsType<MimePart>(entity);
            Assert.Equal("=?utf-8?q?base64?=", text.ContentTransferEncoding);
            Assert.Equal(Content, text.GetText());
        }
    }

    [Theory]
    [InlineData("base64", "base64")]
    [InlineData("BASE64", "base64")]
    [InlineData("base64 (comment)", "base64")]
    [InlineData("(comment) base64", "base64")]
    [InlineData("(a (nested \\) comment) b) Base64 (c)", "base64")]
    [InlineData("\r\n base64\r\n (folded\r\n comment)", "base64")]
    [InlineData("base64;", "base64")]
    [InlineData("base64; x=y", "base64")]
    [InlineData("base64, base64", "base64")]
    [InlineData("\"base64\"", "base64")]
    [InlineData("\"base64\" (comment)", "base64")]
    [InlineData("x-other (comment)", "x-other")]
    [InlineData("(comment)", "(comment)")]
    [InlineData("", "")]
    public void Load_ContentTransferEncoding_IsReadAsAToken(string value, string expected)
    {
        // "Subject: x" in base64
        const string Content = "U3ViamVjdDogeA==";
        var text = Assert.IsType<MimePart>(MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: text/plain\r\nContent-Transfer-Encoding: {value}\r\n\r\n{Content}")).Body);
        Assert.Equal(expected, text.ContentTransferEncoding);
        Assert.Equal(expected is "base64" ? "Subject: x" : Content, text.GetText());

        var message = Assert.IsType<MimeMessagePart>(MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: message/rfc822\r\nContent-Transfer-Encoding: {value}\r\n\r\n{Content}")).Body);
        Assert.Equal(expected is "base64" ? "x" : null, message.Message.Subject);
    }

    [Theory]
    [InlineData("base64 (comment)", "base64 (comment)")]
    [InlineData("base64;", "base64")]
    [InlineData("\"Base64\"", "base64")]
    [InlineData("\"quoted-printable\"; x=y", "quoted-printable")]
    public void WriteTo_ContentEncodedAgain_WritesAValidContentTransferEncoding(string value, string expected)
    {
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: text/plain\r\nContent-Transfer-Encoding: {value}\r\n\r\nAAAA"));
        var part = Assert.IsType<MimePart>(message.Body);
        part.SetText("Caf\u00e9");

        var copy = MimeMessage.Load(message.ToByteArray());

        Assert.Equal(expected, copy.Body.Headers.Find("Content-Transfer-Encoding")?.RawValue.Trim());
        Assert.Equal("Caf\u00e9", Assert.IsType<MimePart>(copy.Body).GetText().TrimEnd('\r', '\n'));
    }

    [Theory]
    [InlineData("base64 (comment)")]
    [InlineData("\"base64\"")]
    [InlineData("base64;")]
    public void WriteTo_ChangedEmbeddedMessageWithAContentTransferEncoding_IsReadBack(string value)
    {
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: {value}\r\n\r\nU3ViamVjdDogeA==\r\n--b--\r\n"));
        var embedded = Assert.IsType<MimeMessagePart>(Assert.Single(Assert.IsType<MimeMultipart>(message.Body).Parts));
        Assert.Equal("x", embedded.Message.Subject);
        embedded.Message.Subject = "y";

        var copy = MimeMessage.Load(message.ToByteArray());

        Assert.Equal("y", Assert.IsType<MimeMessagePart>(Assert.Single(Assert.IsType<MimeMultipart>(copy.Body).Parts)).Message.Subject);
    }

    [Fact]
    public void WriteTo_NonAsciiBoundary_WritesDelimitersAsRead()
    {
        var bytes = Encoding.UTF8.GetBytes("Content-Type: multipart/mixed; boundary=\"b\u00e9\"\r\n\r\n--b\u00e9\r\nContent-Type: text/plain\r\n\r\nHello\r\n--b\u00e9--\r\n");
        var message = MimeMessage.Load(bytes);

        var copy = MimeMessage.Load(message.ToByteArray());

        Assert.Equal("Hello", copy.TextBody);
    }

    [Fact]
    public void WriteTo_NewMultipartWithEpilogue_WritesLineBreakAfterCloseDelimiter()
    {
        var multipart = new MimeMultipart { Epilogue = "epilogue"u8.ToArray() };
        multipart.ContentType = new MimeContentType("multipart", "mixed") { Boundary = "b" };
        var text = new MimePart();
        text.SetText("Hello");
        multipart.Parts.Add(text);
        var message = new MimeMessage { Body = multipart };

        var written = Encoding.ASCII.GetString(message.ToByteArray());

        Assert.EndsWith("\r\n--b--\r\nepilogue", written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("base64", "\r\n")]
    [InlineData("base64", "\n")]
    [InlineData("quoted-printable", "\r\n")]
    [InlineData("quoted-printable", "\n")]
    public void WriteTo_EncodedEmbeddedMessage_KeepsTheEnclosingDelimiters(string encoding, string lineBreak)
    {
        // The decoded message contains a line that is the delimiter of the enclosing multipart
        var embedded = string.Join(lineBreak, "Subject: inner", "", "--b", "Content-Type: text/plain", "", "hidden", "");
        var encoded = encoding is "base64" ? Encoding.ASCII.GetString(MimeEncoding.EncodeBase64(Encoding.ASCII.GetBytes(embedded))) : embedded.Replace("--b", "=2D-b", StringComparison.Ordinal);
        var bytes = Encoding.ASCII.GetBytes($"Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: message/rfc822\r\nContent-Transfer-Encoding: {encoding}\r\n\r\n{encoded}\r\n--b--\r\n");

        var message = MimeMessage.Load(bytes);
        Assert.IsType<MimeMessagePart>(Assert.Single(Assert.IsType<MimeMultipart>(message.Body).Parts)).Message.Headers.Add("X-Note", "added");
        var read = MimeMessage.Load(message.ToByteArray());

        Assert.Null(read.TextBody);
        var part = Assert.IsType<MimeMessagePart>(Assert.Single(Assert.IsType<MimeMultipart>(read.Body).Parts));
        Assert.Equal("base64", part.Headers["Content-Transfer-Encoding"]);
        Assert.Equal("inner", part.Message.Subject);
        Assert.Equal(Encoding.ASCII.GetBytes(string.Join(lineBreak, "--b", "Content-Type: text/plain", "", "hidden", "")), Assert.IsType<MimePart>(part.Message.Body).GetContent());
    }

    [Theory]
    [InlineData("=?UTF-8?B?w4lsb2RpZQ==?=", "Élodie")]
    [InlineData("=?iso-8859-1?q?Andr=E9?= =?utf-8?q?_J=C3=BCrgen?=", "André Jürgen")]
    [InlineData("a =?utf-8?q?b?= c", "a b c")]
    [InlineData("=?utf-8*fr?q?caf=C3=A9?=", "café")]
    [InlineData("=?unknown?q?x?=", "x")]
    [InlineData("=?utf-8?x?invalid?=", "=?utf-8?x?invalid?=")]
    [InlineData("no encoded word", "no encoded word")]
    [InlineData("=?utf-8?q?a?= =?utf-8?q?unterminated", "a =?utf-8?q?unterminated")]
    // A character split between two words of the same charset, in base64 and in quoted-printable
    [InlineData("=?utf-8?B?5pel5g==?= =?UTF-8?B?nKw=?=", "日本")]
    [InlineData("=?utf-8?q?caf=C3?= =?utf-8?q?=A9_ol=C3?= =?utf-8?q?=A9?=", "café olé")]
    [InlineData("=?shift_jis?B?k/o=?= =?shift_jis?B?lg==?= =?shift_jis?B?ew==?=", "日本")]
    // The words of another charset or after a text are not joined
    [InlineData("=?utf-8?q?=C3?= =?iso-8859-1?q?=A9?=", "Ã©")]
    [InlineData("=?utf-8?q?=C3?= x =?utf-8?q?=A9?=", "Ã x ©")]
    [InlineData("=?utf-8?q?=E9?= =?utf-8?q?=C3=A9?=", "éé")]
    public void DecodeHeaderValue(string value, string expected)
    {
        Assert.Equal(expected, MimeEncoding.DecodeHeaderValue(value));
    }

    [Fact]
    public void DecodeHeaderValue_ManyUnterminatedWords_TakesALinearTime()
    {
        // Quadratic, the search of the end of each word would take minutes
        var value = string.Concat(Enumerable.Repeat("=?utf-8?q?a", 100_000));
        Assert.Equal(value, MimeEncoding.DecodeHeaderValue(value));
        Assert.Equal("a " + value, MimeEncoding.DecodeHeaderValue("=?utf-8?q?a?= " + value));
    }

    [Theory]
    [InlineData("Réunion à Zürich \xFF", "Réunion à Zürich \uFFFD")]
    [InlineData("Réunion \xC3", "Réunion \uFFFD")]
    public void GetText_InvalidUtf8_KeepsTheOtherCharacters(string text, string expected)
    {
        // The characters of the text are in UTF-8, except the last one
        byte[] content = [.. Encoding.UTF8.GetBytes(text[..^1]), (byte)text[^1]];
        var part = new MimePart { ContentType = MimeContentType.Parse("text/plain; charset=utf-8") };
        part.SetContent(content);
        Assert.Equal(expected, part.GetText());

        // A text in Latin-1, whatever its charset says
        part.SetContent(Encoding.Latin1.GetBytes("Réunion à Zürich"));
        Assert.Equal("Réunion à Zürich", part.GetText());
    }

    [Fact]
    public void WriteTo_LongWords_AreWrittenOnShortLines()
    {
        var subject = new string('a', 2000);
        var fileName = new string('日', 200) + ".pdf";
        var asciiName = new string('b', 2000) + "%.pdf";
        var multipart = new MimeMultipart();
        foreach (var name in new[] { fileName, asciiName })
        {
            multipart.Parts.Add(new MimePart { ContentType = new MimeContentType("application", "pdf") { Name = name }, ContentDisposition = new MimeContentDisposition("attachment") { FileName = name } });
        }

        var bytes = new MimeMessage { Subject = subject, From = [new MailboxAddress(subject, "a@example.com")], Body = multipart }.ToByteArray();
        Assert.All(Encoding.ASCII.GetString(bytes).Split("\r\n"), line => Assert.InRange(line.Length, 0, 998));
        var copy = MimeMessage.Load(bytes);
        Assert.Equal(subject, copy.Subject);
        Assert.Equal(subject, copy.From.Single().Name);
        Assert.Equal([fileName, asciiName], copy.Attachments.Select(part => part.ContentDisposition?.FileName));
        Assert.Equal([fileName, asciiName], copy.Attachments.Select(part => part.ContentType.Name));
    }

    [Theory]
    [InlineData("ASCII")]
    [InlineData("Réunion à Zürich 😀")]
    [InlineData("A very long subject with non-ASCII characters éèàùç that must be split into several encoded words because each one is limited")]
    public void EncodeHeaderText_RoundTrip(string value)
    {
        var encoded = MimeEncoding.EncodeHeaderText(value);
        Assert.True(MimeEncoding.IsPrintableAscii(encoded));
        Assert.All(encoded.Split(' ').Where(word => word.StartsWith("=?", StringComparison.Ordinal)), word => Assert.InRange(word.Length, 1, 75));
        Assert.Equal(value, MimeEncoding.DecodeHeaderValue(encoded));
    }

    [Fact]
    public void ContentId_EncodedWordIsNotDecoded()
    {
        // =?utf-8?B?YQpi?= is "a\nb": a msg-id has no encoded words, its text is the identifier
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes("Content-ID: <=?utf-8?B?YQpi?=@example.com>\r\n\r\nbody"));

        Assert.Equal("=?utf-8?B?YQpi?=@example.com", message.Body.ContentId);
    }

    [Fact]
    public void QuotedPrintable_RoundTrip()
    {
        var text = "Ligne avec é et = et une fin d'espace \r\n" + new string('x', 200) + "\r\nfin\t";
        var encoded = MimeEncoding.EncodeQuotedPrintable(Encoding.UTF8.GetBytes(text));
        Assert.All(Encoding.ASCII.GetString(encoded).Split("\r\n"), line => Assert.InRange(line.Length, 0, 76));
        Assert.Equal(text, Encoding.UTF8.GetString(MimeEncoding.DecodeQuotedPrintable(encoded)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\t ")]
    [InlineData("QQ==")]
    [InlineData("QUI=")]
    [InlineData("QUJD")]
    [InlineData("QR==")]
    [InlineData("QUJ=")]
    [InlineData("QUI")]
    [InlineData("QQ")]
    [InlineData("Q")]
    [InlineData("QQ==QQ==")]
    [InlineData("QQ==\r\nQUJD\r\n")]
    [InlineData("QU\r\nJD")]
    [InlineData("QUJD\r\nQU\r\nJD\r\n")]
    [InlineData("QUJD=QUJD")]
    [InlineData("QU=JD")]
    [InlineData("QQ=\r\n=")]
    [InlineData("====")]
    [InlineData("=QUJD")]
    [InlineData("-_-_")]
    [InlineData("+/+/")]
    [InlineData("+/-_\r\n")]
    [InlineData("QUJD!QUJD")]
    [InlineData("QUJD\fQUJD")]
    [InlineData("QUJD\vQUJD")]
    [InlineData("QUJD\0")]
    [InlineData("QUJDéQUJD")]
    [InlineData("QU JD QU JD")]
    [InlineData("QUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJDQUJD\r\nQQ==\r\n")]
    public void Base64_Decode_MatchesLenientDecoder(string text)
    {
        var data = Encoding.Latin1.GetBytes(text);
        var expected = MimeEncodingReference.DecodeBase64(data);
        Assert.Equal(expected, MimeEncoding.DecodeBase64(data));
        Assert.Equal(expected, MimeEncoding.DecodeBase64Lenient(data));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Base64_Decode_RandomInputs_MatchLenientDecoder()
    {
        // Random text over the characters the decoders treat differently, and encoded content with random changes
        const string Alphabet = "ABCXYZabcxyz019+/-_=   \r\n\t\f!.\0é";
        var random = new Random(42);
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            byte[] data;
            if (iteration % 2 == 0)
            {
                data = new byte[random.Next(0, 200)];
                for (var i = 0; i < data.Length; i++)
                {
                    data[i] = (byte)Alphabet[random.Next(Alphabet.Length)];
                }
            }
            else
            {
                var content = new byte[random.Next(0, 300)];
                random.NextBytes(content);
                data = MimeEncodingReference.EncodeBase64(content);
                for (var changes = random.Next(0, 3); changes > 0 && data.Length > 0; changes--)
                {
                    data[random.Next(data.Length)] = (byte)Alphabet[random.Next(Alphabet.Length)];
                }
            }

            var expected = MimeEncodingReference.DecodeBase64(data);
            Assert.True(expected.AsSpan().SequenceEqual(MimeEncoding.DecodeBase64(data)), Encoding.Latin1.GetString(data));
            Assert.True(expected.AsSpan().SequenceEqual(MimeEncoding.DecodeBase64Lenient(data)), Encoding.Latin1.GetString(data));
        }
    }

    [Theory]
    [InlineData("--XYZ", "preamble\r\n--XYZ\r\nContent-Type: text/plain\r\n\r\nHello --XYZ\r\n--XYZ \t\r\n\r\nWorld\r\n--XYZx\r\n--XYZ--\r\nepilogue\r\n--XYZ\r\n")]
    [InlineData("--XYZ", "--XYZ\npart\n--XYZ--  \n")]
    [InlineData("--XYZ", "--XYZ\npart\n--XYZ-\n--XYZ")]
    [InlineData("--XYZ", "--XYZ--")]
    [InlineData("--XYZ", "")]
    [InlineData("--outer", "--outer\r\nContent-Type: multipart/mixed; boundary=inner\r\n\r\n--inner\r\n\r\na\r\n--inner--\r\n--outer--")]
    [InlineData("----", "----------\n--- --\n------\n")]
    [InlineData("--a\nb", "--a\nb\n")]
    [InlineData("--XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ", "--XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZx\n--XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ\npart\n--XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ--\n")]
    public void Multipart_FindDelimiterLine_MatchesLineByLineSearch(string delimiter, string content)
    {
        var expected = MimeBoundaryReference.Scan(Encoding.UTF8.GetBytes(content), Encoding.UTF8.GetBytes(delimiter));
        var actual = MimeBoundaryReference.ScanWithParser(Encoding.UTF8.GetBytes(content), Encoding.UTF8.GetBytes(delimiter));
        Assert.Equal(expected.Lines, actual.Lines);
        Assert.Equal(expected.Position, actual.Position);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Multipart_FindDelimiterLine_RandomInputs_MatchLineByLineSearch()
    {
        // Random text over the characters of the delimiter, the line breaks and the transport padding, then text made of parts of
        // a delimiter longer than the bytes the parser searches
        var alphabet = "-XYZ\n\r \tab"u8.ToArray();
        var longDelimiter = "--XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ-XYZ"u8.ToArray();
        byte[][] tokens = [longDelimiter, longDelimiter[..32], longDelimiter[..33], "--"u8.ToArray(), "\n"u8.ToArray(), "\r\n"u8.ToArray(), " "u8.ToArray(), "\t"u8.ToArray(), "a"u8.ToArray(), "-"u8.ToArray()];
        var random = new Random(42);
        for (var iteration = 0; iteration < 40_000; iteration++)
        {
            byte[] delimiter;
            var data = new List<byte>();
            if (iteration % 2 == 0)
            {
                delimiter = "--XYZ"u8.ToArray();
                for (var length = random.Next(0, 80); length > 0; length--)
                {
                    data.Add(alphabet[random.Next(alphabet.Length)]);
                }
            }
            else
            {
                delimiter = longDelimiter;
                for (var count = random.Next(0, 12); count > 0; count--)
                {
                    data.AddRange(tokens[random.Next(tokens.Length)]);
                }
            }

            var expected = MimeBoundaryReference.Scan(data.ToArray(), delimiter);
            var actual = MimeBoundaryReference.ScanWithParser(data.ToArray(), delimiter);
            Assert.Equal(expected.Lines, actual.Lines);
            Assert.Equal(expected.Position, actual.Position);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Base64_Encode_MatchesConvert()
    {
        var random = new Random(42);
        foreach (var length in Enumerable.Range(0, 300).Concat([1024, 57 * 100, 57 * 100 + 1, 65536, 1024 * 1024]))
        {
            var data = new byte[length];
            random.NextBytes(data);
            var encoded = MimeEncoding.EncodeBase64(data);
            Assert.Equal(MimeEncodingReference.EncodeBase64(data), encoded);
            Assert.Equal(data, MimeEncoding.DecodeBase64(encoded));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void QuotedPrintable_RandomInputs_MatchScalarImplementation()
    {
        // Lines of every length around the limit of 76 characters, with the bytes the encoder and the decoder treat differently
        const string Alphabet = "aZ09=_ \t\r\n?~!\0\u007f\u0080éÿAF";
        var random = new Random(42);
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            var data = new byte[random.Next(0, 400)];
            var literalOnly = iteration % 3 == 0;
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = literalOnly && random.Next(8) != 0 ? (byte)'x' : (byte)Alphabet[random.Next(Alphabet.Length)];
            }

            var encoded = MimeEncoding.EncodeQuotedPrintable(data);
            Assert.True(MimeEncodingReference.EncodeQuotedPrintable(data).AsSpan().SequenceEqual(encoded), Encoding.Latin1.GetString(data));
            foreach (var input in new[] { data, encoded })
            {
                Assert.True(MimeEncodingReference.DecodeQuotedPrintable(input).AsSpan().SequenceEqual(MimeEncoding.DecodeQuotedPrintable(input)), Encoding.Latin1.GetString(input));
                Assert.True(MimeEncodingReference.DecodeQuotedPrintable(input, encodedWord: true).AsSpan().SequenceEqual(MimeEncoding.DecodeQuotedPrintable(input, encodedWord: true)), Encoding.Latin1.GetString(input));
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("=")]
    [InlineData("= ")]
    [InlineData("=\t \r\n")]
    [InlineData("a=\rb")]
    [InlineData("a=\nb")]
    [InlineData("a= \r\nb")]
    [InlineData("=4")]
    [InlineData("=41")]
    [InlineData("=4G")]
    [InlineData("=e9=E9")]
    [InlineData("a_b=5F_")]
    [InlineData("a=b= c")]
    [InlineData("trailing space \r\ntrailing tab\t\nend ")]
    [InlineData("lone\rcarriage return")]
    public void QuotedPrintable_EdgeCases_MatchScalarImplementation(string text)
    {
        var data = Encoding.Latin1.GetBytes(text);
        Assert.Equal(MimeEncodingReference.EncodeQuotedPrintable(data), MimeEncoding.EncodeQuotedPrintable(data));
        Assert.Equal(MimeEncodingReference.DecodeQuotedPrintable(data), MimeEncoding.DecodeQuotedPrintable(data));
        Assert.Equal(MimeEncodingReference.DecodeQuotedPrintable(data, encodedWord: true), MimeEncoding.DecodeQuotedPrintable(data, encodedWord: true));
    }

    [Theory]
    [InlineData("text/plain; charset=\"utf-8\"; format=flowed", "text/plain", "charset", "utf-8")]
    [InlineData("application/octet-stream; name*0*=utf-8''r%C3%A9; name*1=sum%C3%A9.txt", "application/octet-stream", "name", "résum%C3%A9.txt")]
    [InlineData("application/octet-stream; name*=iso-8859-1'fr'caf%E9.txt", "application/octet-stream", "name", "café.txt")]
    [InlineData("TEXT/HTML ; CHARSET = us-ascii (comment)", "TEXT/HTML", "charset", "us-ascii")]
    [InlineData("garbage", "text/plain", "charset", null)]
    public void ContentType_Parse(string value, string mimeType, string parameter, string? expected)
    {
        var contentType = MimeContentType.Parse(value);
        Assert.Equal(mimeType, contentType.MimeType);
        Assert.Equal(expected, contentType.Parameters.TryGetValue(parameter, out var actual) ? actual : null);
    }

    [Fact]
    public void EncodeHeaderText_UnpairedSurrogateIsWrittenAsItIsRead()
    {
        // The unpaired surrogate is at the end of an encoded word
        for (var length = 38; length < 48; length++)
        {
            var formatted = MimeEncoding.EncodeHeaderText(new string('a', length) + "\uD843bcdefgh");
            var read = MimeEncoding.DecodeHeaderValue(formatted);
            Assert.Equal(new string('a', length) + "\uFFFDbcdefgh", read);
            Assert.Equal(formatted, MimeEncoding.EncodeHeaderText(read));
        }
    }

    [Fact]
    public void ContentType_ParametersKeepTheirOrder()
    {
        var contentType = MimeContentType.Parse("text/plain; name=a; filename*=utf-8''%C3%A9; charset=x; title*0=b; NAME*=utf-8''c; title*1=d");
        string[] expected = ["name=c", "filename=é", "charset=x", "title=bd"];
        Assert.Equal(expected, contentType.Parameters.Select(parameter => parameter.Key + "=" + parameter.Value));
        Assert.Equal(expected, MimeContentType.Parse(contentType.ToString()).Parameters.Select(parameter => parameter.Key + "=" + parameter.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a\r\nb")]
    [InlineData("a;b")]
    [InlineData("a=b")]
    [InlineData("a*0")]
    [InlineData("a(b)")]
    [InlineData("a\u2028b")]
    public void ContentType_NameThatIsNotReadBackIsRejected(string name)
    {
        var contentType = new MimeContentType("text", "plain");
        Assert.ThrowsAny<ArgumentException>(() => contentType.Parameters[name] = "value");
        Assert.ThrowsAny<ArgumentException>(() => contentType.Parameters.Add(name, "value"));
        Assert.ThrowsAny<ArgumentException>(() => new MimeContentDisposition("attachment").Parameters[name] = "value");
        Assert.Empty(contentType.Parameters);
        if (!name.Contains('=', StringComparison.Ordinal) && !name.Contains('*', StringComparison.Ordinal))
        {
            Assert.ThrowsAny<ArgumentException>(() => new MimeContentType(name, "plain"));
            Assert.ThrowsAny<ArgumentException>(() => contentType.MediaSubtype = name);
            Assert.ThrowsAny<ArgumentException>(() => new MimeContentDisposition(name));
        }
    }

    [Theory]
    [InlineData("text/pl\"ain; na\"me=a; n,b=c")]
    [InlineData("te=xt/plain; :=a; \u00E9=c")]
    public void ContentType_NamesThatAreReadCanBeWritten(string value)
    {
        var contentType = MimeContentType.Parse(value);
        Assert.HasCount(2, contentType.Parameters);
        Assert.Equal(contentType.ToString(), MimeContentType.Parse(contentType.ToString()).ToString());
        Assert.Equal(value, contentType.ToString());
    }

    [Theory]
    [InlineData("a>\r\nQ: 1", "aQ: 1")]
    [InlineData("<a@b>", "a@b")]
    [InlineData("a b", "a b")]
    [InlineData("<>", null)]
    [InlineData(null, null)]
    public void ContentId_CharactersThatEndItAreNotWritten(string? contentId, string? expected)
    {
        var part = new MimePart { ContentId = contentId };
        Assert.Equal(expected, part.ContentId);
        Assert.Equal(expected is null ? null : "<" + expected + ">", part.Headers["Content-ID"]);
    }

    [Fact]
    public void ContentType_OfAnAttachmentIsNotATypeWithOtherParameters()
    {
        // The type of an attachment comes from the file
        var message = new EmailMessage();
        message.Attachments.Add(new EmailAttachment { FileName = "a.txt", ContentType = "text/pl ain; x=y; name=other", Content = "a"u8.ToArray() });
        var attachment = Assert.Single(EmailMessage.FromMime(MimeMessage.Load(message.ToMime().ToByteArray())).Attachments);
        Assert.Equal("a.txt", attachment.FileName);
        Assert.Equal("text/pl", attachment.ContentType);
    }

    [Fact]
    public void ContentType_ParameterWithoutNameIsIgnored()
    {
        var contentType = MimeContentType.Parse("text/plain; *=utf-8''a; *0=b; charset=x");
        Assert.Equal(["charset=x"], contentType.Parameters.Select(parameter => parameter.Key + "=" + parameter.Value));
        Assert.Equal("text/plain; charset=x", contentType.ToString());
    }

    [Theory]
    [InlineData('\u0085')]
    [InlineData('\u2028')]
    [InlineData('\f')]
    public void MailboxAddress_LineBreakInAddressIsWrittenAsItIsRead(char lineBreak)
    {
        var message = new EmailMessage { From = new MailboxAddress("Alice", "a" + lineBreak + "b@example.com") };
        var first = EmailMessage.FromMime(MimeMessage.Load(message.ToMime().ToByteArray()));
        var second = EmailMessage.FromMime(MimeMessage.Load(first.ToMime().ToByteArray()));
        Assert.Equal("\"a b\"@example.com", first.From?.Address);
        Assert.Equal(first.From, second.From);
    }

    [Theory]
    [InlineData("alice@ (", "alice@")]
    [InlineData("\"alice", "alice")]
    [InlineData("alice@example.com (a", "alice@example.com a")]
    public void MailboxAddress_InvalidAddressDoesNotHideTheNextOne(string address, string expected)
    {
        var formatted = MailboxAddress.FormatList([new MailboxAddress("A", address), new MailboxAddress("B", "(b)\"@example.com"), new MailboxAddress("C", "c@example.com")]);
        var addresses = MailboxAddress.ParseList(formatted);
        Assert.Equal(["A", "B", "C"], addresses.Select(item => item.Name));
        Assert.Equal(expected, addresses[0].Address);
        Assert.Equal("c@example.com", addresses[2].Address);
        Assert.Equal(formatted, MailboxAddress.FormatList(addresses));
    }

    [Theory]
    [InlineData("alice@example.com(comment)", "alice@example.com")]
    [InlineData("alice@example.com(a).org", "alice@example.com.org")]
    [InlineData("alice(comment)@example.com", "\"alice(comment)\"@example.com")]
    public void MailboxAddress_InvalidAddressWithCommentIsWrittenAsItIsRead(string address, string expected)
    {
        var formatted = new MailboxAddress(name: null, address).ToHeaderValue();
        Assert.Equal(expected, Assert.Single(MailboxAddress.ParseList(formatted)).Address);
        Assert.Equal(formatted, MailboxAddress.FormatList(MailboxAddress.ParseList(formatted)));
    }

    [Theory]
    [InlineData("John Doe <a@b>", "John Doe")]
    [InlineData("John  Doe\t(comment) Jr <a@b>", "John Doe Jr")]
    [InlineData("\"John Doe\" <a@b>", "John Doe")]
    [InlineData("\"Doe, \\\"John\\\"\" (comment) <a@b>", "Doe, \"John\"")]
    [InlineData("\"John\" Doe <a@b>", "John Doe")]
    [InlineData("John \"\\D\"oe \"Jr\" <a@b>", "John D oe Jr")]
    [InlineData("John \"\" Doe <a@b>", "John  Doe")]
    [InlineData("\"\" John <a@b>", "John")]
    [InlineData("\"\r\n\" John <a@b>", "John")]
    [InlineData("\"\" <a@b>", null)]
    public void MailboxAddress_ParseName(string value, string? expected)
    {
        var address = Assert.Single(MailboxAddress.ParseList(value));
        Assert.Equal(expected, address.Name);
        Assert.Equal("a@b", address.Address);
    }

    [Theory]
    [InlineData("a . b @ c . d", "a.b@c.d")]
    [InlineData("a.(comment)b@c.d", "a.b@c.d")]
    [InlineData("\"a b\".c@[192.0.2.1]", "\"a b\".c@[192.0.2.1]")]
    [InlineData("<@x,@y:a.b@c.d>", "a.b@c.d")]
    public void MailboxAddress_ParseAddress(string value, string expected) => Assert.Equal(expected, Assert.Single(MailboxAddress.ParseList(value)).Address);

    [Fact]
    public void ReadValues_FollowTheChangesOfTheHeaders()
    {
        var message = MimeMessage.Load("Subject: a\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\nContent-Type: text/plain; name=a.txt\r\nContent-Disposition: inline\r\n\r\nText\r\n--b\r\nContent-Type: text/html; name=b.html\r\n\r\nHtml\r\n--b--\r\n"u8.ToArray());
        var part = Assert.IsType<MimePart>(Assert.IsType<MimeMultipart>(message.Body).Parts[0]);
        Assert.Equal("Text", message.TextBody);
        Assert.Equal("a.txt", part.FileName);
        Assert.Empty(message.Attachments);

        part.Headers.Set("Content-Disposition", MimeHeader.CreateRaw("Content-Disposition", "attachment; filename=c.txt"));
        Assert.Null(message.TextBody);
        Assert.Equal("c.txt", part.FileName);
        Assert.Same(part, Assert.Single(message.Attachments));

        part.Headers.RemoveAll("Content-Disposition");
        part.ContentType = new MimeContentType("text", "html") { Name = "d.html" };
        Assert.Equal("Text", message.HtmlBody);
        Assert.Equal("d.html", part.FileName);

        part.Headers.RemoveAll("Content-Type");
        Assert.Equal("Text", message.TextBody);
        Assert.Equal("Html", message.HtmlBody);
        Assert.Null(part.FileName);
    }

    [Theory]
    [InlineData("--b\r\nContent-Type: multipart/mixed; boundary=c\r\nContent-Disposition: attachment\r\n\r\n--c\r\n\r\nAttached\r\n--c\r\nContent-Type: text/html\r\n\r\nAttached html\r\n--c--\r\n", null, null, 2)]
    [InlineData("--b\r\nContent-Type: multipart/alternative; boundary=c\r\nContent-Disposition: ATTACHMENT; filename=a\r\n\r\n--c\r\n\r\nAttached\r\n--c\r\nContent-Type: text/html\r\n\r\nAttached html\r\n--c--\r\n--b\r\n\r\nText\r\n--b\r\nContent-Type: text/html\r\n\r\nHtml\r\n", "Text", "Html", 2)]
    [InlineData("--b\r\nContent-Type: multipart/alternative; boundary=c\r\nContent-Disposition: inline\r\n\r\n--c\r\n\r\nText\r\n--c\r\nContent-Type: text/html\r\n\r\nHtml\r\n--c--\r\n", "Text", "Html", 0)]
    public void Bodies_AttachedMultipart_IsSkipped(string parts, string? text, string? html, int attachmentCount)
    {
        // The disposition of the message does not hide its body
        foreach (var disposition in new[] { "", "Content-Disposition: attachment\r\n" })
        {
            var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: multipart/mixed; boundary=b\r\n{disposition}\r\n{parts}--b--\r\n"));
            Assert.Equal(text, message.TextBody);
            Assert.Equal(html, message.HtmlBody);
            Assert.HasCount(attachmentCount, message.Attachments);
        }
    }

    [Theory]
    [InlineData("; start=\"<root>\"", "Html root")]
    [InlineData("; start=root", "Html root")]
    [InlineData("; START=\"<root>\"", "Html root")]
    [InlineData("; start=\"<other>\"", "Html resource")]
    [InlineData("; start=\"<>\"", "Html resource")]
    [InlineData("", "Html resource")]
    public void Bodies_MultipartRelated_StartParameter(string parameter, string expected)
    {
        var resource = "--b\r\nContent-Type: text/html\r\nContent-ID: <resource>\r\n\r\nHtml resource\r\n";
        var root = "--b\r\nContent-Type: text/html\r\nContent-ID: <root>\r\n\r\nHtml root\r\n";
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: multipart/related; boundary=b{parameter}\r\n\r\n{resource}{root}--b--\r\n"));
        Assert.Equal(expected, message.HtmlBody);
        Assert.Single(message.Attachments);
        Assert.Null(message.TextBody);

        // The root has several forms of the body
        var alternative = "--b\r\nContent-Type: multipart/alternative; boundary=c\r\nContent-ID: <root>\r\n\r\n--c\r\n\r\nText root\r\n--c\r\nContent-Type: text/html\r\n\r\nHtml root\r\n--c--\r\n";
        message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: multipart/related; boundary=b{parameter}\r\n\r\n{resource}{alternative}--b--\r\n"));
        Assert.Equal(expected, message.HtmlBody);
        Assert.Equal("Text root", message.TextBody);

        // The start parameter has a meaning in multipart/related only
        message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Content-Type: multipart/mixed; boundary=b{parameter}\r\n\r\n{resource}{root}--b--\r\n"));
        Assert.Equal("Html resource", message.HtmlBody);
    }

    [Theory]
    [InlineData("<a@x> <b@x>", "a@x|b@x")]
    [InlineData("(replaces <old@x>) <new@x>", "new@x")]
    [InlineData("<a@x> (then <old@x>) <b@x> (<other@x>)", "a@x|b@x")]
    [InlineData("(a (b <old@x>) \\) <old@y>) <new@x>", "new@x")]
    [InlineData("\"Smith <smith@x>\" of <new@x>", "new@x")]
    [InlineData("\"a \\\" <old@x>\"<new@x>", "new@x")]
    [InlineData("<a@x> (never ends <b@x>", "a@x|b@x")]
    [InlineData("(never ends (closed) <a@x> \"never ends <b@x>", "a@x|b@x")]
    [InlineData("<a(b@x> <c\"d@x>", "a(b@x|c\"d@x")]
    [InlineData("a@x", "a@x")]
    [InlineData("(comment <old@x>) a@x (comment)", "a@x")]
    [InlineData("\"a\"@x (comment)", "\"a\"@x")]
    [InlineData("<> a@x", "a@x")]
    [InlineData("a b", "")]
    [InlineData("(a@x)", "")]
    [InlineData("a@x <b@x", "")]
    public void Identifiers_IgnoreCommentsAndQuotedStrings(string value, string expected)
    {
        var message = MimeMessage.Load(Encoding.ASCII.GetBytes($"Message-ID: {value}\r\nIn-Reply-To: {value}\r\nReferences: {value}\r\n\r\nText"));
        var ids = expected.Split('|', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(ids, message.References);
        Assert.Equal(ids.FirstOrDefault(), message.MessageId);
        Assert.Equal(ids.FirstOrDefault(), message.InReplyTo);
    }

    [Fact]
    public void Identifiers_UnterminatedComments_AreReadInLinearTime()
    {
        var message = new MimeMessage();
        message.Headers.Set("References", MimeHeader.CreateRaw("References", string.Concat(Enumerable.Repeat("(\"", 500_000)) + "<a@x>"));
        Assert.Equal(["a@x"], message.References);
    }

    [Fact]
    public void ReadValues_AreCopies()
    {
        var data = "Content-Type: text/plain; charset=utf-8; name=a.txt\r\nContent-Disposition: attachment; filename=b.txt\r\n\r\nText"u8.ToArray();
        var message = MimeMessage.Load(data);
        var body = Assert.IsType<MimePart>(message.Body);

        var contentType = body.ContentType;
        var names = contentType.Parameters.Keys;
        contentType.MediaSubtype = "html";
        contentType.Parameters.Remove("charset");
        contentType.Parameters["x"] = "y";
        Assert.Equal(["name", "x"], names.Order(StringComparer.Ordinal));
        Assert.HasCount(2, contentType.Parameters);
        Assert.Null(contentType.Charset);

        var disposition = body.ContentDisposition;
        Assert.NotNull(disposition);
        disposition.Disposition = "inline";
        disposition.FileName = "c.txt";
        Assert.Equal("inline; filename=c.txt", disposition.ToString());

        Assert.Equal("text/plain; charset=utf-8; name=a.txt", body.ContentType.ToString());
        Assert.Equal("attachment; filename=b.txt", body.ContentDisposition?.ToString());
        Assert.Equal("b.txt", body.FileName);
        Assert.True(body.IsAttachment);
        Assert.Equal(data, message.ToByteArray());
    }

    [Fact]
    public void Headers_DoNotChangeWithTheBytesTheyWereReadFrom()
    {
        var data = "Subject: Hello\r\nX-Folded: a\r\n b\r\n\r\nText"u8.ToArray();
        var message = MimeMessage.Load(data);
        data.AsSpan().Fill((byte)'x');
        Assert.Equal("Hello", message.Subject);
        Assert.Equal("a b", message.Headers.Find("X-Folded")?.RawValue);
        Assert.Equal("X-Folded: a\r\n b\r\n"u8.ToArray(), message.Headers.Find("X-Folded")?.RawBytes);
    }

    [Fact]
    public void ContentType_ParametersWithSectionsReplaceTheOtherOnes()
    {
        var contentType = MimeContentType.Parse("text/plain; Name=a; x=1; name*1=c; name*0=b; X=2; charset==?utf-8?Q?=C3=A9?=; boundary==?utf-8?Q?a?=");
        Assert.Equal(["Name=bc", "x=1", "charset=é", "boundary==?utf-8?Q?a?="], contentType.Parameters.Select(parameter => parameter.Key + "=" + parameter.Value));
    }

    [Fact]
    public void ContentType_FormatNonAscii()
    {
        var contentType = new MimeContentType("text", "plain") { Name = "résumé.txt" };
        Assert.Equal("text/plain; name*=utf-8''r%C3%A9sum%C3%A9.txt", contentType.ToString());
        Assert.Equal("résumé.txt", MimeContentType.Parse(contentType.ToString()).Name);
    }

    [Theory]
    [InlineData("Tue, 1 Jul 2003 10:52:37 +0200", "2003-07-01T10:52:37+02:00")]
    [InlineData("1 Jul 2003 10:52 GMT", "2003-07-01T10:52:00+00:00")]
    [InlineData("Thu, 10 Jul 25 10:00:00 EST", "2025-07-10T10:00:00-05:00")]
    [InlineData("Mon, 14 Jul 2025 10:00:00 +0000 (UTC)", "2025-07-14T10:00:00+00:00")]
    [InlineData("31 Feb 2025 10:00:00 +0000", null)]
    [InlineData("not a date", null)]
    [InlineData("1 July 2003 est 10:52:37.5", "2003-07-01T10:52:37-05:00")]
    [InlineData("1 Jul 2003 1:2:3:4 10:52:x pDt", "2003-07-01T10:52:00-07:00")]
    [InlineData("1 Jul 2003 25:00 23:59:60 GMT+1", "2003-07-01T23:59:59+00:00")]
    [InlineData("1 Jul Aug 103 ::", "2003-07-01T00:00:00+00:00")]
    [InlineData("1 Jul 2003 10:52:37 +1400", "2003-07-01T10:52:37+14:00")]
    [InlineData("1 Jul 2003 10:52:37 +1459", "2003-06-30T19:53:37+00:00")]
    [InlineData("1 Jul 2003 10:52:37 +1500", "2003-06-30T19:52:37+00:00")]
    [InlineData("1 Jul 2003 10:52:37 -1500", "2003-07-02T01:52:37+00:00")]
    [InlineData("1 Jul 2003 10:52:37 +9959", "2003-06-27T06:53:37+00:00")]
    [InlineData("1 Jul 2003 10:52:37 +1460", "2003-07-01T10:52:37+00:00")]
    [InlineData("1 Jan 0001 10:00:00 +0200", "0001-01-01T10:00:00+02:00")]
    [InlineData("1 Jan 0001 01:00:00 +0200", null)]
    [InlineData("1 Jan 0001 23:00:00 +1500", "0001-01-01T08:00:00+00:00")]
    [InlineData("1 Jan 0001 10:00:00 +1500", null)]
    [InlineData("31 Dec 9999 10:00:00 -0200", "9999-12-31T10:00:00-02:00")]
    [InlineData("31 Dec 9999 23:00:00 -0200", null)]
    [InlineData("31 Dec 9999 08:59:59 -1500", "9999-12-31T23:59:59+00:00")]
    [InlineData("31 Dec 9999 09:00:00 -1500", null)]
    [InlineData("1 Jul 2003 10 (clock) : 52 : 37 +0200", "2003-07-01T10:52:37+02:00")]
    [InlineData("1 Jul 2003 10:52 :37 +0200", "2003-07-01T10:52:37+02:00")]
    [InlineData("1 Jul 2003 10:52: 37 +0200", "2003-07-01T10:52:37+02:00")]
    [InlineData("1 Jul 2003 10 :52 +0200", "2003-07-01T10:52:00+02:00")]
    [InlineData("1 Jul 2003 10: (a (b)) 52(c) (zone) -0100", "2003-07-01T10:52:00-01:00")]
    [InlineData("1 Jul 2003 10 : 52 : 37.5 (d) EST", "2003-07-01T10:52:37-05:00")]
    [InlineData("1 Jul 2003 10:52 : x", "2003-07-01T10:52:00+00:00")]
    [InlineData("1 : Jul 2003 10:52", "2003-07-01T10:52:00+00:00")]
    [InlineData("1 Jul 03 : 10:52", "2003-07-01T10:52:00+00:00")]
    [InlineData("1 Jul 2003 10 : 75", "2003-07-01T00:00:00+00:00")]
    public void Date_Parse(string value, string? expected)
    {
        Assert.Equal(expected is null ? null : DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), MimeDate.Parse(value));
    }

    [Theory]
    [InlineData("\"Smith, John\" <john@example.com>", "Smith, John|john@example.com")]
    [InlineData("john@example.com (John)", "John|john@example.com")]
    [InlineData("Team: a@example.com, b@example.com;", "|a@example.com;|b@example.com")]
    [InlineData("<@route.example:john@example.com>", "|john@example.com")]
    [InlineData("=?utf-8?q?J=C3=BCrgen?= <j@example.com>, bob@example.com", "Jürgen|j@example.com;|bob@example.com")]
    [InlineData("", "")]
    [InlineData("alice@example.com (a (b) c)", "a (b) c|alice@example.com")]
    [InlineData("alice@example.com (a \\) b)", "a ) b|alice@example.com")]
    [InlineData("\"(Boss)\"@example.com", "|\"(Boss)\"@example.com")]
    [InlineData("alice@example.com <bob@example.com>", "alice@example.com|bob@example.com")]
    [InlineData("john doe@example.com", "|johndoe@example.com")]
    [InlineData("a@good.example evil.example", "")]
    [InlineData("a@good.example evil.example, b@example.com", "|b@example.com")]
    [InlineData("a@example.co \"\" m.evil.example", "")]
    [InlineData("a@example.co (comment) m", "")]
    [InlineData("a@good.example \"x\"", "")]
    [InlineData("a@good.example b@evil.example", "")]
    [InlineData("a..b.@example.com", "|a..b.@example.com")]
    [InlineData("<@a,@b:\"x:y\"@example.com>, c@example.com", "|\"x:y\"@example.com;|c@example.com")]
    [InlineData("<alice@example.com", "|alice@example.com")]
    public void Address_ParseList(string value, string expected)
    {
        Assert.Equal(expected, string.Join(';', MailboxAddress.ParseList(value).Select(address => address.Name + "|" + address.Address)));
    }

    [Theory]
    [InlineData("<a b \"x>y\" (z>)>, c@example.com", "|a b \"x>y\" (z>);|c@example.com")]
    [InlineData("A <\"a>b\" c>, c@example.com", "A|\"a>b\" c;|c@example.com")]
    [InlineData("<a b, c@example.com", "|a b, c@example.com")]
    public void Address_InvalidAddress_EndsAtTheAngleBracketOutsideOfQuotesAndComments(string value, string expected)
    {
        Assert.Equal(expected, string.Join(';', MailboxAddress.ParseList(value).Select(address => address.Name + "|" + address.Address)));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(5000)]
    public void Address_LongAddress_IsReadAsAShortOne(int length)
    {
        var localPart = "\"" + new string('a', length) + ">\"";
        Assert.Equal([localPart + "@example.com", "b@example.com"], MailboxAddress.ParseList($"<{localPart}@example.com>, b@example.com").Select(address => address.Address));
        Assert.Equal(["a@example.com", "b@example.com"], MailboxAddress.ParseList($"<a({new string('>', length)})@example.com>, b@example.com").Select(address => address.Address));
        Assert.Equal([new string('a', length) + "@example.com", "b@example.com"], MailboxAddress.ParseList(new string('a', length) + "@example.com, b@example.com").Select(address => address.Address));
    }

    [Theory]
    [InlineData("<")]
    [InlineData("<\"")]
    [InlineData("<(")]
    [InlineData("<a b")]
    [InlineData("<a b>,")]
    [InlineData("<\"a\" (b) c>,")]
    [InlineData("a b,")]
    [InlineData("a@[,")]
    [InlineData("<@a,")]
    [InlineData("\"a\" (b)")]
    public void Address_ManyInvalidAddresses_AreReadInLinearTime(string pattern)
    {
        // Reading 1 MB takes milliseconds. A quadratic reader takes minutes, and the test does not end.
        var value = string.Concat(Enumerable.Repeat(pattern, 1_000_000 / pattern.Length));

        _ = MailboxAddress.ParseList(value);
    }

    [Fact]
    public void Address_FormatNonAscii()
    {
        var formatted = MailboxAddress.FormatList([new MailboxAddress("Jürgen Müller", "j@example.com"), new MailboxAddress("Smith, John", "john@example.com")]);
        Assert.True(MimeEncoding.IsPrintableAscii(formatted));
        Assert.Equal(["Jürgen Müller|j@example.com", "Smith, John|john@example.com"], MailboxAddress.ParseList(formatted).Select(address => address.Name + "|" + address.Address));
    }

    [Theory]
    [InlineData("a\u00A0b@example.com")]
    [InlineData("a\u2003b@example.com")]
    [InlineData("a\u000Bb@example.com")]
    [InlineData("a b@example.com")]
    [InlineData("a,b@example.com")]
    [InlineData("a\"b\\c@example.com")]
    [InlineData("a@b@example.com")]
    public void Address_FormatLocalPart(string address)
    {
        // An atom cannot contain these characters: the local part is written as a quoted string
        var at = address.LastIndexOf('@', StringComparison.Ordinal);
        var expected = "\"" + address[..at].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" + address[at..];
        var formatted = new MailboxAddress(name: null, address).ToHeaderValue();
        Assert.Equal(formatted, MailboxAddress.FormatList(MailboxAddress.ParseList(formatted)));
        if (address.Contains('\u000B', StringComparison.Ordinal))
        {
            // A quoted string cannot contain a control character
            Assert.Equal("<" + address + ">", formatted);
            return;
        }

        Assert.Equal("<" + expected + ">", formatted);
        Assert.Equal(expected, MailboxAddress.Parse(formatted)?.Address);
    }

    [Theory]
    [InlineData("\"john doe\"@example.com", "\"john doe\"@example.com")]
    [InlineData("\"a,b\"@example.com", "\"a,b\"@example.com")]
    [InlineData("\"mallory@evil.example x\"@good.example", "\"mallory@evil.example x\"@good.example")]
    [InlineData("\"alice@good.example>\"@evil.example", "\"alice@good.example>\"@evil.example")]
    [InlineData("user@[IPv6:2001:db8::1]", "user@[IPv6:2001:db8::1]")]
    [InlineData("alice@example.com (work)", "alice@example.com")]
    [InlineData(" alice @ example.com ", "alice@example.com")]
    [InlineData("a . \"b c\" (>) . d@example . com", "a.\"b c\".d@example.com")]
    [InlineData("\"a\\\"b\"@example.com", "\"a\\\"b\"@example.com")]
    [InlineData("jürgen@müller.example", "jürgen@müller.example")]
    public void Address_ParseStrict(string value, string expected)
    {
        // The same address with and without angle brackets, and once written and read again
        Assert.Equal(expected, Assert.Single(MailboxAddress.ParseList(value)).Address);
        var address = Assert.Single(MailboxAddress.ParseList("<" + value + ">"));
        Assert.Equal(expected, address.Address);
        Assert.Null(address.Name);
        Assert.Equal([expected, "bob@example.com"], MailboxAddress.ParseList(value + ", bob@example.com").Select(item => item.Address));
        Assert.Equal(expected, Assert.Single(MailboxAddress.ParseList(address.ToHeaderValue())).Address);
        Assert.Equal(expected, Assert.Single(MailboxAddress.ParseList(new MailboxAddress("Name", expected).ToHeaderValue())).Address);
    }

    [Theory]
    [InlineData("@route:alice@example.com", "alice@example.com")]
    [InlineData("@a>;b:", "")]
    public void Address_FormatObsoleteRoute(string address, string expected)
    {
        // In angle brackets, @...: is an obsolete route that the reader removes: only the address after it is written
        Assert.Equal(expected, MailboxAddress.FormatList([new MailboxAddress(name: null, address)]));
    }

    [Fact]
    public void Load_DeepNesting_IsLimited()
    {
        var builder = new StringBuilder("Content-Type: multipart/mixed; boundary=b0\r\n\r\n");
        for (var i = 1; i < 200; i++)
        {
            builder.Append("--b").Append(i - 1).Append("\r\nContent-Type: multipart/mixed; boundary=b").Append(i).Append("\r\n\r\n");
        }

        var message = MimeMessage.Load(Encoding.ASCII.GetBytes(builder.ToString()), new MimeReadOptions { MaxDepth = 10 });
        var depth = 0;
        for (var entity = message.Body; entity is MimeMultipart { Parts: [var first, ..] }; entity = first)
        {
            depth++;
        }

        Assert.True(depth <= 10);
    }

    [Theory]
    [InlineData("X-A: 1\r\nBcc")]
    [InlineData("X-A\nBcc")]
    [InlineData("X-A\rBcc")]
    [InlineData("X A")]
    [InlineData("X:A")]
    [InlineData("X-\u00E9")]
    [InlineData("X-\u007F")]
    public void Header_InvalidName_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => MimeHeader.Create(name, "evil@example.com"));
        Assert.Throws<ArgumentException>(() => MimeHeader.CreateRaw(name, "evil@example.com"));

        var message = new MimeMessage();
        Assert.Throws<ArgumentException>(() => message.Headers.Add(name, "evil@example.com"));
        Assert.Throws<ArgumentException>(() => message.Headers.Set(name, "evil@example.com"));
        Assert.Empty(message.Headers);
    }

    [Fact]
    public void Header_ValidName_RoundTrips()
    {
        var message = new MimeMessage();
        message.Headers.Add("X-Custom!#$%&'*+-.^_`|~", "value");
        using var stream = new MemoryStream();
        message.WriteTo(stream);

        var loaded = MimeMessage.Load(stream.ToArray());
        Assert.Equal("value", loaded.Headers["X-Custom!#$%&'*+-.^_`|~"]);
        Assert.Null(loaded.Headers.Find("Bcc"));
    }

    private static void DescribeExpected(XElement element, string directory, List<string> result, string indent)
    {
        switch (element.Name.LocalName)
        {
            case "message":
            case "body-part":
                result.Add(indent + element.Name.LocalName + ": " + string.Join(", ", element.Element("header")!.Elements("field").Select(field => GetFieldName(field.Value)).Order(StringComparer.OrdinalIgnoreCase)));
                foreach (var child in element.Elements().Where(child => child.Name.LocalName is not "header"))
                {
                    DescribeExpected(child, directory, result, indent + "  ");
                }

                break;
            case "multipart":
                result.Add(indent + "multipart");
                foreach (var part in element.Elements("body-part"))
                {
                    DescribeExpected(part, directory, result, indent + "  ");
                }

                break;
            case "text-body":
            case "binary-body":
                result.Add(indent + "content: " + HashContent(File.ReadAllBytes(Path.Combine(directory, element.Attribute("name")!.Value))));
                break;
        }

        static string GetFieldName(string field) => field.TrimStart('\r', '\n')[..field.TrimStart('\r', '\n').IndexOf(':', StringComparison.Ordinal)].Trim();
    }

    private static void DescribeMessage(MimeMessage message, List<string> result, string indent)
    {
        result.Add(indent + "message: " + string.Join(", ", message.Headers.Concat(message.Body.Headers).Select(header => header.Name).Order(StringComparer.OrdinalIgnoreCase)));
        DescribeBody(message.Body, result, indent + "  ");
    }

    private static void DescribeBody(MimeEntity entity, List<string> result, string indent)
    {
        switch (entity)
        {
            case MimeMultipart multipart:
                result.Add(indent + "multipart");
                foreach (var part in multipart.Parts)
                {
                    result.Add(indent + "  body-part: " + string.Join(", ", part.Headers.Select(header => header.Name).Order(StringComparer.OrdinalIgnoreCase)));
                    DescribeBody(part, result, indent + "    ");
                }

                break;
            case MimeMessagePart embedded:
                DescribeMessage(embedded.Message, result, indent);
                break;
            case MimePart part:
                result.Add(indent + "content: " + HashContent(part.GetContent()));
                break;
        }
    }

    private static string HashContent(byte[] content) => content.Length + " " + Convert.ToHexStringLower(SHA256.HashData(content))[..16];
}
