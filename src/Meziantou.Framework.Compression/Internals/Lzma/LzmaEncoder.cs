// A port of the LZMA encoder of the LZMA SDK (LzmaEnc.c) by Igor Pavlov, which is in the public domain: the optimal parser
// (normal mode) and the greedy parser (fast mode), with the price tables of the SDK.
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// The LZMA encoder. The input is appended with <see cref="Append"/>; <see cref="CodeOneBlock"/> encodes while enough input
/// is buffered (<see cref="LookAhead"/> bytes, so the parser sees what it would see with the whole input), and the encoded
/// bytes accumulate in <see cref="RangeEncoder"/>. The match finder is created once the dictionary is full or the input
/// ends, so a small input does not allocate the tables of a large dictionary. When the input is flushed before, the
/// dictionary of the match finder grows with the input.
/// </summary>
internal sealed class LzmaEncoder : IDisposable
{
    /// <summary>The number of bytes of input the encoder needs after the current position, except at the end of the input.</summary>
    public const int LookAhead = NumOpts + (2 * LzmaConstants.MatchLenMax) + 16;

    /// <summary>
    /// The number of bytes in <see cref="RangeEncoder"/> after which <see cref="CodeOneBlock"/> returns when it does not use
    /// limits, so that the caller writes them.
    /// </summary>
    public const int MaxBufferedOutput = 1 << 20;

    /// <summary>The largest array of <see cref="Append"/> that is kept for the next input.</summary>
    private const int MaxReusedPendingInput = 1 << 20;
    private const int MinGrowingDictionarySize = 1 << 16;
    private const int GrowingDictionaryFactor = 8;

    private const int NumOpts = 1 << 11;
    private const int NumMoveReducingBits = 4;
    private const int NumBitPriceShiftBits = 4;
    private const uint BitModelTotal = 1 << 11;
    private const uint InfinityPrice = 1 << 30;
    private const uint NotALiteral = uint.MaxValue;
    private const uint StateLiteralAfterMatch = 4;
    private const uint StateLiteralAfterRep = 5;
    private const uint StateRepAfterLiteral = 8;

    // The number of matches, and of reps, after which the prices are computed again
    private const int PriceUpdateInterval = 64;
    private const int DistTableSizeMax = 64;
    private const int NumLenPrices = LzmaConstants.LenNumSymbolsTotal;

    // The layout of the probabilities, the one of the decoder
    private const int IsMatch = 0;
    private const int IsRep = IsMatch + (LzmaConstants.NumStates << LzmaConstants.NumPosBitsMax);
    private const int IsRepG0 = IsRep + LzmaConstants.NumStates;
    private const int IsRepG1 = IsRepG0 + LzmaConstants.NumStates;
    private const int IsRepG2 = IsRepG1 + LzmaConstants.NumStates;
    private const int IsRep0Long = IsRepG2 + LzmaConstants.NumStates;
    private const int PosSlot = IsRep0Long + (LzmaConstants.NumStates << LzmaConstants.NumPosBitsMax);
    private const int SpecPos = PosSlot + (LzmaConstants.NumLenToPosStates << LzmaConstants.NumPosSlotBits);
    private const int Align = SpecPos + LzmaConstants.NumFullDistances - LzmaConstants.EndPosModelIndex;
    private const int LenCoder = Align + LzmaConstants.AlignTableSize;
    private const int RepLenCoder = LenCoder + LzmaConstants.NumLenProbs;
    private const int Literal = RepLenCoder + LzmaConstants.NumLenProbs;

    private const int LenChoice = 0;
    private const int LenChoice2 = 1;
    private const int LenLow = 2;
    private const int LenMid = LenLow + (LzmaConstants.NumPosStatesMax << LzmaConstants.LenNumLowBits);
    private const int LenHigh = LenMid + (LzmaConstants.NumPosStatesMax << LzmaConstants.LenNumMidBits);

    private static readonly uint[] ProbPrices = CreateProbPrices();
    private static readonly byte[] LiteralNextStates = [0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 4, 5];
    private static readonly byte[] MatchNextStates = [7, 7, 7, 7, 7, 7, 7, 10, 10, 10, 10, 10];
    private static readonly byte[] RepNextStates = [8, 8, 8, 8, 8, 8, 8, 11, 11, 11, 11, 11];
    private static readonly byte[] ShortRepNextStates = [9, 9, 9, 9, 9, 9, 9, 11, 11, 11, 11, 11];

    private readonly LzmaEncoderSettings _settings;
    private readonly int _lc;
    private readonly uint _lpMask;
    private readonly uint _pbMask;
    private readonly int _numFastBytes;
    private readonly bool _fastMode;
    private readonly int _keepBefore;
    private readonly ushort[] _probs;
    private ushort[]? _savedProbs;
    private uint _savedState;
    private readonly uint[] _savedReps = new uint[LzmaConstants.NumReps];

    private LzmaMatchFinder? _matchFinder;

    /// <summary>The match finder of the previous input, whose tables are reused when they are large enough.</summary>
    private LzmaMatchFinder? _unusedMatchFinder;
    private LzmaMatchFinderThread? _matchFinderThread;

    /// <summary>Whether the dictionary of the match finder is smaller than the one of the settings, and grows with the input.</summary>
    private bool _isDictionaryGrowing;
    private byte[]? _pendingInput;
    private int _pendingLength;

    private uint _state;
    private readonly uint[] _reps = new uint[LzmaConstants.NumReps];

    private readonly Optimal[] _opt = new Optimal[NumOpts];
    private uint _optimumEndIndex;
    private uint _optimumCurrentIndex;
    private uint _longestMatchLength;
    private uint _numPairs;
    private uint _numAvail;
    private uint _additionalOffset;
    private readonly uint[] _matches = new uint[(LzmaConstants.MatchLenMax * 2) + 2 + 1];

    private uint _distTableSize;
    private readonly uint[] _posSlotPrices = new uint[LzmaConstants.NumLenToPosStates * DistTableSizeMax];
    private readonly uint[] _distancesPrices = new uint[LzmaConstants.NumLenToPosStates * LzmaConstants.NumFullDistances];
    private readonly uint[] _alignPrices = new uint[LzmaConstants.AlignTableSize];
    private uint _matchPriceCount;

    private readonly uint[] _lenPrices = new uint[LzmaConstants.NumPosStatesMax * NumLenPrices];
    private readonly uint[] _repLenPrices = new uint[LzmaConstants.NumPosStatesMax * NumLenPrices];
    private int _repLenPriceCount;
    private uint _lenTableSize;

    private long _nowPos64;
    private long _blockStart;

    /// <param name="settings">The settings, which are validated.</param>
    /// <param name="keepBefore">The number of encoded bytes the caller reads back from <see cref="InputBuffer"/> (the uncompressed chunks of LZMA2).</param>
    public LzmaEncoder(LzmaEncoderSettings settings, int keepBefore = 0)
    {
        settings.Validate();
        _settings = settings.Clone();
        _lc = settings.LiteralContextBits;
        _lpMask = (1u << settings.LiteralPositionBits) - 1;
        _pbMask = (1u << settings.PositionBits) - 1;
        _numFastBytes = settings.NiceLength;
        _fastMode = settings.Mode is LzmaEncoderMode.Fast;
        _keepBefore = keepBefore;
        _probs = new ushort[Literal + (0x300 << (settings.LiteralContextBits + settings.LiteralPositionBits))];
        ResetOptimals();
        ResetState();
    }

