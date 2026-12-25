// A port of the LZMA2 encoder of the LZMA SDK (Lzma2Enc.c) by Igor Pavlov, which is in the public domain.
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Encodes LZMA2 chunks: LZMA chunks of at most 2 MiB of data and 64 KiB of compressed data, or uncompressed chunks when the
/// data does not compress. The first chunk resets the dictionary, so the chunks of several blocks can follow each other in
/// one LZMA2 stream. The caller writes the end of the stream. <see cref="Finish"/> encodes the rest of the input: disposing
/// the encoder only releases its memory.
/// </summary>
internal sealed class Lzma2ChunkEncoder : WriteOnlyStreamBase
{
    private const int PackSizeMax = 1 << 16;
    private const int UnpackSizeMax = 1 << 21;
    private const int CopyChunkSize = 1 << 16;

    private readonly LzmaEncoder _encoder;
    private readonly byte _propertiesByte;
    private readonly byte[] _header = new byte[6];
    private bool _needInitState = true;
    private bool _needInitProperties = true;
    private long _sourcePosition;
    private bool _chunkStarted;

    /// <param name="output">The stream that receives the chunks.</param>
    /// <param name="settings">The settings of the encoder: LZMA2 requires lc + lp &lt;= 4.</param>
    public Lzma2ChunkEncoder(Stream output, LzmaEncoderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.LiteralContextBits + settings.LiteralPositionBits > 4)
            throw new ArgumentOutOfRangeException(nameof(settings), "LZMA2 requires lc + lp <= 4.");

        _encoder = new LzmaEncoder(settings, keepBefore: UnpackSizeMax);
        Output = output;
        _propertiesByte = LzmaConstants.EncodeProperties(settings.LiteralContextBits, settings.LiteralPositionBits, settings.PositionBits);
    }

    /// <summary>Gets or sets the stream that receives the chunks.</summary>
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The encoder does not own it")]
    public Stream Output { get; set; }

    /// <summary>Gets the approximate number of bytes that an encoder allocates to encode a block (see <see cref="EncodeBlock"/>).</summary>
    public static long GetMemoryUsage(LzmaEncoderSettings settings, long blockSize, bool useMatchFinderThread) => LzmaEncoder.GetMemoryUsage(settings, UnpackSizeMax, blockSize, useMatchFinderThread);

    /// <summary>Gets the number of bytes of the chunks written since the start of the input.</summary>
    public long CompressedLength { get; private set; }

    /// <summary>
    /// Encodes a whole block, whatever the encoder encoded before: the chunks only depend on the settings and on the data of the
    /// block.
    /// </summary>
    /// <param name="block">The data.</param>
    /// <param name="matchFinderThreadCount">The number of threads that find the matches, or 0 to find them on the calling thread. It does not change the output.</param>
    /// <param name="isCanceled">Returns <see langword="true"/> to stop the encoding with an <see cref="OperationCanceledException"/>.</param>
    public void EncodeBlock(SegmentedBuffer block, int matchFinderThreadCount, Func<bool> isCanceled)
    {
        ResetChunks();
        try
        {
            _encoder.BeginInput(block, matchFinderThreadCount);
            for (var i = 0; i < block.SegmentCount; i++)
            {
                if (isCanceled())
                    throw new OperationCanceledException();

                Write(block.GetSegment(i));
            }

            Finish();
        }
        finally
        {
            _encoder.EndMatchFinderThread();
        }
    }

    /// <summary>Starts another input, which is encoded as by a new encoder, with the memory of the previous one.</summary>
    public void Reset()
    {
        ResetChunks();
        _encoder.Reset();
    }

    private void ResetChunks()
    {
        _needInitState = true;
        _needInitProperties = true;
        _sourcePosition = 0;
        _chunkStarted = false;
        CompressedLength = 0;
    }

    /// <summary>Appends input, and encodes the chunks that do not depend on the input that follows.</summary>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            buffer = buffer[_encoder.Append(buffer)..];
            if (_encoder.HasMatchFinder)
            {
                Encode(finishing: false);
            }
        }
    }

    /// <summary>Encodes the buffered input and ends the current chunk, so that the data written so far can be decoded.</summary>
    public void FlushChunk()
    {
        if (_encoder.EnsureMatchFinder())
        {
            Encode(finishing: true);
        }
    }

    /// <summary>Encodes the rest of the input.</summary>
    public void Finish()
    {
        _encoder.EndInput();
        Encode(finishing: true);
    }

    private void Encode(bool finishing)
    {
        while (true)
        {
            if (!_chunkStarted)
            {
                _encoder.SaveState();
                if (_needInitState)
                {
                    _encoder.ResetState();
                }

                _encoder.RangeEncoder.Init();
                _encoder.BeginBlock();
                _chunkStarted = true;
            }

            if (!_encoder.CodeOneBlock(finishing, useLimits: true, PackSizeMax, UnpackSizeMax))
                return;

            var rc = _encoder.RangeEncoder;
            rc.Flush();
            _chunkStarted = false;
            var unpackSize = (int)(_encoder.Position - _sourcePosition);
            if (unpackSize == 0)
            {
                // Nothing was encoded: the input ended
                _encoder.RestoreState();
                return;
            }

            var packSize = rc.Length;
            if (packSize + 2 >= unpackSize || packSize > PackSizeMax)
            {
                WriteUncompressedChunks(unpackSize);
                _encoder.RestoreState();
            }
            else
            {
                var u = unpackSize - 1;
                var pm = packSize - 1;
                var mode = _sourcePosition == 0 ? 3 : _needInitState ? (_needInitProperties ? 2 : 1) : 0;
                var headerLength = 0;
                _header[headerLength++] = (byte)(0x80 | (mode << 5) | ((u >> 16) & 0x1F));
                _header[headerLength++] = (byte)(u >> 8);
                _header[headerLength++] = (byte)u;
                _header[headerLength++] = (byte)(pm >> 8);
                _header[headerLength++] = (byte)pm;
                if (_needInitProperties)
                {
                    _header[headerLength++] = _propertiesByte;
                }

                _needInitProperties = false;
                _needInitState = false;
                Output.Write(_header, 0, headerLength);
                Output.Write(rc.Buffer, 0, packSize);
                CompressedLength += headerLength + packSize;
                _sourcePosition += unpackSize;
            }

            rc.Clear();
        }
    }

    private void WriteUncompressedChunks(int unpackSize)
    {
        var data = _encoder.InputBuffer.AsSpan(_encoder.InputPosition - unpackSize, unpackSize);
        while (!data.IsEmpty)
        {
            var count = Math.Min(data.Length, CopyChunkSize);
            _header[0] = (byte)(_sourcePosition == 0 ? 1 : 2);
            _header[1] = (byte)((count - 1) >> 8);
            _header[2] = (byte)(count - 1);
            Output.Write(_header, 0, 3);
            Output.Write(data[..count]);
            CompressedLength += 3 + count;
            _sourcePosition += count;
            data = data[count..];
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _encoder.Dispose();
        }

        base.Dispose(disposing);
    }
}
