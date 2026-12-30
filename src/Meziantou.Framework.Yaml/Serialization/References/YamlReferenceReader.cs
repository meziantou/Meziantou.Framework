using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Serialization.Converters;

namespace Meziantou.Framework.Yaml.Serialization.References;

internal sealed class YamlReferenceReader
{
    private readonly Dictionary<string, Binding> _anchors = new(StringComparer.Ordinal);

    // The position of each declaration of an anchor, by the instance of its name: every declaration has its own instance,
    // so the name a converter registers a value with tells which declaration it read, even when the node contains another
    // node with the same anchor
    private readonly Dictionary<string, Declaration> _declarations = new(ReferenceEqualityComparer.Instance);
    private int _nextDeclaration;

    // The recording of each anchored mapping and sequence, by its start: a buffered node declares its anchors again when it is
    // read, and the aliases that were read before that refer to the recording
    private readonly Dictionary<ParsingEvent, NodeRecording> _recordings = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, NodeRecording> _nodeAnchors = new(StringComparer.Ordinal);
    private readonly List<NodeRecording> _activeRecordings = [];
    private readonly long _maxReplayedNodeCount;
    private long _replayedNodeCount;

    // The merged mappings that are kept have at most this number of entries in total, which bounds the memory they take
    private const int MaxMergedEntryCount = 16 * 1024;
    private int _mergedEntryCount;
    private bool _cannotKeepMergedMappings;
    private YamlMergedMappingExpander? _expander;

    /// <param name="maxReplayedNodeCount">
    /// The number of nodes replayed aliases may produce in total, which bounds the expansion of merge keys that refer
    /// to mappings that merge other mappings, and of the aliases to nodes that have no value.
    /// </param>
    public YamlReferenceReader(int maxReplayedNodeCount = YamlSerializerOptions.DefaultMaxAliasExpansionNodeCount)
    {
        _maxReplayedNodeCount = maxReplayedNodeCount;
    }

    /// <summary>Records the events of the anchored mappings and sequences, so an alias to one of them can be replayed.</summary>
    /// <param name="parsingEvent">An event read from the parser. Replayed events are not recorded again.</param>
    /// <remarks>
    /// A merge key copies the entries of the mapping node an alias refers to, not the value that node was
    /// deserialized into, and a node that is skipped, such as the value of a key that matches no member, has no value. The
    /// events of the nodes are thus kept until the end of the stream.
    /// </remarks>
    public void Record(ParsingEvent parsingEvent)
    {
        for (var i = _activeRecordings.Count - 1; i >= 0; i--)
        {
            var recording = _activeRecordings[i];
            recording.Events.Add(parsingEvent);
            recording.Depth += parsingEvent.NestingIncrease;
            if (parsingEvent.NestingIncrease >= 0)
            {
                recording.NodeCount += 1 + GetTextCost(parsingEvent);
            }

            if (recording.Depth == 0)
            {
                recording.IsComplete = true;
                _activeRecordings.RemoveAt(i);
            }
        }

        if (parsingEvent is NodeEvent { Anchor: { } anchor })
        {
            if (parsingEvent is MappingStart or SequenceStart)
            {
                // The anchor of the event is declared once the event is recorded
                var recording = new NodeRecording(_nextDeclaration, isMapping: parsingEvent is MappingStart);
                recording.Events.Add(parsingEvent);
                recording.Depth = 1;
                recording.NodeCount = 1 + GetTextCost(parsingEvent);
                if (!_nodeAnchors.TryAdd(anchor, recording))
                {
                    _nodeAnchors[anchor] = recording;
                    AnchorVersion++;
                }

                _recordings[parsingEvent] = recording;
                _activeRecordings.Add(recording);
            }
            else if (_nodeAnchors.Remove(anchor))
            {
                AnchorVersion++;
            }
        }
    }

    /// <summary>Gets the number of nodes that the aliases can replay in total.</summary>
    public long MaxReplayedNodeCount => _maxReplayedNodeCount;

    /// <summary>Gets the number of nodes that the aliases replayed.</summary>
    public long ReplayedNodeCount => _replayedNodeCount;