    /// <summary>Gets the range encoder that holds the encoded bytes.</summary>
    public LzmaRangeEncoder RangeEncoder { get; } = new();

    /// <summary>Gets the number of bytes encoded since the creation of the encoder.</summary>
    public long Position => _nowPos64;

    /// <summary>Gets the input buffer: the encoded bytes end at <see cref="InputPosition"/> when <see cref="CodeOneBlock"/> returns at the end of a block.</summary>
    public byte[] InputBuffer => _matchFinder!.Buffer;

    /// <summary>Gets the position, in <see cref="InputBuffer"/>, of the first byte that is not encoded.</summary>
    public int InputPosition => _matchFinder!.BufferPosition - (int)_additionalOffset;

    /// <summary>Gets a value indicating whether the match finder exists: the encoder buffers the input until then.</summary>
    public bool HasMatchFinder => _matchFinder is not null;

    /// <summary>Resets the probabilities, the state and the repeated distances (LzmaEnc_Init).</summary>
    public void ResetState()
    {
        _probs.AsSpan().Fill((ushort)(BitModelTotal >> 1));
        _state = 0;
        Array.Clear(_reps);
        _optimumEndIndex = 0;
        _optimumCurrentIndex = 0;
        _additionalOffset = 0;
    }

    private void ResetOptimals()
    {
        foreach (ref var item in _opt.AsSpan())
        {
            item.Price = InfinityPrice;
        }
    }

    /// <summary>Starts a new input. It is encoded as by a new encoder, but the tables of the previous input are reused.</summary>
    public void Reset()
    {
        ResetState();
        ResetOptimals();
        RangeEncoder.Init();
        _nowPos64 = 0;
        _blockStart = 0;
        _pendingLength = 0;
        _isDictionaryGrowing = false;
        if (_matchFinder is not null)
        {
            _unusedMatchFinder?.Dispose();
            _unusedMatchFinder = _matchFinder;
            _matchFinder = null;
        }
    }

    /// <summary>
    /// Starts a new input whose data is known, which the caller still appends with <see cref="Append"/>. It is encoded as by a new
    /// encoder, but the tables of the previous input are reused.
    /// </summary>
    /// <param name="input">The whole input.</param>
    /// <param name="matchFinderThreadCount">The number of threads that find the matches until <see cref="EndMatchFinderThread"/>, or 0 to find them on the calling thread.</param>
    public void BeginInput(SegmentedBuffer input, int matchFinderThreadCount)
    {
        Reset();

        // The dictionary size of EndInput, or of Append when the dictionary is full
        var dictionarySize = (int)Math.Clamp(input.Length, LzmaConstants.MinDictionarySize, _settings.DictionarySize);
        if (matchFinderThreadCount > 0)
        {
            _matchFinderThread ??= new LzmaMatchFinderThread(_settings.Clone());
            _matchFinderThread.Start(input, dictionarySize, matchFinderThreadCount);
        }

        CreateMatchFinder(dictionarySize, input.Length);
    }

    /// <summary>Stops the thread of the match finder, when it is used.</summary>
    public void EndMatchFinderThread() => _matchFinderThread?.Stop();

    /// <summary>Saves the probabilities and the state, before an LZMA2 chunk that may be stored uncompressed.</summary>
    public void SaveState()
    {
        _savedProbs ??= new ushort[_probs.Length];
        _probs.AsSpan().CopyTo(_savedProbs);
        _savedState = _state;
        _reps.AsSpan().CopyTo(_savedReps);
    }

    /// <summary>Restores the state of <see cref="SaveState"/>: the decoder does not see the chunk that was stored uncompressed.</summary>
    public void RestoreState()
    {
        _savedProbs.AsSpan().CopyTo(_probs);
        _state = _savedState;
        _savedReps.AsSpan().CopyTo(_reps);
    }

    /// <summary>Appends input.</summary>
    /// <returns>The number of bytes appended: the caller encodes (<see cref="CodeOneBlock"/>) and appends the rest.</returns>
    public int Append(ReadOnlySpan<byte> data)
    {
        if (_matchFinder is not null)
        {
            if (_isDictionaryGrowing && _matchFinder.BufferEnd + (long)data.Length > _matchFinder.DictionarySize)
            {
                GrowDictionary(_matchFinder.BufferEnd + (long)data.Length);
            }

            return _matchFinder.Append(data);
        }

        var dictionarySize = _settings.DictionarySize;
        var count = Math.Min(data.Length, dictionarySize - _pendingLength);
        if (_pendingInput is null || _pendingInput.Length < _pendingLength + count)
        {
            var newLength = Math.Max(Math.Max(_pendingLength + count, 4096), (int)Math.Min((_pendingInput?.Length ?? 0) * 2L, dictionarySize));
            Array.Resize(ref _pendingInput, newLength);
        }

        data[..count].CopyTo(_pendingInput.AsSpan(_pendingLength));
        _pendingLength += count;
        if (_pendingLength == dictionarySize)
        {
            CreateMatchFinder(dictionarySize, maxInputLength: -1);
        }

        return count;
    }

    /// <summary>Ends the input. When the dictionary is not full, the match finder is created with a dictionary of the size of the input.</summary>
    public void EndInput()
    {
        if (_matchFinder is null)
        {
            if (_pendingLength == 0)
                return;

            CreateMatchFinder(Math.Max(_pendingLength, LzmaConstants.MinDictionarySize), _pendingLength);
        }

        _matchFinder.EndInput();
    }

    /// <summary>
    /// Creates the match finder before a flush, when more input may follow. Its dictionary depends on the length of the input:
    /// it grows when more input follows.
    /// </summary>
    /// <returns><see langword="false"/> when there is no input to encode.</returns>
    public bool EnsureMatchFinder()
    {
        if (_matchFinder is null)
        {
            if (_pendingLength == 0)
                return false;

            CreateGrowingMatchFinder(_pendingLength);
            AppendPendingInput();
        }

        return true;
    }

    /// <summary>Creates a match finder whose dictionary is larger than the input, up to the dictionary size of the settings.</summary>
    [MemberNotNull(nameof(_matchFinder))]
    private void CreateGrowingMatchFinder(long inputLength)
    {
        // Each growth inserts again the previous positions in the tables: the factor keeps this cost low
        var maxDictionarySize = Math.Min(_settings.DictionarySize, LzmaMatchFinder.GetMaxDictionarySize(_settings.MatchFinder));
        var dictionarySize = Math.Max(inputLength * GrowingDictionaryFactor, MinGrowingDictionarySize);
        _isDictionaryGrowing = dictionarySize < maxDictionarySize / 2;
        if (_isDictionaryGrowing)
        {
            // The dictionary grows before the input is longer than it
            _matchFinder = CreateMatchFinderCore((int)dictionarySize, maxInputLength: dictionarySize);
        }
        else
        {
            _matchFinder = CreateMatchFinderCore(maxDictionarySize, maxInputLength: -1);
        }

        // The prices of all the distances that the next match finders can return
        SetDistanceTableSize(maxDictionarySize);
    }

    private void GrowDictionary(long inputLength)
    {
        // The input was never larger than the dictionary: the match finder still has all of it
        var previous = _matchFinder!;
        var position = previous.BufferPosition;
        CreateGrowingMatchFinder(inputLength);
        var appended = _matchFinder.Append(previous.Buffer.AsSpan(0, previous.BufferEnd));
        Debug.Assert(appended == previous.BufferEnd);
        if (position != 0)
        {
            _matchFinder.Skip((uint)position);
        }

        previous.Dispose();
    }

