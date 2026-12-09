using System.Diagnostics.CodeAnalysis;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Email.Benchmarks;

/// <summary>Reads a multipart message of 5.4 MB: a text part and an attachment of 4 MB in base64.</summary>
[MemoryDiagnoser]
public class MimeBenchmarks
{
    private byte[] _message = [];

    [GlobalSetup]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Setup()
    {
        var attachment = new byte[4_000_000];
        new Random(42).NextBytes(attachment);
        var message = new StringBuilder()
            .Append("From: sender@example.com\r\nTo: recipient@example.com\r\nSubject: Attachment\r\n")
            .Append("MIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"BOUNDARY\"\r\n\r\n")
            .Append("--BOUNDARY\r\nContent-Type: text/plain\r\n\r\nHello\r\n")
            .Append("--BOUNDARY\r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: base64\r\n\r\n")
            .Append(Convert.ToBase64String(attachment, Base64FormattingOptions.InsertLineBreaks))
            .Append("\r\n--BOUNDARY--\r\n");
        _message = Encoding.ASCII.GetBytes(message.ToString());
    }

    [Benchmark]
    public MimeMessage Load() => MimeMessage.Load(_message);
}
