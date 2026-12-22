namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// What the entries of a KTX 2.0 collection share, kept until the collection is disposed: the inflated levels (every layer,
/// face and slice of a level is in one Zstandard or ZLIB stream), and for BasisLZ the codebooks and the block indices of
/// frames that the next P-frames refer to. Without it, decoding the N entries of a level inflates N times N images.
/// </summary>
/// <remarks>
/// <para>
/// The entries can be decoded concurrently: everything is read and written under a lock, and a decode gets copies in its own
/// allocation scope, so that disposing the collection never takes a buffer from a decode in progress. What is kept is
/// charged to a scope of the collection, with the limits of its configuration. What it refuses is not kept, and what is done
/// again beyond the first time is then charged to a <see cref="WorkBudget"/> of the collection.
/// </para>
/// <para>
/// The limits of a decode do not depend on what is kept: a decode charges the bytes, the pixels and the size of the level it
/// would have read, inflated and decoded alone.
/// </para>
/// </remarks>
internal sealed class Ktx2CollectionCache : IDisposable
{
    // How long a decode waits for the lock before it checks its cancellation token again
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMilliseconds(50);

    private readonly Lock _lock = new();
    private readonly Ktx2Texture _texture;
    private readonly PooledBuffer?[] _levels;
    private readonly bool[] _inflatedLevels;
    private readonly Dictionary<int, Etc1SIndices> _frames = [];
    private readonly bool[] _decodedFrames;
    private Etc1SCodebooks? _codebooks;
    private int _frameStride = 1;
    private int _lastFrame = -1;
    private bool _disposed;

    public Ktx2CollectionCache(Ktx2Texture texture, ImageConfiguration configuration)
    {
        _texture = texture;
        _levels = new PooledBuffer?[texture.Levels];
        _inflatedLevels = new bool[texture.Levels];
        _decodedFrames = texture.Animation is null ? [] : new bool[texture.Layers];
        Scope = AllocationScope.Create(configuration, "ImageCollection");
    }

    /// <summary>Gets the scope what is kept is charged to.</summary>
    public AllocationScope Scope { get; }

    /// <summary>Gets the budget of the work done more than once by the decodes of the collection.</summary>
    public WorkBudget Work { get; } = new();

    /// <summary>
    /// Gets or sets the size of the frames kept to decode the next P-frames from (set by the tests only). When they exceed it,
    /// one of two is released: the entries of an animation decoded in any order start from a frame that is close.
    /// </summary>
    public long MaxCheckpointBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Gets the number of inflations, for the tests.</summary>
    public int InflationCount { get; private set; }

    /// <summary>Gets the number of BasisLZ frames decoded only for the P-frames after them, for the tests.</summary>
    public int HiddenFrameCount { get; private set; }

