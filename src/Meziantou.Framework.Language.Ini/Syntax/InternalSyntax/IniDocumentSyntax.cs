using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Syntax;
using GreenList = Meziantou.Framework.Language.InternalSyntax.SyntaxList;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Ini.Syntax.InternalSyntax;

/// <summary>A whole INI document: its entries, the end of the text, and the options it is read with.</summary>
/// <remarks>
/// The options travel with the document through every edit, because an edit has to write values the way the document
/// reads them, and an edited document belongs to no <see cref="IniSyntaxTree"/> that could say.
/// </remarks>
internal sealed class IniDocumentSyntax : IniSyntaxNode
{
    private readonly GreenNode? _entries;
    private readonly GreenNode _endOfFileToken;

    /// <summary>Creates a document from entries that already end their lines, such as the ones the parser reads.</summary>
    public IniDocumentSyntax(GreenNode? entries, GreenNode endOfFileToken, IniParseOptions? options)
        : this(entries, endOfFileToken, options, diagnostics: null, annotations: null)
    {
    }

    private IniDocumentSyntax(GreenNode? entries, GreenNode endOfFileToken, IniParseOptions? options, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.IniDocument, diagnostics, annotations)
    {
        SlotCount = 2;
        AdjustFlagsAndWidth(entries);
        _entries = entries;
        AdjustFlagsAndWidth(endOfFileToken);
        _endOfFileToken = endOfFileToken;
        SpecifiedOptions = options;
    }

    /// <summary>Gets the options the document is read with.</summary>
    public IniParseOptions Options => SpecifiedOptions ?? IniParseOptions.Default;

    /// <summary>Gets the options the document was parsed with, or given, or <see langword="null"/> for one built from entries alone.</summary>
    /// <remarks>
    /// A document built from entries alone keeps the text of each one as it was built, since its entries can be written for
    /// options the document is given only later, by <see cref="IniSyntaxTree.Create(Ini.IniDocumentSyntax, IniParseOptions?, string?)"/>.
    /// </remarks>
    public IniParseOptions? SpecifiedOptions { get; }

    /// <summary>Creates a document from entries built or edited by hand, writing them so that they read back as the same entries.</summary>
    /// <exception cref="ArgumentException">An entry cannot be written so that <paramref name="options"/> read it back.</exception>
    public static IniDocumentSyntax Create(GreenNode? entries, GreenNode endOfFileToken, IniParseOptions? options)
    {
        entries = KeepEntriesApart(entries, ref endOfFileToken, options);

        return new(entries, endOfFileToken, options);
    }

    public IniDocumentSyntax WithOptions(IniParseOptions options)
        => ReferenceEquals(options, SpecifiedOptions) ? this : new IniDocumentSyntax(_entries, _endOfFileToken, options, GetDiagnostics(), GetAnnotations());

