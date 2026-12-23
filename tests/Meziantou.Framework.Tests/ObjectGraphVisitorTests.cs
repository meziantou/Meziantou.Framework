using System.Reflection;

namespace Meziantou.Framework.Tests;

public sealed class ObjectGraphVisitorTests
{
    [Fact]
    public void Documentation_Visit()
    {
        #region ObjectGraphVisitor_Visit
        var order = new
        {
            Customer = new { Name = "Ada" },
            Lines = new[] { "Keyboard", "Mouse" },
        };

        var collector = new StringCollector();
        collector.Visit(order);

        Assert.Equal(["Ada", "Keyboard", "Mouse"], collector.Strings.Order(StringComparer.Ordinal));
        #endregion
    }

    #region ObjectGraphVisitor_StringCollector
    private sealed class StringCollector : ObjectGraphVisitor
    {
        public List<string> Strings { get; } = [];

        // Called once for every object of the graph: the root, property values and collection items
        protected override void VisitValue(object value)
        {
            if (value is string text)
            {
                Strings.Add(text);
            }
        }
    }
    #endregion

    [Fact]
    public void VisitAnonymousObject()
    {
        var visitor = new TestObjectGraphVisitor();
        visitor.Visit(new { A = 0, B = new object[] { "abc", 1u } });

        Assert.Contains(0, visitor.VisitedValues);
        Assert.Contains("abc", visitor.VisitedValues);
        Assert.Contains(1u, visitor.VisitedValues);
        Assert.Contains("Length", visitor.VisitedProperties.Select(p => p.Name));
    }

    [Fact]
    public void VisitRecursiveObject()
    {
        var visitor = new TestObjectGraphVisitor();
        var root = new Recursive("a", null);
        var child = new Recursive("b", root);

        visitor.Visit(child);

        Assert.Contains("a", visitor.VisitedValues);
        Assert.Contains("b", visitor.VisitedValues);
    }

    [Fact]
    public void VisitIndexer()
    {
        var visitor = new TestObjectGraphVisitor();
        visitor.Visit(new Indexer());
        Assert.Empty(visitor.VisitedProperties);
    }

    private sealed record Recursive(object Value, Recursive? Parent);

    private sealed class Indexer
    {
        public int this[int index] => index;
    }

    private sealed class TestObjectGraphVisitor : ObjectGraphVisitor
    {
        public List<PropertyInfo> VisitedProperties { get; } = [];
        public List<object> VisitedValues { get; } = [];

        protected override void VisitProperty(object parentInstance, PropertyInfo property, object? value)
        {
            VisitedProperties.Add(property);
        }

        protected override void VisitValue(object value)
        {
            VisitedValues.Add(value);
        }
    }

    [Fact]
    public void VisitsDistinctInstancesThatAreEqualByValue()
    {
        var first = new EqualByName { Name = "same" };
        var second = new EqualByName { Name = "same" };
        var third = new EqualByName { Name = "other" };

        Assert.NotSame(first, second);
        Assert.Equal(first, second);

        var visitor = new InstanceCollector();
        visitor.Visit(new List<EqualByName> { first, second, third });

        Assert.HasCount(3, visitor.Instances);
        Assert.Contains(first, visitor.Instances);
        Assert.Contains(second, visitor.Instances);
        Assert.Contains(third, visitor.Instances);
    }

    [Fact]
    public void StillBreaksReferenceCycles()
    {
        var node = new Node();
        node.Self = node;

        var visitor = new InstanceCollector();
        visitor.Visit(node);

        Assert.Single(visitor.Instances, i => ReferenceEquals(i, node));
    }

    private sealed class InstanceCollector : ObjectGraphVisitor
    {
        public HashSet<object> Instances { get; } = new(ReferenceEqualityComparer.Instance);

        protected override void VisitValue(object value)
        {
            if (value is EqualByName or Node)
            {
                Instances.Add(value);
            }
        }
    }

    private sealed class EqualByName
    {
        public string? Name { get; set; }

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is EqualByName other && string.Equals(other.Name, Name, StringComparison.Ordinal);
        public override int GetHashCode() => Name?.GetHashCode(StringComparison.Ordinal) ?? 0;
    }

    private sealed class Node
    {
        public Node? Self { get; set; }
    }

