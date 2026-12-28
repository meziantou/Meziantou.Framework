using Meziantou.Framework.Yaml.FSharp.Tests;

namespace Meziantou.Framework.Yaml.Tests.Serialization;

public sealed class YamlFSharpTests
{
    private static YamlSerializerOptions GetOptions(bool useSourceGeneration, YamlSerializerOptions? options = null)
        => useSourceGeneration ? new YamlFSharpContext(options ?? new()).Options : options ?? new();

    private static void AssertRoundTrip<T>(T value, string yaml, YamlSerializerOptions options)
    {
        Assert.Equal(yaml, YamlSerializer.Serialize(value, options), ignoreLineEndingDifferences: true);
        Assert.Equal(value, YamlSerializer.Deserialize<T>(yaml, options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collections_RoundTrip(bool useSourceGeneration)
    {
        AssertRoundTrip(Factory.collections, """
            Numbers:
              - 3
              - 1
              - 2
            Names:
              - a
              - b
            Counts:
              x: 1
              y: 2
            Labels:
              1:
                - a
                - b
              2: []

            """, GetOptions(useSourceGeneration));
        AssertRoundTrip(Factory.emptyCollections, """
            Numbers: []
            Names: []
            Counts: {}
            Labels: {}

            """, GetOptions(useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Options_RoundTrip(bool useSourceGeneration)
    {
        AssertRoundTrip(Factory.someOptions, """
            Id: 1
            Count: 3
            Name: "null"
            Size: 0
            Tags:
              - a

            """, GetOptions(useSourceGeneration));
        AssertRoundTrip(Factory.noOptions, """
            Id: 1
            Count: null
            Name: null
            Size: null
            Tags: null

            """, GetOptions(useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Options_ThatCannotBeReadBack_AreRejected(bool useSourceGeneration)
    {
        Assert.Contains("'None'", Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(Factory.someNull, GetOptions(useSourceGeneration))).Message);
        Assert.Contains("'None'", Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(Factory.nestedOption)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Collections_WithPreservedReferences_RoundTrip(bool useSourceGeneration)
    {
        var options = GetOptions(useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });
        var yaml = YamlSerializer.Serialize(Factory.collections, options);
        Assert.Contains("&", yaml);
        Assert.Equal(Factory.collections, YamlSerializer.Deserialize<CollectionsModel>(yaml, options));

        var labels = YamlSerializer.Deserialize<CollectionsModel>("Numbers: []\nNames: []\nCounts: {}\nLabels: {1: &a [x], 2: *a}\n", options)!.Labels;
        Assert.Same(labels[1], labels[2]);
    }

    [Fact]
    public void Unions_RoundTrip()
    {
        AssertRoundTrip(Factory.drawing, """
            Color: "Null"
            Shapes:
              - Empty
              - Circle: 1.5
              - Rectangle:
                  width: 1.0
                  length: 2.0
              - Pair:
                  Item1: 1
                  Item2: a
              - Tagged:
                  name: x
                  color: Red
              - Tagged:
                  name: y
                  color: null
              - Group:
                  - Circle: 1.0
                  - Empty
            Measure:
              Feet:
                feet: 5
                inches: 11
            Lookups:
              - Missing
              - Found: a

            """, new YamlSerializerOptions());
        AssertRoundTrip(Factory.measures, "- Meters: 3\n- Unknown\n", new YamlSerializerOptions());
    }

    [Fact]
    public void Union_InAnUntypedValue_IsWrittenAsItsCase()
        => Assert.Equal("a:\n  Circle: 1.5\n", YamlSerializer.Serialize(new Dictionary<string, object> { ["a"] = Shape.NewCircle(1.5) }), ignoreLineEndingDifferences: true);

    [Fact]
    public void Union_FieldNames_FollowTheNamingPolicy()
        => AssertRoundTrip(Factory.shapeWithNaming, "Tagged:\n  NAME: x\n  COLOR: null\n", new YamlSerializerOptions { PropertyNamingPolicy = YamlNamingPolicy.SnakeCaseUpper });

    [Fact]
    public void Union_WithPreservedReferences_KeepsTheInstance()
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var shape = Shape.NewCircle(1);
        var shapes = YamlSerializer.Deserialize<Shape[]>(YamlSerializer.Serialize(new[] { shape, shape }, options), options)!;
        Assert.Equal(shape, shapes[0]);
        Assert.Same(shapes[0], shapes[1]);
    }

    [Theory]
    [InlineData("Square")]
    [InlineData("Circle")]
    [InlineData("Empty: 1")]
    [InlineData("{}")]
    [InlineData("[Circle]")]
    [InlineData("{Circle: 1.0, Empty: 1}")]
    [InlineData("Rectangle: 1.0")]
    [InlineData("Rectangle: {width: 1.0}")]
    [InlineData("Rectangle: {width: 1.0, width: 1.0, length: 1.0}")]
    public void Union_InvalidValue_ThrowsYamlException(string yaml)
        => Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Shape>(yaml));

    [Fact]
    public void Union_NullValue_IsRejectedByAStruct()
        => Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Measure>("null"));

    [Fact]
    public void Union_UnknownAndDuplicateFields_FollowTheOptions()
    {
        const string Unknown = "Rectangle: {width: 1.0, length: 2.0, other: [1]}";
        const string Duplicate = "Rectangle: {width: 1.0, length: 2.0, width: 3.0}";
        Assert.Equal(Shape.NewRectangle(1, 2), YamlSerializer.Deserialize<Shape>(Unknown));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Shape>(Unknown, new YamlSerializerOptions { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow }));
        Assert.Equal(Shape.NewRectangle(3, 2), YamlSerializer.Deserialize<Shape>(Duplicate, new YamlSerializerOptions { DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins }));
        Assert.Equal(Shape.NewRectangle(1, 2), YamlSerializer.Deserialize<Shape>(Duplicate, new YamlSerializerOptions { DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins }));
    }

    [Fact]
    public void Union_WithPrivateCases_IsRejected()
        => Assert.Contains("not public", Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(PrivateUnions.create("a"))).Message);
}
