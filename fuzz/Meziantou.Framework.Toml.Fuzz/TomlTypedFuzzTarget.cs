using System.Globalization;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Fuzz;

/// <summary>
/// Byte 0: the serializer context. Then a document read into a typed payload. The reflection-based serializer and the
/// source-generated context read the same values, or report the same error at the same position. A payload that is read
/// is written to TOML that reads back to the same values, and the generated context only accepts documents that
/// <see cref="TomlDocument"/> accepts.
/// </summary>
internal static class TomlTypedFuzzTarget
{
    public static readonly string[] Tokens =
    [
        "Name", "U8", "I8", "I16", "U16", "I32", "U32", "I64", "U64", "I128", "NativeInt", "Date", "Time", "Timestamp", "OffsetTimestamp", "Duration", "Moment",
        "Id", "Link", "Version", "Letter", "Color", "ColorName", "Level", "OptionalDate", "Optional", "Child", "Children", "Tags", "Counts", "Matrix", "Shape", "Shapes", "Node", "Nodes",
        "Tree", "Folders", "Generic", "Struct", "Value", "Items", "Map", "Single", "Settable", "Initial", "InitMap", "Aliases", "Point", "Owner", "Sku", "Quantity", "Label", "Radius", "Side", "Path", "Size", "X", "Y", "Age", "kind", "$type", "\"$type\"", "circle", "\"circle\"", "\"2\"", "\"file\"",
        "Red", "Green", "Blue", "\"Blue\"", "warn", "\"warn\"", "Info", "Warning", "Error", "\"Info, Error\"", "native_int", "offset_timestamp", "color_name", "optional_date",
        "255", "256", "-129", "65536", "4294967296", "-1", "9223372036854775807", "-9223372036854775808", "0x7FFF_FFFF", "01:02:03", "\"1.2.3.4\"", "\"https://example.com/\"",
        "\"6f9619ff-8b86-d011-b42d-00c04fc964ff\"", "\"x\"", "\"ab\"", "\"\"", "1979-05-27", "07:32:00", "07:32", "1979-05-27T07:32:00", "1979-05-27T07:32:00Z", "1979-05-27T00:32:00.999999-07:00",
        "=", " = ", "[", "]", "[[", "]]", "{", "}", ",", ".", "\"", "'", "\n", "#", "true", "false", "nan", "inf", "1.5",
    ];

    // The reflection-based options of each context: the same options, without the generated metadata
    private static readonly (TomlSerializerContext Context, TomlSerializerOptions Options)[] Contexts =
    [
        Create(TypedFuzzContext.Default),
        Create(TypedFuzzCaseInsensitiveContext.Default),
        Create(TypedFuzzSnakeCaseContext.Default),
        Create(TypedFuzzPopulateContext.Default),
    ];

    private static (TomlSerializerContext Context, TomlSerializerOptions Options) Create(TomlSerializerContext context) => (context, context.Options with { TypeInfoResolver = null });

    [FuzzTarget("toml-deserialize-typed")]
    [FuzzSeedSource(nameof(TomlFuzzTargets.GetTypedSeeds), MemberType = typeof(TomlFuzzTargets))]
    [FuzzDictionary(nameof(TomlFuzzTargets.Tokens), MemberType = typeof(TomlFuzzTargets))]
    [FuzzDictionary(nameof(Tokens))]
    public static void Run(byte contextIndex, string toml)
    {
        var (context, options) = FuzzReader.Pick(Contexts, contextIndex);

        var reflection = Read(() => TomlSerializer.Deserialize<TypedPayload>(toml, options));
        var generated = Read(() => TomlSerializer.Deserialize<TypedPayload>(toml, context));
        FuzzAssert.Equal(reflection.Error, generated.Error, "The reflection-based and the source-generated serializers disagree");
        CheckDocument(toml, context.Options, generated.Error);
        if (reflection.Error is not null)
            return;

        FuzzAssert.True(reflection.Value is not null && generated.Value is not null, "Deserialize returns null");
        var written = TomlSerializer.Serialize(reflection.Value, options);
        FuzzAssert.Equal(written, TomlSerializer.Serialize(generated.Value, context), "The reflection-based and the source-generated serializers read or write different values");

        var reloaded = ReadBack(written, () => TomlSerializer.Deserialize<TypedPayload>(written, options));
        FuzzAssert.Equal(written, TomlSerializer.Serialize(reloaded, options), "The written values do not read back to the same values");
        var reloadedGenerated = ReadBack(written, () => TomlSerializer.Deserialize<TypedPayload>(written, context));
        FuzzAssert.Equal(written, TomlSerializer.Serialize(reloadedGenerated, context), "The written values do not read back to the same values with the source-generated serializer");
    }

    private static (TypedPayload? Value, string? Error) Read(Func<TypedPayload?> read)
    {
        try
        {
            return (read(), null);
        }
        catch (TomlException ex)
        {
            return (null, FormatError(ex));
        }
    }

