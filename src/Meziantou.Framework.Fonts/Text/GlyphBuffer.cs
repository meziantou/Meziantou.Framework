using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Fonts;

/// <summary>
/// The glyphs of a run of text while it is shaped: characters come in, substitutions replace, insert and remove glyphs,
/// positioning fills the positions.
/// </summary>
/// <remarks>
/// <para>
/// <b>Clusters.</b> Every glyph carries the index of the first character of its cluster. Glyphs that shaping ties
/// together (a ligature, a reordered syllable, a character and its marks) share one cluster, the smallest index of
/// their characters, and the clusters never decrease along a run. A cluster is what a caret, a selection or a line
/// break can separate.
/// </para>
/// <para>
/// <b>Bounds.</b> A font is untrusted input: its lookups can multiply glyphs without end. The buffer refuses to grow
/// beyond <see cref="FontResourceLimits.MaxTextGlyphs"/>, and counts the operations of the lookups so that a font
/// cannot make shaping run for a time out of proportion with the text: a pass of a lookup over the glyphs is what
/// shaping is, the lookups a rule applies and the number of subtables of the font are what is bounded.
/// </para>
/// </remarks>
public sealed class GlyphBuffer
{
    /// <summary>The lookups the rules of the lookups of a run can apply, per character: far more than any font needs.</summary>
    private const int OperationsPerCharacter = 1024;

    private const int MinimumOperations = 16384;

    /// <summary>
    /// The glyphs passed over by the rules of a lookup that one operation pays for (a power of 2), and those that count as
    /// the comparison of a glyph with what a rule expects: comparing 64 glyphs, or passing over 512, takes the time of a
    /// few lookups a rule applies. A font whose lookups ignore most of the glyphs they put in the text passes over a hundred
    /// thousand glyphs per character.
    /// </summary>
    private const int PassedOverGlyphsPerOperationShift = 9;

    private const int PassedOverGlyphsPerComparisonShift = 3;

    /// <summary>
    /// The glyphs moved that one operation pays for (a power of 2): moving 64 glyphs takes about the time a lookup a rule
    /// applies takes.
    /// </summary>
    private const int MovedGlyphsPerOperationShift = 6;

    /// <summary>The subtables the lookups of one run can have, together: far more than any font has.</summary>
    internal const int MaxSubtablesPerRun = 1 << 16;

    private readonly long _maxLength;
    private GlyphInfo[] _info = new GlyphInfo[32];

    // The positions, once they are created: the first _positionCount entries of a storage that is kept from a run to
    // the next one.
    private GlyphPosition[] _positionStorage = [];
    private int _positionCount;
    private long _operations;
    private int _passedOverGlyphs;
    private long _subtables;
    private byte _nextLigatureId;

    // The output of a pass of a substitution lookup (BeginOutput): the glyphs before the cursor of the pass. Until a
    // substitution changes the number of glyphs, they are the first glyphs of _info and _output is not used; after
    // that, they are the first _outputLength glyphs of _output followed by the glyphs of _info from _copied to the
    // cursor, which are moved to _output in one copy when it is needed.
    private GlyphInfo[] _output = [];
    private bool _isOutputting;
    private bool _hasSeparateOutput;
    private int _outputLength;
    private int _copied;

    // The gap of a pass that changes the number of glyphs anywhere (BeginGap): the glyphs from _gapStart on are
    // _gapLength entries further in _info. DisablesOutput keeps the length at 0: the glyphs then move at each change.
    private bool _hasGap;
    private int _gapStart;
    private int _gapLength;

    /// <summary>Initializes a new instance of the <see cref="GlyphBuffer"/> class.</summary>
    /// <param name="limits">The limits whose <see cref="FontResourceLimits.MaxTextGlyphs"/> bounds the number of glyphs.</param>
    public GlyphBuffer(FontResourceLimits limits)
    {
        _maxLength = limits.MaxTextGlyphs;
    }

    /// <summary>Gets the number of glyphs.</summary>
    public int Length { get; private set; }

    /// <summary>Gets the glyphs.</summary>
    public Span<GlyphInfo> Info
    {
        get
        {
            Debug.Assert(_gapLength == 0, "The glyphs are not contiguous.");
            return _info.AsSpan(0, Length);
        }
    }

    /// <summary>Gets the glyphs, in a pass that has a gap (<see cref="BeginGap"/>) or not.</summary>
    internal GlyphSequence Glyphs => new(_info.AsSpan(0, Length + _gapLength), _gapStart, _gapLength);

