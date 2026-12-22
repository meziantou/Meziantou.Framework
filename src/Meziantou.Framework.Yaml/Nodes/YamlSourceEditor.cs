using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>
/// Writes a stream as the text it was loaded from, with only the nodes that changed rewritten. The changes are found by
/// comparing the nodes with the state they recorded before their first change, and applied as replacements of ranges of
/// the text.
/// </summary>
internal static class YamlSourceEditor
{
    private const char ByteOrderMark = '\uFEFF';

    // YAML 1.2.2, 7.4: an implicit key is on one line, and has at most 1,024 characters
    private const int MaxImplicitKeyLength = 1024;

    // The version of all the models: a stream whose text was written at the current version has not changed since. A
    // stream that keeps its text observes the version, which sets its lowest bit. The next change of a node, document or
    // stream of any model increments an observed version, so that it differs from all the versions that streams keep.
    // Until the version is observed again, a change reads it only: the changes made on several threads do not contend.
    private static long s_modelVersion;

    internal static long ObserveModelVersion() => Interlocked.Or(ref s_modelVersion, 1) | 1;

    internal static long ModelVersion => Volatile.Read(ref s_modelVersion);

    internal static void OnModelChanging()
    {
        var version = Volatile.Read(ref s_modelVersion);
        while ((version & 1) != 0)
        {
            var current = Interlocked.CompareExchange(ref s_modelVersion, version + 1, version);
            if (current == version)
                return;

            version = current;
        }
    }

    /// <summary>The state of a node, recorded before its first change: its event, its location and its children.</summary>
    public static YamlNodeSnapshot CaptureCurrent(IYamlModelNode node)
    {
        switch (node)
        {
            case YamlStream stream:
                return new YamlNodeSnapshot { Documents = [.. stream] };

            case YamlStreamDocument document:
                return new YamlNodeSnapshot { Header = document.DocumentStart, DocumentEnd = document.DocumentEnd, Contents = document.Contents };

            case YamlValue value:
                return new YamlNodeSnapshot { Header = value.Scalar, Start = value.Scalar.Start, End = value.Scalar.End };

            case YamlMapping mapping:
                var keys = new YamlNode[mapping.Count];
                var values = new YamlNode?[mapping.Count];
                var index = 0;
                foreach (var entry in mapping)
                {
                    keys[index] = entry.Key;
                    values[index] = entry.Value;
                    index++;
                }

                return new YamlNodeSnapshot { Header = mapping.MappingStart, Start = mapping.MappingStart.Start, End = mapping.MappingEnd.End, Keys = keys, Values = values };

            case YamlSequence sequence:
                return new YamlNodeSnapshot { Header = sequence.SequenceStart, Start = sequence.SequenceStart.Start, End = sequence.SequenceEnd.End, Items = [.. sequence] };

            default:
                throw new InvalidOperationException("Unexpected node type: " + node.GetType());
        }
    }

