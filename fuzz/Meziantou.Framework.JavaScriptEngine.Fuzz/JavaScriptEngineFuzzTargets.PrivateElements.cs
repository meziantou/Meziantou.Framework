using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The table of the private elements of an object behaves as the list of the specification, whatever the number of elements:
/// the small tables are searched linearly, the other ones are hash tables. The operations of the input (additions, reads,
/// writes, accessors completed with a setter) give the same results on both.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // Each operation is 2 bytes: its kind, and the name of the element
    [FuzzTarget("javascript-private-elements", MaxLength = 2048)]
    [FuzzSeedSource(nameof(GetPrivateElementsSeeds))]
    internal static void PrivateElements(ReadOnlySpan<byte> data)
    {
        var table = new PrivateElementTable();
        var names = new PrivateName?[256];
        var model = new List<(PrivateName Name, PrivateElementKind Kind, JsValue Value, JsValue Setter)>();
        var nextValue = 0;
        while (!data.IsEmpty)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var id = FuzzReader.ReadByte(ref data);
            var name = names[id] ??= new PrivateName(id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var value = JsValue.FromNumber(nextValue++);
            var expected = model.FindIndex(element => ReferenceEquals(element.Name, name));
            FuzzAssert.Equal(expected, table.Find(name), "Find");
            switch (operation % 6)
            {
                case 0 when expected < 0:
                    table.AddField(name, value);
                    model.Add((name, PrivateElementKind.Field, value, default));
                    break;

                case 1 when expected < 0:
                    table.AddMethod(name, value);
                    model.Add((name, PrivateElementKind.Method, value, default));
                    break;

                case 2 when expected < 0:
                    table.AddAccessor(name, value, default);
                    model.Add((name, PrivateElementKind.Accessor, value, default));
                    break;

                case 3 when expected >= 0 && model[expected].Kind == PrivateElementKind.Accessor:
                    var setter = JsValue.FromString("setter" + id);
                    table.UpdateAccessor(expected, default, setter);
                    model[expected] = model[expected] with { Setter = setter };
                    break;

                case 4:
                    var isField = expected >= 0 && model[expected].Kind == PrivateElementKind.Field;
                    FuzzAssert.Equal(isField, table.TrySetField(name, value), "TrySetField");
                    if (isField)
                    {
                        model[expected] = model[expected] with { Value = value };
                    }

                    break;

                case 5:
                    // The copy of the elements in the table of an instance
                    var copy = new PrivateElementTable();
                    for (var i = 0; i < table.Count; i++)
                    {
                        copy.AddCopy(table, i);
                    }

                    table = copy;
                    break;
            }

            var hasValue = expected >= 0 && model[expected].Kind != PrivateElementKind.Accessor;
            if (expected >= 0)
            {
                FuzzAssert.Equal(hasValue, table.TryGetValue(name, out var actual), "TryGetValue");
                FuzzAssert.Equal(model[expected].Value, actual, "The value");
            }
        }

        FuzzAssert.Equal(model.Count, table.Count, "Count");
        for (var i = 0; i < model.Count; i++)
        {
            var element = model[i];
            FuzzAssert.Equal(i, table.Find(element.Name), "Find");
            FuzzAssert.True(ReferenceEquals(element.Name, table.GetName(i)), "GetName");
            FuzzAssert.Equal(element.Kind, table.GetKind(i), "GetKind");
            FuzzAssert.Equal(element.Value, table.GetValue(i), "GetValue");
            FuzzAssert.True(ReferenceEquals(element.Setter.Cell, table.GetSetter(i).Cell), "GetSetter");
        }

        FuzzAssert.Equal(-1, table.Find(new PrivateName("missing")), "Find");
    }

    // The sizes around the ones where the table grows and becomes a hash table
    private static IEnumerable<(string Name, byte[] Data)> GetPrivateElementsSeeds()
    {
        foreach (var count in (int[])[1, 2, 4, 5, 15, 16, 17, 32, 33, 64, 65, 256])
        {
            yield return ($"private-elements-fields-{count.ToString(System.Globalization.CultureInfo.InvariantCulture)}", [.. Create(_ => 0), .. Create(_ => 4)]);
            yield return ($"private-elements-mixed-{count.ToString(System.Globalization.CultureInfo.InvariantCulture)}", [.. Create(i => i % 3), .. Create(i => 3 + (i % 2)), 5, 0]);

            IEnumerable<byte> Create(Func<int, int> operation) => Enumerable.Range(0, count).SelectMany(i => new[] { (byte)operation(i), (byte)i });
        }
    }
}