    /// <summary>Gets the positions of the glyphs, once <see cref="CreatePositions"/> was called.</summary>
    public Span<GlyphPosition> Positions => _positionStorage.AsSpan(0, _positionCount)[..Length];

    /// <summary>The greatest number of characters of context kept on each side of a run.</summary>
    public const int MaxContextLength = 5;

    private readonly int[] _preContext = new int[MaxContextLength];
    private readonly int[] _postContext = new int[MaxContextLength];
    private int _preContextLength;
    private int _postContextLength;

    /// <summary>Gets the characters of the text before the run, from the nearest one, which change how its first characters are shaped (the letters that join).</summary>
    public ReadOnlySpan<int> PreContext => _preContext.AsSpan(0, _preContextLength);

    /// <summary>Gets the characters of the text after the run, from the nearest one.</summary>
    public ReadOnlySpan<int> PostContext => _postContext.AsSpan(0, _postContextLength);

    /// <summary>
    /// Sets the characters of the text around the run, which is shaped as a part of a longer text: the letters of a
    /// joining script take the forms they have in the text. The first characters of each side are kept, from the
    /// nearest one.
    /// </summary>
    /// <param name="before">The characters before the run, from the nearest one.</param>
    /// <param name="after">The characters after the run, from the nearest one.</param>
    public void SetContext(ReadOnlySpan<int> before, ReadOnlySpan<int> after)
    {
        _preContextLength = Math.Min(before.Length, MaxContextLength);
        before[.._preContextLength].CopyTo(_preContext);
        _postContextLength = Math.Min(after.Length, MaxContextLength);
        after[.._postContextLength].CopyTo(_postContext);
    }

    /// <summary>
    /// Marks the glyphs of a range that a break would separate from what the font did with the glyphs before them:
    /// those whose cluster is not the smallest of the range (<see cref="GlyphInfo.UnsafeToBreak"/>).
    /// </summary>
    public void MarkUnsafeToBreak(int start, int end)
    {
        start = Math.Max(start, 0);
        end = Math.Min(end, Length);
        if (end - start < 2)
            return;

        var glyphs = Glyphs;
        var cluster = glyphs[start].Cluster;
        for (var i = start + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, glyphs[i].Cluster);
        }

