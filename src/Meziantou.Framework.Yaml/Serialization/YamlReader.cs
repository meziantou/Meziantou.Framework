using System.Text;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization.Converters;
using Meziantou.Framework.Yaml.Serialization.References;

namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>
/// Reads YAML tokens for use by <see cref="YamlConverter"/> implementations.
/// </summary>
/// <remarks>
/// This API is intentionally similar in spirit to <c>System.Text.Json</c>'s reader,
/// but it models YAML constructs (mappings, sequences, scalars).
/// </remarks>
public sealed class YamlReader : YamlReaderWriterBase
{
    // A set that grew this large is not kept: clearing it costs as much as its capacity, and most mappings are small.
    private const int MaxPooledKeySetCount = 64;

    // The keys of the mappings that are read as strings, such as the keys of an untyped mapping, by their bytes: the
    // mappings of a document often repeat the same keys, which are then allocated once
    private const int KeyStringCacheSize = 64;
    private const int MaxCachedKeyStringLength = 32;

    private readonly YamlReaderState _state;
    private Stack<HashSet<string>>? _keySets;
    private string[]? _keyStrings;

    // The node a reader created by BufferCurrentNodeAndRemoveDiscriminator reads
    private RecordedNode? _recordedNode;

    // The nodes that the aliases of the document created in the values read as YamlNode, shared with the readers of its
    // buffered nodes: created with the first of them
    private YamlModelLoadContext.AliasExpansionBudget? _aliasExpansionBudget;

    // The number of events of the node buffered last by BufferCurrentNodeAndRemoveDiscriminator: the values of one type
    // tend to have as many events as each other
    private int _recordedEventCount;

    internal YamlReader(YamlReaderState state, YamlSerializerOptions options)
        : base(options)
    {
        _state = state;
    }

    /// <summary>Creates a YAML reader over a string payload.</summary>
    /// <param name="yaml">The YAML payload.</param>
    /// <param name="options">Options used for parsing behaviors such as reference handling.</param>
    /// <exception cref="ArgumentNullException"><paramref name="yaml"/> is <see langword="null"/>.</exception>
    public static YamlReader Create(string yaml, YamlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var effectiveOptions = options ?? YamlSerializerOptions.Default;
        return Create(new Utf8YamlTokenSource(yaml, effectiveOptions.ReaderOptions, effectiveOptions.SourceName), effectiveOptions);
    }

