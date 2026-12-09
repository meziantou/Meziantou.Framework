using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>
/// Keeps the syntax tree of the files updated last, so that the next update of a file does not parse the whole file
/// again. The tests of a class usually update the snapshots of the same file one after the other, and parsing a large
/// file is most of the cost of an update.
/// </summary>
/// <remarks>
/// A tree is only returned when the file still holds the text the tree was stored for, and when the file is parsed with
/// the same options. After an update, the tree of the new text is built from the previous tree by an incremental parse,
/// which produces the same tree as a full parse. It is built when the next update needs it, not when it is stored, so the
/// last update of a file does not pay for it.
/// The cache only keeps a few files, so a long test run does not keep the tree of every file it updated.
/// </remarks>
internal sealed class SyntaxTreeCache(int capacity)
{
    private readonly Lock _lock = new();

    // The most recently used entry is the last one
    private readonly List<Entry> _entries = new(capacity);

    /// <summary>Returns the tree of <paramref name="text"/>, or <see langword="null"/> when it is not in the cache.</summary>
    /// <param name="sourcePath">The source file the tree belongs to, which identifies the entry.</param>
    /// <param name="text">The text read from the file.</param>
    /// <param name="options">The options the file must be parsed with.</param>
    /// <param name="treePath">The path of the file the text was read from, which is the path of the returned tree.</param>
    public SyntaxTree? TryGet(FullPath sourcePath, SourceText text, CSharpParseOptions options, string treePath)
    {
        Entry? entry;
        lock (_lock)
        {
            var index = IndexOf(sourcePath);
            if (index < 0)
                return null;

            entry = _entries[index];
        }

        if (!entry.Options.Equals(options) || !entry.Text.ContentEquals(text))
            return null;

        var tree = entry.Tree.WithChangedText(entry.Text);
        if (tree.FilePath != treePath)
        {
            tree = tree.WithFilePath(treePath);
        }

        // Storing the tree marks the file as the most recently used one, and the incremental parse is done once, even when
        // the update does not change the file
        Set(sourcePath, options, tree);
        return tree;
    }

    /// <summary>Stores the tree of the text of the file.</summary>
    public void Set(FullPath sourcePath, CSharpParseOptions options, SyntaxTree tree) => Set(sourcePath, options, tree, tree.GetText());

    /// <summary>Stores the tree of <paramref name="newText"/>, which is the text of <paramref name="tree"/> with some changes.</summary>
    public void Set(FullPath sourcePath, CSharpParseOptions options, SyntaxTree tree, SourceText newText)
    {
        var entry = new Entry(sourcePath, options, tree, newText);
        lock (_lock)
        {
            var index = IndexOf(sourcePath);
            if (index >= 0)
            {
                _entries.RemoveAt(index);
            }
            else if (_entries.Count >= capacity)
            {
                _entries.RemoveAt(0);
            }

            _entries.Add(entry);
        }
    }

    private int IndexOf(FullPath sourcePath)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].SourcePath == sourcePath)
                return i;
        }

        return -1;
    }

    /// <param name="Tree">A tree whose text is <paramref name="Text"/>, or a text that <paramref name="Text"/> was built from with <see cref="SourceText.WithChanges(TextChange[])"/>.</param>
    private sealed record Entry(FullPath SourcePath, CSharpParseOptions Options, SyntaxTree Tree, SourceText Text);
}