    internal override GreenNode? GetSlot(int index) => index switch
    {
        0 => _entries,
        1 => _endOfFileToken,
        _ => null,
    };

    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots)
    {
        var endOfFileToken = RequiredSlot(slots[1]);
        var entries = KeepEntriesApart(slots[0], ref endOfFileToken, SpecifiedOptions);

        return new IniDocumentSyntax(entries, endOfFileToken, SpecifiedOptions, GetDiagnostics(), GetAnnotations());
    }

    internal override bool IsListSlot(int index) => index is 0;
    internal override bool CanContain(int index, GreenNode child) => index is 0 && child is IniEntrySyntax;
    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new IniDocumentSyntax(_entries, _endOfFileToken, SpecifiedOptions, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new IniDocumentSyntax(_entries, _endOfFileToken, SpecifiedOptions, GetDiagnostics(), annotations);
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Ini.IniDocumentSyntax(this, parent, position);

    /// <summary>Keeps every entry of an edited document on lines of its own, so that it reads back as the same entries.</summary>
    /// <remarks>
    /// <para>
    /// Every entry the parser reads meets these rules already, which keeps an edit from touching any line other than the
    /// ones it changes:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// An entry ends its line when another entry follows it, or when a comment follows it at the end of the document. The
    /// line break added is the first one of the document, or a line feed.
    /// </item>
    /// <item>
    /// The lines of a value end before the lines it continues on.
    /// </item>
    /// <item>
    /// Skipped text stays on the line of the section header it follows. Skipped text that no longer follows its header is
    /// moved back after it, or removed with it when the header is gone.
    /// </item>
    /// <item>
    /// In the git dialect, a value that ends the text with a backslash is followed by a blank line once its line ends, so
    /// that it does not continue on the entry after it; see <see cref="EndLine"/>.
    /// </item>
    /// <item>
    /// An entry that was not written for the options of the document is written again if they do not read it back; see
    /// <see cref="EntryAdapter"/>.
    /// </item>
    /// <item>
    /// A byte order mark stays at the start of the document, whatever is inserted in front of the entry that held it.
    /// </item>
    /// <item>
    /// With <see cref="IniParseOptions.AllowMultilineValues"/>, an entry after a property is indented no more than its key,
    /// so that it does not continue its value, and the lines a value continues on are indented more than its key.
    /// </item>
    /// </list>
    /// </remarks>
    /// <param name="entries">The entries.</param>
    /// <param name="endOfFileToken">The end of the document, which loses the byte order mark it holds when entries come before it.</param>
    /// <param name="specifiedOptions">The options of the document, or <see langword="null"/> when it was given none.</param>
    /// <exception cref="ArgumentException">An entry cannot be written so that the options read it back.</exception>
    private static GreenNode? KeepEntriesApart(GreenNode? entries, ref GreenNode endOfFileToken, IniParseOptions? specifiedOptions)
    {
        var options = specifiedOptions ?? IniParseOptions.Default;
        var items = GreenNodeList.ToArray(entries);
        var changed = false;
        if (specifiedOptions is not null)
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (items[i] is IniEntrySyntax item && EntryAdapter.Adapt(item, specifiedOptions) is var adapted && !ReferenceEquals(adapted, item))
                {
                    items[i] = adapted;
                    changed = true;
                }
            }
        }

        changed |= KeepSkippedTextWithItsHeader(ref items, options);
        changed |= KeepByteOrderMarkFirst(items, ref endOfFileToken);
        GreenNode? endOfLine = null;
        for (var i = 0; i < items.Length; i++)
        {
            var entry = items[i];
            if (entry is null)
                continue;

            if (entry.RawKind == (int)SyntaxKind.IniProperty)
            {
                entry = EndValueLines(entry, ref endOfLine, entries, options);
            }

            var next = i + 1 < items.Length ? items[i + 1] : null;
            var needsEndOfLine = next is null ? StartsWithComment((endOfFileToken as GreenToken)?.LeadingTrivia) : next.RawKind != (int)SyntaxKind.IniSkippedText;
            if (needsEndOfLine && !EndsItsLine(entry, options))
            {
                entry = EndLine(entry, GetEndOfLine(ref endOfLine, entries, options), options);
            }

            if (!ReferenceEquals(entry, items[i]))
            {
                items[i] = entry;
                changed = true;
            }
        }

        if (options.EffectiveAllowMultilineValues)
        {
            changed |= KeepEntriesOutOfValues(items);
        }

        return changed ? SyntaxFactory.List(items) : entries;
    }

    /// <summary>Adds <paramref name="endOfLine"/> after an entry that does not end its line.</summary>
    /// <remarks>
    /// In the git dialect, a value that ends the text with a backslash would continue on the next line once the line ends: a
    /// blank line ends it there. A carriage return that ends the text is a character of the line, which a line feed would
    /// turn into a line break: the line ends with <c>\r\n</c> then.
    /// </remarks>
    internal static GreenNode EndLine(GreenNode entry, GreenNode endOfLine, IniParseOptions options)
    {
        if (!options.IsGit)
            return SyntaxNodeRemover.AppendTrailingTrivia(entry, endOfLine);

        if (entry.ToFullString() is [.., '\r'] && endOfLine.ToFullString() is "\n")
        {
            endOfLine = SyntaxFactory.Trivia(SyntaxKind.EndOfLineTrivia, "\r\n");
        }

        var continues = entry.GetLastTerminal() is GreenToken { RawKind: (int)SyntaxKind.ValueToken, TrailingTrivia: null } value && Lexer.EndsWithLineContinuation(value.Text);
        entry = SyntaxNodeRemover.AppendTrailingTrivia(entry, endOfLine);
        return continues ? SyntaxNodeRemover.AppendTrailingTrivia(entry, endOfLine) : entry;
    }

    /// <summary>Keeps a byte order mark at the start of the document, when an edit put something in front of it or removed what followed it.</summary>
    /// <returns>Whether any entry changed.</returns>
    private static bool KeepByteOrderMarkFirst(GreenNode?[] items, ref GreenNode endOfFileToken)
    {
        var start = Array.FindIndex(items, item => item is { FullWidth: > 0 });
        if (start < 0)
            return false;

        var changed = false;
        var hasByteOrderMark = false;
        for (var i = start + 1; i < items.Length; i++)
        {
            if (items[i] is { } item && FirstToken(item) is { } token && StartsWithByteOrderMark(token.LeadingTrivia))
            {
                items[i] = ReplaceToken(item, token, WithoutByteOrderMark(token));
                hasByteOrderMark = true;
                changed = true;
            }
        }

        if (endOfFileToken is GreenToken endOfFile && StartsWithByteOrderMark(endOfFile.LeadingTrivia))
        {
            endOfFileToken = WithoutByteOrderMark(endOfFile);
            hasByteOrderMark = true;
        }

        // A U+FEFF that starts the text is a byte order mark. One that starts a key, now that what was in front of it is
        // gone, stays part of the key behind a byte order mark.
        if (FirstToken(items[start]!) is { } first && !StartsWithByteOrderMark(first.LeadingTrivia) && (hasByteOrderMark || (first.LeadingTrivia is null && first.Text is ['\ufeff', ..])))
        {
            items[start] = ReplaceToken(items[start]!, first, first.WithTrivia(GreenList.Concat(SyntaxFactory.Trivia(SyntaxKind.WhitespaceTrivia, "\ufeff"), first.LeadingTrivia), first.TrailingTrivia));
            changed = true;
        }

        return changed;

        static bool StartsWithByteOrderMark(GreenNode? trivia)
            => GreenNodeList.Count(trivia) > 0 && GreenNodeList.ElementAt(trivia, 0) is { RawKind: (int)SyntaxKind.WhitespaceTrivia, FullWidth: 1 } first && first.ToFullString() is "\ufeff";

        static GreenToken WithoutByteOrderMark(GreenToken token)
            => token.WithTrivia(SyntaxFactory.List(GreenNodeList.ToArray(token.LeadingTrivia).AsSpan(1)), token.TrailingTrivia);
    }

    /// <summary>Moves skipped text back after the section header whose line it is on, or removes it when that header is gone.</summary>
    /// <returns>Whether anything was moved or removed.</returns>
    private static bool KeepSkippedTextWithItsHeader(ref GreenNode?[] items, IniParseOptions options)
    {
        var hasStrayText = false;
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i]?.RawKind == (int)SyntaxKind.IniSkippedText && !OwnsSkippedText(i > 0 ? items[i - 1] : null, options))
            {
                hasStrayText = true;
                break;
            }
        }

        if (!hasStrayText)
            return false;

        var result = new List<GreenNode?>(items.Length);

        // A header that does not end its line, and that no skipped text follows yet: the text was on its line.
        var openHeader = -1;
        foreach (var item in items)
        {
            if (item?.RawKind == (int)SyntaxKind.IniSkippedText)
            {
                if (result.Count > 0 && OwnsSkippedText(result[^1], options))
                {
                    result.Add(item);
                }
                else if (openHeader >= 0)
                {
                    result.Insert(openHeader + 1, item);
                }

                openHeader = -1;
                continue;
            }

            result.Add(item);
            if (item?.RawKind == (int)SyntaxKind.IniSection)
            {
                openHeader = EndsItsLine(item, options) ? -1 : result.Count - 1;
            }
        }

        items = [.. result];
        return true;

        // The parser keeps skipped text only after a section header, on the line of the header.
        static bool OwnsSkippedText(GreenNode? previous, IniParseOptions options) => previous?.RawKind == (int)SyntaxKind.IniSection && !EndsItsLine(previous, options);
    }

    /// <summary>Ends the lines of a value that continues on the lines below it, but the last one.</summary>
    private static GreenNode EndValueLines(GreenNode property, ref GreenNode? endOfLine, GreenNode? entries, IniParseOptions options)
    {
        var continuations = property.GetSlot(3);
        var count = GreenNodeList.Count(continuations);
        if (count == 0)
            return property;

        var value = property.GetSlot(2) as GreenToken;
        if (value is not null && !HasEndOfLine(value.TrailingTrivia, options))
        {
            value = value.WithTrivia(value.LeadingTrivia, GreenList.Concat(value.TrailingTrivia, GetEndOfLine(ref endOfLine, entries, options)));
        }

        GreenNode?[]? lines = null;
        for (var i = 0; i < count - 1; i++)
        {
            if (GreenNodeList.ElementAt(continuations, i) is GreenToken line && !HasEndOfLine(line.TrailingTrivia, options))
            {
                lines ??= GreenNodeList.ToArray(continuations);
                lines[i] = line.WithTrivia(line.LeadingTrivia, GreenList.Concat(line.TrailingTrivia, GetEndOfLine(ref endOfLine, entries, options)));
            }
        }

        if (ReferenceEquals(value, property.GetSlot(2)) && lines is null)
            return property;

        return property.WithSlots([property.GetSlot(0), property.GetSlot(1), value, lines is null ? continuations : SyntaxFactory.List(lines)])!;
    }

    /// <summary>Indents the lines of a document read with multiline values so that each one is read as it was written.</summary>
    /// <returns>Whether any line was indented again.</returns>
    private static bool KeepEntriesOutOfValues(GreenNode?[] items)
    {
        var changed = false;

        // The indentation of the key of the property the next line would continue, if it were indented more.
        string? keyIndentation = null;
        for (var i = 0; i < items.Length; i++)
        {
            var entry = items[i];
            if (entry is null || entry.RawKind == (int)SyntaxKind.IniSkippedText)
                continue;

            if (keyIndentation is not null && FirstToken(entry) is { } first && GetIndentation(first.LeadingTrivia).Length > keyIndentation.Length)
            {
                entry = ReplaceToken(entry, first, WithIndentation(first, keyIndentation));
            }

            keyIndentation = null;
            if (entry.RawKind == (int)SyntaxKind.IniProperty && entry.GetSlot(1) is { IsMissing: false })
            {
                keyIndentation = FirstToken(entry) is { } key ? GetIndentation(key.LeadingTrivia) : "";
                entry = IndentValueLines(entry, keyIndentation);
            }

            if (!ReferenceEquals(entry, items[i]))
            {
                items[i] = entry;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Indents the lines a value continues on more than its key, which they would not continue otherwise.</summary>
    private static GreenNode IndentValueLines(GreenNode property, string keyIndentation)
    {
        var continuations = property.GetSlot(3);
        var count = GreenNodeList.Count(continuations);
        GreenNode?[]? lines = null;
        for (var i = 0; i < count; i++)
        {
            if (GreenNodeList.ElementAt(continuations, i) is GreenToken line && GetIndentation(line.LeadingTrivia).Length <= keyIndentation.Length)
            {
                lines ??= GreenNodeList.ToArray(continuations);
                lines[i] = WithIndentation(line, keyIndentation + "    ");
            }
        }

        return lines is null ? property : property.WithSlots([property.GetSlot(0), property.GetSlot(1), property.GetSlot(2), SyntaxFactory.List(lines)])!;
    }

    /// <summary>Gets the first token of an entry that has text or trivia, which is where its line starts.</summary>
    internal static GreenToken? FirstToken(GreenNode entry)
    {
        for (var i = 0; i < entry.SlotCount; i++)
        {
            var slot = entry.GetSlot(i);
            var count = GreenNodeList.Count(slot);
            for (var j = 0; j < count; j++)
            {
                if (GreenNodeList.ElementAt(slot, j) is GreenToken { FullWidth: > 0 } token)
                    return token;
            }
        }

        return null;
    }

    /// <summary>Returns <paramref name="entry"/> with <paramref name="oldToken"/>, one of the tokens in its slots, replaced.</summary>
    private static GreenNode ReplaceToken(GreenNode entry, GreenToken oldToken, GreenToken newToken)
    {
        var slots = new GreenNode?[entry.SlotCount];
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = entry.GetSlot(i);
            if (ReferenceEquals(slot, oldToken))
            {
                slot = newToken;
            }
            else if (slot is { IsList: true })
            {
                var items = GreenNodeList.ToArray(slot);
                var index = Array.IndexOf(items, oldToken);
                if (index >= 0)
                {
                    items[index] = newToken;
                    slot = SyntaxFactory.List(items);
                }
            }

            slots[i] = slot;
        }

        return entry.WithSlots(slots)!;
    }

    /// <summary>Gets the whitespace at the start of the line of a token whose leading trivia is <paramref name="trivia"/>.</summary>
    /// <remarks>A byte order mark does not indent a line, as the lexer does not count it.</remarks>
    internal static string GetIndentation(GreenNode? trivia)
    {
        var indentation = "";
        var count = GreenNodeList.Count(trivia);
        for (var i = 0; i < count; i++)
        {
            var item = GreenNodeList.ElementAt(trivia, i);
            indentation = item?.RawKind == (int)SyntaxKind.WhitespaceTrivia ? indentation + item.ToFullString() : "";
        }

        return indentation.Replace("\ufeff", "", StringComparison.Ordinal);
    }

    /// <summary>Returns <paramref name="token"/> indented by <paramref name="indentation"/> on its line.</summary>
    private static GreenToken WithIndentation(GreenToken token, string indentation)
    {
        var trivia = GreenNodeList.ToArray(token.LeadingTrivia);
        var lineStart = 0;
        for (var i = 0; i < trivia.Length; i++)
        {
            if (trivia[i]?.RawKind is (int)SyntaxKind.EndOfLineTrivia or (int)SyntaxKind.CommentTrivia || trivia[i]?.ToFullString() is "\ufeff")
            {
                lineStart = i + 1;
            }
        }

        GreenNode?[] leading = indentation.Length == 0 ? trivia[..lineStart] : [.. trivia[..lineStart], SyntaxFactory.Trivia(SyntaxKind.WhitespaceTrivia, indentation)];
        return token.WithTrivia(SyntaxFactory.List(leading), token.TrailingTrivia);
    }

    internal static bool EndsItsLine(GreenNode entry, IniParseOptions options) => HasEndOfLine((entry.GetLastTerminal() as GreenToken)?.TrailingTrivia, options);

    private static bool HasEndOfLine(GreenNode? trivia, IniParseOptions options)
    {
        var count = GreenNodeList.Count(trivia);
        for (var i = 0; i < count; i++)
        {
            if (GreenNodeList.ElementAt(trivia, i) is { } item && IsEndOfLine(item, options))
                return true;
        }

        return false;
    }

    /// <summary>Determines whether trivia ends a line in the dialect: an entry of another document can bring a <c>\r</c>, which git does not read as a line break.</summary>
    private static bool IsEndOfLine(GreenNode trivia, IniParseOptions options)
        => trivia.RawKind == (int)SyntaxKind.EndOfLineTrivia && !(options.IsGit && trivia.ToFullString() is "\r");

    /// <summary>Determines whether a comment comes before the first line break of <paramref name="trivia"/>, so it would join the line before it.</summary>
    private static bool StartsWithComment(GreenNode? trivia)
    {
        var count = GreenNodeList.Count(trivia);
        for (var i = 0; i < count; i++)
        {
            switch ((SyntaxKind?)GreenNodeList.ElementAt(trivia, i)?.RawKind)
            {
                case SyntaxKind.EndOfLineTrivia:
                    return false;
                case SyntaxKind.CommentTrivia:
                    return true;
            }
        }

        return false;
    }

    private static GreenNode GetEndOfLine(ref GreenNode? endOfLine, GreenNode? entries, IniParseOptions options)
        => endOfLine ??= FindEndOfLine(entries, options) ?? SyntaxFactory.Trivia(SyntaxKind.EndOfLineTrivia, "\n");

    private static GreenNode? FindEndOfLine(GreenNode? entries, IniParseOptions options)
    {
        var count = GreenNodeList.Count(entries);
        for (var i = 0; i < count; i++)
        {
            var trailing = (GreenNodeList.ElementAt(entries, i)?.GetLastTerminal() as GreenToken)?.TrailingTrivia;
            var triviaCount = GreenNodeList.Count(trailing);
            for (var j = 0; j < triviaCount; j++)
            {
                var trivia = GreenNodeList.ElementAt(trailing, j);
                if (trivia is not null && IsEndOfLine(trivia, options))
                    return trivia;
            }
        }

        return null;
    }
}
