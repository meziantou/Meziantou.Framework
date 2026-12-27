using Meziantou.Framework.Yaml.Events;
using Scalar = Meziantou.Framework.Yaml.Events.Scalar;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>
/// A node of the document object model: a <see cref="YamlMapping"/>, a <see cref="YamlSequence"/> or a
/// <see cref="YamlValue"/>, like <c>JsonNode</c> in System.Text.Json.
/// </summary>
/// <remarks>
/// A <see cref="YamlStreamDocument"/> holds the root node of a document, and a <see cref="YamlStream"/> holds documents:
/// they are not nodes. For a read-only document that does not create an object per node, see <see cref="YamlDocument"/>.
/// </remarks>
public abstract class YamlNode : IYamlModelNode
{
    // The writers of the nodes know the three kinds of node: there is no other
    private protected YamlNode()
    {
    }

    /// <summary>Gets or sets anchor.</summary>
    public abstract string? Anchor { get; set; }

    /// <summary>Gets or sets tag.</summary>
    public abstract string? Tag { get; set; }

    /// <summary>Gets is Canonical.</summary>
    public abstract bool IsCanonical { get; }

    /// <summary>Gets or sets a value indicating whether the node was loaded from a text that keeps its changes, see <see cref="YamlStream.ToStringPreservingFormatting"/>.</summary>
    internal bool IsTracked { get; set; }

    /// <summary>Gets or sets the state of the node before its first change, or <see langword="null"/> while it is unchanged.</summary>
    internal YamlNodeSnapshot? Snapshot { get; set; }

    bool IYamlModelNode.IsTracked { get => IsTracked; set => IsTracked = value; }

    YamlNodeSnapshot? IYamlModelNode.Snapshot { get => Snapshot; set => Snapshot = value; }

    // The alias that a node was copied from when it was loaded: few nodes are, so the other nodes keep a single reference
    private AliasSource? _alias;

    /// <summary>Gets the location of the alias this node was copied from when it was loaded.</summary>
    internal Mark? AliasStart => _alias?.Start;

    internal Mark? AliasEnd => _alias?.End;

    /// <summary>Gets the anchored node this node was copied from when it was loaded.</summary>
    internal YamlNode? AliasTarget => _alias?.Target;

    /// <summary>Records that the node is the copy of the anchored node <paramref name="target"/> made for the alias at this location.</summary>
    internal void SetAliasSource(Mark start, Mark end, YamlNode target) => _alias = new AliasSource(start, end, target);

    /// <summary>Forgets the alias the node was copied from: the node is written as a node of its own.</summary>
    internal void ClearAliasSource() => _alias = null;

    private sealed record AliasSource(Mark Start, Mark End, YamlNode Target);

    // The children of the collections being loaded on the thread: a collection adds its children after the ones of its
    // parents, then creates its lists at their size, instead of lists that grow while they are read
    [ThreadStatic]
    private static List<YamlNode?>? s_loadedChildren;

    // A larger list is not kept after the load of a large collection
    private const int MaxKeptLoadedChildrenCapacity = 1024;

    internal static List<YamlNode?> RentLoadedChildren() => s_loadedChildren ??= [];

    /// <summary>Removes the children that a collection added from <paramref name="first"/>, which the list no longer references.</summary>
    internal static void ReturnLoadedChildren(List<YamlNode?> children, int first)
    {
        children.RemoveRange(first, children.Count - first);
        if (first == 0 && children.Capacity > MaxKeptLoadedChildrenCapacity)
        {
            s_loadedChildren = null;
        }
    }

    /// <summary>Records the state of the node before its first change.</summary>
    internal void OnChanging()
    {
        YamlSourceEditor.OnModelChanging();
        if (IsTracked && Snapshot is null)
        {
            Snapshot = YamlSourceEditor.CaptureCurrent(this);
        }
    }

    /// <summary>Reads the next YAML node from the event stream.</summary>
    internal static YamlNode? ReadElement(EventReader eventReader)
    {
        return ReadElement(eventReader, context: null);
    }