    /// <summary>Creates a YAML reader over a text reader.</summary>
    /// <param name="reader">The YAML payload reader.</param>
    /// <param name="options">Options used for parsing behaviors such as reference handling.</param>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static YamlReader Create(TextReader reader, YamlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var effectiveOptions = options ?? YamlSerializerOptions.Default;
        return Create(new Utf8YamlTokenSource(reader, effectiveOptions.ReaderOptions, effectiveOptions.SourceName), effectiveOptions);
    }

    /// <summary>Creates a YAML reader over a text that the library wrote, to which the limits of the size of the input do not apply.</summary>
    internal static YamlReader CreateForWrittenText(string yaml, YamlSerializerOptions options)
    {
        return Create(new Utf8YamlTokenSource(yaml, options.WrittenTextReaderOptions, options.SourceName), options);
    }

    /// <summary>Creates a YAML reader over a token source, with its own reference anchor state.</summary>
    internal static YamlReader Create(Utf8YamlTokenSource source, YamlSerializerOptions options)
    {
        var referenceReader = options.ReferenceHandling != YamlReferenceHandling.None ? new YamlReferenceReader(options.EffectiveMaxAliasExpansionNodeCount) : null;
        return new YamlReader(new YamlReaderState(source, referenceReader, options.SourceName, options.AllowAnchors, options.AllowAliases, IsJsonSchemaStrict(options), options.EffectiveMaxDepth), options);
    }

    /// <summary>Creates a YAML reader over a string payload that shares the current reader's reference anchor state.</summary>
    /// <param name="yaml">The YAML payload.</param>
    /// <returns>A new reader for <paramref name="yaml"/>.</returns>
    /// <remarks>
    /// This is intended for advanced scenarios such as polymorphic deserialization that buffers a node and needs to
    /// re-parse it while preserving anchors and aliases. The nodes of the payload are the ones of the input, so
    /// <see cref="YamlSerializerOptions.MaxInputLength"/>, <see cref="YamlSerializerOptions.MaxNodeCount"/> and
    /// <see cref="YamlSerializerOptions.MaxTagLength"/> do not apply to it again.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="yaml"/> is <see langword="null"/>.</exception>
    public YamlReader CreateReader(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);

        // The reader is usually after the node, on a token that can be the start of another collection
        var reader = Create(yaml, _state.ReferenceReader, _state.SourceName, Options, Math.Max(_state.Depth - 1, 0));
        reader._aliasExpansionBudget = AliasExpansionBudget;
        return reader;
    }

    /// <remarks>
    /// The JSON schema only resolves null, booleans, and numbers from plain scalars; any other plain scalar is an
    /// error (YAML 1.2 §10.2.2), so a string must be quoted.
    /// </remarks>
    private static bool IsJsonSchemaStrict(YamlSerializerOptions options) => options.UseSchema && options.Schema is YamlSchemaKind.Json;

    internal static YamlReader Create(string yaml, YamlReferenceReader? referenceReader, string? sourceName, YamlSerializerOptions options, int depth = 0)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        ArgumentNullException.ThrowIfNull(options);
        var parser = new Utf8YamlTokenSource(yaml, options.WrittenTextReaderOptions, sourceName);
        return new YamlReader(new YamlReaderState(parser, referenceReader, sourceName, options.AllowAnchors, options.AllowAliases, IsJsonSchemaStrict(options), options.EffectiveMaxDepth, depth), options);
    }

    /// <summary>
    /// Gets an empty set of mapping keys that compares them with <see cref="YamlReaderWriterBase.PropertyNameComparer"/>.
    /// Give it back with <see cref="ReturnPropertyNameKeySet"/> once the mapping is read, so the next mapping reuses it.
    /// </summary>
    internal HashSet<string> RentPropertyNameKeySet()
    {
        return _keySets is not null && _keySets.TryPop(out var set) ? set : new HashSet<string>(PropertyNameComparer);
    }

    /// <summary>Gets a set from <see cref="RentPropertyNameKeySet"/> that contains the keys of <paramref name="keys"/>.</summary>
    internal HashSet<string> CopyPropertyNameKeySet(HashSet<string> keys)
    {
        var set = RentPropertyNameKeySet();
        set.UnionWith(keys);
        return set;
    }

    /// <summary>
    /// Gets an empty set of mapping keys that compares them with <paramref name="comparer"/>, to find the duplicate keys
    /// of a mapping. Give it back with <see cref="ReturnKeySet"/> once the mapping is read, so the next mapping reuses it.
    /// </summary>
    /// <param name="comparer">The comparer of the keys.</param>
    /// <returns>
    /// An empty set. It comes from a pool of the reader when <paramref name="comparer"/> is the comparer of the property
    /// names: <see cref="StringComparer.OrdinalIgnoreCase"/> when <see cref="YamlSerializerOptions.PropertyNameCaseInsensitive"/>
    /// is set, and <see cref="StringComparer.Ordinal"/> otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="comparer"/> is <see langword="null"/>.</exception>
    public HashSet<string> RentKeySet(IEqualityComparer<string> comparer)
    {
        ArgumentNullException.ThrowIfNull(comparer);
        return Equals(comparer, PropertyNameComparer) ? RentPropertyNameKeySet() : new HashSet<string>(comparer);
    }

    /// <summary>Gives back a set obtained from <see cref="RentKeySet(IEqualityComparer{string})"/>. The set must not be used afterward.</summary>
    /// <param name="set">The set, or <see langword="null"/> to do nothing.</param>
    public void ReturnKeySet(HashSet<string>? set)
    {
        if (set is not null && Equals(set.Comparer, PropertyNameComparer))
        {
            ReturnPropertyNameKeySet(set);
        }
    }

    /// <summary>Gives back a set obtained from <see cref="RentPropertyNameKeySet"/>. The set must not be used afterward.</summary>
    internal void ReturnPropertyNameKeySet(HashSet<string>? set)
    {
        if (set is null || set.Count > MaxPooledKeySetCount)
            return;

        set.Clear();
        _keySets ??= new Stack<HashSet<string>>();
        _keySets.Push(set);
    }

    /// <summary>
    /// Gets or sets a value indicating whether a string scalar, such as a quoted one, is read as a number from its text even
    /// when <see cref="YamlSerializerOptions.UseSchema"/> is set, see <see cref="YamlNumberHandling.AllowReadingFromString"/>.
    /// </summary>
    internal bool ReadsNumbersFromStrings { get; set; }

    /// <summary>Gets the current token type.</summary>
    public YamlTokenType TokenType => _state.TokenType;

    /// <summary>
    /// Gets the current scalar value when <see cref="TokenType"/> is <see cref="YamlTokenType.Scalar"/>.
    /// </summary>
    public string? ScalarValue => _state.ScalarValue;

    /// <summary>
    /// Gets the current scalar style when <see cref="TokenType"/> is <see cref="YamlTokenType.Scalar"/>.
    /// </summary>
    public ScalarStyle ScalarStyle => _state.ScalarStyle;

    /// <summary>Gets the current YAML tag (when present) for the current token.</summary>
    public string? Tag => _state.Tag;

    /// <summary>Gets the current YAML anchor (when present) for the current token.</summary>
    public string? Anchor => _state.Anchor;

    /// <summary>
    /// Gets the current YAML alias when <see cref="TokenType"/> is <see cref="YamlTokenType.Alias"/>.
    /// </summary>
    public string? Alias => _state.Alias;

    /// <summary>Gets the optional source name associated with the YAML payload (for example, a file path).</summary>
    public string? SourceName => _state.SourceName;

    /// <summary>Gets the start location of the current token.</summary>
    public Mark Start => _state.Start;

    /// <summary>Gets the end location of the current token.</summary>
    public Mark End => _state.End;

    /// <summary>
    /// Gets the location of the current token. Unlike <see cref="Start"/> and <see cref="End"/>, its line and column are
    /// computed only when they are asked for, which makes it cheap to keep for an error that may never be reported.
    /// </summary>
    /// <remarks>Read the start and the end of the location before the deserialization returns, see <see cref="YamlLocation"/>.</remarks>
    public YamlLocation CurrentLocation => _state.CurrentLocation;

    /// <summary>Gets the UTF-8 bytes of the current scalar, when they are its value, without decoding it.</summary>
    internal bool TryGetRawUtf8Scalar(out ReadOnlySpan<byte> value) => _state.TryGetRawUtf8Scalar(out value);

    /// <summary>
    /// Determines whether the current scalar is known not to be a merge key from its bytes, when they are its value: such a
    /// key is not decoded to be compared with <c>&lt;&lt;</c>.
    /// </summary>
    internal bool IsNotMergeKeyText() => _state.TryGetRawUtf8Scalar(out var utf8) && !utf8.SequenceEqual("<<"u8);

    /// <summary>
    /// Gets the value of the current scalar, a mapping key, as a string that is shared with the earlier keys of the same
    /// bytes when the bytes are its value and are a short ASCII text.
    /// </summary>
    internal string GetKeyString()
    {
        if (!_state.TryGetRawUtf8Scalar(out var utf8) || utf8.Length is 0 or > MaxCachedKeyStringLength)
            return ScalarValue ?? string.Empty;

        // The keys of a document usually differ by their length or by one of these bytes. A key that is not ASCII is never
        // equal to an entry, so it is decoded each time.
        var hash = (uint)utf8.Length * 31u + utf8[0] + ((uint)utf8[^1] << 2) + ((uint)utf8[utf8.Length >> 1] << 4);
        hash ^= hash >> 5;

        _keyStrings ??= new string[KeyStringCacheSize];
        ref var entry = ref _keyStrings[hash & (KeyStringCacheSize - 1)];
        if (entry is not null && entry.Length == utf8.Length && System.Text.Ascii.Equals(utf8, entry))
            return entry;

        return entry = System.Text.Encoding.UTF8.GetString(utf8);
    }

    internal ParsingEvent? CurrentEvent => _state.CurrentEvent;

    internal YamlReferenceReader? ReferenceReader => _state.ReferenceReader;

    /// <summary>Gets the number of mappings and sequences that contain the current node.</summary>
    // The node the reader is on is already counted when it is a collection
    internal int ParentDepth => TokenType is YamlTokenType.StartMapping or YamlTokenType.StartSequence ? Math.Max(_state.Depth - 1, 0) : _state.Depth;

    /// <summary>Gets the nodes that the aliases created in the values of the document read as <see cref="YamlNode"/>, which <see cref="YamlSerializerOptions.MaxAliasExpansionNodeCount"/> limits together.</summary>
    internal YamlModelLoadContext.AliasExpansionBudget AliasExpansionBudget => _aliasExpansionBudget ??= new();

    /// <summary>
    /// Gets a value indicating whether the derived type of the current node was already selected by its type
    /// discriminator or tag.
    /// </summary>
    /// <remarks>
    /// A polymorphic type reading a node flagged by <see cref="MarkCurrentNodeDerivedTypeResolved"/> is the derived type
    /// the node explicitly named. When the node has no type discriminator or tag of its own, the polymorphic type reads
    /// the node as itself instead of selecting its default derived type or running a type classifier.
    /// </remarks>
    public bool IsCurrentNodeDerivedTypeResolved => _state.CurrentEvent is not null && ReferenceEquals(_state.CurrentEvent, _state.DerivedTypeResolvedEvent);

    /// <summary>
    /// Records that the derived type of the current node was selected by its type discriminator or tag, which
    /// polymorphic deserialization consumed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Polymorphic deserialization removes the discriminator from the node before reading it as the selected derived
    /// type. When that type is polymorphic itself, the node no longer tells it which type was selected, so without
    /// this flag it would select its own default derived type instead of itself.
    /// </para>
    /// <para>
    /// The flag only applies to the current node, not to the nodes it contains. It is intended for generated
    /// serializers and custom polymorphic converters. See <see cref="IsCurrentNodeDerivedTypeResolved"/>.
    /// </para>
    /// </remarks>
    public void MarkCurrentNodeDerivedTypeResolved()
    {
        _state.DerivedTypeResolvedEvent = _state.CurrentEvent;
    }

    /// <summary>
    /// Moves to the start of an empty mapping when the current node is an empty plain scalar with one of the tags, such as
    /// <c language="yaml">- !circle</c>, which is then read as <c language="yaml">- !circle {}</c>.
    /// </summary>
    /// <param name="tags">The tags that select a type.</param>
    /// <returns><see langword="true"/> when the reader is on the start of the mapping, which has the tag and the anchor of the scalar; otherwise, <see langword="false"/>.</returns>
    /// <remarks>It is intended for generated serializers and custom polymorphic converters.</remarks>
    public bool TryExpandEmptyTaggedNode(params ReadOnlySpan<string> tags)
    {
        if (!IsEmptyTaggedScalar || !tags.Contains(Tag))
            return false;

        ExpandEmptyTaggedScalar();
        return true;
    }

    /// <summary>Gets a value indicating whether the current node is a tag without content.</summary>
    internal bool IsEmptyTaggedScalar => TokenType is YamlTokenType.Scalar && Tag is not null && ScalarStyle is ScalarStyle.Any or ScalarStyle.Plain && string.IsNullOrEmpty(ScalarValue);

    internal void ExpandEmptyTaggedScalar() => _state.ExpandEmptyScalar();

    /// <summary>Attempts to resolve the current alias token into an anchored object value.</summary>
    /// <param name="value">When successful, receives the resolved anchored object.</param>
    /// <returns>
    /// <see langword="true"/> when the current token is an alias whose anchored node has a value; the reader is then
    /// positioned after the alias. Otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// The anchored mapping or sequence has no value when it was skipped, such as the value of a key that matches no
    /// member. The reader then moves to a copy of the node, for the converter to read it as if it was written instead of
    /// the alias, and the method returns <see langword="false"/>. The next aliases to the node give the value that the
    /// converter registers. The copied nodes count towards <see cref="YamlSerializerOptions.MaxAliasExpansionNodeCount"/>
    /// and <see cref="YamlSerializerOptions.MaxDepth"/>.
    /// </remarks>
    /// <exception cref="YamlException">The alias is unknown, or exceeds the alias expansion limit.</exception>
    public bool TryReadAlias(out object? value)
    {
        // Most nodes are not aliases: the check stays small enough to be inlined in the converters
        if (TokenType != YamlTokenType.Alias || _state.ReferenceReader is null)
        {
            value = null;
            return false;
        }

        return TryReadAliasCore(out value);
    }

    private bool TryReadAliasCore(out object? value)
    {
        var alias = Alias;
        if (alias is null)
        {
            throw new YamlException(SourceName, Start, End, "Alias token did not provide an alias value.");
        }

        try
        {
            if (!_state.ReferenceReader!.TryResolve(alias, _state.GetAliasedNode(alias), out value))
            {
                _state.Replay(_state.GetAliasedNodeEvents(alias, _state.GetAliasedNode(alias), requiresMapping: false), keepsAnchors: true);
                return false;
            }
        }
        catch (InvalidOperationException exception)
        {
            throw new YamlException(SourceName, Start, End, exception.Message, exception);
        }

        Read();
        return true;
    }

    /// <summary>Replays the mapping node the current alias refers to, so that it can be read again as a new node.</summary>
    /// <returns>
    /// <see langword="true"/> when the current token is an alias and reference handling is enabled: the reader is then
    /// positioned on the start of a copy of the anchored mapping node. <see langword="false"/> otherwise, and the reader
    /// does not move.
    /// </returns>
    /// <remarks>
    /// <para>
    /// This is how a merge key (<c>&lt;&lt;: *defaults</c>) reads its alias: the merge copies the entries of the anchored
    /// mapping node, as they appear in the document, and not the members of the value that node was deserialized into.
    /// </para>
    /// <para>
    /// The copy is read like the original node, except that the anchors it contains are not defined again. An alias it
    /// contains still refers to the value its anchor was deserialized into. The replayed nodes count towards
    /// <see cref="YamlSerializerOptions.MaxAliasExpansionNodeCount"/>, and their nesting towards
    /// <see cref="YamlSerializerOptions.MaxDepth"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="YamlException">
    /// The alias is unknown, does not refer to a mapping, refers to a mapping that contains it, or exceeds the alias
    /// expansion limit.
    /// </exception>
    public bool TryReplayMappingAlias() => TryReplayAlias(requiresMapping: true, mergeKeyComparer: null);

    /// <summary>Replays the mapping or sequence node the current alias refers to, so that it can be read again as a new node.</summary>
    /// <returns>
    /// <see langword="true"/> when the current token is an alias and reference handling is enabled: the reader is then
    /// positioned on the start of a copy of the anchored node. <see langword="false"/> otherwise, and the reader does not
    /// move.
    /// </returns>
    /// <remarks>
    /// This is how an alias fills an existing object or collection that cannot be replaced by the value of the anchored
    /// node, such as the value of a read-only member. See <see cref="TryReplayMappingAlias"/> for how the copy is read.
    /// </remarks>
    /// <exception cref="YamlException">
    /// The alias is unknown, refers to a node that contains it, or exceeds the alias expansion limit.
    /// </exception>
    public bool TryReplayAlias() => TryReplayAlias(requiresMapping: false, mergeKeyComparer: null);

    private bool TryReplayAlias(bool requiresMapping, IEqualityComparer<string>? mergeKeyComparer)
    {
        if (TokenType != YamlTokenType.Alias || _state.ReferenceReader is null)
        {
            return false;
        }

        var alias = Alias ?? throw new YamlException(SourceName, Start, End, "Alias token did not provide an alias value.");
        var node = _state.GetAliasedNode(alias);
        if (mergeKeyComparer is not null && node is { IsMapping: true, IsComplete: true, HasMergeKeys: true } && _state.TryReplayExpandedAlias(node, mergeKeyComparer))
            return true;

        IReadOnlyList<ParsingEvent> events;
        try
        {
            events = _state.GetAliasedNodeEvents(alias, node, requiresMapping);
        }
        catch (InvalidOperationException exception)
        {
            throw new YamlException(SourceName, Start, End, exception.Message, exception);
        }

        _state.Replay(events, keepsAnchors: false);
        return true;
    }

    /// <summary>
    /// Reads the current alias, of a merge key, as the dictionary that its mapping was already read into, when reading the
    /// mapping again would give the same entries: the reader is then after the alias. Otherwise, it does not move.
    /// </summary>
    /// <param name="dictionary">When successful, receives the dictionary that <see cref="CompleteMergedAlias"/> was called with.</param>
    /// <remarks>
    /// Without it, a mapping that merges a mapping that merges another one, and so on, is read again with all of them for
    /// each alias. The replayed nodes and their depth count towards the limits as if the mapping was read.
    /// </remarks>
    internal bool TryReadMergedAlias<TDictionary>([NotNullWhen(true)] out TDictionary? dictionary)
        where TDictionary : class
        => TryReadMergedAlias(typeof(TDictionary), out dictionary);

    private bool TryReadMergedAlias<TDictionary>(object reader, [NotNullWhen(true)] out TDictionary? dictionary)
        where TDictionary : class
    {
        dictionary = ReadsNumbersFromStrings ? null : _state.TryReadMergedAlias(reader) as TDictionary;
        return dictionary is not null;
    }

    /// <summary>
    /// Reads the mapping that the current alias of a merge key (<c>&lt;&lt;: *defaults</c>) refers to as a dictionary, once for
    /// all the merge keys that refer to it.
    /// </summary>
    /// <typeparam name="TDictionary">The type of the dictionary.</typeparam>
    /// <typeparam name="TValue">The type of the values of the dictionary.</typeparam>
    /// <typeparam name="TState">The type of <paramref name="state"/>.</typeparam>
    /// <param name="state">The argument of <paramref name="read"/>.</param>
    /// <param name="read">
    /// The delegate that reads the current mapping. It must always be the same instance: a mapping that another one read is
    /// read again.
    /// </param>
    /// <param name="dictionary">
    /// When successful, receives the dictionary, which must not be changed nor given to the user: other merge keys copy its
    /// entries too.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the reader is after the alias. <see langword="false"/> when the reader did not move, because
    /// it is not on an alias, reference handling is not enabled, or the values of the dictionary cannot be shared: use
    /// <see cref="TryReplayMappingAlias"/>.
    /// </returns>
    /// <remarks>
    /// It is intended for generated serializers. The result is the same as reading the mapping again for each alias, with the
    /// same errors, and the nodes of the mapping count towards the same limits.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="read"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">
    /// The alias is unknown, does not refer to a mapping, refers to a mapping that contains it, or exceeds the alias
    /// expansion limit.
    /// </exception>
    public bool TryReadMergedAlias<TDictionary, TValue, TState>(TState state, Func<YamlReader, TState, TDictionary?> read, out TDictionary? dictionary)
        where TDictionary : class, IEnumerable<KeyValuePair<string, TValue>>
    {
        ArgumentNullException.ThrowIfNull(read);
        dictionary = null;
        if (TokenType != YamlTokenType.Alias || _state.ReferenceReader is null || !YamlMergedValues.CanShareGenerated<TDictionary, TValue>(this))
            return false;

        if (TryReadMergedAlias(read, out dictionary))
            return true;

        var reading = StartMergedAlias();
        TryReplayMappingAlias();
        dictionary = read(this, state);
        if (dictionary is { } merged && YamlMergedValues.AreImmutable(merged))
        {
            CompleteMergedAlias(reading, read, merged, merged.Count());
        }
        else
        {
            CancelMergedAlias(reading);
        }

        return true;
    }

    /// <summary>Prepares <see cref="CompleteMergedAlias"/>, before the mapping of the current alias is read.</summary>
    internal MergedAliasReading StartMergedAlias() => _state.StartMergedAlias();

    /// <summary>Keeps the dictionary that the mapping of an alias was read into, for <see cref="TryReadMergedAlias{TDictionary}(out TDictionary)"/>.</summary>
    /// <param name="reading">The value that <see cref="StartMergedAlias"/> returned when the reader was on the alias.</param>
    /// <param name="reader">What the mapping was read with: the type to ask for in <see cref="TryReadMergedAlias{TDictionary}(out TDictionary)"/>, or a delegate.</param>
    /// <param name="dictionary">The dictionary, which must not change, and whose values must be immutable and only depend on the nodes of the mapping.</param>
    /// <param name="entryCount">The number of entries of the dictionary.</param>
    internal void CompleteMergedAlias(MergedAliasReading reading, object reader, object dictionary, int entryCount)
    {
        if (ReadsNumbersFromStrings)
        {
            CancelMergedAlias(reading);
            return;
        }

        _state.CompleteMergedAlias(reading, reader, dictionary, entryCount);
    }

    /// <summary>Ends the reading of a mapping whose dictionary cannot be shared.</summary>
    internal void CancelMergedAlias(MergedAliasReading reading) => _state.CancelMergedAlias(reading);

    /// <summary>
    /// Replays the mapping node the current alias of a merge key refers to, as <see cref="TryReplayMappingAlias"/> does, for an
    /// object that reads the entries into its members: when <see cref="IsMergedMappingExpanded"/> is <see langword="true"/>,
    /// the merge keys of the mapping are replaced with the entries that they provide.
    /// </summary>
    /// <param name="keyComparer">The comparer of the keys of the object.</param>
    /// <returns>
    /// <see langword="true"/> when the current token is an alias and reference handling is enabled: the reader is then
    /// positioned on the start of the mapping. <see langword="false"/> otherwise, and the reader does not move.
    /// </returns>
    /// <remarks>
    /// <para>
    /// It is intended for generated serializers. The entries of an expanded mapping are in the order in which the mapping provides them. A key is
    /// repeated when the mapping replaces the value that one of its merge keys provided: the last one is the value of the
    /// key, unless the object already had the key before the merge.
    /// </para>
    /// <para>The nodes of all the mappings, and their nesting, count towards the limits as if they were replayed.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="keyComparer"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">
    /// The alias is unknown, does not refer to a mapping, refers to a mapping that contains it, or exceeds the alias
    /// expansion limit.
    /// </exception>
    public bool TryReplayMergedMappingAlias(IEqualityComparer<string> keyComparer)
    {
        ArgumentNullException.ThrowIfNull(keyComparer);
        return TryReplayAlias(requiresMapping: true, keyComparer);
    }

    /// <summary>
    /// Gets a value indicating whether the reader is on the start of a mapping that
    /// <see cref="TryReplayMergedMappingAlias"/> replays with the entries that its merge keys provide instead of these keys.
    /// </summary>
    public bool IsMergedMappingExpanded => _state.IsMergedMappingExpanded;

    /// <summary>Registers an anchored value for later alias resolution.</summary>
    /// <param name="anchor">The anchor name, without the <c>&amp;</c> prefix.</param>
    /// <param name="value">The anchored value instance.</param>
    public void RegisterAnchor(string anchor, object value)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(value);

        _state.ReferenceReader?.Register(anchor, value);
    }

    /// <summary>
    /// Creates the array of the sequence the reader is on and registers it for its anchor, so that the elements can refer to
    /// the array that contains them. Call <see cref="CompleteArray"/> once the elements are read.
    /// </summary>
    /// <typeparam name="T">The type of the elements.</typeparam>
    /// <returns>
    /// The array, with the default value for each element, or <see langword="null"/> when the sequence has no anchor or when
    /// references are not preserved: no alias can refer to the array.
    /// </returns>
    /// <remarks>The items are counted by reading the sequence ahead. The reader does not move.</remarks>
    /// <exception cref="InvalidOperationException">The reader is not positioned on the start of a sequence.</exception>
    public T[]? CreateAnchoredArray<T>()
    {
        var anchor = Anchor;
        if (anchor is null || !_state.ResolvesAliases)
            return null;

        var array = new T[_state.CountSequenceItems()];
        _state.ReferenceReader!.Register(anchor, array);
        return array;
    }

    /// <summary>Gets the array of the elements of a sequence, once they are read.</summary>
    /// <typeparam name="T">The type of the elements.</typeparam>
    /// <param name="elements">The elements of the sequence.</param>
    /// <param name="array">The array that <see cref="CreateAnchoredArray"/> returned, which is filled, or <see langword="null"/> to create an array.</param>
    /// <returns>The array that contains the elements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="elements"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">The number of elements is not the length of <paramref name="array"/>: a converter did not read exactly one node.</exception>
    public T[] CompleteArray<T>(ICollection<T> elements, T[]? array)
    {
        ArgumentNullException.ThrowIfNull(elements);
        if (array is null)
            return [.. elements];

        if (array.Length != elements.Count)
        {
            throw new YamlException(SourceName, Start, End, FormattableString.Invariant($"The sequence has {array.Length} items, but {elements.Count} elements were read. A converter must read exactly one node."));
        }

        elements.CopyTo(array, 0);
        return array;
    }

    /// <summary>Buffers the current YAML node to a string while optionally extracting a discriminator value from the root mapping.</summary>
    /// <param name="reader">The reader positioned at the start of the node.</param>
    /// <param name="discriminatorPropertyName">The mapping key name to treat as a discriminator.</param>
    /// <param name="discriminatorValue">Receives the discriminator scalar value when present on the root mapping.</param>
    /// <returns>The buffered YAML for the node.</returns>
    /// <remarks>
    /// This method consumes the buffered node from <paramref name="reader"/> and advances it past the node.
    /// A tag that is neither a local tag nor a URI, such as <c>tag.com,2000:foo</c>, can only be written with a handle: the
    /// buffered YAML then starts with the <c>%TAG</c> directives that declare the handles and with <c>---</c>.
    /// It is primarily used by polymorphic deserialization implementations.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> or <paramref name="discriminatorPropertyName"/> is <see langword="null"/>.</exception>
    public static string BufferCurrentNodeToStringAndFindDiscriminator(
        YamlReader reader,
        string discriminatorPropertyName,
        out string? discriminatorValue)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(discriminatorPropertyName);

        var comparer = reader.Options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        discriminatorValue = null;

        var builder = new StringBuilder();
        var yamlWriter = CreateBufferWriter(builder, reader.Options);

        WriteBufferedNode(reader, yamlWriter, comparer, discriminatorPropertyName, isRootMapping: true, removeDiscriminator: false, removeRootTag: false, ref discriminatorValue);
        return GetBufferedText(builder, yamlWriter);
    }

    /// <summary>
    /// Buffers the current YAML node to a string, extracting the type discriminator of the root mapping and removing it,
    /// along with the tag of the root mapping when requested, from the buffered YAML.
    /// </summary>
    /// <param name="reader">The reader positioned at the start of the node.</param>
    /// <param name="discriminatorPropertyName">
    /// The mapping key holding the discriminator, or <see langword="null"/> to keep every entry of the root mapping.
    /// </param>
    /// <param name="removeTag">Whether the tag of the root mapping is removed from the buffered YAML.</param>
    /// <param name="discriminatorValue">Receives the discriminator scalar value when present on the root mapping.</param>
    /// <returns>The buffered YAML for the node, without its type discriminator.</returns>
    /// <remarks>
    /// Polymorphic deserialization consumes the type discriminator to select the type to deserialize, so the selected
    /// type must not see it again: it is not a member of that type, and a type that is itself polymorphic would try to
    /// resolve it against its own derived types. Only the first matching entry of the root mapping is removed.
    /// This method consumes the buffered node from <paramref name="reader"/> and advances it past the node.
    /// A tag that is neither a local tag nor a URI, such as <c>tag.com,2000:foo</c>, can only be written with a handle: the
    /// buffered YAML then starts with the <c>%TAG</c> directives that declare the handles and with <c>---</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static string BufferCurrentNodeToStringAndRemoveDiscriminator(
        YamlReader reader,
        string? discriminatorPropertyName,
        bool removeTag,
        out string? discriminatorValue)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var comparer = reader.Options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        discriminatorValue = null;

        var builder = new StringBuilder();
        var yamlWriter = CreateBufferWriter(builder, reader.Options);

        WriteBufferedNode(
            reader,
            yamlWriter,
            comparer,
            discriminatorPropertyName ?? string.Empty,
            isRootMapping: discriminatorPropertyName is not null,
            removeDiscriminator: true,
            removeRootTag: removeTag,
            ref discriminatorValue);
        return GetBufferedText(builder, yamlWriter);
    }

    /// <summary>
    /// Buffers the current YAML node, extracting the type discriminator of the root mapping and removing it, along with the
    /// tag of the root mapping when requested, and returns a reader that reads the node again.
    /// </summary>
    /// <param name="discriminatorPropertyName">
    /// The mapping key holding the discriminator, or <see langword="null"/> to keep every entry of the root mapping.
    /// </param>
    /// <param name="removeTag">Whether the tag of the root mapping is removed from the buffered node.</param>
    /// <param name="discriminatorValue">Receives the discriminator scalar value when present on the root mapping.</param>
    /// <returns>
    /// A reader over the node, without its type discriminator, which shares the reference anchor state of this reader and
    /// reports the positions of the node in its document. Call <see cref="Read"/> on it to position it on the first token
    /// of the node.
    /// </returns>
    /// <remarks>
    /// <para>
    /// This method consumes the node from this reader and advances it past the node. It is what polymorphic
    /// deserialization uses to read a value once its type is known: the events of the node are kept and read again, so
    /// that the node is neither written back to text nor parsed a second time, as it is by
    /// <see cref="BufferCurrentNodeToStringAndRemoveDiscriminator"/> followed by <see cref="CreateReader"/>, and an error
    /// in the value is reported at its position in the document.
    /// </para>
    /// <para>
    /// The selected type must not see the type discriminator again: it is not a member of that type, and a type that is
    /// itself polymorphic would try to resolve it against its own derived types. Only the first matching entry of the root
    /// mapping is removed. <see cref="YamlTypeClassification.ClassifyBufferedNode(YamlReader, YamlTypeClassifierContext)"/>
    /// runs a classifier on the returned reader.
    /// </para>
    /// </remarks>
    /// <exception cref="YamlException">The reader is not at the start of a node, or the value of the discriminator key is not a scalar.</exception>
    public YamlReader BufferCurrentNodeAndRemoveDiscriminator(string? discriminatorPropertyName, bool removeTag, out string? discriminatorValue)
    {
        var comparer = Options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        discriminatorValue = null;

        var parentDepth = ParentDepth;

        // A node inside a buffered node is a part of its events: they are not copied again at each level
        if (_state.TryGetCurrentRecordedMapping(out var recorded))
        {
            return CreateRecordedNodeReader(SliceRecordedMapping(recorded with { ParentDepth = parentDepth }, comparer, discriminatorPropertyName, removeTag, ref discriminatorValue));
        }

        var node = new RecordedNode(new RecordedEvents(new List<ParsingEvent>(Math.Max(_recordedEventCount, 4)))) { ParentDepth = parentDepth };
        RecordBufferedNode(node, comparer, discriminatorPropertyName, removeTag, ref discriminatorValue);
        node.End = node.Recording.Events.Count;
        _recordedEventCount = node.End;
        return CreateRecordedNodeReader(node);
    }

    /// <summary>
    /// Gets the part of a buffered node that contains the current mapping, without its type discriminator and, when
    /// requested, its tag, and advances past the mapping. Only the entries of the mapping are visited, not their content.
    /// </summary>
    private RecordedNode SliceRecordedMapping(RecordedNode node, StringComparer keyComparer, string? discriminatorPropertyName, bool removeTag, ref string? discriminatorValue)
    {
        var events = node.Recording.Events;
        var skippedEntry = -1;
        var index = node.Start + 1;
        while (discriminatorPropertyName is not null && events[index] is not MappingEnd)
        {
            // An entry that an enclosing polymorphic type removed, in this same mapping
            if (node.IsSkippedEntry(index))
            {
                index += 2;
                continue;
            }

            if (events[index] is Scalar key && keyComparer.Equals(key.Value, discriminatorPropertyName))
            {
                if (events[index + 1] is not Scalar discriminator)
                {
                    _state.MoveInRecordedNode(index + 1);
                    throw YamlThrowHelper.ThrowExpectedDiscriminatorScalar(this, discriminatorPropertyName);
                }

                discriminatorValue = discriminator.Value;
                skippedEntry = index;
                break;
            }

            index = node.Recording.GetEnd(node.Recording.GetEnd(index));
        }

        var root = node.Root;
        if (removeTag && root is { Tag: not null })
        {
            var untaggedRoot = CreateUntaggedMappingStart(root);
            _state.ReferenceReader?.ReplaceNode(root, untaggedRoot);
            root = untaggedRoot;
        }

        _state.LeaveRecordedMapping(node.End);
        return node with
        {
            Root = root,
            SkippedEntries = skippedEntry < 0 ? node.SkippedEntries : [.. node.SkippedEntries, skippedEntry],
        };
    }

    private static MappingStart CreateUntaggedMappingStart(MappingStart mappingStart)
        => new(mappingStart.Anchor, tag: null, isImplicit: true, mappingStart.Style, mappingStart.Start, mappingStart.End) { IsTagResolved = true };

    /// <summary>Creates a reader that reads the events of a node again, sharing the reference anchor state of this reader.</summary>
    private YamlReader CreateRecordedNodeReader(RecordedNode node)
    {
        var state = new YamlReaderState(node, _state.ReferenceReader, _state.SourceName, Options.AllowAnchors, Options.AllowAliases, IsJsonSchemaStrict(Options), Options.EffectiveMaxDepth);
        return new YamlReader(state, Options) { _recordedNode = node, _aliasExpansionBudget = AliasExpansionBudget };
    }

    /// <summary>
    /// Creates a reader that reads the node of a reader returned by <see cref="BufferCurrentNodeAndRemoveDiscriminator"/>
    /// from its start, wherever that reader is: a classifier reads it without moving the reader of the value.
    /// </summary>
    /// <returns>The reader, or <see langword="null"/> when this reader was not returned by <see cref="BufferCurrentNodeAndRemoveDiscriminator"/>.</returns>
    internal YamlReader? CreateBufferedNodeReader() => _recordedNode is null ? null : CreateRecordedNodeReader(_recordedNode);

    /// <summary>
    /// Reads the current node to its end and keeps its events, without the type discriminator of its root mapping and,
    /// when requested, the tag of that mapping.
    /// </summary>
    /// <remarks>
    /// The anchors of the node are kept: the reader of the events declares them again, as the reader of the node written
    /// back to text does. An alias that this reader gives as the scalar it refers to is kept as that scalar, so that it
    /// does not resolve to a node of the same anchor that comes after it.
    /// </remarks>
    private void RecordBufferedNode(RecordedNode node, StringComparer keyComparer, string? discriminatorPropertyName, bool removeTag, ref string? discriminatorValue)
    {
        // The entries of the root mapping are the nodes at depth 1, a key then its value: a scalar or an alias is a node by
        // itself, and a mapping or a sequence is one once the depth is back to 1.
        if (TokenType is not (YamlTokenType.Scalar or YamlTokenType.Alias or YamlTokenType.StartMapping or YamlTokenType.StartSequence))
        {
            throw YamlThrowHelper.ThrowUnexpectedToken(this);
        }

        var events = node.Recording.Events;
        var referenceReader = _state.ReferenceReader;
        var isRootMapping = TokenType == YamlTokenType.StartMapping;
        var findsDiscriminator = isRootMapping && discriminatorPropertyName is not null;
        var isKey = false;
        var depth = 0;
        do
        {
            var tokenType = TokenType;
            if (findsDiscriminator && isKey && depth == 1 && discriminatorValue is null && tokenType == YamlTokenType.Scalar && keyComparer.Equals(ScalarValue ?? string.Empty, discriminatorPropertyName))
            {
                // The discriminator entry is consumed: neither its key nor its value is kept
                Read();
                if (TokenType != YamlTokenType.Scalar)
                {
                    throw YamlThrowHelper.ThrowExpectedDiscriminatorScalar(this, discriminatorPropertyName!);
                }

                discriminatorValue = ScalarValue ?? string.Empty;
                Read();
                continue;
            }

            var parsingEvent = _state.CurrentEvent!;
            switch (tokenType)
            {
                case YamlTokenType.Scalar:
                    if (parsingEvent is AnchorAlias)
                    {
                        // An alias given as the scalar it refers to
                        parsingEvent = CreateAliasedScalarEvent();
                    }

                    break;

                case YamlTokenType.Alias:
                    break;

                case YamlTokenType.StartMapping:
                    if (depth == 0 && removeTag && parsingEvent is MappingStart { Tag: not null } mappingStart)
                    {
                        parsingEvent = CreateUntaggedMappingStart(mappingStart);
                        referenceReader?.ReplaceNode(mappingStart, parsingEvent);
                    }

                    depth++;
                    break;

                case YamlTokenType.StartSequence:
                    depth++;
                    break;

                case YamlTokenType.EndMapping:
                case YamlTokenType.EndSequence:
                    depth--;
                    break;

                default:
                    throw YamlThrowHelper.ThrowUnexpectedToken(this);
            }

            if (referenceReader is not null && tokenType == YamlTokenType.Alias)
            {
                // The anchors that follow the node are read before the node is read again: an alias of the node that is
                // replayed, such as the one of a merge key, reads the node it refers to here
                (node.Recording.Aliases ??= []).Add(new RecordedAlias(events.Count, _state.GetAliasedNode(Alias!)));
            }

            events.Add(parsingEvent);
            if (isRootMapping && depth == 1)
            {
                // The start of the root mapping is followed by its first key; any other node at this depth just ended.
                isKey = tokenType == YamlTokenType.StartMapping || !isKey;
            }

            Read();
        }
        while (depth > 0);
    }

    private Scalar CreateAliasedScalarEvent()
    {
        var tag = Tag;
        var style = ScalarStyle;
        var isPlainImplicit = (style is ScalarStyle.Plain && tag is null) || tag == Constants.DefaultHandle;
        return new Scalar(anchor: null, tag, ScalarValue ?? string.Empty, style, isPlainImplicit, isQuotedImplicit: !isPlainImplicit && tag is null, Start, End) { IsTagResolved = true };
    }

    /// <summary>Buffers the current YAML node to a string.</summary>
    /// <param name="reader">The reader positioned at the start of the node.</param>
    /// <returns>The buffered YAML for the node.</returns>
    /// <remarks>
    /// This method consumes the buffered node from <paramref name="reader"/> and advances it past the node.
    /// A tag that is neither a local tag nor a URI, such as <c>tag.com,2000:foo</c>, can only be written with a handle: the
    /// buffered YAML then starts with the <c>%TAG</c> directives that declare the handles and with <c>---</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static string BufferCurrentNodeToString(YamlReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var builder = new StringBuilder();
        var yamlWriter = CreateBufferWriter(builder, reader.Options);

        string? unused = null;
        WriteBufferedNode(reader, yamlWriter, StringComparer.Ordinal, discriminatorPropertyName: string.Empty, isRootMapping: false, removeDiscriminator: false, removeRootTag: false, ref unused);
        return GetBufferedText(builder, yamlWriter);
    }

    /// <summary>Advances to the next token.</summary>
    public bool Read() => _state.Read();

    /// <summary>Skips the current node and any nested content.</summary>
    public void Skip() => _state.Skip();

    /// <summary>
    /// Ensures the current token is <see cref="YamlTokenType.Scalar"/> and returns its value.
    /// </summary>
    /// <exception cref="YamlException">The current token is not a scalar.</exception>
    public string GetScalarValue()
    {
        if (TokenType != YamlTokenType.Scalar)
        {
            throw new YamlException(SourceName, Start, End, $"Expected a scalar token but found '{TokenType}'.");
        }

        return ScalarValue ?? string.Empty;
    }

    /// <summary>
    /// Ensures the current token is <see cref="YamlTokenType.Scalar"/> and returns its value, as the string instance of
    /// <paramref name="knownValues"/> that is equal to it when there is one, so that a mapping key that names a member does
    /// not allocate a string.
    /// </summary>
    /// <param name="knownValues">The values to reuse, such as the names of the members of a type.</param>
    /// <exception cref="YamlException">The current token is not a scalar.</exception>
    public string GetScalarValue(ReadOnlySpan<string> knownValues)
    {
        if (_state.TryGetRawUtf8Scalar(out var raw))
        {
            foreach (var knownValue in knownValues)
            {
                if (knownValue.Length == raw.Length && Ascii.Equals(raw, knownValue))
                    return knownValue;
            }

            // The bytes are the value: ASCII bytes that match no known value are a value that is not one of them
            if (Ascii.IsValid(raw))
                return GetScalarValue();
        }

        // A key with escapes, quotes that change it, or other characters than ASCII is decoded first
        var value = GetScalarValue();
        foreach (var knownValue in knownValues)
        {
            if (string.Equals(knownValue, value, StringComparison.Ordinal))
                return knownValue;
        }

        return value;
    }

    /// <summary>Creates the writer that copies a node, so that every scalar of the copy resolves as it did in the source.</summary>
    /// <remarks>
    /// Scalars keep their style, which is what tells a quoted <c>"42"</c> from the number <c>42</c>. The copy is always
    /// written in the block style, which can keep more scalars plain than the flow style.
    /// </remarks>
    private static YamlWriter CreateBufferWriter(StringBuilder builder, YamlSerializerOptions options)
        => new(builder, options, forceBlockStyle: true);

    /// <summary>Gets the text of a buffered node, after the %TAG directives of its tags that have no verbatim form.</summary>
    private static string GetBufferedText(StringBuilder builder, YamlWriter writer)
    {
        var directives = writer.GetTagDirectivesText();
        return directives is null ? builder.ToString() : directives + builder.ToString();
    }

    private static void WriteBufferedNode(
        YamlReader reader,
        YamlWriter writer,
        StringComparer keyComparer,
        string discriminatorPropertyName,
        bool isRootMapping,
        bool removeDiscriminator,
        bool removeRootTag,
        ref string? discriminatorValue)
    {
        switch (reader.TokenType)
        {
            case YamlTokenType.Scalar:
                if (reader.Anchor is not null)
                {
                    writer.WriteAnchor(reader.Anchor);
                }

                if (reader.Tag is not null)
                {
                    writer.WriteResolvedTag(reader.Tag);
                }

                writer.WriteScalar(reader.ScalarValue ?? string.Empty, reader.ScalarStyle);
                reader.Read();
                return;

            case YamlTokenType.Alias:
                writer.WriteAlias(reader.Alias ?? throw new InvalidOperationException("Alias token did not provide an alias value."));
                reader.Read();
                return;

            case YamlTokenType.StartSequence:
                if (reader.Anchor is not null)
                {
                    writer.WriteAnchor(reader.Anchor);
                }

                if (reader.Tag is not null)
                {
                    writer.WriteResolvedTag(reader.Tag);
                }

                writer.WriteStartSequence();
                reader.Read();
                while (reader.TokenType != YamlTokenType.EndSequence)
                {
                    WriteBufferedNode(reader, writer, keyComparer, discriminatorPropertyName, isRootMapping: false, removeDiscriminator: false, removeRootTag: false, ref discriminatorValue);
                }
                writer.WriteEndSequence();
                reader.Read();
                return;

            case YamlTokenType.StartMapping:
                if (reader.Anchor is not null)
                {
                    writer.WriteAnchor(reader.Anchor);
                }

                if (reader.Tag is not null && !removeRootTag)
                {
                    writer.WriteResolvedTag(reader.Tag);
                }

                writer.WriteStartMapping();
                reader.Read();
                while (reader.TokenType != YamlTokenType.EndMapping)
                {
                    if (reader.TokenType != YamlTokenType.Scalar)
                    {
                        throw YamlThrowHelper.ThrowExpectedScalarKey(reader);
                    }

                    var keyAnchor = reader.Anchor;
                    var keyTag = reader.Tag;
                    var key = reader.ScalarValue ?? string.Empty;
                    var keyStyle = reader.ScalarStyle;
                    reader.Read();

                    if (isRootMapping && discriminatorValue is null && keyComparer.Equals(key, discriminatorPropertyName))
                    {
                        if (reader.TokenType != YamlTokenType.Scalar)
                        {
                            throw YamlThrowHelper.ThrowExpectedDiscriminatorScalar(reader, discriminatorPropertyName);
                        }

                        discriminatorValue = reader.ScalarValue ?? string.Empty;
                        if (removeDiscriminator)
                        {
                            reader.Read();
                            continue;
                        }
                    }

                    // The properties of a removed key are not the ones of the next key
                    if (keyAnchor is not null)
                    {
                        writer.WriteAnchor(keyAnchor);
                    }

                    if (keyTag is not null)
                    {
                        writer.WriteResolvedTag(keyTag);
                    }

                    writer.WritePropertyName(key, keyStyle);

                    WriteBufferedNode(reader, writer, keyComparer, discriminatorPropertyName, isRootMapping: false, removeDiscriminator: false, removeRootTag: false, ref discriminatorValue);
                }
                writer.WriteEndMapping();
                reader.Read();
                return;

            default:
                throw YamlThrowHelper.ThrowUnexpectedToken(reader);
        }
    }

    internal sealed class YamlReaderState
    {
        // A reader of recorded events has no source: see Source
        private readonly Utf8YamlTokenSource? _source;
        private readonly bool _allowAnchors;
        private readonly bool _allowAliases;
        private readonly bool _jsonSchemaStrict;
        private readonly bool _recordMappings;
        private readonly int _maxDepth;

        // The greatest depth since StartMergedAlias
        private int _deepest;
        private Stack<ReplayFrame>? _replays;

        // The start of the mapping replayed last, when its merge keys were replaced with the entries they provide
        private ParsingEvent? _expandedMapping;

        // The alias event of a buffered node read last, and the mapping or sequence it referred to when the node was read
        private ParsingEvent? _bufferedAlias;
        private YamlReferenceReader.NodeRecording? _bufferedAliasedNode;

        // The events that were read to count the items of a sequence, before their turn, and the counts
        private Queue<ParsingEvent>? _readAhead;
        private Dictionary<ParsingEvent, int>? _sequenceItemCounts;

        // The current token comes from the source; its value, its location and its event are created when asked for
        private bool _fromSource;
        private string? _scalarValue;
        private Mark _start = Mark.Empty;
        private Mark _end = Mark.Empty;
        private ParsingEvent? _currentEvent;

        public YamlReaderState(Utf8YamlTokenSource source, YamlReferenceReader? referenceReader, string? sourceName, bool allowAnchors = true, bool allowAliases = true, bool jsonSchemaStrict = false, int maxDepth = int.MaxValue, int depth = 0)
        {
            _maxDepth = maxDepth;
            Depth = depth;
            _jsonSchemaStrict = jsonSchemaStrict;
            _source = source;
            TokenType = YamlTokenType.None;
            ReferenceReader = referenceReader;
            SourceName = sourceName;
            _allowAnchors = allowAnchors;
            _allowAliases = allowAliases;
            _recordMappings = referenceReader is not null && allowAliases;
        }

        /// <summary>Creates the state of a reader that reads the events of a node, which declare their anchors again.</summary>
        public YamlReaderState(RecordedNode node, YamlReferenceReader? referenceReader, string? sourceName, bool allowAnchors, bool allowAliases, bool jsonSchemaStrict, int maxDepth)
        {
            _maxDepth = maxDepth;
            Depth = node.ParentDepth;
            _jsonSchemaStrict = jsonSchemaStrict;
            TokenType = YamlTokenType.None;
            ReferenceReader = referenceReader;
            SourceName = sourceName;
            _allowAnchors = allowAnchors;
            _allowAliases = allowAliases;
            _recordMappings = referenceReader is not null && allowAliases;
            _replays = new Stack<ReplayFrame>();
            _replays.Push(new ReplayFrame(node));
        }

        // The source of the current token when it comes from the source, which a reader of recorded events never reads
        private Utf8YamlTokenSource Source => _source!;

        /// <summary>Gets the mapping or the sequence the alias of the current token refers to.</summary>
        /// <remarks>
        /// The alias of a buffered node refers to the node it referred to when the buffered node was read, not to a node with the
        /// same anchor that follows the node, which may be read before the node is read again.
        /// </remarks>
        public YamlReferenceReader.NodeRecording? GetAliasedNode(string alias)
            => IsBufferedAlias ? _bufferedAliasedNode : ReferenceReader!.GetNodeAnchor(alias);

        /// <summary>Gets the recorded events of the node the alias of the current token refers to.</summary>
        /// <exception cref="InvalidOperationException">See <see cref="YamlReferenceReader.GetEvents"/>.</exception>
        public IReadOnlyList<ParsingEvent> GetAliasedNodeEvents(string alias, YamlReferenceReader.NodeRecording? node, bool requiresMapping)
            => ReferenceReader!.GetEvents(alias, node, requiresMapping);

        private bool IsBufferedAlias => _bufferedAlias is not null && TokenType == YamlTokenType.Alias && !_fromSource && ReferenceEquals(_currentEvent, _bufferedAlias);

        /// <summary>Reads <paramref name="events"/> before the rest of the input, starting with the next read.</summary>
        /// <param name="events">The events of an anchored node.</param>
        /// <param name="keepsAnchors">
        /// Whether the values read from the events are registered for the anchors of the original nodes, which have no value,
        /// instead of being values of their own.
        /// </param>
        public void Replay(IReadOnlyList<ParsingEvent> events, bool keepsAnchors)
        {
            _expandedMapping = null;
            _replays ??= new Stack<ReplayFrame>();
            _replays.Push(new ReplayFrame(events, keepsAnchors ? ReplayedAnchors.Kept : ReplayedAnchors.None));
            Read();
        }

        // An alias of a buffered node refers to the node that it referred to when the node was buffered, which can be another
        // one than the node it refers to in a mapping that is read again, once an anchor is declared twice
        private bool CanShareMergedAliases => _bufferedAlias is null || ReferenceReader!.AnchorVersion == 0;

        public object? TryReadMergedAlias(object reader)
        {
            if (!CanShareMergedAliases || GetAliasedNode(Alias!) is not { Merged: { } merged })
                return null;

            // When a limit is exceeded, the mapping is read again: the error is the one of the alias that exceeds it
            if (!merged.Reader.Equals(reader) || merged.Depth > _maxDepth - Depth || !ReferenceReader!.TryReplayMergedMapping(merged))
                return null;

            _deepest = Math.Max(_deepest, Depth + merged.Depth);
            Read();
            return merged.Dictionary;
        }

        public MergedAliasReading StartMergedAlias()
        {
            var reading = new MergedAliasReading(CanShareMergedAliases ? GetAliasedNode(Alias!) : null, ReferenceReader!.ReplayedNodeCount, ReferenceReader.AnchorVersion, Depth, _deepest);
            _deepest = Depth;
            return reading;
        }

        public void CompleteMergedAlias(MergedAliasReading reading, object reader, object dictionary, int entryCount)
        {
            if (reading.Node is not null)
            {
                ReferenceReader!.SetMergedMapping(reading.Node, new YamlReferenceReader.MergedMapping(reader, dictionary, reading.AnchorVersion, ReferenceReader.ReplayedNodeCount - reading.ReplayedNodeCount, _deepest - reading.Depth), entryCount);
            }

            CancelMergedAlias(reading);
        }

        public void CancelMergedAlias(MergedAliasReading reading) => _deepest = Math.Max(_deepest, reading.Deepest);

        public bool TryReplayExpandedAlias(YamlReferenceReader.NodeRecording node, IEqualityComparer<string> keyComparer)
        {
            if (!CanShareMergedAliases || ReferenceReader!.ExpandMergedMapping(node, keyComparer) is not { } mapping)
                return false;

            // When a limit is exceeded, the mappings are replayed: the error is the one of the alias that exceeds it
            if (mapping.Depth > _maxDepth - Depth || !ReferenceReader.TryReplayNodes(mapping.NodeCount))
                return false;

            _deepest = Math.Max(_deepest, Depth + mapping.Depth);
            Replay(mapping.Events, keepsAnchors: false);
            _expandedMapping = _currentEvent;
            return true;
        }

        public bool IsMergedMappingExpanded => _expandedMapping is not null && ReferenceEquals(_currentEvent, _expandedMapping);

        /// <summary>Replaces the current scalar with an empty mapping that has its tag and its anchor, and moves to its start.</summary>
        public void ExpandEmptyScalar()
        {
            var start = new MappingStart(Anchor, Tag, isImplicit: false, YamlStyle.Flow, Start, End) { IsTagResolved = true };
            var end = new MappingEnd(End, End);
            if (Anchor is not null)
            {
                ReferenceReader?.ReplaceScalarByMapping(Anchor, start, end);
            }

            Replay([start, end], keepsAnchors: true);
        }

        private bool TryGetReplayedEvent([NotNullWhen(true)] out ParsingEvent? current, out ReplayedAnchors anchors)
        {
            while (_replays is { Count: > 0 })
            {
                var frame = _replays.Peek();
                while (frame.Node is not null && frame.Node.IsSkippedEntry(frame.Index))
                {
                    frame.Index += 2;
                }

                if (frame.Index < frame.End)
                {
                    if (frame.Aliases is { } aliases && frame.AliasIndex < aliases.Count && aliases[frame.AliasIndex].EventIndex == frame.Index)
                    {
                        _bufferedAlias = frame.Events[frame.Index];
                        _bufferedAliasedNode = aliases[frame.AliasIndex++].Node;
                    }

                    current = frame.Node is { Root: { } root } && frame.Index == frame.Node.Start ? root : frame.Events[frame.Index];
                    frame.Index++;
                    anchors = frame.Anchors;
                    return true;
                }

                _replays.Pop();
            }

            current = null;
            anchors = ReplayedAnchors.None;
            return false;
        }

        /// <summary>Gets the part of a buffered node that is the current mapping, when it is read from a buffered node.</summary>
        public bool TryGetCurrentRecordedMapping([NotNullWhen(true)] out RecordedNode? node)
        {
            if (TokenType is YamlTokenType.StartMapping && _replays is { Count: > 0 } && _replays.Peek() is { Node: { } frameNode } frame && frame.Index > frameNode.Start)
            {
                var start = frame.Index - 1;
                if (start == frameNode.Start)
                {
                    node = frameNode with { Root = frameNode.Root ?? (MappingStart)frame.Events[start] };
                    return true;
                }

                node = new RecordedNode(frameNode.Recording)
                {
                    Start = start,
                    End = frameNode.Recording.GetEnd(start),
                    Root = (MappingStart)frame.Events[start],
                };
                return true;
            }

            node = null;
            return false;
        }

        /// <summary>Moves past the current mapping, which ends before <paramref name="end"/>, without reading its events.</summary>
        public void LeaveRecordedMapping(int end)
        {
            // The end of the mapping, which closes its level, is not read
            Depth--;
            MoveInRecordedNode(end);
        }

        /// <summary>Moves to the event at <paramref name="index"/> of the buffered node that is read.</summary>
        public void MoveInRecordedNode(int index)
        {
            var frame = _replays!.Peek();
            frame.Index = index;
            if (frame.Aliases is not null)
            {
                frame.AliasIndex = frame.Node!.Recording.GetAliasIndex(index);
            }

            Read();
        }

        public YamlTokenType TokenType { get; private set; }

        // The source keeps the value of its current scalar: it is not cached again here
        public string? ScalarValue => _fromSource ? (TokenType is YamlTokenType.Scalar ? Source.ScalarValue : null) : _scalarValue;

        public ScalarStyle ScalarStyle { get; private set; } = ScalarStyle.Any;

        public string? Tag { get; private set; }

        public string? Anchor { get; private set; }

        public string? Alias { get; private set; }

        public Mark Start => _fromSource ? Source.Start : _start;

        public Mark End => _fromSource ? Source.End : _end;

        /// <summary>Gets a value indicating whether the document can have aliases, which refer to the registered values.</summary>
        public bool ResolvesAliases => _recordMappings;

        public bool TryGetRawUtf8Scalar(out ReadOnlySpan<byte> value)
        {
            if (_fromSource && TokenType is YamlTokenType.Scalar)
                return Source.TryGetRawScalar(out value);

            value = default;
            return false;
        }

        // The line and column of a key are only needed for an error: when the source keeps the whole input, they are
        // computed then, from the offsets of the token
        public YamlLocation CurrentLocation => _fromSource && Source.KeepsWholeInput
            ? Source.TokenLocation
            : new YamlLocation(Start, End);

        public ParsingEvent? CurrentEvent => _fromSource && _currentEvent is null && TokenType is not YamlTokenType.None ? _currentEvent = Source.CreateEvent() : _currentEvent;

        /// <summary>Gets the number of open mappings and sequences.</summary>
        public int Depth { get; private set; }

        public ParsingEvent? DerivedTypeResolvedEvent { get; set; }

        public YamlReferenceReader? ReferenceReader { get; }

        public string? SourceName { get; }

        public bool Read()
        {
            // Most readers neither replay nor record nodes: the tokens of the source are read as they are
            if (_replays is null && !_recordMappings)
            {
                var source = Source;
                while (source.Read())
                {
                    if (ReadSourceToken())
                        return true;
                }

                return ReadEnd();
            }

            return ReadReplayedOrRecorded();
        }

        private bool ReadReplayedOrRecorded()
        {
            while (true)
            {
                if (TryGetReplayedEvent(out var replayed, out var anchors))
                {
                    if (ReadEvent(replayed, anchors))
                        return true;

                    continue;
                }

                if (_readAhead is { Count: > 0 })
                {
                    var current = _readAhead.Dequeue();
                    if (_readAhead.Count == 0)
                    {
                        _sequenceItemCounts = null;
                    }

                    ReferenceReader!.Record(current);
                    if (ReadEvent(current, ReplayedAnchors.Declared))
                        return true;

                    continue;
                }

                if (_source is null || !_source.Read())
                    break;

                if (_recordMappings)
                {
                    // The recorded events are the ones that a replay reads
                    var current = _source.CreateEvent();
                    ReferenceReader!.Record(current);
                    if (ReadEvent(current, ReplayedAnchors.Declared))
                        return true;

                    continue;
                }

                if (ReadSourceToken())
                    return true;
            }

            return ReadEnd();
        }

        private bool ReadEnd()
        {
            _fromSource = false;
            TokenType = YamlTokenType.None;
            _scalarValue = null;
            ScalarStyle = ScalarStyle.Any;
            Tag = null;
            Anchor = null;
            Alias = null;
            _start = Mark.Empty;
            _end = Mark.Empty;
            _currentEvent = null;
            return false;
        }

        // Reads the current token of the source without creating its event
        private bool ReadSourceToken()
        {
            var source = Source;
            var kind = source.Kind;
            if (kind is Utf8YamlTokenKind.DocumentStart or Utf8YamlTokenKind.DocumentEnd)
                return false;

            _fromSource = true;
            _currentEvent = null;
            _scalarValue = null;
            ScalarStyle = ScalarStyle.Any;
            Tag = null;
            Anchor = null;
            Alias = null;
            switch (kind)
            {
                case Utf8YamlTokenKind.MappingStart:
                    // The source checks the limit of the depth
                    TokenType = YamlTokenType.StartMapping;
                    Depth++;
                    ReadSourceProperties();
                    return true;

                case Utf8YamlTokenKind.MappingEnd:
                    TokenType = YamlTokenType.EndMapping;
                    Depth--;
                    return true;

                case Utf8YamlTokenKind.SequenceStart:
                    TokenType = YamlTokenType.StartSequence;
                    Depth++;
                    ReadSourceProperties();
                    return true;

                case Utf8YamlTokenKind.SequenceEnd:
                    TokenType = YamlTokenType.EndSequence;
                    Depth--;
                    return true;

                case Utf8YamlTokenKind.Scalar:
                    TokenType = YamlTokenType.Scalar;
                    ScalarStyle = source.ScalarStyle;
                    ReadSourceProperties();
                    ThrowIfInvalidJsonSchemaScalar();
                    if (Anchor is not null)
                    {
                        ReferenceReader?.RegisterScalar(Anchor, (Scalar)CurrentEvent!);
                    }

                    return true;

                default:
                    TokenType = YamlTokenType.Alias;
                    return ReadAlias(source.Anchor!);
            }
        }

        // Most nodes have neither tag nor anchor: the properties, which are null, are then not assigned again
        private void ReadSourceProperties()
        {
            var source = Source;
            if (source.Tag is { } tag)
            {
                Tag = tag;
            }

            if (source.Anchor is { } anchor)
            {
                Anchor = DeclareAnchor(anchor, node: null);
            }
        }

        private bool ReadEvent(ParsingEvent current, ReplayedAnchors anchors)
        {
            // These are stream/document framing tokens that most converters should not see.
            if (current is StreamStart or StreamEnd or DocumentStart or DocumentEnd)
                return false;

            // The anchors of a replayed node are not defined again: they keep naming the original node. The events of a
            // buffered node declare them again, as the parser of the node written back to text would.
            _fromSource = false;
            _start = current.Start;
            _end = current.End;
            _currentEvent = current;
            _scalarValue = null;
            ScalarStyle = ScalarStyle.Any;
            Tag = null;
            Anchor = null;
            Alias = null;

            switch (current)
            {
                case MappingStart mappingStart:
                    TokenType = YamlTokenType.StartMapping;
                    Tag = mappingStart.Tag;
                    Anchor = ReadAnchor(mappingStart, anchors);
                    EnterCollection();
                    return true;

                case MappingEnd:
                    TokenType = YamlTokenType.EndMapping;
                    Depth--;
                    return true;

                case SequenceStart sequenceStart:
                    TokenType = YamlTokenType.StartSequence;
                    Tag = sequenceStart.Tag;
                    Anchor = ReadAnchor(sequenceStart, anchors);
                    EnterCollection();
                    return true;

                case SequenceEnd:
                    TokenType = YamlTokenType.EndSequence;
                    Depth--;
                    return true;

                case Scalar scalar:
                    TokenType = YamlTokenType.Scalar;
                    _scalarValue = scalar.Value;
                    ScalarStyle = scalar.Style;
                    Tag = scalar.Tag;
                    Anchor = ReadAnchor(scalar, anchors);
                    ThrowIfInvalidJsonSchemaScalar();
                    if (Anchor is not null)
                    {
                        ReferenceReader?.RegisterScalar(Anchor, scalar);
                    }

                    return true;

                case AnchorAlias alias:
                    return ReadAlias(alias.Value);
            }

            // Ignore any other event types (directives, etc.) for now.
            return false;
        }

        private bool ReadAlias(string alias)
        {
            if (!_allowAliases)
                throw new YamlException(SourceName, Start, End, "YAML aliases are not allowed.");

            // An alias to a scalar is presented as that scalar, so every converter reads it as the type
            // it expects instead of the type the anchored occurrence produced. The alias of a buffered node did not refer to
            // a scalar, which would be buffered instead of it: a scalar that has the anchor now is another node.
            var isBufferedAlias = !_fromSource && _bufferedAlias is not null && ReferenceEquals(_currentEvent, _bufferedAlias);
            if (!isBufferedAlias && ReferenceReader is not null && ReferenceReader.TryResolveScalar(alias, out var anchoredScalar))
            {
                if (_fromSource)
                {
                    var source = Source;
                    _start = source.Start;
                    _end = source.End;
                    _currentEvent = source.CreateEvent();
                    _fromSource = false;
                }

                if (!ReferenceReader.TryChargeScalar(anchoredScalar))
                    throw new YamlException(SourceName, Start, End, $"Reading the YAML alias '*{alias}' exceeds the maximum alias expansion. Set {nameof(YamlSerializerOptions)}.{nameof(YamlSerializerOptions.MaxAliasExpansionNodeCount)} to allow more.");

                TokenType = YamlTokenType.Scalar;
                _scalarValue = anchoredScalar.Value;
                ScalarStyle = anchoredScalar.Style;
                Tag = anchoredScalar.Tag;
                return true;
            }

            TokenType = YamlTokenType.Alias;
            Alias = alias;
            return true;
        }

        // The source limits the depth of the text. A replayed node is read inside the node that contains its alias, so a chain
        // of aliases is deeper than the text: the converters, which recurse once per level, need the limit here too.
        private void EnterCollection()
        {
            if (++Depth > _maxDepth)
                throw YamlDepthHelper.CreateMaxDepthExceededException(_maxDepth, Start, End, SourceName);

            _deepest = Math.Max(_deepest, Depth);

            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
            }
            catch (InsufficientExecutionStackException exception)
            {
                throw YamlDepthHelper.CreateInsufficientStackException(Depth, Start, End, SourceName, exception);
            }
        }

        private string? ReadAnchor(NodeEvent node, ReplayedAnchors anchors) => anchors switch
        {
            ReplayedAnchors.Declared => DeclareAnchor(node.Anchor, node),
            ReplayedAnchors.Kept => node.Anchor,
            _ => null,
        };

        private string? DeclareAnchor(string? anchor, NodeEvent? node)
        {
            if (anchor is null)
                return null;

            if (!_allowAnchors)
            {
                throw new YamlException(SourceName, Start, End, "YAML anchors are not allowed.");
            }

            return ReferenceReader is null ? anchor : ReferenceReader.Declare(anchor, node);
        }

        /// <summary>Gets the number of items of the sequence the reader is on, by reading its events ahead.</summary>
        // The events read ahead are kept until they are read. The items of the nested sequences are counted at the same
        // time, so the events are read ahead once, whatever their depth.
        public int CountSequenceItems()
        {
            if (TokenType is not YamlTokenType.StartSequence || CurrentEvent is not SequenceStart current)
            {
                throw new InvalidOperationException("The reader is not positioned on the start of a sequence.");
            }

            // A sequence of a replayed node counts its items in the events of the node
            if (_replays is { Count: > 0 } && _replays.Peek() is { Index: > 0 } frame && ReferenceEquals(frame.Events[frame.Index - 1], current))
                return CountSequenceItems(frame.Events, frame.Index);

            if (_sequenceItemCounts is not null && _sequenceItemCounts.TryGetValue(current, out var known))
                return known;

            _sequenceItemCounts ??= new Dictionary<ParsingEvent, int>(References.ReferenceEqualityComparer.Instance);
            _readAhead ??= new Queue<ParsingEvent>();
            var open = new Stack<(ParsingEvent Start, int Count)>();
            open.Push((current, 0));
            var source = Source;
            while (open.Count > 0 && source.Read())
            {
                var parsingEvent = source.CreateEvent();
                _readAhead.Enqueue(parsingEvent);
                switch (parsingEvent)
                {
                    case SequenceEnd or MappingEnd:
                        var (start, count) = open.Pop();
                        if (start is SequenceStart)
                        {
                            _sequenceItemCounts[start] = count;
                        }

                        break;

                    case NodeEvent or AnchorAlias:
                        var parent = open.Pop();
                        open.Push((parent.Start, parent.Count + 1));
                        if (parsingEvent is SequenceStart or MappingStart)
                        {
                            open.Push((parsingEvent, 0));
                        }

                        break;
                }
            }

            return _sequenceItemCounts.GetValueOrDefault(current);
        }

        /// <summary>Counts the items of a sequence in the events that follow its start, which <paramref name="index"/> is the index of.</summary>
        private static int CountSequenceItems(IReadOnlyList<ParsingEvent> events, int index)
        {
            var count = 0;
            var depth = 0;
            for (var i = index; i < events.Count; i++)
            {
                switch (events[i])
                {
                    case SequenceEnd or MappingEnd:
                        if (depth == 0)
                            return count;

                        depth--;
                        break;

                    case SequenceStart or MappingStart:
                        if (depth == 0)
                        {
                            count++;
                        }

                        depth++;
                        break;

                    case NodeEvent or AnchorAlias:
                        if (depth == 0)
                        {
                            count++;
                        }

                        break;
                }
            }

            return count;
        }

        private void ThrowIfInvalidJsonSchemaScalar()
        {
            if (_jsonSchemaStrict &&
                Tag is null &&
                ScalarStyle is ScalarStyle.Any or ScalarStyle.Plain &&
                !YamlScalar.ResolvesToNonString(ScalarValue.AsSpan(), YamlSchemaKind.Json))
            {
                throw new YamlException(SourceName, Start, End, $"The plain scalar '{ScalarValue}' is not valid under the JSON schema, which only resolves null, booleans, and numbers. Quote it to read it as a string.");
            }
        }

        public void Skip()
        {
            switch (TokenType)
            {
                case YamlTokenType.StartMapping:
                case YamlTokenType.StartSequence:
                    SkipContainer();
                    return;

                case YamlTokenType.Scalar:
                case YamlTokenType.Alias:
                    Read();
                    return;

                default:
                    Read();
                    return;
            }
        }

        private void SkipContainer()
        {
            var depth = 1;

            while (Read())
            {
                if (TokenType is YamlTokenType.StartMapping or YamlTokenType.StartSequence)
                {
                    depth++;
                }
                else if (TokenType is YamlTokenType.EndMapping or YamlTokenType.EndSequence)
                {
                    depth--;
                    if (depth == 0)
                    {
                        break;
                    }
                }
            }

            // Move past the end token.
            if (TokenType is YamlTokenType.EndMapping or YamlTokenType.EndSequence)
            {
                Read();
            }
        }

        private enum ReplayedAnchors
        {
            /// <summary>The anchors keep naming the values of the original nodes, as in a merged mapping.</summary>
            None,

            /// <summary>The anchors are declared again, as in a buffered node.</summary>
            Declared,

            /// <summary>The values read are the values of the original nodes, which were skipped.</summary>
            Kept,
        }

        private sealed class ReplayFrame
        {
            /// <summary>Creates the frame of an anchored node.</summary>
            public ReplayFrame(IReadOnlyList<ParsingEvent> events, ReplayedAnchors anchors)
            {
                Anchors = anchors;
                Events = events;
                End = events.Count;
            }

            /// <summary>Creates the frame of a buffered node.</summary>
            public ReplayFrame(RecordedNode node)
            {
                Node = node;
                Anchors = ReplayedAnchors.Declared;
                Events = node.Recording.Events;
                Index = node.Start;
                End = node.End;
                Aliases = node.Recording.Aliases;
                AliasIndex = node.Recording.GetAliasIndex(node.Start);
            }

            public RecordedNode? Node { get; }

            public IReadOnlyList<ParsingEvent> Events { get; }

            public ReplayedAnchors Anchors { get; }

            public int Index { get; set; }

            /// <summary>Gets the index that follows the last event.</summary>
            public int End { get; }

            // The aliases of a buffered node, in the order of their events, and the next one
            public List<RecordedAlias>? Aliases { get; }

            public int AliasIndex { get; set; }
        }
    }

    /// <summary>A buffered node: all the events of a recording, or the ones of a node that it contains.</summary>
    internal sealed record RecordedNode(RecordedEvents Recording)
    {
        /// <summary>Gets the index of the first event of the node.</summary>
        public int Start { get; init; }

        /// <summary>Gets or sets the index that follows the last event of the node.</summary>
        public int End { get; set; }

        /// <summary>Gets the number of mappings and sequences that contain the node.</summary>
        public int ParentDepth { get; init; }

        /// <summary>Gets the start of the mapping, when it is not the recorded one.</summary>
        public MappingStart? Root { get; init; }

        /// <summary>Gets the indexes of the keys of the type discriminators that were removed from the mapping.</summary>
        public int[] SkippedEntries { get; init; } = [];

        // A mapping has a discriminator for each polymorphic type it was read as, so there are a few of them at most
        public bool IsSkippedEntry(int index) => Array.IndexOf(SkippedEntries, index) >= 0;
    }

    /// <summary>The events of a node, and the mapping or sequence each of its aliases referred to when the node was read.</summary>
    internal sealed class RecordedEvents(List<ParsingEvent> events)
    {
        private int[]? _ends;

        public List<ParsingEvent> Events { get; } = events;

        public List<RecordedAlias>? Aliases { get; set; }

        /// <summary>Gets the index that follows the node that starts at <paramref name="index"/>.</summary>
        public int GetEnd(int index)
        {
            if (Events[index] is not (MappingStart or SequenceStart))
                return index + 1;

            return (_ends ??= ComputeEnds())[index];
        }

        private int[] ComputeEnds()
        {
            var ends = new int[Events.Count];
            var starts = new Stack<int>();
            for (var i = 0; i < ends.Length; i++)
            {
                switch (Events[i])
                {
                    case MappingStart or SequenceStart:
                        starts.Push(i);
                        break;

                    case MappingEnd or SequenceEnd:
                        ends[starts.Pop()] = i + 1;
                        break;
                }
            }

            return ends;
        }

        /// <summary>Gets the index in <see cref="Aliases"/> of the first alias at or after an event.</summary>
        public int GetAliasIndex(int eventIndex)
        {
            if (Aliases is null)
                return 0;

            var low = 0;
            var high = Aliases.Count;
            while (low < high)
            {
                var middle = (low + high) >>> 1;
                if (Aliases[middle].EventIndex < eventIndex)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    /// <summary>The state of the reader on an alias of a merge key, before the mapping it refers to is read.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct MergedAliasReading(YamlReferenceReader.NodeRecording? Node, long ReplayedNodeCount, int AnchorVersion, int Depth, int Deepest);

    internal readonly record struct RecordedAlias(int EventIndex, YamlReferenceReader.NodeRecording? Node);
}
