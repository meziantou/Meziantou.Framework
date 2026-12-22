using System.Collections;
using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>Represents the Yaml Sequence.</summary>
public class YamlSequence : YamlContainer, IList<YamlNode>
{
    private SequenceStart _sequenceStart;
    private readonly List<YamlNode> _contents;

    /// <summary>Initializes a new instance of this type.</summary>
    public YamlSequence()
    {
        _sequenceStart = new SequenceStart();
        SequenceEnd = new SequenceEnd();
        _contents = new List<YamlNode>();
    }

    internal YamlSequence(SequenceStart sequenceStart, SequenceEnd sequenceEnd, List<YamlNode> contents)
    {
        // A new node is not a change of a model: the setter, which records the changes, is not used
        _contents = contents;
        _sequenceStart = sequenceStart;
        SequenceEnd = sequenceEnd;
    }

    /// <summary>Gets sequence Start.</summary>
    public SequenceStart SequenceStart
    {
        get => _sequenceStart;
        [MemberNotNull(nameof(_sequenceStart))]
        set
        {
            OnChanging();
            _sequenceStart = value;
        }
    }

    internal SequenceEnd SequenceEnd { get; }

    /// <summary>Gets anchor.</summary>
    public override string? Anchor
    {
        get { return _sequenceStart.Anchor; }
        set
        {
            SequenceStart = new SequenceStart(value,
                _sequenceStart.Tag,
                _sequenceStart.IsImplicit,
                _sequenceStart.Style,
                _sequenceStart.Start,
                _sequenceStart.End) { IsTagResolved = _sequenceStart.IsTagResolved };
        }
    }

    /// <summary>Gets tag.</summary>
    public override string? Tag
    {
        get { return _sequenceStart.Tag; }
        set
        {
            SequenceStart = new SequenceStart(_sequenceStart.Anchor,
                value,
                string.IsNullOrEmpty(value),
                _sequenceStart.Style,
                _sequenceStart.Start,
                _sequenceStart.End);
        }
    }

    /// <summary>Gets style.</summary>
    public override YamlStyle Style
    {
        get { return _sequenceStart.Style; }
        set
        {
            SequenceStart = new SequenceStart(_sequenceStart.Anchor,
                _sequenceStart.Tag,
                _sequenceStart.IsImplicit,
                value,
                _sequenceStart.Start,
                _sequenceStart.End) { IsTagResolved = _sequenceStart.IsTagResolved };
        }
    }

    /// <summary>Gets a value indicating whether is Canonical.</summary>
    public override bool IsCanonical { get { return _sequenceStart.IsCanonical; } }

    /// <summary>Gets is Implicit.</summary>
    public override bool IsImplicit
    {
        get { return _sequenceStart.IsImplicit; }
        set
        {
            SequenceStart = new SequenceStart(_sequenceStart.Anchor,
                _sequenceStart.Tag,
                value,
                _sequenceStart.Style,
                _sequenceStart.Start,
                _sequenceStart.End) { IsTagResolved = _sequenceStart.IsTagResolved };
        }
    }

    /// <summary>Loads data.</summary>
    public static YamlSequence Load(EventReader eventReader)
    {
        return Load(eventReader, context: null);
    }

    internal static YamlSequence Load(EventReader eventReader, YamlModelLoadContext? context)
    {
        var sequenceStart = eventReader.Expect<SequenceStart>();

        var children = RentLoadedChildren();
        var first = children.Count;
        try
        {
            while (!eventReader.Accept<SequenceEnd>())
            {
                var item = ReadElement(eventReader, context);
                if (item != null)
                    children.Add(item);
            }

            var sequenceEnd = eventReader.Expect<SequenceEnd>();
            var contents = new List<YamlNode>(children.Count - first);
            for (var i = first; i < children.Count; i++)
            {
                contents.Add(children[i]!);
            }

            return new YamlSequence(sequenceStart, sequenceEnd, contents);
        }
        finally
        {
            ReturnLoadedChildren(children, first);
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    /// <summary>Gets enumerator.</summary>
    public IEnumerator<YamlNode> GetEnumerator()
    {
        return _contents.GetEnumerator();
    }

    /// <summary>Adds an item.</summary>
    public void Add(YamlNode item)
    {
        OnChanging();
        _contents.Add(item);
    }

    /// <summary>Removes all elements from the collection.</summary>
    public void Clear()
    {
        OnChanging();
        _contents.Clear();
    }

    /// <summary>Determines whether a value exists.</summary>
    public bool Contains(YamlNode item)
    {
        return _contents.Contains(item);
    }

    /// <summary>Copies the elements to an array starting at the specified index.</summary>
    public void CopyTo(YamlNode[] array, int arrayIndex)
    {
        _contents.CopyTo(array, arrayIndex);
    }

    /// <summary>Removes an item.</summary>
    public bool Remove(YamlNode item)
    {
        OnChanging();
        var index = IndexOf(item);
        if (index >= 0)
        {
            RemoveAt(index);
            return true;
        }

        return false;
    }

    /// <summary>Gets count.</summary>
    public int Count { get { return _contents.Count; } }

    /// <summary>Gets a value indicating whether is Read Only.</summary>
    public bool IsReadOnly { get { return false; } }

    /// <summary>Gets the zero-based index of the specified item.</summary>
    public int IndexOf(YamlNode item)
    {
        return _contents.IndexOf(item);
    }

    /// <summary>Inserts an item at the specified index.</summary>
    public void Insert(int index, YamlNode item)
    {
        OnChanging();
        _contents.Insert(index, item);
    }

    /// <summary>Removes at.</summary>
    public void RemoveAt(int index)
    {
        OnChanging();
        _contents.RemoveAt(index);
    }

    /// <summary>Gets or sets an element at the specified index.</summary>
    public YamlNode this[int index]
    {
        get { return _contents[index]; }
        set
        {
            OnChanging();
            _contents[index] = value;
        }
    }

    /// <summary>Creates a deep clone of the current value.</summary>
    public override YamlNode DeepClone()
    {
        YamlModelText.EnsureCanCopyChildren(this);
        var contentsClone = new List<YamlNode>(_contents.Count);
        for (var i = 0; i < _contents.Count; i++)
            contentsClone.Add((YamlNode)_contents[i].DeepClone());

        return new YamlSequence(_sequenceStart, SequenceEnd, contentsClone);
    }
}
