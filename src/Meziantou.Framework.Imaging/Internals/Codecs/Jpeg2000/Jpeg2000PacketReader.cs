using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Reads the packets of a tile (T.800, B.9 to B.12): it visits them in the progression order, parses each packet header
/// (the inclusion of each code-block, its empty bit-planes, its number of coding passes and the lengths of its codeword
/// segments) and records where the bytes of each code-block are in the data of the tile. It decodes no coding pass.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// The packets are read as long as the tile has data. A tile may end after any of its packets: the packets it does not
/// hold add nothing to their code-blocks, as if they were empty (writers that follow a POC marker segment or that drop
/// layers produce such tiles). Data that ends inside a packet is invalid.
/// </description></item>
/// <item><description>
/// A packet is identified by its component, resolution level, precinct and layer; the layers of a precinct come in order,
/// so each precinct counts its packets and a POC progression never reads a packet twice (B.12.1.1).
/// </description></item>
/// <item><description>
/// Once the data of the tile ends, no packet is visited. Every packet holds at least one byte, so the packets visited are
/// bounded by the data; the precincts visited without reading a packet (those a progression change already read) are
/// bounded too, by <see cref="VisitsPerByte"/> for each byte of the tile and of its precincts: a tile that would visit
/// more ends there, as a tile whose data ends.
/// </description></item>
/// <item><description>
/// The resolution levels without precinct in the tile are left out of the progressions before their layers are walked, so
/// that each step of the loops visits a precinct. The code-blocks whose inclusion a packet header does not tell are passed
/// over by whole nodes of the tag tree (<see cref="Jpeg2000TagTree.FindUndecidedLevel"/>). What is left of the work that
/// reads no bit, nodes met again on another row and progressions that select nothing, is charged to the
/// <see cref="WorkBudget"/> of the input.
/// </description></item>
/// <item><description>
/// The three progressions that follow the position visit each precinct at one point of the reference grid: its top-left
/// corner, or the corner of the tile for the precincts the tile cuts (B.12.1.3 to B.12.1.5). These points are computed
/// and sorted, rather than found by walking the reference grid; each of the three orders is sorted once.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class Jpeg2000PacketReader : IDisposable
{
    private const int InitialContributionCapacity = 256;

    /// <summary>The precincts a tile may visit for each byte of its data and each of its precincts.</summary>
    private const int VisitsPerByte = 64;

    /// <summary>The visits between two checks of the cancellation token (a power of two).</summary>
    private const int VisitsPerCancellationCheck = 1 << 16;

    /// <summary>The units of the work budget of a walk of a tag tree, from its root to a node.</summary>
    private const int TagTreeWalkUnits = 16;
    private const int MaxLengthBits = 31;

    private readonly AllocationScope _scope;
    private readonly Jpeg2000Siz _siz;
    private readonly Jpeg2000TileCoding _coding;
    private readonly Jpeg2000TileGeometry _geometry;
    private readonly byte[] _body;
    private readonly int _bodyLength;
    private readonly byte[]? _packedHeaders;
    private readonly int _packedHeadersLength;
    private readonly WorkBudget _work;
    private readonly CancellationToken _cancellationToken;
    private readonly int _layerLimit;
    private readonly long _maxVisits;
    private int _bodyPosition;
    private int _headerPosition;
    private int _packetCount;
    private long _visitCount;
    private bool _isExhausted;
    private bool _hasSkippedLayers;
    private Av1PooledArray<Jpeg2000Contribution>? _contributions;
    private int _contributionCount;

    // The precincts in the order of each of the position progressions that the tile uses, from RPCL to CPRL
    private readonly Av1PooledArray<Jpeg2000PacketPosition>?[] _positions = new Av1PooledArray<Jpeg2000PacketPosition>?[Jpeg2000CodingDefaults.ProgressionCprl - Jpeg2000CodingDefaults.ProgressionRpcl + 1];

    // The resolution levels of the tile-components that have precincts, from the lowest level; those of the level r start at
    // _levelStarts[r]
    private readonly List<ResolutionReference> _levels;
    private readonly List<int> _levelStarts = new(Jpeg2000Format.MaxDecompositionLevels + 2);

    // The entries of _levels that the current progression selects
    private readonly List<ResolutionReference> _selected;
    private int _progressionCount;

    /// <param name="scope">The scope of the allocations.</param>
    /// <param name="siz">The image and tile size.</param>
    /// <param name="coding">The coding parameters of the tile.</param>
    /// <param name="geometry">The partition of the tile.</param>
    /// <param name="tile">The data of the tile.</param>
    /// <param name="layerLimit">
    /// The number of quality layers whose coding passes are kept: the packets of the other layers are read, and what they add
    /// to their code-blocks is left out.
    /// </param>
    /// <param name="work">The budget of the work that the input repeats.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public Jpeg2000PacketReader(AllocationScope scope, Jpeg2000Siz siz, Jpeg2000TileCoding coding, Jpeg2000TileGeometry geometry, Jpeg2000Tile tile, int layerLimit, WorkBudget work, CancellationToken cancellationToken)
    {
        _scope = scope;
        _siz = siz;
        _coding = coding;
        _geometry = geometry;
        _body = tile.Body.Data;
        _bodyLength = tile.Body.Length;
        if (tile.PackedHeaders is { } packed)
        {
            _packedHeaders = packed.Data;
            _packedHeadersLength = packed.Length;
        }

        _layerLimit = layerLimit;
        _work = work;
        _levels = new List<ResolutionReference>(geometry.Resolutions.Length);
        _selected = new List<ResolutionReference>(geometry.Resolutions.Length);
        _cancellationToken = cancellationToken;
        _maxVisits = VisitsPerByte * ((long)_bodyLength + _packedHeadersLength + geometry.PrecinctCount + 1);
    }

    /// <summary>Gets the features the packets used.</summary>
    public Jpeg2000Tools Tools { get; private set; }

    /// <summary>Gets the number of packets visited.</summary>
    public int PacketCount => _packetCount;

    /// <summary>Gets the number of times a precinct was visited.</summary>
    public long VisitCount => _visitCount;

    /// <summary>Gets the contributions of the packets to the code-blocks.</summary>
    public ReadOnlySpan<Jpeg2000Contribution> Contributions => _contributions is null ? [] : _contributions.Span[.._contributionCount];

    /// <summary>Reads every packet of the tile.</summary>
    /// <exception cref="InvalidImageContentException">A packet header is malformed, or the data of the tile ends before its packets.</exception>
    /// <exception cref="ImageResourceLimitException">The progressions or the packet headers repeat far more work than the input justifies.</exception>
    public void ReadPackets()
    {
        var defaults = _coding.Defaults;
        var maxResolutions = 0;
        foreach (var style in _coding.Styles)
        {
            maxResolutions = Math.Max(maxResolutions, style.DecompositionLevels + 1);
        }

        var componentCount = _coding.Styles.Length;
        FindResolutionsWithPrecincts(maxResolutions);
        if (_levels.Count == 0)
            return;

        if (_coding.Progressions is { } progressions)
        {
            foreach (var progression in progressions)
            {
                if (_isExhausted)
                    break;

                ReadProgression(progression with
                {
                    LayerEnd = Math.Min(progression.LayerEnd, defaults.Layers),
                    ResolutionEnd = Math.Min(progression.ResolutionEnd, maxResolutions),
                    ComponentEnd = Math.Min(progression.ComponentEnd, componentCount),
                });
            }
        }
        else
        {
            // In the LRCP order without progression change, the packets of the layers that are left out end the tile: they
            // are not read
            var layers = defaults.Progression == Jpeg2000CodingDefaults.ProgressionLrcp ? Math.Min(defaults.Layers, _layerLimit) : defaults.Layers;
            ReadProgression(new Jpeg2000ProgressionChange(0, 0, layers, maxResolutions, componentCount, defaults.Progression));
        }

        if (_hasSkippedLayers)
        {
            RemoveSkippedLayers();
        }
    }

    public void Dispose()
    {
        _contributions?.Dispose();
        _contributions = null;
        foreach (ref var positions in _positions.AsSpan())
        {
            positions?.Dispose();
            positions = null;
        }
    }

    private static InvalidImageContentException Invalid(string message) => Jpeg2000Format.Invalid(message);

    /// <summary>Lists the resolution levels of the tile-components that have precincts in the tile.</summary>
    private void FindResolutionsWithPrecincts(int maxResolutions)
    {
        for (var r = 0; r < maxResolutions; r++)
        {
            _levelStarts.Add(_levels.Count);
            foreach (var component in _geometry.Components)
            {
                if (r <= component.Style.DecompositionLevels && _geometry.Resolutions[component.FirstResolution + r].PrecinctCount > 0)
                {
                    _levels.Add(new ResolutionReference(component.Index, r, component.FirstResolution + r));
                }
            }
        }

        _levelStarts.Add(_levels.Count);
    }

    /// <summary>Sets <see cref="_selected"/> to the resolution levels with precincts that a progression selects, from the lowest level.</summary>
    /// <returns><see langword="false"/> when the progression has no packet in the tile, or when the tile ends.</returns>
    private bool Select(Jpeg2000ProgressionChange progression)
    {
        _selected.Clear();
        if (!Visit() || progression.ResolutionStart >= progression.ResolutionEnd)
            return false;

        var start = _levelStarts[progression.ResolutionStart];
        var end = _levelStarts[progression.ResolutionEnd];
        if (_progressionCount++ > 0)
        {
            _work.Charge(end - start);
        }

        for (var i = start; i < end; i++)
        {
            var level = _levels[i];
            if (level.Component >= progression.ComponentStart && level.Component < progression.ComponentEnd)
            {
                _selected.Add(level);
            }
        }

        return _selected.Count > 0;
    }

    private void ReadProgression(Jpeg2000ProgressionChange progression)
    {
        // A resolution level may be empty in a small tile: a progression over such levels only has no packet
        if (!Select(progression))
            return;

        var selected = CollectionsMarshal.AsSpan(_selected);
        switch (progression.Progression)
        {
            case Jpeg2000CodingDefaults.ProgressionLrcp:
                for (var layer = 0; layer < progression.LayerEnd && !_isExhausted; layer++)
                {
                    ReadLayer(selected, layer);
                }

                break;

            case Jpeg2000CodingDefaults.ProgressionRlcp:
                while (!selected.IsEmpty)
                {
                    // The tile-components at the same resolution level
                    var count = 1;
                    while (count < selected.Length && selected[count].Resolution == selected[0].Resolution)
                    {
                        count++;
                    }

                    for (var layer = 0; layer < progression.LayerEnd && !_isExhausted; layer++)
                    {
                        ReadLayer(selected[..count], layer);
                    }

                    selected = selected[count..];
                }

                break;

            default:
            {
                var components = _geometry.Components;
                var resolutions = _geometry.Resolutions;
                var nextLayers = _geometry.NextLayers;
                foreach (ref readonly var position in GetPositions(progression.Progression))
                {
                    if (_isExhausted || !Visit())
                        break;

                    if (position.Component < progression.ComponentStart || position.Component >= progression.ComponentEnd || position.Resolution < progression.ResolutionStart || position.Resolution >= progression.ResolutionEnd)
                        continue;

                    var resolutionIndex = components[position.Component].FirstResolution + position.Resolution;
                    ref readonly var resolution = ref resolutions[resolutionIndex];
                    for (int layer = nextLayers[resolution.FirstPrecinct + position.Precinct]; layer < progression.LayerEnd && !_isExhausted; layer++)
                    {
                        ReadPacket(position.Component, resolutionIndex, position.Precinct, layer);
                    }
                }

                break;
            }
        }
    }

    private void ReadLayer(ReadOnlySpan<ResolutionReference> levels, int layer)
    {
        var nextLayers = _geometry.NextLayers;
        foreach (ref readonly var level in levels)
        {
            var precinctCount = _geometry.Resolutions[level.Index].PrecinctCount;
            var firstPrecinct = _geometry.Resolutions[level.Index].FirstPrecinct;
            for (var precinct = 0; precinct < precinctCount; precinct++)
            {
                if (_isExhausted || !Visit())
                    return;

                // The layers of a precinct come in order: this one is read unless an earlier progression read it
                if (nextLayers[firstPrecinct + precinct] == layer)
                {
                    ReadPacket(level.Component, level.Index, precinct, layer);
                }
            }
        }
    }

    /// <summary>Counts a visit of a precinct, or a progression; when the tile has made all the visits its data allows, it ends there.</summary>
    /// <returns><see langword="false"/> when the tile ends.</returns>
    private bool Visit()
    {
        if ((_visitCount & (VisitsPerCancellationCheck - 1)) == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }

        if (++_visitCount <= _maxVisits)
            return true;

        _isExhausted = true;
        Tools |= Jpeg2000Tools.MissingPackets;
        return false;
    }

    /// <summary>Gets the precincts of the tile in the order one of the position progressions visits them.</summary>
    private ReadOnlySpan<Jpeg2000PacketPosition> GetPositions(int progression)
    {
        ref var positions = ref _positions[progression - Jpeg2000CodingDefaults.ProgressionRpcl];
        if (positions is null)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            positions = Av1PooledArray<Jpeg2000PacketPosition>.Rent(_scope, _geometry.PrecinctCount, clear: false);
            Jpeg2000PacketPosition.Fill(_siz, _geometry, positions.Span);
            Jpeg2000PacketPosition.Sort(positions.Span, progression);
        }

        return positions.Span;
    }

    private void ReadPacket(int component, int resolutionIndex, int precinct, int layer)
    {
        if ((++_packetCount & 0xFF) == 0)
        {
            _cancellationToken.ThrowIfCancellationRequested();
        }

        ref readonly var resolution = ref _geometry.Resolutions[resolutionIndex];
        _geometry.NextLayers[resolution.FirstPrecinct + precinct] = (ushort)(layer + 1);
        if (_isExhausted)
            return;

        if (_packedHeaders is null ? _bodyPosition >= _bodyLength : _headerPosition >= _packedHeadersLength)
        {
            // The tile ends here: its other packets are not in the codestream
            _isExhausted = true;
            Tools |= Jpeg2000Tools.MissingPackets;
            return;
        }

        var defaults = _coding.Defaults;
        var style = _coding.Styles[component].CodeBlockStyle;
        var body = _body.AsSpan(0, _bodyLength);
        if (defaults.MayUseSop && body.Length - _bodyPosition >= 6 && body[_bodyPosition] == 0xFF && body[_bodyPosition + 1] == (Jpeg2000Format.MarkerSop & 0xFF))
        {
            // A.8.1: the marker, the length 4 and the index of the packet
            if (body[_bodyPosition + 2] != 0 || body[_bodyPosition + 3] != 4)
                throw Invalid("the length of a SOP marker segment is not the one of its fields.");

            _bodyPosition += 6;
            Tools |= Jpeg2000Tools.StartOfPacket;
        }

        var isPacked = _packedHeaders is not null;
        var headers = isPacked ? _packedHeaders.AsSpan(0, _packedHeadersLength) : body;
        var headerStart = isPacked ? _headerPosition : _bodyPosition;
        var reader = new Jpeg2000PacketBitReader(headers, headerStart);
        var firstContribution = _contributionCount;
        if (reader.ReadBit() != 0)
        {
            var precinctBands = _geometry.PrecinctBands;
            var blocks = _geometry.Blocks;
            var nodes = _geometry.TagNodes;
            var treeWalks = 0L;
            for (var b = 0; b < resolution.BandCount; b++)
            {
                ref readonly var precinctBand = ref precinctBands[resolution.FirstPrecinctBand + (precinct * resolution.BandCount) + b];
                if (precinctBand.BlocksWide == 0)
                    continue;

                ref readonly var band = ref _geometry.Bands[resolution.FirstBand + b];
                var inclusion = nodes.Slice(precinctBand.InclusionTree, precinctBand.TreeLength);
                var zeroBitPlanes = nodes.Slice(precinctBand.ZeroBitPlaneTree, precinctBand.TreeLength);
                var nextRow = 0;
                while (nextRow < precinctBand.BlocksHigh)
                {
                    // When the whole row is under nodes that the packet says nothing more about, so are the rows down to the
                    // end of the shortest of these nodes
                    var by = nextRow;
                    nextRow = precinctBand.BlocksHigh;
                    var nextColumn = 0;
                    while (nextColumn < precinctBand.BlocksWide)
                    {
                        var bx = nextColumn++;
                        ref var block = ref blocks[band.FirstBlock + ((precinctBand.BlockY + by) * band.BlocksWide) + precinctBand.BlockX + bx];
                        if (block.Included != 0)
                        {
                            nextRow = by + 1;
                            if (reader.ReadBit() == 0)
                                continue;
                        }
                        else
                        {
                            // B.10.4: the value of the inclusion tree is the first layer the code-block is in
                            treeWalks++;
                            var undecided = Jpeg2000TagTree.FindUndecidedLevel(inclusion, precinctBand.BlocksWide, precinctBand.BlocksHigh, bx, by, layer + 1, ref reader);
                            if (undecided >= 0)
                            {
                                // None of the code-blocks under this node is in the packet, and no bit tells more about them
                                nextColumn = ((bx >> undecided) + 1) << undecided;
                                nextRow = Math.Min(nextRow, ((by >> undecided) + 1) << undecided);
                                continue;
                            }

                            nextRow = by + 1;

                            // B.10.5: the number of empty bit-planes is the value of the second tree
                            var threshold = 1;
                            while (!Jpeg2000TagTree.IsLessThan(zeroBitPlanes, precinctBand.BlocksWide, precinctBand.BlocksHigh, bx, by, threshold, ref reader))
                            {
                                if (threshold > band.BitPlanes)
                                    throw Invalid("a code-block has more empty bit-planes than its sub-band has bit-planes.");

                                threshold++;
                            }

                            block.Included = 1;
                            block.ZeroBitPlanes = (byte)(threshold - 1);
                            block.LengthBits = 3;
                        }

                        ReadContributions(ref reader, ref block, band.BitPlanes, style);
                    }
                }
            }

            // The first walk to a node reads at least a bit of the packet header: the others are the nodes met again
            var bits = 8L * (reader.Position - headerStart);
            if (treeWalks > bits)
            {
                _work.Charge((treeWalks - bits) * TagTreeWalkUnits);
            }
        }
        else
        {
            Tools |= Jpeg2000Tools.EmptyPacket;
        }

        var headerEnd = reader.Align();
        if (defaults.UsesEph)
        {
            if (headers.Length - headerEnd < 2 || headers[headerEnd] != 0xFF || headers[headerEnd + 1] != (Jpeg2000Format.MarkerEph & 0xFF))
                throw Invalid("a packet header is not followed by the EPH marker.");

            headerEnd += 2;
        }

        if (isPacked)
        {
            _headerPosition = headerEnd;
        }
        else
        {
            _bodyPosition = headerEnd;
        }

        // The bytes of the code-blocks follow the packet header, in the order of the header
        if (_contributionCount != firstContribution)
        {
            var isSkipped = layer >= _layerLimit;
            _hasSkippedLayers |= isSkipped;
            var contributions = _contributions!.Span[firstContribution.._contributionCount];
            foreach (ref var contribution in contributions)
            {
                if (contribution.Length > _bodyLength - _bodyPosition)
                    throw Invalid("the data of a tile ends before the bytes of a packet.");

                contribution.Offset = _bodyPosition;
                contribution.IsSkipped = isSkipped;
                _bodyPosition += contribution.Length;
            }
        }
    }

    /// <summary>
    /// Leaves out of each code-block the contributions of the layers above the limit. The layers of a precinct come in
    /// order, so that they are the last contributions of their code-blocks; the number of coding passes of a code-block
    /// becomes the one of the contributions it keeps.
    /// </summary>
    private void RemoveSkippedLayers()
    {
        var contributions = _contributions!.Span;
        foreach (ref var block in _geometry.Blocks)
        {
            if (block.FirstContribution < 0)
                continue;

            var passes = 0;
            var last = -1;
            for (var index = block.FirstContribution; index >= 0 && !contributions[index].IsSkipped; index = contributions[index].Next)
            {
                passes += contributions[index].PassCount;
                last = index;
            }

            if (last < 0)
            {
                block.FirstContribution = -1;
                block.LastContribution = -1;
                block.PassCount = 0;
                continue;
            }

            contributions[last].Next = -1;
            block.LastContribution = last;
            block.PassCount = (ushort)passes;
        }
    }

    private void ReadContributions(ref Jpeg2000PacketBitReader reader, ref Jpeg2000CodeBlock block, int bandBitPlanes, int style)
    {
        // B.10.6: the number of coding passes the packet adds (Table B.4)
        int passes;
        if (reader.ReadBit() == 0)
        {
            passes = 1;
        }
        else if (reader.ReadBit() == 0)
        {
            passes = 2;
        }
        else
        {
            var value = reader.ReadBits(2);
            if (value != 3)
            {
                passes = 3 + value;
            }
            else
            {
                value = reader.ReadBits(5);
                passes = value != 31 ? 6 + value : 37 + reader.ReadBits(7);
            }
        }

        // The first bit-plane has one coding pass, the others three (D.3)
        var bitPlanes = bandBitPlanes - block.ZeroBitPlanes;
        var maxPasses = bitPlanes <= 0 ? 0 : (3 * bitPlanes) - 2;
        if (block.PassCount + passes > maxPasses)
            throw Invalid("a code-block has more coding passes than its bit-planes allow.");

        // B.10.7.1: Lblock grows by the number of 1 bits that precede a 0 bit
        while (reader.ReadBit() != 0)
        {
            if (block.LengthBits >= MaxLengthBits)
                throw Invalid("the length of a codeword segment does not fit in 31 bits.");

            block.LengthBits++;
        }

        int first = block.PassCount;
        if ((style & Jpeg2000CodingStyle.StyleHighThroughput) != 0)
        {
            ReadHighThroughputContributions(ref reader, ref block, passes);
            block.PassCount = (ushort)(first + passes);
            return;
        }

        // One length per codeword segment: the coding passes between two terminations of the coder (B.10.7.2)
        var segmentStart = first;
        for (var pass = first; pass < first + passes; pass++)
        {
            if (pass != first + passes - 1 && !Jpeg2000CodeBlockSegment.IsTerminatedAfter(pass, style))
                continue;

            var count = pass - segmentStart + 1;
            var bits = block.LengthBits + BitOperations.Log2((uint)count);
            if (bits > MaxLengthBits)
                throw Invalid("the length of a codeword segment does not fit in 31 bits.");

            AddContribution(ref block, count, reader.ReadBits(bits));
            segmentStart = pass + 1;
        }

        block.PassCount = (ushort)(first + passes);
    }

    /// <summary>
    /// The codeword segments of a code-block of the high-throughput block coder (T.814, Annex B): the placeholder passes
    /// and the HT cleanup pass are one segment, the HT SigProp and HT MagRef passes another one.
    /// </summary>
    private void ReadHighThroughputContributions(ref Jpeg2000PacketBitReader reader, ref Jpeg2000CodeBlock block, int passes)
    {
        if (block.PassCount == 0)
        {
            // B.3: the packet that holds the HT cleanup pass holds only one, so that the passes before it, by groups of
            // three, are placeholders
            var placeholderSets = (passes - 1) / 3;
            var cleanupPasses = (3 * placeholderSets) + 1;
            var cleanupLength = ReadSegmentLength(ref reader, in block, cleanupPasses);
            var refinementPasses = passes - cleanupPasses;
            var refinementLength = refinementPasses > 0 ? ReadSegmentLength(ref reader, in block, refinementPasses) : 0;
            if (cleanupLength == 0)
            {
                // B.3: the first HT cleanup segment is not empty, so that every pass of the packet is a placeholder
                if (refinementLength != 0)
                    throw Invalid("an HT refinement segment follows an empty HT cleanup segment.");

                throw Jpeg2000Format.Unsupported("A code-block of the JPEG 2000 codestream has its placeholder passes and its HT cleanup pass in different packets.", "placeholder passes over several packets");
            }

            if (cleanupLength == 1)
                throw Invalid("the HT cleanup segment of a code-block has one byte.");

            if (placeholderSets > 0)
            {
                Tools |= Jpeg2000Tools.HighThroughputPlaceholderPasses;
            }

            block.PlaceholderSets = (byte)placeholderSets;
            AddContribution(ref block, cleanupPasses, cleanupLength);
            if (refinementPasses > 0)
            {
                AddContribution(ref block, refinementPasses, refinementLength);
            }

            return;
        }

        // The HT SigProp and HT MagRef passes of the HT set, in a later packet than its HT cleanup pass. A fourth pass
        // would be the HT cleanup pass of another HT set
        if (block.PassCount + passes > (3 * block.PlaceholderSets) + 3)
            throw Jpeg2000Format.Unsupported("A code-block of the JPEG 2000 codestream has several HT sets.", "several HT sets");

        AddContribution(ref block, passes, ReadSegmentLength(ref reader, in block, passes));
    }

    private static int ReadSegmentLength(ref Jpeg2000PacketBitReader reader, in Jpeg2000CodeBlock block, int passCount)
    {
        var bits = block.LengthBits + BitOperations.Log2((uint)passCount);
        if (bits > MaxLengthBits)
            throw Invalid("the length of a codeword segment does not fit in 31 bits.");

        return reader.ReadBits(bits);
    }

    private void AddContribution(ref Jpeg2000CodeBlock block, int passCount, int length)
    {
        if (_contributions is null || _contributionCount == _contributions.Length)
        {
            var capacity = _contributions is null ? InitialContributionCapacity : checked(_contributions.Length * 2L);
            var larger = Av1PooledArray<Jpeg2000Contribution>.Rent(_scope, capacity, clear: false);
            if (_contributions is not null)
            {
                _contributions.Span.CopyTo(larger.Span);
                _contributions.Dispose();
            }

            _contributions = larger;
        }

        var index = _contributionCount++;
        var contributions = _contributions.Span;
        contributions[index] = new Jpeg2000Contribution { Next = -1, Length = length, PassCount = passCount };
        if (block.LastContribution >= 0)
        {
            contributions[block.LastContribution].Next = index;
        }
        else
        {
            block.FirstContribution = index;
        }

        block.LastContribution = index;
    }

    /// <summary>A resolution level of a tile-component.</summary>
    /// <param name="Component">The index of the component.</param>
    /// <param name="Resolution">The resolution level.</param>
    /// <param name="Index">The index of the level in <see cref="Jpeg2000TileGeometry.Resolutions"/>.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ResolutionReference(int Component, int Resolution, int Index);
}
