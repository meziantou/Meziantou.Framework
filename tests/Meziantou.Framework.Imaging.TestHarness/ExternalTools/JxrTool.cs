using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Imaging.TestHarness.Dng;
using Meziantou.Prebuilt;

namespace Meziantou.Framework.Imaging.TestHarness.ExternalTools;

/// <summary>
/// <c>JxrEncApp</c> and <c>JxrDecApp</c> of jxrlib, the JPEG XR reference implementation of Microsoft, from the
/// meziantou/prebuilt release pinned by the <c>Meziantou.Prebuilt</c> package.
/// </summary>
/// <remarks>
/// The samples are exchanged in TIFF files, and in BMP files for <see cref="JxrSampleFormat.Bgra32"/>, which the TIFF files of
/// the tools do not hold. The TIFF files the tools write declare the wrong number of samples for the CMYK images, so there is
/// no format for them.
/// </remarks>
public sealed class JxrTool
{
    private JxrTool(string encoder, string decoder)
    {
        EncoderPath = encoder;
        DecoderPath = decoder;
    }

    public string EncoderPath { get; }

    public string DecoderPath { get; }

    /// <summary>Gets the version of jxrlib.</summary>
    public static string Version => PrebuiltTools.JxrDecApp.Version;

    /// <summary>Downloads the tools (cached and checksum-verified) and checks that the decoder runs.</summary>
    /// <exception cref="ExternalToolUnavailableException">A tool does not run.</exception>
    public static async Task<JxrTool> LocateAsync(CancellationToken cancellationToken)
    {
        var encoder = await PrebuiltTools.JxrEncApp.GetOrDownloadAsync(cancellationToken).ConfigureAwait(false);
        var decoder = await PrebuiltTools.JxrDecApp.GetOrDownloadAsync(cancellationToken).ConfigureAwait(false);
        foreach (var tool in new[] { encoder, decoder })
        {
            // Without arguments, the tools write their usage
            var usage = await ProcessRunner.RunAsync(tool, [], cancellationToken).ConfigureAwait(false);
            if (!usage.StandardOutputText.Contains("JPEG XR", StringComparison.OrdinalIgnoreCase))
                throw new ExternalToolUnavailableException($"'{tool}' does not run: {usage.StandardOutputText}{usage.StandardError}");
        }

        return new JxrTool(encoder, decoder);
    }

    /// <summary>Encodes samples; the default options are lossless, in frequency order.</summary>
    /// <param name="format">The format of the samples.</param>
    /// <param name="samples">The rows of little-endian samples, without padding.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <param name="output">The file to write; the input of the tool is written next to it.</param>
    /// <param name="options">The other options of the command line.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="InvalidOperationException">The tool failed.</exception>
    public async Task EncodeAsync(JxrSampleFormat format, byte[] samples, int width, int height, FullPath output, IEnumerable<string> options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var input = FullPath.FromPath(output.Value + (format == JxrSampleFormat.Bgra32 ? ".in.bmp" : ".in.tif"));
        await File.WriteAllBytesAsync(input, format == JxrSampleFormat.Bgra32 ? WriteBmp(samples, width, height) : WriteTiff(format, samples, width, height), cancellationToken).ConfigureAwait(false);
        File.Delete(output);
        await RunAsync(EncoderPath, ["-i", input, "-o", output, "-c", GetToolFormat(format), .. options], cancellationToken).ConfigureAwait(false);
        File.Delete(input);
    }

    /// <summary>Decodes a file to samples.</summary>
    /// <param name="file">The file.</param>
    /// <param name="format">The format of the samples, the one of the file.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The rows of little-endian samples, without padding.</returns>
    /// <exception cref="InvalidOperationException">The tool failed.</exception>
    public async Task<byte[]> DecodeAsync(FullPath file, JxrSampleFormat format, int width, int height, CancellationToken cancellationToken)
    {
        var output = FullPath.FromPath(file.Value + (format == JxrSampleFormat.Bgra32 ? ".out.bmp" : ".out.tif"));
        File.Delete(output);
        await RunAsync(DecoderPath, ["-i", file, "-o", output, "-c", GetToolFormat(format)], cancellationToken).ConfigureAwait(false);
        var data = await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
        File.Delete(output);
        return format == JxrSampleFormat.Bgra32 ? ReadBmp(data, width, height) : ReadTiff(data, width, height, format);
    }

