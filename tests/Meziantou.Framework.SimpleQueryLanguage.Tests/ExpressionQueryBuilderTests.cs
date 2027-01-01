using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Net;
using System.Numerics;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.SimpleQueryLanguage.Tests;

public sealed class ExpressionQueryBuilderTests
{
    [Fact]
    public void Documentation_CustomHandler()
    {
        #region ExpressionQueryBuilder_CustomHandler
        var queryBuilder = new ExpressionQueryBuilder<Customer>();
        queryBuilder.AddHandler("is", value => value.Equals("adult", StringComparison.OrdinalIgnoreCase)
            ? customer => customer.Age >= 18
            : customer => false);

        var customers = new[]
        {
            new Customer("John Doe", "john@example.com", 30, new DateTime(2024, 1, 1)),
            new Customer("Johnny Smith", "johnny@example.com", 16, new DateTime(2024, 1, 1)),
        };

        var query = queryBuilder.Build("is:adult");
        Assert.Equal(["John Doe"], query.Apply(customers.AsQueryable()).Select(customer => customer.FullName));

        // <> negates the handler of ':'
        query = queryBuilder.Build("is<>adult");
        Assert.Equal(["Johnny Smith"], query.Apply(customers.AsQueryable()).Select(customer => customer.FullName));
        #endregion
    }

    [Fact]
    public void Documentation_Predicate()
    {
        #region ExpressionQuery_Predicate
        var queryBuilder = new ExpressionQueryBuilder<Customer>();
        queryBuilder.AddHandler<int>("age", customer => customer.Age);

        // An empty query has no predicate: Apply returns the source unchanged
        Assert.Null(queryBuilder.Build("").Predicate);

        var predicate = queryBuilder.Build("age:18..65").Predicate;
        Assert.NotNull(predicate);

        var isWorkingAge = predicate.Compile();
        Assert.True(isWorkingAge(new Customer("John Doe", "john@example.com", 30, new DateTime(2024, 1, 1))));
        #endregion
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        #region ExpressionQueryBuilder_Usage
        // Define a query builder for your entity
        var queryBuilder = new ExpressionQueryBuilder<Customer>();

        // Add handlers for string properties (uses Contains for partial matching).
        // Case sensitivity follows the provider: the database collation for EF Core, ordinal for LINQ to Objects.
        // Pass a StringComparison to force one, but note that EF Core cannot translate it.
        queryBuilder.AddHandler("name", customer => customer.FullName);

        // Add handlers for comparable types (supports range and comparison operators)
        queryBuilder.AddHandler<int>("age", customer => customer.Age);
        queryBuilder.AddHandler<DateTime>("created", customer => customer.CreatedAt);

        // Optional: handle free-text search across multiple fields
        queryBuilder.SetFreeTextHandler(text =>
            customer => customer.FullName.Contains(text) || customer.Email.Contains(text));

        // Build the query
        var query = queryBuilder.Build("name:John AND age>=21");

        // Apply to an IQueryable (e.g., an EF Core DbSet)
        var customers = new[]
        {
            new Customer("John Doe", "john@example.com", 30, new DateTime(2024, 1, 1)),
            new Customer("Johnny Smith", "johnny@example.com", 18, new DateTime(2024, 1, 1)),
            new Customer("Jane Doe", "jane@example.com", 40, new DateTime(2024, 1, 1)),
        };
        var results = query.Apply(customers.AsQueryable()).ToList();

        Assert.Equal(["John Doe"], results.Select(customer => customer.FullName));
        #endregion
    }

    [Fact]
    public void Documentation_StringMatchMode()
    {
        #region ExpressionQueryBuilder_StringMatchMode
        var queryBuilder = new ExpressionQueryBuilder<Ticket>();

        // Generates ticket.Title != null && ticket.Title.StartsWith(value)
        queryBuilder.AddHandler("title", ticket => ticket.Title, StringMatchMode.StartsWith);

        var tickets = new[]
        {
            new Ticket("Crash on startup", TicketPriority.Critical),
            new Ticket("Startup is slow", TicketPriority.Normal),
        };

        var query = queryBuilder.Build("title:Crash");
        Assert.Equal(["Crash on startup"], query.Apply(tickets.AsQueryable()).Select(ticket => ticket.Title));
        #endregion
    }

    [Fact]
    public void Documentation_EnumComparison()
    {
        #region ExpressionQueryBuilder_EnumComparison
        var queryBuilder = new ExpressionQueryBuilder<Ticket>();
        queryBuilder.AddHandler<TicketPriority>("priority", ticket => ticket.Priority);

        var tickets = new[]
        {
            new Ticket("Typo in the footer", TicketPriority.Low),
            new Ticket("Startup is slow", TicketPriority.Normal),
            new Ticket("Crash on startup", TicketPriority.Critical),
        };

        // Compares the numeric values: (int)ticket.Priority >= (int)value
        var query = queryBuilder.Build("priority>=normal");
        Assert.Equal(["Startup is slow", "Crash on startup"], query.Apply(tickets.AsQueryable()).Select(ticket => ticket.Title));

        // Ranges work too
        query = queryBuilder.Build("priority:low..normal");
        Assert.Equal(["Typo in the footer", "Startup is slow"], query.Apply(tickets.AsQueryable()).Select(ticket => ticket.Title));
        #endregion
    }

    [Fact]
    public void ExpressionQuery_DocumentationExample()
    {
        #region ExpressionQuery_Apply
        var queryBuilder = new ExpressionQueryBuilder<Person>();
        queryBuilder.AddHandler("name", item => item.FullName);
        var query = queryBuilder.Build("name:John");

        // Apply works on any IQueryable<T>, such as an Entity Framework Core DbSet<T>
        var people = new[] { new Person("John Doe", 30), new Person("Jane Doe", 25) }.AsQueryable();
        var results = query.Apply(people).ToList();
        Assert.Equal("John Doe", Assert.Single(results).FullName);
        #endregion
    }

