namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The patches of a frame (ISO/IEC 18181-1, sections C.4.5 and K.3): rectangles of a reference frame that are blended
/// onto the frame at given positions, before its color transform. An encoder stores what repeats in an image, such as
/// the letters of a text, once in a reference frame.
/// </summary>
/// <remarks>
/// The reference decoder bounds the number of patches, not their size: a few bytes can describe a million patches that
/// each cover the whole frame. The total area of the patches is bounded by <see cref="MaxFrameCoverage"/> times the area of
/// the frame, plus <see cref="AreaAllowance"/> samples, so that blending them costs about as much as decoding the frame.
/// An encoder stores what repeats once, so the patches of an image rarely cover more than the frame.
/// </remarks>
internal sealed class JpegXlPatchDictionary : IDisposable
{
    internal const int MaxFrameCoverage = 16;
    internal const ulong AreaAllowance = 1UL << 20;

    internal const int ContextCount = 10;
    internal const int ContextReferenceCount = 0;
    internal const int ContextReferenceFrame = 1;
    internal const int ContextSize = 2;
    internal const int ContextReferencePosition = 3;
    internal const int ContextPosition = 4;
    internal const int ContextBlendMode = 5;
    internal const int ContextOffset = 6;
    internal const int ContextCount2 = 7;
    internal const int ContextAlphaChannel = 8;
    internal const int ContextClamp = 9;

    // A source is five values: the reference frame, the position in it and the size. A patch is three values: its source
    // and its position in the frame, followed by one packed blending per channel group
    private const int SourceFieldCount = 5;
    private const int PatchFieldCount = 3;

    private readonly AllocationScope _scope;
    private readonly int _blendingsPerPatch;
    private Av1PooledArray<int>? _sources;
    private Av1PooledArray<int>? _patches;
    private int _sourceCount;
    private int _patchCount;

    private JpegXlPatchDictionary(AllocationScope scope, int extraChannelCount)
    {
        _scope = scope;
        _blendingsPerPatch = extraChannelCount + 1;
    }

