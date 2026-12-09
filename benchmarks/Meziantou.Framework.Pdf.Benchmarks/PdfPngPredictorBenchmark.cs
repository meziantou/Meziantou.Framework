#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Decodes the samples of a 1024x1024 image compressed with <c>FlateDecode</c> and <c>/Predictor 15</c>, every row with the
/// same PNG filter: the decoding inflates the data, then reverses the filter of each row.
/// </summary>
[MemoryDiagnoser]
public class PdfPngPredictorBenchmark
{
    private const int Size = 1024;

    private PdfStream _stream = null!;

    [Params(1, 3, 4)]
    public int BytesPerPixel { get; set; }

    [Params(1, 3, 4)]
    public int Filter { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // A photograph-like image: smooth gradients with a little noise
        var random = new Random(42);
        var rowLength = Size * BytesPerPixel;
        var samples = new byte[rowLength * Size];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                for (var c = 0; c < BytesPerPixel; c++)
                {
                    samples[(y * rowLength) + (x * BytesPerPixel) + c] = (byte)(((x * (c + 1)) + (y * (3 - c)) + random.Next(-3, 4)) / 4);
                }
            }
        }

        var filtered = new byte[(rowLength + 1) * Size];
        for (var y = 0; y < Size; y++)
        {
            var row = y * (rowLength + 1);
            filtered[row] = (byte)Filter;
            for (var i = 0; i < rowLength; i++)
            {
                var value = samples[(y * rowLength) + i];
                var left = i >= BytesPerPixel ? samples[(y * rowLength) + i - BytesPerPixel] : 0;
                var up = y > 0 ? samples[((y - 1) * rowLength) + i] : 0;
                var upLeft = y > 0 && i >= BytesPerPixel ? samples[((y - 1) * rowLength) + i - BytesPerPixel] : 0;
                var prediction = Filter switch
                {
                    1 => left,
                    3 => (left + up) >> 1,
                    _ => Paeth(left, up, upLeft),
                };
                filtered[row + 1 + i] = (byte)(value - prediction);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(filtered);
        }

        var parameters = new PdfDictionary
        {
            [PdfName.Create("Predictor")] = PdfInteger.Get(15),
            [PdfName.Create("Colors")] = PdfInteger.Get(BytesPerPixel),
            [PdfName.Create("BitsPerComponent")] = PdfInteger.Get(8),
            [PdfName.Create("Columns")] = PdfInteger.Get(Size),
        };
        _stream = new PdfStream();
        _stream.SetEncodedData(compressed.ToArray(), PdfName.Create("FlateDecode"), parameters);
    }

    [Benchmark]
    public int Decode() => _stream.GetDecodedData().Length;

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        var distanceLeft = Math.Abs(estimate - left);
        var distanceUp = Math.Abs(estimate - up);
        var distanceUpLeft = Math.Abs(estimate - upLeft);
        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
            return left;

        return distanceUp <= distanceUpLeft ? up : upLeft;
    }
}