    internal static YamlNode? ReadElement(EventReader eventReader, YamlModelLoadContext? context)
    {
        if (eventReader.Peek<MappingStart>() is { } mappingStart)
        {
            var declaration = DeclareAnchor(mappingStart, context);
            context?.EnterCollection();
            var mapping = YamlMapping.Load(eventReader, context);
            context?.ExitCollection();
            CompleteNode(mapping, context, declaration);
            return mapping;
        }

        if (eventReader.Peek<SequenceStart>() is { } sequenceStart)
        {
            var declaration = DeclareAnchor(sequenceStart, context);
            context?.EnterCollection();
            var sequence = YamlSequence.Load(eventReader, context);
            context?.ExitCollection();
            CompleteNode(sequence, context, declaration);
            return sequence;
        }

        if (eventReader.Peek<Scalar>() is { } scalarStart)
        {
            var declaration = DeclareAnchor(scalarStart, context);
            var value = YamlValue.Load(eventReader);
            CompleteNode(value, context, declaration);
            return value;
        }

        if (eventReader.Accept<AnchorAlias>())
        {
            var alias = eventReader.Expect<AnchorAlias>();

            if (context is not null && !context.AllowAliases)
            {
                throw new YamlException(alias.Start, alias.End, "YAML aliases are not allowed.");
            }

            if (context is null)
            {
                throw new YamlException(alias.Start, alias.End, FormattableString.Invariant($"Found an alias '*{alias.Value}' referencing an unknown anchor."));
            }

            // The model API does not currently preserve aliases as a distinct node type, so the anchored subtree is
            // copied. That copy is what makes alias amplification possible, so it is charged against a budget first.
            var anchored = context.ResolveAlias(alias.Value, alias.Start, alias.End);

            var clone = anchored.DeepClone();
            clone.Anchor = null;
            clone.SetAliasSource(alias.Start, alias.End, anchored);
            if (context.TrackSource)
            {
                YamlSourceEditor.Track(clone);
            }

            return clone;
        }

        return null;
    }

    private static YamlModelLoadContext.AnchorDeclaration? DeclareAnchor(NodeEvent node, YamlModelLoadContext? context)
    {
        if (context is null || string.IsNullOrEmpty(node.Anchor))
            return null;

        if (!context.AllowAnchors)
        {
            throw new YamlException(node.Start, node.End, "YAML anchors are not allowed.");
        }

        return context.DeclareAnchor(node.Anchor);
    }

    private static void CompleteNode(YamlNode node, YamlModelLoadContext? context, YamlModelLoadContext.AnchorDeclaration? declaration)
    {
        if (context is null)
            return;

        node.IsTracked = context.TrackSource;
        context.CompleteAnchor(declaration, node);
    }

    /// <summary>Enumerates parsing events for this YAML node.</summary>
    public IEnumerable<ParsingEvent> EnumerateEvents()
    {
        return new YamlNodeEventEnumerator(this);
    }

    /// <summary>Writes the node as a YAML document.</summary>
    public void WriteTo(TextWriter writer, bool suppressDocumentTags = false)
    {
        WriteTo(new Emitter(writer), suppressDocumentTags);
    }

    /// <summary>Writes the node as a YAML document.</summary>
    public void WriteTo(IEmitter emitter, bool suppressDocumentTags = false)
    {
        YamlModelText.WriteTo(this, emitter, suppressDocumentTags);
    }

    /// <summary>Returns the YAML of the current instance, without its final line break unless it is part of the last value.</summary>
    public override string ToString()
    {
        return YamlModelText.ToDisplayYaml(this);
    }

    /// <summary>Converts this node to an instance of <typeparamref name="T"/>.</summary>
    public T? ToObject<T>(YamlSerializerOptions? options = null)
    {
        return (T?)ToObject(typeof(T), options);
    }

    /// <summary>Converts this YAML node to an object.</summary>
    public object? ToObject(Type type, YamlSerializerOptions? options = null)
    {
        return YamlModelText.ToObject(this, type, options);
    }

    /// <summary>Creates a YAML node from an object.</summary>
    public static YamlNode FromObject(object value, YamlSerializerOptions? options = null, Type? expectedType = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var effectiveOptions = options ?? YamlSerializerOptions.Default;
        var yaml = expectedType is null
            ? YamlSerializer.Serialize(value, effectiveOptions)
            : YamlSerializer.Serialize(value, expectedType, effectiveOptions);
        var stream = YamlStream.Load(new EventReader(new Utf8YamlParser(yaml, effectiveOptions.WrittenTextReaderOptions, sourceName: null)), new YamlSerializerOptions { MaxDepth = effectiveOptions.MaxDepth });
        var contents = stream.Count == 0 ? null : stream[0].Contents;
        if (contents is null)
        {
            throw new YamlException("Unable to materialize a YAML node from the serialized object graph.");
        }

        return contents;
    }

    /// <summary>Creates a deep clone of the current node.</summary>
    /// <exception cref="YamlException">The node contains itself, or is nested too deeply to be copied on the current thread.</exception>
    public abstract YamlNode DeepClone();
}