    private LzmaMatchFinder CreateMatchFinderCore(int dictionarySize, long maxInputLength)
    {
        var producer = _matchFinderThread is { IsRunning: true } ? _matchFinderThread : null;
        var matchFinder = _unusedMatchFinder;
        _unusedMatchFinder = null;
        if (matchFinder?.TryReset(dictionarySize, producer, maxInputLength) is true)
            return matchFinder;

        matchFinder?.Dispose();
        return LzmaMatchFinder.Create(_settings, dictionarySize, GetMatchFinderKeepBefore(_keepBefore), producer, maxInputLength);
    }

    /// <summary>Gets the number of bytes that the match finder keeps before the dictionary.</summary>
    private static int GetMatchFinderKeepBefore(int keepBefore) => keepBefore + NumOpts + 16;

    /// <summary>Gets the approximate number of bytes that an encoder allocates for an input whose length is known (see <see cref="BeginInput"/>).</summary>
    public static long GetMemoryUsage(LzmaEncoderSettings settings, int keepBefore, long inputLength, bool useMatchFinderThread)
    {
        // The probabilities, the prices, the optimal parser and the output of the range encoder
        const long OtherMemoryUsage = 1 << 20;
        var kind = settings.MatchFinder;
        var dictionarySize = (int)Math.Clamp(inputLength, LzmaConstants.MinDictionarySize, settings.DictionarySize);
        var result = OtherMemoryUsage +
            LzmaMatchFinder.GetTablesMemoryUsage(kind, dictionarySize) +
            LzmaMatchFinder.GetBufferMemoryUsage(kind, dictionarySize, GetMatchFinderKeepBefore(keepBefore), inputLength);
        if (useMatchFinderThread)
        {
            result += LzmaMatchFinderThread.ThreadsMemoryUsage + LzmaMatchFinder.GetBufferMemoryUsage(kind, dictionarySize, keepBefore: 0, inputLength);
        }

        return result;
    }

    [MemberNotNull(nameof(_matchFinder))]
    private void CreateMatchFinder(int dictionarySize, long maxInputLength)
    {
        _matchFinder = CreateMatchFinderCore(dictionarySize, maxInputLength);
        SetDistanceTableSize(_matchFinder.DictionarySize);
        AppendPendingInput();
    }

    private void SetDistanceTableSize(int dictionarySize)
    {
        uint i;
        for (i = 0; i < 31; i++)
        {
            if ((uint)dictionarySize <= (1u << (int)i))
                break;
        }

        _distTableSize = i * 2;
    }

    private void AppendPendingInput()
    {
        Debug.Assert(_matchFinder is not null);
        var pending = _pendingInput.AsSpan(0, _pendingLength);
        while (!pending.IsEmpty)
        {
            pending = pending[_matchFinder.Append(pending)..];
        }

        if (_pendingInput?.Length > MaxReusedPendingInput)
        {
            _pendingInput = null;
        }

        _pendingLength = 0;
    }

    /// <summary>Prepares the price tables for a new block (LzmaEnc_InitPrices).</summary>
    public void BeginBlock()
    {
        if (!_fastMode)
        {
            FillDistancesPrices();
            FillAlignPrices();
            _lenTableSize = (uint)(_numFastBytes + 1 - LzmaConstants.MatchLenMin);
            UpdateLenPrices(LenCoder, _lenPrices);
            UpdateLenPrices(RepLenCoder, _repLenPrices);
            _repLenPriceCount = 0;
        }

        _blockStart = _nowPos64;
    }

    /// <summary>
    /// Encodes the buffered input (LzmaEnc_CodeOneBlock). Without <paramref name="finishing"/>, it stops when less than
    /// <see cref="LookAhead"/> bytes of input are buffered. Without <paramref name="useLimits"/>, it also stops when
    /// <see cref="MaxBufferedOutput"/> bytes of output are buffered: the caller writes them, and calls it again.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the block ends: all the input is encoded (with <paramref name="finishing"/>), or the
    /// limits are reached; <see langword="false"/> when more input is needed.
    /// </returns>
    public bool CodeOneBlock(bool finishing, bool useLimits, uint maxPackSize, uint maxUnpackSize)
    {
        var mf = _matchFinder;
        if (mf is null)
            return false;

        var rc = RangeEncoder;
        if (_nowPos64 == 0)
        {
            if (!finishing && mf.Available < LookAhead)
                return false;

            if (mf.Available == 0)
                return true;

            ReadMatchDistances(out _);
            rc.EncodeBit(_probs, IsMatch + (int)(_state << LzmaConstants.NumPosBitsMax), 0);
            _state = LiteralNextStates[_state];
            var curByte = mf.Buffer[mf.BufferPosition - (int)_additionalOffset];
            rc.EncodeLiteral(_probs, Literal, curByte);
            _additionalOffset--;
            _nowPos64++;
        }

        while (true)
        {
            if (_additionalOffset == 0)
            {
                if (mf.Available == 0)
                    return finishing;

                if (useLimits)
                {
                    var processed = (uint)(_nowPos64 - _blockStart);
                    if (processed + NumOpts + 300 >= maxUnpackSize || rc.Processed + (NumOpts * 4) >= maxPackSize)
                        return true;
                }
                else if (rc.Length >= MaxBufferedOutput)
                {
                    return true;
                }
            }

            if (!finishing && (_fastMode || _optimumEndIndex == _optimumCurrentIndex) && mf.Available < LookAhead)
                return false;

            var nowPos32 = (uint)_nowPos64;
            uint pos;
            var len = _fastMode ? GetOptimumFast(out pos) : GetOptimum(nowPos32, out pos);
            var posState = nowPos32 & _pbMask;
            if (len == 1 && pos == NotALiteral)
            {
                rc.EncodeBit(_probs, IsMatch + (int)((_state << LzmaConstants.NumPosBitsMax) + posState), 0);
                var data = mf.BufferPosition - (int)_additionalOffset;
                var buffer = mf.Buffer;
                var curByte = buffer[data];
                var probs = LiteralProbs(nowPos32, buffer[data - 1]);
                if (_state < 7)
                {
                    rc.EncodeLiteral(_probs, probs, curByte);
                }
                else
                {
                    rc.EncodeMatchedLiteral(_probs, probs, curByte, buffer[data - (int)_reps[0] - 1]);
                }

                _state = LiteralNextStates[_state];
            }
            else
            {
                rc.EncodeBit(_probs, IsMatch + (int)((_state << LzmaConstants.NumPosBitsMax) + posState), 1);
                if (pos < LzmaConstants.NumReps)
                {
                    rc.EncodeBit(_probs, IsRep + (int)_state, 1);
                    if (pos == 0)
                    {
                        rc.EncodeBit(_probs, IsRepG0 + (int)_state, 0);
                        rc.EncodeBit(_probs, IsRep0Long + (int)((_state << LzmaConstants.NumPosBitsMax) + posState), len == 1 ? 0u : 1u);
                    }
                    else
                    {
                        var distance = _reps[pos];
                        rc.EncodeBit(_probs, IsRepG0 + (int)_state, 1);
                        if (pos == 1)
                        {
                            rc.EncodeBit(_probs, IsRepG1 + (int)_state, 0);
                        }
                        else
                        {
                            rc.EncodeBit(_probs, IsRepG1 + (int)_state, 1);
                            rc.EncodeBit(_probs, IsRepG2 + (int)_state, pos - 2);
                            if (pos == 3)
                            {
                                _reps[3] = _reps[2];
                            }

                            _reps[2] = _reps[1];
                        }

                        _reps[1] = _reps[0];
                        _reps[0] = distance;
                    }

                    if (len == 1)
                    {
                        _state = ShortRepNextStates[_state];
                    }
                    else
                    {
                        EncodeLength(rc, RepLenCoder, len - LzmaConstants.MatchLenMin, posState);
                        _repLenPriceCount++;
                        _state = RepNextStates[_state];
                    }
                }
                else
                {
                    rc.EncodeBit(_probs, IsRep + (int)_state, 0);
                    _state = MatchNextStates[_state];
                    EncodeLength(rc, LenCoder, len - LzmaConstants.MatchLenMin, posState);
                    pos -= LzmaConstants.NumReps;
                    EncodeDistance(rc, pos, len);
                    _reps[3] = _reps[2];
                    _reps[2] = _reps[1];
                    _reps[1] = _reps[0];
                    _reps[0] = pos;
                    _matchPriceCount++;
                }
            }

            _additionalOffset -= len;
            _nowPos64 += len;
            if (_additionalOffset == 0 && !_fastMode)
            {
                if (_matchPriceCount >= PriceUpdateInterval)
                {
                    FillAlignPrices();
                    FillDistancesPrices();
                    UpdateLenPrices(LenCoder, _lenPrices);
                }

                if (_repLenPriceCount >= PriceUpdateInterval)
                {
                    UpdateLenPrices(RepLenCoder, _repLenPrices);
                    _repLenPriceCount = 0;
                }
            }
        }
    }

