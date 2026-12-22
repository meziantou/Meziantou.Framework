using System.Runtime.InteropServices;

namespace Meziantou.Framework.Hashing;

/// <summary>The memory and the parameters of a computation of Argon2.</summary>
internal sealed class Argon2Instance : IDisposable
{
    private const int SyncPoints = 4;

    private readonly Argon2Type _type;
    private readonly Argon2Version _version;
    private readonly int _lanes;
    private readonly int _passes;
    private readonly int _segmentLength;
    private readonly int _laneLength;
    private readonly int _blockCount;
    private readonly int _workerCount;

    // The blocks of the lanes, then the scratch blocks of each worker
    private readonly Argon2Memory _memory;

    public Argon2Instance(Argon2Type type, Argon2Version version, int lanes, int passes, int memorySizeInKiB, int maxDegreeOfParallelism)
    {
        _type = type;
        _version = version;
        _lanes = lanes;
        _passes = passes;

        // https://www.rfc-editor.org/rfc/rfc9106#section-3.2: m' = 4 * p * floor(m / 4p) blocks, q = m' / p columns per lane
        _segmentLength = memorySizeInKiB / (SyncPoints * lanes);
        _laneLength = _segmentLength * SyncPoints;
        _blockCount = _laneLength * lanes;

        // The browser has a single thread
        _workerCount = OperatingSystem.IsBrowser() ? 1 : Math.Min(maxDegreeOfParallelism, lanes);
        _memory = new Argon2Memory(_blockCount + ((long)_workerCount * Scratch.BlockCount));
    }

    /// <summary>Gets the number of blocks of a lane (q in RFC 9106).</summary>
    public int LaneLength => _laneLength;

    /// <summary>Gets the block B[lane][column].</summary>
    public Span<ulong> GetBlock(int lane, int column) => _memory.GetBlock((lane * _laneLength) + column);

    public void Dispose() => _memory.Dispose();