    /// <summary>
    /// Gets a number that changes when an alias can refer to another node than before, or when the aliases to the scalars
    /// count towards the alias expansion limit: a mapping that was read before can give something else when it is read again.
    /// </summary>
    public int AnchorVersion { get; private set; }

    /// <summary>Counts the nodes that reading a merged mapping again would replay, when it would give the same entries.</summary>
    /// <returns><see langword="false"/> when the mapping must be read again: nothing is counted.</returns>
    public bool TryReplayMergedMapping(MergedMapping merged)
        => merged.AnchorVersion == AnchorVersion && TryReplayNodes(merged.NodeCount);

    /// <summary>Counts replayed nodes, unless they exceed the alias expansion limit.</summary>
    /// <returns><see langword="false"/> when the limit is exceeded: nothing is counted.</returns>
    public bool TryReplayNodes(long nodeCount)
    {
        if (nodeCount > _maxReplayedNodeCount - _replayedNodeCount)
            return false;

        _replayedNodeCount += nodeCount;
        return true;
    }

    /// <summary>Gets the mapping a merge key refers to, which is complete and has merge keys, with the entries that they provide.</summary>
    /// <returns>The mapping, or <see langword="null"/> when it must be replayed as it is.</returns>
    public YamlMergedMappingExpander.ExpandedMapping? ExpandMergedMapping(NodeRecording recording, IEqualityComparer<string> keyComparer)
    {
        // A document that declares its anchors again and again would expand its mappings for nothing once none can be kept
        if (_cannotKeepMergedMappings)
            return null;

        if (_expander is null || !Equals(_expander.KeyComparer, keyComparer))
        {
            _expander = new YamlMergedMappingExpander(this, keyComparer);
        }

        return _expander.Expand(recording) is { HasMergeKeys: true } mapping ? mapping : null;
    }

    /// <summary>Counts the entries of a merged mapping that is kept.</summary>
    /// <returns><see langword="false"/> when the mapping must not be kept.</returns>
    public bool TryReserveMergedEntries(int entryCount)
    {
        if (entryCount > MaxMergedEntryCount - _mergedEntryCount)
        {
            _cannotKeepMergedMappings = true;
            return false;
        }

        _mergedEntryCount += entryCount;
        return true;
    }

    /// <summary>Keeps the dictionary that a mapping was read into for a merge key.</summary>
    public void SetMergedMapping(NodeRecording recording, MergedMapping merged, int entryCount)
    {
        if (merged.AnchorVersion == AnchorVersion && TryReserveMergedEntries(entryCount))
        {
            recording.Merged = merged;
        }
    }

    /// <summary>Gets the mapping or the sequence an alias refers to now, which <see cref="GetEvents"/> replays.</summary>
    /// <returns>The recording of the node, or <see langword="null"/> when the alias refers to neither a mapping nor a sequence.</returns>
    public NodeRecording? GetNodeAnchor(string alias) => _nodeAnchors.GetValueOrDefault(alias);

    /// <summary>Gets the recorded events of the node an alias referred to when <see cref="GetNodeAnchor"/> returned <paramref name="recording"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The alias is unknown, does not refer to a mapping when <paramref name="requiresMapping"/> is <see langword="true"/>,
    /// refers to a node that contains it, or the replayed events exceed the alias expansion limit.
    /// </exception>
    public IReadOnlyList<ParsingEvent> GetEvents(string alias, NodeRecording? recording, bool requiresMapping)
    {
        if (recording is null ? _anchors.ContainsKey(alias) : requiresMapping && !recording.IsMapping)
        {
            throw new InvalidOperationException($"The YAML alias '*{alias}' does not refer to a {(requiresMapping ? "mapping" : "mapping or a sequence")}.");
        }

        if (recording is null)
        {
            throw new InvalidOperationException($"Unknown YAML alias '*{alias}'.");
        }

        if (!recording.IsComplete)
        {
            throw new InvalidOperationException($"The YAML alias '*{alias}' refers to a {(recording.IsMapping ? "mapping" : "sequence")} that contains it.");
        }

        _replayedNodeCount += recording.NodeCount;
        if (_replayedNodeCount > _maxReplayedNodeCount)
        {
            throw new InvalidOperationException($"Replaying the YAML alias '*{alias}' exceeds the maximum alias expansion of {_maxReplayedNodeCount} nodes.");
        }

        return recording.Events;
    }

