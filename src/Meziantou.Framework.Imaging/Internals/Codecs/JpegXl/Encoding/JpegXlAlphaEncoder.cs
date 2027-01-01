using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Compresses the alpha channel of a VarDCT frame, without loss, as the Modular channel of the frame: in the global Modular
/// data when the frame fits a group, otherwise in the groups of the last pass.
/// </summary>
/// <remarks>
/// A channel whose samples all have the same value, the one of an opaque image, is a global tree of one leaf at every effort:
/// its samples take no bit. Otherwise, below <see cref="JpegXlLosslessFrameEncoder.MinEffort"/>, each part holds its own tree
/// of one leaf (<see cref="JpegXlModularEncoder"/>). From it, the channel is coded like a lossless frame of one channel
/// (<see cref="JpegXlLosslessFrameEncoder"/>): one tree and one entropy code in <c>LfGlobal</c>, learned from the whole
/// frame, with a palette of the values and copies when they make it smaller. A channel that the learned tree is not expected
/// to compress (noise) is coded the first way, and so is each small part for which it is smaller: its samples then keep the
/// transform that the global data declare. The bytes do not depend on the workers.
/// </remarks>
internal sealed class JpegXlAlphaEncoder : IDisposable
{
    private const int GroupDimension = 256;

    /// <summary>The size in bits of a part coded with the learned tree below which a tree of one leaf is also tried.</summary>
    private const long SmallPartBitCount = 512 * 8;

    /// <summary>The largest number of samples of a part whose tree of one leaf always has a searched predictor.</summary>
    private const int SmallPartSampleCount = 4096;

    /// <summary>The largest estimated size of the channel with the learned tree, relative to its samples as they are.</summary>
    private const double MaxLearnedRatio = 0.95;

    /// <summary>The effort from which noise is first looked for with the settings of the lowest effort: the search takes several times the rest of the encoding.</summary>
    private const int ProbeEffort = 8;

    private readonly PixelStorage _pixels;
    private readonly int _bitsPerSample;
    private readonly int _effort;
    private readonly AllocationScope _scope;
    private readonly CancellationToken _cancellationToken;
    private JpegXlLosslessFrameEncoder? _frame;
    private readonly bool _isConstant;

    /// <param name="pixels">The pixels of the frame, in a format of four components whose last one is alpha.</param>
    /// <param name="bitsPerSample">The number of bits of a sample: 8 or 16.</param>
    /// <param name="effort">The compression effort, from 0 to 9.</param>
    /// <param name="passCount">The number of passes of the frame.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers.</param>
    /// <param name="scope">The scope of the working memory.</param>
    /// <param name="cancellationToken">The token checked between groups.</param>
    public JpegXlAlphaEncoder(PixelStorage pixels, int bitsPerSample, int effort, int passCount, int maxDegreeOfParallelism, AllocationScope scope, CancellationToken cancellationToken)
    {
        _pixels = pixels;
        _bitsPerSample = bitsPerSample;
        _effort = effort;
        _scope = scope;
        _cancellationToken = cancellationToken;
        _isConstant = IsConstant();
        if (!_isConstant && effort >= JpegXlLosslessFrameEncoder.MinEffort)
        {
            if (effort >= ProbeEffort)
            {
                using var probe = CreateFrameEncoder(JpegXlLosslessFrameEncoder.MinEffort);
                if (IsNoise(probe))
                    return;
            }

            _frame = CreateFrameEncoder(effort);
        }

        JpegXlLosslessFrameEncoder CreateFrameEncoder(int frameEffort)
            => new(pixels.Width, pixels.Height, colorChannelCount: 0, hasAlpha: true, bitsPerSample, frameEffort, maxDegreeOfParallelism, Load, scope, cancellationToken, pass: passCount - 1);
    }

    /// <summary>Gets a value indicating whether the whole channel is in the global Modular data.</summary>
    public bool IsGlobal => _pixels.Width <= GroupDimension && _pixels.Height <= GroupDimension;

    public void Dispose() => _frame?.Dispose();

    /// <summary>Writes the end of <c>LfGlobal</c>: the global tree, or its absence, and the global Modular data.</summary>
    public void WriteGlobal(LsbBitWriter writer)
    {
        if (_isConstant)
        {
            writer.WriteBool(true);
            JpegXlModularEncoder.WriteConstantGlobalTree(writer, GetSample(0, 0), _scope);
            JpegXlModularEncoder.WriteGlobalTreeHeader(writer);
            return;
        }

        if (_frame is not null && IsNoise(_frame))
        {
            _frame.Dispose();
            _frame = null;
        }

        if (_frame is not null)
        {
            _frame.BuildCode();
            if (!IsGlobal)
            {
                _frame.WriteGlobal(writer);
                return;
            }

            using var learned = new LsbBitWriter(_scope);
            _frame.WriteGlobal(learned);
            WriteSmallest(writer, learned, group: -1);
            return;
        }

        if (IsGlobal)
        {
            writer.WriteBool(false);
            EncodeRectangle(writer, 0, 0, _pixels.Width, _pixels.Height);
            return;
        }

        // The channel is larger than a group and coded in the groups, each with its own tree; the global Modular data use a
        // global tree of one leaf, so that every decoder agrees on what they hold
        writer.WriteBool(true);
        JpegXlModularEncoder.WriteUnusedGlobalTree(writer, _scope);
        JpegXlModularEncoder.WriteGlobalTreeHeader(writer);
    }

