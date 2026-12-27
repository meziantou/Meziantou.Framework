using System.Runtime.CompilerServices;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Tokens;
using DocumentStart = Meziantou.Framework.Yaml.Events.DocumentStart;
using StreamStart = Meziantou.Framework.Yaml.Events.StreamStart;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>The text of a stream, a document or a node: what <c>WriteTo</c>, <c>ToString</c> and <c>ToObject</c> share.</summary>
internal static class YamlModelText
{
    public static void WriteTo(IYamlModelNode node, IEmitter emitter, bool suppressDocumentTags) => WriteTo(node, emitter, suppressDocumentTags, declaredTags: null);

    /// <param name="node">The stream, the document or the node to write.</param>
    /// <param name="emitter">The emitter that writes the text.</param>
    /// <param name="suppressDocumentTags">Whether the directives of a document are written only when a tag needs them.</param>
    /// <param name="declaredTags">
    /// For a node, the directives of the text that it is written in: the emitter writes the tags with them, but does not
    /// write them. <see langword="null"/> writes the directives that the tags of the node need.
    /// </param>
    /// <param name="writesEvents">
    /// Whether the events of the nodes are given to an <see cref="Emitter"/>, which otherwise writes the nodes directly.
    /// The tests set it, to check that both ways write the same text.
    /// </param>
    internal static void WriteTo(IYamlModelNode node, IEmitter emitter, bool suppressDocumentTags, TagDirectiveCollection? declaredTags, bool writesEvents = false)
    {
        ArgumentNullException.ThrowIfNull(emitter);

        // The emitter of the library writes the nodes without their events, which is faster. Another emitter, including a
        // type derived from it that implements the interface again, gets the events.
        if (!writesEvents && emitter.GetType() == typeof(Emitter) && emitter is Emitter { HasNoPendingEvent: true } direct)
        {
            WriteDirectly(node, direct, suppressDocumentTags, declaredTags);
            return;
        }

        // The emitter expects a stream, and a node inside a document. A stream provides both, even when it has no
        // document at all, and a document provides the latter.
        if (node is not YamlStream)
        {
            emitter.Emit(new StreamStart());
            if (node is YamlNode contents)
            {
                emitter.Emit(declaredTags is null
                    ? new DocumentStart(version: null, GetTagDirectives(contents, declared: null, keepDeclared: false), isImplicit: true)
                    : new DocumentStart(version: null, declaredTags, isImplicit: true) { WritesTagDirectives = false });
            }
        }

        var documentIndex = 0;
        using var events = new YamlNodeEventEnumerator(node);
        foreach (var evnt in events)
        {
            if (evnt is DocumentStart documentStart)
            {
                // The event belongs to the document, so changing its directives would change the model: the emitter
                // gets a copy
                var document = node as YamlStreamDocument ?? ((YamlStream)node)[documentIndex++];
                var tags = GetTagDirectives(document.Contents, documentStart.Tags, keepDeclared: !suppressDocumentTags);
                if (!ReferenceEquals(tags, documentStart.Tags))
                {
                    emitter.Emit(new DocumentStart(documentStart.Version, tags, documentStart.IsImplicit, documentStart.Start, documentStart.End));
                    continue;
                }
            }

            emitter.Emit(evnt);
        }
    }

    // The deepest nodes that the emitter writes directly, with a recursion over the nodes: a deeper document, which can only
    // be built in code since the default MaxDepth of a load is 64, gets its events, which the emitter writes without
    // recursion whatever the depth
    private const int MaxDirectDepth = 256;

    /// <summary>
    /// The depth at which a walk over the nodes checks that no node contains itself, which would make the walk endless: the
    /// other walks, whose nodes are less nested, do not need the check.
    /// </summary>
    internal const int CycleCheckDepth = 256;

