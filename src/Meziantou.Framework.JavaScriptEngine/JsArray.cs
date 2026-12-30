namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>An Array exotic object (https://tc39.es/ecma262/#sec-array-exotic-objects): <c>length</c> follows the indices.</summary>
public sealed class JsArray : JsObject
{
    private uint _length;
    private bool _lengthWritable = true;

    internal JsArray(JsObject? prototype, uint length = 0)
        : base(prototype, ObjectClass.Array)
    {
        _length = length;
        Flags |= ObjectFlags.Exotic;
    }

    /// <summary>Gets the value of the <c>length</c> property.</summary>
    public uint Length => _length;

    /// <summary>
    /// Gets or sets an element of the array, as <c>array[index]</c> does: the getter is [[Get]] (a hole, or an index beyond
    /// the length, reads the prototype chain: usually undefined) and the setter is [[Set]] in strict mode (it can extend the
    /// array). Both run the accessors and the proxies they meet, so they are used in a scope of the engine
    /// (<see cref="JsEngine.Enter"/>).
    /// </summary>
    /// <param name="index">The index: from 0 to 4,294,967,294 (2³² - 2), the largest array index.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not an array index.</exception>
    /// <exception cref="JsException">The element cannot be assigned (a TypeError: e.g. a frozen array), or an accessor threw an exception.</exception>
    /// <exception cref="InvalidOperationException">No engine is entered on the thread, or the array or the value belongs to another engine.</exception>
    public JsValue this[uint index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfEqual(index, uint.MaxValue);
            CheckHostAccess();
            return Get(new PropertyKey(index), new JsValue(this));
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfEqual(index, uint.MaxValue);
            CheckHostAccess(value);
            if (!Set(new PropertyKey(index), value, new JsValue(this)))
                ThrowHelper.ThrowTypeError("Cannot assign to element " + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of the array");
        }
    }

    /// <summary>
    /// Copies the elements of the array (CreateListFromArrayLike): the length is read once, then each element is read as
    /// the indexer does. The holes are read from the prototype chain (usually undefined), and the accessors run, so a
    /// change of the array during the copy (e.g. by a getter) is visible to the next elements, but not to the length.
    /// </summary>
    /// <exception cref="InvalidOperationException">No engine is entered on the thread, the array belongs to another engine, or its length is larger than <see cref="Array.MaxLength"/>.</exception>
    public JsValue[] ToArray()
    {
        CheckHostAccess();
        var length = _length;
        if (length == 0)
            return [];

        if (length > Array.MaxLength)
            throw new InvalidOperationException("The array is too long to be copied to a .NET array");

        var result = new JsValue[length];
        var receiver = new JsValue(this);
        for (var i = 0u; i < length; i++)
        {
            result[i] = Get(new PropertyKey(i), receiver);
        }

        return result;
    }

    internal bool IsLengthWritable => _lengthWritable;

    private static readonly PropertyKey LengthKey = new("length");

    /// <summary>Creates an array whose elements are the values (CreateArrayFromList).</summary>
    internal static JsArray Create(JsRealm realm, ReadOnlySpan<JsValue> values)
    {
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        array.InitializeDenseElements(values);
        array._length = (uint)values.Length;
        return array;
    }

    /// <summary>Creates an array whose elements are the strings of one UTF-16 code unit of a text.</summary>
    internal static JsArray CreateFromCharacters(JsRealm realm, ReadOnlySpan<char> characters)
    {
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        array.InitializeDenseCharacters(characters);
        array._length = (uint)characters.Length;
        return array;
    }

    /// <summary>
    /// CreateDataProperty(A, index, value) when the array is extensible and all its indices are in the dense elements
    /// (they are writable, enumerable and configurable): false when the general algorithm must be used.
    /// </summary>
    internal bool TryCreateDenseElement(long index, JsValue value)
    {
        if ((ulong)index >= uint.MaxValue || !IsExtensibleSlot || !HasOnlyDenseElements || (index >= _length && !_lengthWritable))
            return false;

        SetOwnSlot(new PropertyKey((uint)index), value, PropertyFlags.Default);
        if (index >= _length)
        {
            _length = (uint)index + 1;
        }

        return true;
    }

    /// <summary>
    /// Sets the elements [start, end) that are in the dense storage, whose kind must be the one of the value, as an
    /// assignment of each of them does (end is at most the length of the array): returns the number of elements set, or 0
    /// when the general algorithm must be used for the first one.
    /// </summary>
    internal int FillDenseElements(long start, long end, JsValue value)
    {
        end = Math.Min(end, Math.Min(_length, (uint)DenseCapacity));
        if (start >= end || !IsExtensibleSlot || !HasOnlyDenseElements || !ArrayOperations.PrototypesHaveNoElements(this))
            return 0;

        return TryFillDenseSlots((int)start, (int)(end - start), value) ? (int)(end - start) : 0;
    }

    /// <summary>Appends a value at the end of the array, as CreateDataProperty(A, length, value) does on a fresh array.</summary>
    internal void Push(JsValue value)
    {
        SetOwnSlot(new PropertyKey(_length), value, PropertyFlags.Default);
        _length++;
    }

    /// <summary>
    /// Removes and returns the last element: false when the general algorithm must be used (a hole, an element that is not in
    /// the dense elements, a length that is not writable).
    /// </summary>
    internal bool TryPop(out JsValue value)
    {
        if (_length == 0 || !_lengthWritable || !HasOnlyDenseElements || !TryGetDenseElement(_length - 1, out value))
        {
            value = default;
            return false;
        }

        // As ArrayOperations.GetElement and DeleteElement
        JsEngine.CountCurrentWork(2);
        TruncateElements(_length - 1, _length);
        _length--;
        return true;
    }

    /// <summary>
    /// Appends the elements [0, count) of an array, which are all own data properties (no hole, see
    /// <see cref="JsObject.IsDensePacked(long)"/>), as <see cref="Push"/> does for each of them.
    /// </summary>
    internal void PushDenseElements(JsArray source, int count)
    {
        JsEngine.CountCurrentWork(count);
        if (_length == 0 && !HasAnyDenseElement() && HasOnlyDenseElements)
        {
            // A fresh array: a copy of the storage of the source
            InitializeDenseElements(source, 0, count);
            _length = (uint)count;
            return;
        }

        for (var i = 0u; i < (uint)count; i++)
        {
            source.TryGetDenseElement(i, out var value);
            Push(value);
        }
    }

    internal override bool GetOwnProperty(in PropertyKey key, out PropertyDescriptor descriptor)
    {
        if (key == LengthKey)
        {
            descriptor = PropertyDescriptor.Data(_length, _lengthWritable ? PropertyFlags.Writable : PropertyFlags.None);
            return true;
        }

        return OrdinaryGetOwnProperty(key, out descriptor);
    }

    internal override JsValue Get(in PropertyKey key, JsValue receiver)
    {
        if (key.IsArrayIndex && TryGetDenseElement(key.ArrayIndex, out var element))
            return element;

        if (key == LengthKey)
            return _length;

        return OrdinaryGet(key, receiver);
    }

    internal override bool Set(in PropertyKey key, JsValue value, JsValue receiver)
    {
        if (key.IsArrayIndex && receiver.Cell == this)
        {
            // Fast path: an existing element of the dense storage
            var index = key.ArrayIndex;
            if (TryReplaceDenseElement(index, value))
                return true;

            // A hole or a new element (a[a.length] = x, fill): when no prototype has an element (no setter, no read-only
            // element), [[Set]] creates an ordinary data property
            if (ArrayOperations.PrototypesHaveNoElements(this) && TryCreateDenseElement(index, value))
                return true;
        }

        // Fast path: an array length (length is an own data property)
        if (_lengthWritable && value.IsNumber && receiver.Cell == this && key == LengthKey && (uint)value.NumberValue is var length && length == value.NumberValue)
            return SetWritableLength(length);

        return OrdinarySet(key, value, receiver);
    }

    internal override bool DefineOwnProperty(in PropertyKey key, in PropertyDescriptor descriptor)
    {
        if (key == LengthKey)
            return ArraySetLength(descriptor);

        if (key.IsArrayIndex)
        {
            var index = key.ArrayIndex;
            if (index >= _length && !_lengthWritable)
                return false;

            if (!OrdinaryDefineOwnProperty(key, descriptor))
                return false;

            if (index >= _length)
            {
                _length = index + 1;
            }

            return true;
        }

        return OrdinaryDefineOwnProperty(key, descriptor);
    }

    internal override bool Delete(in PropertyKey key)
    {
        if (key == LengthKey)
            return false;

        return OrdinaryDelete(key);
    }

    internal override List<PropertyKey> OwnPropertyKeys()
    {
        var keys = OrdinaryOwnPropertyKeys(extraCapacity: 1);
        var position = 0;
        while (position < keys.Count && keys[position].IsArrayIndex)
        {
            position++;
        }

        keys.Insert(position, LengthKey);
        return keys;
    }

    /// <summary>ArraySetLength(A, Desc) (https://tc39.es/ecma262/#sec-arraysetlength).</summary>
    private bool ArraySetLength(in PropertyDescriptor descriptor)
    {
        if (!descriptor.HasValue)
            return ValidateAndApplyLength(descriptor, _length);

        var newLength = JsOperations.ToUint32(descriptor.Value);
        var numberLength = JsOperations.ToNumber(descriptor.Value);
        if (newLength != numberLength)
        {
            ThrowHelper.ThrowRangeError("Invalid array length");
        }

        // The conversions may have changed the array (e.g. valueOf)
        if (newLength >= _length)
            return ValidateAndApplyLength(descriptor, newLength);

        if (!_lengthWritable)
            return false;

        var newWritable = !descriptor.HasWritable || descriptor.Writable;
        if (!ValidateLengthDescriptor(descriptor))
            return false;

        var isSet = SetWritableLength(newLength);
        if (!newWritable)
        {
            _lengthWritable = false;
        }

        return isSet;
    }

    /// <summary>Sets the length, which is writable; false when an element after it cannot be deleted.</summary>
    private bool SetWritableLength(uint newLength)
    {
        if (newLength >= _length)
        {
            _length = newLength;
            return true;
        }

        // Delete the elements from the end; stop at a non-configurable element (the dense elements are all configurable).
        // Only the deleted elements are visited: pop decreases the length of an array by 1.
        var notDeleted = DeleteTableIndicesFrom(newLength);
        if (notDeleted >= 0)
        {
            newLength = (uint)notDeleted + 1;
        }

        TruncateElements(newLength, _length);
        _length = newLength;
        return notDeleted < 0;
    }

    private bool ValidateLengthDescriptor(in PropertyDescriptor descriptor)
    {
        if (descriptor.IsAccessorDescriptor)
            return false;

        if (descriptor.HasConfigurable && descriptor.Configurable)
            return false;

        if (descriptor.HasEnumerable && descriptor.Enumerable)
            return false;

        if (!_lengthWritable && descriptor.HasWritable && descriptor.Writable)
            return false;

        return true;
    }

    private bool ValidateAndApplyLength(in PropertyDescriptor descriptor, uint newLength)
    {
        if (!ValidateLengthDescriptor(descriptor))
            return false;

        if (!_lengthWritable && newLength != _length)
            return false;

        _length = newLength;
        if (descriptor.HasWritable && !descriptor.Writable)
        {
            _lengthWritable = false;
        }

        return true;
    }
}
