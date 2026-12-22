using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Language.Syntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Toml.Syntax.InternalSyntax;

/// <summary>A whole TOML document: its entries and the end of the text.</summary>
internal sealed class TomlDocumentSyntax : TomlSyntaxNode
{
    private readonly GreenNode? _entries;
    private readonly GreenNode _endOfFileToken;

    /// <summary>Creates a document from entries that already end their lines, such as the ones the parser reads.</summary>
    public TomlDocumentSyntax(GreenNode? entries, GreenNode endOfFileToken)
        : this(entries, endOfFileToken, diagnostics: null, annotations: null)
    {
    }

    private TomlDocumentSyntax(GreenNode? entries, GreenNode endOfFileToken, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
        : base(SyntaxKind.TomlDocument, diagnostics, annotations)
    {
        SlotCount = 2;
        AdjustFlagsAndWidth(entries);
        _entries = entries;
        AdjustFlagsAndWidth(endOfFileToken);
        _endOfFileToken = endOfFileToken;
    }

    /// <summary>Creates a document from entries built or edited by hand, ending the line of each one that needs it.</summary>
    public static TomlDocumentSyntax Create(GreenNode? entries, GreenNode endOfFileToken) => Create(entries, endOfFileToken, diagnostics: null, annotations: null);

    private static TomlDocumentSyntax Create(GreenNode? entries, GreenNode endOfFileToken, SyntaxDiagnosticInfo[]? diagnostics, SyntaxAnnotation[]? annotations)
    {
        entries = KeepEntriesApart(entries, ref endOfFileToken);

        return new TomlDocumentSyntax(entries, endOfFileToken, diagnostics, annotations);
    }

    internal override GreenNode? GetSlot(int index) => index switch
    {
        0 => _entries,
        1 => _endOfFileToken,
        _ => null,
    };

    internal override GreenNode? WithSlots(ReadOnlySpan<GreenNode?> slots) => Create(slots[0], RequiredSlot(slots[1]), GetDiagnostics(), GetAnnotations());
    internal override bool IsListSlot(int index) => index is 0;
    internal override bool CanContain(int index, GreenNode child) => index is 0 && child is TomlEntrySyntax;
    internal override GreenNode SetDiagnostics(SyntaxDiagnosticInfo[]? diagnostics) => new TomlDocumentSyntax(_entries, _endOfFileToken, diagnostics, GetAnnotations());
    internal override GreenNode SetAnnotations(SyntaxAnnotation[]? annotations) => new TomlDocumentSyntax(_entries, _endOfFileToken, GetDiagnostics(), annotations);
    internal override SyntaxNode CreateRed(SyntaxNode? parent, int position) => new Toml.TomlDocumentSyntax(this, parent, position);

    /// <summary>Keeps every entry on lines of its own and reading as itself, whatever an edit did around it.</summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>
    /// An entry followed by another one, or by a comment at the end of the document, gets a line break after it, unless
    /// what follows starts on a line of its own. Only the skipped text the parser keeps after an entry on its line may
    /// follow it there, so an entry followed by such text is left as it is, and so is one followed by skipped text that was
    /// not parsed, as it can be either. A comment in front of an entry ends its line
    /// too, or it would hide the entry.
    /// </item>
    /// <item>
    /// The text the parser skipped after an entry goes with that entry: on a line of its own, it could read as an entry.
    /// </item>
    /// <item>
    /// A byte order mark stays at the start of the document, whatever is inserted in front of the entry that held it.
    /// </item>
    /// </list>
    /// <para>
    /// Every document the parser reads meets this already, which keeps an edit from touching any line other than the
    /// ones it changes. The line break added is the first one of the document, or a line feed.
    /// </para>
    /// </remarks>
    /// <param name="entries">The entries.</param>
    /// <param name="endOfFileToken">The end of the document, whose leading trivia can move to the entries, and the other way.</param>
    private static GreenNode? KeepEntriesApart(GreenNode? entries, ref GreenNode endOfFileToken)
    {
        var items = GreenNodeList.ToArray(entries);
        var changed = KeepSkippedTextWithItsEntry(ref items, ref endOfFileToken);
        changed |= KeepByteOrderMarkFirst(items, ref endOfFileToken);
        GreenNode? endOfLine = null;
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i] is not { } entry)
                continue;