    /// <summary>Gets an image of a supercompressed level.</summary>
    /// <returns>
    /// A buffer of the scope of the operation, and the offset of its first byte in the level: a copy of the image, or the
    /// whole level when the collection cannot keep it. With a copy, a charge for the rest of the level, that the caller
    /// disposes with the buffer: the operation has the same live bytes as when it holds the whole level.
    /// </returns>
    public (PooledBuffer Buffer, long Offset, AllocationCharge? RestOfLevel) GetImage(RandomAccessSource source, Ktx2Subresource subresource, ImageCodecContext context)
    {
        var level = subresource.MipLevel;
        var entry = _texture.LevelIndex[level];
        var length = Ktx2Format.ToBufferLength(_texture.GetImageLength(level), context.Limits);
        var offset = Ktx2Format.ToBufferLength(Ktx2Format.Multiply(_texture.GetImageIndex(subresource), length), context.Limits);
        Enter(context.CancellationToken);
        try
        {
            if (_levels[level] is { } kept)
            {
                // The operation is bounded as if it had inflated the level, with the copy of the compressed bytes this needs
                using (context.Scope.Charge(context.Scope.GetChargedSize(entry.UncompressedLength), AllocationKind.DecoderState))
                using (Ktx2LevelData.CopiesCompressedBytes(source, _texture) ? context.Scope.Charge(context.Scope.GetChargedSize(entry.Length), AllocationKind.DecoderState) : null)
                {
                    source.EnsureRange(entry.Offset, entry.Length);
                    source.ChargeRead(entry.Length);
                }

                return CopyImage(kept, entry, offset, length, context.Scope);
            }

            if (_inflatedLevels[level])
            {
                Work.Charge(entry.UncompressedLength);
            }

            try
            {
                InflationCount++;
                var inflated = Ktx2LevelData.Inflate(source, _texture, level, context, TryRentLevel);
                _inflatedLevels[level] = true;
                if (inflated.Scope != Scope)
                    return (inflated, Offset: 0, RestOfLevel: null);

                _levels[level] = inflated;
                return CopyImage(inflated, entry, offset, length, context.Scope);
            }
            catch (ImageException)
            {
                // A malformed level fails again for each of its entries; a canceled operation does not count
                _inflatedLevels[level] = true;
                throw;
            }
        }
        finally
        {
            _lock.Exit();
        }
    }

    /// <summary>Gets a copy, in the scope of the operation, of the BasisLZ codebooks, which every image of the texture uses.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The codebooks are returned to the caller, or disposed when the copy fails.")]
    public Etc1SCodebooks GetCodebooks(RandomAccessSource source, ImageCodecContext context)
    {
        Enter(context.CancellationToken);
        try
        {
            if (_codebooks is not null)
            {
                var (_, _, endpointsLength, selectorsLength, tablesLength) = _texture.BasisCodebooks;
                source.ChargeRead(endpointsLength + selectorsLength + tablesLength);
                return _codebooks.CopyTo(context.Scope);
            }

            Etc1SCodebooks? codebooks = null;
            try
            {
                codebooks = Etc1SCodebooks.Read(source, _texture, context);
                if (HasRoom(codebooks.GetChargedSize(Scope)))
                {
                    _codebooks = codebooks.CopyTo(Scope);
                }

                return codebooks;
            }
            catch
            {
                codebooks?.Dispose();
                throw;
            }
        }
        finally
        {
            _lock.Exit();
        }
    }

    /// <summary>Gets a copy, in the scope of the operation, of the indices of the last frame kept in a range of layers of an animation.</summary>
    /// <param name="first">The first layer of the range: the I-frame that the P-frames after it derive from.</param>
    /// <param name="end">The layer after the range: the frame to decode.</param>
    /// <param name="context">The operation context.</param>
    /// <returns>The layer and its frame, or <see langword="null"/> when none of them is kept.</returns>
    public (int Layer, Etc1SIndices Indices)? FindFrame(int first, int end, ImageCodecContext context)
    {
        Enter(context.CancellationToken);
        try
        {
            for (var layer = end - 1; layer >= first; layer--)
            {
                if (_frames.TryGetValue(layer, out var indices))
                    return (layer, indices.CopyTo(context.Scope));
            }

            return null;
        }
        finally
        {
            _lock.Exit();
        }
    }

    /// <summary>Charges a frame about to be decoded only for the P-frames after it, when it was decoded before.</summary>
    /// <exception cref="ImageResourceLimitException">The decodes of the collection repeat the same frames too many times.</exception>
    public void ChargeHiddenFrame(int layer, long pixels, CancellationToken cancellationToken)
    {
        Enter(cancellationToken);
        try
        {
            HiddenFrameCount++;
            if (_decodedFrames[layer])
            {
                Work.Charge(pixels);
            }
        }
        finally
        {
            _lock.Exit();
        }
    }

