using System.Collections.ObjectModel;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Tokens;

namespace Meziantou.Framework.Yaml;

/// <summary>
/// Collection of <see cref="TagDirective"/>.
/// </summary>
public class TagDirectiveCollection : KeyedCollection<string, TagDirective>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagDirectiveCollection"/> class.
    /// </summary>
    public TagDirectiveCollection()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TagDirectiveCollection"/> class.
    /// </summary>
    /// <param name="tagDirectives">Initial content of the collection.</param>
    public TagDirectiveCollection(IEnumerable<TagDirective> tagDirectives)
    {
        foreach (var tagDirective in tagDirectives)
        {
            Add(tagDirective);
        }
    }

    // The directives of a loaded document, kept from its first change when the document keeps its text
    private bool _isTracked;
    private TagDirective[]? _loadedDirectives;

    /// <summary>Starts recording the changes of the collection, see <see cref="IsChanged"/>.</summary>
    internal void StartTracking()
    {
        _isTracked = true;
        _loadedDirectives = null;
    }

    /// <summary>Gets a value indicating whether the directives are not the ones of the collection when <see cref="StartTracking"/> was called.</summary>
    internal bool IsChanged => _loadedDirectives is not null && !_loadedDirectives.AsSpan().SequenceEqual([.. this]);

    /// <inheritdoc/>
    protected override void InsertItem(int index, TagDirective item)
    {
        OnChanging();
        base.InsertItem(index, item);
    }

    /// <inheritdoc/>
    protected override void SetItem(int index, TagDirective item)
    {
        OnChanging();
        base.SetItem(index, item);
    }

    /// <inheritdoc/>
    protected override void RemoveItem(int index)
    {
        OnChanging();
        base.RemoveItem(index);
    }

    /// <inheritdoc/>
    protected override void ClearItems()
    {
        OnChanging();
        base.ClearItems();
    }

    private void OnChanging()
    {
        if (!_isTracked)
            return;

        YamlSourceEditor.OnModelChanging();
        _loadedDirectives ??= [.. this];
    }

    /// <inheritdoc/>
    protected override string GetKeyForItem(TagDirective item) => item.Handle;

    /// <summary>Gets a value indicating whether the collection contains a directive with the same handle</summary>
    public new bool Contains(TagDirective directive) => Contains(GetKeyForItem(directive));
}