    private static TypedPayload ReadBack(string written, Func<TypedPayload?> read)
    {
        TypedPayload? value;
        try
        {
            value = read();
        }
        catch (TomlException ex)
        {
            throw new FuzzAssertionException($"The written TOML cannot be read back: {ex.Message}\n{FuzzAssert.Format(written)}", ex);
        }

        return value ?? throw new FuzzAssertionException("Deserialize returns null");
    }

    // The payload is a table: the serializer only accepts a document that is valid TOML
    private static void CheckDocument(string toml, TomlSerializerOptions options, string? error)
    {
        try
        {
            using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { DuplicateKeyHandling = options.DuplicateKeyHandling, MaxDepth = options.MaxDepth });
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(error is not null, $"The source-generated serializer accepts a document that TomlDocument rejects: {ex.Message}");
        }
    }

    private static string FormatError(TomlException exception)
        => exception.GetType().FullName + (exception.Span is { } span ? FormattableString.Invariant($" at {span.Start.Offset}{span.Start}..{span.End.Offset}{span.End}") : " without a location");

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "",
            """
            Name = "n"
            U8 = 255
            I8 = -128
            I16 = -32768
            U16 = 65535
            I32 = 2147483647
            U32 = 4294967295
            I64 = -9223372036854775808
            U64 = 9223372036854775807
            I128 = 9223372036854775807
            NativeInt = -1
            Date = 1979-05-27
            Time = 07:32:00.999999
            Timestamp = 1979-05-27T07:32:00
            OffsetTimestamp = 1979-05-27T00:32:00.999999-07:00
            Duration = 01:02:03.5
            Moment = 1979-05-27T07:32:00Z
            Id = "6f9619ff-8b86-d011-b42d-00c04fc964ff"
            Link = "https://example.com/a?b=c"
            Version = "1.2.3.4"
            Letter = "x"
            Color = 1
            ColorName = "Blue"
            Level = "warn"
            OptionalDate = 2024-02-29
            Optional = 3
            """,
            "U8 = 256\n",
            "I8 = 128\nI16 = 32768\nU16 = -1\n",
            "I32 = 2147483648\nU32 = -1\nU64 = -1\n",
            "NativeInt = 0x7FFF_FFFF_FFFF_FFFF\nI128 = -9223372036854775808\n",
            "I128 = 170141183460469231731687303715884105727\n",
            "U8 = 0xFF\nI32 = 0o777\nI64 = 0b1010\nU64 = 1_000\nI16 = +1\n",
            "U8 = 1.0\n",
            "I32 = \"1\"\n",
            "Time = 07:32\nDate = 1979-05-27T07:32:00Z\n",
            "OffsetTimestamp = 1979-05-27T07:32:00\n",
            "Timestamp = 1979-05-27T07:32:00+01:00\n",
            "Timestamp = 1979-05-27\nMoment = 07:32:00\n",
            "Moment = 1979-05-27\n",
            "Moment = 1979-05-27 07:32:00.5\n",
            "OffsetTimestamp = 1979-05-27T07:32:00.5+14:00\nTimestamp = 0001-01-01T00:00:00\n",
            "Date = 07:32:00\n",
            "Time = 1979-05-27T07:32:00Z\n",
            "Duration = \"nope\"\n",
            "Duration = 23:59:59.9999999\n",
            "Duration = \"01:02:03\"\n",
            "Duration = 1979-05-27\n",
            "Id = \"nope\"\n",
            "Link = \"not a uri\"\n",
            "Link = \"/relative/path\"\n",
            "Version = \"1\"\n",
            "Version = \"1.2\"\n",
            "Letter = \"ab\"\n",
            "Letter = \"\"\n",
            "Letter = \"\\uD83D\\uDE00\"\n",
            "Color = \"Green\"\nColorName = 2\n",
            "Color = 42\n",
            "ColorName = \"Purple\"\n",
            "ColorName = \"green\"\n",
            "Level = \"Info, Error\"\n",
            "Level = \"Warning\"\n",
            "Level = \"WARN\"\n",
            "Level = 6\n",
            "Level = \"Info, Nope\"\n",
            "[Child]\nSku = \"a\"\nQuantity = 2\n[[Children]]\nSku = \"x\"\n[[Children]]\nSku = \"y\"\nQuantity = 3\n",
            "Child = { Sku = \"a\", Quantity = 2 }\nChildren = [{ Sku = \"x\" }, { Sku = \"y\" }]\nTags = [\"a\", \"b\"]\nCounts = { a = 1, b = 2 }\n",
            "Child.Sku = \"a\"\nChild.Quantity = 1\nCounts.\"a.b\" = 1\n",
            "Matrix = [[1, 2], [], [3]]\n",
            "Counts = { a = 1, b = \"x\" }\n",
            "Tags = [1, 2]\n",
            "Tags = \"a\"\n",
            "Child = 1\n",
            "[Child]\nSku = \"a\"\nUnknown = 1\n",
            "[Shape]\nkind = \"circle\"\nLabel = \"c\"\nRadius = 1.5\n[[Shapes]]\nkind = \"2\"\nSide = 3\n[[Shapes]]\nkind = \"circle\"\nRadius = nan\n",
            "Shape = { kind = \"triangle\" }\n",
            "Shape = { Label = \"x\" }\n",
            "Shape = { Radius = 1.0, kind = \"circle\" }\n",
            "Shape = { kind = 2 }\n",
            "Node = { \"$type\" = \"file\", Path = \"p\", Size = 1 }\nNodes = [{ \"$type\" = \"other\", Path = \"q\" }, { Path = \"r\" }]\n",
            "[[Nodes]]\n\"$type\" = \"file\"\nSize = -1\n",
            "Aliases = \"one\"\n",
            "Aliases = [\"one\", \"two\"]\n",
            "Aliases = []\n",
            "Aliases = 1\n",
            "Point = { X = 1, Y = 2 }\n",
            "Point = { X = 1 }\n",
            "Point = { Y = 2 }\n",
            "Point = { x = 1, y = 2 }\n",
            "[Point]\nX = 1\nY = 2\nZ = 3\n",
            "[Owner]\nName = \"o\"\nAge = 3\n",
            "[Owner]\nAge = 3\n",
            "[Owner]\nName = \"o\"\n",
            "Tree = [[], [[], []], [[[]]]]\n",
            "Tree = [1]\n",
            "[Folders.a.b]\n[Folders.c]\n",
            "[Folders]\na = 1\n",
            "[Generic]\nValue = [1, 2]\nItems = [[3], []]\nSingle = 4\nSettable = [5]\nInitial = [6, 7]\nMap = { a = [8] }\n[Generic.InitMap]\nb = 9\n[Generic.Child]\nSku = \"s\"\nQuantity = 2\n",
            "[Generic]\nSingle = [4, 5]\n[Generic.Child]\nQuantity = \"x\"\n",
            "[Generic]\nItems = [[1]]\nItems = [[2]]\nSettable = [1]\nSettable = [2]\nChild = { Sku = \"a\" }\nChild = { Quantity = 1 }\n",
            "[Struct]\nValue = 1\nItems = [2]\nSingle = 3\nSettable = [4]\nInitial = [5]\nMap = { a = 6 }\n[Struct.InitMap]\nb = 7\n[Struct.Child]\nSku = \"s\"\n",
            "[Struct]\nSingle = [1, 2]\nInitial = 1\n",
            "[Point]\nX = 1\nItems = [1]\nInitial = [2]\nSettable = [3]\n[Point.Child]\nSku = \"s\"\n",
            "Unknown = 1\nnested.key = \"v\"\n[table]\na = [1, 2]\n[[items]]\nb = 1979-05-27\n",
            "extra = { inline = true, list = [1.5, \"s\", 07:32:00] }\n",
            "Name = \"a\"\nName = \"b\"\n",
            "[Child]\nSku = \"a\"\n[Child]\nSku = \"b\"\n",
            "name = \"lower\"\nU8 = 1\nu8 = 2\n",
            "NAME = \"upper\"\nchild = { sku = \"a\" }\n",
            "name = \"s\"\nnative_int = 1\ni128 = 1\noffset_timestamp = 1979-05-27T07:32:00Z\ncolor_name = \"Red\"\noptional_date = 1979-05-27\n[child]\nsku = \"a\"\nquantity = 1\n[[shapes]]\nkind = \"circle\"\nradius = 2.0\n[owner]\nname = \"o\"\nage = 1\n[point]\nx = 1\n",
            "Name = 1\n",
            "Name = \"\"\"\nmulti\nline\"\"\"\nTags = ['lit', \"\\u00E9\"]\n",
            "OptionalDate = 1979-05-27T07:32:00Z\n",
            "Optional = 1.5\n",
            "Name = \"a\" # comment\n# comment\n\n",
            "Name = \"a\"\n[",
            "= 1\n",
        ];

        var index = 0;
        foreach (var document in documents)
        {
            for (byte context = 0; context < Contexts.Length; context++)
            {
                yield return FuzzSeed.FromText("typed-" + index.ToString(CultureInfo.InvariantCulture) + "-" + context.ToString(CultureInfo.InvariantCulture), [context], document);
            }

            index++;
        }
    }

    internal sealed class TypedPayload
    {
        public string? Name { get; set; }

        public byte U8 { get; set; }

        public sbyte I8 { get; set; }

        public short I16 { get; set; }

        public ushort U16 { get; set; }

        public int I32 { get; set; }

        public uint U32 { get; set; }

        public long I64 { get; set; }

        public ulong U64 { get; set; }

        public Int128 I128 { get; set; }

        public nint NativeInt { get; set; }

        public DateOnly Date { get; set; }

        public TimeOnly Time { get; set; }

        public DateTime Timestamp { get; set; }

        public DateTimeOffset OffsetTimestamp { get; set; }

        public TimeSpan Duration { get; set; }

        public TomlDateTime Moment { get; set; }

        public Guid Id { get; set; }

        public Uri? Link { get; set; }

        public Version? Version { get; set; }

        public char Letter { get; set; }

        public TypedColor Color { get; set; }

        [TomlConverter(typeof(TomlStringEnumConverter))]
        public TypedColor ColorName { get; set; }

        public TypedLevel Level { get; set; }

        public DateOnly? OptionalDate { get; set; }

        public int? Optional { get; set; }

        public TypedChild? Child { get; set; }

        public List<TypedChild>? Children { get; set; }

        public List<string>? Tags { get; set; }

        public Dictionary<string, int>? Counts { get; set; }

        public List<List<int>>? Matrix { get; set; }

        public TypedShape? Shape { get; set; }

        public List<TypedShape>? Shapes { get; set; }

        public TypedNode? Node { get; set; }

        public List<TypedNode>? Nodes { get; set; }

        [TomlSingleOrArray]
        public List<string>? Aliases { get; set; }

        public TypedPoint? Point { get; set; }

        public TypedOwner? Owner { get; set; }

        public TypedTree? Tree { get; set; }

        public TypedFolders? Folders { get; set; }

        public TypedGeneric<List<int>>? Generic { get; set; }

        public TypedStruct Struct { get; set; } = new();

        [TomlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    internal enum TypedColor
    {
        Red,
        Green,
        Blue,
    }

    [Flags]
    [TomlConverter(typeof(TomlStringEnumConverter))]
    internal enum TypedLevel
    {
        None = 0,
        Info = 1,

        [TomlStringEnumMemberName("warn")]
        Warning = 2,
        Error = 4,
    }

    internal sealed class TypedChild
    {
        public string? Sku { get; set; }

        public int Quantity { get; set; }
    }

    [TomlPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [TomlDerivedType(typeof(TypedCircle), "circle")]
    [TomlDerivedType(typeof(TypedSquare), 2)]
    internal abstract class TypedShape
    {
        public string? Label { get; set; }
    }

    internal sealed class TypedCircle : TypedShape
    {
        public double Radius { get; set; }
    }

    internal sealed class TypedSquare : TypedShape
    {
        public int Side { get; set; }
    }

    // An unknown discriminator reads the base type
    [TomlPolymorphic(UnknownDerivedTypeHandling = TomlUnknownDerivedTypeHandling.FallBackToBaseType)]
    [TomlDerivedType(typeof(TypedFile), "file")]
    internal class TypedNode
    {
        public string? Path { get; set; }
    }

    internal sealed class TypedFile : TypedNode
    {
        public long Size { get; set; }
    }

    // Created by its constructor
    internal sealed class TypedPoint
    {
        [TomlConstructor]
        public TypedPoint(int x, long y = 7)
        {
            X = x;
            Y = y;
        }

        public int X { get; }

        public long Y { get; }

        public List<int> Items { get; } = [];

        public List<int> Settable { get; set; } = [];

        public List<int> Initial { get; init; } = [];

        public TypedChild Child { get; } = new();
    }

    // A collection and a dictionary that contain themselves
    internal sealed class TypedTree : List<TypedTree>;

    internal sealed class TypedFolders : Dictionary<string, TypedFolders>;

    // The members that the Populate context fills are empty, so that the values that are written read back to the same values
    internal sealed class TypedGeneric<T>
    {
        public T? Value { get; init; }

        public List<T> Items { get; } = [];

        [TomlSingleOrArray]
        public List<int> Single { get; } = [];

        public List<int> Settable { get; set; } = [];

        public List<int> Initial { get; init; } = [];

        public Dictionary<string, T> Map { get; } = [];

        public Dictionary<string, int> InitMap { get; init; } = [];

        public TypedChild Child { get; } = new();
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct TypedStruct
    {
        public TypedStruct()
        {
        }

        public int Value { get; init; }

        public List<int> Items { get; } = [];

        [TomlSingleOrArray]
        public List<int> Single { get; } = [];

        public List<int> Settable { get; set; } = [];

        public List<int> Initial { get; init; } = [];

        public Dictionary<string, int> Map { get; } = [];

        public Dictionary<string, int> InitMap { get; init; } = [];

        public TypedChild Child { get; } = new();
    }

    internal sealed class TypedOwner
    {
        [TomlRequired]
        public string Name { get; set; } = "";

        public required int Age { get; init; }
    }
}
