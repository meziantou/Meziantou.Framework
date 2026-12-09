using System.Diagnostics.CodeAnalysis;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Email.Storage;

namespace Meziantou.Framework.Email.Benchmarks;

/// <summary>Enumerates an mbox file of 100 messages of about 80 KB, each with a base64 attachment and a line to escape.</summary>
[MemoryDiagnoser]
public class MboxBenchmarks
{
    private byte[] _mbox = [];

    [Params(MboxFormat.Mboxo, MboxFormat.Mboxrd, MboxFormat.Mboxcl2)]
    public MboxFormat Format { get; set; }

    [GlobalSetup]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Setup()
    {
        var random = new Random(42);
        using var stream = new MemoryStream();
        using (var writer = new MboxWriter(stream, Format, leaveOpen: true))
        {
            for (var i = 0; i < 100; i++)
            {
                var attachment = new byte[60_000];
                random.NextBytes(attachment);
                var message = new StringBuilder()
                    .Append("From: sender@example.com\nTo: recipient@example.com\nSubject: Message ").Append(i).Append('\n')
                    .Append("MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=\"BOUNDARY\"\n\n")
                    .Append("--BOUNDARY\nContent-Type: text/plain\n\nHello\nFrom the past\n")
                    .Append("--BOUNDARY\nContent-Type: application/octet-stream\nContent-Transfer-Encoding: base64\n\n")
                    .Append(Convert.ToBase64String(attachment, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n", StringComparison.Ordinal))
                    .Append("\n--BOUNDARY--\n");
                writer.Write(Encoding.ASCII.GetBytes(message.ToString()), "sender@example.com", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
            }
        }

        _mbox = stream.ToArray();
    }

    [Benchmark]
    public int ReadMessages()
    {
        var length = 0;
        foreach (var message in MboxReader.ReadMessages(new MemoryStream(_mbox), new MboxReadOptions { Format = Format }))
        {
            length += message.Content.Length;
        }

        return length;
    }
}