    /// <summary>Writes the end marker (a match with the distance 0xFFFFFFFF).</summary>
    public void WriteEndMarker()
    {
        var rc = RangeEncoder;
        var posState = (uint)_nowPos64 & _pbMask;
        rc.EncodeBit(_probs, IsMatch + (int)((_state << LzmaConstants.NumPosBitsMax) + posState), 1);
        rc.EncodeBit(_probs, IsRep + (int)_state, 0);
        _state = MatchNextStates[_state];
        const uint Length = LzmaConstants.MatchLenMin;
        EncodeLength(rc, LenCoder, Length - LzmaConstants.MatchLenMin, posState);
        rc.EncodeTree(_probs, PosSlot + (int)(GetLenToPosState(Length) << LzmaConstants.NumPosSlotBits), LzmaConstants.NumPosSlotBits, (1 << LzmaConstants.NumPosSlotBits) - 1);
        rc.EncodeDirectBits(((1u << 30) - 1) >> LzmaConstants.NumAlignBits, 30 - LzmaConstants.NumAlignBits);
        rc.EncodeReverseTree(_probs, Align, LzmaConstants.NumAlignBits, LzmaConstants.AlignMask);
    }

    private void EncodeDistance(LzmaRangeEncoder rc, uint distance, uint len)
    {
        var posSlot = GetPosSlot(distance);
        rc.EncodeTree(_probs, PosSlot + (int)(GetLenToPosState(len) << LzmaConstants.NumPosSlotBits), LzmaConstants.NumPosSlotBits, posSlot);
        if (posSlot >= LzmaConstants.StartPosModelIndex)
        {
            var footerBits = (int)((posSlot >> 1) - 1);
            var baseValue = (2 | (posSlot & 1)) << footerBits;
            var posReduced = distance - baseValue;
            if (posSlot < LzmaConstants.EndPosModelIndex)
            {
                rc.EncodeReverseTree(_probs, SpecPos + (int)baseValue - (int)posSlot - 1, footerBits, posReduced);
            }
            else
            {
                rc.EncodeDirectBits(posReduced >> LzmaConstants.NumAlignBits, footerBits - LzmaConstants.NumAlignBits);
                rc.EncodeReverseTree(_probs, Align, LzmaConstants.NumAlignBits, posReduced & LzmaConstants.AlignMask);
            }
        }
    }

