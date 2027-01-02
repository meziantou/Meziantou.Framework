---
title: Output format
description: How the serializer writes objects, collections, dictionaries, null values, strings, numbers, dates and other values.
---

## Values

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_Values;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new
{
    Missing = (string?)null,
    Empty = Array.Empty<int>(),
    Matrix = new[] { new[] { 1, 2 }, new[] { 3, 4 } },
    Scores = new Dictionary<string, int>(StringComparer.Ordinal) { ["Ada"] = 12, ["Alan"] = 9 },
    Day = DayOfWeek.Friday,
    Date = new DateTimeOffset(2024, 6, 15, 12, 30, 0, TimeSpan.FromHours(2)),
    Duration = TimeSpan.FromMinutes(90),
    Price = 12.5m,
    Id = new Guid("1c7a7a4e-0f43-4a3f-9d5b-6a7cb4b1f2d3"),
    Website = new Uri("https://www.meziantou.net/"),
};

Assert.Equal("""
    Missing: <null>
    Empty: []
    Matrix:
      - - 1
        - 2
      - - 3
        - 4
    Scores:
      Ada: 12
      Alan: 9
    Day: Friday
    Date: 2024-06-15T12:30:00+02:00
    Duration: 01:30:00
    Price: 12.5
    Id: 1c7a7a4e-0f43-4a3f-9d5b-6a7cb4b1f2d3
    Website: https://www.meziantou.net/
    """, HumanReadableSerializer.Serialize(value));
```
<!-- endref -->

| Value | Output |
| --- | --- |
| `null`, and a default `ImmutableArray<T>` or `ArraySegment<T>` | `<null>` |
| Object | One `Name: value` line per member, indented below its parent. An object without members is `{}` |
| Collection | One `- item` line per item. An empty collection is `[]` |
| Dictionary | One `key: value` line per entry when the keys are strings or scalar values; otherwise one `- Key:` / `Value:` item per entry |
| Multi-line string | Below its name, one line per line, indented |
| Number | Invariant culture: `12.5`, never `12,5` |
| `DateTime`, `DateTimeOffset` | ISO 8601 (`2024-06-15T12:30:00+02:00`), with the fractional seconds when there are any |
| Enum | Name of the value, or the names of the flags separated by `, `. An undefined value is written as a number |
| `byte[]` | Base64 |
| Vector (`Vector2`, `Vector<T>`, `Vector128<T>`...), `Quaternion`, `Complex` | The numbers between angle brackets: `<1; 2; 3>` |
| Matrix (`Matrix3x2`, `Matrix4x4`) | One item per row: `- <1; 0>` |
| `Encoding` | Web name: `utf-8` |
| `Type` | Full name of the type, followed by the name of its assembly |

Many other types have their own converter, among them `Guid`, `Uri`, `Version`, `TimeSpan`, `DateOnly`, `TimeOnly`, `IPAddress`, `CultureInfo`, `Regex`, `StringBuilder`, `BigInteger`, `Int128`, `Half`, `Complex`, and on .NET 11 `BFloat16`, `Decimal32`, `Decimal64`, `Decimal128` and `Complex<T>`, `BitArray`, `Memory<T>`, value tuples, multi-dimensional arrays, `IAsyncEnumerable<T>`, LINQ groupings, expression trees, reflection objects, F# options and discriminated unions, `JsonNode`, `JsonElement`, `XmlNode` and `XElement`.

A type that has a `TypeConverter` able to convert it to a string is written as that string, and a type that implements `IConvertible` is written with `ToString(CultureInfo.InvariantCulture)`. Other types are written as objects, with their public properties.

## Dictionaries and sets

The keys of a `Dictionary<TKey, TValue>` are written in enumeration order. The keys of the hash-based collections that have no meaningful order, `Hashtable`, `HybridDictionary`, `StringDictionary` and `ImmutableDictionary<TKey, TValue>`, are always sorted, so the output does not change from one process to the next. So are the items of an `ImmutableHashSet<T>`, by their text. The sorted collections, such as `ImmutableSortedDictionary<TKey, TValue>` and `ImmutableSortedSet<T>`, keep their own order. Set [DictionaryKeyOrder](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.DictionaryKeyOrder) to sort the keys of every dictionary; see [Members](04-Members.md#order-members-and-dictionary-keys).

A dictionary is written as a map, one `key: value` line per entry, when its keys are strings or scalar values: numbers, enums, `bool`, `char`, `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Uri`, `Version` and `IPAddress`. Each key is written the way the same value would be, so the converters you register apply to the keys too. This covers the types that implement `IDictionary<TKey, TValue>` or `IReadOnlyDictionary<TKey, TValue>`, wherever they are in the graph, and the non-generic dictionaries whose keys are all scalar values of the same type:

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/SerializerTests.cs;region=HumanReadableSerializer_ScalarKeyDictionary;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new
{
    Ports = new Dictionary<int, string> { [80] = "http", [443] = "https" },
    Schedule = new Dictionary<DayOfWeek, string> { [DayOfWeek.Monday] = "Office" },
    Owners = new Dictionary<Version, string> { [new Version(1, 0)] = "Ada" },
};

Assert.Equal("""
    Ports:
      80: http
      443: https
    Schedule:
      Monday: Office
    Owners:
      1.0: Ada
    """, HumanReadableSerializer.Serialize(value));
```
<!-- endref -->

