using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Serialization.References;

internal sealed class YamlReferenceReader
{
    private readonly Dictionary<string, Binding> _anchors = new(StringComparer.Ordinal);

    // The position of each declaration of an anchor, by the instance of its name: every declaration has its own instance,
    // so the name a converter registers a value with tells which declaration it read, even when the node contains another
    // node with the same anchor
    private readonly Dictionary<string, int> _declarations = new(ReferenceEqualityComparer.Instance);
    private int _nextDeclaration;
    private readonly Dictionary<string, NodeRecording> _nodeAnchors = new(StringComparer.Ordinal);
    private readonly List<NodeRecording> _activeRecordings = [];
    private readonly long _maxReplayedNodeCount;
    private long _replayedNodeCount;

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
                recording.NodeCount++;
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
                recording.NodeCount = 1;
                _nodeAnchors[anchor] = recording;
                _activeRecordings.Add(recording);
            }
            else
            {
                _nodeAnchors.Remove(anchor);
            }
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

    /// <summary>Declares the anchor of the node the reader moved to.</summary>
    /// <returns>The instance of the name to register the value of the node with.</returns>
    public string Declare(string anchor)
    {
        if (!_declarations.TryAdd(anchor, _nextDeclaration))
        {
            anchor = new string(anchor.AsSpan());
            _declarations.Add(anchor, _nextDeclaration);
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
            declaration = _nextDeclaration++;
        }

        if (!_anchors.TryGetValue(anchor, out var existing) || existing.Declaration <= declaration)
        {
            _anchors[anchor] = new Binding(declaration, value, scalar);
        }
    }

    /// <summary>Registers the scalar node an anchor names.</summary>
    /// <remarks>
    /// A scalar is replayed rather than shared, so an alias to it can be read as whatever type the destination
    /// member declares instead of the type the anchored occurrence happened to produce.
    /// </remarks>
    public void RegisterScalar(string anchor, Scalar scalar) => Bind(anchor, value: null, scalar);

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
        // The value of an earlier node that has the same anchor is not the value of the recorded node
        if (_anchors.TryGetValue(alias, out var binding) && binding.Value is not null && (recording is null || binding.Declaration >= recording.Declaration))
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

    private readonly record struct Binding(int Declaration, object? Value, Scalar? Scalar);

    internal sealed class NodeRecording(int declaration, bool isMapping)
    {
        /// <summary>Gets the position of the declaration of the anchor of the node.</summary>
        public int Declaration { get; } = declaration;

        public bool IsMapping { get; } = isMapping;

        public List<ParsingEvent> Events { get; } = [];

        public int Depth { get; set; }

        public int NodeCount { get; set; }

        public bool IsComplete { get; set; }
    }
}
