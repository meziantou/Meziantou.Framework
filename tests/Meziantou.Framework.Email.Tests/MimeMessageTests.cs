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
        var written = MimeMessage.Load(bytes).ToByteArray();

        // The multiparts write CRLF before their delimiters: compare the messages with the same line endings
        Assert.Equal(Normalize(bytes), Normalize(written));

        static string Normalize(byte[] value) => Encoding.Latin1.GetString(value).ReplaceLineEndings("\n");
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

        var written = Encoding.ASCII.GetString(MimeMessage.Load(bytes).ToByteArray());

        Assert.EndsWith("Hello\r\n" + expected, written, StringComparison.Ordinal);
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

        var read = MimeMessage.Load(MimeMessage.Load(bytes).ToByteArray());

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
    public void DecodeHeaderValue(string value, string expected)
    {
        Assert.Equal(expected, MimeEncoding.DecodeHeaderValue(value));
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
    public void Address_ParseList(string value, string expected)
    {
        Assert.Equal(expected, string.Join(';', MailboxAddress.ParseList(value).Select(address => address.Name + "|" + address.Address)));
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
    public void Address_FormatWhitespace(string address)
    {
        // The reader removes the whitespace of a bare address: the writer puts the address in angle brackets
        var formatted = new MailboxAddress(name: null, address).ToHeaderValue();
        Assert.Equal("<" + address + ">", formatted);
        Assert.Equal(address, MailboxAddress.Parse(formatted)?.Address);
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