    private void EncodeLength(LzmaRangeEncoder rc, int coder, uint symbol, uint posState)
    {
        if (symbol < LzmaConstants.LenNumLowSymbols)
        {
            rc.EncodeBit(_probs, coder + LenChoice, 0);
            rc.EncodeTree(_probs, coder + LenLow + (int)(posState << LzmaConstants.LenNumLowBits), LzmaConstants.LenNumLowBits, symbol);
        }
        else
        {
            rc.EncodeBit(_probs, coder + LenChoice, 1);
            if (symbol < LzmaConstants.LenNumLowSymbols + LzmaConstants.LenNumMidSymbols)
            {
                rc.EncodeBit(_probs, coder + LenChoice2, 0);
                rc.EncodeTree(_probs, coder + LenMid + (int)(posState << LzmaConstants.LenNumMidBits), LzmaConstants.LenNumMidBits, symbol - LzmaConstants.LenNumLowSymbols);
            }
            else
            {
                rc.EncodeBit(_probs, coder + LenChoice2, 1);
                rc.EncodeTree(_probs, coder + LenHigh, LzmaConstants.LenNumHighBits, symbol - LzmaConstants.LenNumLowSymbols - LzmaConstants.LenNumMidSymbols);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int LiteralProbs(uint position, uint previousByte) => Literal + (0x300 * (int)(((position & _lpMask) << _lc) + (previousByte >> (8 - _lc))));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetLenToPosState(uint len) => len < LzmaConstants.NumLenToPosStates + 1 ? len - 2 : LzmaConstants.NumLenToPosStates - 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetPosSlot(uint distance)
    {
        if (distance < 4)
            return distance;

        var n = 31 - BitOperations.LeadingZeroCount(distance);
        return (uint)(2 * n) + ((distance >> (n - 1)) & 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetPrice(uint prob, uint bit) => GetProbPrice(prob ^ ((0 - bit) & (BitModelTotal - 1)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetPrice0(uint prob) => GetProbPrice(prob);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetPrice1(uint prob) => GetProbPrice(prob ^ (BitModelTotal - 1));

    // The probabilities are smaller than BitModelTotal, so the index is always within the table
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetProbPrice(uint prob) => unsafe(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(ProbPrices), (nint)(prob >> NumMoveReducingBits)));

    /// <summary>Gets a probability without a bounds check: the index only depends on the state, the position and a symbol, which are within their ranges.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint Prob(int index)
    {
        Debug.Assert((uint)index < (uint)_probs.Length);
        return unsafe(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_probs), (nint)(uint)index));
    }

    private uint GetLiteralPrice(int probs, uint symbol)
    {
        uint price = 0;
        symbol |= 0x100;
        do
        {
            price += GetPrice(Prob(probs + (int)(symbol >> 8)), (symbol >> 7) & 1);
            symbol <<= 1;
        }
        while (symbol < 0x10000);

        return price;
    }

    private uint GetMatchedLiteralPrice(int probs, uint symbol, uint matchByte)
    {
        uint price = 0;
        uint offs = 0x100;
        symbol |= 0x100;
        do
        {
            matchByte <<= 1;
            price += GetPrice(Prob(probs + (int)(offs + (matchByte & offs) + (symbol >> 8))), (symbol >> 7) & 1);
            symbol <<= 1;
            offs &= ~(matchByte ^ symbol);
        }
        while (symbol < 0x10000);

        return price;
    }

    private uint GetTreePrice(int probs, int numBits, uint symbol)
    {
        uint price = 0;
        symbol |= 1u << numBits;
        while (symbol != 1)
        {
            price += GetPrice(Prob(probs + (int)(symbol >> 1)), symbol & 1);
            symbol >>= 1;
        }

        return price;
    }

    private uint GetReverseTreePrice(int probs, int numBits, uint symbol)
    {
        uint price = 0;
        uint m = 1;
        for (var i = numBits; i != 0; i--)
        {
            var bit = symbol & 1;
            symbol >>= 1;
            price += GetPrice(Prob(probs + (int)m), bit);
            m = (m << 1) | bit;
        }

        return price;
    }

    /// <summary>Computes the prices of the lengths for all the position states (LenPriceEnc_UpdateTables).</summary>
    private void UpdateLenPrices(int coder, uint[] prices)
    {
        const int NumLowAndMidSymbols = LzmaConstants.LenNumLowSymbols + LzmaConstants.LenNumMidSymbols;
        var numSymbols = (int)_lenTableSize;
        var a0 = GetPrice0(Prob(coder + LenChoice));
        var a1 = GetPrice1(Prob(coder + LenChoice));
        var b0 = a1 + GetPrice0(Prob(coder + LenChoice2));
        var b1 = a1 + GetPrice1(Prob(coder + LenChoice2));
        for (var posState = 0; posState <= _pbMask; posState++)
        {
            var offset = posState * NumLenPrices;
            for (var i = 0; i < LzmaConstants.LenNumLowSymbols && i < numSymbols; i++)
            {
                prices[offset + i] = a0 + GetTreePrice(coder + LenLow + (posState << LzmaConstants.LenNumLowBits), LzmaConstants.LenNumLowBits, (uint)i);
            }

            for (var i = LzmaConstants.LenNumLowSymbols; i < NumLowAndMidSymbols && i < numSymbols; i++)
            {
                prices[offset + i] = b0 + GetTreePrice(coder + LenMid + (posState << LzmaConstants.LenNumMidBits), LzmaConstants.LenNumMidBits, (uint)(i - LzmaConstants.LenNumLowSymbols));
            }
        }

        if (numSymbols <= NumLowAndMidSymbols)
            return;

        // The position states share the probabilities of the long lengths
        for (var i = NumLowAndMidSymbols; i < numSymbols; i++)
        {
            prices[i] = b1 + GetTreePrice(coder + LenHigh, LzmaConstants.LenNumHighBits, (uint)(i - NumLowAndMidSymbols));
        }

        for (var posState = 1; posState <= _pbMask; posState++)
        {
            prices.AsSpan(NumLowAndMidSymbols, numSymbols - NumLowAndMidSymbols).CopyTo(prices.AsSpan((posState * NumLenPrices) + NumLowAndMidSymbols));
        }
    }

    private void FillAlignPrices()
    {
        for (uint i = 0; i < LzmaConstants.AlignTableSize; i++)
        {
            _alignPrices[i] = GetReverseTreePrice(Align, LzmaConstants.NumAlignBits, i);
        }
    }

    private void FillDistancesPrices()
    {
        Span<uint> tempPrices = stackalloc uint[LzmaConstants.NumFullDistances];
        for (uint i = LzmaConstants.StartPosModelIndex; i < LzmaConstants.NumFullDistances; i++)
        {
            var posSlot = GetPosSlot(i);
            var footerBits = (int)((posSlot >> 1) - 1);
            var baseValue = (2 | (posSlot & 1)) << footerBits;
            tempPrices[(int)i] = GetReverseTreePrice(SpecPos + (int)baseValue - (int)posSlot - 1, footerBits, i - baseValue);
        }

        for (var lenToPosState = 0; lenToPosState < LzmaConstants.NumLenToPosStates; lenToPosState++)
        {
            var encoder = PosSlot + (lenToPosState << LzmaConstants.NumPosSlotBits);
            var slotPrices = lenToPosState * DistTableSizeMax;
            for (uint posSlot = 0; posSlot < _distTableSize; posSlot++)
            {
                _posSlotPrices[slotPrices + (int)posSlot] = GetTreePrice(encoder, LzmaConstants.NumPosSlotBits, posSlot);
            }

            for (uint posSlot = LzmaConstants.EndPosModelIndex; posSlot < _distTableSize; posSlot++)
            {
                _posSlotPrices[slotPrices + (int)posSlot] += ((posSlot >> 1) - 1 - LzmaConstants.NumAlignBits) << NumBitPriceShiftBits;
            }

            var distancesPrices = lenToPosState * LzmaConstants.NumFullDistances;
            uint i = 0;
            for (; i < LzmaConstants.StartPosModelIndex; i++)
            {
                _distancesPrices[distancesPrices + (int)i] = _posSlotPrices[slotPrices + (int)i];
            }

            for (; i < LzmaConstants.NumFullDistances; i++)
            {
                _distancesPrices[distancesPrices + (int)i] = _posSlotPrices[slotPrices + (int)GetPosSlot(i)] + tempPrices[(int)i];
            }
        }

        _matchPriceCount = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetRepLen1Price(uint state, uint posState) => GetPrice0(Prob(IsRepG0 + (int)state)) + GetPrice0(Prob(IsRep0Long + (int)((state << LzmaConstants.NumPosBitsMax) + posState)));

    private uint GetPureRepPrice(uint repIndex, uint state, uint posState)
    {
        uint price;
        if (repIndex == 0)
        {
            price = GetPrice0(Prob(IsRepG0 + (int)state));
            price += GetPrice1(Prob(IsRep0Long + (int)((state << LzmaConstants.NumPosBitsMax) + posState)));
        }
        else
        {
            price = GetPrice1(Prob(IsRepG0 + (int)state));
            if (repIndex == 1)
            {
                price += GetPrice0(Prob(IsRepG1 + (int)state));
            }
            else
            {
                price += GetPrice1(Prob(IsRepG1 + (int)state));
                price += GetPrice(Prob(IsRepG2 + (int)state), repIndex - 2);
            }
        }

        return price;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetMatchPrice(uint distance, uint posSlot, uint len, uint posState)
    {
        var price = _lenPrices[((int)posState * NumLenPrices) + (int)len - LzmaConstants.MatchLenMin];
        var lenToPosState = GetLenToPosState(len);
        if (distance < LzmaConstants.NumFullDistances)
        {
            price += _distancesPrices[((int)lenToPosState * LzmaConstants.NumFullDistances) + (int)distance];
        }
        else
        {
            price += _alignPrices[distance & LzmaConstants.AlignMask] + _posSlotPrices[((int)lenToPosState * DistTableSizeMax) + (int)posSlot];
        }

        return price;
    }

    private uint ReadMatchDistances(out uint numPairs)
    {
        var mf = _matchFinder!;
        uint lenRes = 0;
        _numAvail = (uint)mf.Available;
        numPairs = (uint)mf.GetMatches(_matches);
        if (numPairs > 0)
        {
            lenRes = _matches[numPairs - 2];
            if (lenRes == _numFastBytes)
            {
                var buffer = mf.Buffer;
                var pby = mf.BufferPosition - 1;
                var distance = _matches[numPairs - 1] + 1;
                var numAvail = Math.Min(_numAvail, LzmaConstants.MatchLenMax);
                var pby2 = pby - (int)distance;
                lenRes = LzmaMatchFinder.GetCommonLength(ref buffer[pby2], ref buffer[pby], lenRes, numAvail);
            }
        }

        _additionalOffset++;
        return lenRes;
    }

    private void MovePos(uint count)
    {
        if (count != 0)
        {
            _additionalOffset += count;
            _matchFinder!.Skip(count);
        }
    }

    private static bool ChangePair(uint smallDistance, uint bigDistance) => (bigDistance >> 7) > smallDistance;

    private uint GetOptimumFast(out uint backRes)
    {
        uint mainLen;
        uint numPairs;
        if (_additionalOffset == 0)
        {
            mainLen = ReadMatchDistances(out numPairs);
        }
        else
        {
            mainLen = _longestMatchLength;
            numPairs = _numPairs;
        }

        var numAvail = _numAvail;
        backRes = NotALiteral;
        if (numAvail < 2)
            return 1;

        numAvail = Math.Min(numAvail, LzmaConstants.MatchLenMax);
        var mf = _matchFinder!;
        var buffer = mf.Buffer;
        var data = mf.BufferPosition - 1;

        uint repLen = 0;
        uint repIndex = 0;
        for (uint i = 0; i < LzmaConstants.NumReps; i++)
        {
            var data2 = data - (int)_reps[i] - 1;
            if (!StartsWithSameTwoBytes(buffer, data, data2))
                continue;

            uint len = 2;
            len = LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], len, numAvail);

            if (len >= _numFastBytes)
            {
                backRes = i;
                MovePos(len - 1);
                return len;
            }

            if (len > repLen)
            {
                repIndex = i;
                repLen = len;
            }
        }

        var matches = _matches;
        if (mainLen >= _numFastBytes)
        {
            backRes = matches[numPairs - 1] + LzmaConstants.NumReps;
            MovePos(mainLen - 1);
            return mainLen;
        }

        uint mainDist = 0;
        if (mainLen >= 2)
        {
            mainDist = matches[numPairs - 1];
            while (numPairs > 2 && mainLen == matches[numPairs - 4] + 1)
            {
                if (!ChangePair(matches[numPairs - 3], mainDist))
                    break;

                numPairs -= 2;
                mainLen = matches[numPairs - 2];
                mainDist = matches[numPairs - 1];
            }

            if (mainLen == 2 && mainDist >= 0x80)
            {
                mainLen = 1;
            }
        }

        if (repLen >= 2 && (repLen + 1 >= mainLen || (repLen + 2 >= mainLen && mainDist >= (1 << 9)) || (repLen + 3 >= mainLen && mainDist >= (1 << 15))))
        {
            backRes = repIndex;
            MovePos(repLen - 1);
            return repLen;
        }

        if (mainLen < 2 || numAvail <= 2)
            return 1;

        _longestMatchLength = ReadMatchDistances(out _numPairs);
        if (_longestMatchLength >= 2)
        {
            var newDistance = matches[_numPairs - 1];
            if ((_longestMatchLength >= mainLen && newDistance < mainDist) ||
                (_longestMatchLength == mainLen + 1 && !ChangePair(mainDist, newDistance)) ||
                _longestMatchLength > mainLen + 1 ||
                (_longestMatchLength + 1 >= mainLen && mainLen >= 3 && ChangePair(newDistance, mainDist)))
            {
                return 1;
            }
        }

        data = mf.BufferPosition - 1;
        for (uint i = 0; i < LzmaConstants.NumReps; i++)
        {
            var data2 = data - (int)_reps[i] - 1;
            if (!StartsWithSameTwoBytes(buffer, data, data2))
                continue;

            var limit = mainLen - 1;
            uint len = 2;
            len = LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], len, limit);

            if (len >= limit)
                return 1;
        }

        backRes = mainDist + LzmaConstants.NumReps;
        MovePos(mainLen - 2);
        return mainLen;
    }

    /// <summary>
    /// Rewrites the path that ends at <paramref name="cur"/> at the end of the used part of <see cref="_opt"/>, in the order of
    /// the encoding, and returns its first step.
    /// </summary>
    private uint Backward(ref Optimal opt, out uint backRes, uint cur)
    {
        var write = cur + 1;
        _optimumEndIndex = write;
        while (true)
        {
            ref var current = ref At(ref opt, cur);
            var distance = current.Distance;
            var len = current.Length;
            uint extra = current.Extra;
            cur -= len;
            if (extra != 0)
            {
                // [a match or a rep,] a literal, then a rep0
                write--;
                At(ref opt, write).Length = len;
                cur -= extra;
                len = extra;
                if (extra == 1)
                {
                    At(ref opt, write).Distance = distance;
                    distance = NotALiteral;
                }
                else
                {
                    At(ref opt, write).Distance = 0;
                    len--;
                    write--;
                    At(ref opt, write).Distance = NotALiteral;
                    At(ref opt, write).Length = 1;
                }
            }

            if (cur == 0)
            {
                backRes = distance;
                _optimumCurrentIndex = write;
                return len;
            }

            write--;
            At(ref opt, write).Distance = distance;
            At(ref opt, write).Length = len;
        }
    }

    /// <summary>Gets an item of <see cref="_opt"/> without a bounds check: the parser never looks further than NumOpts - 1 positions.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref Optimal At(ref Optimal opt, uint index)
    {
        Debug.Assert(index < NumOpts);
        return ref unsafe(Unsafe.Add(ref opt, (nint)index));
    }

    private uint GetOptimum(uint position, out uint backRes)
    {
        ref var opt = ref _opt[0];
        if (_optimumEndIndex != _optimumCurrentIndex)
        {
            ref var current = ref At(ref opt, _optimumCurrentIndex);
            _optimumCurrentIndex++;
            backRes = current.Distance;
            return current.Length;
        }

        _optimumCurrentIndex = _optimumEndIndex = 0;

        uint mainLen;
        uint numPairs;
        if (_additionalOffset == 0)
        {
            mainLen = ReadMatchDistances(out numPairs);
        }
        else
        {
            mainLen = _longestMatchLength;
            numPairs = _numPairs;
        }

        var numAvail = _numAvail;
        if (numAvail < 2)
        {
            backRes = NotALiteral;
            return 1;
        }

        numAvail = Math.Min(numAvail, LzmaConstants.MatchLenMax);

        var mf = _matchFinder!;
        var buffer = mf.Buffer;
        var data = mf.BufferPosition - 1;
        var numFastBytes = (uint)_numFastBytes;
        RepArray reps = default;
        RepArray repLens = default;
        var repMaxIndex = 0;
        for (var i = 0; i < LzmaConstants.NumReps; i++)
        {
            reps[i] = _reps[i];
            var data2 = data - (int)reps[i] - 1;
            if (!StartsWithSameTwoBytes(buffer, data, data2))
                continue;

            repLens[i] = LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], 2, numAvail);
            if (repLens[i] > repLens[repMaxIndex])
            {
                repMaxIndex = i;
            }
        }

        if (repLens[repMaxIndex] >= numFastBytes)
        {
            backRes = (uint)repMaxIndex;
            var lenRes = repLens[repMaxIndex];
            MovePos(lenRes - 1);
            return lenRes;
        }

        var matches = _matches;
        if (mainLen >= numFastBytes)
        {
            backRes = matches[numPairs - 1] + LzmaConstants.NumReps;
            MovePos(mainLen - 1);
            return mainLen;
        }

        uint curByte = buffer[data];
        uint matchByte = buffer[data - (int)reps[0] - 1];

        // The last position of the parser that has a price: the prices of the positions after it are infinite
        var last = Math.Max(repLens[repMaxIndex], mainLen);
        if (last < 2 && curByte != matchByte)
        {
            backRes = NotALiteral;
            return 1;
        }

        var posState = position & _pbMask;
        var matchProb = Prob(IsMatch + (int)((_state << LzmaConstants.NumPosBitsMax) + posState));
        var matchPrice = GetPrice1(matchProb);
        var repMatchPrice = matchPrice + GetPrice1(Prob(IsRep + (int)_state));
        ref var opt1 = ref At(ref opt, 1);
        {
            var probs = LiteralProbs(position, buffer[data - 1]);
            opt1.Price = GetPrice0(matchProb) + (_state >= 7 ? GetMatchedLiteralPrice(probs, curByte, matchByte) : GetLiteralPrice(probs, curByte));
            opt1.MakeAsLiteral();
        }

        if (matchByte == curByte && repLens[0] == 0)
        {
            var shortRepPrice = repMatchPrice + GetRepLen1Price(_state, posState);
            if (shortRepPrice < opt1.Price)
            {
                opt1.Price = shortRepPrice;
                opt1.MakeAsShortRep();
            }

            if (last < 2)
            {
                backRes = opt1.Distance;
                opt1.Price = InfinityPrice;
                return 1;
            }
        }

        opt1.Length = 1;
        opt.State = (ushort)_state;
        opt.Reps = reps;

        for (var i = 0; i < LzmaConstants.NumReps; i++)
        {
            var repLen = repLens[i];
            if (repLen < 2)
                continue;

            var price = repMatchPrice + GetPureRepPrice((uint)i, _state, posState);
            do
            {
                At(ref opt, repLen).Update(price + GetLenPrice(_repLenPrices, posState, repLen), repLen, (uint)i, 0);
            }
            while (--repLen >= 2);
        }

        if (repLens[0] + 1 <= mainLen)
        {
            var normalMatchPrice = matchPrice + GetPrice0(Prob(IsRep + (int)_state));
            var len = Math.Max(repLens[0] + 1, 2);
            uint offs = 0;
            while (len > matches[offs])
            {
                offs += 2;
            }

            for (; ; len++)
            {
                var distance = matches[offs + 1];
                At(ref opt, len).Update(normalMatchPrice + GetMatchPrice(distance, GetPosSlot(distance), len, posState), len, distance + LzmaConstants.NumReps, 0);
                if (len == matches[offs])
                {
                    offs += 2;
                    if (offs == numPairs)
                        break;
                }
            }
        }

        uint cur = 0;
        while (++cur != last)
        {
            if (cur >= NumOpts - 64)
            {
                // The table is almost full: end at the cheapest position
                var best = cur;
                var bestPrice = At(ref opt, cur).Price;
                for (var i = cur + 1; i <= last; i++)
                {
                    var price = At(ref opt, i).Price;
                    if (bestPrice >= price)
                    {
                        bestPrice = price;
                        best = i;
                    }
                }

                MovePos(best - cur);
                cur = best;
                break;
            }

            var newLen = ReadMatchDistances(out numPairs);
            if (newLen >= numFastBytes)
            {
                _numPairs = numPairs;
                _longestMatchLength = newLen;
                break;
            }

            position++;
            ref var curOpt = ref At(ref opt, cur);
            var prev = cur - curOpt.Length;
            uint state;
            if (curOpt.Length == 1)
            {
                ref var prevOpt = ref At(ref opt, prev);
                state = prevOpt.State;
                state = curOpt.Distance == 0 ? ShortRepNextStates[state] : LiteralNextStates[state];
                reps = prevOpt.Reps;
            }
            else
            {
                var distance = curOpt.Distance;
                uint extra = curOpt.Extra;
                if (extra != 0)
                {
                    prev -= extra;
                    state = StateRepAfterLiteral;
                }
                else
                {
                    state = At(ref opt, prev).State;
                    state = distance < LzmaConstants.NumReps ? RepNextStates[state] : MatchNextStates[state];
                }

                ref var prevOpt = ref At(ref opt, prev);
                if (distance < LzmaConstants.NumReps)
                {
                    reps = prevOpt.Reps;
                    if (distance != 0)
                    {
                        var rep = reps[(int)distance];
                        for (var i = (int)distance; i > 0; i--)
                        {
                            reps[i] = reps[i - 1];
                        }

                        reps[0] = rep;
                    }
                }
                else
                {
                    reps[0] = distance - LzmaConstants.NumReps;
                    reps[1] = prevOpt.Reps[0];
                    reps[2] = prevOpt.Reps[1];
                    reps[3] = prevOpt.Reps[2];
                }
            }

            curOpt.State = (ushort)state;
            curOpt.Reps = reps;

            data = mf.BufferPosition - 1;
            curByte = buffer[data];
            matchByte = buffer[data - (int)reps[0] - 1];
            posState = position & _pbMask;

            var curPrice = curOpt.Price;
            matchProb = Prob(IsMatch + (int)((state << LzmaConstants.NumPosBitsMax) + posState));
            matchPrice = curPrice + GetPrice1(matchProb);
            var literalPrice = curPrice + GetPrice0(matchProb);

            // The prices are compared in this order: literal, short rep, literal + rep0, reps, matches
            ref var nextOpt = ref At(ref opt, cur + 1);
            var nextIsLiteral = false;
            if ((nextOpt.Price < InfinityPrice && matchByte == curByte) || literalPrice > nextOpt.Price)
            {
                literalPrice = 0;
            }
            else
            {
                var probs = LiteralProbs(position, buffer[data - 1]);
                literalPrice += state >= 7 ? GetMatchedLiteralPrice(probs, curByte, matchByte) : GetLiteralPrice(probs, curByte);
                if (literalPrice < nextOpt.Price)
                {
                    nextOpt.Price = literalPrice;
                    nextOpt.Length = 1;
                    nextOpt.MakeAsLiteral();
                    nextIsLiteral = true;
                }
            }

            repMatchPrice = matchPrice + GetPrice1(Prob(IsRep + (int)state));
            var numAvailFull = Math.Min(_numAvail, NumOpts - 1 - cur);

            if (state < 7 && matchByte == curByte && repMatchPrice < nextOpt.Price && (nextOpt.Length < 2 || nextOpt.Distance != 0))
            {
                var shortRepPrice = repMatchPrice + GetRepLen1Price(state, posState);
                if (shortRepPrice < nextOpt.Price)
                {
                    nextOpt.Price = shortRepPrice;
                    nextOpt.Length = 1;
                    nextOpt.MakeAsShortRep();
                    nextIsLiteral = false;
                }
            }

            if (numAvailFull < 2)
                continue;

            numAvail = Math.Min(numAvailFull, numFastBytes);

            if (!nextIsLiteral && literalPrice != 0 && matchByte != curByte && numAvailFull > 2)
            {
                // Try a literal then a rep0
                var data2 = data - (int)reps[0] - 1;
                if (buffer[data + 1] == buffer[data2 + 1] && buffer[data + 2] == buffer[data2 + 2])
                {
                    var len = LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], 3, Math.Min(numFastBytes + 1, numAvailFull));
                    uint state2 = LiteralNextStates[state];
                    var posState2 = (position + 1) & _pbMask;
                    var offset = cur + len;
                    last = Math.Max(last, offset);
                    len--;
                    At(ref opt, offset).Update(literalPrice + GetRep0Price(state2, posState2) + GetLenPrice(_repLenPrices, posState2, len), len, 0, 1);
                }
            }