    [Fact]
    public void VisitDateTimeProperties()
    {
        var visitor = new TestObjectGraphVisitor();
        var when = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        visitor.Visit(new DateHolder { When = when, Offset = new DateTimeOffset(when), Duration = TimeSpan.FromMinutes(1), Id = Guid.NewGuid() });

        Assert.Contains(when, visitor.VisitedValues);
        Assert.Equal(["Duration", "Id", "Offset", "When"], visitor.VisitedProperties.Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void VisitValueTypeReturningItself()
    {
        var visitor = new TestObjectGraphVisitor();
        visitor.Visit(new SelfReturning(1));

        Assert.HasCount(2, visitor.VisitedValues);
        Assert.Contains(new SelfReturning(1), visitor.VisitedValues);
        Assert.Contains(1, visitor.VisitedValues);
    }

    [Fact]
    public void VisitEqualValueTypesInDifferentBranches()
    {
        var visitor = new TestObjectGraphVisitor();
        visitor.Visit(new { A = 1, B = 1 });

        Assert.Equal(2, visitor.VisitedValues.Count(value => value is 1));
    }

    private sealed class DateHolder
    {
        public DateTime When { get; set; }
        public DateTimeOffset Offset { get; set; }
        public TimeSpan Duration { get; set; }
        public Guid Id { get; set; }
    }

    private readonly record struct SelfReturning(int Value)
    {
        public SelfReturning Self => this;
    }

    [Fact]
    public void VisitFileSystemInfo()
    {
        var visitor = new TestObjectGraphVisitor();
        var directory = new DirectoryInfo(Path.GetTempPath());
        var file = new FileInfo(Path.Combine(Path.GetTempPath(), "missing.txt"));
        visitor.Visit(new { Directory = directory, File = file });

        Assert.Contains(directory, visitor.VisitedValues);
        Assert.Contains(file, visitor.VisitedValues);
    }

    [Fact]
    public void VisitLongLinkedList()
    {
        LinkedItem? first = null;
        for (var i = 0; i < 1_000_000; i++)
        {
            first = new LinkedItem { Next = first };
        }

        var visitor = new CountingVisitor();
        visitor.Visit(first);

        Assert.Equal(1_000_000, visitor.Count);
    }

    [Fact]
    public void VisitGraphWithoutEnd_Throws()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new CountingVisitor(maxDepth: 1_000).Visit(new Endless()));
        Assert.Contains("1000", exception.Message);

        // The default value ends the visit too
        Assert.Throws<InvalidOperationException>(() => new CountingVisitor().Visit(new Endless()));
    }

    [Fact]
    public void VisitValuesWithPropertiesThatThrow()
    {
        var values = new object[]
        {
            new Uri("relative", UriKind.Relative),
            System.Net.IPAddress.IPv6Loopback,
            typeof(string),
            new { Array = default(System.Collections.Immutable.ImmutableArray<int>) },
            new WithRefStructProperty(),
            new MemoryStream(),
        };

        var visitor = new TestObjectGraphVisitor();
        visitor.Visit(values);

        foreach (var value in values)
        {
            Assert.Contains(value, visitor.VisitedValues);
        }
    }

    [Fact]
    public void VisitPropertyThatThrows_ContinuesWithTheOtherProperties()
    {
        var visitor = new PropertyErrorVisitor(rethrow: false);
        visitor.Visit(new ThrowingProperty());

        Assert.Contains("value", visitor.VisitedValues);
        var (property, exception) = Assert.Single(visitor.Errors);
        Assert.Equal(nameof(ThrowingProperty.Invalid), property);
        Assert.Equal("boom", Assert.IsType<InvalidOperationException>(exception).Message);
    }

    [Fact]
    public void VisitPropertyThatThrows_OnPropertyErrorCanStopTheVisit()
    {
        Assert.Throws<NotSupportedException>(() => new PropertyErrorVisitor(rethrow: true).Visit(new ThrowingProperty()));
    }

    [Fact]
    public void Visit_DisposesTheEnumeratorsWhenAnExceptionStopsTheVisit()
    {
        var disposed = false;
        Assert.Throws<InvalidOperationException>(() => new CountingVisitor(maxDepth: 10).Visit(GetItems()));
        Assert.True(disposed);

        IEnumerable<object> GetItems()
        {
            try
            {
                yield return new Endless();
            }
            finally
            {
                disposed = true;
            }
        }
    }

    private sealed class LinkedItem
    {
        public LinkedItem? Next { get; set; }
    }

    private sealed class Endless(int depth = 0)
    {
        public Endless Next => new(depth + 1);
    }

    private sealed class ThrowingProperty
    {
        private readonly string _message = "boom";

        public string Invalid => throw new InvalidOperationException(_message);
        public string Valid { get; } = "value";
    }

    private sealed class WithRefStructProperty
    {
        private readonly string _value = "abc";

        public ReadOnlySpan<char> Span => _value;
    }

    private sealed class CountingVisitor(int? maxDepth = null) : ObjectGraphVisitor
    {
        public int Count { get; private set; }

        protected override int MaxDepth => maxDepth ?? base.MaxDepth;

        protected override void VisitValue(object value) => Count++;
    }

    private sealed class PropertyErrorVisitor(bool rethrow) : ObjectGraphVisitor
    {
        public List<object> VisitedValues { get; } = [];
        public List<(string Property, Exception Exception)> Errors { get; } = [];

        protected override void VisitValue(object value) => VisitedValues.Add(value);

        protected override void OnPropertyError(object parentInstance, PropertyInfo property, Exception exception)
        {
            Assert.IsType<ThrowingProperty>(parentInstance);
            Errors.Add((property.Name, exception));
            if (rethrow)
                throw new NotSupportedException("stop", exception);
        }
    }
}
