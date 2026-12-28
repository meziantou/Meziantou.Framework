using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

public partial class JsObject
{
    // The kind of the array that stores the dense elements. The storage starts as the smallest kind that holds the first
    // element and moves to Mixed when a value of another kind is stored (it never moves back).
    private enum ElementKind : byte
    {
        None,

        // double[]: numbers only, 8 bytes per element. A hole is a NaN with a payload that no stored number has.
        Number,

        // CellSlot[]: the values that are not numbers, 8 bytes per element. A hole is HoleCell.Instance.
        Reference,

        // JsValue[]: any value, 16 bytes per element.
        Mixed,
    }

    // A reference without the covariance checks of JsCell?[] (reads and writes of the elements stay cheap)
    private readonly record struct CellSlot(JsCell? Cell);

    private const long NumberHoleBits = 0x7FF8_DEAD_BEEF_0001;

    private static readonly double NumberHole = BitConverter.Int64BitsToDouble(NumberHoleBits);

    // The bits of -0
    private const long NegativeZeroBits = long.MinValue;

    // The number of slots that a search of the dense elements reads between two counts of the work (see JsEngine.CountCurrentWork)
    private const int DenseSearchChunkLength = 4096;

    // The storage of a large array is in the large object heap, where the allocations count toward a gen2 collection. The
    // storages of this size come from the shared array pools, and the storage that a growth replaces goes back to them
    // (nothing else references it: the storage never leaves the object). The growth doubles the length, so the sizes are
    // the powers of two of the pools. A rented array may be longer than requested: the capacity is the length of the
    // array, and every slot of it is initialized. A returned array is cleared: the pools are shared with the rest of the
    // process, which must not read the values of the scripts.
    private const int PooledStorageMinBytes = 85_000;
    private const int PooledStorageMaxLength = 1 << 24;

    // The storages that are kept when the length of an array decreases: the array often gets its elements back (a reused
    // buffer), and a small storage costs little
    private const int ShrinkableStorageMinLength = 1 << 16;

    // Elements in which a hole is an absent property: the dense storage of the array indices (attributes: W/E/C). The
    // element i is at _elementStart + i in the storage: removing the first elements (shift) moves the start instead of the
    // other elements, and the free slots before the start take the elements inserted at the front (unshift). The slots
    // before the start are holes.
    private object? _elements;
    private ElementKind _elementKind;
    private int _elementStart;

    // The number of elements that are not holes
    private int _denseCount;

    private int StorageLength => _elementKind switch
    {
        ElementKind.Number => ((double[])_elements!).Length,
        ElementKind.Reference => ((CellSlot[])_elements!).Length,
        ElementKind.Mixed => ((JsValue[])_elements!).Length,
        _ => 0,
    };

    /// <summary>Gets the number of slots of the dense elements (the holes included).</summary>
    internal int DenseCapacity => StorageLength - _elementStart;

    /// <summary>Reads a dense element: false when the index is outside the storage or the element is a hole.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetDenseElement(uint index, out JsValue value)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                {
                    var numbers = ((double[])_elements!);
                    var position = (ulong)index + (uint)_elementStart;
                    if (position < (ulong)numbers.Length)
                    {
                        var number = numbers[(int)position];
                        if (BitConverter.DoubleToInt64Bits(number) != NumberHoleBits)
                        {
                            value = new JsValue(number);
                            return true;
                        }
                    }