        for (var i = start; i < end; i++)
        {
            if (glyphs[i].Cluster != cluster)
            {
                glyphs[i].Flags |= GlyphInfo.UnsafeToBreak;
            }
        }
    }

    /// <summary>Gets the memory of the storage, which is kept when the glyphs are removed.</summary>
    internal long RetainedMemory
        => (((long)_info.Length + _output.Length) * Unsafe.SizeOf<GlyphInfo>()) + ((long)_positionStorage.Length * Unsafe.SizeOf<GlyphPosition>());

    /// <summary>Removes every glyph and the context.</summary>
    public void Clear()
    {
        _isOutputting = false;
        _hasSeparateOutput = false;
        _hasGap = false;
        _gapStart = 0;
        _gapLength = 0;
        _preContextLength = 0;
        _postContextLength = 0;
        Length = 0;
        _operations = 0;
        _nextLigatureId = 0;
        _positionCount = 0;
    }

    /// <summary>Adds a character at the end.</summary>
    public void Add(int codePoint, int cluster)
    {
        EnsureCapacity(Length + 1L);
        _info[Length++] = new GlyphInfo { Glyph = codePoint, CodePoint = codePoint, Cluster = cluster };
    }

    /// <summary>Sets the budget of operations from the number of characters of the run.</summary>
    public void StartShaping()
    {
        _operations = Math.Max((long)Length * OperationsPerCharacter, MinimumOperations);
        _subtables = 0;
        _passedOverGlyphs = 0;
    }

    /// <summary>
    /// Counts a pass of a lookup over the glyphs: each of its subtables is tried at each glyph. That work is what
    /// shaping is, and is in proportion with the text as long as the lookups of the font are in reasonable number;
    /// what a lookup costs beyond it (the lookups its rules apply) is taken from the budget of the run.
    /// </summary>
    /// <exception cref="InvalidFontException">The lookups have more subtables than a font can need.</exception>
    public void StartPass(int subtableCount)
    {
        _subtables += subtableCount;
        if (_subtables > MaxSubtablesPerRun)
            throw FontErrors.Invalid("its layout tables make shaping a text take an unreasonable amount of work.");
    }

    /// <summary>Spends operations of the budget.</summary>
    /// <exception cref="InvalidFontException">The font asks for more work than a text can need.</exception>
    public void Charge(int count)
    {
        _operations -= count;
        if (_operations < 0)
            throw FontErrors.Invalid("its layout tables make shaping a text take an unreasonable amount of work.");
    }

    /// <summary>
    /// Spends the operations of comparisons of glyphs with what the rules of a lookup expect: a lookup can have thousands of
    /// rules that fail on their last glyph.
    /// </summary>
    /// <param name="count">The number of comparisons.</param>
    /// <param name="passedOver">The number of glyphs passed over between them.</param>
    /// <exception cref="InvalidFontException">The font asks for more work than a text can need.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ChargeComparisons(int count, int passedOver = 0)
    {
        // Most of the calls, one or two for each rule, are for a few glyphs.
        var total = _passedOverGlyphs + ((long)count << PassedOverGlyphsPerComparisonShift) + passedOver;
        if (total >= 1 << PassedOverGlyphsPerOperationShift)
        {
            Charge((int)(total >> PassedOverGlyphsPerOperationShift));
            total &= (1 << PassedOverGlyphsPerOperationShift) - 1;
        }

        _passedOverGlyphs = (int)total;
    }

    /// <summary>Makes the buffer spend the budget of another one: that of the run a question is asked for.</summary>
    /// <remarks>The operations left are given back with <see cref="ReturnBudget"/>.</remarks>
    internal void BorrowBudget(GlyphBuffer run) => _operations = run._operations;

    /// <summary>Gives the operations left back to the buffer <see cref="BorrowBudget"/> took them from.</summary>
    internal void ReturnBudget(GlyphBuffer run) => run._operations = _operations;

    /// <summary>Allocates the positions, all zero, once the substitutions are done.</summary>
    public void CreatePositions()
    {
        EnsurePositionCapacity(Length);
        _positionStorage.AsSpan(0, Length).Clear();
        _positionCount = Length;
    }

    /// <summary>Gets an identifier for a new ligature: a small number that differs from the ones of its neighbors.</summary>
    public byte AllocateLigatureId()
    {
        _nextLigatureId = (byte)(_nextLigatureId == byte.MaxValue ? 1 : _nextLigatureId + 1);
        return _nextLigatureId;
    }

    /// <summary>
    /// Replaces a range of glyphs by a number of glyphs, which are copies of the first glyph of the range (or of the
    /// glyph before the insertion point when the range is empty) and are then set by the caller.
    /// </summary>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxTextGlyphs"/>.</exception>
    public void Resize(int index, int oldCount, int newCount)
    {
        if (oldCount == newCount)
            return;

        if (_hasGap)
        {
            MoveGap(index + oldCount);
            if (!DisablesOutput)
            {
                ResizeAtGap(index, oldCount, newCount);
                return;
            }

            _gapStart = index + newCount;
        }

        var newLength = (long)Length - oldCount + newCount;
        EnsureCapacity(newLength);
        var template = oldCount > 0 ? _info[index] : index > 0 ? _info[index - 1] : default;
        Array.Copy(_info, index + oldCount, _info, index + newCount, Length - index - oldCount);
        for (var i = oldCount > 0 ? 1 : 0; i < newCount; i++)
        {
            _info[index + i] = template;
        }

        Length = (int)newLength;
    }

    /// <summary>Removes the glyphs at increasing indexes, moving the glyphs that follow each of them once.</summary>
    public void Remove(ReadOnlySpan<int> indexes)
    {
        if (indexes.IsEmpty)
            return;

        if (_hasGap)
        {
            MoveGap(indexes[0]);
            if (!DisablesOutput)
            {
                RemoveAtGap(indexes);
                return;
            }

            _gapStart = indexes[^1] + 1 - indexes.Length;
        }

        var write = indexes[0];
        for (var i = 0; i < indexes.Length; i++)
        {
            var start = indexes[i] + 1;
            var end = i + 1 < indexes.Length ? indexes[i + 1] : Length;
            Array.Copy(_info, start, _info, write, end - start);
            write += end - start;
        }

        Length = write;
    }

    /// <summary>
    /// Gives a range of glyphs one cluster: the smallest of theirs, extended to the glyphs that already share a cluster
    /// with an end of the range or the largest cluster of the range. Before the range, the extension ends at a glyph
    /// that has the smallest cluster already.
    /// </summary>
    public void MergeClusters(int start, int end)
    {
        if (end - start < 2)
            return;

        var glyphs = Glyphs;
        var cluster = glyphs[start].Cluster;
        var largest = cluster;
        for (var i = start + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, glyphs[i].Cluster);
            largest = Math.Max(largest, glyphs[i].Cluster);
        }

        // A range of one cluster is one already: the glyphs the range would extend to share its cluster, and would keep
        // it. They are not walked over, which a model that merges at each character of a long cluster would do again
        // and again.
        if (cluster == largest)
            return;

        // The glyphs of a cluster stay together: the neighbors that share the cluster of an end join the range, and so
        // do those of the largest cluster of the range. The glyphs of a range are merged once they changed places: the
        // glyph that had the largest cluster may no longer be at the end, and the glyphs after the range would then have
        // a cluster that starts at a character of the merged cluster.
        while (end < Length && (glyphs[end - 1].Cluster == glyphs[end].Cluster || glyphs[end].Cluster == largest))
        {
            end++;
        }

        // The glyphs before the range that have the smallest cluster already keep it: they end the extension, and a cluster
        // that grows at each merge is not walked over at each of them.
        while (start > 0 && glyphs[start - 1].Cluster != cluster && (glyphs[start - 1].Cluster == glyphs[start].Cluster || glyphs[start - 1].Cluster == largest))
        {
            start--;
        }

        for (var i = start; i < end; i++)
        {
            glyphs[i].Cluster = cluster;
        }
    }

    /// <summary>
    /// Gives a range of glyphs one cluster as <see cref="MergeClusters"/> does, when no glyph before the range has a
    /// cluster larger than the smallest of the range, as when the clusters do not decrease along the glyphs: the glyphs
    /// before the range that <see cref="MergeClusters"/> would extend it to then have that cluster already, and are not
    /// walked over.
    /// </summary>
    internal void MergeClustersForward(int start, int end)
    {
        if (end - start < 2)
            return;

        var cluster = _info[start].Cluster;
        var largest = cluster;
        for (var i = start + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, _info[i].Cluster);
            largest = Math.Max(largest, _info[i].Cluster);
        }

        if (cluster == largest)
            return;

        while (end < Length && (_info[end - 1].Cluster == _info[end].Cluster || _info[end].Cluster == largest))
        {
            end++;
        }

        for (var i = start; i < end; i++)
        {
            _info[i].Cluster = cluster;
        }
    }

    /// <summary>Determines whether the clusters of the glyphs do not decrease from the first glyph to the last one.</summary>
    internal bool HasIncreasingClusters()
    {
        for (var i = 1; i < Length; i++)
        {
            if (_info[i].Cluster < _info[i - 1].Cluster)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Removes the glyphs at increasing indexes, and their positions when the positions exist, as <see cref="Delete"/>
    /// called on each of them from the last one to the first one does: the glyphs that stay move once.
    /// </summary>
    internal void DeleteBackward(ReadOnlySpan<int> indexes)
    {
        if (indexes.IsEmpty)
            return;

        var hasPositions = _positionCount == Length;
        var info = _info;
        var positions = _positionStorage;

        // The glyphs that stay are written from the end, from the last one: when a glyph is deleted, the glyphs after it
        // are [write, Length), and the glyphs before it are where they were, as the deletions from the end leave them.
        var write = Length;
        var next = indexes.Length - 1;
        for (var i = Length - 1; i >= indexes[0]; i--)
        {
            if (next < 0 || indexes[next] != i)
            {
                write--;
                info[write] = info[i];
                if (hasPositions)
                {
                    positions[write] = positions[i];
                }

                continue;
            }

            next--;
            var cluster = info[i].Cluster;
            if (write < Length && info[write].Cluster == cluster)
            {
                // The cluster continues after the glyph.
            }
            else if (i > 0)
            {
                // The glyph ends its cluster: the cluster before takes its characters when it starts later.
                if (info[i - 1].Cluster > cluster)
                {
                    var previous = info[i - 1].Cluster;
                    for (var j = i - 1; j >= 0 && info[j].Cluster == previous; j--)
                    {
                        info[j].Cluster = cluster;
                    }
                }
            }
            else if (write < Length)
            {
                // The first glyph: the clusters of the glyph and of the one after it are merged (MergeClusters).
                var merged = Math.Min(cluster, info[write].Cluster);
                var largest = Math.Max(cluster, info[write].Cluster);
                var end = write + 1;
                while (end < Length && (info[end - 1].Cluster == info[end].Cluster || info[end].Cluster == largest))
                {
                    end++;
                }

                for (var j = write; j < end; j++)
                {
                    info[j].Cluster = merged;
                }
            }
        }

        // The glyphs before the first one deleted did not move.
        var first = indexes[0];
        var count = Length - write;
        Array.Copy(info, write, info, first, count);
        if (hasPositions)
        {
            Array.Copy(positions, write, positions, first, count);
            _positionCount = first + count;
        }

        Length = first + count;
    }

    /// <summary>Removes a glyph, and its position when the positions exist; its characters join the cluster of a neighbor, so that no character is lost.</summary>
    public void Delete(int index)
    {
        if (!_hasGap && _positionCount == Length)
        {
            _positionStorage.AsSpan(index + 1, _positionCount - index - 1).CopyTo(_positionStorage.AsSpan(index));
            _positionCount--;
        }

        var glyphs = Glyphs;
        var cluster = glyphs[index].Cluster;
        if (index + 1 < Length && glyphs[index + 1].Cluster == cluster)
        {
            // The cluster continues after the glyph.
        }
        else if (index > 0)
        {
            // The glyph ends its cluster: the cluster before takes its characters when it starts later.
            if (glyphs[index - 1].Cluster > cluster)
            {
                var previous = glyphs[index - 1].Cluster;
                for (var i = index - 1; i >= 0 && glyphs[i].Cluster == previous; i--)
                {
                    glyphs[i].Cluster = cluster;
                }
            }
        }
        else if (index + 1 < Length)
        {
            MergeClusters(index, index + 2);
        }

        Resize(index, 1, 0);
    }

    /// <summary>Inserts copies of a positioned glyph after it.</summary>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxTextGlyphs"/>.</exception>
    public void Repeat(int index, int copies)
    {
        if (copies <= 0)
            return;

        var newLength = (long)Length + copies;
        EnsureCapacity(newLength);
        // The positions of the glyphs, which exist: the copies get the position of the glyph.
        var tail = _positionStorage.AsSpan(0, _positionCount).Slice(index + 1, Length - index - 1);
        EnsurePositionCapacity((int)newLength);
        tail = _positionStorage.AsSpan(index + 1, tail.Length);
        tail.CopyTo(_positionStorage.AsSpan(index + 1 + copies));
        Array.Copy(_info, index + 1, _info, index + 1 + copies, Length - index - 1);
        for (var i = 1; i <= copies; i++)
        {
            _info[index + i] = _info[index];
            _positionStorage[index + i] = _positionStorage[index];
        }

        _positionCount = (int)newLength;
        Length = (int)newLength;
    }

    /// <summary>Reverses the order of the glyphs, and of their positions when they exist.</summary>
    public void Reverse()
    {
        Info.Reverse();
        if (_positionCount == Length)
        {
            Positions.Reverse();
        }
    }

    private void EnsurePositionCapacity(int length)
    {
        if (length > _positionStorage.Length)
        {
            Array.Resize(ref _positionStorage, Math.Max(length, _positionStorage.Length * 2));
        }
    }

    private void EnsureCapacity(long length) => EnsureCapacity(ref _info, length);

    // Both arrays hold from 32 glyphs to the larger of 32 and the limit: a length is refused exactly when it exceeds the
    // larger of the two, whichever array it is checked against.
    private void EnsureCapacity(ref GlyphInfo[] glyphs, long length)
    {
        if (length <= glyphs.Length)
            return;

        if (length > _maxLength)
            throw new FontResourceLimitException(FontResourceLimitKind.TextGlyphs, _maxLength, length);

        Array.Resize(ref glyphs, (int)Math.Min(Math.Max(length, (long)glyphs.Length * 2), Math.Max(_maxLength, 32)));
    }

    /// <summary>
    /// Gets or sets a value indicating whether the passes of the substitution lookups change the glyphs in place
    /// (<see cref="CanOutput"/> is then <see langword="false"/>, and <see cref="BeginGap"/> leaves no gap): the tests
    /// compare the two ways.
    /// </summary>
    internal bool DisablesOutput { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the searches of the lookups read every glyph they pass over, and the rules
    /// mark every glyph they saw, whatever the ones before them did (<see cref="PassedOverGlyphs"/>): the tests compare the
    /// two ways, which give the same glyphs, and not the same number of operations.
    /// </summary>
    internal bool ReadsEveryGlyph { get; set; }

    /// <summary>Gets the operations left in the budget of the run.</summary>
    internal long RemainingOperations => _operations;

    /// <summary>
    /// Starts a pass whose changes of the number of glyphs, anywhere in the glyphs, leave a gap where they are made rather
    /// than moving every glyph after them: the next change moves the glyphs between the two. A pass whose changes go
    /// forward costs a copy of the glyphs, whatever their number; the glyphs a change behind the last one moves are charged
    /// to the budget. Until <see cref="EndGap"/>, the glyphs are read with <see cref="Glyphs"/>, not with
    /// <see cref="Info"/>, and there are no positions.
    /// </summary>
    internal void BeginGap()
    {
        _hasGap = true;
        _gapStart = 0;
        _gapLength = 0;
    }

    /// <summary>Ends the pass started by <see cref="BeginGap"/>: the glyphs are contiguous again.</summary>
    internal void EndGap()
    {
        if (_gapLength != 0)
        {
            Array.Copy(_info, _gapStart + _gapLength, _info, _gapStart, Length - _gapStart);
        }

        _hasGap = false;
        _gapStart = 0;
        _gapLength = 0;
    }

    /// <summary>Gets the glyphs from an index up to the gap, or to the end when the gap is before them.</summary>
    internal Span<GlyphInfo> GetGlyphsFrom(int index)
        => index < _gapStart ? _info.AsSpan(index, _gapStart - index) : _info.AsSpan(index + _gapLength, Length - index);

    /// <summary>
    /// Moves the gap to an index. The changes of a pass mostly go forward: moving the gap back is what can make the glyphs
    /// move again and again.
    /// </summary>
    /// <exception cref="InvalidFontException">The font asks for more work than a text can need.</exception>
    private void MoveGap(int index)
    {
        if (index < _gapStart)
        {
            Charge((_gapStart - index) >> MovedGlyphsPerOperationShift);
            if (_gapLength != 0)
            {
                Array.Copy(_info, index, _info, index + _gapLength, _gapStart - index);
            }
        }
        else if (_gapLength != 0)
        {
            Array.Copy(_info, _gapStart + _gapLength, _info, _gapStart, index - _gapStart);
        }

        _gapStart = index;
    }

    /// <summary>Does what <see cref="Resize"/> does to the glyphs before the gap.</summary>
    private void ResizeAtGap(int index, int oldCount, int newCount)
    {
        var added = newCount - oldCount;
        if (added > _gapLength)
        {
            // The glyphs after the gap move to the end of the storage: once they are there, only a storage that is full,
            // and whose length then doubles, moves them again.
            var rest = Length - _gapStart;
            var end = _gapStart + _gapLength + rest;
            EnsureCapacity((long)Length + added);
            _gapLength = _info.Length - Length;
            Array.Copy(_info, end - rest, _info, _info.Length - rest, rest);
        }

        var template = oldCount > 0 ? _info[index] : index > 0 ? _info[index - 1] : default;
        for (var i = oldCount > 0 ? 1 : 0; i < newCount; i++)
        {
            _info[index + i] = template;
        }

        _gapStart += added;
        _gapLength -= added;
        Length += added;
    }

    /// <summary>Does what <see cref="Remove"/> does, from the gap, which is at the first glyph to remove.</summary>
    private void RemoveAtGap(ReadOnlySpan<int> indexes)
    {
        var offset = _gapLength;
        var write = _gapStart;
        for (var i = 1; i < indexes.Length; i++)
        {
            var start = indexes[i - 1] + 1;
            var count = indexes[i] - start;
            Array.Copy(_info, start + offset, _info, write, count);
            write += count;
        }

        _gapStart = write;
        _gapLength += indexes.Length;
        Length -= indexes.Length;
    }

    /// <summary>
    /// Gets a value indicating whether a pass can write its glyphs to an output (<see cref="BeginOutput"/>): the
    /// positions do not exist yet, so that no glyph has a position to move with it.
    /// </summary>
    internal bool CanOutput => _positionCount == 0 && !DisablesOutput;

    /// <summary>
    /// Starts a pass that writes the glyphs it changes the number of to an output, rather than moving the glyphs after
    /// them at each change: a pass costs a copy of the glyphs at most, whatever the number of changes. Until
    /// <see cref="EndOutput"/>, <see cref="Info"/> and <see cref="Length"/> are the glyphs as they were at the start of
    /// the pass from its cursor on, the glyphs before the cursor are in the output, and the pass changes the number of
    /// glyphs only with <see cref="OutputSequence"/>, <see cref="OutputLigature"/> and <see cref="OutputDelete"/>, and
    /// merges clusters with <see cref="MergeOutputClusters(int, int)"/>. The cursor only moves forward.
    /// </summary>
    internal void BeginOutput()
    {
        _isOutputting = true;
        _hasSeparateOutput = false;
        _outputLength = 0;
        _copied = 0;
    }

    /// <summary>Ends the pass started by <see cref="BeginOutput"/>: the output followed by the glyphs after the cursor become the glyphs.</summary>
    internal void EndOutput()
    {
        if (!_isOutputting)
            return;

        _isOutputting = false;
        if (!_hasSeparateOutput)
            return;

        _hasSeparateOutput = false;
        var rest = Length - _copied;
        Array.Copy(_info, _copied, _output, _outputLength, rest);
        (_info, _output) = (_output, _info);
        Length = _outputLength + rest;
    }

    /// <summary>Replaces the glyph at the cursor by a number of copies of it, which the caller then sets, and moves the cursor after it.</summary>
    /// <param name="cursor">The cursor: the glyph to replace.</param>
    /// <param name="count">The number of glyphs, at least 2.</param>
    /// <returns>The copies, in the output.</returns>
    /// <exception cref="FontResourceLimitException">The glyphs exceed <see cref="FontResourceLimits.MaxTextGlyphs"/>.</exception>
    internal Span<GlyphInfo> OutputSequence(int cursor, int count)
    {
        var length = (_hasSeparateOutput ? _outputLength + (long)Length - _copied : Length) - 1 + count;
        if (length > Math.Max(_maxLength, 32))
            throw new FontResourceLimitException(FontResourceLimitKind.TextGlyphs, _maxLength, length);

        Separate(cursor);
        EnsureCapacity(ref _output, length);
        var copies = _output.AsSpan(_outputLength, count);
        copies.Fill(_info[cursor]);
        _outputLength += count;
        _copied = cursor + 1;
        return copies;
    }

    /// <summary>
    /// Replaces the glyphs at the given positions by the first one, which the caller has set: the glyphs between them
    /// follow it into the output, and the cursor moves after the last one.
    /// </summary>
    /// <param name="positions">The positions, increasing, the first one at the cursor.</param>
    internal void OutputLigature(ReadOnlySpan<int> positions)
    {
        Separate(positions[0]);
        _output[_outputLength++] = _info[positions[0]];
        for (var i = 1; i < positions.Length; i++)
        {
            var start = positions[i - 1] + 1;
            var count = positions[i] - start;
            Array.Copy(_info, start, _output, _outputLength, count);
            _outputLength += count;
        }

        _copied = positions[^1] + 1;
    }

    /// <summary>Removes the glyph at the cursor as <see cref="Delete"/> does, and moves the cursor after it.</summary>
    internal void OutputDelete(int cursor)
    {
        Flush(cursor);
        var (output, outputLength) = GetOutput(cursor);
        var cluster = _info[cursor].Cluster;
        if (cursor + 1 < Length && _info[cursor + 1].Cluster == cluster)
        {
            // The cluster continues after the glyph.
        }
        else if (outputLength > 0)
        {
            // The glyph ends its cluster: the cluster before takes its characters when it starts later.
            if (output[outputLength - 1].Cluster > cluster)
            {
                var previous = output[outputLength - 1].Cluster;
                for (var i = outputLength - 1; i >= 0 && output[i].Cluster == previous; i--)
                {
                    output[i].Cluster = cluster;
                }
            }
        }
        else if (cursor + 1 < Length)
        {
            MergeOutputClusters(cursor, cursor + 2);
        }

        Separate(cursor);
        _copied = cursor + 1;
    }

    /// <summary>Merges the clusters of the glyphs from the cursor to a glyph after it as <see cref="MergeClusters"/> does, through the output.</summary>
    /// <param name="cursor">The cursor: the first glyph of the range.</param>
    /// <param name="end">The end of the range, in the glyphs from the cursor on.</param>
    internal void MergeOutputClusters(int cursor, int end)
    {
        if (end - cursor < 2)
            return;

        var cluster = _info[cursor].Cluster;
        var largest = cluster;
        for (var i = cursor + 1; i < end; i++)
        {
            cluster = Math.Min(cluster, _info[i].Cluster);
            largest = Math.Max(largest, _info[i].Cluster);
        }

        // A range of one cluster is one already (MergeClusters).
        if (cluster == largest)
            return;

        while (end < Length && (_info[end - 1].Cluster == _info[end].Cluster || _info[end].Cluster == largest))
        {
            end++;
        }

        // The glyphs before the cursor are the output: the first one compared is the glyph at the cursor.
        Flush(cursor);
        var (output, outputLength) = GetOutput(cursor);
        var start = outputLength;
        var next = _info[cursor].Cluster;
        while (start > 0 && output[start - 1].Cluster != cluster && (output[start - 1].Cluster == next || output[start - 1].Cluster == largest))
        {
            start--;
            next = output[start].Cluster;
        }

        for (var i = start; i < outputLength; i++)
        {
            output[i].Cluster = cluster;
        }

        for (var i = cursor; i < end; i++)
        {
            _info[i].Cluster = cluster;
        }
    }

    /// <summary>
    /// Merges the clusters of the glyphs of the output from an index, and of the glyphs from the cursor to a glyph after
    /// it, as <see cref="MergeClusters"/> does for the glyphs they are once the pass ends.
    /// </summary>
    /// <param name="outputStart">The first glyph of the range, in the output.</param>
    /// <param name="cursor">The cursor.</param>
    /// <param name="end">The end of the range, in the glyphs from the cursor on.</param>
    internal void MergeOutputClusters(int outputStart, int cursor, int end)
    {
        Flush(cursor);
        var (output, outputLength) = GetOutput(cursor);
        if (outputStart >= outputLength)
        {
            MergeOutputClusters(cursor, end);
            return;
        }

        if (outputLength - outputStart + end - cursor < 2)
            return;

        var cluster = output[outputStart].Cluster;
        var largest = cluster;
        for (var i = outputStart + 1; i < outputLength; i++)
        {
            cluster = Math.Min(cluster, output[i].Cluster);
            largest = Math.Max(largest, output[i].Cluster);
        }

        for (var i = cursor; i < end; i++)
        {
            cluster = Math.Min(cluster, _info[i].Cluster);
            largest = Math.Max(largest, _info[i].Cluster);
        }

        if (cluster == largest)
            return;

        // The glyph before the end is the last one of the output when the range has no glyph from the cursor on.
        var last = end > cursor ? _info[end - 1].Cluster : output[outputLength - 1].Cluster;
        while (end < Length && (last == _info[end].Cluster || _info[end].Cluster == largest))
        {
            last = _info[end].Cluster;
            end++;
        }

        var start = outputStart;
        while (start > 0 && output[start - 1].Cluster != cluster && (output[start - 1].Cluster == output[start].Cluster || output[start - 1].Cluster == largest))
        {
            start--;
        }

        for (var i = start; i < outputLength; i++)
        {
            output[i].Cluster = cluster;
        }

        for (var i = cursor; i < end; i++)
        {
            _info[i].Cluster = cluster;
        }
    }

    /// <summary>Gets the number of glyphs of the output: the glyphs before the cursor once the pass ends.</summary>
    internal int GetOutputLength(int cursor) => _hasSeparateOutput ? _outputLength + cursor - _copied : cursor;

    /// <summary>Gets the glyphs of the output, which a pass can change: the glyphs before the cursor once the pass ends.</summary>
    internal Span<GlyphInfo> GetOutputGlyphs(int cursor)
    {
        Flush(cursor);
        var (output, outputLength) = GetOutput(cursor);
        return output.AsSpan(0, outputLength);
    }

    /// <summary>Gets the glyphs before the cursor once they are all in one array (<see cref="Flush"/>): the input itself until the output is separate.</summary>
    private (GlyphInfo[] Glyphs, int Length) GetOutput(int cursor) => _hasSeparateOutput ? (_output, _outputLength) : (_info, cursor);

    /// <summary>Moves the glyphs the pass went past since the last change to the output.</summary>
    private void Flush(int cursor)
    {
        if (!_hasSeparateOutput)
            return;

        var count = cursor - _copied;
        Array.Copy(_info, _copied, _output, _outputLength, count);
        _outputLength += count;
        _copied = cursor;
    }

    /// <summary>Makes the output separate from the input, with every glyph before the cursor, before a change of the number of glyphs.</summary>
    private void Separate(int cursor)
    {
        if (_hasSeparateOutput)
        {
            Flush(cursor);
            return;
        }

        // The output holds the glyphs the input holds: it only grows when a substitution adds glyphs.
        if (_output.Length < _info.Length)
        {
            _output = new GlyphInfo[_info.Length];
        }

        Array.Copy(_info, _output, cursor);
        _outputLength = cursor;
        _copied = cursor;
        _hasSeparateOutput = true;
    }
}