    /// <summary>Counts an alias to a scalar, whose text is converted again. Only a long text counts.</summary>
    /// <returns><see langword="false"/> when the alias exceeds the alias expansion limit.</returns>
    public bool TryChargeScalar(Scalar scalar)
    {
        var cost = GetTextCost(scalar);
        if (cost > 0)
        {
            _replayedNodeCount += cost;
            AnchorVersion++;
        }

        return _replayedNodeCount <= _maxReplayedNodeCount;
    }

    internal static int GetTextCost(ParsingEvent parsingEvent)
        => parsingEvent is NodeEvent node ? YamlSerializerOptions.GetAliasExpansionTextCost((node as Scalar)?.Value, node.Tag) : 0;

    /// <summary>Tells that <paramref name="replacement"/> is the start of the same node as <paramref name="original"/>.</summary>
    public void ReplaceNode(ParsingEvent original, ParsingEvent replacement)
    {
        if (_recordings.TryGetValue(original, out var recording))
        {
            _recordings[replacement] = recording;
        }
    }

    /// <summary>Declares the anchor of the node the reader moved to.</summary>
    /// <param name="anchor">The name of the anchor.</param>
    /// <param name="node">The event of the node, or <see langword="null"/> when the events are not recorded.</param>
    /// <returns>The instance of the name to register the value of the node with.</returns>
    public string Declare(string anchor, ParsingEvent? node)
    {
        var declaration = new Declaration(_nextDeclaration, node is null ? null : _recordings.GetValueOrDefault(node), IsNodeKnown: node is not null);
        if (!_declarations.TryAdd(anchor, declaration))
        {
            anchor = new string(anchor.AsSpan());
            _declarations.Add(anchor, declaration);
        }

        _nextDeclaration++;
        return anchor;
    }

    public void Register(string anchor, object value) => Bind(anchor, value, scalar: null);

    // An alias refers to the last node before it that has its anchor. A collection can be registered once its content is
    // read: it does not replace a node of its content that has the same anchor.
    private void Bind(string anchor, object? value, Scalar? scalar)
    {
        if (!_declarations.TryGetValue(anchor, out var declaration))
        {
            declaration = new Declaration(_nextDeclaration++, Recording: null, IsNodeKnown: false);
        }

        if (value is not null && declaration.Recording is not null)
        {
            declaration.Recording.Value = value;
        }

        var isBound = _anchors.TryGetValue(anchor, out var existing);
        if (!isBound || existing.Declaration.Position <= declaration.Position)
        {
            if (isBound && !ReferenceEquals(existing.Scalar, scalar))
            {
                AnchorVersion++;
            }

            _anchors[anchor] = new Binding(declaration, value, scalar);
        }
    }

    /// <summary>Registers the scalar node an anchor names.</summary>
    /// <remarks>
    /// A scalar is replayed rather than shared, so an alias to it can be read as whatever type the destination
    /// member declares instead of the type the anchored occurrence happened to produce.
    /// </remarks>
    public void RegisterScalar(string anchor, Scalar scalar) => Bind(anchor, value: null, scalar);

    /// <summary>Tells that the scalar an anchor names is read as an empty mapping: an alias to it gives the value of the mapping.</summary>
    /// <param name="anchor">The name of the anchor, as <see cref="Declare"/> returned it.</param>
    /// <param name="start">The start of the mapping.</param>
    /// <param name="end">The end of the mapping.</param>
    public void ReplaceScalarByMapping(string anchor, MappingStart start, MappingEnd end)
    {
        if (!_declarations.TryGetValue(anchor, out var declaration))
            return;

        var recording = new NodeRecording(declaration.Position, isMapping: true) { NodeCount = 1 + GetTextCost(start), IsComplete = true };
        recording.Events.Add(start);
        recording.Events.Add(end);
        _recordings[start] = recording;
        AnchorVersion++;
        _declarations[anchor] = new Declaration(declaration.Position, recording, IsNodeKnown: true);

        // The scalar removed the node that had the anchor: a node that has it now comes after the scalar
        _nodeAnchors.TryAdd(anchor, recording);
        if (_anchors.TryGetValue(anchor, out var binding) && binding.Declaration.Position == declaration.Position)
        {
            _anchors[anchor] = new Binding(_declarations[anchor], Value: null, Scalar: null);
        }
    }