                    break;
                }

            case ElementKind.Reference:
                {
                    var cells = ((CellSlot[])_elements!);
                    var position = (ulong)index + (uint)_elementStart;
                    if (position < (ulong)cells.Length)
                    {
                        var cell = cells[(int)position].Cell;
                        if (!ReferenceEquals(cell, HoleCell.Instance))
                        {
                            value = new JsValue(cell);
                            return true;
                        }
                    }

                    break;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!);
                    var position = (ulong)index + (uint)_elementStart;
                    if (position < (ulong)values.Length)
                    {
                        value = values[(int)position];
                        if (!value.IsHole)
                            return true;
                    }

                    break;
                }
        }

        value = default;
        return false;
    }

    /// <summary>Gets whether the index is in the dense elements and is not a hole.</summary>
    internal bool HasDenseElement(uint index) => TryGetDenseElement(index, out _);

    private bool IsDenseHole(int index)
    {
        index += _elementStart;
        return _elementKind switch
        {
            ElementKind.Number => BitConverter.DoubleToInt64Bits(((double[])_elements!)[index]) == NumberHoleBits,
            ElementKind.Reference => ReferenceEquals(((CellSlot[])_elements!)[index].Cell, HoleCell.Instance),
            ElementKind.Mixed => ((JsValue[])_elements!)[index].IsHole,
            _ => true,
        };
    }

    /// <summary>Replaces an element that exists in the dense elements: false when the index is a hole or outside the storage.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryReplaceDenseElement(uint index, JsValue value)
    {
        if (index >= (uint)DenseCapacity || IsDenseHole((int)index))
            return false;

        StoreDenseElement((int)index, value);
        return true;
    }

    /// <summary>Stores a value in a slot of the storage (the index is in range), moving to a wider kind when needed; true when the slot was a hole.</summary>
    private bool StoreDenseElement(int index, JsValue value)
    {
        var position = _elementStart + index;
        switch (_elementKind)
        {
            case ElementKind.Number when value.IsNumber:
                {
                    var number = value.NumberValue;
                    if (double.IsNaN(number) && BitConverter.DoubleToInt64Bits(number) == NumberHoleBits)
                    {
                        number = double.NaN;
                    }

                    ref var slot = ref ((double[])_elements!)[position];
                    var wasHole = BitConverter.DoubleToInt64Bits(slot) == NumberHoleBits;
                    slot = number;
                    return wasHole;
                }

            case ElementKind.Reference when !value.IsNumber:
                {
                    ref var slot = ref ((CellSlot[])_elements!)[position];
                    var wasHole = ReferenceEquals(slot.Cell, HoleCell.Instance);
                    slot = new CellSlot(value.Cell);
                    return wasHole;
                }

            case ElementKind.Mixed:
                {
                    ref var slot = ref ((JsValue[])_elements!)[position];
                    var wasHole = slot.IsHole;
                    slot = value;
                    return wasHole;
                }
        }

        ConvertToMixed(DenseCapacity);
        ref var mixedSlot = ref ((JsValue[])_elements!)[index];
        var mixedWasHole = mixedSlot.IsHole;
        mixedSlot = value;
        return mixedWasHole;
    }

    private static bool IsPooledStorageLength(int length, int elementSize)
    {
        return length <= PooledStorageMaxLength && (long)length * elementSize >= PooledStorageMinBytes && BitOperations.IsPow2(length);
    }

    /// <summary>
    /// Gets the length of the storage of the dense elements of an object that starts with <paramref name="length"/>
    /// elements, with room for a growth.
    /// </summary>
    /// <remarks>
    /// The large storages have the sizes of the array pools (as <see cref="TrySetElement"/>), except when that size would
    /// move a storage of the small object heap to the large object heap (10,000 references take 80,000 bytes, and 16,384
    /// take 131,072): the storage is then the largest one of the small object heap. A rented storage of an array that is
    /// not grown is never returned, so each of them is a new allocation that counts toward a gen2 collection
    /// (JSON.parse of an array of 10,000 objects ran a gen2 collection every few calls).
    /// </remarks>
    private static int GetInitialStorageLength(int length, int elementSize)
    {
        if (length is < PooledStorageMinBytes / 16 or >= PooledStorageMaxLength)
            return length;

        var rounded = (int)BitOperations.RoundUpToPowerOf2((uint)length);
        if ((long)rounded * elementSize < PooledStorageMinBytes)
            return rounded;

        // The array header is part of the size that the threshold of the large object heap applies to
        var smallObjectHeapLength = (PooledStorageMinBytes - 32) / elementSize;
        return length <= smallObjectHeapLength ? smallObjectHeapLength : rounded;
    }

    private static T[] AllocateStorage<T>(int length, int elementSize)
    {
        JsEngine.EnsureCurrentCanAllocate((long)length * elementSize);

        // A rented array is not cleared and may be longer than requested: the caller writes every element of the array
        return IsPooledStorageLength(length, elementSize) ? ArrayPool<T>.Shared.Rent(length) : new T[length];
    }

    private static void ReleaseStorage<T>(T[] storage, int elementSize)
    {
        if (IsPooledStorageLength(storage.Length, elementSize))
        {
            ArrayPool<T>.Shared.Return(storage, clearArray: true);
        }
    }

    /// <summary>
    /// Copies the elements (from the start) to a new storage, after <paramref name="front"/> free slots, with room for
    /// <paramref name="capacity"/> elements (at least the current capacity): the other slots are holes.
    /// </summary>
    private static T[] CopyStorage<T>(T[] storage, int start, int front, int capacity, int elementSize, T hole)
    {
        var copy = AllocateStorage<T>(front + capacity, elementSize);
        var elements = storage.AsSpan(start);
        copy.AsSpan(0, front).Fill(hole);
        elements.CopyTo(copy.AsSpan(front));
        copy.AsSpan(front + elements.Length).Fill(hole);
        ReleaseStorage(storage, elementSize);
        return copy;
    }

    /// <summary>Moves the elements to a new storage of the same kind (see <see cref="CopyStorage"/>).</summary>
    private void ReallocateStorage(int front, int capacity)
    {
        _elements = _elementKind switch
        {
            ElementKind.Number => CopyStorage((double[])_elements!, _elementStart, front, capacity, elementSize: 8, NumberHole),
            ElementKind.Reference => CopyStorage((CellSlot[])_elements!, _elementStart, front, capacity, elementSize: 8, new CellSlot(HoleCell.Instance)),
            _ => CopyStorage((JsValue[])_elements!, _elementStart, front, capacity, elementSize: 16, JsValue.Hole),
        };

        _elementStart = front;
    }

    /// <summary>Moves the elements to the beginning of the storage (the free slots before them go after them).</summary>
    private void CompactStorage()
    {
        var start = _elementStart;
        var capacity = DenseCapacity;
        _elementStart = 0;
        MoveDenseElements(start, 0, capacity);
        FillDenseHoles(capacity, start);
    }

    /// <summary>Moves the elements to a JsValue[] of the given length (at least the current capacity).</summary>
    private void ConvertToMixed(int length)
    {
        var mixed = AllocateStorage<JsValue>(length, elementSize: 16);
        var start = _elementStart;
        var capacity = DenseCapacity;
        switch (_elementKind)
        {
            case ElementKind.Number:
                {
                    var numbers = ((double[])_elements!);
                    for (var i = 0; i < capacity; i++)
                    {
                        var number = numbers[start + i];
                        mixed[i] = BitConverter.DoubleToInt64Bits(number) == NumberHoleBits ? JsValue.Hole : new JsValue(number);
                    }

                    ReleaseStorage(numbers, elementSize: 8);
                    break;
                }

            case ElementKind.Reference:
                {
                    var cells = ((CellSlot[])_elements!);
                    for (var i = 0; i < capacity; i++)
                    {
                        mixed[i] = new JsValue(cells[start + i].Cell);
                    }

                    ReleaseStorage(cells, elementSize: 8);
                    break;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!);
                    Array.Copy(values, start, mixed, 0, capacity);
                    ReleaseStorage(values, elementSize: 16);
                    break;
                }
        }

        mixed.AsSpan(capacity).Fill(JsValue.Hole);
        _elements = mixed;
        _elementKind = ElementKind.Mixed;
        _elementStart = 0;
    }

    /// <summary>
    /// Stores the values (none is a hole) as the dense elements of an object that has none yet, in a storage of the kind
    /// that holds all of them (no conversion from a narrower kind while the values are added one by one).
    /// </summary>
    internal void InitializeDenseElements(ReadOnlySpan<JsValue> values)
    {
        if (values.IsEmpty)
            return;

        var length = values.Length;
        JsEngine.CountCurrentLongWork(length);
        var numberCount = 0;
        foreach (var value in values)
        {
            if (value.IsNumber)
            {
                numberCount++;
            }
        }

        if (numberCount == values.Length)
        {
            var numbers = AllocateStorage<double>(GetInitialStorageLength(length, elementSize: 8), elementSize: 8);
            for (var i = 0; i < values.Length; i++)
            {
                var number = values[i].NumberValue;
                numbers[i] = BitConverter.DoubleToInt64Bits(number) == NumberHoleBits ? double.NaN : number;
            }

            _elements = numbers;
            _elementKind = ElementKind.Number;
        }
        else if (numberCount == 0)
        {
            var cells = AllocateStorage<CellSlot>(GetInitialStorageLength(length, elementSize: 8), elementSize: 8);
            for (var i = 0; i < values.Length; i++)
            {
                cells[i] = new CellSlot(values[i].Cell);
            }

            _elements = cells;
            _elementKind = ElementKind.Reference;
        }
        else
        {
            var mixed = AllocateStorage<JsValue>(GetInitialStorageLength(length, elementSize: 16), elementSize: 16);
            values.CopyTo(mixed);
            _elements = mixed;
            _elementKind = ElementKind.Mixed;
        }

        FillDenseHoles(values.Length, StorageLength - values.Length);
        _denseCount = values.Length;
    }

    /// <summary>
    /// Stores the strings of one character of a text as the dense elements of an object that has none yet, as
    /// <see cref="InitializeDenseElements(ReadOnlySpan{JsValue})"/> does, without an intermediate array.
    /// </summary>
    internal void InitializeDenseCharacters(ReadOnlySpan<char> characters)
    {
        // The strings that are not shared are allocated: the limits are checked between the parts of a long text
        const int CharactersPerPart = 1024;

        if (characters.IsEmpty)
            return;

        var length = characters.Length;
        var cells = AllocateStorage<CellSlot>(GetInitialStorageLength(length, elementSize: 8), elementSize: 8);
        for (var start = 0; start < length; start += CharactersPerPart)
        {
            var end = Math.Min(start + CharactersPerPart, length);
            JsEngine.CountCurrentWork(end - start);
            for (var i = start; i < end; i++)
            {
                cells[i] = new CellSlot(JsString.Create(characters[i]));
            }
        }

        _elements = cells;
        _elementKind = ElementKind.Reference;
        FillDenseHoles(length, StorageLength - length);
        _denseCount = length;
    }

    /// <summary>
    /// Deletes the elements of the property table whose index is at least <paramref name="start"/>, from the last one: returns
    /// the index of the first one that is not configurable (the deletion stops), or -1. No code runs.
    /// </summary>
    internal long DeleteTableIndicesFrom(uint start)
    {
        if (HasOnlyDenseElements || _map is not PropertyTable table)
            return -1;

        var result = -1L;
        var deleted = false;
        long index;
        while ((index = table.GetLastIndex()) >= start)
        {
            JsEngine.CountCurrentWork(1);
            var position = table.Find(new PropertyKey((uint)index));
            if ((table.GetFlags(position) & PropertyFlags.Configurable) == 0)
            {
                result = index;
                break;
            }

            table.Remove(position);
            deleted = true;
        }

        if (index < 0)
        {
            // The next elements can be dense again
            Flags &= ~ObjectFlags.IndexedProperties;
        }

        if (deleted)
        {
            OnStructureChanged();
        }

        return result;
    }

    /// <summary>Makes a hole of an element.</summary>
    private void RemoveDenseElement(int index)
    {
        if (IsDenseHole(index))
            return;

        _denseCount--;
        var position = _elementStart + index;
        switch (_elementKind)
        {
            case ElementKind.Number:
                ((double[])_elements!)[position] = NumberHole;
                break;
            case ElementKind.Reference:
                ((CellSlot[])_elements!)[position] = new CellSlot(HoleCell.Instance);
                break;
            case ElementKind.Mixed:
                ((JsValue[])_elements!)[position] = JsValue.Hole;
                break;
        }
    }

    /// <summary>Sets slots to holes (the count of the elements is not updated).</summary>
    private void FillDenseHoles(int start, int count)
    {
        start += _elementStart;
        switch (_elementKind)
        {
            case ElementKind.Number:
                ((double[])_elements!).AsSpan(start, count).Fill(NumberHole);
                break;
            case ElementKind.Reference:
                ((CellSlot[])_elements!).AsSpan(start, count).Fill(new CellSlot(HoleCell.Instance));
                break;
            case ElementKind.Mixed:
                ((JsValue[])_elements!).AsSpan(start, count).Fill(JsValue.Hole);
                break;
        }
    }

    /// <summary>Sets slots of the dense storage to a value (the slots are in range); false when the storage is not of the kind of the value (it does not change).</summary>
    private protected bool TryFillDenseSlots(int start, int count, JsValue value)
    {
        JsEngine.CountCurrentWork(count);
        var position = start + _elementStart;
        switch (_elementKind)
        {
            case ElementKind.Number when value.IsNumber:
                {
                    // As StoreDenseElement: a NaN that has the bits of a hole is not a hole
                    var number = value.NumberValue;
                    var slots = ((double[])_elements!).AsSpan(position, count);
                    UpdateDenseCount(start, count);
                    slots.Fill(double.IsNaN(number) ? double.NaN : number);
                    return true;
                }

            case ElementKind.Reference when !value.IsNumber:
                UpdateDenseCount(start, count);
                ((CellSlot[])_elements!).AsSpan(position, count).Fill(new CellSlot(value.Cell));
                return true;

            case ElementKind.Mixed:
                UpdateDenseCount(start, count);
                ((JsValue[])_elements!).AsSpan(position, count).Fill(value);
                return true;

            default:
                return false;
        }

        // The holes become elements
        void UpdateDenseCount(int start, int count)
        {
            if (_denseCount == 0)
            {
                _denseCount = count;
                return;
            }

            for (var i = start; i < start + count; i++)
            {
                if (IsDenseHole(i))
                {
                    _denseCount++;
                }
            }
        }
    }

    /// <summary>
    /// Truncates the dense elements (the length of an array decreased: the elements are below the previous length). A large
    /// storage that is less than a quarter full is replaced with a storage that is about half full, or released when the
    /// array is empty: at least as many elements as the new storage has must then be added before it grows, or half of them
    /// removed before it shrinks again, so the copies cost a constant time per element.
    /// </summary>
    internal void TruncateElements(uint length, uint previousLength)
    {
        var storageLength = StorageLength;
        if (storageLength >= ShrinkableStorageMinLength && length < (uint)storageLength / 4)
        {
            ShrinkStorage((int)Math.Min(length, (uint)DenseCapacity));
            return;
        }

        var end = (int)Math.Min(previousLength, (uint)(storageLength - _elementStart));
        if (length < (uint)end)
        {
            _denseCount -= CountDenseElements((int)length, end);
            FillDenseHoles((int)length, end - (int)length);
        }
    }

    /// <summary>Moves the first elements to a smaller storage of the same kind, with room for a growth (no storage when they are all holes).</summary>
    private void ShrinkStorage(int length)
    {
        var elements = CountDenseElements(0, length);
        if (elements == 0)
        {
            length = 0;
        }

        _elements = _elementKind switch
        {
            ElementKind.Number => TruncateStorage((double[])_elements!, _elementStart, length, elementSize: 8, NumberHole),
            ElementKind.Reference => TruncateStorage((CellSlot[])_elements!, _elementStart, length, elementSize: 8, new CellSlot(HoleCell.Instance)),
            _ => TruncateStorage((JsValue[])_elements!, _elementStart, length, elementSize: 16, JsValue.Hole),
        };

        _elementStart = 0;
        _denseCount = elements;
        if (_elements is null)
        {
            _elementKind = ElementKind.None;
        }
    }

    private static T[]? TruncateStorage<T>(T[] storage, int start, int length, int elementSize, T hole)
    {
        T[]? copy = null;
        if (length > 0)
        {
            copy = AllocateStorage<T>(GetInitialStorageLength(length * 2, elementSize), elementSize);
            storage.AsSpan(start, length).CopyTo(copy);
            copy.AsSpan(length).Fill(hole);
        }

        ReleaseStorage(storage, elementSize);
        return copy;
    }

    /// <summary>Gets whether at least one dense element is not a hole.</summary>
    internal bool HasAnyDenseElement() => _denseCount > 0;

    /// <summary>
    /// The first index in [start, end) of a dense element that is not a hole, -1 when there is none. The scanned holes are
    /// counted as work, by chunks of <see cref="DenseSearchChunkLength"/> slots.
    /// </summary>
    internal long NextDenseElement(long start, long end)
    {
        if (_denseCount == 0)
            return -1;

        end = Math.Min(end, DenseCapacity);
        if (start >= end)
            return -1;

        if (!IsDenseHole((int)start))
            return start;

        while (start < end)
        {
            var count = (int)Math.Min(DenseSearchChunkLength, end - start);
            var index = IndexOfDenseNotHole(_elementStart + (int)start, count);
            JsEngine.CountCurrentWork(index >= 0 ? index : count);
            if (index >= 0)
                return start + index;

            start += count;
        }

        return -1;
    }

    /// <summary>
    /// The last index in [end, start] of a dense element that is not a hole, -1 when there is none. The work is counted as in
    /// <see cref="NextDenseElement"/>.
    /// </summary>
    internal long PreviousDenseElement(long start, long end = 0)
    {
        if (_denseCount == 0)
            return -1;

        // The slots [end, start) are scanned
        start = Math.Min(start + 1, DenseCapacity);
        while (start > end)
        {
            var count = (int)Math.Min(DenseSearchChunkLength, start - end);
            var index = LastIndexOfDenseNotHole(_elementStart + (int)(start - count), count);
            JsEngine.CountCurrentWork(index >= 0 ? count - index : count);
            if (index >= 0)
                return start - count + index;

            start -= count;
        }

        return -1;
    }

    // The index in the slots [position, position + count) of the storage of the first element that is not a hole, -1 when there is none
    private int IndexOfDenseNotHole(int position, int count)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                return unsafe(MemoryMarshal.Cast<double, long>(((double[])_elements!).AsSpan(position, count))).IndexOfAnyExcept(NumberHoleBits);

            case ElementKind.Reference:
                {
                    var cells = ((CellSlot[])_elements!).AsSpan(position, count);
                    var hole = HoleCell.Instance;
                    for (var i = 0; i < cells.Length; i++)
                    {
                        if (!ReferenceEquals(cells[i].Cell, hole))
                            return i;
                    }

                    return -1;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!).AsSpan(position, count);
                    for (var i = 0; i < values.Length; i++)
                    {
                        if (!values[i].IsHole)
                            return i;
                    }

                    return -1;
                }
        }

        return -1;
    }

    // The index in the slots [position, position + count) of the storage of the last element that is not a hole, -1 when there is none
    private int LastIndexOfDenseNotHole(int position, int count)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                return unsafe(MemoryMarshal.Cast<double, long>(((double[])_elements!).AsSpan(position, count))).LastIndexOfAnyExcept(NumberHoleBits);

            case ElementKind.Reference:
                {
                    var cells = ((CellSlot[])_elements!).AsSpan(position, count);
                    var hole = HoleCell.Instance;
                    for (var i = cells.Length - 1; i >= 0; i--)
                    {
                        if (!ReferenceEquals(cells[i].Cell, hole))
                            return i;
                    }

                    return -1;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!).AsSpan(position, count);
                    for (var i = values.Length - 1; i >= 0; i--)
                    {
                        if (!values[i].IsHole)
                            return i;
                    }

                    return -1;
                }
        }

        return -1;
    }

    /// <summary>Gets the number of dense elements in [start, end) that are not holes.</summary>
    private int CountDenseElements(int start, int end)
    {
        if (_denseCount == 0)
            return 0;

        var count = 0;
        for (var i = start; i < end; i++)
        {
            if (!IsDenseHole(i))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// The first index in [start, end) whose element matches the value, -1 when there is none: IsStrictlyEqual (indexOf:
    /// a hole never matches) or SameValueZero (includes: a hole is undefined). The indices after the storage are holes.
    /// The work is counted by chunks of <see cref="DenseSearchChunkLength"/> slots, so that the limits can stop a long search.
    /// </summary>
    internal long IndexOfDenseElement(JsValue value, long start, long end, bool sameValueZero)
    {
        var scanEnd = Math.Min(end, DenseCapacity);
        for (var chunkStart = start; chunkStart < scanEnd; chunkStart += DenseSearchChunkLength)
        {
            var count = (int)Math.Min(DenseSearchChunkLength, scanEnd - chunkStart);
            JsEngine.CountCurrentWork(count);
            var index = IndexOfDenseElement(value, _elementStart + (int)chunkStart, count, sameValueZero);
            if (index >= 0)
                return chunkStart + index;
        }

        // The holes after the storage are undefined for includes
        var holesStart = Math.Max(start, scanEnd);
        if (sameValueZero && value.IsUndefined && holesStart < end)
            return holesStart;

        return -1;
    }

    /// <summary>
    /// The last index in [0, start] whose element is strictly equal to the value (lastIndexOf: a hole never matches), -1
    /// when there is none. The work is counted as in <see cref="IndexOfDenseElement(JsValue, long, long, bool)"/>.
    /// </summary>
    internal long LastIndexOfDenseElement(JsValue value, long start)
    {
        for (var chunkEnd = Math.Min(start + 1, DenseCapacity); chunkEnd > 0; chunkEnd -= DenseSearchChunkLength)
        {
            var count = (int)Math.Min(DenseSearchChunkLength, chunkEnd);
            var chunkStart = chunkEnd - count;
            JsEngine.CountCurrentWork(count);
            var index = LastIndexOfDenseElement(value, _elementStart + (int)chunkStart, count);
            if (index >= 0)
                return chunkStart + index;
        }

        return -1;
    }

    // The index in the slots [position, position + count) of the storage, -1 when no element matches
    private int IndexOfDenseElement(JsValue value, int position, int count, bool sameValueZero)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                {
                    var bits = unsafe(MemoryMarshal.Cast<double, long>(((double[])_elements!).AsSpan(position, count)));
                    if (!value.IsNumber)
                        return sameValueZero && value.IsUndefined ? bits.IndexOf(NumberHoleBits) : -1;

                    var number = value.NumberValue;
                    if (number == 0)
                        return bits.IndexOfAny(0L, NegativeZeroBits);

                    // Equal numbers that are not 0 or NaN have the same bits (a hole is a NaN)
                    if (!double.IsNaN(number))
                        return bits.IndexOf(BitConverter.DoubleToInt64Bits(number));

                    if (!sameValueZero)
                        return -1;

                    for (var i = 0; i < bits.Length; i++)
                    {
                        var element = bits[i];
                        if (double.IsNaN(BitConverter.Int64BitsToDouble(element)) && element != NumberHoleBits)
                            return i;
                    }

                    return -1;
                }

            case ElementKind.Reference:
                {
                    // The storage has no number
                    if (value.IsNumber)
                        return -1;

                    var cells = ((CellSlot[])_elements!).AsSpan(position, count);
                    var cell = value.Cell;
                    if (value.Kind is JsValueKind.String or JsValueKind.BigInt)
                    {
                        for (var i = 0; i < cells.Length; i++)
                        {
                            var element = cells[i].Cell;
                            if (!ReferenceEquals(element, HoleCell.Instance) && JsOperations.IsStrictlyEqual(new JsValue(element), value))
                                return i;
                        }

                        return -1;
                    }

                    if (sameValueZero && cell is null)
                    {
                        for (var i = 0; i < cells.Length; i++)
                        {
                            var element = cells[i].Cell;
                            if (element is null || ReferenceEquals(element, HoleCell.Instance))
                                return i;
                        }

                        return -1;
                    }

                    // The other values are equal when they are the same cell (a hole is never the searched value)
                    for (var i = 0; i < cells.Length; i++)
                    {
                        if (ReferenceEquals(cells[i].Cell, cell))
                            return i;
                    }

                    return -1;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!).AsSpan(position, count);
                    if (sameValueZero)
                    {
                        var isUndefined = value.IsUndefined;
                        for (var i = 0; i < values.Length; i++)
                        {
                            var element = values[i];
                            if (element.IsHole ? isUndefined : JsOperations.SameValueZero(element, value))
                                return i;
                        }
                    }
                    else
                    {
                        for (var i = 0; i < values.Length; i++)
                        {
                            var element = values[i];
                            if (!element.IsHole && JsOperations.IsStrictlyEqual(element, value))
                                return i;
                        }
                    }

                    return -1;
                }
        }

        return -1;
    }

    // The last index in the slots [position, position + count) of the storage of an element strictly equal to the value, -1 when there is none
    private int LastIndexOfDenseElement(JsValue value, int position, int count)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                {
                    if (!value.IsNumber)
                        return -1;

                    var bits = unsafe(MemoryMarshal.Cast<double, long>(((double[])_elements!).AsSpan(position, count)));
                    var number = value.NumberValue;
                    if (number == 0)
                        return bits.LastIndexOfAny(0L, NegativeZeroBits);

                    // NaN is not equal to itself, and a hole is a NaN
                    return double.IsNaN(number) ? -1 : bits.LastIndexOf(BitConverter.DoubleToInt64Bits(number));
                }

            case ElementKind.Reference:
                {
                    if (value.IsNumber)
                        return -1;

                    var cells = ((CellSlot[])_elements!).AsSpan(position, count);
                    var cell = value.Cell;
                    if (value.Kind is JsValueKind.String or JsValueKind.BigInt)
                    {
                        for (var i = cells.Length - 1; i >= 0; i--)
                        {
                            var element = cells[i].Cell;
                            if (!ReferenceEquals(element, HoleCell.Instance) && JsOperations.IsStrictlyEqual(new JsValue(element), value))
                                return i;
                        }

                        return -1;
                    }

                    for (var i = cells.Length - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(cells[i].Cell, cell))
                            return i;
                    }

                    return -1;
                }

            case ElementKind.Mixed:
                {
                    var values = ((JsValue[])_elements!).AsSpan(position, count);
                    for (var i = values.Length - 1; i >= 0; i--)
                    {
                        var element = values[i];
                        if (!element.IsHole && JsOperations.IsStrictlyEqual(element, value))
                            return i;
                    }

                    return -1;
                }
        }

        return -1;
    }

    /// <summary>Copies the first dense elements to <paramref name="destination"/>: they must not be holes (<see cref="IsDensePacked(long)"/>).</summary>
    internal void CopyPackedDenseElements(Span<JsValue> destination)
    {
        switch (_elementKind)
        {
            case ElementKind.Number:
                {
                    var numbers = ((double[])_elements!).AsSpan(_elementStart, destination.Length);
                    for (var i = 0; i < numbers.Length; i++)
                    {
                        destination[i] = new JsValue(numbers[i]);
                    }

                    break;
                }

            case ElementKind.Reference:
                {
                    var cells = ((CellSlot[])_elements!).AsSpan(_elementStart, destination.Length);
                    for (var i = 0; i < cells.Length; i++)
                    {
                        destination[i] = new JsValue(cells[i].Cell);
                    }

                    break;
                }

            case ElementKind.Mixed:
                ((JsValue[])_elements!).AsSpan(_elementStart, destination.Length).CopyTo(destination);
                break;
        }
    }

    /// <summary>Gets whether the elements [0, length) are all in the dense storage and none is a hole.</summary>
    internal bool IsDensePacked(long length)
    {
        if (length > DenseCapacity)
            return false;

        // The elements of an array are below its length
        if (this is JsArray array && length == array.Length)
            return _denseCount == length;

        for (var i = 0; i < length; i++)
        {
            if (IsDenseHole(i))
                return false;
        }

        return true;
    }

    /// <summary>Gets whether the elements [start, start + count) are all in the dense storage and none is a hole.</summary>
    internal bool IsDensePacked(long start, long count)
    {
        if (start == 0)
            return IsDensePacked(count);

        if (start < 0 || count < 0 || start + count > DenseCapacity)
            return false;

        // The elements of an array are below its length: no hole when there are as many elements as the length
        if (this is JsArray array && start + count <= array.Length && _denseCount == array.Length)
            return true;

        for (var i = (int)start; i < start + count; i++)
        {
            if (IsDenseHole(i))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Stores a copy of the elements [start, start + count) of another object (none is a hole, see <see cref="IsDensePacked(long, long)"/>)
    /// as the dense elements of an object that has none yet, in a storage of the same kind.
    /// </summary>
    internal void InitializeDenseElements(JsObject source, int start, int count)
    {
        if (count == 0)
            return;

        start += source._elementStart;
        switch (source._elementKind)
        {
            case ElementKind.Number:
                {
                    var numbers = AllocateStorage<double>(GetInitialStorageLength(count, elementSize: 8), elementSize: 8);
                    ((double[])source._elements!).AsSpan(start, count).CopyTo(numbers);
                    _elements = numbers;
                    break;
                }

            case ElementKind.Reference:
                {
                    var cells = AllocateStorage<CellSlot>(GetInitialStorageLength(count, elementSize: 8), elementSize: 8);
                    ((CellSlot[])source._elements!).AsSpan(start, count).CopyTo(cells);
                    _elements = cells;
                    break;
                }

            default:
                {
                    var mixed = AllocateStorage<JsValue>(GetInitialStorageLength(count, elementSize: 16), elementSize: 16);
                    ((JsValue[])source._elements!).AsSpan(start, count).CopyTo(mixed);
                    _elements = mixed;
                    break;
                }
        }

        _elementKind = source._elementKind;
        FillDenseHoles(count, StorageLength - count);
        _denseCount = count;
    }

    /// <summary>Reverses the first elements of the dense storage (the holes move as the elements do).</summary>
    internal void ReverseDenseElements(int length)
    {
        JsEngine.CountCurrentWork(length);
        switch (_elementKind)
        {
            case ElementKind.Number:
                ((double[])_elements!).AsSpan(_elementStart, length).Reverse();
                break;
            case ElementKind.Reference:
                ((CellSlot[])_elements!).AsSpan(_elementStart, length).Reverse();
                break;
            case ElementKind.Mixed:
                ((JsValue[])_elements!).AsSpan(_elementStart, length).Reverse();
                break;
        }
    }

    /// <summary>
    /// Moves the elements of an array whose elements are all in the dense storage for splice: the
    /// <paramref name="arrayDeleteCount"/> elements at <paramref name="arrayStart"/> are replaced with <paramref name="itemCount"/>
    /// slots that the caller overwrites (they are not holes), and the elements after them are moved accordingly (a hole
    /// moves as an element does). The elements before or after the deleted ones move, whichever are fewer: removing or
    /// inserting the first elements moves the start of the storage.
    /// </summary>
    internal void SpliceDenseElements(long arrayLength, long arrayStart, long arrayDeleteCount, int itemCount)
    {
        // The elements after the storage are holes: only the ones of the storage move
        var length = (int)Math.Min(arrayLength, DenseCapacity);
        if (arrayStart >= length)
            return;

        var start = (int)arrayStart;
        var deleteCount = (int)Math.Min(arrayDeleteCount, length - start);
        var deletedElements = _denseCount == length ? deleteCount : CountDenseElements(start, start + deleteCount);
        var tail = length - start - deleteCount;
        if (tail == 0)
        {
            // Nothing to move: the caller writes the items. The holes after the storage take the place of the other elements.
            _denseCount -= deletedElements;
            FillDenseHoles(start, deleteCount);
            return;
        }

        if (start > 0)
        {
            JsEngine.CountCurrentWork(Math.Min(start, tail));
        }

        var newLength = length - deleteCount + itemCount;
        if (itemCount < deleteCount)
        {
            var removed = deleteCount - itemCount;
            if (start < tail)
            {
                MoveDenseElements(0, removed, start);
                FillDenseHoles(0, removed);
                _elementStart += removed;
            }
            else
            {
                MoveDenseElements(start + deleteCount, start + itemCount, tail);
                FillDenseHoles(newLength, removed);
            }
        }
        else
        {
            var added = itemCount - deleteCount;
            if (start < tail)
            {
                if (_elementStart < added)
                {
                    // Free slots before the elements, for the next insertions at the front
                    var front = Math.Max(added, newLength / 2);
                    if ((long)front + Math.Max(DenseCapacity, newLength) > Array.MaxLength)
                    {
                        front = added;
                    }

                    ReallocateStorage(front, Math.Max(DenseCapacity, newLength));
                }

                _elementStart -= added;
                MoveDenseElements(added, 0, start);
            }
            else
            {
                if (newLength > DenseCapacity)
                {
                    EnsureDenseCapacity(newLength);
                }

                MoveDenseElements(start + deleteCount, start + itemCount, tail);
            }
        }

        // The slots of the items have values that the caller overwrites
        if (itemCount > 0)
        {
            FillDensePlaceholder(start, itemCount);
        }

        _denseCount += itemCount - deletedElements;
    }

    /// <summary>Makes room for <paramref name="capacity"/> elements (more than the current capacity).</summary>
    private void EnsureDenseCapacity(int capacity)
    {
        var storageLength = StorageLength;
        if (capacity <= storageLength && _elementStart >= storageLength / 4)
        {
            CompactStorage();
            return;
        }

        var newCapacity = (int)Math.Min(Math.Max(Math.Max((long)DenseCapacity * 2, capacity), 4), Array.MaxLength);
        ReallocateStorage(front: 0, newCapacity);
    }

    /// <summary>Moves a range of the dense storage (the ranges may overlap).</summary>
    private void MoveDenseElements(int source, int destination, int count)
    {
        source += _elementStart;
        destination += _elementStart;
        switch (_elementKind)
        {
            case ElementKind.Number:
                Array.Copy(((double[])_elements!), source, ((double[])_elements!), destination, count);
                break;
            case ElementKind.Reference:
                Array.Copy(((CellSlot[])_elements!), source, ((CellSlot[])_elements!), destination, count);
                break;
            case ElementKind.Mixed:
                Array.Copy(((JsValue[])_elements!), source, ((JsValue[])_elements!), destination, count);
                break;
        }
    }

    /// <summary>Sets a range of the dense storage to a placeholder that does not change the kind (the caller overwrites it).</summary>
    private void FillDensePlaceholder(int start, int count)
    {
        start += _elementStart;
        switch (_elementKind)
        {
            case ElementKind.Number:
                ((double[])_elements!).AsSpan(start, count).Clear();
                break;
            case ElementKind.Reference:
                ((CellSlot[])_elements!).AsSpan(start, count).Clear();
                break;
            case ElementKind.Mixed:
                ((JsValue[])_elements!).AsSpan(start, count).Fill(JsValue.Undefined);
                break;
        }
    }

    /// <summary>Stores an element in the dense storage, growing it when the index is close to the end; false when it is too sparse.</summary>
    private bool TrySetElement(uint index, JsValue value)
    {
        var currentLength = DenseCapacity;
        if (index < (uint)currentLength)
        {
            if (StoreDenseElement((int)index, value))
            {
                _denseCount++;
            }

            return true;
        }

        // The free slots before the elements (after shifts) go after them, when there are enough of them
        if (_elementStart > 0 && index < (uint)StorageLength && _elementStart >= StorageLength / 4)
        {
            CompactStorage();
            _denseCount++;
            StoreDenseElement((int)index, value);
            return true;
        }

        if (index >= (uint)Array.MaxLength / 2)
            return false;

        // Close to the end: grow, unless the last elements are nearly all holes. Further away (up to twice the current
        // length): grow only when the current storage is at least half full. So the writes at exponentially increasing
        // indices stay sparse: the reverse mappings of a flags enum compiled by TypeScript (E[1], E[2], E[4]...) would
        // otherwise double the storage at each write, up to a billion elements for E[1 << 29].
        if (index > (uint)currentLength + 1024)
        {
            if (index > (uint)currentLength * 2 || !IsMostlyFilled())
                return false;
        }
        else if (currentLength >= 1024 && IsEndMostlyHoles())
        {
            return false;
        }

        var newLength = (int)Math.Min(Math.Max(Math.Max((long)currentLength * 2, (long)index + 1), 4), Array.MaxLength);
        if (this is JsArray { Length: var arrayLength } && index < arrayLength && currentLength >= 1024 && newLength < arrayLength)
        {
            // Filling an array whose length is known (new Array(n), the result of map...): it grows faster, up to its length
            newLength = (int)Math.Min(Math.Min(arrayLength, (long)newLength * 4), Array.MaxLength);
        }
        else if (newLength is >= PooledStorageMinBytes / 16 and < PooledStorageMaxLength)
        {
            // The large storages have the sizes of the array pools
            newLength = (int)BitOperations.RoundUpToPowerOf2((uint)newLength);
        }

        if (_elementKind == ElementKind.None)
        {
            if (value.IsNumber)
            {
                _elements = AllocateStorage<double>(newLength, elementSize: 8);
                _elementKind = ElementKind.Number;
            }
            else
            {
                _elements = AllocateStorage<CellSlot>(newLength, elementSize: 8);
                _elementKind = ElementKind.Reference;
            }

            FillDenseHoles(0, StorageLength);
        }
        else if ((_elementKind == ElementKind.Number && !value.IsNumber) || (_elementKind == ElementKind.Reference && value.IsNumber))
        {
            ConvertToMixed(newLength);
        }
        else
        {
            ReallocateStorage(front: 0, newLength);
        }

        _denseCount++;
        StoreDenseElement((int)index, value);
        return true;
    }

    private bool IsMostlyFilled()
    {
        var capacity = DenseCapacity;
        return capacity > 0 && capacity - _denseCount <= capacity / 2;
    }

    // Whether more than 7/8 of the last 1024 elements of the storage are holes: a bounded check, as each write that stays
    // sparse checks it again
    private bool IsEndMostlyHoles()
    {
        var capacity = DenseCapacity;
        var start = Math.Max(capacity - 1024, 0);
        var minElements = (capacity - start) / 8;
        var elements = 0;
        for (var i = start; i < capacity; i++)
        {
            if (!IsDenseHole(i) && ++elements >= minElements)
                return false;
        }

        return true;
    }
}