    /// <summary>Throws when a collection of the model contains itself.</summary>
    /// <remarks>The nodes do not know their parents, and changing one can close a cycle elsewhere: a cycle is found when the model is written or copied, not when a node is added.</remarks>
    /// <exception cref="YamlException">A node contains itself.</exception>
    internal static void ThrowIfCyclic(IYamlModelNode root)
    {
        // The depth-first walk visits each instance once. The value of a node is true until its children are all visited.
        var isOpen = new Dictionary<YamlNode, bool>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(YamlNode Node, bool IsDone)>();
        switch (root)
        {
            case YamlStream stream:
                foreach (var document in stream)
                {
                    Visit(document.Contents);
                    Walk();
                }

                break;

            case YamlStreamDocument document:
                Visit(document.Contents);
                break;

            case YamlNode node:
                Visit(node);
                break;
        }

        Walk();

        void Visit(YamlNode? node)
        {
            if (node is not YamlContainer)
                return;

            if (!isOpen.TryGetValue(node, out var open))
            {
                pending.Push((node, IsDone: false));
            }
            else if (open)
            {
                throw new YamlException($"A {(node is YamlMapping ? "mapping" : "sequence")} of the YAML model contains itself: it cannot be written or copied.");
            }
        }

        void Walk()
        {
            while (pending.TryPop(out var current))
            {
                if (current.IsDone)
                {
                    isOpen[current.Node] = false;
                    continue;
                }

                // The node was pushed by several parents and is already visited
                if (!isOpen.TryAdd(current.Node, true))
                    continue;

                pending.Push((current.Node, IsDone: true));
                switch (current.Node)
                {
                    case YamlMapping mapping:
                        for (var i = 0; i < mapping.Count; i++)
                        {
                            Visit(mapping.GetKey(i));
                            Visit(mapping.GetValue(i));
                        }

                        break;

                    case YamlSequence sequence:
                        for (var i = 0; i < sequence.Count; i++)
                        {
                            Visit(sequence[i]);
                        }

                        break;
                }
            }
        }
    }

    /// <summary>Checks the stack before the recursive copy of a collection.</summary>
    internal static void EnsureCanCopyChildren(YamlContainer node)
    {
        if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return;

        // The copy of a node that contains itself always ends here
        ThrowIfCyclic(node);
        throw new YamlException("The YAML model is nested too deeply to be copied on the current thread. Copy it on a thread with a larger stack.");
    }

    // The events of the loop above, with the nodes in place of the events of their contents
    private static void WriteDirectly(IYamlModelNode node, Emitter emitter, bool suppressDocumentTags, TagDirectiveCollection? declaredTags)
    {
        switch (node)
        {
            case YamlStream stream:
                emitter.EmitWithoutLookAhead(stream.StreamStart);
                for (var i = 0; i < stream.Count; i++)
                {
                    WriteDocumentDirectly(stream[i], emitter, suppressDocumentTags);
                }

                emitter.EmitWithoutLookAhead(stream.StreamEnd);
                break;

            case YamlStreamDocument document:
                emitter.EmitWithoutLookAhead(new StreamStart());
                WriteDocumentDirectly(document, emitter, suppressDocumentTags);
                break;

            case YamlNode contents:
                emitter.EmitWithoutLookAhead(new StreamStart());
                int depth;
                DocumentStart documentStart;
                if (declaredTags is null)
                {
                    documentStart = new DocumentStart(version: null, GetTagDirectives(contents, declared: null, keepDeclared: false, out depth), isImplicit: true);
                }
                else
                {
                    documentStart = new DocumentStart(version: null, declaredTags, isImplicit: true) { WritesTagDirectives = false };
                    ScanNodes(contents, out depth);
                }

                if (depth > MaxDirectDepth)
                {
                    emitter.Emit(documentStart);
                    using var events = new YamlNodeEventEnumerator(contents);
                    foreach (var evnt in events)
                    {
                        emitter.Emit(evnt);
                    }

                    break;
                }

                emitter.EmitDocumentStartDirect(documentStart, contents);
                emitter.EmitDocumentContentDirect(contents);
                break;
        }
    }

    private static void WriteDocumentDirectly(YamlStreamDocument document, Emitter emitter, bool suppressDocumentTags)
    {
        // The event belongs to the document, so changing its directives would change the model: the emitter gets a copy
        var documentStart = document.DocumentStart;
        var tags = GetTagDirectives(document.Contents, documentStart.Tags, keepDeclared: !suppressDocumentTags, out var depth);
        if (!ReferenceEquals(tags, documentStart.Tags))
        {
            documentStart = new DocumentStart(documentStart.Version, tags, documentStart.IsImplicit, documentStart.Start, documentStart.End);
        }

        if (depth > MaxDirectDepth)
        {
            // The events of the document after its start, which is the copy
            emitter.Emit(documentStart);
            var isStart = true;
            using var events = new YamlNodeEventEnumerator(document);
            foreach (var evnt in events)
            {
                if (!isStart)
                {
                    emitter.Emit(evnt);
                }

                isStart = false;
            }

            return;
        }

        emitter.EmitDocumentStartDirect(documentStart, document.Contents);
        emitter.EmitDocumentContentDirect(document.Contents);
        emitter.EmitWithoutLookAhead(document.DocumentEnd);
    }

