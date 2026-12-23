using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The table of a <c>Map</c> or a <c>Set</c> behaves as the list of the specification: a removed entry leaves an empty
/// element in the list, which is never compacted, and an iterator is an index in this list. The operations of the input
/// (additions, removals, clears, iterators that start and move at any time) give the same results on both.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int KeyedCollectionsMaxCursors = 8;

    // The first byte chooses between a Map and a Set; then each operation is 2 bytes: its kind, and its key or its count
    [FuzzTarget("javascript-keyed-collections", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetKeyedCollectionsSeeds))]
    internal static void KeyedCollections(ReadOnlySpan<byte> data)
    {
        var hasValues = (FuzzReader.ReadByte(ref data) & 1) != 0;
        var table = new OrderedHashTable(hasValues);
        var model = new List<(JsValue Key, JsValue Value)?>();
        var cursors = new OrderedHashTable.Cursor[KeyedCollectionsMaxCursors];
        var modelCursors = new int?[KeyedCollectionsMaxCursors];
        var nextKey = 1000;
        var value = 0;
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var operand = FuzzReader.ReadByte(ref data);
            var cursorIndex = operand % KeyedCollectionsMaxCursors;
            switch (operation % 8)
            {
                case 0:
                case 1:
                    Set(GetKeyedCollectionsKey(operand));
                    break;

                case 2:
                    Remove(GetKeyedCollectionsKey(operand));
                    break;

                case 3:
                    for (var i = 0; i < operand % 64; i++)
                    {
                        Set(nextKey++);
                    }

                    break;

                case 4:
                    // Removes every nth entry
                    var step = (operand % 8) + 1;
                    var keys = model.Where(entry => entry is not null).Select(entry => entry!.Value.Key).ToArray();
                    for (var i = operand / 64; i < keys.Length; i += step)
                    {
                        Remove(keys[i]);
                    }

                    break;

                case 5 when operand < 64:
                    table.Clear();
                    for (var i = 0; i < model.Count; i++)
                    {
                        model[i] = null;
                    }

                    break;

                case 5:
                    CheckEntries(table.Clone());
                    break;

                case 6:
                    cursors[cursorIndex] = table.GetCursor();
                    modelCursors[cursorIndex] = 0;
                    break;

                default:
                    for (var i = 0; i <= operand / KeyedCollectionsMaxCursors; i++)
                    {
                        MoveNext(cursorIndex);
                    }

                    break;
            }

            FuzzAssert.Equal(model.Count(entry => entry is not null), table.Count, "The table does not have the number of entries of the list");
        }

        CheckEntries(table);
        for (var i = 0; i < KeyedCollectionsMaxCursors; i++)
        {
            while (MoveNext(i))
            {
            }
        }

        void Set(JsValue key)
        {
            var newValue = hasValues ? new JsValue(value++) : key;
            var index = Find(key);
            if (hasValues)
            {
                table.Set(key, newValue);
            }
            else
            {
                FuzzAssert.Equal(index < 0, table.Add(key), "Add does not return whether the key is new");
            }

            if (index >= 0)
            {
                model[index] = (model[index]!.Value.Key, hasValues ? newValue : model[index]!.Value.Key);
            }
            else
            {
                key = OrderedHashTable.CanonicalizeKey(key);
                model.Add((key, hasValues ? newValue : key));
            }

            FuzzAssert.True(table.ContainsKey(key), "The table does not contain the key that was set");
        }

        void Remove(JsValue key)
        {
            var index = Find(key);
            FuzzAssert.Equal(index >= 0, table.Remove(key), "Remove does not return whether the key was in the list");
            FuzzAssert.False(table.ContainsKey(key), "The table contains a removed key");
            if (index >= 0)
            {
                model[index] = null;
            }
        }

        int Find(JsValue key) => model.FindIndex(entry => entry is not null && JsOperations.SameValueZero(entry.Value.Key, key));

        bool MoveNext(int cursorIndex)
        {
            (JsValue Key, JsValue Value)? expected = null;
            if (modelCursors[cursorIndex] is { } index)
            {
                while (index < model.Count && expected is null)
                {
                    expected = model[index++];
                }

                modelCursors[cursorIndex] = index;
            }

            var moved = cursors[cursorIndex].MoveNext(out var key, out var entryValue);
            FuzzAssert.Equal(expected is not null, moved, $"The iterator {cursorIndex} does not end where the list ends");
            if (expected is not null)
            {
                FuzzAssert.Equal(expected.Value.Key, key, $"The iterator {cursorIndex} is not on the entry of the list");
                FuzzAssert.Equal(expected.Value.Value, entryValue, $"The iterator {cursorIndex} does not have the value of the entry");
            }

            return moved;
        }

        void CheckEntries(OrderedHashTable actual)
        {
            var cursor = actual.GetCursor();
            foreach (var entry in model)
            {
                if (entry is not { } expected)
                    continue;

                FuzzAssert.True(cursor.MoveNext(out var key, out var entryValue), "The table has fewer entries than the list");
                FuzzAssert.Equal(expected.Key, key, "The table does not have the keys of the list, in order");
                FuzzAssert.Equal(expected.Value, entryValue, "The table does not have the values of the list");
                FuzzAssert.True(actual.ContainsKey(key), "The table does not find one of its keys");
                if (hasValues)
                {
                    FuzzAssert.True(actual.TryGetValue(key, out var found) && found == expected.Value, "The table does not find the value of one of its keys");
                }
            }

            FuzzAssert.False(cursor.MoveNext(out _, out _), "The table has more entries than the list");
        }
    }

    /// <summary>Gets the key of an operand: the numbers whose equality is special, strings, BigInts, and integers.</summary>
    private static JsValue GetKeyedCollectionsKey(byte operand) => operand switch
    {
        0 => new JsValue(-0d),
        1 => new JsValue(0d),
        2 => new JsValue(double.NaN),
        3 => new JsValue(BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000001))),
        4 => JsValue.Undefined,
        5 => JsValue.FromString(""),
        >= 200 => JsValue.FromString("key" + operand),
        >= 150 => JsValue.FromBigInt(new System.Numerics.BigInteger(operand) << (operand % 100)),
        _ => new JsValue(operand),
    };

    private static IEnumerable<(string Name, byte[] Data)> GetKeyedCollectionsSeeds()
    {
        for (byte kind = 0; kind < 2; kind++)
        {
            var name = kind == 0 ? "set-" : "map-";

            // Deletes and adds again the entry of an iterator, and the next ones
            yield return (name + "mutations", [kind, 0, 11, 0, 12, 0, 13, 0, 14, 6, 0, 7, 0, 2, 12, 0, 15, 7, 0, 2, 11, 0, 11, 7, 24]);
            yield return (name + "special-keys", [kind, 0, 0, 0, 1, 0, 2, 0, 3, 0, 4, 0, 5, 0, 160, 0, 210, 2, 1, 2, 3, 0, 0]);

            // Several iterators cross compactions and clears
            yield return (name + "compactions", [kind, 3, 63, 6, 0, 6, 1, 7, 9, 4, 1, 4, 2, 3, 60, 7, 0, 7, 25, 4, 65, 3, 63, 4, 7, 6, 2, 7, 90, 4, 0, 3, 20]);
            yield return (name + "clear", [kind, 3, 20, 6, 0, 7, 40, 5, 0, 3, 5, 7, 0, 6, 1, 5, 0, 5, 1, 0, 9, 5, 100, 7, 8]);
            yield return (name + "queue", [kind, 3, 40, .. Enumerable.Repeat<byte[]>([6, 3, 3, 1, 4, 63, 7, 3], 20).SelectMany(bytes => bytes)]);
        }
    }
}