The other dictionaries are written as a list of entries, each with a `Key` and a `Value`: those whose keys are objects, those whose keys have different types (`1` and `"1"` would look the same), and those with a key written on several lines, such as a string that contains a line break. The properties of a JSON object written with [FormatAsStandardObject](06-JsonXmlAndHtml.md) are always written as a map.

A `NameValueCollection` is always written as a map too. It can have a null key, written `<null>`: `HttpUtility.ParseQueryString("?abc")` creates one.

## Values that give the same text

The output does not contain the types of the values, and the strings are not quoted. Different values can therefore give the same text: the string `"1"` and the number `1`, the string `"<null>"` and `null`, or two objects of different types that have the same members. Set [QuoteAmbiguousStrings](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.QuoteAmbiguousStrings) to quote the strings that could be read as another value:

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_QuoteAmbiguousStrings;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new
{
    Missing = (string?)null,
    Text = "<null>",
    Number = 1,
    Digits = "1",
    Name = "Ada",
};

// By default, the strings are written without quotes
Assert.Equal("""
    Missing: <null>
    Text: <null>
    Number: 1
    Digits: 1
    Name: Ada
    """, HumanReadableSerializer.Serialize(value));

// Only the strings that could be read as another value are quoted
var options = new HumanReadableSerializerOptions { QuoteAmbiguousStrings = true };
Assert.Equal("""
    Missing: <null>
    Text: "<null>"
    Number: 1
    Digits: "1"
    Name: Ada
    """, HumanReadableSerializer.Serialize(value, options));
```
<!-- endref -->

- The quoted strings are those that look like `null`, a number, a boolean, an empty collection or object, a cycle, the members of an object (`Name: value`) or the items of a collection (`- value`), and those that start with a double quote. Their double quotes and backslashes are escaped by a backslash.
- The other strings, the names of the members and the keys of the dictionaries are not quoted. A string can still give the same text as a value such as a `Guid`, a date or an enum.
- The types are not written, with or without this option. When the type of an item matters, as in a list of a base type, add a property that identifies it, or write the type with a [converter](05-Converters.md).

## Exceptions

By default, an exception is written as any other object, with all its public properties, including its stack trace. [AddExceptionConverter](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptionsExtensions.AddExceptionConverter) writes only what does not depend on the machine: the type of the exception, its message, the properties of the derived type (such as `ParamName`), its `Data` when it is not empty, its inner exception, or the `InnerExceptions` of an `AggregateException`:

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/SerializerTests.cs;region=HumanReadableSerializer_ExceptionConverter;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new HumanReadableSerializerOptions();
options.AddExceptionConverter();

Exception exception;
try
{
    throw new InvalidOperationException("Something failed", new ArgumentException("bad arg", "name"));
}
catch (InvalidOperationException ex)
{
    exception = ex;
}

var output = HumanReadableSerializer.Serialize(exception, options);
Assert.Equal("""
    Type: System.InvalidOperationException
    Message: Something failed
    InnerException:
      Type: System.ArgumentException
      Message: bad arg (Parameter 'name')
      ParamName: name
    """, output);
```
<!-- endref -->

The stack trace is not written by default: its frames change with the build configuration, as the JIT inlines methods in Release builds, and with the runtime version. Call `AddExceptionConverter(includeStackTrace: true)` to write it. Each frame is then written as `at Namespace.Type.Method(parameters)`, without the path of the source file and the line number, so editing the file or building on another machine does not change the output. `TargetSite`, `Source`, `HResult` and `HelpLink` are not written. These rules follow the members of `Exception`, whatever the names they are written with. A `TargetInvocationException` is replaced by its inner exception, with or without this converter. Without an inner exception, it is written as any other exception.

## Invisible characters and line endings

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_TextOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new { Name = "Ada ", Notes = "line1\tend\nline2" };

var options = new HumanReadableSerializerOptions
{
    ShowInvisibleCharactersInValues = true,
};

Assert.Equal("""
    Name: Ada␠
    Notes:
      line1␉end␊
      line2
    """, HumanReadableSerializer.Serialize(value, options));

