using System.Buffers.Binary;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Benchmarks;

/// <summary>BLAKE2sp, the hash that checks the content of RAR5 entries.</summary>
[MemoryDiagnoser]
public class Blake2spBenchmark
{
    private byte[] _data = [];
    private byte[] _archive = [];

    [Params(4 * 1024, 1024 * 1024)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = BenchmarkData.Create(DataKind.Binary).AsSpan(0, Size).ToArray();
        _archive = CreateStoredRar5Archive(_data);
    }

    [Benchmark]
    public byte[] Hash() => Blake2sp.Hash(_data);

    // The RAR readers append the chunks they read, whose size does not align with the 512-byte stripes of BLAKE2sp
    [Benchmark]
    public byte[] HashIncremental()
    {
        var hash = new Blake2sp();
        var data = _data.AsSpan();
        while (!data.IsEmpty)
        {
            var count = Math.Min(data.Length, 4000);
            hash.Append(data[..count]);
            data = data[count..];
        }

        return hash.GetHash();
    }

    // A stored entry: the extraction is a copy, the CRC and the BLAKE2sp hash of the content
    [Benchmark]
    public long ExtractRar5Stored()
    {
        using var archive = new RarArchive(new MemoryStream(_archive));
        using var stream = archive.Entries[0].Open();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            total += read;
        }

        return total;
    }

    private static byte[] CreateStoredRar5Archive(byte[] data)
    {
        var output = new MemoryStream();
        output.Write("Rar!\u001A\u0007\u0001\u0000"u8);

        // Main header: type 1, no flags, no archive flags
        WriteHeader(output, [1, 0, 0]);

        // File header: type 2, extra area and data, stored (compression 0), Unix, with a BLAKE2sp hash record
        var extra = new List<byte> { 34, 2, 0 };
        extra.AddRange(Blake2sp.Hash(data));
        var name = Encoding.UTF8.GetBytes("data.bin");
        var body = new List<byte> { 2, 0x3 };
        AddVInt(body, (ulong)extra.Count);
        AddVInt(body, (ulong)data.Length);
        body.Add(0); // file flags
        AddVInt(body, (ulong)data.Length);
        body.Add(0); // attributes
        body.Add(0); // compression
        body.Add(1); // host OS
        AddVInt(body, (ulong)name.Length);
        body.AddRange(name);
        body.AddRange(extra);
        WriteHeader(output, [.. body]);
        output.Write(data);

        // End header: type 5, no flags, no end flags
        WriteHeader(output, [5, 0, 0]);
        return output.ToArray();

        static void WriteHeader(MemoryStream output, byte[] body)
        {
            var header = new List<byte>();
            AddVInt(header, (ulong)body.Length);
            header.AddRange(body);
            Span<byte> crc = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(crc, System.IO.Hashing.Crc32.HashToUInt32([.. header]));
            output.Write(crc);
            output.Write([.. header]);
        }

        static void AddVInt(List<byte> buffer, ulong value)
        {
            while (value >= 0x80)
            {
                buffer.Add((byte)(value | 0x80));
                value >>= 7;
            }

            buffer.Add((byte)value);
        }
    }
}
