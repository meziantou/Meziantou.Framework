using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Email.Benchmarks;

/// <summary>Reads messages and the members that applications use: the headers, the bodies, and the names and contents of the attachments.</summary>
[MemoryDiagnoser]
public class MimeMessageBenchmarks
{
    private const string Headers = "Subject: Hello\r\nFrom: Alice <alice@example.com>\r\nDate: Thu, 15 Jan 2026 09:00:00 +0100\r\nMIME-Version: 1.0\r\n";

    private byte[] _message = [];

    [Params("PlainText", "EncodedWords", "FoldedHeaders", "Charset", "Multipart", "AttachmentName", "Boundary", "Nested", "ManyAttachments", "LargeAttachment")]
    public string Message { get; set; } = "";

    [GlobalSetup]
    public void Setup() => _message = Encoding.UTF8.GetBytes(Message switch
    {
        "PlainText" => Headers + "Content-Type: text/plain; charset=us-ascii\r\n\r\nHello,\r\nThis is a message.\r\n",
        "EncodedWords" => "Subject: =?utf-8?B?5pel5pys6Kqe?= =?utf-8?Q?_=C3=A9t=C3=A9?= =?iso-8859-1?Q?=E9?=\r\nFrom: =?utf-8?Q?Zo=C3=A9_=F0=9F=98=80?= <zoe@example.com>\r\nDate: Thu, 15 Jan 2026 09:00:00 +0100\r\nMIME-Version: 1.0\r\n"
            + "Content-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n=C3=89t=C3=A9 =E6=97=A5=\r\n=E6=9C=AC =3D 1\r\n",
        "FoldedHeaders" => "Subject: A subject\r\n on three\r\n\tlines\r\nFrom: \"Doe, \\\"John\\\"\" (comment)\r\n <john@example.com>\r\nDate: Thu, 15 Jan 2026 09:00:00 +0100\r\nMIME-Version: 1.0\r\n"
            + "Content-Type: text/plain;\r\n charset=\"utf-8\"\r\n\r\nHello\r\n",
        "Charset" => "Subject: Test\r\nFrom: a@example.com\r\nDate: Thu, 15 Jan 2026 09:00:00 +0100\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=iso-8859-1\r\nContent-Transfer-Encoding: base64\r\n\r\n"
            + Convert.ToBase64String(Encoding.Latin1.GetBytes("L'été à Zürich")) + "\r\n",
        "Multipart" => CreateMultipart("outer", "filename=\"report.pdf\"", size: 10_000),
        "AttachmentName" => CreateMultipart("outer", "filename*0*=utf-8''%C3%A9t%C3%A9%20;\r\n filename*1*=%E6%97%A5%E6%9C%AC.pdf", size: 1_000),
        "Boundary" => CreateMultipart("é日", "filename=\"report.pdf\"", size: 1_000),
        "Nested" => CreateNested(levels: 20),
        "ManyAttachments" => CreateAttachments(count: 500),
        "LargeAttachment" => CreateMultipart("outer", "filename=\"report.pdf\"", size: 2_000_000),
        _ => throw new InvalidOperationException("Unknown message: " + Message),
    });

    [Benchmark]
    public MimeMessage Load() => MimeMessage.Load(_message);

    [Benchmark]
    public int LoadAndRead()
    {
        var message = MimeMessage.Load(_message);
        var length = (message.Subject?.Length ?? 0) + (message.From[0].Name?.Length ?? 0) + message.From[0].Address.Length + (message.Date?.Day ?? 0) + (message.TextBody?.Length ?? 0) + (message.HtmlBody?.Length ?? 0);
        foreach (var attachment in message.Attachments)
        {
            if (attachment is MimePart part)
            {
                length += (part.FileName?.Length ?? 0) + part.GetContent().Length;
            }
        }

        return length;
    }

    /// <summary>Creates a multipart with a text body, an HTML body and an attachment.</summary>
    private static string CreateMultipart(string boundary, string fileName, int size) =>
        $"{Headers}Content-Type: multipart/mixed; boundary=\"{boundary}\"\r\n\r\nThis is a preamble.\r\n"
        + $"--{boundary}\r\nContent-Type: multipart/alternative; boundary=\"inner\"\r\n\r\n"
        + "--inner\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: 8bit\r\n\r\nBonjour, été\r\n"
        + "--inner\r\nContent-Type: text/html; charset=utf-8\r\n\r\n<p>Bonjour</p>\r\n--inner--\r\n"
        + $"--{boundary}\r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: base64\r\nContent-Disposition: attachment; {fileName}\r\n\r\n{CreateContent(size)}\r\n"
        + $"--{boundary}--\r\nThis is an epilogue.\r\n";

    private static string CreateNested(int levels)
    {
        var message = new StringBuilder(Headers).Append("Content-Type: multipart/mixed; boundary=\"b0\"\r\n\r\n");
        for (var i = 1; i < levels; i++)
        {
            message.Append(CultureInfo.InvariantCulture, $"--b{i - 1}\r\nContent-Type: multipart/mixed; boundary=\"b{i}\"\r\n\r\n");
        }

        message.Append(CultureInfo.InvariantCulture, $"--b{levels - 1}\r\nContent-Type: text/plain\r\n\r\nHello\r\n");
        for (var i = levels - 1; i >= 0; i--)
        {
            message.Append(CultureInfo.InvariantCulture, $"--b{i}--\r\n");
        }

        return message.ToString();
    }

    private static string CreateAttachments(int count)
    {
        var content = CreateContent(size: 100);
        var message = new StringBuilder(Headers).Append("Content-Type: multipart/mixed; boundary=\"b\"\r\n\r\n--b\r\nContent-Type: text/plain\r\n\r\nHello\r\n");
        for (var i = 0; i < count; i++)
        {
            message.Append(CultureInfo.InvariantCulture, $"--b\r\nContent-Type: application/octet-stream; name=\"file{i}.bin\"\r\nContent-Transfer-Encoding: base64\r\nContent-Disposition: attachment; filename=\"file{i}.bin\"\r\n\r\n{content}\r\n");
        }

        return message.Append("--b--\r\n").ToString();
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    private static string CreateContent(int size)
    {
        var content = new byte[size];
        new Random(42).NextBytes(content);
        return Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks);
    }
}
