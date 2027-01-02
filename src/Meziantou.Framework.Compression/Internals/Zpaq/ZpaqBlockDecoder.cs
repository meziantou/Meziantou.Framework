namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Decodes the segments of a block, one after the other: the model and the post-processor keep their state between the
/// segments. The decoder stops when it needs more input or more space, and keeps its state.
/// </summary>
internal sealed class ZpaqBlockDecoder
{
    /// <summary>
    /// More than the number of bytes that decoding a byte reads: the 4 first bytes of a segment, and at most 4 bytes for
    /// the end marker and for each of the 8 bits.
    /// </summary>
    private const int MaxSymbolLength = 64;

    private const int EndOfSegment = -1;

    private readonly ZpaqBlockHeader _header;
    private readonly ZpaqPredictor? _predictor;
    private readonly bool _useKnownTransforms;
    private ZpaqTransform? _transform;
    private PostProcessorState _state;
    private byte[] _program = [];
    private int _programLength;
    private uint _low = 1;
    private uint _high = uint.MaxValue;

    // The bytes of the input compared to the range, or the number of bytes that follow when the data are not modeled
    private uint _current;
    private bool _isSegmentEnding;

    /// <param name="header">The header of the block.</param>
    /// <param name="maxMemoryUsage">The maximum number of bytes that the decoder may allocate.</param>
    /// <param name="useKnownTransforms">Whether the programs that zpaq creates run as C# code. Otherwise, every program is interpreted.</param>
    /// <exception cref="InvalidDataException">The block needs more memory than the limit.</exception>
    public ZpaqBlockDecoder(ZpaqBlockHeader header, long maxMemoryUsage, bool useKnownTransforms = true)
    {
        header.EnsureMemoryUsage(maxMemoryUsage);
        _header = header;
        _useKnownTransforms = useKnownTransforms;
        _predictor = header.ComponentCount > 0 ? new ZpaqPredictor(header) : null;
    }

    private enum PostProcessorState
    {
        /// <summary>The next byte tells whether the data are transformed.</summary>
        Type,
        LengthLow,
        LengthHigh,
        Program,

        /// <summary>The next bytes are the output.</summary>
        Pass,

        /// <summary>The next bytes are the input of the program.</summary>
        Run,
    }

    /// <summary>Gets a value indicating whether the current segment is decoded.</summary>
    public bool IsSegmentCompleted { get; private set; }

    /// <summary>Gets the type of the transform, or <see langword="null"/> when the block has none, or when it is not read yet.</summary>
    internal Type? TransformType => _transform?.GetType();

    /// <summary>Starts to decode the next segment of the block.</summary>
    public void StartSegment()
    {
        IsSegmentCompleted = false;
        _isSegmentEnding = false;
        _current = 0;
    }

    /// <summary>Decodes bytes of the current segment.</summary>
    /// <param name="input">The data of the segment, which can be followed by other data.</param>
    /// <param name="position">The position in <paramref name="input"/>, moved after the bytes that are read.</param>
    /// <param name="isFinalInput">Whether no data follow <paramref name="input"/>.</param>
    /// <param name="output">The buffer to fill.</param>
    /// <returns>The number of bytes written. When it is 0 and the segment is not completed, the decoder needs more input.</returns>
    /// <exception cref="InvalidDataException">The data are not valid.</exception>
    public int Decode(ReadOnlySpan<byte> input, ref int position, bool isFinalInput, Span<byte> output)
    {
        var written = 0;
        while (written < output.Length && !IsSegmentCompleted)
        {
            if (_transform is { IsSuspended: true })
            {
                _transform.Resume(output, ref written);
            }
            else if (!_isSegmentEnding)
            {
                if (!isFinalInput && input.Length - position < MaxSymbolLength)
                    break;

                if (_predictor is null && _current > 0)
                {
                    if (_state is PostProcessorState.Pass)
                    {
                        CopyStoredBytes(input, ref position, output, ref written);
                        continue;
                    }

                    if (_state is PostProcessorState.Run && position < input.Length)
                    {
                        var length = (int)Math.Min(_current, (uint)(input.Length - position));
                        length = _transform!.Process(input.Slice(position, length), output, ref written);
                        position += length;
                        _current -= (uint)length;
                        continue;
                    }
                }

                var symbol = _predictor is null ? DecodeStoredSymbol(input, ref position) : DecodeModeledSymbol(_predictor, input, ref position);
                _isSegmentEnding = symbol is EndOfSegment;
                PostProcess(symbol, output, ref written);
            }

            if (_isSegmentEnding && _transform is not { IsSuspended: true })
            {
                IsSegmentCompleted = true;
            }
        }

        return written;
    }

