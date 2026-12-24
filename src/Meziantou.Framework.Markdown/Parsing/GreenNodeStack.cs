using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>A list of green nodes, whose top elements are the children of the node being built.</summary>
/// <remarks>
/// The nodes are in a struct, so that storing one does not check the type of the array: <see cref="GreenNode"/> is not sealed,
/// so an array of it can be an array of a derived type, which every store into it checks.
/// The backing array is rented from <see cref="ArrayPool{T}.Shared"/> and returned on <see cref="Dispose"/>.
/// </remarks>
internal struct GreenNodeStack : IDisposable
{
    private Slot[] _slots;
    private int _maxCount;

    public GreenNodeStack(int initialCapacity = 64)
    {
        _slots = ArrayPool<Slot>.Shared.Rent(initialCapacity);
    }

    public int Count { get; private set; }

    public void Push(GreenNode? node)
    {
        var count = Count;
        if (count == _slots.Length)
        {
            Grow();
        }

        _slots[count].Node = node;
        count++;
        Count = count;
        if (count > _maxCount)
        {
            _maxCount = count;
        }
    }

    /// <summary>Gets the nodes from <paramref name="start"/>.</summary>
    /// <remarks>A slot is a struct whose only field is the node, so the slots are read as nodes, as ImmutableArray reads its array.</remarks>
    public readonly ReadOnlySpan<GreenNode?> From(int start) => start == Count ? [] : unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<Slot, GreenNode?>(ref _slots[start]), Count - start));

    /// <summary>Removes the nodes from <paramref name="count"/>.</summary>
    /// <remarks>The slots keep the nodes until <see cref="Dispose"/> clears them.</remarks>
    public void Truncate(int count) => Count = count;

    public void Dispose()
    {
        var slots = _slots;
        if (slots is not null)
        {
            _slots = null!;
            if (_maxCount > 0)
            {
                Array.Clear(slots, 0, _maxCount);
            }

            Count = 0;
            _maxCount = 0;
            ArrayPool<Slot>.Shared.Return(slots, clearArray: false);
        }
    }

    private void Grow()
    {
        var oldSlots = _slots;
        var newSlots = ArrayPool<Slot>.Shared.Rent(oldSlots.Length * 2);
        oldSlots.AsSpan(0, Count).CopyTo(newSlots);
        Array.Clear(oldSlots, 0, _maxCount);
        ArrayPool<Slot>.Shared.Return(oldSlots, clearArray: false);
        _slots = newSlots;
    }

    private struct Slot
    {
        public GreenNode? Node;
    }
}