            if (CommentLines.GetOpenCommentIndex((entry.GetFirstTerminal() as GreenToken)?.LeadingTrivia) >= 0)
            {
                entry = CommentLines.EndLeadingComment(entry, endOfLine ??= CommentLines.FindEndOfLine([.. items, endOfFileToken]));
            }

            var needsEndOfLine = i + 1 < items.Length
                ? items[i + 1] is { } next && !StartsOnNewLine(next) && !(next is TomlSkippedTextSyntax { IsRestOfLine: not false } && CanBeFollowed(entry))
                : StartsWithComment(endOfFileToken);
            if (needsEndOfLine && !EndsItsLine(entry))
            {
                entry = SyntaxNodeRemover.AppendTrailingTrivia(entry, endOfLine ??= CommentLines.FindEndOfLine([.. items, endOfFileToken]));
            }

            if (!ReferenceEquals(entry, items[i]))
            {
                items[i] = entry;
                changed = true;
            }
        }

        return changed ? SyntaxFactory.List(items) : entries;
    }

    /// <summary>Moves the text skipped after an entry back on the line of that entry, or removes it when the entry is gone.</summary>
    /// <returns>Whether anything was moved or removed.</returns>
    private static bool KeepSkippedTextWithItsEntry(ref GreenNode?[] items, ref GreenNode endOfFileToken)
    {
        var canBeStray = false;
        for (var i = 0; i < items.Length && !canBeStray; i++)
        {
            canBeStray = items[i] is TomlSkippedTextSyntax { IsRestOfLine: true } && !(i > 0 && items[i - 1] is TomlEntrySyntax { HasSkippedTextOnItsLine: true } previous && IsOpen(previous));
        }

        if (!canBeStray)
            return false;

        var result = new List<GreenNode?>(items.Length);

        // The last entry that does not end its line, and that no skipped text follows yet, preferring the one that had some:
        // the text was on its line.
        var openEntry = -1;
        GreenNode? orphanTrivia = null;
        foreach (var item in items)
        {
            if (item is TomlSkippedTextSyntax { IsRestOfLine: true })
            {
                if (openEntry >= 0)
                {
                    result.Insert(openEntry + 1, item);
                }
                else
                {
                    // The lines in front of the entry that is gone, when the edit keeps them, are in front of this text.
                    orphanTrivia = SyntaxFactory.Concat(orphanTrivia, GetWholeLines((item.GetFirstTerminal() as GreenToken)?.LeadingTrivia));
                }

                openEntry = -1;
                continue;
            }

            result.Add(orphanTrivia is null || item is null ? item : SyntaxNodeRemover.PrependLeadingTrivia(item, orphanTrivia));
            if (item is not null)
            {
                orphanTrivia = null;
                if (IsOpen(item) && (openEntry < 0 || item is TomlEntrySyntax { HasSkippedTextOnItsLine: true } || result[openEntry] is not TomlEntrySyntax { HasSkippedTextOnItsLine: true }))
                {
                    openEntry = result.Count - 1;
                }
                else if (!IsOpen(item) && !(openEntry >= 0 && result[openEntry] is TomlEntrySyntax { HasSkippedTextOnItsLine: true }))
                {
                    openEntry = -1;
                }
            }
        }

        if (orphanTrivia is not null)
        {
            endOfFileToken = SyntaxNodeRemover.PrependLeadingTrivia(endOfFileToken, orphanTrivia);
        }

        items = [.. result];
        return true;

        static bool IsOpen(GreenNode? entry) => entry is not (null or TomlSkippedTextSyntax) && CanBeFollowed(entry);
    }

    /// <summary>Determines whether something can follow <paramref name="entry"/> on its line: the line is not over, and no comment would hide what follows.</summary>
    private static bool CanBeFollowed(GreenNode entry)
        => !EndsItsLine(entry) && CommentLines.GetOpenCommentIndex((entry.GetLastTerminal() as GreenToken)?.TrailingTrivia) < 0;

    /// <summary>Gets the part of <paramref name="trivia"/> up to its last line break.</summary>
    private static GreenNode? GetWholeLines(GreenNode? trivia)
    {
        var items = GreenNodeList.ToArray(trivia);
        var end = Array.FindLastIndex(items, item => item?.RawKind == (int)SyntaxKind.EndOfLineTrivia);

        return SyntaxFactory.List(items.AsSpan(0, end + 1));
    }

    /// <summary>Keeps a byte order mark at the start of the document, when an edit put something in front of it.</summary>
    /// <returns>Whether any entry changed.</returns>
    private static bool KeepByteOrderMarkFirst(GreenNode?[] items, ref GreenNode endOfFileToken)
    {
        var start = Array.FindIndex(items, item => item is { FullWidth: > 0 });
        if (start < 0)
            return false;

        var changed = false;
        GreenNode? byteOrderMark = null;
        for (var i = start + 1; i < items.Length; i++)
        {
            if (items[i] is { } item && GetByteOrderMark(item) is { } mark)
            {
                items[i] = SyntaxNodeRemover.ReplaceEdgeToken(item, first: true, WithoutByteOrderMark);
                byteOrderMark = mark;
                changed = true;
            }
        }

        if (GetByteOrderMark(endOfFileToken) is { } endMark)
        {
            endOfFileToken = WithoutByteOrderMark((GreenToken)endOfFileToken);
            byteOrderMark = endMark;
        }

        if (byteOrderMark is not null && GetByteOrderMark(items[start]!) is null)
        {
            items[start] = SyntaxNodeRemover.PrependLeadingTrivia(items[start]!, byteOrderMark);
            changed = true;
        }

        return changed;

        // A U+FEFF anywhere else is whitespace TOML does not allow: it is reported, and stays where it is.
        static GreenNode? GetByteOrderMark(GreenNode node)
            => (node.GetFirstTerminal() as GreenToken)?.LeadingTrivia is { } leading && GreenNodeList.ElementAt(leading, 0) is { RawKind: (int)SyntaxKind.WhitespaceTrivia, FullWidth: 1, ContainsDiagnostics: false } first && first.ToFullString() is "\ufeff" ? first : null;

        static GreenToken WithoutByteOrderMark(GreenToken token)
            => token.WithTrivia(SyntaxFactory.List(GreenNodeList.ToArray(token.LeadingTrivia).AsSpan(1)), token.TrailingTrivia);
    }

    private static bool EndsItsLine(GreenNode entry)
    {
        var trailing = (entry.GetLastTerminal() as GreenToken)?.TrailingTrivia;
        var count = GreenNodeList.Count(trailing);
        for (var i = 0; i < count; i++)
        {
            if (GreenNodeList.ElementAt(trailing, i)?.RawKind == (int)SyntaxKind.EndOfLineTrivia)
                return true;
        }

        return false;
    }

    /// <summary>Determines whether the trivia in front of <paramref name="entry"/> breaks the line before anything else can join it.</summary>
    private static bool StartsOnNewLine(GreenNode entry)
    {
        var leading = (entry.GetFirstTerminal() as GreenToken)?.LeadingTrivia;
        var count = GreenNodeList.Count(leading);
        for (var i = 0; i < count; i++)
        {
            switch ((SyntaxKind?)GreenNodeList.ElementAt(leading, i)?.RawKind)
            {
                case SyntaxKind.EndOfLineTrivia:
                    return true;
                case SyntaxKind.CommentTrivia:
                    return false;
            }
        }

        return false;
    }

    /// <summary>Determines whether a comment comes before any line break in front of <paramref name="token"/>.</summary>
    private static bool StartsWithComment(GreenNode token)
    {
        var leading = (token as GreenToken)?.LeadingTrivia;
        var count = GreenNodeList.Count(leading);
        for (var i = 0; i < count; i++)
        {
            switch ((SyntaxKind?)GreenNodeList.ElementAt(leading, i)?.RawKind)
            {
                case SyntaxKind.CommentTrivia:
                    return true;
                case SyntaxKind.EndOfLineTrivia:
                    return false;
            }
        }

        return false;
    }
}