    /// <summary>Marks the nodes of a copy of an anchored node as loaded from the text, like the nodes of the text.</summary>
    // Iterative: the depth of a document is only bounded by MaxDepth, which can be larger than what the stack supports
    public static void Track(YamlNode root)
    {
        var pending = new Stack<YamlNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            node.IsTracked = true;
            switch (node)
            {
                case YamlMapping mapping:
                    foreach (var entry in mapping)
                    {
                        pending.Push(entry.Key);
                        if (entry.Value is not null)
                        {
                            pending.Push(entry.Value);
                        }
                    }

                    break;

                case YamlSequence sequence:
                    foreach (var item in sequence)
                    {
                        pending.Push(item);
                    }

                    break;
            }
        }
    }

    // The state of a node loaded from the text: recorded before its first change, or its current state while it is
    // unchanged. Null for a node that was not loaded from the text.
    private static YamlNodeSnapshot? SnapshotOf(IYamlModelNode? node)
    {
        if (node is null || !node.IsTracked)
            return null;

        return node.Snapshot ??= CaptureCurrent(node);
    }

    // The last node written with each anchor of the document being written, in the order of the written text: the node that
    // an alias at the current position refers to
    [ThreadStatic]
    private static Dictionary<string, YamlNode>? s_anchors;

    // The %TAG directives of the document being written, which the text declares: a node written again uses them
    [ThreadStatic]
    private static TagDirectiveCollection? s_documentTags;

    // A node of the document being written has a tag that needs a directive the document does not declare
    [ThreadStatic]
    private static bool s_needsTagDirective;

    private static void CheckTag(YamlNode node)
    {
        if (!s_needsTagDirective && node.Tag is { } tag && YamlModelText.NeedsNewTagDirective(tag, s_documentTags))
        {
            s_needsTagDirective = true;
        }
    }

    // A node is written at the current position: the aliases that follow with its anchor refer to it
    private static void SetAnchor(YamlNode node)
    {
        if (node.Anchor is { Length: > 0 } anchor)
        {
            (s_anchors ??= new Dictionary<string, YamlNode>(StringComparer.Ordinal))[anchor] = node;
        }
    }

    private static void SetAnchors(YamlNode node)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        SetAnchor(node);
        switch (node)
        {
            case YamlMapping mapping:
                for (var i = 0; i < mapping.Count; i++)
                {
                    SetAnchors(mapping.GetKey(i));
                    if (mapping.GetValue(i) is { } value)
                    {
                        SetAnchors(value);
                    }
                }

                break;

            case YamlSequence sequence:
                for (var i = 0; i < sequence.Count; i++)
                {
                    SetAnchors(sequence[i]);
                }

                break;
        }
    }

    // The nodes that the edits write, which AddNodeEdits does not visit
    private static void CheckTags(YamlNode node)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        CheckTag(node);
        switch (node)
        {
            case YamlMapping mapping:
                for (var i = 0; i < mapping.Count; i++)
                {
                    var (key, value) = mapping[i];
                    CheckTags(key);
                    if (value is not null)
                    {
                        CheckTags(value);
                    }
                }

                break;

            case YamlSequence sequence:
                for (var i = 0; i < sequence.Count; i++)
                {
                    CheckTags(sequence[i]);
                }

                break;
        }
    }

    public static string Render(YamlStream stream)
    {
        var source = stream.SourceText;
        if (source is null || SnapshotOf(stream)?.Documents is not { } documents || !documents.SequenceEqual(stream))
            return EmitStream(stream);

        var edits = new List<Edit>();
        try
        {
            foreach (var document in stream)
            {
                // A tag that only a directive can write needs one that the document declares: a new directive is
                // written by writing the stream again. The tags are checked on the nodes that the edits visit or write.
                s_documentTags = document.DocumentStart.Tags ?? [];
                s_needsTagDirective = false;
                s_anchors = null;
                if (!AddDocumentEdits(document, source, edits) || s_needsTagDirective)
                    return EmitStream(stream);
            }
        }
        finally
        {
            s_anchors = null;
            s_documentTags = null;
        }

        if (edits.Count == 0)
            return source;

        // The edits are sorted by their start, then by their end: an insertion comes before a replacement at the same
        // position, such as the entry added at the end of a nested mapping before the removal of the next entry of its
        // parent. The sort is stable, so the insertions at the same position keep the order of the text.
        edits = [.. edits.OrderBy(edit => edit.Start).ThenBy(edit => edit.End)];
        var crlf = source.Contains("\r\n", StringComparison.Ordinal);

        // The text is copied to a pooled buffer, then to the string: a StringBuilder of its length would be a second copy of
        // the text, on the large object heap for most files
        using var builder = new TextBuilder(source.Length);
        var position = 0;
        for (var i = 0; i < edits.Count; i++)
        {
            var edit = edits[i];

            // Edits that overlap cannot be applied to the text: the stream is written again
            if (edit.Start < position)
                return EmitStream(stream);

            builder.Append(source, position, edit.Start - position);
            var text = edit.Text;

            // The comment on the last line of the edit would be part of the block scalar that ends the text
            var replacedEndsLine = edit.End > edit.Start && EndsLine(source.AsSpan(edit.Start, edit.End - edit.Start));
            var comment = edit.BlockEnd is BlockEnd.None || replacedEndsLine ? "" : CommentAfter(source, edit.End);
            if (comment.Length > 0)
            {
                text = InsertComment(text, comment, Indentation(source, edit.Start));
            }

            position = edit.End + comment.Length;

            // A replaced text that ends with a line break, such as a kept block scalar, is replaced by a text that ends with one,
            // like at the end of the source, where a kept block scalar would lose its last line break
            var addsLineBreak = replacedEndsLine
                ? text.Length > 0
                : text.Length > 0 && edit.BlockEnd is BlockEnd.Kept && source.AsSpan(position).IndexOfAnyExcept(' ', '\t') < 0;
            if (addsLineBreak)
            {
                text += "\n";
            }

            // An addition at the end of a text without a last line break starts with one, unless the line before was removed
            if (edit.Start == source.Length && text is ['\n', ..] && builder.EndsWithLineBreak)
            {
                text = text[1..];
            }

            builder.Append(crlf ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text);

            // A text of several lines can end with a block scalar written again with a smaller indentation, which would read
            // the lines of spaces and the comments that follow as its content
            if (text.Contains('\n', StringComparison.Ordinal) || edit.BlockEnd is not BlockEnd.None)
            {
                var limit = i + 1 < edits.Count ? edits[i + 1].Start : source.Length;
                position = AppendLinesAfterEdit(builder, source, position, limit, Indentation(source, edit.Start).Length, edit.BlockEnd, addsLineBreak);
            }
        }

        builder.Append(source, position, source.Length - position);
        return builder.ToString();

        // Appends the lines of spaces and the comments that follow an edit, and returns the start of the first other line.
        // A line of spaces keeps only its line break, and a comment is moved left to the column of the next line with
        // content, or to the indentation of the edited line when no such line follows: no block scalar of the edit is that far
        // left. The indentation of a comment keeps only the spaces before its first tab.
        static int AppendLinesAfterEdit(TextBuilder builder, string source, int position, int limit, int column, BlockEnd blockEnd, bool isAtLineStart)
        {
            var lines = new List<(int Start, int Content, int End)>();
            var target = column;
            var current = position;
            while (current < limit)
            {
                var content = current;
                while (content < limit && source[content] is ' ' or '\t')
                {
                    content++;
                }

                // The spaces at the end of the input are an empty line; before the next edit, they are its indentation
                if (content == limit)
                {
                    if (limit == source.Length)
                    {
                        lines.Add((current, content, content));
                        current = content;
                    }

                    break;
                }

                var isComment = source[content] == '#' && (current > 0 && source[current - 1] is '\r' or '\n');
                if (source[content] is not ('\r' or '\n') && !isComment)
                {
                    // The rest of the line of the edit, or a line with content
                    if (current > 0 && source[current - 1] is '\r' or '\n')
                    {
                        target = content - current;
                    }

                    break;
                }

                var lineBreak = source.AsSpan(content, limit - content).IndexOfAny('\r', '\n');
                var end = lineBreak < 0 ? limit : content + lineBreak;
                end = end < limit && source[end] == '\r' && end + 1 < limit && source[end + 1] == '\n' ? end + 2 : Math.Min(end + 1, limit);
                if (lineBreak < 0 && limit < source.Length)
                    break;

                lines.Add((current, content, end));
                current = end;
            }

            // The empty lines up to the first comment would be added to a kept block scalar
            var isInKeptScalar = blockEnd is BlockEnd.Kept;
            foreach (var (start, content, end) in lines)
            {
                isAtLineStart |= start > 0 && source[start - 1] is '\r' or '\n';
                var isComment = content < end && source[content] == '#';
                if (isInKeptScalar && isAtLineStart && !isComment)
                    continue;

                isInKeptScalar &= !isComment;
                if (isComment)
                {
                    // A tab cannot indent the first comment after a block scalar: only the spaces before the first tab are kept
                    var tab = source.AsSpan(start, content - start).IndexOf('\t');
                    builder.Append(source, start, Math.Min(tab < 0 ? content - start : tab, target));
                }

                builder.Append(source, content, end - content);
            }

            return current;
        }

        // The text ends with a line break, or with a last line of spaces after one: a kept block scalar at the end of the
        // input can end with such a line, which is one of its empty lines
        static bool EndsLine(ReadOnlySpan<char> text) => text.TrimEnd(" \t") is [.., '\n' or '\r'];
    }

    // Appends text to a pooled buffer
    private sealed class TextBuilder(int capacity) : IDisposable
    {
        private char[] _chars = ArrayPool<char>.Shared.Rent(Math.Max(capacity, 16));
        private int _length;

        public void Append(string value, int start, int count) => Append(value.AsSpan(start, count));

        public void Append(ReadOnlySpan<char> value)
        {
            if (value.Length > _chars.Length - _length)
            {
                var chars = ArrayPool<char>.Shared.Rent(Math.Max(_chars.Length * 2, _length + value.Length));
                _chars.AsSpan(0, _length).CopyTo(chars);
                ArrayPool<char>.Shared.Return(_chars);
                _chars = chars;
            }

            value.CopyTo(_chars.AsSpan(_length));
            _length += value.Length;
        }

        public bool EndsWithLineBreak => _length > 0 && _chars[_length - 1] is '\r' or '\n';

        public override string ToString() => new(_chars, 0, _length);

        public void Dispose() => ArrayPool<char>.Shared.Return(_chars);
    }

    // The spaces and the comment between a node and the end of its line, or an empty text when there is no comment
    private static string CommentAfter(string source, int index)
    {
        // The line after a removal, or an insertion, is not the line of a node
        if (LineStart(source, index) == index)
            return "";

        var text = source.AsSpan(index);
        var lineBreak = text.IndexOfAny('\r', '\n');
        var rest = lineBreak < 0 ? text : text[..lineBreak];
        var trimmed = rest.TrimStart(" \t");
        return trimmed is ['#', ..] && (trimmed.Length < rest.Length || source[index - 1] is ' ' or '\t') ? rest.ToString() : "";
    }

    private static string Indentation(string source, int index)
    {
        var line = source.AsSpan(LineStart(source, index)).TrimStart(ByteOrderMark);
        return new string(' ', line.Length - line.TrimStart(' ').Length);
    }

    // Writes a comment on the first line of a text that ends with a block scalar, when that line is empty or the header of
    // the scalar, or else on its own line after the text, at the left of the content of the scalar
    private static string InsertComment(string text, string comment, string indentation)
    {
        var firstLineEnd = text.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = (firstLineEnd < 0 ? text : text.AsSpan(0, firstLineEnd)).Trim(' ');
        var header = firstLine[(firstLine.LastIndexOf(' ') + 1)..];
        if (firstLine.IsEmpty || (firstLine[0] is '|' or '>' or '&' or '!' && header is ['|' or '>', ..]))
            return text.Insert(firstLineEnd < 0 ? text.Length : firstLineEnd, comment[0] == '#' ? " " + comment : comment);

        return text + "\n" + indentation + comment.TrimStart(' ', '\t');
    }

    private static bool AddDocumentEdits(YamlStreamDocument document, string source, List<Edit> edits)
    {
        var snapshot = SnapshotOf(document);
        if (snapshot is null || !ReferenceEquals(snapshot.Header, document.DocumentStart) || !ReferenceEquals(snapshot.DocumentEnd, document.DocumentEnd))
            return false;

        // The directives of the document can change without a new start of document
        if (document.DocumentStart.Tags is { IsChanged: true })
            return false;

        if (!ReferenceEquals(snapshot.Contents, document.Contents))
        {
            // The root node was replaced: rewrite it where the previous one was
            if (SnapshotOf(snapshot.Contents) is not { } previous || document.Contents is null || previous.End.Index <= previous.Start.Index)
                return false;

            return TryReplaceNode(snapshot.Contents!, document.Contents, new Slot(SlotKind.Root), source, edits);
        }

        return document.Contents is null || TryAddNodeEdits(document.Contents, new Slot(SlotKind.Root), source, edits);
    }

    // Adds the edits of a node that is where it was in the text. Returns false when the new text of the node does not fit
    // there: the collection that contains it is written again.
    private static bool TryAddNodeEdits(YamlNode node, Slot slot, string source, List<Edit> edits)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        var snapshot = SnapshotOf(node)!;
        CheckTag(node);
        if (node.AliasStart is { } aliasStart)
        {
            CheckTags(node);

            // A copy of an anchored node: its text is the alias, which stays as long as neither the copy nor the anchored
            // node changed, and as the alias still refers to that node, which can be removed, moved after the alias, or
            // followed by another node with the same anchor. Otherwise the copy is written in the flow style, which is valid
            // where the alias was.
            if (IsChanged(node) || node.AliasTarget is not { Anchor: { Length: > 0 } anchor } target || IsChanged(target) || s_anchors?.GetValueOrDefault(anchor) != target)
            {
                var aliasEnd = node.AliasEnd!.Value.Index;
                if (slot.Kind is SlotKind.Key or SlotKind.FlowKey)
                    return TryReplaceImplicitKey(node, aliasStart.Index, aliasEnd, slot, inFlow: true, source, edits);

                edits.Add(new Edit(aliasStart.Index, aliasEnd, Emit(node, ColumnOf(source, aliasStart), inFlow: true, out _)));
            }

            return true;
        }

        SetAnchor(node);
        var editCount = edits.Count;
        switch (node)
        {
            case YamlValue value:
                return ReferenceEquals(value.Scalar, snapshot.Header) || TryReplaceNode(node, node, slot, source, edits);

            case YamlMapping mapping:
                if (ReferenceEquals(mapping.MappingStart, snapshot.Header) && !HasChangedMissingValue(mapping, source))
                {
                    var flow = slot.IsFlow || mapping.Style is YamlStyle.Flow;
                    if ((SameEntries(mapping, snapshot) ? TryAddEntryEdits(mapping, snapshot, flow, source, edits) : !flow && TryAddMappingEntryEdits(mapping, snapshot, source, edits)) && FitsInKey())
                        return true;
                }

                break;

            case YamlSequence sequence:
                if (ReferenceEquals(sequence.SequenceStart, snapshot.Header))
                {
                    var flow = slot.IsFlow || sequence.Style is YamlStyle.Flow;
                    if ((SameItems(sequence, snapshot) ? TryAddItemEdits(sequence, flow, source, edits) : !flow && TryAddSequenceItemEdits(sequence, snapshot, source, edits)) && FitsInKey())
                        return true;
                }

                break;
        }

        edits.RemoveRange(editCount, edits.Count - editCount);
        return TryReplaceNode(node, node, slot, source, edits);

        // The changes in a collection that is a key without a '?' must keep the key on one line, and short enough
        bool FitsInKey()
        {
            if (slot.Kind is not (SlotKind.Key or SlotKind.FlowKey) || edits.Count == editCount)
                return true;

            var length = KeyEnd(node) - StartOf(node).Index;
            for (var i = editCount; i < edits.Count; i++)
            {
                if (edits[i].Text.Contains('\n', StringComparison.Ordinal))
                    return false;

                length += edits[i].Text.Length - (edits[i].End - edits[i].Start);
            }

            return length <= MaxImplicitKeyLength;
        }
    }

    // The edits of the nodes of a mapping whose entries are the ones of the text
    private static bool TryAddEntryEdits(YamlMapping mapping, YamlNodeSnapshot snapshot, bool flow, string source, List<Edit> edits)
    {
        var column = -1;
        var previousEnd = snapshot.Start.Index;
        for (var i = 0; i < mapping.Count; i++)
        {
            var (key, value) = mapping[i];
            Slot keySlot;
            if (flow)
            {
                keySlot = new Slot(SlotKind.FlowKey);
            }
            else
            {
                var keyStart = (key.AliasStart ?? StartOf(key)).Index;
                var entryStart = EntryStart(source, previousEnd, keyStart);
                if (i == 0)
                {
                    column = ColumnOf(source, entryStart);
                }

                keySlot = new Slot(entryStart == keyStart ? SlotKind.Key : SlotKind.ExplicitKey, column);
                previousEnd = Math.Max(previousEnd, ValueEnd(snapshot.Keys!, snapshot.Values!, i));
            }

            if (!TryAddNodeEdits(key, keySlot, source, edits))
                return false;

            if (value is not null && !TryAddNodeEdits(value, flow ? new Slot(SlotKind.Flow) : new Slot(SlotKind.Value, column, KeyEnd(key)), source, edits))
                return false;
        }

        return true;
    }

    // The edits of the items of a sequence whose items are the ones of the text
    private static bool TryAddItemEdits(YamlSequence sequence, bool flow, string source, List<Edit> edits)
    {
        if (sequence.Count == 0)
            return true;

        var slot = new Slot(SlotKind.Flow);
        if (!flow)
        {
            // The '-' of the items are at the same column: the one of the first item is the first '-' after the properties of
            // the sequence and the comments
            slot = new Slot(SlotKind.Item, FirstDashColumn(source, SnapshotOf(sequence)!.Start.Index, (sequence[0].AliasStart ?? StartOf(sequence[0])).Index));
        }

        for (var i = 0; i < sequence.Count; i++)
        {
            if (!TryAddNodeEdits(sequence[i], slot, source, edits))
                return false;
        }

        return true;
    }

    private static int FirstDashColumn(string source, int start, int itemStart)
    {
        for (var i = start; i < itemStart; i++)
        {
            var isTokenStart = i == start || source[i - 1] is ' ' or '\t' or '\n' or '\r';
            if (isTokenStart && source[i] == '#')
            {
                i = NextLineStart(source, i) - 1;
            }
            else if (isTokenStart && source[i] == '-')
            {
                return ColumnOf(source, i);
            }
        }

        return ColumnOf(source, start);
    }

    // Whether the value of an entry without ':' changed, such as an explicit key alone: there is no place in the text for
    // the value, whose location is the end of the key
    private static bool HasChangedMissingValue(YamlMapping mapping, string source)
    {
        for (var i = 0; i < mapping.Count; i++)
        {
            if (mapping[i].Value is YamlValue { AliasStart: null } value && SnapshotOf(value) is { } snapshot && !ReferenceEquals(value.Scalar, snapshot.Header))
            {
                var start = snapshot.Start.Index;
                if (start == snapshot.End.Index && start > 0 && (start <= KeyEnd(mapping[i].Key) || source[start - 1] is not (':' or ' ' or '\t' or '\n' or '\r')))
                    return true;
            }
        }

        return false;
    }

    private static bool SameItems(YamlSequence sequence, YamlNodeSnapshot snapshot)
    {
        var items = snapshot.Items!;
        if (sequence.Count != items.Length)
            return false;

        for (var i = 0; i < items.Length; i++)
        {
            if (!ReferenceEquals(sequence[i], items[i]))
                return false;
        }

        return true;
    }

    private static bool SameEntries(YamlMapping mapping, YamlNodeSnapshot snapshot)
    {
        if (mapping.Count != snapshot.Keys!.Length)
            return false;

        for (var i = 0; i < snapshot.Keys.Length; i++)
        {
            var (key, value) = mapping[i];
            if (!ReferenceEquals(key, snapshot.Keys[i]) || !ReferenceEquals(value, snapshot.Values![i]))
                return false;
        }

        return true;
    }

    // Entries were added, removed or replaced: each original entry that is still there keeps its lines, in the same order
    private static bool TryAddMappingEntryEdits(YamlMapping mapping, YamlNodeSnapshot snapshot, string source, List<Edit> edits)
    {
        var keys = snapshot.Keys!;
        var values = snapshot.Values!;

        // Without any line, a mapping would be read as a null: it is written as {}
        if (mapping.Count == 0 || keys.Length == 0 || snapshot.End.Index <= snapshot.Start.Index)
            return false;

        // Every original key starts its own line, at the same column. An entry starts at its key, or at the '?' on a line
        // before its key.
        var column = ColumnOf(source, StartOf(keys[0]));
        var entryStarts = new int[keys.Length];
        var previousEntryEnd = snapshot.Start.Index;
        for (var k = 0; k < keys.Length; k++)
        {
            var key = keys[k];
            var keyStart = StartOf(key).Index;
            if (key.AliasStart is not null || !StartsLine(source, keyStart) || ColumnOf(source, StartOf(key)) != column)
                return false;

            entryStarts[k] = EntryStart(source, previousEntryEnd, keyStart);
            previousEntryEnd = Math.Max(previousEntryEnd, ValueEnd(keys, values, k));
        }

        // The indentation of the mapping: a '?' can be at the left of the key on the next line
        var entryColumn = entryStarts[0] == StartOf(keys[0]).Index ? column : ColumnOf(source, entryStarts[0]);

        var originalIndexes = new int[mapping.Count];
        var isKept = new bool[keys.Length];
        Dictionary<YamlNode, int>? positions = null;
        var lastOriginal = -1;
        for (var i = 0; i < mapping.Count; i++)
        {
            var k = IndexOfOriginal(mapping[i].Key, keys, lastOriginal, ref positions);
            originalIndexes[i] = k;
            if (k >= 0)
            {
                if (k <= lastOriginal)
                    return false;

                lastOriginal = k;
                isKept[k] = true;
            }
        }

        // Removed entries: the lines after them follow the last kept entry before them
        var previousEnd = BlockEnd.None;
        var current = 0;
        for (var k = 0; k < keys.Length; k++)
        {
            if (isKept[k])
            {
                while (originalIndexes[current] != k)
                {
                    current++;
                }

                // The empty value of an explicit key without a ':' is at the end of the key, which ends the entry
                var value = mapping[current].Value;
                var isOriginalValue = ReferenceEquals(value, values[k]);
                var isEmptyValueOfKey = isOriginalValue && value is not null && SnapshotOf(value) is { } valueSnapshot
                    && valueSnapshot.Start.Index == valueSnapshot.End.Index && valueSnapshot.End.Index <= EndOf(keys[k]).Index;
                previousEnd = BlockEndOf(isEmptyValueOfKey ? keys[k] : value ?? keys[k], source, isOriginal: isOriginalValue || value is null);
            }
            else
            {
                // The '?' of the first entry of a nested mapping can follow the indicator of its parent, which stays
                var isKeyOnNextLine = entryStarts[k] != StartOf(keys[k]).Index;
                if (isKeyOnNextLine && !StartsLine(source, entryStarts[k]))
                    return false;

                var end = LineStartAfter(source, ValueEnd(keys, values, k));
                edits.Add(new Edit(LineStart(source, entryStarts[k]), end, "", previousEnd));
            }
        }

        // Kept and added entries
        var pending = new StringBuilder();
        var pendingEnd = BlockEnd.None;
        var previousKept = -1;
        for (var i = 0; i < mapping.Count; i++)
        {
            var (key, value) = mapping[i];
            var k = originalIndexes[i];
            if (k < 0)
            {
                pending.Append(' ', entryColumn).Append(EmitEntry(key, value, entryColumn, out pendingEnd)).Append('\n');
                previousKept = -1;
                continue;
            }

            if (pending.Length > 0)
            {
                if (!StartsLine(source, entryStarts[k]))
                    return false;

                var position = LineStart(source, entryStarts[k]);
                edits.Add(new Edit(position, position, pending.ToString(), pendingEnd));
                pending.Clear();
            }
            else if (previousKept >= 0 && previousKept != k - 1 && source[entryStarts[previousKept]] == '?' && StartsWithEmptyKey(source, entryStarts[k]))
            {
                // The entries between an explicit key and an entry whose key is empty were removed: the ':' of that entry
                // would be read as the indicator of the value of the explicit key. A '?' gives the entry its own empty key.
                if (!StartsLine(source, entryStarts[k]))
                    return false;

                var position = LineStart(source, entryStarts[k]);
                edits.Add(new Edit(position, position, new string(' ', ColumnOf(source, entryStarts[k])) + "?\n"));
            }

            previousKept = k;

            if (!TryAddNodeEdits(key, new Slot(entryStarts[k] == StartOf(key).Index ? SlotKind.Key : SlotKind.ExplicitKey, entryColumn), source, edits))
                return false;

            var slot = new Slot(SlotKind.Value, entryColumn, EndOf(keys[k]).Index);
            if (ReferenceEquals(value, values[k]) ? value is not null && !TryAddNodeEdits(value, slot, source, edits) : !TryReplaceValue(values[k], value, slot, source, edits))
                return false;
        }

        if (pending.Length > 0)
        {
            var position = SkipIndentedComments(source, LineStartAfter(source, snapshot.End.Index), entryColumn);
            edits.Add(CreateAdditionAtEnd(source, position, pending.ToString(), pendingEnd));
        }

        return true;
    }

    // The position of a node among the original ones, or -1 for a new node. The kept nodes are usually in their order: the
    // original after the last one found is tried first, then the others, by their positions in a larger collection.
    private static int IndexOfOriginal(YamlNode node, YamlNode[] originals, int lastOriginal, ref Dictionary<YamlNode, int>? positions)
    {
        var next = lastOriginal + 1;
        if (next < originals.Length && ReferenceEquals(originals[next], node))
            return next;

        if (originals.Length <= 8)
            return Array.IndexOf(originals, node);

        if (positions is null)
        {
            positions = new Dictionary<YamlNode, int>(originals.Length, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < originals.Length; i++)
            {
                positions.TryAdd(originals[i], i);
            }
        }

        return positions.TryGetValue(node, out var index) ? index : -1;
    }

    private static bool TryAddSequenceItemEdits(YamlSequence sequence, YamlNodeSnapshot snapshot, string source, List<Edit> edits)
    {
        var items = snapshot.Items!;

        // Without any line, a sequence would be read as a null: it is written as []
        if (sequence.Count == 0 || items.Length == 0 || snapshot.End.Index <= snapshot.Start.Index)
            return false;

        // Every original item is on its own line after a '-' at the indentation of the sequence
        var column = -1;
        foreach (var item in items)
        {
            var start = StartOf(item).Index;
            var lineStart = LineStart(source, start);
            var prefix = source.AsSpan(lineStart, start - lineStart);
            var dash = prefix.IndexOf('-');
            if (item.AliasStart is not null || dash < 0 || !prefix[..dash].IsWhiteSpace() || !prefix[(dash + 1)..].IsWhiteSpace() || (column >= 0 && dash != column))
                return false;

            column = dash;
        }

        var slot = new Slot(SlotKind.Item, column);
        if (sequence.Count == items.Length)
        {
            for (var i = 0; i < items.Length; i++)
            {
                if (ReferenceEquals(sequence[i], items[i]) ? !TryAddNodeEdits(sequence[i], slot, source, edits) : !TryReplaceValue(items[i], sequence[i], slot, source, edits))
                    return false;
            }

            return true;
        }

        var originalIndexes = new int[sequence.Count];
        var isKept = new bool[items.Length];
        Dictionary<YamlNode, int>? positions = null;
        var lastOriginal = -1;
        for (var i = 0; i < sequence.Count; i++)
        {
            var k = IndexOfOriginal(sequence[i], items, lastOriginal, ref positions);
            originalIndexes[i] = k;
            if (k >= 0)
            {
                if (k <= lastOriginal)
                    return false;

                lastOriginal = k;
                isKept[k] = true;
            }
        }

        // Removed items: the lines after them follow the last kept item before them
        var previousEnd = BlockEnd.None;
        for (var k = 0; k < items.Length; k++)
        {
            if (isKept[k])
            {
                previousEnd = BlockEndOf(items[k], source, isOriginal: true);
            }
            else
            {
                edits.Add(new Edit(LineStart(source, StartOf(items[k]).Index), LineStartAfter(source, EndOf(items[k]).Index), "", previousEnd));
            }
        }

        var pending = new StringBuilder();
        var pendingEnd = BlockEnd.None;
        for (var i = 0; i < sequence.Count; i++)
        {
            var k = originalIndexes[i];
            if (k < 0)
            {
                pending.Append(' ', column).Append("- ").Append(Emit(sequence[i], column + 2, inFlow: false, out pendingEnd)).Append('\n');
                continue;
            }

            if (pending.Length > 0)
            {
                var position = LineStart(source, StartOf(items[k]).Index);
                edits.Add(new Edit(position, position, pending.ToString(), pendingEnd));
                pending.Clear();
            }

            if (!TryAddNodeEdits(sequence[i], slot, source, edits))
                return false;
        }

        if (pending.Length > 0)
        {
            var position = SkipIndentedComments(source, LineStartAfter(source, snapshot.End.Index), column);
            edits.Add(CreateAdditionAtEnd(source, position, pending.ToString(), pendingEnd));
        }

        return true;
    }

    // Replaces the value of a block mapping entry, or an item of a block sequence, by another node
    private static bool TryReplaceValue(YamlNode? previous, YamlNode? value, Slot slot, string source, List<Edit> edits)
    {
        if (SnapshotOf(previous) is not { } snapshot || previous!.AliasStart is not null)
            return false;

        if (value is null)
        {
            edits.Add(new Edit(snapshot.Start.Index, snapshot.End.Index, ""));
            return true;
        }

        return TryReplaceNode(previous, value, slot, source, edits);
    }

    // Writes a node where a node of the text is, which can be the same node before its changes. The text of the node depends
    // on what contains it: a block collection cannot follow a key on its line, and its lines are more indented than its parent.
    private static bool TryReplaceNode(YamlNode previous, YamlNode value, Slot slot, string source, List<Edit> edits)
    {
        var snapshot = SnapshotOf(previous)!;
        var start = snapshot.Start.Index;
        var end = snapshot.End.Index;
        if (slot.Kind is SlotKind.Key or SlotKind.FlowKey)
            return TryReplaceImplicitKey(value, start, end, slot, inFlow: slot.IsFlow, source, edits);

        var valueColumn = ColumnOf(source, snapshot.Start);

        // An empty node has no text, and can start right after its indicator
        var needsSpace = start == end && start > 0 && source[start - 1] is not (' ' or '\t' or '\n' or '\r' or ByteOrderMark);
        if (slot.IsFlow)
        {
            var flowText = Emit(value, valueColumn, inFlow: true, out _);

            // After a ':', most of the characters would continue a plain scalar
            needsSpace = start > 0 && source[start - 1] is ':' or '?';
            edits.Add(new Edit(start, end, needsSpace ? " " + flowText : flowText));
            return true;
        }

        if (start == end)
        {
            if (!CanReplaceEmptyNode(source, start, slot))
                return false;

            // The spaces after the indicator would be at the end of the line
            var rest = source.AsSpan(start);
            var blankLength = rest.Length - rest.TrimStart(" \t").Length;
            if (blankLength == rest.Length || rest[blankLength] is '\r' or '\n')
            {
                end += blankLength;
            }
        }

        var lineStart = LineStart(source, start);
        var beforeOnLine = source.AsSpan(lineStart, start - lineStart).TrimStart(ByteOrderMark);
        var onNewLine = beforeOnLine.IsWhiteSpace();
        var isBlockCollection = IsBlockCollection(value);
        BlockEnd blockEnd;
        string text;
        if (onNewLine)
        {
            // A scalar or a flow collection that replaces a block collection is written after the indicator, when nothing else
            // is between them
            if (!isBlockCollection && snapshot.Header is MappingStart { Style: not YamlStyle.Flow } or SequenceStart { Style: not YamlStyle.Flow } && IndicatorBefore(source, start, slot) is >= 0 and var indicator)
            {
                edits.Add(new Edit(indicator + 1, end, " " + Emit(value, slot.Column + 2, inFlow: false, out blockEnd), blockEnd));
                return true;
            }

            // The items of a block sequence can be at the column of the key, unlike the other nodes and the properties of the sequence
            var indentation = "";
            if (valueColumn <= slot.Column)
            {
                text = Emit(value, valueColumn, inFlow: false, out blockEnd);
                if (!isBlockCollection || value is not YamlSequence || StartsWithProperties(text))
                {
                    indentation = new string(' ', slot.Column + 2 - valueColumn);
                    text = Emit(value, slot.Column + 2, inFlow: false, out blockEnd);
                }
            }
            else
            {
                text = Emit(value, valueColumn, inFlow: false, out blockEnd);
            }

            // A tab before the value cannot indent a block collection, or the next lines of the value
            if (beforeOnLine.Contains('\t') && (isBlockCollection || text.Contains('\n', StringComparison.Ordinal)))
                return false;

            edits.Add(new Edit(start, end, indentation + text, blockEnd));
            return true;
        }

        if (isBlockCollection)
        {
            // The properties of a collection can follow the key or the '---', and its entries start on the next line
            if (slot.Kind is SlotKind.Value or SlotKind.Root)
            {
                var column = slot.Kind is SlotKind.Root ? 0 : slot.Column + 2;
                text = Emit(value, column, inFlow: false, out blockEnd);
                if (!StartsWithProperties(text))
                {
                    text = "\n" + new string(' ', column) + text;
                }
                else if (needsSpace)
                {
                    text = " " + text;
                }

                edits.Add(new Edit(start, end, text, blockEnd));
                return true;
            }

            // A block collection cannot follow a '-' or a '?' separated from it by a tab (the tab would be a part of its
            // indentation): the separation is replaced by a space
            if (beforeOnLine.Contains('\t'))
            {
                var indicator = IndicatorBefore(source, start, slot);
                if (indicator < 0)
                    return false;

                edits.Add(new Edit(indicator + 1, end, " " + Emit(value, slot.Column + 2, inFlow: false, out blockEnd), blockEnd));
                return true;
            }

            // The space that separates a new value from the indicator moves it one column to the right. The lines of a block
            // collection are indented to that column, or they would be read as the next node of the parent.
            if (needsSpace)
            {
                valueColumn++;
            }
        }

        text = Emit(value, valueColumn, inFlow: false, out blockEnd);
        edits.Add(new Edit(start, end, needsSpace ? " " + text : text, blockEnd));
        return true;
    }

    // Writes a key without a '?'. It must be on one line, and cannot have more than 1,024 characters.
    private static bool TryReplaceImplicitKey(YamlNode key, int start, int end, Slot slot, bool inFlow, string source, List<Edit> edits)
    {
        var indicator = end;
        while (indicator < source.Length && source[indicator] is ' ' or '\t')
        {
            indicator++;
        }

        var text = Emit(key, ColumnOf(source, start), inFlow, out _);
        var needsSpace = start == end && start > 0 && source[start - 1] is '?';
        var fits = !text.Contains('\n', StringComparison.Ordinal)
            && text.Length + indicator - end <= MaxImplicitKeyLength
            && (inFlow || !IsBlockCollection(key));
        if (slot.IsFlow)
        {
            // The ':' after a quoted key can be next to the value, but it would be a part of a plain key
            if (indicator + 1 < source.Length && source[indicator] == ':' && source[indicator + 1] is not (' ' or '\t' or '\n' or '\r' or ',' or ']' or '}') && text is not [.., '"' or '\'' or ']' or '}'])
                return false;
        }
        else if (!fits)
        {
            // The key is written after a '?', and the ':' that follows it starts the next line
            if (indicator >= source.Length || source[indicator] != ':')
                return false;

            text = "? " + Emit(key, slot.Column + 2, inFlow, out _) + "\n" + new string(' ', slot.Column);
            edits.Add(new Edit(start, indicator, text));
            return true;
        }

        if (!fits)
            return false;

        edits.Add(new Edit(start, end, needsSpace ? " " + text : text));
        return true;
    }

    // An empty node is replaced only right after its indicator: the ':' that follows the key, the '-' of the item, the '?' of
    // the key, or the '---' of the document. The missing value of an explicit key is not replaced in place.
    private static bool CanReplaceEmptyNode(string source, int index, Slot slot)
    {
        switch (slot.Kind)
        {
            case SlotKind.Value:
                return index > slot.KeyEnd && (source[index - 1] == ':' || source.AsSpan(slot.KeyEnd, index - slot.KeyEnd).Trim(" \t\r\n").SequenceEqual(":"));

            case SlotKind.Item:
                return source.AsSpan(0, index).TrimEnd(" \t") is [.., '-'];

            case SlotKind.ExplicitKey:
                return source.AsSpan(0, index).TrimEnd(" \t") is [.., '?'];

            default:
                var line = source.AsSpan(LineStart(source, index), index - LineStart(source, index)).TrimEnd(" \t");
                return line is "---" && source.AsSpan(index, NextLineStart(source, index) - index).IsWhiteSpace();
        }
    }

    // The position of the indicator before a node, when only white spaces are between them, or -1
    private static int IndicatorBefore(string source, int start, Slot slot)
    {
        var index = source.AsSpan(0, start).TrimEnd(" \t\r\n").Length - 1;
        if (index < 0)
            return -1;

        var lineStart = LineStart(source, index);
        return slot.Kind switch
        {
            SlotKind.Value when index >= slot.KeyEnd && source[index] == ':' && source.AsSpan(slot.KeyEnd, index - slot.KeyEnd).IsWhiteSpace() => index,
            SlotKind.Item or SlotKind.ExplicitKey when source[index] == (slot.Kind is SlotKind.Item ? '-' : '?') && ColumnOf(source, index) == slot.Column && !source.AsSpan(lineStart, index - lineStart).Contains('#') => index,
            _ => -1,
        };
    }

    private static bool IsBlockCollection(YamlNode node) => node is YamlMapping { Style: not YamlStyle.Flow, Count: > 0 } or YamlSequence { Style: not YamlStyle.Flow, Count: > 0 };

    // Whether the first line of the text of a block collection has only its anchor and its tag
    private static bool StartsWithProperties(string text)
    {
        var lineBreak = text.IndexOf('\n', StringComparison.Ordinal);
        if (lineBreak < 0)
            return false;

        foreach (var token in text[..lineBreak].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token[0] is not ('&' or '!'))
                return false;
        }

        return true;
    }

    // Whether the node or one of its descendants changed since it was loaded
    private static bool IsChanged(YamlNode? node)
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (node is null)
            return false;

        if (!node.IsTracked)
            return true;

        var snapshot = SnapshotOf(node)!;

        switch (node)
        {
            case YamlValue value:
                return !ReferenceEquals(value.Scalar, snapshot.Header);

            case YamlMapping mapping:
                if (!ReferenceEquals(mapping.MappingStart, snapshot.Header) || !SameEntries(mapping, snapshot))
                    return true;

                foreach (var entry in mapping)
                {
                    if (IsChanged(entry.Key) || IsChanged(entry.Value))
                        return true;
                }

                return false;

            case YamlSequence sequence:
                if (!ReferenceEquals(sequence.SequenceStart, snapshot.Header) || sequence.Count != snapshot.Items!.Length)
                    return true;

                for (var i = 0; i < sequence.Count; i++)
                {
                    if (!ReferenceEquals(sequence[i], snapshot.Items[i]) || IsChanged(sequence[i]))
                        return true;
                }

                return false;

            default:
                return true;
        }
    }

    private static Mark StartOf(YamlNode node) => SnapshotOf(node)!.Start;

    private static Mark EndOf(YamlNode node) => SnapshotOf(node)!.End;

    // The end of the text of a key, which is an alias for the copy of an anchored node
    private static int KeyEnd(YamlNode key) => (key.AliasEnd ?? EndOf(key)).Index;

    // The end of an entry: the one of its value, or of its key when it has no value
    private static int ValueEnd(YamlNode[] keys, YamlNode?[] values, int index)
    {
        var keyEnd = KeyEnd(keys[index]);

        // The location of the copy of an anchored node is the one of that node: the entry ends with the alias
        if (values[index]?.AliasEnd is { } aliasEnd)
            return Math.Max(aliasEnd.Index, keyEnd);

        return SnapshotOf(values[index]) is { } value ? Math.Max(value.End.Index, keyEnd) : keyEnd;
    }

    // The start of an entry: the last '?' on a line between the end of the previous entry and the key, or the start of the
    // key when there is none. The text between them is made of white spaces, comments, indicators and node properties.
    private static int EntryStart(string source, int previousEnd, int keyStart)
    {
        var result = keyStart;
        if (!source.AsSpan(previousEnd, Math.Max(0, keyStart - previousEnd)).Contains('?'))
            return result;

        for (var i = previousEnd; i < keyStart; i++)
        {
            var isTokenStart = i == 0 || IsSeparation(source[i - 1]);
            if (isTokenStart && source[i] == '#')
            {
                i = NextLineStart(source, i) - 1;
            }
            else if (source[i] == '?' && isTokenStart && (i + 1 == source.Length || IsSeparation(source[i + 1])))
            {
                result = i;
            }
        }

        return result;

        static bool IsSeparation(char c) => c is ' ' or '\t' or '\n' or '\r' or ByteOrderMark;
    }

    // Whether an entry starts with the ':' of an empty implicit key, rather than with a plain scalar such as ":a"
    private static bool StartsWithEmptyKey(string source, int index) => source[index] == ':' && (index + 1 == source.Length || source[index + 1] is ' ' or '\t' or '\n' or '\r');

    private static bool StartsLine(string source, int index) => source.AsSpan(LineStart(source, index), index - LineStart(source, index)).IsWhiteSpace();

    // The column of a node, as indentation: the byte order marks before it on its line are not counted, which the column
    // of its mark counts after the first one of the stream
    private static int ColumnOf(string source, Mark mark)
    {
        var lineStart = LineStart(source, mark.Index);
        var prefix = source.AsSpan(lineStart, mark.Index - lineStart);
        if (!prefix.Contains(ByteOrderMark))
            return mark.Column;

        return prefix.Length - prefix.Count(ByteOrderMark);
    }

    private static int ColumnOf(string source, int index)
    {
        var lineStart = LineStart(source, index);
        return index - lineStart - source.AsSpan(lineStart, index - lineStart).Count(ByteOrderMark);
    }

    private static int LineStart(string source, int index)
    {
        var lineBreak = source.AsSpan(0, index).LastIndexOfAny('\n', '\r');
        return lineBreak + 1;
    }

    // The start of the line after the one that contains index, or the end of the text
    private static int NextLineStart(string source, int index)
    {
        var lineBreak = source.AsSpan(index).IndexOfAny('\n', '\r');
        if (lineBreak < 0)
            return source.Length;

        var position = index + lineBreak;
        return source[position] == '\r' && position + 1 < source.Length && source[position + 1] == '\n' ? position + 2 : position + 1;
    }

    // The position after the comments that are more indented than the collection that ends at index: they follow its last
    // entry, and would be a part of a block scalar added before them
    private static int SkipIndentedComments(string source, int index, int column)
    {
        var result = index;
        while (index < source.Length)
        {
            var next = NextLineStart(source, index);
            var line = source.AsSpan(index, next - index);
            var content = line.TrimStart(" \t");
            if (content is ['#', ..])
            {
                if (line.Length - line.TrimStart(' ').Length <= column)
                    break;

                result = next;
            }
            else if (!content.IsWhiteSpace())
            {
                break;
            }

            index = next;
        }

        return result;
    }

    // At the end of the source, the last line break of a kept block scalar is added when the edit is applied
    private static Edit CreateAdditionAtEnd(string source, int position, string text, BlockEnd blockEnd)
    {
        if (position == source.Length)
        {
            var needsLineBreak = source.Length == 0 || source[^1] is not '\n';
            if (blockEnd is BlockEnd.Kept)
            {
                text = text[..^1];
            }
            else if (needsLineBreak)
            {
                text = text.TrimEnd('\n');
            }

            if (needsLineBreak)
            {
                text = "\n" + text;
            }
        }

        return new Edit(position, position, text, blockEnd);
    }

    // The start of the line after a node that ends at index. A block scalar that keeps its last line breaks, and the
    // collections it ends, end at the start of that line, which can be the next entry or a document marker.
    private static int LineStartAfter(string source, int index)
    {
        if (index > 0 && source[index - 1] is '\n' or '\r')
            return index;

        return NextLineStart(source, index);
    }

    // The block scalar that ends a node after its edits are applied. isOriginal is whether the node is where it was in the
    // text, rather than a node added there, which can come from another stream: its location is not in the text. A scalar that
    // is written again can end as another style than a block scalar: the lines that follow it can be adjusted all the same.
    private static BlockEnd BlockEndOf(YamlNode? node, string source, bool isOriginal)
    {
        var root = node;
        for (var depth = 0; ; depth++)
        {
            // The last child of a node that contains itself can be the node
            if (depth == YamlModelText.CycleCheckDepth)
            {
                YamlModelText.ThrowIfCyclic(root!);
            }

            var snapshot = isOriginal ? SnapshotOf(node) : null;
            switch (node)
            {
                case { AliasStart: not null } when isOriginal:
                    return BlockEnd.None;

                case YamlMapping { Style: not YamlStyle.Flow, Count: > 0 } mapping:
                    var (lastKey, lastValue) = mapping[mapping.Count - 1];
                    node = lastValue ?? lastKey;
                    isOriginal = snapshot is not null && (ReferenceEquals(snapshot.Values!.LastOrDefault(), node) || ReferenceEquals(snapshot.Keys!.LastOrDefault(), node));
                    break;

                case YamlSequence { Style: not YamlStyle.Flow, Count: > 0 } sequence:
                    node = sequence[sequence.Count - 1];
                    isOriginal = snapshot is not null && ReferenceEquals(snapshot.Items!.LastOrDefault(), node);
                    break;

                case YamlValue { Scalar: var scalar } when scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded || IsMultiLineOfAnyStyle(scalar):
                    if (EndsWithEmptyLine(scalar.Value))
                        return BlockEnd.Kept;

                    if (snapshot is not null && ReferenceEquals(snapshot.Header, scalar))
                    {
                        var text = source.AsSpan(snapshot.Start.Index, snapshot.End.Index - snapshot.Start.Index);
                        var lineBreak = text.IndexOfAny('\r', '\n');
                        if ((lineBreak < 0 ? text : text[..lineBreak]).Contains('+'))
                            return BlockEnd.Kept;
                    }

                    return BlockEnd.Block;

                default:
                    return BlockEnd.None;
            }
        }
    }

    // The emitter keeps the last line breaks of a text that ends with an empty line
    private static bool EndsWithEmptyLine(string value) => value is [.., '\n' or '\r', '\n' or '\r'] or ['\n' or '\r'];

    // The emitter writes a text of several lines as a block scalar when its style is not specified
    private static bool IsMultiLineOfAnyStyle(Scalar scalar) => scalar.Style is ScalarStyle.Any && scalar.Value.AsSpan().ContainsAny('\r', '\n');

    private static string EmitEntry(YamlNode key, YamlNode? value, int column, out BlockEnd blockEnd)
    {
        var mapping = new YamlMapping { { key.DeepCloneElement(), value?.DeepCloneElement() } };
        var text = Emit(mapping, column, inFlow: false, out blockEnd);

        // The aliases refer to the nodes of the model, and not to their copies
        SetAnchors(key);
        if (value is not null)
        {
            SetAnchors(value);
        }

        return text;
    }

    // Writes a node with the emitter, with the lines after the first one indented to the column of the node. blockEnd is the
    // block scalar that ends the text: the style that the emitter writes can be another one than the style of the scalar.
    private static string Emit(YamlNode node, int column, bool inFlow, out BlockEnd blockEnd)
    {
        blockEnd = BlockEnd.None;

        // A tag that needs a new directive makes the stream written again, with the directive: the text of the node, which
        // the emitter cannot write without the directive, is not used
        CheckTags(node);
        if (s_needsTagDirective)
            return string.Empty;

        SetAnchors(node);

        var element = node.DeepCloneElement();
        element.ClearAliasSource();
        if (inFlow)
        {
            SetFlowStyle(element);
        }

        // The emitter writes the indentation of a block scalar that starts with a space or a line break in its header, from
        // the column of its parent, which the column of the scalar is not
        if (column > 0 && element is YamlValue { Scalar.Value: [var first, ..] } && char.IsWhiteSpace(first))
        {
            SetFlowStyle(element);
        }

        WriteEmptyScalarsAsNull(element);

        // A scalar of a flow collection is written in one: a plain scalar cannot have the same characters as in a block
        var isFlowScalar = inFlow && element is YamlValue;
        if (isFlowScalar)
        {
            element = new YamlSequence { element };
            ((YamlSequence)element).Style = YamlStyle.Flow;
        }

        var writer = new StringWriter(CultureInfo.InvariantCulture);
        var emitter = new Emitter(writer);
        YamlModelText.WriteTo(element, emitter, suppressDocumentTags: true, s_documentTags ?? []);
        if (!inFlow && LastNode(element) is YamlValue last && emitter.LastScalarStyle is ScalarStyle.Literal or ScalarStyle.Folded)
        {
            blockEnd = EndsWithEmptyLine(last.Value) ? BlockEnd.Kept : BlockEnd.Block;
        }

        var text = writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);

        // Remove the document markers that the emitter writes for a single node
        if (text.StartsWith("--- ", StringComparison.Ordinal))
        {
            text = text[4..];
        }
        else if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        if (text.EndsWith("\n...\n", StringComparison.Ordinal))
        {
            text = text[..^4];
        }

        // The line break that ends the node is the one of the source; the empty lines of a kept block scalar stay
        if (text is [.., '\n'])
        {
            text = text[..^1];
        }

        if (isFlowScalar)
        {
            text = text[1..^1];
        }

        if (column > 0 && text.Contains('\n', StringComparison.Ordinal))
        {
            // Indent the lines after the first one, except the empty lines
            var indent = new string(' ', column);
            var lines = text.Split('\n');
            for (var i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length > 0)
                {
                    lines[i] = indent + lines[i];
                }
            }

            text = string.Join('\n', lines);
        }

        return text;

        static YamlNode LastNode(YamlNode node)
        {
            while (true)
            {
                switch (node)
                {
                    case YamlMapping { Count: > 0 } mapping:
                        node = mapping.GetValue(mapping.Count - 1) ?? mapping.GetKey(mapping.Count - 1);
                        break;

                    case YamlSequence { Count: > 0 } sequence:
                        node = sequence[sequence.Count - 1];
                        break;

                    default:
                        return node;
                }
            }
        }
    }

    // The emitter writes an empty plain scalar as '' where it cannot leave it empty, which is a string instead of a null
    private static void WriteEmptyScalarsAsNull(YamlNode element)
    {
        switch (element)
        {
            case YamlMapping mapping:
                foreach (var entry in mapping)
                {
                    WriteEmptyScalarsAsNull(entry.Key);
                    if (entry.Value is not null)
                    {
                        WriteEmptyScalarsAsNull(entry.Value);
                    }
                }

                break;

            case YamlSequence sequence:
                foreach (var item in sequence)
                {
                    WriteEmptyScalarsAsNull(item);
                }

                break;

            case YamlValue { Scalar: { Value.Length: 0, Style: ScalarStyle.Plain or ScalarStyle.Any, Tag: null } scalar } value:
                value.Scalar = new Scalar(scalar.Anchor, scalar.Tag, "null", ScalarStyle.Plain, scalar.IsPlainImplicit, scalar.IsQuotedImplicit, scalar.Start, scalar.End) { IsTagResolved = scalar.IsTagResolved };
                break;
        }
    }

    private static void SetFlowStyle(YamlNode element)
    {
        switch (element)
        {
            case YamlMapping mapping:
                mapping.Style = YamlStyle.Flow;
                foreach (var entry in mapping)
                {
                    SetFlowStyle(entry.Key);
                    if (entry.Value is not null)
                    {
                        SetFlowStyle(entry.Value);
                    }
                }

                break;

            case YamlSequence sequence:
                sequence.Style = YamlStyle.Flow;
                foreach (var item in sequence)
                {
                    SetFlowStyle(item);
                }

                break;

            case YamlValue value when value.Scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded || IsMultiLineOfAnyStyle(value.Scalar):
                var scalar = value.Scalar;
                value.Scalar = new Scalar(scalar.Anchor, scalar.Tag, scalar.Value, ScalarStyle.DoubleQuoted, scalar.IsPlainImplicit, scalar.IsQuotedImplicit, scalar.Start, scalar.End) { IsTagResolved = scalar.IsTagResolved };
                break;
        }
    }

    private static string EmitStream(YamlStream stream)
    {
        var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.WriteTo(writer);
        return writer.ToString();
    }

    private static YamlNode DeepCloneElement(this YamlNode element) => (YamlNode)element.DeepClone();

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Edit(int Start, int End, string Text, BlockEnd BlockEnd = BlockEnd.None);

    /// <summary>Where a node is in the text.</summary>
    /// <param name="Kind">What contains the node.</param>
    /// <param name="Column">The column of the entries of the block collection that contains the node, or -1.</param>
    /// <param name="KeyEnd">For a value, the end of its key.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Slot(SlotKind Kind, int Column = -1, int KeyEnd = -1)
    {
        public bool IsFlow => Kind is SlotKind.Flow or SlotKind.FlowKey;
    }

    private enum SlotKind
    {
        /// <summary>The root node of a document.</summary>
        Root,

        /// <summary>A key of a block mapping, without a '?'.</summary>
        Key,

        /// <summary>A key of a block mapping, after a '?'.</summary>
        ExplicitKey,

        /// <summary>A value of a block mapping.</summary>
        Value,

        /// <summary>An item of a block sequence.</summary>
        Item,

        /// <summary>A key of a mapping in a flow collection.</summary>
        FlowKey,

        /// <summary>A value or an item in a flow collection.</summary>
        Flow,
    }

    /// <summary>The block scalar that ends a text.</summary>
    private enum BlockEnd
    {
        /// <summary>The text does not end with a block scalar.</summary>
        None,

        /// <summary>The empty lines after the text are not part of the value of the scalar that ends it.</summary>
        Block,

        /// <summary>The empty lines after the text are part of the value of the scalar that ends it.</summary>
        Kept,
    }
}