    [Fact]
    public void ExpressionQueryBuilder_DocumentationExample()
    {
        #region ExpressionQueryBuilder_Build
        var queryBuilder = new ExpressionQueryBuilder<Person>();
        queryBuilder.AddHandler("name", item => item.FullName);
        queryBuilder.AddHandler<int>("age", item => item.Age);
        var query = queryBuilder.Build("name:John AND age>=21");

        // Apply works on any IQueryable<T>, such as an Entity Framework Core DbSet<T>
        var people = new[] { new Person("John Doe", 30), new Person("John Smith", 18), new Person("Jane Doe", 25) }.AsQueryable();
        var results = query.Apply(people).ToList();
        Assert.Equal("John Doe", Assert.Single(results).FullName);
        #endregion
    }

    [Fact]
    public void FieldEquals_Int32()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("id:10");

        var items = new[] { new Sample { Int32Value = 10 }, new Sample { Int32Value = 5 } }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(10, result[0].Int32Value);
    }

    [Fact]
    public void FieldEquals_GreaterThan()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("id>5");

        var items = new[] { new Sample { Int32Value = 10 }, new Sample { Int32Value = 5 }, new Sample { Int32Value = 3 } }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(10, result[0].Int32Value);
    }

    [Theory]
    [InlineData(-11, true)]
    [InlineData(-10, false)]
    [InlineData(-9, false)]
    public void FieldEquals_LessThan_NegativeValue(int value, bool expectedResult)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("amount", item => item.Int32Value);
        var query = queryBuilder.Build("amount<-10");

        var items = new[] { new Sample { Int32Value = value } }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Equal(expectedResult, result.Count == 1);
    }

    [Fact]
    public void FieldEquals_Range()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("id:5..10");

        var items = new[] { new Sample { Int32Value = 3 }, new Sample { Int32Value = 5 }, new Sample { Int32Value = 7 }, new Sample { Int32Value = 10 }, new Sample { Int32Value = 12 } }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.HasCount(3, result);
    }

    [Fact]
    public void OrQuery()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("int32", item => item.Int32Value);
        queryBuilder.AddHandler("int64", item => item.Int64Value);
        var query = queryBuilder.Build("int32:1 OR int64:2");

        var items = new[]
        {
            new Sample { Int32Value = 1, Int64Value = 99 },
            new Sample { Int32Value = 99, Int64Value = 2 },
            new Sample { Int32Value = 99, Int64Value = 99 },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.HasCount(2, result);
    }

    [Fact]
    public void AndQuery()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("int32", item => item.Int32Value);
        queryBuilder.AddHandler("int64", item => item.Int64Value);
        var query = queryBuilder.Build("int32:1 AND int64:2");

        var items = new[]
        {
            new Sample { Int32Value = 1, Int64Value = 2 },
            new Sample { Int32Value = 1, Int64Value = 99 },
            new Sample { Int32Value = 99, Int64Value = 2 },
            new Sample { Int32Value = 99, Int64Value = 99 },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
    }

    [Fact]
    public void Not()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("int32", item => item.Int32Value);
        var query = queryBuilder.Build("-int32:1");

        var items = new[]
        {
            new Sample { Int32Value = 1 },
            new Sample { Int32Value = 2 },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(2, result[0].Int32Value);
    }

    [Fact]
    public void FreeTextHandler()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetFreeTextHandler(value => item => item.StringValue != null && item.StringValue.Contains(value, StringComparison.OrdinalIgnoreCase));
        var query = queryBuilder.Build("hello");

        var items = new[]
        {
            new Sample { StringValue = "Hello World" },
            new Sample { StringValue = "Goodbye World" },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("Hello World", result[0].StringValue);
    }

    [Fact]
    public void EmptyQuery_ReturnsAll()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("");

        var items = new[] { new Sample { Int32Value = 1 }, new Sample { Int32Value = 2 } }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.HasCount(2, result);
    }

    [Fact]
    public void ExpressionQuery_Predicate_IsAccessible()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("id:10");

        Assert.NotNull(query.Predicate);
        Assert.Equal("id:10", query.Text);
    }

    [Fact]
    public void EmptyQuery_Predicate_IsNull()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);
        var query = queryBuilder.Build("");

        Assert.Null(query.Predicate);
    }

    [Fact]
    public void Build_NullQuery_ThrowsArgumentNullException()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();

        var exception = Assert.Throws<ArgumentNullException>(() => queryBuilder.Build(query: null!));
        Assert.Equal("query", exception.ParamName);
    }

    [Fact]
    public void StringHandler_MatchesSubstring()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue);
        var query = queryBuilder.Build("name:John");

        var items = new[]
        {
            new Sample { StringValue = "John Doe" },
            new Sample { StringValue = "Jane Doe" },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("John Doe", result[0].StringValue);
    }

    [Fact]
    public void StringHandler_NullProperty_DoesNotThrow()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue);
        var query = queryBuilder.Build("name:John");

        var items = new[]
        {
            new Sample { StringValue = null },
            new Sample { StringValue = "John Doe" },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("John Doe", result[0].StringValue);
    }

    [Fact]
    public void StringHandler_DoesNotEmitStringComparison()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue);
        var query = queryBuilder.Build("name:John");

        // string.Contains(string, StringComparison) is not translatable by Entity Framework Core
        Assert.DoesNotContain(nameof(StringComparison.OrdinalIgnoreCase), query.Predicate!.ToString());
    }

    [Fact]
    public void StringHandler_ExplicitComparisonType_IgnoresCase()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue, StringComparison.OrdinalIgnoreCase);
        var query = queryBuilder.Build("name:john");

        var items = new[]
        {
            new Sample { StringValue = "John Doe" },
            new Sample { StringValue = null },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("John Doe", result[0].StringValue);
    }

    [Fact]
    public void DateKeyword_Today_UsesTimeProvider()
    {
        var query = CreateDateQueryBuilder(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero)).Build("date:today");

        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 14, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 16, 8, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc), result[0].DateTimeValue);
    }

    [Fact]
    public void DateKeyword_Today_UsesTimeZone()
    {
        // March 17, 2026 at 19:00 in UTC-8
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 3, 0, 0, TimeSpan.Zero));
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("UTC-8", TimeSpan.FromHours(-8), "UTC-8", "UTC-8");
        var queryBuilder = new ExpressionQueryBuilder<Sample>(timeProvider, timeZone);
        queryBuilder.AddHandler<DateTime>("date", item => item.DateTimeValue);
        queryBuilder.AddHandler<DateOnly>("dateonly", item => item.DateOnlyValue);

        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 3, 17, 7, 59, 0, DateTimeKind.Utc), DateOnlyValue = new DateOnly(2026, 3, 16) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 17, 8, 0, 0, DateTimeKind.Utc), DateOnlyValue = new DateOnly(2026, 3, 17) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 18, 8, 0, 0, DateTimeKind.Utc), DateOnlyValue = new DateOnly(2026, 3, 18) },
        }.AsQueryable();

        Assert.Equal(new DateTime(2026, 3, 17, 8, 0, 0, DateTimeKind.Utc), Assert.Single(queryBuilder.Build("date:today").Apply(items)).DateTimeValue);
        Assert.Equal(new DateOnly(2026, 3, 17), Assert.Single(queryBuilder.Build("dateonly:today").Apply(items)).DateOnlyValue);
        Assert.Equal(new DateOnly(2026, 3, 16), Assert.Single(queryBuilder.Build("dateonly<@today").Apply(items)).DateOnlyValue);
    }

    [Fact]
    public void DateKeyword_ThisMonth_UsesTimeProvider()
    {
        var query = CreateDateQueryBuilder(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero)).Build("date:\"this month\"");

        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 31, 23, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 2, 28, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.HasCount(2, result);
    }

    [Theory]
    [InlineData("id:5..*", 5, 7, 10, 12)]
    [InlineData("id:*..5", 3, 5)]
    [InlineData("id<>5..*", 3)]
    public void FieldEquals_UnboundedRange(string query, params int[] expectedValues)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("id", item => item.Int32Value);

        var items = new[] { 3, 5, 7, 10, 12 }.Select(value => new Sample { Int32Value = value }).AsQueryable();

        Assert.Equal(expectedValues, queryBuilder.Build(query).Apply(items).Select(item => item.Int32Value));
    }

    [Theory]
    [InlineData("date>@today-1w", "2026-03-14")]
    [InlineData("date:@today-1w..*", "2026-03-14")]
    [InlineData("date<@today-1w", "2026-03-01")]
    [InlineData("date:@today-2w..@today", "2026-03-01", "2026-03-14")]
    [InlineData("date:*..@today-1d", "2026-03-01", "2026-03-14")]
    public void RelativeDate_IsSupported(string query, params string[] expectedDates)
    {
        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();

        var result = CreateDateQueryBuilder(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero)).Build(query).Apply(items);

        Assert.Equal(expectedDates, result.Select(item => item.DateTimeValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("date:last_month", "2026-02-20")]
    [InlineData("date:\"last month\"", "2026-02-20")]
    [InlineData("date:this_year", "2026-02-20", "2026-03-15")]
    [InlineData("date:last_year", "2025-12-31")]
    public void DateKeyword_UnderscoreForm_IsSupported(string query, params string[] expectedDates)
    {
        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2025, 12, 31, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 2, 20, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();

        var result = CreateDateQueryBuilder(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero)).Build(query).Apply(items);

        Assert.Equal(expectedDates, result.Select(item => item.DateTimeValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("id:10", 1)]
    [InlineData("id>5", 1)]
    [InlineData("id<5", 1)]
    [InlineData("id>=10", 1)]
    [InlineData("id:5..15", 1)]
    [InlineData("id:5..*", 1)]
    [InlineData("id:*..5", 1)]
    [InlineData("id:*..*", 0)]
    public void NullableInt32(string query, int expectedCount)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<int?>("id", item => item.NullableInt32Value);

        var items = new[]
        {
            new Sample { NullableInt32Value = 10 },
            new Sample { NullableInt32Value = 3 },
            new Sample { NullableInt32Value = null },
        }.AsQueryable();

        Assert.HasCount(expectedCount, queryBuilder.Build(query).Apply(items).ToList());
    }

    [Fact]
    public void TimeSpan_SupportsComparisonOperators()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<TimeSpan>("duration", item => item.TimeSpanValue);
        var query = queryBuilder.Build("duration>00:05:00");

        var items = new[]
        {
            new Sample { TimeSpanValue = TimeSpan.FromMinutes(10) },
            new Sample { TimeSpanValue = TimeSpan.FromMinutes(1) },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(TimeSpan.FromMinutes(10), result[0].TimeSpanValue);
    }

    // A date without a time is the whole day, in UTC; a value with a time is an instant
    [Theory]
    [InlineData("date:2026-01-31", true)]
    [InlineData("date<>2026-01-31", false)]
    [InlineData("date:2026-01-01..2026-01-31", true)]
    [InlineData("date:*..2026-01-31", true)]
    [InlineData("date<=2026-01-31", true)]
    [InlineData("date<2026-01-31", false)]
    [InlineData("date>2026-01-31", false)]
    [InlineData("date>=2026-01-31", true)]
    [InlineData("date>2026-01-30", true)]
    [InlineData("date<=2026-01-30", false)]
    [InlineData("date:2026-01-31T00:00", false)]
    [InlineData("date<=2026-01-31T00:00:00Z", false)]
    [InlineData("date>2026-01-31T00:00:00Z", true)]
    public void DateTime_WithoutTime_IsTheWholeDay(string query, bool expectedResult)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DateTime>("date", item => item.DateTimeValue);
        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();

        Assert.Equal(expectedResult, queryBuilder.Build(query).Apply(items).Any());
    }

    [Fact]
    public void DateTime_SupportsComparisonOperators()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DateTime>("date", item => item.DateTimeValue);
        var query = queryBuilder.Build("date>2026-03-01");

        var items = new[]
        {
            new Sample { DateTimeValue = new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc) },
            new Sample { DateTimeValue = new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc) },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc), result[0].DateTimeValue);
    }

    [Theory]
    [InlineData(StringMatchMode.Contains, "oh", new[] { "John", "Johnny" })]
    [InlineData(StringMatchMode.Exact, "John", new[] { "John" })]
    [InlineData(StringMatchMode.Exact, "Jo", new string[0])]
    [InlineData(StringMatchMode.StartsWith, "Jo", new[] { "John", "Johnny" })]
    [InlineData(StringMatchMode.StartsWith, "ohn", new string[0])]
    [InlineData(StringMatchMode.EndsWith, "ny", new[] { "Johnny" })]
    [InlineData(StringMatchMode.EndsWith, "john", new string[0])]
    public void StringHandler_MatchMode(StringMatchMode matchMode, string value, string[] expectedValues)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue, matchMode);

        var items = new[]
        {
            new Sample { StringValue = "John" },
            new Sample { StringValue = "Johnny" },
            new Sample { StringValue = "Jane" },
            new Sample { StringValue = null },
        }.AsQueryable();

        Assert.Equal(expectedValues, queryBuilder.Build("name:" + value).Apply(items).Select(item => item.StringValue));
    }

    [Theory]
    [InlineData(StringMatchMode.Contains, "OH", new[] { "John", "Johnny" })]
    [InlineData(StringMatchMode.Exact, "JOHN", new[] { "John" })]
    [InlineData(StringMatchMode.StartsWith, "jo", new[] { "John", "Johnny" })]
    [InlineData(StringMatchMode.EndsWith, "NY", new[] { "Johnny" })]
    public void StringHandler_MatchMode_ExplicitComparisonType_IgnoresCase(StringMatchMode matchMode, string value, string[] expectedValues)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue, matchMode, StringComparison.OrdinalIgnoreCase);

        var items = new[]
        {
            new Sample { StringValue = "John" },
            new Sample { StringValue = "Johnny" },
            new Sample { StringValue = null },
        }.AsQueryable();

        Assert.Equal(expectedValues, queryBuilder.Build("name:" + value).Apply(items).Select(item => item.StringValue));
    }

    [Fact]
    public void StringHandler_MatchMode_NotEqualTo_NegatesTheMatch()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue, StringMatchMode.StartsWith);

        var items = new[]
        {
            new Sample { StringValue = "John" },
            new Sample { StringValue = "Jane" },
            new Sample { StringValue = null },
        }.AsQueryable();

        Assert.Equal(["Jane", null], queryBuilder.Build("name<>Jo").Apply(items).Select(item => item.StringValue));
    }

    [Theory]
    [InlineData(StringMatchMode.Contains, "Contains(")]
    [InlineData(StringMatchMode.Exact, " == ")]
    [InlineData(StringMatchMode.StartsWith, "StartsWith(")]
    [InlineData(StringMatchMode.EndsWith, "EndsWith(")]
    public void StringHandler_MatchMode_DoesNotEmitStringComparison(StringMatchMode matchMode, string expectedText)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("name", item => item.StringValue, matchMode);
        var predicate = queryBuilder.Build("name:John").Predicate!.ToString();

        // The StringComparison overloads are not translatable by Entity Framework Core
        Assert.Contains(expectedText, predicate, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(StringComparison), predicate, StringComparison.Ordinal);
    }

    [Fact]
    public void StringHandler_InvalidMatchMode_Throws()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => queryBuilder.AddHandler("name", item => item.StringValue, (StringMatchMode)42));
        Assert.Equal("matchMode", exception.ParamName);
    }

    [Theory]
    [InlineData("day<wednesday", new[] { DayOfWeek.Sunday, DayOfWeek.Monday })]
    [InlineData("day<=wednesday", new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Wednesday })]
    [InlineData("day>wednesday", new[] { DayOfWeek.Friday })]
    [InlineData("day>=Wednesday", new[] { DayOfWeek.Wednesday, DayOfWeek.Friday })]
    [InlineData("day:monday..wednesday", new[] { DayOfWeek.Monday, DayOfWeek.Wednesday })]
    [InlineData("day:wednesday..*", new[] { DayOfWeek.Wednesday, DayOfWeek.Friday })]
    [InlineData("day:*..monday", new[] { DayOfWeek.Sunday, DayOfWeek.Monday })]
    [InlineData("day<>monday", new[] { DayOfWeek.Sunday, DayOfWeek.Wednesday, DayOfWeek.Friday })]
    [InlineData("day<invalid", new DayOfWeek[0])]
    public void Enum_SupportsComparisonOperators(string query, DayOfWeek[] expectedValues)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DayOfWeek>("day", item => item.DayOfWeekValue);

        var items = new[]
        {
            new Sample { DayOfWeekValue = DayOfWeek.Sunday },
            new Sample { DayOfWeekValue = DayOfWeek.Monday },
            new Sample { DayOfWeekValue = DayOfWeek.Wednesday },
            new Sample { DayOfWeekValue = DayOfWeek.Friday },
        }.AsQueryable();

        Assert.Equal(expectedValues, queryBuilder.Build(query).Apply(items).Select(item => item.DayOfWeekValue));
    }

    [Theory]
    [InlineData("day<wednesday", 1)]
    [InlineData("day>=monday", 2)]
    [InlineData("day:monday..friday", 2)]
    [InlineData("day:monday", 1)]
    public void NullableEnum_SupportsComparisonOperators(string query, int expectedCount)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DayOfWeek?>("day", item => item.NullableDayOfWeekValue);

        var items = new[]
        {
            new Sample { NullableDayOfWeekValue = DayOfWeek.Monday },
            new Sample { NullableDayOfWeekValue = DayOfWeek.Wednesday },
            new Sample { NullableDayOfWeekValue = null },
        }.AsQueryable();

        Assert.Equal(expectedCount, queryBuilder.Build(query).Apply(items).Count());
    }

    [Fact]
    public void Enum_ComparisonUsesTheUnderlyingValue()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DayOfWeek>("day", item => item.DayOfWeekValue);

        // LINQ providers such as Entity Framework Core translate a comparison of the converted values
        Assert.Contains("Convert(item.DayOfWeekValue, Int32) < Convert(", queryBuilder.Build("day<friday").Predicate!.ToString(), StringComparison.Ordinal);

        // Equality compares the enum values, which also works for a column stored as text
        Assert.DoesNotContain("Convert(", queryBuilder.Build("day:friday").Predicate!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Enum_Equality()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<DayOfWeek>("day", item => item.DayOfWeekValue);

        var items = new[]
        {
            new Sample { DayOfWeekValue = DayOfWeek.Friday },
            new Sample { DayOfWeekValue = DayOfWeek.Monday },
        }.AsQueryable();
        var result = queryBuilder.Build("day:friday").Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal(DayOfWeek.Friday, result[0].DayOfWeekValue);
    }

    [Fact]
    public void UnorderableType_RegistersEqualityOnly()
    {
        var id = Guid.NewGuid();

        // Guid cannot be ordered with <, so registering the handler must not throw
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<Guid>("guid", item => item.GuidValue);

        var items = new[]
        {
            new Sample { GuidValue = id },
            new Sample { GuidValue = Guid.NewGuid() },
        }.AsQueryable();

        Assert.Single(queryBuilder.Build($"guid:{id}").Apply(items).ToList());
    }

    [Fact]
    public void EveryOrderedType_SupportsEveryOperator()
    {
        AssertType<sbyte>(1, 5, 9);
        AssertType<byte>(1, 5, 9);
        AssertType<short>(1, 5, 9);
        AssertType<ushort>(1, 5, 9);
        AssertType<int>(1, 5, 9);
        AssertType<uint>(1, 5, 9);
        AssertType<long>(1, 5, 9);
        AssertType<ulong>(1, 5, 9);
        AssertType<nint>(1, 5, 9);
        AssertType<nuint>(1, 5, 9);
        AssertType<Int128>(1, 5, 9);
        AssertType<UInt128>(1, 5, 9);
        AssertType<BigInteger>(1, 5, 9);
        AssertType<Half>((Half)1, (Half)5, (Half)9);
        AssertType<float>(1, 5, 9);
        AssertType<double>(1, 5, 9);
        AssertType<decimal>(1, 5, 9);
#if NET11_0_OR_GREATER
        AssertType<BFloat16>((BFloat16)1, (BFloat16)5, (BFloat16)9);
        AssertType<Decimal32>((byte)1, (byte)5, (byte)9);
        AssertType<Decimal64>(1, 5, 9);
        AssertType<Decimal128>(1, 5, 9);
#endif
        AssertType('1', '5', '9');
        AssertType((DayOfWeek)1, (DayOfWeek)5, (DayOfWeek)9);
        AssertType(TimeSpan.FromDays(1), TimeSpan.FromDays(5), TimeSpan.FromDays(9));
        AssertType(new TimeOnly(1, 0), new TimeOnly(5, 0), new TimeOnly(9, 0), "05:00");
        AssertType(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 9), "2026-01-05");
        AssertType(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 9, 0, 0, 0, DateTimeKind.Utc), "2026-01-05T00:00");
        AssertType(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 9, 0, 0, 0, TimeSpan.Zero), "2026-01-05T00:00");
        AssertOperators(new Version(1, 0), new Version(5, 0), new Version(9, 0), "5.0");

        static void AssertType<TValue>(TValue low, TValue middle, TValue high, string text = "5")
            where TValue : struct
        {
            AssertOperators(low, middle, high, text);
            AssertOperators<TValue?>(low, middle, high, text);

            // Null is not in a range
            var queryBuilder = new ExpressionQueryBuilder<Box<TValue?>>();
            queryBuilder.AddHandler<TValue?>("value", item => item.Value);
            Assert.Empty(queryBuilder.Build($"value<=\"{text}\" OR value>=\"{text}\" OR value:\"{text}..{text}\"").Apply(new[] { new Box<TValue?>(null) }.AsQueryable()));
        }

        static void AssertOperators<TValue>(TValue low, TValue middle, TValue high, string text)
        {
            var queryBuilder = new ExpressionQueryBuilder<Box<TValue>>();
            queryBuilder.AddHandler<TValue>("value", item => item.Value);
            var items = new[] { new Box<TValue>(low), new Box<TValue>(middle), new Box<TValue>(high) }.AsQueryable();

            AssertQuery($"value:\"{text}\"", middle);
            AssertQuery($"value<>\"{text}\"", low, high);
            AssertQuery($"value<\"{text}\"", low);
            AssertQuery($"value<=\"{text}\"", low, middle);
            AssertQuery($"value>\"{text}\"", high);
            AssertQuery($"value>=\"{text}\"", middle, high);
            AssertQuery($"value:\"{text}..{text}\"", middle);
            AssertQuery($"value:\"*..{text}\"", low, middle);
            AssertQuery($"value:\"{text}..*\"", middle, high);

            void AssertQuery(string query, params TValue[] expected)
            {
                Assert.Equal(expected, queryBuilder.Build(query).Apply(items).Select(item => item.Value));
            }
        }
    }

    [Theory]
    [InlineData("value<5", 1)]
    [InlineData("value>5", 1)]
    [InlineData("value<=5", 0)]
    [InlineData("value>=5", 0)]
    [InlineData("value:5", 0)]
    [InlineData("value:1..5", 0)]
    public void TypeWithSomeOperators_SupportsTheseOperatorsOnly(string query, int expectedCount)
    {
        var queryBuilder = new ExpressionQueryBuilder<Box<PartiallyOrdered>>();
        queryBuilder.AddHandler<PartiallyOrdered>("value", item => item.Value);
        var items = new[] { new Box<PartiallyOrdered>(new PartiallyOrdered(1)), new Box<PartiallyOrdered>(new PartiallyOrdered(9)) }.AsQueryable();

        Assert.Equal(expectedCount, queryBuilder.Build(query).Apply(items).Count());
    }

    [Fact]
    public void TypeWithoutEqualityOperator_ComparesValues()
    {
        AssertEquality(IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.0.2"), "10.0.0.1");
        AssertEquality<IPAddress?>(IPAddress.Parse("10.0.0.1"), null, "10.0.0.1");
        AssertEquality(new WithoutEqualityOperator(1), new WithoutEqualityOperator(2), "1");
        AssertEquality<WithoutEqualityOperator?>(new WithoutEqualityOperator(1), new WithoutEqualityOperator(2), "1");
        AssertEquality<WithoutEqualityOperator?>(new WithoutEqualityOperator(1), null, "1");

        static void AssertEquality<TValue>(TValue equal, TValue different, string text)
        {
            var queryBuilder = new ExpressionQueryBuilder<Box<TValue>>();
            queryBuilder.AddHandler<TValue>("value", item => item.Value);
            var items = new[] { new Box<TValue>(equal), new Box<TValue>(different) }.AsQueryable();

            AssertQuery($"value:{text}", equal);
            AssertQuery($"value={text}", equal);
            AssertQuery($"value<>{text}", different);
            AssertQuery($"NOT value:{text}", different);
            AssertQuery($"-value<>{text}", equal);

            // These types cannot be ordered
            AssertQuery($"value>={text}");

            void AssertQuery(string query, params TValue[] expected)
            {
                Assert.Equal(expected, queryBuilder.Build(query).Apply(items).Select(item => item.Value));
            }
        }
    }

    // LINQ providers translate the operator, so the types that have one keep it
    [Fact]
    public void TypeWithEqualityOperator_UsesTheOperator()
    {
        AssertOperator<bool>("true");
        AssertOperator<bool?>("true");
        AssertOperator<char>("a");
        AssertOperator<int>("1");
        AssertOperator<int?>("1");
        AssertOperator<nint>("1");
        AssertOperator<double>("1");
        AssertOperator<decimal>("1");
        AssertOperator<BigInteger>("1");
        AssertOperator<DayOfWeek>("Friday");
        AssertOperator<DayOfWeek?>("Friday");
        AssertOperator<Guid>("3f2504e0-4f89-11d3-9a0c-0305e82c3301");
        AssertOperator<Guid?>("3f2504e0-4f89-11d3-9a0c-0305e82c3301");
        AssertOperator<DateOnly>("2026-03-18");
        AssertOperator<DateTimeOffset?>("2026-03-18T10:30Z");
        AssertOperator<Version>("1.0");
        AssertOperator<string>("text");

        static void AssertOperator<TValue>(string text)
        {
            var queryBuilder = new ExpressionQueryBuilder<Box<TValue>>();
            queryBuilder.AddHandler<TValue>("value", item => item.Value);
            var body = queryBuilder.Build($"value:\"{text}\"").Predicate!.Body;

            Assert.Equal(ExpressionType.Equal, body.NodeType);
            var equality = (BinaryExpression)body;
            Assert.Equal(typeof(TValue), equality.Left.Type);
            Assert.Equal(typeof(TValue), equality.Right.Type);
        }
    }

    // <> negates the condition of ':', but not the one of a value that cannot be parsed
    [Theory]
    [InlineData("age:abc", 0)]
    [InlineData("age<>abc", 0)]
    [InlineData("age<>1..abc", 0)]
    [InlineData("age<>\"*..*\"", 0)]
    [InlineData("age<abc", 0)]
    [InlineData("guid<>abc", 0)]
    [InlineData("created<>2026-13-01", 0)]
    [InlineData("NOT age:abc", 3)]
    [InlineData("-age<>abc", 3)]
    [InlineData("-guid<>abc", 3)]
    [InlineData("age<>abc OR age:10", 1)]
    [InlineData("age<>10", 2)]
    [InlineData("-age<>10", 1)]
    [InlineData("age<>10..20", 1)]
    public void InvalidValue_MatchesNothing_InBothBuilders(string query, int expectedCount)
    {
        Sample[] items = [new() { Int32Value = 10 }, new() { Int32Value = 20 }, new() { Int32Value = 30 }];

        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.AddHandler<int>("age", item => item.Int32Value);
        expressionQueryBuilder.AddHandler<Guid>("guid", item => item.GuidValue);
        expressionQueryBuilder.AddHandler<DateTime>("created", item => item.DateTimeValue);
        Assert.Equal(expectedCount, expressionQueryBuilder.Build(query).Apply(items.AsQueryable()).Count());

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("age", (item, range) => range.IsInRange(item.Int32Value));
        queryBuilder.AddHandler<Guid>("guid", (item, value) => item.GuidValue == value);
        queryBuilder.AddRangeHandler<DateTime>("created", (item, range) => range.IsInRange(item.DateTimeValue));
        Assert.Equal(expectedCount, items.Count(queryBuilder.Build(query).Evaluate));
    }

    // Registering the handlers of a key in any order keeps working
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotEqualToHandler_ReplacesTheNegation(bool registerNotEqualToFirst)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        if (registerNotEqualToFirst)
        {
            queryBuilder.AddHandler("age", KeyValueOperator.NotEqualTo, value => item => true);
        }

        queryBuilder.AddHandler<int>("age", item => item.Int32Value);
        if (!registerNotEqualToFirst)
        {
            queryBuilder.AddHandler("age", KeyValueOperator.NotEqualTo, value => item => true);
        }

        Assert.Single(queryBuilder.Build("age<>10").Apply(new[] { new Sample { Int32Value = 10 } }.AsQueryable()).ToList());
    }

    [Fact]
    public void OrGroupsCombinedWithAnd_SizeIsProportionalToTheQuery()
    {
        var calls = 0;
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetFreeTextHandler(text =>
        {
            calls++;
            return item => item.StringValue == text;
        });

        var query = queryBuilder.Build(string.Join(' ', Enumerable.Range(0, 100).Select(i => $"(a{i} OR sample)")));

        Assert.Equal(200, calls);
        var visitor = new BinaryExpressionCounter();
        visitor.Visit(query.Predicate);

        // One comparison per term, and one AND or OR between two terms
        Assert.Equal(399, visitor.Count);
        Assert.Single(query.Apply(new[] { new Sample { StringValue = "sample" }, new Sample { StringValue = "a0" } }.AsQueryable()).ToList());
    }

    [Fact]
    public void NestedGroupsWithManyTerms_DepthIsSmall()
    {
        // 100 nested groups of 500 terms: balancing the operands of each group on its own would add up to a depth of 900
        var terms = string.Concat(Enumerable.Repeat("a ", 500));
        var disjunction = string.Concat(Enumerable.Repeat("a OR ", 500));
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetFreeTextHandler(text => item => item.StringValue == text);

        var query = queryBuilder.Build(string.Concat(Enumerable.Repeat($"({terms}({disjunction}", 50)) + "a" + new string(')', 100));

        Assert.True(GetDepth(query.Predicate!.Body) < 250);

        static int GetDepth(Expression expression)
        {
            return expression is BinaryExpression { NodeType: ExpressionType.AndAlso or ExpressionType.OrElse } binary
                ? 1 + Math.Max(GetDepth(binary.Left), GetDepth(binary.Right))
                : 0;
        }
    }

    [Fact]
    public void ManyDisjunctions_BuildsAndApplies()
    {
        // 2^12 disjunctions, only the last of which matches. Combining them pairwise took seconds.
        var query = string.Join(" AND ", Enumerable.Range(0, 12).Select(i => $"(a{i.ToString(CultureInfo.InvariantCulture)} OR sample)"));

        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetFreeTextHandler(value => item => item.StringValue == value);

        var items = new[]
        {
            new Sample { StringValue = "sample" },
            new Sample { StringValue = "a0" },
        }.AsQueryable();
        var result = queryBuilder.Build(query).Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("sample", result[0].StringValue);
    }

    [Fact]
    public void CombinedTerms_ShareTheLambdaParameter()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("int32", item => item.Int32Value);
        queryBuilder.AddHandler("int64", other => other.Int64Value);
        queryBuilder.SetFreeTextHandler(value => text => text.StringValue == value);
        var query = queryBuilder.Build("(int32:1 OR sample) AND NOT int64:2");

        var items = new[]
        {
            new Sample { Int32Value = 1, Int64Value = 1 },
            new Sample { Int32Value = 2, Int64Value = 1, StringValue = "sample" },
            new Sample { Int32Value = 1, Int64Value = 2 },
            new Sample { Int32Value = 2, Int64Value = 1 },
        }.AsQueryable();
        var result = query.Apply(items).ToList();

        Assert.HasCount(2, result);
        Assert.Single(query.Predicate!.Parameters);
    }

    [Theory]
    [InlineData("today", 1)]
    [InlineData("yesterday", 0)]
    public void DateKeyword_OnNullableDateTime_IsSupported(string keyword, int expectedCount)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new ExpressionQueryBuilder<Sample>(timeProvider);
        queryBuilder.AddHandler<DateTime?>("date", item => item.NullableDateTimeValue);

        var items = new[]
        {
            new Sample { NullableDateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) },
            new Sample { NullableDateTimeValue = null },
        }.AsQueryable();

        Assert.HasCount(expectedCount, queryBuilder.Build($"date:{keyword}").Apply(items).ToList());
    }

    [Theory]
    [InlineData("state:or", 1)]
    [InlineData("state:and", 0)]
    public void KeywordDirectlyAfterOperator_IsTheValue(string query, int expectedCount)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("state", item => item.StringValue);
        queryBuilder.SetFreeTextHandler(value => item => true);

        var items = new[]
        {
            new Sample { StringValue = "oregon" },
            new Sample { StringValue = "idaho" },
        }.AsQueryable();

        Assert.HasCount(expectedCount, queryBuilder.Build(query).Apply(items).ToList());
    }

    [Fact]
    public void UnhandledField_FallbackToTextSearch_KeepsOperator()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetFreeTextHandler(value => item => item.StringValue == value);

        var items = new[]
        {
            new Sample { StringValue = "dummy>10" },
            new Sample { StringValue = "dummy:10" },
        }.AsQueryable();
        var result = queryBuilder.Build("dummy>10").Apply(items).ToList();

        Assert.Single(result);
        Assert.Equal("dummy>10", result[0].StringValue);
    }

    [Theory]
    [InlineData("sample", 0)]
    [InlineData("NOT sample", 2)]
    public void TextWithoutTextHandler_OnlyItsNegationMatches(string query, int expectedCount)
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler("int32", item => item.Int32Value);

        var items = new[] { new Sample { Int32Value = 1 }, new Sample { Int32Value = 2 } }.AsQueryable();

        Assert.HasCount(expectedCount, queryBuilder.Build(query).Apply(items).ToList());
    }

    private static ExpressionQueryBuilder<Sample> CreateDateQueryBuilder(DateTimeOffset utcNow)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(utcNow);

        var queryBuilder = new ExpressionQueryBuilder<Sample>(timeProvider);
        queryBuilder.AddHandler<DateTime>("date", item => item.DateTimeValue);
        return queryBuilder;
    }

    [Fact]
    public void Diagnostics_UnknownKeysAndSyntax()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", item => item.Int32Value);
        queryBuilder.AddHandler("custom", KeyValueOperator.LessThan, value => item => item.Int32Value < value.Length);
        queryBuilder.SetFreeTextHandler(text => item => item.StringValue == text);

        var query = queryBuilder.Build("INT32:1 custom<abc other:1 AND");

        Assert.Equal(["UnknownKey[19,24)", "MissingOperand[27,30)"], query.Diagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic.Span}"));
        Assert.NotNull(query.Predicate);
    }

    [Fact]
    public void Diagnostics_UnhandledPropertyHandler_NoUnknownKey()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((name, op, value) => null);

        Assert.Empty(queryBuilder.Build("other:1").Diagnostics);
    }

    [Fact]
    public void Diagnostics_Strict_Throws()
    {
        var queryBuilder = new ExpressionQueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", item => item.Int32Value);
        queryBuilder.Strict = true;

        Assert.Empty(queryBuilder.Build("int32:1").Diagnostics);
        Assert.Empty(queryBuilder.Build("").Diagnostics);
        var exception = Assert.Throws<InvalidQueryException>(() => queryBuilder.Build("int32:1)"));
        Assert.Equal(QueryDiagnosticCode.UnmatchedCloseParenthesis, Assert.Single(exception.Diagnostics).Code);
    }

    private sealed class BinaryExpressionCounter : ExpressionVisitor
    {
        public int Count { get; private set; }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            Count++;
            return base.VisitBinary(node);
        }
    }

    private sealed record Box<TValue>(TValue Value);

    private readonly record struct PartiallyOrdered(int Value)
    {
        public static bool operator <(PartiallyOrdered left, PartiallyOrdered right) => left.Value < right.Value;
        public static bool operator >(PartiallyOrdered left, PartiallyOrdered right) => left.Value > right.Value;

        // Another overload of the same operators
        public static bool operator <(PartiallyOrdered left, int right) => left.Value < right;
        public static bool operator >(PartiallyOrdered left, int right) => left.Value > right;

        public static bool TryParse(string value, IFormatProvider? provider, out PartiallyOrdered result)
        {
            var parsed = int.TryParse(value, provider, out var number);
            result = new PartiallyOrdered(number);
            return parsed;
        }
    }

    private readonly struct WithoutEqualityOperator(int value) : IEquatable<WithoutEqualityOperator>
    {
        private readonly int _value = value;

        public bool Equals(WithoutEqualityOperator other) => _value == other._value;
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is WithoutEqualityOperator other && Equals(other);
        public override int GetHashCode() => _value;

        public static bool TryParse(string value, IFormatProvider? provider, out WithoutEqualityOperator result)
        {
            var parsed = int.TryParse(value, provider, out var number);
            result = new WithoutEqualityOperator(number);
            return parsed;
        }
    }

    private sealed record Person(string FullName, int Age);

    private sealed class Sample
    {
        public int Int32Value { get; set; }
        public long Int64Value { get; set; }
        public string? StringValue { get; set; }
        public int? NullableInt32Value { get; set; }
        public TimeSpan TimeSpanValue { get; set; }
        public DateTime DateTimeValue { get; set; }
        public DateOnly DateOnlyValue { get; set; }
        public DateTime? NullableDateTimeValue { get; set; }
        public DayOfWeek DayOfWeekValue { get; set; }
        public DayOfWeek? NullableDayOfWeekValue { get; set; }
        public Guid GuidValue { get; set; }
    }
}

#pragma warning disable MA0048 // File name must match type name
#region ExpressionQueryBuilder_Customer
internal sealed record Customer(string FullName, string Email, int Age, DateTime CreatedAt);
#endregion

#region ExpressionQueryBuilder_Ticket
internal enum TicketPriority
{
    Low,
    Normal,
    High,
    Critical,
}

internal sealed record Ticket(string Title, TicketPriority Priority);
#endregion
#pragma warning restore MA0048