    /// <summary>
    /// Visits the nodes in any order, without the stack of the values: whether a tag has no verbatim form, which makes
    /// <see cref="GetTagDirectives(YamlNode?, TagDirectiveCollection?, bool)"/> look for its directive, and the number of
    /// nested nodes of the deepest branch, 1 for a value.
    /// </summary>
    private static bool ScanNodes(YamlNode root, out int depth)
    {
        var hasTag = NeedsTagDirective(root);
        depth = 1;
        if (root is YamlValue)
            return hasTag;

        var maxDepth = 1;
        var isCycleChecked = false;

        var pending = new Stack<(YamlNode Node, int Depth)>();
        pending.Push((root, 1));
        while (pending.TryPop(out var current))
        {
            maxDepth = Math.Max(maxDepth, current.Depth);
            var childDepth = current.Depth + 1;
            if (current.Depth > CycleCheckDepth && !isCycleChecked)
            {
                ThrowIfCyclic(root);
                isCycleChecked = true;
            }

            switch (current.Node)
            {
                case YamlMapping mapping:
                    for (var i = 0; i < mapping.Count; i++)
                    {
                        Visit(mapping.GetKey(i));
                        if (mapping.GetValue(i) is { } value)
                        {
                            Visit(value);
                        }
                    }

                    break;

                case YamlSequence sequence:
                    for (var i = 0; i < sequence.Count; i++)
                    {
                        Visit(sequence[i]);
                    }

                    break;
            }

            void Visit(YamlNode child)
            {
                hasTag |= NeedsTagDirective(child);
                if (child is YamlValue)
                {
                    maxDepth = Math.Max(maxDepth, childDepth);
                }
                else
                {
                    pending.Push((child, childDepth));
                }
            }
        }

        depth = maxDepth;
        return hasTag;

        static bool NeedsTagDirective(YamlNode node) => node.Tag is { } tag && !Emitter.HasVerbatimForm(tag);
    }

    /// <summary>
    /// Gets the directives to write before a document. A tag that is neither a local tag nor a URI, such as the
    /// <c>tag.com,2000:app/foo</c> of <c>%TAG !e! tag.com,2000:app/</c>, has no verbatim form: it is written with the
    /// handle of a directive whose prefix starts it. The directive of the document that does is kept, or a new one is added.
    /// </summary>
    /// <param name="contents">The root node of the document.</param>
    /// <param name="declared">The directives of the document.</param>
    /// <param name="keepDeclared">Whether every directive of the document is written, rather than only the ones a tag needs.</param>
    /// <returns><paramref name="declared"/> when <paramref name="keepDeclared"/> is <see langword="true"/> and no directive is added.</returns>
    public static TagDirectiveCollection? GetTagDirectives(YamlNode? contents, TagDirectiveCollection? declared, bool keepDeclared) => GetTagDirectives(contents, declared, keepDeclared, out _);

    /// <inheritdoc cref="GetTagDirectives(YamlNode?, TagDirectiveCollection?, bool)"/>
    /// <param name="contents">The root node of the document.</param>
    /// <param name="declared">The directives of the document.</param>
    /// <param name="keepDeclared">Whether every directive of the document is written, rather than only the ones a tag needs.</param>
    /// <param name="depth">The number of nested nodes of the deepest branch of <paramref name="contents"/>: 0 without contents, and 0 when <paramref name="scansNodesFirst"/> is <see langword="false"/>.</param>
    /// <param name="scansNodesFirst">Whether the nodes are scanned for the tags that need a directive first. The tests clear it, to check that both ways give the same directives.</param>
    internal static TagDirectiveCollection? GetTagDirectives(YamlNode? contents, TagDirectiveCollection? declared, bool keepDeclared, out int depth, bool scansNodesFirst = true)
    {
        // Most documents have no tag without a verbatim form: their directives are the declared ones, or none
        depth = 0;
        if (contents is null || (scansNodesFirst && !ScanNodes(contents, out depth)))
            return keepDeclared ? declared : null;

        List<TagDirective>? kept = null;
        List<TagDirective>? added = null;
        var pending = new Stack<YamlNode>();
        pending.Push(contents);
        while (pending.TryPop(out var node))
        {
            if (node.Tag is { } tag && !Emitter.HasVerbatimForm(tag) && FindTagDirective(added, tag) is null)
            {
                if (FindTagDirective(declared, tag) is { } directive)
                {
                    if (!keepDeclared && (kept is null || !kept.Contains(directive)))
                    {
                        (kept ??= []).Add(directive);
                    }
                }
                else if (CreateTagDirective(tag, declared, added) is { } created)
                {
                    (added ??= []).Add(created);
                }
            }

            // The children in reverse order, so that they are visited in the order of the text
            switch (node)
            {
                case YamlMapping mapping:
                    for (var i = mapping.Count - 1; i >= 0; i--)
                    {
                        if (mapping.GetValue(i) is { } value)
                        {
                            pending.Push(value);
                        }

                        pending.Push(mapping.GetKey(i));
                    }

                    break;

                case YamlSequence sequence:
                    for (var i = sequence.Count - 1; i >= 0; i--)
                    {
                        pending.Push(sequence[i]);
                    }

                    break;
            }
        }

        if (keepDeclared)
            return added is null ? declared : new TagDirectiveCollection([.. declared ?? [], .. added]);

        if (kept is null && added is null)
            return null;

        return new TagDirectiveCollection([.. kept ?? [], .. added ?? []]);
    }