    /// <summary>Creates the state of a worker that writes groups, after <see cref="WriteGlobal"/>, or returns null when there is none.</summary>
    public JpegXlLosslessFrameEncoder.StreamWorker? CreateGroupWriter() => _frame?.CreateGroupWriter();

    /// <summary>Writes the channel in a group of the last pass, when it is not in the global data.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="group">The index of the group.</param>
    /// <param name="worker">The state created by <see cref="CreateGroupWriter"/>, which one worker uses at a time.</param>
    public void WriteGroup(LsbBitWriter writer, int group, JpegXlLosslessFrameEncoder.StreamWorker? worker)
    {
        var columns = (_pixels.Width + GroupDimension - 1) / GroupDimension;
        var x = group % columns * GroupDimension;
        var y = group / columns * GroupDimension;
        var width = Math.Min(GroupDimension, _pixels.Width - x);
        var height = Math.Min(GroupDimension, _pixels.Height - y);
        if (_isConstant)
        {
            JpegXlModularEncoder.WriteGlobalTreeHeader(writer);
            return;
        }

        if (_frame is null)
        {
            EncodeRectangle(writer, x, y, width, height);
            return;
        }

        using var learned = new LsbBitWriter(_scope);
        _frame.WriteGroup(learned, group, worker!);
        WriteSmallest(writer, learned, group);
    }

    /// <summary>
    /// Appends a part coded with the learned tree, or, when it is smaller, the same part with a tree of one leaf: the
    /// contexts of the learned tree can cost more than they save to a few samples, or to samples that are nearly all the same.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="learned">The part coded with the learned tree.</param>
    /// <param name="group">The index of the group, or -1 for the whole channel in the global data.</param>
    private void WriteSmallest(LsbBitWriter writer, LsbBitWriter learned, int group)
    {
        if (learned.BitCount >= SmallPartBitCount)
        {
            learned.CopyTo(writer);
            return;
        }

        using var simple = new LsbBitWriter(_scope);
        if (group < 0)
        {
            simple.WriteBool(false);
            EncodeRectangle(simple, 0, 0, _pixels.Width, _pixels.Height);
        }
        else
        {
            // The global data declare the transform of every group: with a palette, this one holds indexes too
            using var image = _frame!.LoadGroup(group);
            EncodeImage(simple, image);
        }

        (learned.BitCount < simple.BitCount ? learned : simple).CopyTo(writer);
    }

    private int GetSample(int x, int y)
    {
        var row = _pixels.GetRowSpanCore(y);
        return _bitsPerSample == 8 ? row[(x * 4) + 3] : unsafe(MemoryMarshal.Cast<byte, ushort>(row))[(x * 4) + 3];
    }

    /// <summary>
    /// Learns the tree, and returns whether the channel is noise that it does not compress: contexts that only fit the samples
    /// they are learned from make it larger.
    /// </summary>
    private bool IsNoise(JpegXlLosslessFrameEncoder frame)
        => frame.LearnTree() > MaxLearnedRatio * _bitsPerSample * _pixels.Width * _pixels.Height;

    /// <summary>Whether every alpha sample of the frame has the same value.</summary>
    private bool IsConstant()
    {
        var first = GetSample(0, 0);
        for (var y = 0; y < _pixels.Height; y++)
        {
            var row = _pixels.GetRowSpanCore(y);
            if (_bitsPerSample == 8)
            {
                row = row[..(_pixels.Width * 4)];
                for (var i = 3; i < row.Length; i += 4)
                {
                    if (row[i] != first)
                        return false;
                }
            }
            else
            {
                var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(row))[..(_pixels.Width * 4)];
                for (var i = 3; i < samples.Length; i += 4)
                {
                    if (samples[i] != first)
                        return false;
                }
            }
        }

        return true;
    }

    /// <summary>Writes a rectangle as a Modular sub-bitstream that holds its own tree.</summary>
    private void EncodeRectangle(LsbBitWriter writer, int x, int y, int width, int height)
    {
        using var image = new JpegXlModularImage(_bitsPerSample);
        image.AddChannel(width, height, 0, 0);
        image.Channels[0].Allocate(_scope);
        Load(image, x, y, width, height);
        EncodeImage(writer, image);
    }

    private void EncodeImage(LsbBitWriter writer, JpegXlModularImage image)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var effort = _frame is null || image.Channels[0].Samples.Length <= SmallPartSampleCount ? _effort : 0;
        JpegXlModularEncoder.Encode(writer, image, colorChannelCount: 0, effort, _scope, _cancellationToken);
    }

    /// <summary>Copies the alpha samples of a rectangle to the channel of an image.</summary>
    private void Load(JpegXlModularImage image, int x0, int y0, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var source = _pixels.GetRowSpanCore(y0 + y);
            var alpha = image.Channels[0].GetRow(y);
            if (_bitsPerSample == 8)
            {
                var pixels = source.Slice(x0 * 4, width * 4);
                for (var x = 0; x < width; x++)
                {
                    alpha[x] = pixels[(x * 4) + 3];
                }
            }
            else
            {
                var samples = unsafe(MemoryMarshal.Cast<byte, ushort>(source)).Slice(x0 * 4, width * 4);
                for (var x = 0; x < width; x++)
                {
                    alpha[x] = samples[(x * 4) + 3];
                }
            }
        }
    }
}