    /// <summary>
    /// Computes the passes, slice by slice (RFC 9106 section 3.2, steps 5 and 6). The segments of a slice are independent: they
    /// only read the other lanes in the slices that are complete.
    /// </summary>
    public void FillMemory(CancellationToken cancellationToken)
    {
        for (var pass = 0; pass < _passes; pass++)
        {
            for (var slice = 0; slice < SyncPoints; slice++)
            {
                if (_workerCount == 1 || OperatingSystem.IsBrowser())
                {
                    FillSegments(pass, slice, worker: 0, workerCount: 1, cancellationToken);
                }
                else
                {
                    FillSegmentsInParallel(pass, slice, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    // In its own method, so that the closure is only allocated when it is used
    private void FillSegmentsInParallel(int pass, int slice, CancellationToken cancellationToken)
    {
        // The token is not given to Parallel.For, which would not wait for the same reason: the workers return when it is
        // canceled, and Parallel.For always waits for them, so the memory is not used once it is released
        Parallel.For(0, _workerCount, new ParallelOptions { MaxDegreeOfParallelism = _workerCount }, worker => FillSegments(pass, slice, worker, _workerCount, cancellationToken));
    }

    /// <summary>Computes the segments of a worker: the lanes take the same time, so they are distributed evenly.</summary>
    private void FillSegments(int pass, int slice, int worker, int workerCount, CancellationToken cancellationToken)
    {
        for (var lane = worker; lane < _lanes; lane += workerCount)
        {
            FillSegment(pass, lane, slice, worker, cancellationToken);
        }
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.4: computes the blocks of a segment, with the scratch blocks of a worker
    private void FillSegment(int pass, int lane, int slice, int worker, CancellationToken cancellationToken)
    {
        var scratch = new Scratch(_memory, _blockCount + ((long)worker * Scratch.BlockCount));
        var dataIndependent = _type == Argon2Type.Argon2i || (_type == Argon2Type.Argon2id && pass == 0 && slice < SyncPoints / 2);
        if (dataIndependent)
        {
            // Section 3.4.1.1: Z = LE64(r) || LE64(l) || LE64(sl) || LE64(m') || LE64(t) || LE64(y), followed by the counter
            var input = scratch.Input;
            input.Clear();
            input[0] = (ulong)pass;
            input[1] = (ulong)lane;
            input[2] = (ulong)slice;
            input[3] = (ulong)_blockCount;
            input[4] = (ulong)_passes;
            input[5] = (ulong)_type;
        }

        // The first two blocks of each lane are computed from H_0
        var startingIndex = 0;
        if (pass == 0 && slice == 0)
        {
            startingIndex = 2;
            if (dataIndependent)
            {
                NextAddresses(scratch);
            }
        }

        var currentOffset = (lane * _laneLength) + (slice * _segmentLength) + startingIndex;
        var previousOffset = currentOffset % _laneLength == 0 ? currentOffset + _laneLength - 1 : currentOffset - 1;
        var withXor = _version != Argon2Version.Version10 && pass != 0;
        for (var index = startingIndex; index < _segmentLength; index++, currentOffset++, previousOffset++)
        {
            // A block takes less than a microsecond. FillMemory throws when the computation is canceled.
            if (index % 1024 == 0 && cancellationToken.IsCancellationRequested)
                return;

            if (currentOffset % _laneLength == 1)
            {
                previousOffset = currentOffset - 1;
            }

            // Section 3.4.1: J_1 is the low 32 bits of the pseudo-random value, J_2 the high 32 bits
            ulong pseudoRandom;
            if (dataIndependent)
            {
                if (index % Argon2Memory.WordsPerBlock == 0)
                {
                    NextAddresses(scratch);
                }

                pseudoRandom = scratch.Addresses[index % Argon2Memory.WordsPerBlock];
            }
            else
            {
                pseudoRandom = _memory.GetBlock(previousOffset)[0];
            }

            // Section 3.4.1.2: l = J_2 mod p, except in the first slice of the first pass where it is the current lane
            var referenceLane = pass == 0 && slice == 0 ? lane : (int)((pseudoRandom >> 32) % (ulong)_lanes);
            var referenceIndex = GetReferenceIndex(pass, slice, index, (uint)pseudoRandom, referenceLane == lane);
            Argon2Compression.FillBlock(
                _memory.GetBlock(previousOffset),
                _memory.GetBlock((referenceLane * _laneLength) + referenceIndex),
                _memory.GetBlock(currentOffset),
                withXor,
                scratch.R,
                scratch.Z);
        }
    }

    // Section 3.4.1.1: the next address block, G(ZERO, G(ZERO, Z)) with an incremented counter
    private static void NextAddresses(Scratch scratch)
    {
        scratch.Input[6]++;
        Argon2Compression.FillBlock(scratch.Zero, scratch.Input, scratch.Addresses, withXor: false, scratch.R, scratch.Z);
        Argon2Compression.FillBlock(scratch.Zero, scratch.Addresses, scratch.Addresses, withXor: false, scratch.R, scratch.Z);
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.4.2: maps J_1 to the index z of the reference block in its lane
    private int GetReferenceIndex(int pass, int slice, int index, uint j1, bool sameLane)
    {
        // The reference set W: the blocks of the lane that are computed (of the current pass, or of the last 3 slices of the
        // previous pass), except the previous block; the blocks of the current slice are only included for the current lane
        long referenceAreaSize;
        if (pass == 0)
        {
            if (slice == 0)
            {
                referenceAreaSize = index - 1;
            }
            else if (sameLane)
            {
                referenceAreaSize = ((long)slice * _segmentLength) + index - 1;
            }
            else
            {
                referenceAreaSize = ((long)slice * _segmentLength) + (index == 0 ? -1 : 0);
            }
        }
        else if (sameLane)
        {
            referenceAreaSize = _laneLength - _segmentLength + index - 1;
        }
        else
        {
            referenceAreaSize = _laneLength - _segmentLength + (index == 0 ? -1 : 0);
        }

        // x = J_1^2 / 2^32, y = (|W| * x) / 2^32, zz = |W| - 1 - y
        var size = (ulong)referenceAreaSize;
        var x = ((ulong)j1 * j1) >> 32;
        var relativePosition = size - 1 - ((size * x) >> 32);

        // The reference set starts after the current slice in the passes after the first one
        ulong startPosition = 0;
        if (pass != 0 && slice != SyncPoints - 1)
        {
            startPosition = (ulong)(slice + 1) * (ulong)_segmentLength;
        }

        return (int)((startPosition + relativePosition) % (ulong)_laneLength);
    }

    /// <summary>The scratch blocks of the compression function and of the generation of the addresses (Argon2i and Argon2id).</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct Scratch
    {
        public const int BlockCount = 5;

        public Scratch(Argon2Memory memory, long index)
        {
            R = memory.GetBlock(index);
            Z = memory.GetBlock(index + 1);
            Input = memory.GetBlock(index + 2);
            Addresses = memory.GetBlock(index + 3);
            Zero = memory.GetBlock(index + 4);
        }

        public Span<ulong> R { get; }

        public Span<ulong> Z { get; }

        public Span<ulong> Input { get; }

        public Span<ulong> Addresses { get; }

        /// <summary>Gets a block of zeros.</summary>
        public ReadOnlySpan<ulong> Zero { get; }
    }
}
