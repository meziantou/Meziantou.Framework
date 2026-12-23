using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The entries of the weak collections are stored on their keys: whatever the order of the operations on several
/// collections with the same keys (objects, symbols, well-known symbols), each collection behaves as a dictionary of its
/// own, also when other collections were dropped and collected.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int WeakCollectionsCount = 24;

    // Each operation is 2 bytes: its kind and its collection, then its key
    [FuzzTarget("javascript-weak-collections", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetWeakCollectionsSeeds))]
    internal static void WeakCollections(ReadOnlySpan<byte> data)
    {
        JsCell[] keys = [new JsObject(prototype: null), new JsObject(prototype: null), JsSymbol.Create("a"), JsSymbol.Create("b"), JsSymbol.Iterator, JsSymbol.Match];
        var maps = new JsWeakMap[WeakCollectionsCount];
        var sets = new JsWeakSet[WeakCollectionsCount];
        var expectedMaps = new Dictionary<JsCell, int>[WeakCollectionsCount];
        var expectedSets = new HashSet<JsCell>[WeakCollectionsCount];
        for (var i = 0; i < WeakCollectionsCount; i++)
        {
            Reset(i);
        }

        var value = 0;
        var collections = 0;
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var operand = FuzzReader.ReadByte(ref data);
            var index = operation / 8 % WeakCollectionsCount;
            var keyIndex = operand % keys.Length;
            var key = keys[keyIndex];
            switch (operation % 8)
            {
                case 0:
                case 1:
                    maps[index].SetValue(key, ++value);
                    expectedMaps[index][key] = value;
                    break;

                case 2:
                    FuzzAssert.Equal(expectedMaps[index].Remove(key), maps[index].Remove(key), $"WeakMap {index}: delete({keyIndex})");
                    break;

                case 3:
                    sets[index].Add(key);
                    expectedSets[index].Add(key);
                    break;

                case 4:
                    FuzzAssert.Equal(expectedSets[index].Remove(key), sets[index].Remove(key), $"WeakSet {index}: delete({keyIndex})");
                    break;

                case 5:
                    // The key is in every collection
                    for (var i = 0; i < WeakCollectionsCount; i++)
                    {
                        maps[i].SetValue(key, ++value);
                        expectedMaps[i][key] = value;
                    }

                    break;

                case 6:
                    Reset(index);
                    break;

                case 7 when operand > 250 && collections++ < 2:
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    break;
            }

            Check(index);
        }

        for (var i = 0; i < WeakCollectionsCount; i++)
        {
            Check(i);
        }

        void Reset(int index)
        {
            maps[index] = new JsWeakMap(null!);
            sets[index] = new JsWeakSet(null!);
            expectedMaps[index] = [];
            expectedSets[index] = [];
        }

        void Check(int index)
        {
            for (var i = 0; i < keys.Length; i++)
            {
                var found = maps[index].TryGetValue(keys[i], out var actual);
                FuzzAssert.Equal(expectedMaps[index].TryGetValue(keys[i], out var expected), found, $"WeakMap {index}: has({i})");
                FuzzAssert.True(!found || actual.AsNumber() == expected, $"WeakMap {index}: get({i})");
                FuzzAssert.Equal(expectedSets[index].Contains(keys[i]), sets[index].Contains(keys[i]), $"WeakSet {index}: has({i})");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWeakCollectionsSeeds()
    {
        yield return ("set-delete", [0, 0, 8, 0, 0, 2, 2, 0, 8, 1, 10, 0, 3, 0, 11, 2, 4, 0, 0, 4, 2, 4, 3, 5, 4, 5]);
        yield return ("many-collections", [5, 0, 5, 2, 5, 4, 2, 0, 10, 0, 18, 2, 6, 0, 14, 0, 0, 0, 5, 0, 7, 255, 5, 0, 5, 2]);
        yield return ("dead-collections", [.. Enumerable.Range(0, 60).SelectMany(i => new byte[] { 0, 0, 0, 2, 6, 0, 7, (byte)(i == 30 ? 255 : 0) })]);
    }
}