// Windows line endings
var windowsOptions = new HumanReadableSerializerOptions { NewLine = "\r\n" };
Assert.Equal("Name: Ada \r\nNotes:\r\n  line1\tend\r\n  line2", HumanReadableSerializer.Serialize(value, windowsOptions));
```
<!-- endref -->

- [ShowInvisibleCharactersInValues](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.ShowInvisibleCharactersInValues) writes the control characters as their Unicode control pictures (`␉` for a tab, `␊` for a line feed), and a space as `␠` at the start or the end of a line. The other invisible characters, such as a no-break space, a zero-width character, a soft hyphen, a bidirectional mark, a Hangul filler, a Unicode tag or an unpaired surrogate, are written as their code point, for instance `<U+00A0>`. The joiners, variation selectors and tags that are part of an emoji are kept. Use it when two snapshots differ only by whitespace.
- [NewLine](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.NewLine) is `"\n"` by default on every platform. Set it to `"\r\n"` for Windows line endings; line breaks inside values are rewritten too. Other values throw an `ArgumentException`.

## Depth and cycles

An object that refers to one of the objects containing it, such as an employee whose manager lists them in its reports, is a cycle. By default, it throws a [HumanReadableSerializerException](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerException) whose message gives the path of the value, the path of the object it refers to (`$` is the value passed to `Serialize`) and the type of that object. Set [CycleHandling](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.CycleHandling) to [WriteMarker](cref:Meziantou.Framework.HumanReadable.HumanReadableCycleHandling.WriteMarker) to write `<cycle: path>` instead:

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_CycleType;format=md-fenced-code-block;dedent=true -->
```csharp
private sealed class Employee
{
    public string? Name { get; set; }
    public Employee? Manager { get; set; }
    public List<Employee> Reports { get; } = [];
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_CycleUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var manager = new Employee { Name = "Grace" };
var employee = new Employee { Name = "Ada", Manager = manager };
manager.Reports.Add(employee);

// By default, a cycle throws an exception that gives its path
var exception = Assert.Throws<HumanReadableSerializerException>(() => HumanReadableSerializer.Serialize(manager));
Assert.Equal("Cycle detected: $.Reports[0].Manager refers to $ (Employee).", exception.Message);

// WriteMarker writes the path of the object instead
var options = new HumanReadableSerializerOptions { CycleHandling = HumanReadableCycleHandling.WriteMarker };
Assert.Equal("""
    Name: Grace
    Manager: <null>
    Reports:
      - Name: Ada
        Manager: <cycle: $>
        Reports: []
    """, HumanReadableSerializer.Serialize(manager, options));
```
<!-- endref -->

An instance referenced from several places that do not contain each other is not a cycle: it is written in full each time.

<!-- ref:../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/HumanReadableSerializerOptionsTests.cs;region=HumanReadableSerializer_SharedInstance;format=md-fenced-code-block;dedent=true -->
```csharp
var manager = new Employee { Name = "Grace" };
var team = new[]
{
    new Employee { Name = "Ada", Manager = manager },
    new Employee { Name = "Alan", Manager = manager },
};

// The same manager is written for each employee: it is shared, but does not contain the employees
Assert.Equal("""
    - Name: Ada
      Manager:
        Name: Grace
        Manager: <null>
        Reports: []
      Reports: []
    - Name: Alan
      Manager:
        Name: Grace
        Manager: <null>
        Reports: []
      Reports: []
    """, HumanReadableSerializer.Serialize(team));
```
<!-- endref -->

- A path is made of property names (`.Manager`, or `["my key"]` when the name is not an identifier, such as a dictionary key with a space) and item indexes (`[0]`). A double quote, a backslash, a line break or a control character of a name is escaped (`["a\"b"]`, `["a\nb"]`, `["a\u2028b"]`), so a path is always on one line. The entries of a dictionary written as a list of entries (see [Dictionaries and sets](#dictionaries-and-sets)) are items with a `Key` and a `Value`: `$[0].Value`.
- Strings and values written on one line are never part of a cycle. Structs are not tracked, but the objects they reference are: `$.Pair.Owner refers to $`.
- A converter takes part in the detection when it writes the nested values with `HumanReadableSerializer.Serialize` or calls a converter derived from [HumanReadableConverter\<T\>](cref:Meziantou.Framework.HumanReadable.HumanReadableConverter{T}). See [Converters](05-Converters.md#write-an-object-or-a-list).

[MaxDepth](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerOptions.MaxDepth) (64 by default) limits how deep objects and collections can be nested. A deeper value throws a [HumanReadableSerializerException](cref:Meziantou.Framework.HumanReadable.HumanReadableSerializerException) instead of running out of stack. It also stops a cycle that the detection cannot see, such as a converter that walks a graph without writing the nested values through the serializer.