    /// <summary>Keeps a copy of a decoded frame: the last frame of an operation, or one of the frames kept at a regular interval.</summary>
    public void AddFrame(int layer, Etc1SIndices indices, bool isLast, CancellationToken cancellationToken)
    {
        Enter(cancellationToken);
        try
        {
            _decodedFrames[layer] = true;
            if (!isLast && layer % _frameStride != 0)
                return;

            if (isLast)
            {
                if (_lastFrame != layer && _lastFrame % _frameStride != 0 && _frames.Remove(_lastFrame, out var previous))
                {
                    previous.Dispose();
                }

                _lastFrame = layer;
            }

            if (_frames.ContainsKey(layer))
                return;

            // The frames have the same size
            var size = indices.GetChargedSize(Scope);
            while (_frames.Count > 0 && (!HasRoom(size) || (_frames.Count + 1) * size > MaxCheckpointBytes))
            {
                // An interval longer than the animation keeps no other frame than the first one and the last one: it stops growing
                if (_frameStride < _texture.Layers)
                {
                    _frameStride *= 2;
                }

                RemoveFrames(_frameStride < _texture.Layers ? _frameStride : int.MaxValue);
            }

            if (HasRoom(size))
            {
                _frames.Add(layer, indices.CopyTo(Scope));
            }
        }
        finally
        {
            _lock.Exit();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            for (var i = 0; i < _levels.Length; i++)
            {
                _levels[i]?.Dispose();
                _levels[i] = null;
            }

            RemoveFrames(int.MaxValue);
            _codebooks?.Dispose();
            _codebooks = null;
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The copy and the charge are returned to the caller, or the charge is disposed when the copy fails.")]
    private static (PooledBuffer Buffer, long Offset, AllocationCharge? RestOfLevel) CopyImage(PooledBuffer level, Ktx2Level entry, int offset, int length, AllocationScope scope)
    {
        var rest = scope.Charge(Math.Max(0, scope.GetChargedSize(entry.UncompressedLength) - scope.GetChargedSize(length)), AllocationKind.DecoderState);
        try
        {
            var copy = scope.Rent(length, AllocationKind.DecoderState, clear: false);
            level.Span.Slice(offset, length).CopyTo(copy.Span);
            return (copy, offset, rest);
        }
        catch
        {
            rest.Dispose();
            throw;
        }
    }

    private void Enter(CancellationToken cancellationToken)
    {
        while (!_lock.TryEnter(LockTimeout))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (_disposed)
        {
            _lock.Exit();
            throw new ObjectDisposedException(nameof(ImageCollection));
        }
    }

    private bool HasRoom(long size) => size <= Scope.Limit - Scope.LiveBytes;

    /// <summary>
    /// Rents the buffer of a level to keep, after having released smaller levels when they take its place: a level is only
    /// kept at the expense of levels that cost less to inflate again.
    /// </summary>
    /// <returns>The buffer, or <see langword="null"/> when the level cannot be kept.</returns>
    private PooledBuffer? TryRentLevel(int length)
    {
        var size = Scope.GetChargedSize(length);
        var available = Scope.Limit - Scope.LiveBytes;
        var smaller = _levels.Where(level => level is not null && level.Length < length).ToArray();
        if (size > available + smaller.Sum(level => (long)level!.Capacity))
            return null;

        // The levels are ordered from the largest one
        for (var i = _levels.Length - 1; i >= 0 && !HasRoom(size); i--)
        {
            if (_levels[i] is { } level && level.Length < length)
            {
                level.Dispose();
                _levels[i] = null;
            }
        }

        return Scope.Rent(length, AllocationKind.DecoderState, clear: false);
    }

    /// <summary>Releases the frames whose layer is not a multiple of a stride (every frame for the largest one).</summary>
    private void RemoveFrames(int stride)
    {
        foreach (var layer in _frames.Keys.Where(layer => stride == int.MaxValue || layer % stride != 0).ToArray())
        {
            if (_frames.Remove(layer, out var indices))
            {
                indices.Dispose();
            }
        }
    }
}
