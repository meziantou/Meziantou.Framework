using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Meziantou.Framework.Language.InternalSyntax;
using Green = Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Ini;

/// <summary>A whole INI document.</summary>
/// <remarks>
/// <para>
/// The entries are flat, as they are in the text: a section header is followed by the properties under it, not their
/// parent. <see cref="GlobalProperties"/> and <see cref="IniSectionSyntax.Properties"/> group them,
/// <see cref="GetValue(string?, string, StringComparer?)"/> looks one up, and
/// <see cref="SetValue(string?, string, string, StringComparer?)"/>, <see cref="RemoveProperties"/>, and
/// <see cref="RemoveSections"/> edit them.
/// </para>
/// <para>
/// Every entry ends its line. However a document is edited, an entry that another one follows is given a line break when
/// it has none, so two entries never run into each other.
/// </para>
/// </remarks>
public sealed class IniDocumentSyntax : IniSyntaxNode
{
    private SyntaxNode? _entries;
    private SectionIndex? _index;

    internal IniDocumentSyntax(GreenNode green, SyntaxNode? parent, int position)
        : base(green, parent, position)
    {
    }

    /// <summary>Gets the section, property, and skipped-text entries in source order.</summary>
    public SyntaxList<IniEntrySyntax> Entries => new(GetRedAtZero(ref _entries));

    public SyntaxToken EndOfFileToken => new(this, Green.GetSlot(1), GetChildPosition(1), GetChildIndex(1));

    /// <summary>Gets the options this document is read with.</summary>
    /// <remarks>
    /// They are the options it was parsed with, or the ones given to <see cref="IniSyntaxTree.Create(IniDocumentSyntax, IniParseOptions?, string?)"/>,
    /// and every document an edit makes from this one keeps them. A document built with <see cref="SyntaxFactory"/> has
    /// <see cref="IniParseOptions.Default"/>. They decide how <see cref="IniPropertySyntax.WithValue(string)"/> writes a
    /// value, and how names are compared when no comparer is given.
    /// </remarks>
    public IniParseOptions Options => ((Green.IniDocumentSyntax)Green).Options;

    /// <summary>Gets <see cref="Options"/>, or <see langword="null"/> when this document was built without any.</summary>
    internal IniParseOptions? SpecifiedOptions => ((Green.IniDocumentSyntax)Green).SpecifiedOptions;

    /// <summary>Gets the properties that come before the first section header.</summary>
    public ImmutableArray<IniPropertySyntax> GlobalProperties => Index.GlobalProperties;

    /// <summary>Gets the section headers, in source order.</summary>
    public ImmutableArray<IniSectionSyntax> Sections => Index.Sections;

    private SectionIndex Index
    {
        get
        {
            var index = Volatile.Read(ref _index);
            if (index is null)
            {
                index = new SectionIndex(Entries);
                index = Interlocked.CompareExchange(ref _index, index, comparand: null) ?? index;
            }

            return index;
        }
    }

    /// <summary>Gets the section headers named <paramref name="name"/>, in source order.</summary>
    /// <param name="name">The name of the sections.</param>
    /// <param name="comparer">How names are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> of <see cref="Options"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public IEnumerable<IniSectionSyntax> GetSections(string name, StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (UsesNameComparer(comparer))
            return Index.GetNames(Options).GetSections(name);