            uint startLen = 2;
            for (var repIndex = 0; repIndex < LzmaConstants.NumReps; repIndex++)
            {
                var data2 = data - (int)reps[repIndex] - 1;
                if (!StartsWithSameTwoBytes(buffer, data, data2))
                    continue;

                var len = LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], 2, numAvail);
                last = Math.Max(last, cur + len);
                var price = repMatchPrice + GetPureRepPrice((uint)repIndex, state, posState);
                var lenTest = len;
                do
                {
                    At(ref opt, cur + lenTest).Update(price + GetLenPrice(_repLenPrices, posState, lenTest), lenTest, (uint)repIndex, 0);
                }
                while (--lenTest >= 2);

                if (repIndex == 0)
                {
                    startLen = len + 1;
                }

                // Try a rep, a literal, then a rep0
                var len2 = GetLengthAfterLiteral(buffer, data, data2, len, numFastBytes, numAvailFull);
                if (len2 != 0)
                {
                    price += GetLenPrice(_repLenPrices, posState, len);
                    last = Math.Max(last, UpdateLiteralRep0(ref opt, cur, price, position, buffer, data, data2, len, len2, RepNextStates[state], StateLiteralAfterRep, (uint)repIndex));
                }
            }

            if (newLen > numAvail)
            {
                newLen = numAvail;
                for (numPairs = 0; newLen > matches[numPairs]; numPairs += 2)
                {
                }

                matches[numPairs] = newLen;
                numPairs += 2;
            }

            if (newLen >= startLen)
            {
                var normalMatchPrice = matchPrice + GetPrice0(Prob(IsRep + (int)state));
                last = Math.Max(last, cur + newLen);
                uint offs = 0;
                while (startLen > matches[offs])
                {
                    offs += 2;
                }

                var distance = matches[offs + 1];
                var posSlot = GetPosSlot(distance);
                for (var len = startLen; ; len++)
                {
                    var price = normalMatchPrice + GetMatchPrice(distance, posSlot, len, posState);
                    At(ref opt, cur + len).Update(price, len, distance + LzmaConstants.NumReps, 0);
                    if (len == matches[offs])
                    {
                        // Try a match, a literal, then a rep0
                        var data2 = data - (int)distance - 1;
                        var len2 = GetLengthAfterLiteral(buffer, data, data2, len, numFastBytes, numAvailFull);
                        if (len2 != 0)
                        {
                            last = Math.Max(last, UpdateLiteralRep0(ref opt, cur, price, position, buffer, data, data2, len, len2, MatchNextStates[state], StateLiteralAfterMatch, distance + LzmaConstants.NumReps));
                        }

                        offs += 2;
                        if (offs == numPairs)
                            break;

                        distance = matches[offs + 1];
                        posSlot = GetPosSlot(distance);
                    }
                }
            }
        }

        do
        {
            At(ref opt, last).Price = InfinityPrice;
        }
        while (--last != 0);

        return Backward(ref opt, out backRes, cur);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool StartsWithSameTwoBytes(byte[] buffer, int data, int data2)
    {
        // The second bytes are in the buffer too: it has unused bytes after the input
        return unsafe(Unsafe.ReadUnaligned<ushort>(ref buffer[data]) == Unsafe.ReadUnaligned<ushort>(ref buffer[data2]));
    }

    /// <summary>
    /// Returns the length of the match that continues after the byte that ends a match of <paramref name="len"/> bytes, or 0
    /// when it is shorter than 2 bytes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetLengthAfterLiteral(byte[] buffer, int data, int data2, uint len, uint numFastBytes, uint numAvailFull)
    {
        var start = len + 1;
        var limit = Math.Min(start + numFastBytes, numAvailFull);
        if (start + 2 > limit || buffer[data + (int)start] != buffer[data2 + (int)start] || buffer[data + (int)start + 1] != buffer[data2 + (int)start + 1])
            return 0;

        return LzmaMatchFinder.GetCommonLength(ref buffer[data2], ref buffer[data], start + 2, limit) - start;
    }

    /// <summary>Updates the price of the position after a match or a rep of <paramref name="len"/> bytes, a literal, and a rep0 of <paramref name="len2"/> bytes.</summary>
    /// <returns>The position.</returns>
    private uint UpdateLiteralRep0(ref Optimal opt, uint cur, uint price, uint position, byte[] buffer, int data, int data2, uint len, uint len2, uint state2, uint stateAfterLiteral, uint distance)
    {
        var posState2 = (position + len) & _pbMask;
        price += GetPrice0(Prob(IsMatch + (int)((state2 << LzmaConstants.NumPosBitsMax) + posState2)));
        price += GetMatchedLiteralPrice(LiteralProbs(position + len, buffer[data + (int)len - 1]), buffer[data + (int)len], buffer[data2 + (int)len]);
        posState2 = (posState2 + 1) & _pbMask;
        price += GetRep0Price(stateAfterLiteral, posState2) + GetLenPrice(_repLenPrices, posState2, len2);
        var offset = cur + len + 1 + len2;
        At(ref opt, offset).Update(price, len2, distance, (ushort)(len + 1));
        return offset;
    }

    /// <summary>Gets the price of a rep0 that is not a short rep, without its length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetRep0Price(uint state, uint posState)
    {
        var index = (int)((state << LzmaConstants.NumPosBitsMax) + posState);
        return GetPrice1(Prob(IsMatch + index)) + GetPrice1(Prob(IsRep + (int)state)) + GetPrice0(Prob(IsRepG0 + (int)state)) + GetPrice1(Prob(IsRep0Long + index));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetLenPrice(uint[] prices, uint posState, uint len) => prices[((int)posState * NumLenPrices) + (int)len - LzmaConstants.MatchLenMin];

    private static uint[] CreateProbPrices()
    {
        var prices = new uint[BitModelTotal >> NumMoveReducingBits];
        for (var i = (1u << NumMoveReducingBits) / 2; i < BitModelTotal; i += 1u << NumMoveReducingBits)
        {
            const int CyclesBits = NumBitPriceShiftBits;
            var w = i;
            uint bitCount = 0;
            for (var j = 0; j < CyclesBits; j++)
            {
                w *= w;
                bitCount <<= 1;
                while (w >= 1u << 16)
                {
                    w >>= 1;
                    bitCount++;
                }
            }

            prices[i >> NumMoveReducingBits] = (11u << CyclesBits) - 15 - bitCount;
        }

        return prices;
    }

    public void Dispose()
    {
        _matchFinderThread?.Dispose();
        _matchFinderThread = null;
        _matchFinder?.Dispose();
        _matchFinder = null;
        _unusedMatchFinder?.Dispose();
        _unusedMatchFinder = null;
    }

    [InlineArray(LzmaConstants.NumReps)]
    private struct RepArray
    {
        private uint _element;
    }

    /// <summary>A position of the optimal parser: the cheapest way to reach it, and the state of the encoder there.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Optimal
    {
        /// <summary>The price to reach the position, or <see cref="InfinityPrice"/> when nothing reaches it yet.</summary>
        public uint Price;
        public ushort State;

        /// <summary>
        /// 0 for a single symbol; 1 for a literal followed by a rep0 of <see cref="Length"/> bytes; otherwise, 1 + the length of
        /// the match that comes before the literal and the rep0.
        /// </summary>
        public ushort Extra;

        /// <summary>The length of the last symbol.</summary>
        public uint Length;

        /// <summary>The index of the rep, the distance + <see cref="LzmaConstants.NumReps"/>, or <see cref="NotALiteral"/>.</summary>
        public uint Distance;
        public RepArray Reps;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(uint price, uint length, uint distance, ushort extra)
        {
            if (price < Price)
            {
                Price = price;
                Length = length;
                Distance = distance;
                Extra = extra;
            }
        }

        public void MakeAsLiteral()
        {
            Distance = NotALiteral;
            Extra = 0;
        }

        public void MakeAsShortRep()
        {
            Distance = 0;
            Extra = 0;
        }
    }
}
