---
title: Supported types
description: The scalar types, collections and dictionaries the serializer handles, untyped values, and how objects are created.
---

## Built-in types

| Category | Types |
| --- | --- |
| Text | `string`, `char`, `Rune` |
| Boolean | `bool` |
| Integers | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `nint`, `nuint`, `Int128`, `UInt128`, `BigInteger` |
| Floating point | `float`, `double`, `decimal`, `Half`; on .NET 11, `BFloat16`, `Decimal32`, `Decimal64`, `Decimal128` |
| Date and time | `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` |
| Other scalars | `Guid`, `Uri`, `CultureInfo`, `Version`, enums |
| Collections | arrays, `List<>`, `HashSet<>`, `ImmutableArray<>`, `ImmutableList<>`, `ImmutableHashSet<>`, `FrozenSet<>`, `Queue<>`, `Stack<>`, `ConcurrentQueue<>`, `ConcurrentStack<>`, `ConcurrentBag<>`, `ArraySegment<>`, and the interfaces `IEnumerable<>`, `ICollection<>`, `IList<>`, `IReadOnlyCollection<>`, `IReadOnlyList<>`, `ISet<>`, `IReadOnlySet<>` |
| Dictionaries | `Dictionary<,>`, `OrderedDictionary<,>`, `FrozenDictionary<,>`, `IDictionary<,>`, `IReadOnlyDictionary<,>` |
| Pairs | `KeyValuePair<,>`, written as a mapping with a `Key` and a `Value` entry |
| Tuples | `ValueTuple<>`, such as `(int, string)`, written as a mapping with an `Item1`, `Item2`… entry for each element, whatever the names of the elements in C# |
| Complex numbers | `Complex`; on .NET 11, `Complex<T>` whose parts are a `float`, `double`, `Half`, `BFloat16`, `Decimal32`, `Decimal64` or `Decimal128`; written as a mapping with a `Real` and an `Imaginary` entry |
| Untyped | `object`, `object[]`, `List<object>`, `Dictionary<string, object>` |
| Documents | any node of the [document object model](../05-DocumentObjectModel.md) ([YamlMapping](cref:Meziantou.Framework.Yaml.Nodes.YamlMapping), [YamlSequence](cref:Meziantou.Framework.Yaml.Nodes.YamlSequence), [YamlValue](cref:Meziantou.Framework.Yaml.Nodes.YamlValue), …); a collection key, such as `[a, b]: c`, is written as an explicit key (`? key`) |
| Unions | [C# unions](09-Unions.md) |

Every value type of the table also works as `Nullable<T>`. Any other type is written as a mapping of its members, as described in [Objects](#objects).

A few details of the scalar types:

- Enums are written with the name of the member and read ignoring the case, or from their numeric value, which must be in the range of the underlying type. To change the name of a member, see [Enum values](04-MembersAndNames.md#enum-values).
- `double`, `float` and `Half` are always written so that they are read back as floating-point numbers: a whole number keeps a fraction (`3.0`), and the special values are `.inf`, `-.inf` and `.nan`. `decimal` keeps the exact text of its value.
- A complex number is a mapping, such as `{Real: 1.5, Imaginary: -2.0}`, whose entry names follow the [naming policy](04-MembersAndNames.md). Its parts are written like any value of their type, so they can be `.nan` or `.inf`. A missing entry is zero, and an unknown entry, such as the `Magnitude` and the `Phase` that earlier versions wrote for `Complex`, is skipped.
- `Uri` is written with its original string and read as a relative or absolute URI. `CultureInfo` is written with its name. The .NET runtime keeps each culture it creates until the process ends, and it creates one for many names that no culture has, such as `en-x-1`. When the YAML comes from someone else, declare the member as a `string` and accept the names that the application supports. `Version` and `BigInteger` are written with their text, and `Rune` as a one-character scalar.
- The numeric types read the hexadecimal, octal and binary integers, such as `0x10`, including `double`, `float` and `decimal`.
- All the integer types read the same forms: `Int128`, `UInt128` and `BigInteger` read the hexadecimal and octal integers, and follow the tags and the rules of the [schema](11-Schemas.md), like `int` does.
- The keys of a dictionary whose key type is `object` can have several types. Writing it throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException) when two keys are read back as the same one, such as `1` and `1L`.
- A string that would be read back as another type, such as `true` or `123`, is quoted: see [Quoting](05-OutputFormat.md#strings-that-look-like-other-values).

## Collections and dictionaries

Besides the types of the table, a type that implements a single `IDictionary<TKey, TValue>` and has a public parameterless constructor, such as `SortedDictionary<,>` or `ConcurrentDictionary<,>`, is handled as a dictionary. A type that implements a single `ICollection<T>` and has a public parameterless constructor is handled as a collection.

A custom read-only collection is handled too: a type that implements a single `IReadOnlyDictionary<TKey, TValue>` or `IDictionary<TKey, TValue>` is written as a mapping, and a type that implements a single `IEnumerable<T>` as a sequence. To be read back, it needs a public constructor whose only parameter receives the content: `IEnumerable<T>`, `IReadOnlyCollection<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IList<T>`, `List<T>` or `T[]` for a sequence, and `IReadOnlyDictionary<TKey, TValue>`, `IDictionary<TKey, TValue>`, `Dictionary<TKey, TValue>` or `IEnumerable<KeyValuePair<TKey, TValue>>` for a dictionary. Without such a constructor, reading it throws a `NotSupportedException`.

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlCollectionConverterTests.cs;region=YamlSerializer_CustomCollection;format=md-fenced-code-block;dedent=true -->
```csharp
// internal sealed class CustomList(IEnumerable<int> values) : IReadOnlyList<int>
var yaml = YamlSerializer.Serialize(new CustomList([1, 2]));
Assert.Equal("- 1\n- 2\n", yaml);

var list = YamlSerializer.Deserialize<CustomList>(yaml);
Assert.Equal([1, 2], list!);
```
<!-- endref -->

An enumerable type is still written as an [object](#objects) when its members can be read back: it has a member with a public setter or marked with [\[YamlInclude\]](cref:Meziantou.Framework.Yaml.Serialization.YamlIncludeAttribute), its constructor parameters match its properties, or it is [polymorphic](08-Polymorphism.md). Its elements are then not written. An enumerable type that is neither a collection nor such an object, such as one that only implements the non-generic `IEnumerable`, throws a `NotSupportedException`.

A stack is written from its top and read back in the same order.

A `byte[]` is written as a sequence of numbers. It is read from a sequence, or from the Base64 text of a scalar with the `!!binary` tag. The spaces and the line breaks of the text are ignored, and a text that is not valid Base64 throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException):

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlCollectionConverterTests.cs;region=YamlSerializer_Binary;format=md-fenced-code-block;dedent=true -->
```csharp
var bytes = YamlSerializer.Deserialize<byte[]>("!!binary AQID");

Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
```
<!-- endref -->

A dictionary key is written as a scalar, so its type must be `string`, `object`, an enum, or one of the scalar types of the table. Another key type throws a `NotSupportedException`, unless a [custom converter](07-CustomConverters.md) handles it: the converter then writes and reads the keys, and must write a scalar. A source-generated context does not support these key types. A custom converter registered for a supported key type converts the values of the dictionary, not its keys.

The other collections of .NET, such as `ArrayList`, `Hashtable` or `ReadOnlyCollection<>`, and the types that cannot be serialized, such as `Type`, delegates, `Range`, `Index` and `IAsyncEnumerable<>`, throw a `NotSupportedException` instead of being written as a mapping of their properties that could not be read back. A [custom converter](07-CustomConverters.md) can handle them. The source generator reports them at build time.

## F# types

The records, the tuples and the arrays of F# are handled like the ones of C#. The other types of F# have their own representation:

| Type | Representation |
| --- | --- |
| `list`, `Set` | a sequence |
| `Map` | a mapping |
| `option`, `voption` | null for `None`, or the value itself for `Some` |
| Discriminated union, case without field | the name of the case: `Red` |
| Discriminated union, case with one field | a mapping from the name of the case to the value: `Circle: 1.5` |
| Discriminated union, case with several fields | a mapping from the name of the case to its fields: `Rectangle: {width: 1.0, length: 2.0}` |

- `Some null` and an option of an option throw a `NotSupportedException`, because they would be read back as `None`.
- The fields of a union follow the [naming policy](04-MembersAndNames.md) and have the names `Item1`, `Item2`… when the case does not name them. The names of the cases are written as is. All the fields must be present in the YAML.
- A union whose cases are private throws a `NotSupportedException`: use a [custom converter](07-CustomConverters.md).
- A [source-generated context](../04-SourceGeneration.md) supports the collections and the options, but not the discriminated unions, which it reports at build time.

## Untyped values

Reading into `object` creates `null`, `bool`, `long` (or `ulong` for larger values, and `BigInteger` beyond the range of `ulong`, so that a large integer keeps its exact value), `double`, `string`, `List<object?>` for a sequence, and `Dictionary<object, object?>` for a mapping:

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializer_Untyped;format=md-fenced-code-block;dedent=true -->
```csharp
var value = YamlSerializer.Deserialize<object>("""
    name: api
    replicas: 3
    ports: [80, 443]
    """);

var root = Assert.IsType<Dictionary<object, object?>>(value);
Assert.Equal("api", root["name"]);
Assert.Equal(3L, root["replicas"]);
var ports = Assert.IsType<List<object?>>(root["ports"]);
Assert.Equal(443L, ports[1]);
```
<!-- endref -->

The keys of the dictionary are resolved like the values: `1` is a `long` and `'1'` is a `string`. A null key, or a key that is a sequence or a mapping, throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException). When the document has no fixed shape, the [document object model](../05-DocumentObjectModel.md) is often easier to use than untyped values.

## Objects

Any other type is written as a mapping of its public properties. The serializer creates the object with:

- a public parameterless constructor, then sets the properties, including `init` ones;
- or a constructor with parameters, such as the primary constructor of a record. Each parameter receives the value of the member of the same name.

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializer_Record;format=md-fenced-code-block;dedent=true -->
```csharp
internal sealed record Endpoint(string Url, int Timeout = 30);
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerApiTests.cs;region=YamlSerializer_RecordDeserialize;format=md-fenced-code-block;dedent=true -->
```csharp
var endpoint = YamlSerializer.Deserialize<Endpoint>("Url: https://example.com");
Assert.Equal(30, endpoint!.Timeout);

Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Endpoint>("Timeout: 10")); // Url is missing
```
<!-- endref -->

A parameter without a default value is required: a missing key throws a [YamlException](cref:Meziantou.Framework.Yaml.YamlException). Set [RespectRequiredConstructorParameters](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.RespectRequiredConstructorParameters) to `false` to accept it. A parameter that sets an [ignored member](04-MembersAndNames.md#ignore-members) is never read from the YAML: it gets its default value. When a type declares several public constructors, mark the one to use with [\[YamlConstructor\]](cref:Meziantou.Framework.Yaml.Serialization.YamlConstructorAttribute), which also selects a non-public constructor. A struct is created without calling a constructor, unless one has [\[YamlConstructor\]](cref:Meziantou.Framework.Yaml.Serialization.YamlConstructorAttribute).

Properties declared with the `required` keyword, and members marked with [\[YamlRequired\]](cref:Meziantou.Framework.Yaml.Serialization.YamlRequiredAttribute), must also be present in the YAML. The `required` keyword is not checked when the constructor has the `[SetsRequiredMembers]` attribute.

A null scalar, such as `~` or `null`, sets `null` on a member whose type accepts it. A non-nullable value type, such as `int`, rejects it with a [YamlException](cref:Meziantou.Framework.Yaml.YamlException) instead of using the default value. A reference type declared non-nullable, such as `string` in a nullable-enabled project, rejects it too, unless you set [RespectNullableAnnotations](cref:Meziantou.Framework.Yaml.YamlSerializerOptions.RespectNullableAnnotations) to `false`. The `[AllowNull]` and `[DisallowNull]` attributes change what a member accepts. A member whose type is a type parameter, such as `T Value`, accepts `null` unless the type parameter has the `notnull` or `class` constraint.

Members are written from the base type down to the type itself, and within a type the properties before the fields, in declaration order. To change the order, the names, or the members that are written, see [Members and names](04-MembersAndNames.md).