        return Index.Sections.Where(section => !section.NameToken.IsMissing && comparer.Equals(section.Name, name));
    }

    /// <summary>Gets the properties with key <paramref name="key"/> in every section named <paramref name="section"/>, in source order.</summary>
    /// <param name="section">The name of the section, or <see langword="null"/> for the properties before the first section header.</param>
    /// <param name="key">The key of the properties.</param>
    /// <param name="comparer">How section names and keys are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> and <see cref="IniParseOptions.NameComparer"/> of <see cref="Options"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public IEnumerable<IniPropertySyntax> GetProperties(string? section, string key, StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (UsesNameComparer(comparer))
            return Index.GetNames(Options).GetProperties(section, key);

        var properties = section is null ? GlobalProperties.AsEnumerable() : GetSections(section, comparer).SelectMany(header => header.Properties);
        return properties.Where(property => !property.KeyToken.IsMissing && comparer.Equals(property.Key, key));
    }

    /// <summary>Determines whether names compared with <paramref name="comparer"/> can be looked up in the index, which uses the comparers of <see cref="Options"/>.</summary>
    private bool UsesNameComparer([NotNullWhen(false)] StringComparer? comparer)
        => comparer is null || (comparer.Equals(Options.NameComparer) && comparer.Equals(Options.SectionNameComparer));

    /// <summary>Gets the value of the property with key <paramref name="key"/> in the section named <paramref name="section"/>.</summary>
    /// <remarks>
    /// Sections that share a name are read as one section. When the key is there more than once, the last one wins, as it
    /// does in most readers of INI files.
    /// </remarks>
    /// <param name="section">The name of the section, or <see langword="null"/> for the properties before the first section header.</param>
    /// <param name="key">The key of the property.</param>
    /// <param name="comparer">How section names and keys are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> and <see cref="IniParseOptions.NameComparer"/> of <see cref="Options"/>.</param>
    /// <returns>The value, or <see langword="null"/> when there is no such property.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public string? GetValue(string? section, string key, StringComparer? comparer = null) => GetProperties(section, key, comparer).LastOrDefault()?.Value;

    /// <summary>Returns this document with the property <paramref name="key"/> of <paramref name="section"/> set to <paramref name="value"/>.</summary>
    /// <remarks>
    /// <para>
    /// When the property exists, the one <see cref="GetValue(string?, string, StringComparer?)"/> reads gets the new value, as
    /// <see cref="IniPropertySyntax.WithValue(string)"/> writes it. Otherwise it is added after the last entry of the last
    /// section named <paramref name="section"/>, or of the properties before the first section header, written like the
    /// property before it: same indentation, same separator, same spacing. When there is no such section, it is added at
    /// the end of the document under a new header, after a blank line and after the comments that end the document.
    /// </para>
    /// <para>
    /// The value is written the way <see cref="Options"/> read it. The lines of a value with line breaks are read back
    /// joined with <c>\n</c>, whichever of <c>\r\n</c>, <c>\r</c>, or <c>\n</c> separated them.
    /// </para>
    /// </remarks>
    /// <param name="section">The name of the section, or <see langword="null"/> for the properties before the first section header.</param>
    /// <param name="key">The key of the property.</param>
    /// <param name="value">The value.</param>
    /// <param name="comparer">How section names and keys are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> and <see cref="IniParseOptions.NameComparer"/> of <see cref="Options"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/>, <paramref name="section"/>, or <paramref name="value"/> cannot be written the way
    /// <see cref="Options"/> read them; see <see cref="SyntaxFactory.Key(string, IniParseOptions)"/>,
    /// <see cref="SyntaxFactory.SectionName(string, IniParseOptions)"/>, and <see cref="IniPropertySyntax.WithValue(string)"/>.
    /// A key or section the document already has is not checked, as it is not written.
    /// </exception>
    public IniDocumentSyntax SetValue(string? section, string key, string value, StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        var existing = GetProperties(section, key, comparer).LastOrDefault();
        if (existing is not null)
            return this.ReplaceNode(existing, existing.WithValue(value));

        var keyToken = SyntaxFactory.TryKey(key, Options) ?? throw new ArgumentException($"'{key}' cannot be written as an INI key.", nameof(key));
        var header = section is null ? null : GetSections(section, comparer).LastOrDefault();
        SyntaxToken? newSectionName = section is null || header is not null
            ? null
            : SyntaxFactory.TrySectionName(section, Options) ?? throw new ArgumentException($"'{section}' cannot be written as an INI section name.", nameof(section));

        return AddProperties([new AddedProperties(header, newSectionName) { Properties = { (keyToken, value) } }], nameof(value));
    }

    /// <summary>Returns this document with each property of <paramref name="values"/> set, as <see cref="SetValue"/> sets them one after the other.</summary>
    /// <remarks>
    /// Every edit of an immutable document rebuilds it, so setting properties one at a time costs as much as the document
    /// for each of them. This sets the properties the document already has in one edit, and adds the new ones in another.
    /// When a property is set more than once, the last value wins.
    /// </remarks>
    /// <param name="values">The section, key, and value of each property, as <see cref="SetValue"/> takes them.</param>
    /// <param name="comparer">How section names and keys are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> and <see cref="IniParseOptions.NameComparer"/> of <see cref="Options"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="values"/>, or a key or value in it, is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A section, key, or value cannot be written; see <see cref="SetValue"/>.</exception>
    public IniDocumentSyntax SetValues(IEnumerable<(string? Section, string Key, string Value)> values, StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        var names = UsesNameComparer(comparer) ? Index.GetNames(Options) : new NameIndex(Index, comparer, comparer);
        var replacements = new Dictionary<IniPropertySyntax, string>(ReferenceEqualityComparer.Instance);
        var added = new List<(string? Section, string Key, string Value)>();
        var addedIndexes = new Dictionary<string, Dictionary<string, int>>(comparer ?? Options.SectionNameComparer);
        Dictionary<string, int>? addedGlobalIndexes = null;
        foreach (var (section, key, value) in values)
        {
            if (key is null || value is null)
                throw new ArgumentNullException(nameof(values), "The key and the value of a property cannot be null.");

            if (names.GetProperties(section, key).LastOrDefault() is { } existing)
            {
                // SetValue throws for a value that cannot be written, even when the next call replaces it
                if (replacements.TryGetValue(existing, out var replaced))
                {
                    _ = existing.WithValue(replaced);
                }

                replacements[existing] = value;
                continue;
            }

            Dictionary<string, int>? indexes;
            if (section is null)
            {
                indexes = addedGlobalIndexes ??= new(comparer ?? Options.NameComparer);
            }
            else if (!addedIndexes.TryGetValue(section, out indexes))
            {
                indexes = new(comparer ?? Options.NameComparer);
                addedIndexes.Add(section, indexes);
            }

            if (indexes.TryGetValue(key, out var index))
            {
                _ = SyntaxFactory.ValueLines(added[index].Value, Options, "    ", SyntaxFactory.LineFeed, nameof(values));
                added[index] = added[index] with { Value = value };
            }
            else
            {
                indexes.Add(key, added.Count);
                added.Add((section, key, value));
            }
        }

        var result = replacements.Count == 0 ? this : this.ReplaceNodes(replacements.Keys, (original, _) => original.WithValue(replacements[original]));
        if (added.Count == 0)
            return result;

        // What heads a document without entries goes to the first one added to it, whichever section that is for.
        var first = 0;
        if (result.Entries.Count == 0)
        {
            result = result.SetValue(added[0].Section, added[0].Key, added[0].Value, comparer);
            first = 1;
        }

        return result.AddValues(added.Skip(first), comparer);
    }

    /// <summary>Adds properties that this document does not have, each one where <see cref="SetValue"/> adds it.</summary>
    private IniDocumentSyntax AddValues(IEnumerable<(string? Section, string Key, string Value)> values, StringComparer? comparer)
    {
        AddedProperties? global = null;
        var groups = new List<AddedProperties>();
        var groupsByName = new Dictionary<string, AddedProperties>(comparer ?? Options.SectionNameComparer);
        foreach (var (section, key, value) in values)
        {
            var keyToken = SyntaxFactory.TryKey(key, Options) ?? throw new ArgumentException($"'{key}' cannot be written as an INI key.", nameof(values));
            AddedProperties? group;
            if (section is null)
            {
                if (global is null)
                {
                    global = new AddedProperties(Header: null, NewSectionName: null);
                    groups.Add(global);
                }

                group = global;
            }
            else if (!groupsByName.TryGetValue(section, out group))
            {
                var header = GetSections(section, comparer).LastOrDefault();
                SyntaxToken? newSectionName = header is not null
                    ? null
                    : SyntaxFactory.TrySectionName(section, Options) ?? throw new ArgumentException($"'{section}' cannot be written as an INI section name.", nameof(values));
                group = new AddedProperties(header, newSectionName);
                groups.Add(group);
                groupsByName.Add(section, group);
            }

            group.Properties.Add((keyToken, value));
        }

        return AddProperties(groups, nameof(values));
    }

    /// <summary>Adds each group of properties at the end of its section, or under a new header at the end of the document, in one edit.</summary>
    private IniDocumentSyntax AddProperties(List<AddedProperties> groups, string valueParameterName)
    {
        var index = Index;
        var entries = Entries;
        var endOfLine = SyntaxFactory.GetEndOfLine(this);
        var insertions = new List<(int Index, List<IniEntrySyntax> Properties)>();
        var atEnd = new List<IniEntrySyntax>();
        var newSections = new List<IniEntrySyntax>();
        foreach (var group in groups)
        {
            if (group.NewSectionName is { } name)
            {
                var newHeader = SyntaxFactory.IniSection(name, SpecifiedOptions);
                if (entries.Count > 0 || newSections.Count > 0)
                {
                    newHeader = newHeader.WithLeadingTrivia(endOfLine);
                }

                newSections.Add(newHeader);
                foreach (var (keyToken, value) in group.Properties)
                {
                    newSections.Add(CreateProperty(keyToken, value, newSections[^1] as IniPropertySyntax, indentation: "", endOfLine, valueParameterName));
                }

                continue;
            }

            // The properties go at the end of the global section, or of the section of the header
            var headerOrdinal = group.Header is null ? -1 : index.SectionOrdinals[group.Header];
            var insertAt = headerOrdinal + 1 < index.Sections.Length ? index.EntryIndexes[index.Sections[headerOrdinal + 1]] : entries.Count;
            var sibling = LastOrNull(group.Header is null ? index.GlobalProperties : index.Properties[group.Header]);
            var indentation = "";
            if (sibling is not null)
            {
                indentation = IniPropertySyntax.GetIndentation(sibling.KeyToken.IsMissing ? sibling.SeparatorToken.LeadingTrivia : sibling.KeyToken.LeadingTrivia);
            }
            else if (group.Header is not null)
            {
                indentation = IniPropertySyntax.GetIndentation(group.Header.OpenBracketToken.LeadingTrivia);
            }

            // A line indented more than the key before it would continue its value, so the new key is indented at least as
            // much as the line it goes in front of.
            if (insertAt < entries.Count && Options.EffectiveAllowMultilineValues && IniPropertySyntax.GetIndentation(entries[insertAt].GetLeadingTrivia()) is var nextIndentation && nextIndentation.Length > indentation.Length)
            {
                indentation = nextIndentation;
            }

            var properties = new List<IniEntrySyntax>(group.Properties.Count);
            foreach (var (keyToken, value) in group.Properties)
            {
                var property = CreateProperty(keyToken, value, sibling, indentation, endOfLine, valueParameterName);
                properties.Add(property);
                sibling = property;
            }

            if (insertAt == entries.Count)
            {
                atEnd.AddRange(properties);
            }
            else
            {
                insertions.Add((insertAt, properties));
            }
        }

        var result = Insert(insertions);
        result = result.AddEntries([.. atEnd], afterTrailingComments: false);

        // The comments at the end of the document describe the section above them, or are what is left of an old one: a new
        // section goes after them.
        return result.AddEntries([.. newSections], afterTrailingComments: true);
    }

    /// <summary>Inserts each list of properties in front of the entry at its index, in one edit.</summary>
    private IniDocumentSyntax Insert(List<(int Index, List<IniEntrySyntax> Properties)> insertions)
    {
        if (insertions.Count == 0)
            return this;

        insertions.Sort((left, right) => left.Index.CompareTo(right.Index));
        var entries = Entries;
        var result = new List<IniEntrySyntax>(entries.Count + insertions.Sum(insertion => insertion.Properties.Count));
        var next = 0;
        foreach (var (index, properties) in insertions)
        {
            for (; next < index; next++)
            {
                result.Add(entries[next]);
            }

            if (index == 0)
            {
                // What heads the document stays at its head.
                var (head, body) = SplitHead(entries[0].GetLeadingTrivia());
                properties[0] = properties[0].WithLeadingTrivia([.. head, .. properties[0].GetLeadingTrivia()]);
                result.AddRange(properties);
                result.Add(entries[0].WithLeadingTrivia(body));
                next = 1;
            }
            else
            {
                result.AddRange(properties);
            }
        }

        for (; next < entries.Count; next++)
        {
            result.Add(entries[next]);
        }

        return WithEntries(SyntaxFactory.List(result));
    }

    /// <summary>Returns this document without the properties with key <paramref name="key"/> in the sections named <paramref name="section"/>.</summary>
    /// <remarks>
    /// Every one of them is removed, with the comment lines in front of it and the comment after it, so that
    /// <see cref="GetValue(string?, string, StringComparer?)"/> finds none. Comment lines that a blank line separates
    /// from it head a group of entries, or the document, and stay.
    /// </remarks>
    /// <param name="section">The name of the section, or <see langword="null"/> for the properties before the first section header.</param>
    /// <param name="key">The key of the properties.</param>
    /// <param name="comparer">How section names and keys are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> and <see cref="IniParseOptions.NameComparer"/> of <see cref="Options"/>.</param>
    /// <returns>The document without the properties, or this document when there are none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public IniDocumentSyntax RemoveProperties(string? section, string key, StringComparer? comparer = null)
    {
        var index = Index;
        var removed = GetProperties(section, key, comparer).Select(property => index.EntryIndexes[property]).ToHashSet();

        return RemoveEntries(removed);
    }

    /// <summary>Returns this document without the sections named <paramref name="name"/> and the entries under them.</summary>
    /// <remarks>
    /// Each header is removed with the comment lines in front of it and every entry up to the next header. Comment lines
    /// that a blank line separates from the header head the document, or a group of sections, and stay.
    /// </remarks>
    /// <param name="name">The name of the sections.</param>
    /// <param name="comparer">How names are compared, or <see langword="null"/> for the <see cref="IniParseOptions.SectionNameComparer"/> of <see cref="Options"/>.</param>
    /// <returns>The document without the sections, or this document when there are none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public IniDocumentSyntax RemoveSections(string name, StringComparer? comparer = null)
    {
        var index = Index;
        var count = Entries.Count;
        var removed = new HashSet<int>();
        foreach (var header in GetSections(name, comparer))
        {
            var ordinal = index.SectionOrdinals[header];
            var end = ordinal + 1 < index.Sections.Length ? index.EntryIndexes[index.Sections[ordinal + 1]] : count;
            for (var i = index.EntryIndexes[header]; i < end; i++)
            {
                removed.Add(i);
            }
        }

        return RemoveEntries(removed);
    }

    /// <summary>Returns this document with the given parts, or itself when nothing changed.</summary>
    /// <remarks>
    /// The new document keeps <see cref="Options"/>. As with any other edit, an entry that was built without options, or for
    /// other ones, is written again when these options do not read it back.
    /// </remarks>
    /// <exception cref="ArgumentException">One of <paramref name="entries"/> cannot be written so that <see cref="Options"/> read it back.</exception>
    public IniDocumentSyntax Update(SyntaxList<IniEntrySyntax> entries, SyntaxToken endOfFileToken)
    {
        if (entries.Green == Green.GetSlot(0) && endOfFileToken.Node == Green.GetSlot(1))
            return this;

        return SyntaxFactory.IniDocument(entries, endOfFileToken, SpecifiedOptions).WithAnnotationsFrom(this);
    }

    public IniDocumentSyntax WithEntries(SyntaxList<IniEntrySyntax> entries) => Update(entries, EndOfFileToken);
    public IniDocumentSyntax WithEndOfFileToken(SyntaxToken endOfFileToken) => Update(Entries, endOfFileToken);

    /// <summary>Returns this document with <paramref name="items"/> added at the end.</summary>
    /// <remarks>
    /// Every entry has to end its line, so a line break is added after the last entry and after each of
    /// <paramref name="items"/> that does not already end with one. The line breaks of <paramref name="items"/> are those
    /// of the document: its first line break, or a line feed when it has none. In a document holding nothing but trivia,
    /// such as a header comment, <paramref name="items"/> come after it.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    public IniDocumentSyntax AddEntries(params IniEntrySyntax[] items)
    {
        ArgumentNullException.ThrowIfNull(items);

        return AddEntries(items, afterTrailingComments: false);
    }

    /// <param name="items">The entries to add.</param>
    /// <param name="afterTrailingComments">Whether the entries go after the comments that end the document, rather than in front of them.</param>
    private IniDocumentSyntax AddEntries(IniEntrySyntax[] items, bool afterTrailingComments)
    {
        if (items.Length == 0)
            return this;

        var endOfLine = SyntaxFactory.GetEndOfLine(this);
        var added = items.Select(item => SyntaxFactory.EndLine(item, endOfLine, replaceLineBreaks: true, Options)).ToArray();
        var entries = Entries;
        var endOfFile = EndOfFileToken;
        if (entries.Count > 0)
        {
            var last = entries[entries.Count - 1];
            entries = entries.Replace(last, SyntaxFactory.EndLine(last, endOfLine, replaceLineBreaks: false, Options));
        }

        if (entries.Count == 0 || (afterTrailingComments && endOfFile.LeadingTrivia.Any(trivia => trivia.IsKind(SyntaxKind.CommentTrivia))))
        {
            // Everything but the whitespace after the last line break stays in front of the new entries.
            var trivia = endOfFile.LeadingTrivia;
            var split = 0;
            for (var i = 0; i < trivia.Count; i++)
            {
                if (!trivia[i].IsKind(SyntaxKind.WhitespaceTrivia) || IsByteOrderMark(trivia[i]))
                {
                    split = i + 1;
                }
            }

            if (split > 0)
            {
                List<SyntaxTrivia> head = [.. trivia.Take(split)];
                if (head[^1].IsKind(SyntaxKind.CommentTrivia))
                {
                    head.Add(endOfLine);
                }

                added[0] = added[0].WithLeadingTrivia([.. head, .. added[0].GetLeadingTrivia()]);
                endOfFile = endOfFile.WithLeadingTrivia(trivia.Skip(split));
            }
        }

        return Update(entries.AddRange(added), endOfFile);
    }

    internal ImmutableArray<IniPropertySyntax> GetSectionProperties(IniSectionSyntax section)
        => Index.Properties.TryGetValue(section, out var properties) ? properties : [];

    internal override SyntaxNode? GetNodeSlot(int index) => index == 0 ? GetRedAtZero(ref _entries) : null;
    internal override SyntaxNode? GetCachedSlot(int index) => index == 0 ? _entries : null;

    public override void Accept(IniSyntaxVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        visitor.VisitIniDocument(this);
    }

    public override TResult? Accept<TResult>(IniSyntaxVisitor<TResult> visitor)
        where TResult : default
    {
        ArgumentNullException.ThrowIfNull(visitor);

        return visitor.VisitIniDocument(this);
    }

    /// <summary>Builds a property the way <paramref name="sibling"/> is written, or as <c>key=value</c> when there is none.</summary>
    private IniPropertySyntax CreateProperty(SyntaxToken keyToken, string value, IniPropertySyntax? sibling, string indentation, SyntaxTrivia endOfLine, string valueParameterName)
    {
        var (valueToken, continuations) = SyntaxFactory.ValueLines(value, Options, indentation + "    ", endOfLine, valueParameterName);
        var separator = SyntaxFactory.Token(SyntaxKind.EqualsToken);
        if (sibling is not null && !sibling.SeparatorToken.IsMissing)
        {
            separator = SyntaxFactory.Token(sibling.SeparatorToken.Kind());
            keyToken = keyToken.WithTrailingTrivia(WhitespaceOnly(sibling.KeyToken.TrailingTrivia));
            valueToken = valueToken.WithLeadingTrivia(WhitespaceOnly(sibling.ValueToken.LeadingTrivia));
        }

        if (indentation.Length > 0)
        {
            keyToken = keyToken.WithLeadingTrivia(SyntaxFactory.Whitespace(indentation));
        }

        return SyntaxFactory.IniProperty(keyToken, separator, valueToken, SyntaxFactory.TokenList(continuations), SpecifiedOptions);

        static SyntaxTriviaList WhitespaceOnly(SyntaxTriviaList trivia)
            => trivia.All(item => item.IsKind(SyntaxKind.WhitespaceTrivia)) ? trivia : SyntaxFactory.TriviaList();
    }

    /// <summary>Returns this document without the entries at <paramref name="removed"/>, and the skipped text after them on their lines.</summary>
    /// <remarks>
    /// What heads a run of removed entries, up to its last blank line, is not theirs, and stays: the head of the document,
    /// or comment lines that head a group of entries.
    /// </remarks>
    private IniDocumentSyntax RemoveEntries(HashSet<int> removed)
    {
        if (removed.Count == 0)
            return this;

        var entries = Entries;
        var kept = new List<IniEntrySyntax>(entries.Count);
        List<SyntaxTrivia>? carried = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (removed.Contains(i) || (entry is IniSkippedTextSyntax && removed.Contains(i - 1) && removed.Add(i)))
            {
                if (!removed.Contains(i - 1))
                {
                    var head = SplitHead(GetLineStart(entry).LeadingTrivia).Head;
                    if (i == 0 || head.Any(trivia => trivia.IsKind(SyntaxKind.CommentTrivia)))
                    {
                        (carried ??= []).AddRange(head);
                    }
                }

                continue;
            }

            if (carried is not null)
            {
                var lineStart = GetLineStart(entry);
                entry = entry.ReplaceToken(lineStart, lineStart.WithLeadingTrivia([.. carried, .. SkipBlankLines(lineStart.LeadingTrivia, carried)]));
                carried = null;
            }

            kept.Add(entry);
        }

        var endOfFile = EndOfFileToken;
        if (carried is not null)
        {
            endOfFile = endOfFile.WithLeadingTrivia([.. carried, .. SkipBlankLines(endOfFile.LeadingTrivia, carried)]);
        }

        return Update(SyntaxFactory.List(kept), endOfFile);

        // The key of a line that starts with a separator is missing, and the trivia of the line is on the separator
        static SyntaxToken GetLineStart(IniEntrySyntax entry)
        {
            foreach (var token in entry.DescendantTokens())
            {
                if (token.FullSpan.Length > 0)
                    return token;
            }

            return entry.GetFirstToken();
        }

        // What is carried ends with a blank line when it has one, so the blank lines after it would double it.
        static IEnumerable<SyntaxTrivia> SkipBlankLines(SyntaxTriviaList trivia, List<SyntaxTrivia> head)
        {
            if (head.Count == 0 || !head[^1].IsKind(SyntaxKind.EndOfLineTrivia))
                return trivia;

            var start = 0;
            for (var i = 0; i < trivia.Count; i++)
            {
                if (trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    start = i + 1;
                }
                else if (!trivia[i].IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    break;
                }
            }

            return trivia.Skip(start);
        }
    }

    /// <summary>
    /// Splits the trivia in front of the first entry into what heads the document, up to and including its last blank line,
    /// and what describes the entry.
    /// </summary>
    /// <remarks>A byte order mark always heads the document.</remarks>
    private static (SyntaxTriviaList Head, SyntaxTriviaList Body) SplitHead(SyntaxTriviaList trivia)
    {
        var split = trivia.Count > 0 && IsByteOrderMark(trivia[0]) ? 1 : 0;
        var lineHasComment = false;
        for (var i = 0; i < trivia.Count; i++)
        {
            if (trivia[i].IsKind(SyntaxKind.CommentTrivia))
            {
                lineHasComment = true;
            }
            else if (trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (!lineHasComment)
                {
                    split = i + 1;
                }

                lineHasComment = false;
            }
        }

        return (SyntaxFactory.TriviaList(trivia.Take(split)), SyntaxFactory.TriviaList(trivia.Skip(split)));
    }

    private static IniPropertySyntax? LastOrNull(ImmutableArray<IniPropertySyntax> properties) => properties.Length > 0 ? properties[^1] : null;

    private static bool IsByteOrderMark(SyntaxTrivia trivia) => trivia.IsKind(SyntaxKind.WhitespaceTrivia) && trivia.ToFullString() is "\uFEFF";

    /// <summary>Where each section header and property sits, worked out once per document.</summary>
    /// <remarks>The lists it hands out are immutable, as the document that shares them is.</remarks>
    private sealed class SectionIndex
    {
        private NameIndex? _names;

        public SectionIndex(SyntaxList<IniEntrySyntax> entries)
        {
            var sections = ImmutableArray.CreateBuilder<IniSectionSyntax>();
            var current = ImmutableArray.CreateBuilder<IniPropertySyntax>();
            IniSectionSyntax? currentSection = null;
            for (var i = 0; i < entries.Count; i++)
            {
                switch (entries[i])
                {
                    case IniSectionSyntax section:
                        // ToImmutable copies the properties to an array of their size, and Clear keeps the buffer for the next section
                        AddProperties(currentSection, current.ToImmutable());
                        current.Clear();
                        currentSection = section;
                        SectionOrdinals.Add(section, sections.Count);
                        sections.Add(section);
                        EntryIndexes.Add(section, i);
                        break;

                    case IniPropertySyntax property:
                        current.Add(property);
                        EntryIndexes.Add(property, i);
                        break;
                }
            }

            AddProperties(currentSection, current.ToImmutable());
            Sections = sections.DrainToImmutable();
        }

        public ImmutableArray<IniPropertySyntax> GlobalProperties { get; private set; }
        public ImmutableArray<IniSectionSyntax> Sections { get; }
        public Dictionary<IniSectionSyntax, int> SectionOrdinals { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<IniSectionSyntax, ImmutableArray<IniPropertySyntax>> Properties { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<IniEntrySyntax, int> EntryIndexes { get; } = new(ReferenceEqualityComparer.Instance);

        private void AddProperties(IniSectionSyntax? section, ImmutableArray<IniPropertySyntax> properties)
        {
            if (section is null)
            {
                GlobalProperties = properties;
            }
            else
            {
                Properties.Add(section, properties);
            }
        }

        /// <summary>Gets the sections and properties by name, as <paramref name="options"/> compare names.</summary>
        /// <remarks>Only the options of the document are ever asked for, so the first ones asked for are the ones kept.</remarks>
        public NameIndex GetNames(IniParseOptions options)
        {
            var names = Volatile.Read(ref _names);
            if (names is null)
            {
                names = new NameIndex(this, options.SectionNameComparer, options.NameComparer);
                names = Interlocked.CompareExchange(ref _names, names, comparand: null) ?? names;
            }

            return names;
        }
    }

    /// <summary>The section headers and properties of a document by name, so that looking one up does not read them all.</summary>
    /// <remarks>Sections that share a name are one section, whose properties are in source order.</remarks>
    private sealed class NameIndex
    {
        private readonly Dictionary<string, NamedSection> _sections;
        private readonly Dictionary<string, List<IniPropertySyntax>> _globalProperties;

        public NameIndex(SectionIndex index, StringComparer sectionComparer, StringComparer keyComparer)
        {
            _sections = new(sectionComparer);
            foreach (var header in index.Sections)
            {
                if (header.NameToken.IsMissing)
                    continue;

                if (!_sections.TryGetValue(header.Name, out var section))
                {
                    section = new NamedSection([], new(keyComparer));
                    _sections.Add(header.Name, section);
                }

                section.Headers.Add(header);
                AddByKey(section.Properties, index.Properties[header]);
            }

            _globalProperties = new(keyComparer);
            AddByKey(_globalProperties, index.GlobalProperties);
        }

        public ReadOnlyCollection<IniSectionSyntax> GetSections(string name) => _sections.TryGetValue(name, out var section) ? section.Headers.AsReadOnly() : ReadOnlyCollection<IniSectionSyntax>.Empty;

        public ReadOnlyCollection<IniPropertySyntax> GetProperties(string? section, string key)
        {
            var properties = section is null ? _globalProperties : _sections.TryGetValue(section, out var named) ? named.Properties : null;

            return properties is not null && properties.TryGetValue(key, out var result) ? result.AsReadOnly() : ReadOnlyCollection<IniPropertySyntax>.Empty;
        }

        private static void AddByKey(Dictionary<string, List<IniPropertySyntax>> result, ImmutableArray<IniPropertySyntax> properties)
        {
            foreach (var property in properties)
            {
                if (property.KeyToken.IsMissing)
                    continue;

                if (!result.TryGetValue(property.Key, out var list))
                {
                    list = [];
                    result.Add(property.Key, list);
                }

                list.Add(property);
            }
        }

        private readonly record struct NamedSection(List<IniSectionSyntax> Headers, Dictionary<string, List<IniPropertySyntax>> Properties);
    }

    /// <summary>The properties to add to one section: the one under <paramref name="Header"/>, a new one named <paramref name="NewSectionName"/>, or the global one.</summary>
    /// <param name="Header">The last header of the section, when the document has it.</param>
    /// <param name="NewSectionName">The name of the section, when the document does not have it.</param>
    private sealed record AddedProperties(IniSectionSyntax? Header, SyntaxToken? NewSectionName)
    {
        public List<(SyntaxToken Key, string Value)> Properties { get; } = [];
    }
}
