using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Imaging.Benchmarks.Infrastructure;
using Meziantou.Framework.Imaging.Benchmarks.Workloads;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Benchmarks;

/// <summary>
/// The decompression of the zlib datastreams of the decode workloads, whole input and output in memory: the image data
/// of the 8-bit, 16-bit and indexed PNG files and of 200 copies of the 64x64 one, the chunks of the ZIP and ZIPS OpenEXR
/// files and the strips of the Deflate TIFF files (the default strips, and one row per strip), by the managed
/// <see cref="DeflateInflater"/> and by the zlib-ng decoder of the base class library.
/// </summary>
[Config(typeof(WorkloadConfig))]
public class InflateBenchmarks
{
    private readonly DeflateInflater _inflater = new();
    private byte[][] _streams = null!;
    private byte[][] _outputs = null!;

    /// <summary>Gets or sets the datastreams (the <c>profile</c> command, which does not set it, reads <c>INFLATE_PAYLOAD</c>).</summary>
    [Params("Png8", "Png16", "PngIndexed", "PngSmall", "ExrZip", "ExrZips", "TiffDeflate", "TiffRowStrips")]
    public string Payload { get; set; } = Environment.GetEnvironmentVariable("INFLATE_PAYLOAD") ?? "Png8";

    [GlobalSetup]
    public void Setup()
    {
        _streams = Payload switch
        {
            "Png8" => [GetPngImageData(BenchmarkInputs.LargePng8)],
            "Png16" => [GetPngImageData(BenchmarkInputs.LargePng16)],
            "PngIndexed" => [GetPngImageData(BenchmarkInputs.PngIndexed8)],
            "PngSmall" => [.. Enumerable.Repeat(GetPngImageData(BenchmarkInputs.SmallPng), 200)],
            "TiffRowStrips" => GetTiffStrips(BenchmarkInputs.TiffDeflateRowStrips),
            "ExrZip" => GetExrChunks(GetExrFile(zips: false)),
            "ExrZips" => GetExrChunks(GetExrFile(zips: true)),
            _ => GetTiffStrips(BenchmarkInputs.TiffDeflate),
        };

        // OpenEXR stores a chunk that zlib does not shrink as is
        _streams = [.. _streams.Where(s => s.Length >= 2 && DeflateInflater.IsValidZlibHeader(BinaryPrimitives.ReadUInt16BigEndian(s)))];
        _outputs = new byte[_streams.Length][];
        for (var i = 0; i < _streams.Length; i++)
        {
            using var zlib = new ZLibStream(new MemoryStream(_streams[i]), CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            _outputs[i] = output.ToArray();
        }

        // Untimed gate: both decoders give back the bytes of ZLibStream
        var expected = _outputs.Select(o => o.ToArray()).ToArray();
        Managed();
        CheckOutputs(expected);
        Native();
        CheckOutputs(expected);
    }

    [Benchmark]
    [Workload("Managed inflate")]
    public long Managed()
    {
        long total = 0;
        for (var i = 0; i < _streams.Length; i++)
        {
            if (_inflater.DecompressZlib(_streams[i], _outputs[i], out _, out var written) != InflateStatus.Done || written != _outputs[i].Length)
                throw new InvalidOperationException("The managed inflater failed.");

            total += written;
        }

        return total;
    }

    [Benchmark(Baseline = true)]
    [Workload("zlib-ng inflate (ZLibDecoder; ZLibStream on .NET 10)")]
    public long Native()
    {
        long total = 0;
#if NET11_0_OR_GREATER
        using var decoder = new ZLibDecoder();
        for (var i = 0; i < _streams.Length; i++)
        {
            decoder.Reset();
            if (decoder.Decompress(_streams[i], _outputs[i], out _, out var written) != OperationStatus.Done || written != _outputs[i].Length)
                throw new InvalidOperationException("The zlib-ng inflater failed.");

            total += written;
        }
#else
        for (var i = 0; i < _streams.Length; i++)
        {
            using var zlib = new ZLibStream(new MemoryStream(_streams[i], writable: false), CompressionMode.Decompress);
            zlib.ReadExactly(_outputs[i]);
            total += _outputs[i].Length;
        }
#endif

        return total;
    }

    private void CheckOutputs(byte[][] expected)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            if (!expected[i].AsSpan().SequenceEqual(_outputs[i]))
                throw new InvalidOperationException("An inflater does not give back the bytes of ZLibStream.");

            _outputs[i].AsSpan().Clear();
        }
    }

    private static byte[] GetExrFile(bool zips)
    {
        using var benchmarks = new ExrBenchmarks();
        benchmarks.Setup();
        return zips ? benchmarks.ZipsFile : benchmarks.ZipFile;
    }

    private static byte[] GetPngImageData(byte[] png)
    {
        using var data = new MemoryStream();
        var position = 8;
        while (position < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
            if (png.AsSpan(position + 4, 4).SequenceEqual("IDAT"u8))
            {
                data.Write(png, position + 8, length);
            }

            position += 12 + length;
        }

        return data.ToArray();
    }

    private static byte[][] GetTiffStrips(byte[] tiff)
    {
        // A little-endian TIFF file written by TiffEncoder: StripOffsets (273) and StripByteCounts (279) as LONG arrays
        var ifd = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(ifd));
        uint[] offsets = [];
        uint[] lengths = [];
        for (var i = 0; i < count; i++)
        {
            var entry = tiff.AsSpan(ifd + 2 + (i * 12), 12);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            if (tag is 273 or 279)
            {
                var values = ReadLongs(tiff, entry);
                if (tag == 273)
                {
                    offsets = values;
                }
                else
                {
                    lengths = values;
                }
            }
        }

        return [.. offsets.Select((offset, i) => tiff.AsSpan((int)offset, (int)lengths[i]).ToArray())];
    }

    private static uint[] ReadLongs(byte[] tiff, ReadOnlySpan<byte> entry)
    {
        var type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
        var size = type == 3 ? 2 : 4;
        var data = count * size <= 4 ? entry.Slice(8, 4) : tiff.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(entry[8..]), count * size);
        var values = new uint[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
        }

        return values;
    }

    private static byte[][] GetExrChunks(byte[] exr)
    {
        // The header: attributes (name, type, size, value) until an empty name, then the offsets of the chunks, then
        // each chunk (the y coordinate, the length of the data, the data)
        var position = 8;
        var height = 0;
        var linesPerChunk = 1;
        while (exr[position] != 0)
        {
            var nameEnd = Array.IndexOf(exr, (byte)0, position);
            var name = System.Text.Encoding.ASCII.GetString(exr, position, nameEnd - position);
            var typeEnd = Array.IndexOf(exr, (byte)0, nameEnd + 1);
            var size = BinaryPrimitives.ReadInt32LittleEndian(exr.AsSpan(typeEnd + 1));
            var value = exr.AsSpan(typeEnd + 5, size);
            if (name == "dataWindow")
            {
                height = BinaryPrimitives.ReadInt32LittleEndian(value[12..]) - BinaryPrimitives.ReadInt32LittleEndian(value[4..]) + 1;
            }
            else if (name == "compression")
            {
                linesPerChunk = value[0] == 3 ? 16 : 1;
            }

            position = typeEnd + 5 + size;
        }

        position++;
        var chunkCount = (height + linesPerChunk - 1) / linesPerChunk;
        var chunks = new byte[chunkCount][];
        for (var i = 0; i < chunkCount; i++)
        {
            var offset = (int)BinaryPrimitives.ReadInt64LittleEndian(exr.AsSpan(position + (i * 8)));
            var length = BinaryPrimitives.ReadInt32LittleEndian(exr.AsSpan(offset + 4));
            chunks[i] = exr.AsSpan(offset + 8, length).ToArray();
        }

        return chunks;
    }
}