    private void PostProcess(int symbol, Span<byte> output, ref int written)
    {
        if (symbol is EndOfSegment && _state is not (PostProcessorState.Pass or PostProcessorState.Run))
            throw new InvalidDataException("A segment of a ZPAQ block ends before the definition of its transform.");

        switch (_state)
        {
            case PostProcessorState.Type:
                _state = symbol switch
                {
                    0 => PostProcessorState.Pass,
                    1 => PostProcessorState.LengthLow,
                    _ => throw new InvalidDataException("The type of the transform of a ZPAQ block is not valid."),
                };
                break;

            case PostProcessorState.LengthLow:
                _programLength = symbol;
                _state = PostProcessorState.LengthHigh;
                break;

            case PostProcessorState.LengthHigh:
                _programLength += symbol << 8;
                if (_programLength is 0)
                    throw new InvalidDataException("The transform of a ZPAQ block is empty.");

                _program = new byte[_programLength];
                _programLength = 0;
                _state = PostProcessorState.Program;
                break;

            case PostProcessorState.Program:
                _program[_programLength++] = (byte)symbol;
                if (_programLength == _program.Length)
                {
                    _transform = (_useKnownTransforms ? ZpaqTransformPrograms.TryCreate(_program, _header.PostMemoryBits, _header.PostHashBits) : null)
                        ?? new ZpaqInterpretedTransform(_program, _header.PostHashBits, _header.PostMemoryBits);
                    _state = PostProcessorState.Run;
                }

                break;

            case PostProcessorState.Pass:
                if (symbol is not EndOfSegment)
                {
                    output[written++] = (byte)symbol;
                }

                break;

            case PostProcessorState.Run:
                if (symbol is EndOfSegment)
                {
                    _transform!.Complete(output, ref written);
                }
                else
                {
                    _transform!.Process([(byte)symbol], output, ref written);
                }

                break;
        }
    }

    private int DecodeModeledSymbol(ZpaqPredictor predictor, ReadOnlySpan<byte> input, ref int position)
    {
        if (_current is 0)
        {
            ReadCurrent(input, ref position);
        }

        if (DecodeBit(input, ref position, probability: 0) is not 0)
        {
            if (_current is not 0)
                throw new InvalidDataException("The end of a segment of a ZPAQ block is not valid.");

            return EndOfSegment;
        }

        var symbol = 1;
        while (symbol < 256)
        {
            var bit = DecodeBit(input, ref position, ((uint)predictor.Predict() * 2) + 1);
            predictor.Update(bit);
            symbol = (symbol * 2) + bit;
        }

        return symbol - 256;
    }

    /// <summary>Decodes a bit, whose probability to be 1 is <paramref name="probability"/> / 2^16.</summary>
    private int DecodeBit(ReadOnlySpan<byte> input, ref int position, uint probability)
    {
        if (_current < _low || _current > _high)
            throw new InvalidDataException("The data of a ZPAQ block are corrupted.");

        var middle = _low + (uint)(((ulong)(_high - _low) * probability) >> 16);
        int bit;
        if (_current <= middle)
        {
            bit = 1;
            _high = middle;
        }
        else
        {
            bit = 0;
            _low = middle + 1;
        }

        while ((_high ^ _low) < 0x1000000)
        {
            _high = (_high << 8) | 255;
            _low <<= 8;
            _low += _low is 0 ? 1u : 0;
            _current = (_current << 8) | ReadByte(input, ref position);
        }

        return bit;
    }

    private int DecodeStoredSymbol(ReadOnlySpan<byte> input, ref int position)
    {
        if (_current is 0)
        {
            ReadCurrent(input, ref position);
            if (_current is 0)
                return EndOfSegment;
        }

        _current--;
        return ReadByte(input, ref position);
    }

    private void CopyStoredBytes(ReadOnlySpan<byte> input, ref int position, Span<byte> output, ref int written)
    {
        var length = (int)Math.Min(_current, (uint)Math.Min(input.Length - position, output.Length - written));
        if (length is 0)
            throw CreateEndOfDataException();

        input.Slice(position, length).CopyTo(output[written..]);
        position += length;
        written += length;
        _current -= (uint)length;
    }

    private void ReadCurrent(ReadOnlySpan<byte> input, ref int position)
    {
        for (var i = 0; i < 4; i++)
        {
            _current = (_current << 8) | ReadByte(input, ref position);
        }
    }

    private static byte ReadByte(ReadOnlySpan<byte> input, ref int position)
    {
        if ((uint)position >= (uint)input.Length)
            throw CreateEndOfDataException();

        return input[position++];
    }

    private static InvalidDataException CreateEndOfDataException() => new("Unexpected end of data.");
}
