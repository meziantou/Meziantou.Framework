#if NET11_0_OR_GREATER
using System.IO.Compression;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Internals;

#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// The decompression of 3 MiB of data compressed by <see cref="ZstandardStream"/>, whole input and output in memory, by
/// the managed <see cref="ZstdDecoder"/> (used by the OpenEXR and KTX2 codecs, and shared with Compression, GeoParquet
/// and WebPlatform) and by the libzstd decoder of the base class library: a photo-like RGBA image (a gradient with
/// noise), a synthetic RGBA image of uniform tiles (long runs, small offsets), and text. Divide 3 MiB by the time for
/// the throughput.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class ZstdDecoderBenchmarks
{
    private const int Size = 3 * 1024 * 1024;

    private readonly ZstdDecoder _decoder = new();
    private byte[] _compressed = [];
    private byte[] _output = [];

    [Params("Photo", "Flat", "Text")]
    public string Data { get; set; } = "Photo";

    [Params(3, 19)]
    public int Level { get; set; } = 3;

    [GlobalSetup]
    public void Setup()
    {
        var data = Data switch
        {
            "Flat" => CreateFlatImage(),
            "Text" => CreateText(),
            _ => CreatePhoto(),
        };

        using (var output = new MemoryStream())
        {
            using (var zstd = new ZstandardStream(output, new ZstandardCompressionOptions { Quality = Level }, leaveOpen: true))
            {
                zstd.Write(data);
            }

            _compressed = output.ToArray();
        }

        // Untimed gate: both decoders give back the data
        _output = new byte[data.Length];
        Managed();
        if (!_output.AsSpan().SequenceEqual(data))
            throw new InvalidOperationException("The managed decoder does not give back the data.");

        _output.AsSpan().Clear();
        Native();
        if (!_output.AsSpan().SequenceEqual(data))
            throw new InvalidOperationException("The libzstd decoder does not give back the data.");
    }

    [Benchmark]
    [Workload("Managed ZstdDecoder, 3 MiB")]
    public int Managed()
    {
        _decoder.Decompress(_compressed, _output);
        return _output.Length;
    }

    [Benchmark(Baseline = true)]
    [Workload("libzstd (ZstandardDecoder), 3 MiB")]
    public int Native()
    {
        using var decoder = new ZstandardDecoder();
        if (decoder.Decompress(_compressed, _output, out _, out var written) != System.Buffers.OperationStatus.Done || written != _output.Length)
            throw new InvalidOperationException("The libzstd decoder failed.");

        return written;
    }

    // A 1024x768 RGBA gradient with a little noise
    private static byte[] CreatePhoto()
    {
        var random = new Random(42);
        var data = new byte[Size];
        for (var i = 0; i < data.Length; i += 4)
        {
            var x = (i / 4) % 1024;
            var y = i / 4 / 1024;
            data[i] = (byte)((x / 4) + random.Next(3));
            data[i + 1] = (byte)((y / 3) + random.Next(3));
            data[i + 2] = (byte)((x + y) / 8);
            data[i + 3] = 255;
        }

        return data;
    }

    // A 1024x768 RGBA image of 64x64 tiles of three colors
    private static byte[] CreateFlatImage()
    {
        var data = new byte[Size];
        for (var i = 0; i < data.Length; i += 4)
        {
            var x = (i / 4) % 1024;
            var y = i / 4 / 1024;
            var color = ((x / 64) + (y / 64)) % 3;
            data[i] = (byte)(color * 80);
            data[i + 1] = (byte)(color * 40);
            data[i + 2] = 200;
            data[i + 3] = 255;
        }

        return data;
    }

    // Identifiers, keywords and punctuation picked with a skewed distribution, in lines of various lengths
    private static byte[] CreateText()
    {
        string[] words =
        [
            "var", "public", "private", "static", "return", "if", "else", "for", "while", "new", "int", "byte", "string", "null", "true", "false",
            "=", "==", "+", "-", "(", ")", "{", "}", ";", ",", ".", "[", "]", "<", ">", "//",
            "position", "length", "output", "source", "written", "offset", "count", "value", "table", "symbol", "state", "reader", "data", "buffer",
            "Decompress", "ReadBits", "Corrupt", "InvalidDataException", "ReadOnlySpan<byte>", "Span<byte>", "BinaryPrimitives", "the", "a", "of", "frame", "block",
        ];

        var random = new Random(42);
        var sb = new StringBuilder(Size + 100);
        var wordsOnLine = 0;
        while (sb.Length < Size)
        {
            sb.Append(words[(int)(words.Length * Math.Pow(random.NextDouble(), 2))]);
            if (++wordsOnLine > 4 + random.Next(12))
            {
                sb.Append('\n').Append(' ', 4 * random.Next(4));
                wordsOnLine = 0;
            }
            else
            {
                sb.Append(' ');
            }
        }

        return Encoding.ASCII.GetBytes(sb.ToString(0, Size));
    }
}
#endif