    public bool TryResolveScalar(string alias, [NotNullWhen(true)] out Scalar? scalar)
    {
        scalar = _anchors.TryGetValue(alias, out var binding) ? binding.Scalar : null;
        return scalar is not null;
    }

    /// <summary>Gets the value of the node an alias refers to.</summary>
    /// <param name="alias">The name of the alias.</param>
    /// <param name="recording">The mapping or the sequence the alias refers to, or <see langword="null"/> when it is not known.</param>
    /// <param name="value">When successful, receives the value of the node.</param>
    /// <returns>
    /// <see langword="false"/> when the node has no value and must be replayed: it was skipped, or its converter does not
    /// register its value.
    /// </returns>
    /// <exception cref="InvalidOperationException">The alias is unknown, or refers to a node that contains it and that has no value yet.</exception>
    public bool TryResolve(string alias, NodeRecording? recording, [NotNullWhen(true)] out object? value)
    {
        if (recording?.Value is not null)
        {
            value = recording.Value;
            return true;
        }

        // The value of another node that has the same anchor, before or after it, is not the value of the recorded node. The
        // node is not known when a converter registers a value with a name that the reader did not give.
        if (_anchors.TryGetValue(alias, out var binding) && binding.Value is not null &&
            !binding.Declaration.IsNodeKnown && (recording is null || binding.Declaration.Position >= recording.Position))
        {
            value = binding.Value;
            return true;
        }

        if (recording is { IsComplete: true })
        {
            value = null;
            return false;
        }

        throw new InvalidOperationException($"Unknown YAML alias '*{alias}'.");
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Declaration(int Position, NodeRecording? Recording, bool IsNodeKnown);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Binding(Declaration Declaration, object? Value, Scalar? Scalar);

    internal sealed class NodeRecording(int position, bool isMapping)
    {
        /// <summary>Gets the position of the declaration of the anchor of the node.</summary>
        public int Position { get; } = position;

        /// <summary>Gets or sets the value the node was read into, or <see langword="null"/> when no value is registered for it.</summary>
        public object? Value { get; set; }

        public bool IsMapping { get; } = isMapping;

        public List<ParsingEvent> Events { get; } = [];

        public int Depth { get; set; }

        public int NodeCount { get; set; }

        public bool IsComplete { get; set; }

        /// <summary>Gets or sets the mapping as it was read for a merge key.</summary>
        public MergedMapping? Merged { get; set; }

        /// <summary>Gets or sets the mapping with the entries that its merge keys provide.</summary>
        public YamlMergedMappingExpander.Expansion? Expansion { get; set; }

        /// <summary>Gets a value indicating whether a scalar of the node, which is complete, can be a merge key.</summary>
        public bool HasMergeKeys => _hasMergeKeys ??= Events.Exists(static parsingEvent => parsingEvent is Scalar { Value: YamlMergeKey.Key });

        private bool? _hasMergeKeys;
    }

    /// <summary>The dictionary that the mapping of an alias was read into for a merge key.</summary>
    /// <param name="Reader">What the mapping was read with: the type of the dictionary, or the delegate of the generated code.</param>
    /// <param name="Dictionary">The dictionary.</param>
    /// <param name="AnchorVersion">The <see cref="YamlReferenceReader.AnchorVersion"/> when the mapping was read.</param>
    /// <param name="NodeCount">The number of nodes that were replayed to read the mapping, with the ones of its own aliases.</param>
    /// <param name="Depth">The number of nested levels of the mapping, with the ones of its own aliases.</param>
    internal sealed record MergedMapping(object Reader, object Dictionary, int AnchorVersion, long NodeCount, int Depth);
}