    /// <summary>Gets the number of samples of a pixel and the size in bits of each one.</summary>
    public static (int SampleCount, int BitsPerSample) GetLayout(JxrSampleFormat format) => format switch
    {
        JxrSampleFormat.Gray8 => (1, 8),
        JxrSampleFormat.Gray16 or JxrSampleFormat.GrayFixed16 or JxrSampleFormat.GrayHalf => (1, 16),
        JxrSampleFormat.GrayFloat => (1, 32),
        JxrSampleFormat.Rgb24 => (3, 8),
        JxrSampleFormat.Rgb48 or JxrSampleFormat.RgbFixed16 or JxrSampleFormat.RgbHalf => (3, 16),
        JxrSampleFormat.Bgra32 => (4, 8),
        JxrSampleFormat.Rgba64 or JxrSampleFormat.RgbaHalf => (4, 16),
        JxrSampleFormat.RgbaFloat => (4, 32),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, message: null),
    };

    private static string GetToolFormat(JxrSampleFormat format) => ((int)format).ToString(CultureInfo.InvariantCulture);

    private static async Task RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"'{tool} {string.Join(' ', arguments)}' exited with code {result.ExitCode}: {result.StandardOutputText}{result.StandardError}");
    }

    private static byte[] WriteTiff(JxrSampleFormat format, byte[] samples, int width, int height)
    {
        var (count, bits) = GetLayout(format);
        var isFloat = format is JxrSampleFormat.GrayHalf or JxrSampleFormat.GrayFloat or JxrSampleFormat.RgbHalf or JxrSampleFormat.RgbaHalf or JxrSampleFormat.RgbaFloat;
        var entries = new List<(ushort Tag, ushort Type, uint[] Values)>
        {
            (256, 4, [(uint)width]),
            (257, 4, [(uint)height]),
            (258, 3, [.. Enumerable.Repeat((uint)bits, count)]),
            (259, 3, [1]),
            (262, 3, [count == 1 ? 1u : 2u]),
            (273, 4, [8]),
            (277, 3, [(uint)count]),
            (278, 4, [(uint)height]),
            (279, 4, [(uint)samples.Length]),
            (284, 3, [1]),
        };
        if (count == 4)
        {
            entries.Add((338, 3, [2]));
        }

        entries.Add((339, 3, [.. Enumerable.Repeat(isFloat ? 3u : format is JxrSampleFormat.GrayFixed16 or JxrSampleFormat.RgbFixed16 ? 2u : 1u, count)]));
        var directory = 8 + samples.Length + (samples.Length % 2);
        var extra = directory + 2 + (entries.Count * 12) + 4;
        var file = new byte[extra + (entries.Count * 8)];
        byte[] header = [(byte)'I', (byte)'I', 42, 0];
        header.CopyTo(file, 0);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), directory);
        samples.CopyTo(file, 8);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(directory), (ushort)entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var (tag, type, values) = entries[i];
            var entry = file.AsSpan(directory + 2 + (i * 12));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], type);
            BinaryPrimitives.WriteInt32LittleEndian(entry[4..], values.Length);
            var size = type == 3 ? 2 : 4;
            var destination = entry[8..];
            if (size * values.Length > 4)
            {
                BinaryPrimitives.WriteInt32LittleEndian(destination, extra);
                destination = file.AsSpan(extra);
                extra += size * values.Length;
            }

            foreach (var value in values)
            {
                if (size == 2)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)value);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(destination, value);
                }

                destination = destination[size..];
            }
        }

        return file;
    }

    private static byte[] ReadTiff(byte[] data, int width, int height, JxrSampleFormat format)
    {
        var (count, bits) = GetLayout(format);
        var directory = new TiffFile(data);
        var entries = directory.ReadDirectory(directory.FirstDirectory);
        if (entries.Number(256) != width || entries.Number(257) != height)
            throw new InvalidDataException($"JxrDecApp wrote {entries.Number(256)}x{entries.Number(257)} pixels instead of {width}x{height}.");

        return data.AsSpan((int)entries.Number(273), checked(width * height * count * bits / 8)).ToArray();
    }

    private static byte[] WriteBmp(byte[] samples, int width, int height)
    {
        const int HeaderLength = 54;
        var file = new byte[HeaderLength + samples.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), HeaderLength);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 32);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(34), samples.Length);
        for (var y = 0; y < height; y++)
        {
            samples.AsSpan(y * width * 4, width * 4).CopyTo(file.AsSpan(HeaderLength + ((height - 1 - y) * width * 4)));
        }

        return file;
    }

    private static byte[] ReadBmp(byte[] data, int width, int height)
    {
        if (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(18)) != width || BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(22)) != height)
            throw new InvalidDataException("JxrDecApp wrote a bitmap of another size.");

        var offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(10));
        var samples = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            data.AsSpan(offset + ((height - 1 - y) * width * 4), width * 4).CopyTo(samples.AsSpan(y * width * 4));
        }

        return samples;
    }
}