    /// <summary>Reads the patches of a frame, at the start of <c>LfGlobal</c>.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="width">The width of the frame, rounded up to a multiple of 8.</param>
    /// <param name="height">The height of the frame, rounded up to a multiple of 8.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="scope">The scope of the patches.</param>
    public static JpegXlPatchDictionary Read(JpegXlBitReader reader, int width, int height, int extraChannelCount, AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(scope);
        JpegXlPatchDictionary? owned = null;
        try
        {
            var result = owned = new JpegXlPatchDictionary(scope, extraChannelCount);
            result.ReadCore(reader, width, height, extraChannelCount);
            owned = null;
            return result;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    /// <summary>Blends the patches onto a frame, in the order in which they are stored.</summary>
    /// <param name="image">The header of the image.</param>
    /// <param name="frame">The samples of the frame, before its color transform.</param>
    /// <param name="references">The reference frames.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public void Apply(JpegXlImageHeader image, JpegXlImageBuffer frame, ReadOnlySpan<JpegXlImageBuffer?> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(frame);
        if (_patchCount == 0)
            return;

        var colorCount = frame.ColorChannelCount;
        EnsureSources(references, colorCount);
        var sources = _sources!.Span;
        var patches = _patches!.Span;
        var patchLength = PatchFieldCount + _blendingsPerPatch;
        using var scratch = Av1PooledArray<float>.Rent(_scope, (long)frame.ChannelCount * frame.Width, clear: false);
        // A codestream may declare up to 4096 extra channels: only small counts take the stack, larger ones are charged to the scope
        using var blendingsRental = _blendingsPerPatch <= JpegXlFormat.MaxStackChannels ? null : Av1PooledArray<JpegXlChannelBlending>.Rent(_scope, _blendingsPerPatch);
        Span<JpegXlChannelBlending> blendings = blendingsRental is null ? stackalloc JpegXlChannelBlending[_blendingsPerPatch] : blendingsRental.Span;
        var rowCount = 0;
        for (var i = 0; i < _patchCount; i++)
        {
            var patch = patches.Slice(i * patchLength, patchLength);
            var source = sources.Slice(patch[0] * SourceFieldCount, SourceFieldCount);
            var reference = references[source[0]]!;
            for (var j = 0; j < _blendingsPerPatch; j++)
            {
                var packed = patch[PatchFieldCount + j];
                blendings[j] = new JpegXlChannelBlending(packed & 0xFF, (packed >> 8) & 0xFFFF, (packed >> 24) != 0);
            }

            // The part of the patch that is on the frame: a patch may reach the padding of the frame
            var x = patch[1];
            var y = patch[2];
            var width = Math.Min(source[3], frame.Width - x);
            var height = Math.Min(source[4], frame.Height - y);
            if (width <= 0)
                continue;

            for (var row = 0; row < height; row++)
            {
                if ((rowCount++ & 255) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                JpegXlBlending.BlendRow(image, frame, x, y + row, reference, source[1], source[2] + row, width, colorCount, blendings, scratch.Span);
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the patches only add samples to the frame of an image without extra channels: the
    /// mean of the frame is then the one of its samples plus the one of its patches.
    /// </summary>
    public bool IsAdditive
    {
        get
        {
            if (_blendingsPerPatch != 1)
                return false;

            for (var i = 0; i < _patchCount; i++)
            {
                if (JpegXlBlending.GetModeWithoutAlpha(_patches!.Span[(i * (PatchFieldCount + 1)) + PatchFieldCount] & 0xFF) is not (JpegXlChannelBlending.ModeNone or JpegXlChannelBlending.ModeAdd))
                    return false;
            }

            return true;
        }
    }

    /// <summary>Adds the means of the patches (<see cref="IsAdditive"/>) to the LF image of a frame, whose samples are the means of its blocks of 8x8 samples.</summary>
    /// <param name="lfImage">The LF image, before its color transform.</param>
    /// <param name="width">The width of the frame.</param>
    /// <param name="height">The height of the frame.</param>
    /// <param name="references">The reference frames.</param>
    /// <param name="cancellationToken">The token checked between patches.</param>
    public void ApplyToLfImage(JpegXlImageBuffer lfImage, int width, int height, ReadOnlySpan<JpegXlImageBuffer?> references, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lfImage);
        if (_patchCount == 0)
            return;

        EnsureSources(references, lfImage.ColorChannelCount);
        for (var i = 0; i < _patchCount; i++)
        {
            if ((i & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            GetPatch(i, width, height, references, out var patch);
            if (patch.Mode == JpegXlChannelBlending.ModeNone)
                continue;

            for (var row = 0; row < patch.Height; row++)
            {
                var y = patch.Y + row;
                var blockHeight = Math.Min(8, height - (y & ~7));
                for (var c = 0; c < lfImage.ColorChannelCount; c++)
                {
                    var target = lfImage.GetRow(c, y >> 3);
                    var samples = patch.Reference.GetRow(c, patch.SourceY + row).Slice(patch.SourceX, patch.Width);
                    for (var start = 0; start < samples.Length;)
                    {
                        // The samples of a block; the last blocks are partly outside the frame
                        var x = patch.X + start;
                        var end = Math.Min(samples.Length, start + 8 - (x & 7));
                        var sum = 0f;
                        foreach (var sample in samples[start..end])
                        {
                            sum += sample;
                        }

                        target[x >> 3] += sum / (blockHeight * Math.Min(8, width - (x & ~7)));
                        start = end;
                    }
                }
            }
        }
    }

    /// <summary>Prepares the patches of an image without extra channels to be blended row by row.</summary>
    /// <param name="width">The width of the frame.</param>
    /// <param name="height">The height of the frame.</param>
    /// <param name="references">The reference frames, which must stay valid as long as the rows are used.</param>
    /// <returns>The rows, which the caller disposes before the patches.</returns>
    public RowPatches CreateRows(int width, int height, JpegXlImageBuffer?[] references)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (_blendingsPerPatch != 1)
            throw new InvalidOperationException("The patches blend extra channels.");

        EnsureSources(references, colorChannelCount: 3);
        return new RowPatches(this, width, height, references);
    }

    /// <summary>Checks that the patches copy samples that the color transform has not converted, from frames of the same channels.</summary>
    private void EnsureSources(ReadOnlySpan<JpegXlImageBuffer?> references, int colorChannelCount)
    {
        for (var i = 0; i < _sourceCount; i++)
        {
            var source = _sources!.Span.Slice(i * SourceFieldCount, SourceFieldCount);
            var reference = references[source[0]];
            if (reference is null || !reference.IsBeforeColorTransform || reference.ColorChannelCount != colorChannelCount)
                throw JpegXlFormat.Invalid("a patch copies from a reference frame that does not exist or that was kept after its color transform.");

            if ((long)source[1] + source[3] > reference.Width || (long)source[2] + source[4] > reference.Height)
                throw JpegXlFormat.Invalid("a patch copies from outside its reference frame.");
        }
    }

    /// <summary>Gets a patch of an image without extra channels, and the part of it that is on the frame: a patch may reach the padding of the frame.</summary>
    private void GetPatch(int index, int width, int height, ReadOnlySpan<JpegXlImageBuffer?> references, out Patch patch)
    {
        var fields = _patches!.Span.Slice(index * (PatchFieldCount + 1), PatchFieldCount + 1);
        var source = _sources!.Span.Slice(fields[0] * SourceFieldCount, SourceFieldCount);
        var packed = fields[PatchFieldCount];
        patch = new Patch(references[source[0]]!, source[1], source[2], fields[1], fields[2], Math.Max(0, Math.Min(source[3], width - fields[1])), Math.Max(0, Math.Min(source[4], height - fields[2])), JpegXlBlending.GetModeWithoutAlpha(packed & 0xFF), (packed >> 24) != 0);
    }

    public void Dispose()
    {
        _sources?.Dispose();
        _sources = null;
        _patches?.Dispose();
        _patches = null;
    }

    private void ReadCore(JpegXlBitReader reader, int width, int height, int extraChannelCount)
    {
        using var code = JpegXlEntropyCode.Read(reader, ContextCount, _scope);
        using var decoder = new JpegXlEntropyDecoder(code, _scope);
        decoder.Begin(reader);

        // A value may take no bit: the counts are bounded by the size of the frame
        var maxSourceCount = 1024 + ((long)width * height / 4);
        var maxPatchCount = maxSourceCount * 4;
        var sourceCount = decoder.Read(reader, ContextReferenceCount);
        if (sourceCount > maxSourceCount)
            throw JpegXlFormat.Invalid("a frame has too many patches.");

        // A patch is inside the frame, so its area is at most that of the frame: the total stays far from overflowing
        var areaLimit = (Math.Min((ulong)width * (ulong)height, 1UL << 40) * MaxFrameCoverage) + AreaAllowance;
        ulong totalArea = 0;

        var patchLength = PatchFieldCount + _blendingsPerPatch;
        Span<int> source = stackalloc int[SourceFieldCount];
        using var patchRental = patchLength <= JpegXlFormat.MaxStackChannels + PatchFieldCount ? null : Av1PooledArray<int>.Rent(_scope, patchLength, clear: false);
        Span<int> patch = patchRental is null ? stackalloc int[patchLength] : patchRental.Span;
        for (var i = 0; i < sourceCount; i++)
        {
            var reference = decoder.Read(reader, ContextReferenceFrame);
            if (reference >= 4)
                throw JpegXlFormat.Invalid("a patch copies from a reference frame that does not exist.");

            source[0] = (int)reference;
            source[1] = ReadCoordinate(reader, decoder, ContextReferencePosition);
            source[2] = ReadCoordinate(reader, decoder, ContextReferencePosition);
            source[3] = ReadCoordinate(reader, decoder, ContextSize) + 1;
            source[4] = ReadCoordinate(reader, decoder, ContextSize) + 1;
            Append(ref _sources, _sourceCount * SourceFieldCount, source);
            var sourceIndex = _sourceCount++;

            var count = (long)decoder.Read(reader, ContextCount2) + 1;
            if (_patchCount + count > maxPatchCount)
                throw JpegXlFormat.Invalid("a frame has too many patches.");

            long x = 0;
            long y = 0;
            for (var j = 0; j < count; j++)
            {
                if (j == 0)
                {
                    x = decoder.Read(reader, ContextPosition);
                    y = decoder.Read(reader, ContextPosition);
                }
                else
                {
                    // The position of the previous patch of the same source, plus an offset
                    x += JpegXlBitReader.UnpackSigned(decoder.Read(reader, ContextOffset));
                    y += JpegXlBitReader.UnpackSigned(decoder.Read(reader, ContextOffset));
                }

                if (x < 0 || y < 0 || x + source[3] > width || y + source[4] > height)
                    throw JpegXlFormat.Invalid("a patch is outside its frame.");

                totalArea += (ulong)source[3] * (ulong)source[4];
                if (totalArea > areaLimit)
                    throw JpegXlFormat.Invalid("the patches of a frame cover too large an area.");

                patch[0] = sourceIndex;
                patch[1] = (int)x;
                patch[2] = (int)y;
                for (var k = 0; k < _blendingsPerPatch; k++)
                {
                    var mode = decoder.Read(reader, ContextBlendMode);
                    if (mode >= JpegXlChannelBlending.ModeCount)
                        throw JpegXlFormat.Invalid("a patch has a blend mode that does not exist.");

                    var blending = new JpegXlChannelBlending((int)mode, 0, Clamp: false);
                    uint alpha = 0;
                    if (blending.UsesAlpha && extraChannelCount > 1)
                    {
                        alpha = decoder.Read(reader, ContextAlphaChannel);
                        if (alpha >= extraChannelCount)
                            throw JpegXlFormat.Invalid("a patch is blended with an alpha channel that does not exist.");
                    }

                    var clamp = (blending.UsesAlpha || mode == JpegXlChannelBlending.ModeMultiply) && decoder.Read(reader, ContextClamp) != 0;
                    patch[PatchFieldCount + k] = (int)mode | ((int)alpha << 8) | (clamp ? 1 << 24 : 0);
                }

                Append(ref _patches, _patchCount * patchLength, patch);
                _patchCount++;
                if ((_patchCount & 1023) == 0)
                {
                    reader.EnsureNotOverrun();
                }
            }

            reader.EnsureNotOverrun();
        }

        decoder.EnsureFinalState();
    }

    private static int ReadCoordinate(JpegXlBitReader reader, JpegXlEntropyDecoder decoder, int context)
    {
        var value = decoder.Read(reader, context);
        if (value >= 1u << 30)
            throw JpegXlFormat.Invalid("a patch has a position or a size that is too large.");

        return (int)value;
    }

    private readonly record struct Patch(JpegXlImageBuffer Reference, int SourceX, int SourceY, int X, int Y, int Width, int Height, int Mode, bool Clamp);

    /// <summary>The patches of a frame, by bands of rows. Several threads may blend different rows.</summary>
    public sealed class RowPatches : IDisposable
    {
        private const int RowsPerBand = 16;

        private readonly JpegXlPatchDictionary _dictionary;
        private readonly JpegXlImageBuffer?[] _references;
        private readonly int _width;
        private readonly int _height;

        // The patches of a band, in their order, follow the ones of the previous band
        private Av1PooledArray<int>? _bandStarts;
        private Av1PooledArray<int>? _bandPatches;

        internal RowPatches(JpegXlPatchDictionary dictionary, int width, int height, JpegXlImageBuffer?[] references)
        {
            _dictionary = dictionary;
            _references = references;
            _width = width;
            _height = height;
            try
            {
                var bandCount = (height + RowsPerBand - 1) / RowsPerBand;
                _bandStarts = Av1PooledArray<int>.Rent(dictionary._scope, bandCount + 1L);
                var starts = _bandStarts.Span;
                long count = 0;
                for (var i = 0; i < dictionary._patchCount; i++)
                {
                    GetBands(i, out var first, out var end);
                    count += end - first;
                    for (var band = first; band < end; band++)
                    {
                        starts[band + 1]++;
                    }
                }

                _bandPatches = Av1PooledArray<int>.Rent(dictionary._scope, count, clear: false);
                for (var band = 0; band < bandCount; band++)
                {
                    starts[band + 1] += starts[band];
                }

                // The start of each band moves to its end, which is the start of the next one
                for (var i = 0; i < dictionary._patchCount; i++)
                {
                    GetBands(i, out var first, out var end);
                    for (var band = first; band < end; band++)
                    {
                        _bandPatches.Span[starts[band]++] = i;
                    }
                }

                starts[..bandCount].CopyTo(starts[1..]);
                starts[0] = 0;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Blends the patches onto a row of the frame, before its color transform.</summary>
        /// <param name="y">The index of the row.</param>
        /// <param name="first">The samples of the first channel.</param>
        /// <param name="second">The samples of the second channel.</param>
        /// <param name="third">The samples of the third channel.</param>
        public void Apply(int y, Span<float> first, Span<float> second, Span<float> third)
        {
            var starts = _bandStarts!.Span;
            var band = y / RowsPerBand;
            foreach (var index in _bandPatches!.Span[starts[band]..starts[band + 1]])
            {
                _dictionary.GetPatch(index, _width, _height, _references, out var patch);
                var row = y - patch.Y;
                if (row < 0 || row >= patch.Height || patch.Width == 0)
                    continue;

                Blend(patch, 0, row, first);
                Blend(patch, 1, row, second);
                Blend(patch, 2, row, third);
            }

            static void Blend(in Patch patch, int channel, int row, Span<float> samples)
                => JpegXlBlending.BlendRowWithoutAlpha(patch.Mode, patch.Clamp, samples.Slice(patch.X, patch.Width), patch.Reference.GetRow(channel, patch.SourceY + row).Slice(patch.SourceX, patch.Width));
        }

        public void Dispose()
        {
            _bandStarts?.Dispose();
            _bandStarts = null;
            _bandPatches?.Dispose();
            _bandPatches = null;
        }

        private void GetBands(int index, out int first, out int end)
        {
            _dictionary.GetPatch(index, _width, _height, _references, out var patch);
            first = patch.Y / RowsPerBand;
            end = patch.Height == 0 ? first : ((patch.Y + patch.Height - 1) / RowsPerBand) + 1;
        }
    }

    /// <summary>Appends values to a list that grows by doubling, in memory charged to the scope.</summary>
    private void Append(ref Av1PooledArray<int>? list, int count, ReadOnlySpan<int> values)
    {
        if (list is null || count + values.Length > list.Length)
        {
            var larger = Av1PooledArray<int>.Rent(_scope, Math.Max(256, (long)(count + values.Length) * 2), clear: false);
            list?.Span[..count].CopyTo(larger.Span);
            list?.Dispose();
            list = larger;
        }

        values.CopyTo(list.Span[count..]);
    }
}
