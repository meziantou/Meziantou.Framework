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
    private readonly Dictionary<string, MappingRecording> _mappingAnchors = new(StringComparer.Ordinal);
    private readonly List<MappingRecording> _activeRecordings = [];
    private readonly long _maxReplayedNodeCount;
    private long _replayedNodeCount;

    /// <param name="maxReplayedNodeCount">
    /// The number of nodes replayed aliases may produce in total, which bounds the expansion of merge keys that refer
    /// to mappings that merge other mappings.
    /// </param>
    public YamlReferenceReader(int maxReplayedNodeCount = YamlSerializerOptions.DefaultMaxAliasExpansionNodeCount)
    {
        _maxReplayedNodeCount = maxReplayedNodeCount;
    }

    /// <summary>Records the events of the anchored mappings, so an alias to one of them can be replayed.</summary>
    /// <param name="parsingEvent">An event read from the parser. Replayed events are not recorded again.</param>
    /// <remarks>
    /// A merge key copies the entries of the mapping node an alias refers to, not the value that node was
    /// deserialized into, so the events of the node are kept until the end of the stream.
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
            if (parsingEvent is MappingStart)
            {
                var recording = new MappingRecording();
                recording.Events.Add(parsingEvent);
                recording.Depth = 1;
                recording.NodeCount = 1;
                _mappingAnchors[anchor] = recording;
                _activeRecordings.Add(recording);
            }
            else
            {
                _mappingAnchors.Remove(anchor);
            }
        }
    }

    /// <summary>Gets the mapping an alias refers to now, which <see cref="GetMappingEvents(string, MappingRecording?)"/> replays.</summary>
    /// <returns>The recording of the mapping, or <see langword="null"/> when the alias does not refer to a mapping.</returns>
    public MappingRecording? GetMappingAnchor(string alias) => _mappingAnchors.GetValueOrDefault(alias);

    /// <summary>Gets the recorded events of the mapping an alias refers to.</summary>
    /// <exception cref="InvalidOperationException">
    /// The alias is unknown, does not refer to a mapping, refers to a mapping that contains it, or the replayed events
    /// exceed the alias expansion limit.
    /// </exception>
    public IReadOnlyList<ParsingEvent> GetMappingEvents(string alias) => GetMappingEvents(alias, GetMappingAnchor(alias));

    /// <summary>Gets the recorded events of the mapping an alias referred to when <see cref="GetMappingAnchor"/> returned <paramref name="recording"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The alias is unknown, does not refer to a mapping, refers to a mapping that contains it, or the replayed events
    /// exceed the alias expansion limit.
    /// </exception>
    public IReadOnlyList<ParsingEvent> GetMappingEvents(string alias, MappingRecording? recording)
    {
        if (recording is null)
        {
            if (_anchors.ContainsKey(alias))
            {
                throw new InvalidOperationException($"The YAML alias '*{alias}' does not refer to a mapping.");
            }

            throw new InvalidOperationException($"Unknown YAML alias '*{alias}'.");
        }

        if (!recording.IsComplete)
        {
            throw new InvalidOperationException($"The YAML alias '*{alias}' refers to a mapping that contains it.");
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

    public object Resolve(string alias)
    {
        if (_anchors.TryGetValue(alias, out var binding) && binding.Value is not null)
        {
            return binding.Value;
        }

        throw new InvalidOperationException($"Unknown YAML alias '*{alias}'.");
    }

    private readonly record struct Binding(int Declaration, object? Value, Scalar? Scalar);

    internal sealed class MappingRecording
    {
        public List<ParsingEvent> Events { get; } = [];

        public int Depth { get; set; }

        public int NodeCount { get; set; }

        public bool IsComplete { get; set; }
    }
}