    /// <summary>
    /// Determines whether a node with this tag makes <see cref="GetTagDirectives(YamlNode?, TagDirectiveCollection?, bool)"/> add a directive to <paramref name="declared"/>:
    /// the tag has no verbatim form and no declared directive starts it.
    /// </summary>
    internal static bool NeedsNewTagDirective(string tag, TagDirectiveCollection? declared)
        => !Emitter.HasVerbatimForm(tag) && FindTagDirective(declared, tag) is null && CreateTagDirective(tag, declared, added: null) is not null;

    // The emitter writes a tag with the handle of a directive whose prefix starts it, followed by a non-empty suffix
    internal static TagDirective? FindTagDirective(IEnumerable<TagDirective>? directives, string tag)
    {
        if (directives is not null)
        {
            foreach (var directive in directives)
            {
                if (directive.Prefix is not ['!', ..] && tag.Length > directive.Prefix.Length && tag.StartsWith(directive.Prefix, StringComparison.Ordinal))
                    return directive;
            }
        }

        return null;
    }

    // A new directive whose prefix ends at the last ':', '/' or '#' before the end of the tag, so that the tags that
    // share it share the directive. A tag of one character has no prefix and suffix: there is no directive.
    internal static TagDirective? CreateTagDirective(string tag, TagDirectiveCollection? declared, List<TagDirective>? added)
    {
        if (tag.Length < 2)
            return null;

        var separator = tag.AsSpan(0, tag.Length - 1).LastIndexOfAny(":/#");
        var prefixLength = separator >= 0 ? separator + 1 : char.IsSurrogatePair(tag, 0) ? 2 : 1;
        if (prefixLength == tag.Length)
            return null;

        var prefix = tag[..prefixLength];
        for (var i = 0; ; i++)
        {
            var handle = i == 0 ? "!t!" : string.Create(CultureInfo.InvariantCulture, $"!t{i}!");
            if (declared?.Contains(handle) is not true && added?.Exists(directive => directive.Handle == handle) is not true)
                return new TagDirective(handle, prefix);
        }
    }

    /// <summary>Writes the object as a YAML document.</summary>
    /// <remarks>
    /// Unlike <c>ToString</c>, the text keeps its final line break: the trailing line breaks of a "keep" block scalar and the
    /// indentation of its content are part of the value.
    /// </remarks>
    public static string ToYaml(IYamlModelNode node)
    {
        var sb = new StringBuilder();
        WriteTo(node, new Emitter(new StringWriter(sb, CultureInfo.InvariantCulture)), suppressDocumentTags: true);
        return sb.ToString();
    }

    /// <summary>Gets the YAML text of a node without its final line break, for <c>ToString</c>.</summary>
    /// <remarks>
    /// Only the text of a "keep" block scalar ends with an empty line: its line breaks are part of the value, so all of them
    /// stay. The other whitespaces, such as a no-break space, are characters of a value too.
    /// </remarks>
    public static string ToDisplayYaml(IYamlModelNode node)
    {
        var yaml = ToYaml(node);
        var text = yaml.AsSpan();
        if (text.EndsWith(Environment.NewLine, StringComparison.Ordinal))
        {
            text = text[..^Environment.NewLine.Length];
            if (text.EndsWith(Environment.NewLine, StringComparison.Ordinal))
                return yaml;
        }

        return text.TrimEnd(' ').ToString();
    }

    public static object? ToObject(IYamlModelNode node, Type type, YamlSerializerOptions? options)
    {
        ArgumentNullException.ThrowIfNull(type);
        return YamlSerializer.Deserialize(ToYaml(node), type, options);
    }
}
