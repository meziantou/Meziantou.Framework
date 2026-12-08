using System.Collections;
using System.Diagnostics;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The execution context stack of an engine: the frames of the running code, the innermost last. A pop does not clear the
/// slot of the frame: the calls of a loop push the same frame of the pool at the same depth, and the slot is written only
/// when the frame changes (each write of a reference runs the write barrier of the GC). The slots are cleared when the
/// stack becomes empty (the end of the entry into JavaScript): no frame of a completed call is kept after that.
/// </summary>
internal sealed class FrameStack : IReadOnlyList<Frame>
{
    private Frame?[] _items = new Frame?[16];
    private int _count;

    // The number of slots that may hold a frame (the deepest count since the stack was empty)
    private int _used;

    public int Count => _count;

    public Frame this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return _items[index]!;
        }
    }

    public void Push(Frame frame)
    {
        if (_count == _items.Length)
        {
            Array.Resize(ref _items, _items.Length * 2);
        }

        ref var slot = ref _items[_count];
        if (!ReferenceEquals(slot, frame))
        {
            slot = frame;
        }

        _count++;
        if (_count > _used)
        {
            _used = _count;
        }
    }

    public void Pop()
    {
        Debug.Assert(_count > 0);
        _count--;
        if (_count == 0)
        {
            Array.Clear(_items, 0, _used);
            _used = 0;
        }
    }

    public IEnumerator<Frame> GetEnumerator()
    {
        for (var i = 0; i < _count; i++)
        {
            yield return _items[i]!;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
