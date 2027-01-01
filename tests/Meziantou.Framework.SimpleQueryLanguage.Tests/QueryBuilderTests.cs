using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.SimpleQueryLanguage.Binding;
using Meziantou.Framework.SimpleQueryLanguage.Ranges;
using Meziantou.Framework.SimpleQueryLanguage.Syntax;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.SimpleQueryLanguage.Tests;

public sealed class QueryBuilderTests
{
    [Fact]
    public void ReadmeExample_Usage()
    {
        #region QueryBuilder_Usage
        var queryBuilder = new QueryBuilder<Person>();
        queryBuilder.AddHandler<string>("name", (obj, value) => obj.FullName.Contains(value, StringComparison.OrdinalIgnoreCase));
        queryBuilder.AddRangeHandler<int>("age", (obj, value) => value.IsInRange((int)(DateTime.UtcNow - obj.DateOfBirth).TotalDays / 365));

        var query = queryBuilder.Build("name:john AND age>=18");
        Assert.True(query.Evaluate(new Person("John Doe", new DateTime(2000, 1, 1))));
        Assert.False(query.Evaluate(new Person("Jane Doe", new DateTime(2000, 1, 1))));
        Assert.False(query.Evaluate(new Person("Johnny Doe", DateTime.UtcNow.AddYears(-10))));
        #endregion
    }

    [Fact]
    public void Query_DocumentationExample()
    {
        #region Query_Evaluate
        var queryBuilder = new QueryBuilder<Person>();
        queryBuilder.AddHandler<string>("name", (obj, value) => obj.FullName.Contains(value, StringComparison.OrdinalIgnoreCase));
        var query = queryBuilder.Build("name:john");
        Assert.True(query.Evaluate(new Person("John Doe", new DateTime(2000, 1, 1))));
        #endregion
    }

    [Fact]
    public void QueryBuilder_DocumentationExample()
    {
        #region QueryBuilder_Build
        var queryBuilder = new QueryBuilder<Person>();
        queryBuilder.AddHandler<string>("name", (obj, value) => obj.FullName.Contains(value, StringComparison.OrdinalIgnoreCase));
        queryBuilder.AddRangeHandler<int>("age", (obj, range) => range.IsInRange((int)(DateTime.UtcNow - obj.DateOfBirth).TotalDays / 365));
        var query = queryBuilder.Build("name:john AND age>=21");
        Assert.True(query.Evaluate(new Person("John Doe", new DateTime(2000, 1, 1))));
        Assert.False(query.Evaluate(new Person("Jane Doe", new DateTime(2000, 1, 1))));
        #endregion
    }

    [Fact]
    public void Documentation_GettingStarted()
    {
        #region QueryBuilder_GettingStarted
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.AddHandler("author", (issue, value) => issue.Author.Equals(value, StringComparison.OrdinalIgnoreCase));
        queryBuilder.AddHandler("is", "open", issue => issue.IsOpen);
        queryBuilder.AddHandler("is", "closed", issue => !issue.IsOpen);
        queryBuilder.AddRangeHandler<int>("comments", (issue, range) => range.IsInRange(issue.Comments));
        queryBuilder.SetTextFilterHandler((issue, text) => issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

        var issues = new[]
        {
            new Issue("Crash on startup", "alice", IsOpen: true, Comments: 5, new DateTime(2026, 1, 10)),
            new Issue("Crash when saving", "bob", IsOpen: true, Comments: 0, new DateTime(2026, 2, 3)),
            new Issue("Typo in the readme", "alice", IsOpen: false, Comments: 1, new DateTime(2026, 3, 15)),
        };

        var query = queryBuilder.Build("is:open author:alice crash");
        Assert.Equal(["Crash on startup"], issues.Where(query.Evaluate).Select(issue => issue.Title));
        #endregion
    }

    [Fact]
    public void Documentation_Syntax()
    {
        #region QueryBuilder_Syntax
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.AddHandler("author", (issue, value) => issue.Author.Equals(value, StringComparison.OrdinalIgnoreCase));
        queryBuilder.AddHandler("is", "open", issue => issue.IsOpen);
        queryBuilder.AddHandler("is", "closed", issue => !issue.IsOpen);
        queryBuilder.AddRangeHandler<int>("comments", (issue, range) => range.IsInRange(issue.Comments));
        queryBuilder.AddRangeHandler<DateTime>("created", (issue, range) => range.IsInRange(issue.CreatedAt));
        queryBuilder.SetTextFilterHandler((issue, text) => issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

        var issues = new[]
        {
            new Issue("Crash on startup", "alice", IsOpen: true, Comments: 5, new DateTime(2026, 1, 10)),
            new Issue("Crash when saving", "bob", IsOpen: true, Comments: 0, new DateTime(2026, 2, 3)),
            new Issue("Typo in the readme", "alice", IsOpen: false, Comments: 1, new DateTime(2026, 3, 15)),
        };

        string[] Search(string query) => [.. issues.Where(queryBuilder.Build(query).Evaluate).Select(issue => issue.Title)];

        // Key-value terms
        Assert.Equal(["Crash on startup", "Typo in the readme"], Search("author:alice"));
        Assert.Equal(["Crash on startup", "Typo in the readme"], Search("Author=ALICE"));
        Assert.Equal(["Crash when saving"], Search("author<>alice"));

        // Free text, and quotes for text with spaces
        Assert.Equal(["Crash on startup", "Crash when saving"], Search("crash"));
        Assert.Equal(["Crash when saving"], Search("\"when saving\""));

        // Terms separated by spaces must all match
        Assert.Equal(["Crash when saving"], Search("crash author:bob"));

        // NOT, -, OR and parentheses
        Assert.Equal(["Crash when saving"], Search("NOT author:alice"));
        Assert.Equal(["Crash when saving"], Search("-author:alice"));
        Assert.Equal(["Crash when saving", "Typo in the readme"], Search("author:bob OR is:closed"));
        Assert.Equal(["Crash on startup"], Search("is:open AND (author:alice OR comments>3)"));

        // AND binds tighter than OR: this is author:bob OR (is:closed AND comments:0)
        Assert.Equal(["Crash when saving"], Search("author:bob OR is:closed AND comments:0"));

        // Comparisons and ranges, bounds included
        Assert.Equal(["Crash on startup", "Typo in the readme"], Search("comments>=1"));
        Assert.Equal(["Crash on startup", "Typo in the readme"], Search("comments:1..5"));
        Assert.Equal(["Crash when saving", "Typo in the readme"], Search("comments:*..1"));
        Assert.Equal(["Crash when saving", "Typo in the readme"], Search("created:2026-02-01..2026-03-31"));
        Assert.Equal(["Crash on startup"], Search("created<2026-02-01"));
        #endregion
    }

    [Fact]
    public void Documentation_RelativeDates()
    {
        #region QueryBuilder_RelativeDates
        // Wednesday, March 18, 2026
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 10, 0, 0, TimeSpan.Zero));
        var queryBuilder = new QueryBuilder<Issue>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("created", (issue, range) => range.IsInRange(issue.CreatedAt));

        var issues = new[]
        {
            new Issue("Monday", "alice", IsOpen: true, Comments: 0, new DateTime(2026, 3, 16, 9, 0, 0, DateTimeKind.Utc)),
            new Issue("March 1", "alice", IsOpen: true, Comments: 0, new DateTime(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc)),
            new Issue("February 20", "alice", IsOpen: true, Comments: 0, new DateTime(2026, 2, 20, 9, 0, 0, DateTimeKind.Utc)),
            new Issue("New Year's Eve", "alice", IsOpen: true, Comments: 0, new DateTime(2025, 12, 31, 9, 0, 0, DateTimeKind.Utc)),
        };

        string[] Search(string query) => [.. issues.Where(queryBuilder.Build(query).Evaluate).Select(issue => issue.Title)];

        // Weeks start on Monday
        Assert.Equal(["Monday"], Search("created:this_week"));
        Assert.Equal(["Monday", "March 1"], Search("created:\"this month\""));
        Assert.Equal(["February 20"], Search("created:last_month"));
        Assert.Equal(["New Year's Eve"], Search("created:last_year"));

        // @today is the start of the current day in UTC
        Assert.Equal(["Monday"], Search("created>=@today-1w"));
        Assert.Equal(["March 1", "February 20"], Search("created:@today-4w..@today-2w"));
        #endregion
    }

    [Fact]
    public void Documentation_CustomParser()
    {
        #region QueryBuilder_CustomParser
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.AddRangeHandler<int>(
            "comments",
            (issue, range) => range.IsInRange(issue.Comments),
            (string value, out int result) =>
            {
                if (value.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    result = 0;
                    return true;
                }

                return int.TryParse(value, CultureInfo.InvariantCulture, out result);
            });

        var issue = new Issue("Crash when saving", "bob", IsOpen: true, Comments: 0, new DateTime(2026, 2, 3));
        Assert.True(queryBuilder.Build("comments:none").Evaluate(issue));
        Assert.True(queryBuilder.Build("comments:none..2").Evaluate(issue));
        Assert.False(queryBuilder.Build("comments>none").Evaluate(issue));
        #endregion
    }

    [Fact]
    public void Documentation_UnhandledProperty()
    {
        #region QueryBuilder_UnhandledProperty
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.SetTextFilterHandler((issue, text) => issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

        var item = new Issue("Support label:bug in the search", "alice", IsOpen: true, Comments: 0, new DateTime(2026, 1, 10));

        // A key without a handler is searched as free text
        Assert.True(queryBuilder.Build("label:bug").Evaluate(item));

        // Unless an unhandled property handler decides
        queryBuilder.SetUnhandledPropertyHandler((issue, propertyName, op, value) => false);
        Assert.False(queryBuilder.Build("label:bug").Evaluate(item));
        #endregion
    }

    [Fact]
    public void Documentation_UntrustedInput()
    {
        #region QueryBuilder_UntrustedInput
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.SetTextFilterHandler((issue, text) => issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

        var userInput = new string('(', 100_000) + "crash";

        Query<Issue>? query;
        try
        {
            query = queryBuilder.Build(userInput);
        }
        catch (QueryTooComplexException)
        {
            query = null; // Tell the user to simplify the query
        }

        Assert.Null(query);
        #endregion
    }

    [Fact]
    public void FieldEquals_Byte()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<byte>("id", (obj, value) => obj.ByteValue == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { ByteValue = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_SByte()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<sbyte>("field", (obj, value) => obj.SByteValue == value);
        queryBuilder.SetTextFilterHandler((obj, value) => throw new Exception($"Unexpected text query '{value}'"));
        var query = queryBuilder.Build("field:\"-10\"");
        Assert.True(query.Evaluate(new() { SByteValue = -10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Int16()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<short>("id", (obj, value) => obj.Int16Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { Int16Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_UInt16()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<ushort>("id", (obj, value) => obj.UInt16Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { UInt16Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Int32()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("id", (obj, value) => obj.Int32Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { Int32Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_UInt32()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<uint>("id", (obj, value) => obj.UInt32Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { UInt32Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Int64()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<long>("id", (obj, value) => obj.Int64Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { Int64Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_UInt64()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<ulong>("id", (obj, value) => obj.UInt64Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { UInt64Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Int128()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<Int128>("id", (obj, value) => obj.Int128Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { Int128Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_UInt128()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<UInt128>("id", (obj, value) => obj.UInt128Value == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { UInt128Value = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_BigInteger()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<BigInteger>("id", (obj, value) => obj.BigIntegerValue == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { BigIntegerValue = 10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Half()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<Half>("id", (obj, value) => obj.HalfValue == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { HalfValue = (Half)10 }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Single()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<float>("id", (obj, value) => obj.SingleValue == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { SingleValue = 10f }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Double()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<double>("id", (obj, value) => obj.DoubleValue == value);
        var query = queryBuilder.Build("id:10");
        Assert.True(query.Evaluate(new() { DoubleValue = 10f }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_Decimal()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<decimal>("id", (obj, value) => obj.DecimalValue == value);
        var query = queryBuilder.Build("id:10.2");
        Assert.True(query.Evaluate(new() { DecimalValue = 10.2m }));
        Assert.False(query.Evaluate(new()));
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void FieldEquals_Ieee754Types()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<BFloat16>("bfloat16", (obj, value) => obj.DoubleValue == (double)value);
        queryBuilder.AddHandler<Decimal32>("decimal32", (obj, value) => obj.DecimalValue == (decimal)value);
        queryBuilder.AddHandler<Decimal64>("decimal64", (obj, value) => obj.DecimalValue == (decimal)value);
        queryBuilder.AddRangeHandler<Decimal128>("decimal128", (obj, range) => range.IsInRange((Decimal128)obj.DecimalValue));

        Assert.True(queryBuilder.Build("bfloat16:1.5").Evaluate(new() { DoubleValue = 1.5 }));
        Assert.True(queryBuilder.Build("decimal32:10.2").Evaluate(new() { DecimalValue = 10.2m }));
        Assert.True(queryBuilder.Build("decimal64:1,000.25").Evaluate(new() { DecimalValue = 1000.25m }));
        Assert.True(queryBuilder.Build("decimal64:1.5e3").Evaluate(new() { DecimalValue = 1500m }));
        Assert.True(queryBuilder.Build("decimal128>=10.1").Evaluate(new() { DecimalValue = 10.2m }));
        Assert.False(queryBuilder.Build("decimal128<10.1").Evaluate(new() { DecimalValue = 10.2m }));
        Assert.True(queryBuilder.Build("decimal128:10..11").Evaluate(new() { DecimalValue = 10.2m }));
        Assert.False(queryBuilder.Build("decimal64:abc").Evaluate(new() { DecimalValue = 10.2m }));
    }
#endif

    [Fact]
    public void FieldEquals_DateTimeOffset()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<DateTimeOffset>("id", (obj, value) => obj.DateTimeOffsetValue == value);
        var query = queryBuilder.Build("id:2022-01-01");
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_DateTime()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<DateTime>("id", (obj, value) => obj.DateTimeValue == value);
        var query = queryBuilder.Build("id:2022-01-01");
        Assert.True(query.Evaluate(new() { DateTimeValue = new DateTime(2022, 1, 1, 0, 0, 0) }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_DateOnly()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<DateOnly>("id", (obj, value) => obj.DateOnlyValue == value);
        var query = queryBuilder.Build("id:2022-01-01");
        Assert.True(query.Evaluate(new() { DateOnlyValue = DateOnly.FromDateTime(new DateTime(2022, 1, 1, 0, 0, 0)) }));
        Assert.False(query.Evaluate(new()));
    }

    [Fact]
    public void FieldEquals_QuotedString()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("id", (obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("id:\"sample query\"");
        Assert.True(query.Evaluate(new() { StringValue = "sample query" }));
        Assert.False(query.Evaluate(new() { StringValue = "Another value" }));
    }

    [Fact]
    public void FieldEquals_DateTime_Today()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 1, 1, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:today");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_Yesterday()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 1, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:Yesterday");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_ThisWeek()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 1, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"this week\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 27, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 2, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 26, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 3, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_ThisMonth()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 1, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"this month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_ThisMonth_LeapYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2020, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"this month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 2, 29, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 3, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_ThisMonth_NonLeapYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"this month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 28, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 3, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_LastMonth()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"last month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_LastMonth_LeapYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2020, 3, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"last month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 2, 29, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2020, 3, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_LastMonth_NonLeapYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 3, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"last month\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 2, 28, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 3, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_ThisYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2022, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"This Year\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateTime_LastYear()
    {
        var queryBuilder = CreateDateTimeOffsetRangeQueryBuilder(new DateTimeOffset(2023, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"last Year\"");

        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
        Assert.True(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(query.Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldEquals_DateOnly_LastYear()
    {
        var queryBuilder = CreateDateOnlyRangeQueryBuilder(new DateTimeOffset(2023, 2, 2, 10, 0, 0, TimeSpan.Zero));
        var query = queryBuilder.Build("date:\"last Year\"");

        Assert.True(query.Evaluate(new() { DateOnlyValue = DateOnly.FromDateTime(new DateTime(2022, 1, 1, 0, 0, 0)) }));
        Assert.True(query.Evaluate(new() { DateOnlyValue = DateOnly.FromDateTime(new DateTime(2022, 12, 31, 23, 59, 59)) }));
        Assert.False(query.Evaluate(new() { DateOnlyValue = DateOnly.FromDateTime(new DateTime(2021, 12, 31, 23, 59, 59)) }));
        Assert.False(query.Evaluate(new() { DateOnlyValue = DateOnly.FromDateTime(new DateTime(2023, 1, 1, 0, 0, 0)) }));
    }

    [Fact]
    public void FieldRange_SingleValue()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("field", (obj, range) => range.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("field:10");
        Assert.True(query.Evaluate(new() { Int32Value = 10 }));
        Assert.False(query.Evaluate(new() { Int32Value = 9 }));
    }

    [Fact]
    public void FieldRange_InvalidRange()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("field", (obj, range) => range.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("field:test");
        Assert.False(query.Evaluate(new() { Int32Value = 9 }));
    }

    [Fact]
    public void FieldEquals_UnquotedString()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("id", (obj, value) => obj.StringValue == value);
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => throw new NotSupportedException());
        queryBuilder.SetTextFilterHandler((obj, value) => throw new NotSupportedException());
        var query = queryBuilder.Build("id:sample query");

        Assert.Throws<NotSupportedException>(() => query.Evaluate(new() { StringValue = "sample" }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void FieldRange_Int32_Contains_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id:1..10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void FieldRange_Int32_Contains_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id:1..10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(int.MaxValue)]
    public void FieldRange_Int32_GreaterThanOrEqual_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id>=10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(int.MinValue)]
    public void FieldRange_Int32_GreaterThanOrEqual_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id>=10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(int.MaxValue)]
    public void FieldRange_Int32_GreaterThan_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id>10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(int.MinValue)]
    public void FieldRange_Int32_GreaterThan_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id>10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(9)]
    [InlineData(int.MinValue)]
    public void FieldRange_Int32_LessThanOrEqual_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<=10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(int.MaxValue)]
    public void FieldRange_Int32_LessThanOrEqual_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<=10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(int.MinValue)]
    public void FieldRange_Int32_LessThan_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(-11, true)]
    [InlineData(-10, false)]
    [InlineData(-9, false)]
    public void FieldRange_Int32_LessThan_NegativeValue(int value, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("amount", (obj, range) => range.IsInRange(obj.Int32Value));

        var query = queryBuilder.Build("amount<-10");

        Assert.Equal(expectedResult, query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(int.MaxValue)]
    public void FieldRange_Int32_LessThan_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(9)]
    [InlineData(int.MinValue)]
    public void FieldRange_Int32_NotEqual_True(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<>10");
        Assert.True(query.Evaluate(new() { Int32Value = value }));
    }

    [Theory]
    [InlineData(10)]
    public void FieldRange_Int32_NotEqual_False(int value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("id", (obj, value) => value.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build("id<>10");
        Assert.False(query.Evaluate(new() { Int32Value = value }));
    }

    [Fact]
    public void FieldRange_DateTimeOffset_Contains()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTimeOffset>("date", (obj, value) => value.IsInRange(obj.DateTimeOffsetValue));
        Assert.True(queryBuilder.Build("date:2022-01-01..2022-01-31").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 01, 00, 00, 00, TimeSpan.Zero) }));
        Assert.True(queryBuilder.Build("date:2022-01-01..2022-01-31").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 30, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01..2022-01-31").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01..2022-01-31").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 02, 01, 00, 00, 00, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldRange_DateTimeOffset_WithDateTime_Contains()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTimeOffset>("date", (obj, value) => value.IsInRange(obj.DateTimeOffsetValue));
        Assert.True(queryBuilder.Build("date:2022-01-01T00:00:00..2022-01-31T23:59:59").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 01, 00, 00, 00, TimeSpan.Zero) }));
        Assert.True(queryBuilder.Build("date:2022-01-01T00:00:00..2022-01-31T23:59:59").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01T00:00:00..2022-01-31T23:59:59").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01T00:00:00..2022-01-31T23:59:59").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 02, 01, 00, 00, 00, TimeSpan.Zero) }));
    }

    [Fact]
    public void FieldRange_DateTimeOffset_WithDateTime2_Contains()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTimeOffset>("date", (obj, value) => value.IsInRange(obj.DateTimeOffsetValue));
        Assert.True(queryBuilder.Build("date:2022-01-01T00:00:00Z..2022-01-31T23:59:59Z").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 01, 00, 00, 00, TimeSpan.Zero) }));
        Assert.True(queryBuilder.Build("date:2022-01-01T00:00:00Z..2022-01-31T23:59:59Z").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 01, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01T00:00:00Z..2022-01-31T23:59:59Z").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2021, 12, 31, 23, 59, 59, TimeSpan.Zero) }));
        Assert.False(queryBuilder.Build("date:2022-01-01T00:00:00Z..2022-01-31T23:59:59Z").Evaluate(new() { DateTimeOffsetValue = new DateTimeOffset(2022, 02, 01, 00, 00, 00, TimeSpan.Zero) }));
    }

    [Fact]
    public void EnumFilter()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<DayOfWeek>("date", (obj, value) => obj.DayOfWeekValue == value);
        Assert.True(queryBuilder.Build("date:monday").Evaluate(new() { DayOfWeekValue = DayOfWeek.Monday }));
        Assert.False(queryBuilder.Build("date:monday").Evaluate(new() { DayOfWeekValue = DayOfWeek.Tuesday }));
    }

    [Fact]
    public void KeyAndValueMatch()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", "value", (obj) => obj.Int32Value == 1);
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => throw new NotSupportedException());
        Assert.True(queryBuilder.Build("a:value").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a:value").Evaluate(new() { Int32Value = 2 }));

        Assert.Throws<NotSupportedException>(() => queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndValueMatch2()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", "0", (obj) => true);
        queryBuilder.AddHandler<int>("a", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => throw new NotSupportedException());
        Assert.True(queryBuilder.Build("a:0").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a:2").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndValueMatch3()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", "value", (obj, value) => obj.Int32Value == 1);
        Assert.True(queryBuilder.Build("a=value").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:value").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndOperatorAndValueMatch()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("a", (obj, op, value) => op == KeyValueOperator.EqualTo && obj.Int32Value == value);
        Assert.True(queryBuilder.Build("a=1").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a<>2").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a=invalid").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndOperatorAndValueMatch2()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", "1", (obj, op) => op == KeyValueOperator.EqualTo && obj.Int32Value == 1);
        Assert.True(queryBuilder.Build("a=1").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a<>2").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndOperatorAndValueMatch3()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", "1", (obj, op) => op == KeyValueOperator.EqualTo && obj.Int32Value == 1);
        Assert.True(queryBuilder.Build("a=1").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a<>2").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void KeyAndOperatorMatch()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("a", (obj, op, value) => op == KeyValueOperator.EqualTo && obj.Int32Value == 1);
        Assert.True(queryBuilder.Build("a=1").Evaluate(new() { Int32Value = 1 }));
        Assert.True(queryBuilder.Build("a:1").Evaluate(new() { Int32Value = 1 }));
        Assert.False(queryBuilder.Build("a<>2").Evaluate(new() { Int32Value = 1 }));
    }

    [Fact]
    public void UnhandledField_FallbackToTextSearch()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue?.Contains(value, StringComparison.OrdinalIgnoreCase) == true);
        var query = queryBuilder.Build("dummy:10");
        Assert.True(query.Evaluate(new() { StringValue = "dummy:10" }));
        Assert.False(query.Evaluate(new() { StringValue = "Another value" }));
    }

    [Fact]
    public void UnhandledField_UseHandler()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => throw new NotSupportedException());
        var query = queryBuilder.Build("dummy:10");

        Assert.Throws<NotSupportedException>(() => query.Evaluate(new() { StringValue = "dummy:10" }));
    }

    [Theory]
    [InlineData("dummy:10", true)]
    [InlineData("-dummy:10", false)]
    [InlineData("NOT dummy:10", false)]
    public void UnhandledField_HandlerRespectsNegation(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => true);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample()));
    }

    [Theory]
    [InlineData("size:medium", true)]
    [InlineData("size>small", true)]
    [InlineData("size>large", false)]
    [InlineData("size>=medium", true)]
    [InlineData("size<large", true)]
    [InlineData("size<=small", false)]
    public void RangeHandler_UsesCustomParserForComparisonOperators(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("size", (obj, range) => range.IsInRange(obj.Int32Value), TryParseSize);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { Int32Value = 2 }));

        static bool TryParseSize(string value, out int result)
        {
            result = value switch
            {
                "small" => 1,
                "medium" => 2,
                "large" => 3,
                _ => 0,
            };

            return result is not 0;
        }
    }

    [Fact]
    public void Build_NullQuery_ThrowsArgumentNullException()
    {
        var queryBuilder = new QueryBuilder<Sample>();

        var exception = Assert.Throws<ArgumentNullException>(() => queryBuilder.Build(query: null!));
        Assert.Equal("query", exception.ParamName);
    }

    [Theory]
    [InlineData("today")]
    [InlineData("yesterday")]
    [InlineData("this week")]
    [InlineData("this month")]
    [InlineData("last month")]
    [InlineData("this year")]
    [InlineData("last year")]
    [InlineData("this_week")]
    [InlineData("@today")]
    [InlineData("@today-1d")]
    public void DateKeyword_OnNonDateHandler_DoesNotMatch(string keyword)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("age", (obj, range) => range.IsInRange(obj.Int32Value));
        var query = queryBuilder.Build($"age:\"{keyword}\"");

        Assert.False(query.Evaluate(new Sample { Int32Value = 42 }));
    }

    // 2026-03-15 is a Sunday, so "this week" is 2026-03-09..2026-03-16
    [Theory]
    [InlineData("today", true)]
    [InlineData("yesterday", false)]
    [InlineData("this week", true)]
    [InlineData("this month", true)]
    [InlineData("last month", false)]
    [InlineData("this year", true)]
    [InlineData("last year", false)]
    public void DateKeyword_OnDateTimeHandler_IsSupported(string keyword, bool expectedResult)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var query = queryBuilder.Build($"date:\"{keyword}\"");

        Assert.Equal(expectedResult, query.Evaluate(new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) }));
    }

    // 2026-03-15 is a Sunday, so "this week" is 2026-03-09..2026-03-16
    [Theory]
    [InlineData("this_week", true)]
    [InlineData("this_month", true)]
    [InlineData("last_month", false)]
    [InlineData("this_year", true)]
    [InlineData("last_year", false)]
    [InlineData("THIS_Week", true)]
    [InlineData("\"this_month\"", true)]
    [InlineData("this__week", false)]
    [InlineData("this-week", false)]
    public void DateKeyword_UnderscoreForm_IsSupportedWithoutQuotes(string keyword, bool expectedResult)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var query = queryBuilder.Build($"date:{keyword}");

        Assert.Equal(expectedResult, query.Evaluate(new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) }));
    }

    // Now is 2026-03-15 12:00 UTC, so @today is 2026-03-15 00:00 and @today-1w is 2026-03-08 00:00
    [Theory]
    [InlineData("date>@today-1w", "2026-03-10T00:00:00Z", true)]
    [InlineData("date>@today-1w", "2026-03-07T23:00:00Z", false)]
    [InlineData("date>=@today-7d", "2026-03-08T00:00:00Z", true)]
    [InlineData("date>@today-7d", "2026-03-08T00:00:00Z", false)]
    [InlineData("date<@today", "2026-03-14T23:00:00Z", true)]
    [InlineData("date<@today", "2026-03-15T01:00:00Z", false)]
    [InlineData("date>=@today+1d", "2026-03-16T08:00:00Z", true)]
    [InlineData("date>=@today+2w", "2026-03-16T08:00:00Z", false)]
    [InlineData("date:@today", "2026-03-15T00:00:00Z", true)]
    [InlineData("date<>@today", "2026-03-15T00:00:00Z", false)]
    [InlineData("date:@today-1w..@today", "2026-03-10T00:00:00Z", true)]
    [InlineData("date:@today-1w..@today", "2026-03-15T08:00:00Z", false)]
    [InlineData("date:@today-1w..*", "2026-03-15T08:00:00Z", true)]
    [InlineData("date>@TODAY-1W", "2026-03-10T00:00:00Z", true)]
    [InlineData("date>@today-10d", "2026-03-10T00:00:00Z", true)]
    [InlineData("date>@today-1m", "2026-03-10T00:00:00Z", false)]
    [InlineData("date>@today-w", "2026-03-10T00:00:00Z", false)]
    [InlineData("date>@today1d", "2026-03-10T00:00:00Z", false)]
    [InlineData("date>@today--1d", "2026-03-10T00:00:00Z", false)]
    [InlineData("date>@yesterday", "2026-03-10T00:00:00Z", false)]
    [InlineData("date>@today-2147483647w", "2026-03-10T00:00:00Z", false)]
    [InlineData("date<@today+2147483647d", "2026-03-10T00:00:00Z", false)]
    public void RelativeDate_OnDateTimeHandler(string query, string date, bool expectedResult)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var value = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = value }));
    }

    // A date without a time is the whole day, in UTC
    [Theory]
    [InlineData("date:2026-01-31", "2026-01-31T10:00:00Z", true)]
    [InlineData("date:2026-01-31", "2026-01-31T00:00:00Z", true)]
    [InlineData("date:2026-01-31", "2026-01-31T23:59:59.9999999Z", true)]
    [InlineData("date:2026-01-31", "2026-02-01T00:00:00Z", false)]
    [InlineData("date:2026-01-31", "2026-01-30T23:59:59Z", false)]
    [InlineData("date<>2026-01-31", "2026-01-31T10:00:00Z", false)]
    [InlineData("date<>2026-01-31", "2026-02-01T00:00:00Z", true)]
    [InlineData("date:2026-01-01..2026-01-31", "2026-01-31T10:00:00Z", true)]
    [InlineData("date:2026-01-01..2026-01-31", "2026-01-01T00:00:00Z", true)]
    [InlineData("date:2026-01-01..2026-01-31", "2025-12-31T23:59:59Z", false)]
    [InlineData("date:2026-01-01..2026-01-31", "2026-02-01T00:00:00Z", false)]
    [InlineData("date:*..2026-01-31", "2026-01-31T10:00:00Z", true)]
    [InlineData("date:*..2026-01-31", "2026-02-01T00:00:00Z", false)]
    [InlineData("date:2026-01-31..*", "2026-01-31T00:00:00Z", true)]
    [InlineData("date:2026-01-31..*", "2026-01-30T23:59:59Z", false)]
    [InlineData("date<=2026-01-31", "2026-01-31T10:00:00Z", true)]
    [InlineData("date<=2026-01-31", "2026-02-01T00:00:00Z", false)]
    [InlineData("date<2026-01-31", "2026-01-31T00:00:00Z", false)]
    [InlineData("date<2026-01-31", "2026-01-30T23:59:59Z", true)]
    [InlineData("date>2026-01-31", "2026-01-31T10:00:00Z", false)]
    [InlineData("date>2026-01-31", "2026-02-01T00:00:00Z", true)]
    [InlineData("date>=2026-01-31", "2026-01-31T00:00:00Z", true)]
    [InlineData("date>=2026-01-31", "2026-01-30T23:59:59Z", false)]
    [InlineData("date:01/31/2026", "2026-01-31T10:00:00Z", true)]
    [InlineData("date:9999-12-31", "9999-12-31T23:59:59.9999999Z", true)]
    [InlineData("date<=9999-12-31", "9999-12-31T23:59:59.9999999Z", true)]
    [InlineData("date>9999-12-31", "9999-12-31T23:59:59.9999999Z", false)]
    public void Date_WithoutTime_IsTheWholeDay(string query, string date, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var value = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = value }));
    }

    // A value with a time, or an offset, is an instant
    [Theory]
    [InlineData("date:2026-01-31T00:00", "2026-01-31T10:00:00Z", false)]
    [InlineData("date:2026-01-31T00:00", "2026-01-31T00:00:00Z", true)]
    [InlineData("date:2026-01-01..2026-01-31T00:00:00Z", "2026-01-31T10:00:00Z", false)]
    [InlineData("date<=2026-01-31T10:00", "2026-01-31T10:00:00Z", true)]
    [InlineData("date<=2026-01-31T10:00", "2026-01-31T10:00:01Z", false)]
    [InlineData("date>2026-01-31T10:00", "2026-01-31T10:00:01Z", true)]
    [InlineData("date<=@today", "2026-03-15T08:00:00Z", false)]
    public void Date_WithTime_IsAnInstant(string query, string date, bool expectedResult)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var value = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = value }));
    }

    [Fact]
    public void Date_WithoutTime_IsTheWholeDay_ForEveryDateType()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTimeOffset>("offset", (obj, range) => range.IsInRange(obj.DateTimeOffsetValue));
        queryBuilder.AddRangeHandler<DateTime?>("nullable", (obj, range) => range.IsInRange(obj.NullableDateTimeValue));
        queryBuilder.AddRangeHandler<DateOnly>("dateonly", (obj, range) => range.IsInRange(obj.DateOnlyValue));

        var sample = new Sample
        {
            DateTimeOffsetValue = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.FromHours(2)),
            NullableDateTimeValue = new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Utc),
            DateOnlyValue = new DateOnly(2026, 1, 31),
        };

        Assert.True(queryBuilder.Build("offset:2026-01-31").Evaluate(sample));
        Assert.True(queryBuilder.Build("offset<=2026-01-31").Evaluate(sample));
        Assert.False(queryBuilder.Build("offset>2026-01-31").Evaluate(sample));
        Assert.False(queryBuilder.Build("offset:2026-01-31T00:00:00+02:00").Evaluate(sample));
        Assert.True(queryBuilder.Build("nullable:2026-01-01..2026-01-31").Evaluate(sample));
        Assert.True(queryBuilder.Build("nullable<=2026-01-31").Evaluate(sample));
        Assert.True(queryBuilder.Build("dateonly:2026-01-31").Evaluate(sample));
        Assert.True(queryBuilder.Build("dateonly<=2026-01-31").Evaluate(sample));
        Assert.False(queryBuilder.Build("dateonly>2026-01-31").Evaluate(sample));
    }

    [Fact]
    public void RelativeDate_SupportsEveryDateType()
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateOnly>("dateonly", (obj, range) => range.IsInRange(obj.DateOnlyValue));
        queryBuilder.AddRangeHandler<DateTimeOffset>("offset", (obj, range) => range.IsInRange(obj.DateTimeOffsetValue));
        queryBuilder.AddRangeHandler<DateTime?>("nullable", (obj, range) => range.IsInRange(obj.NullableDateTimeValue));
        queryBuilder.AddHandler<DateTime>("equals", (obj, value) => obj.DateTimeValue == value);

        var sample = new Sample
        {
            DateOnlyValue = new DateOnly(2026, 3, 14),
            DateTimeOffsetValue = new DateTimeOffset(2026, 3, 14, 23, 0, 0, TimeSpan.Zero),
            NullableDateTimeValue = new DateTime(2026, 3, 14, 23, 0, 0, DateTimeKind.Utc),
            DateTimeValue = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
        };

        Assert.True(queryBuilder.Build("dateonly:@today-1d").Evaluate(sample));
        Assert.False(queryBuilder.Build("dateonly>@today-1d").Evaluate(sample));
        Assert.True(queryBuilder.Build("offset:@today-1d..@today").Evaluate(sample));
        Assert.True(queryBuilder.Build("nullable>=@today-1d").Evaluate(sample));
        Assert.True(queryBuilder.Build("equals:@today-1d").Evaluate(sample));
    }

    [Fact]
    public void Documentation_TimeZone()
    {
        #region QueryBuilder_TimeZone
        // 7 PM on March 17 for a user in UTC-8, but already March 18 in UTC
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 3, 0, 0, TimeSpan.Zero));
        var userTimeZone = TimeZoneInfo.CreateCustomTimeZone("UTC-8", TimeSpan.FromHours(-8), "UTC-8", "UTC-8");
        var queryBuilder = new QueryBuilder<Issue>(timeProvider, userTimeZone);
        queryBuilder.AddRangeHandler<DateTime>("created", (issue, range) => range.IsInRange(issue.CreatedAt));

        var issue = new Issue("Morning", "alice", IsOpen: true, Comments: 0, new DateTime(2026, 3, 17, 17, 0, 0, DateTimeKind.Utc));

        // Day boundaries are midnight in the user's time zone: today is March 17, from 08:00 UTC to March 18 08:00 UTC
        Assert.True(queryBuilder.Build("created:today").Evaluate(issue));
        Assert.True(queryBuilder.Build("created>=@today").Evaluate(issue));
        Assert.False(new QueryBuilder<Issue>(timeProvider).Build("created:today").Evaluate(issue));
        #endregion
    }

    [Theory]
    [InlineData("date:today", "2026-03-17T08:00:00Z", true)]
    [InlineData("date:today", "2026-03-17T07:59:59Z", false)]
    [InlineData("date:today", "2026-03-18T07:59:59Z", true)]
    [InlineData("date:today", "2026-03-18T08:00:00Z", false)]
    [InlineData("date:yesterday", "2026-03-16T08:00:00Z", true)]
    [InlineData("date:yesterday", "2026-03-17T08:00:00Z", false)]
    [InlineData("date:this_week", "2026-03-16T08:00:00Z", true)]
    [InlineData("date:this_week", "2026-03-16T07:59:59Z", false)]
    [InlineData("date:this_month", "2026-03-01T08:00:00Z", true)]
    [InlineData("date:this_month", "2026-03-01T07:59:59Z", false)]
    [InlineData("date:last_month", "2026-03-01T07:59:59Z", true)]
    [InlineData("date:this_year", "2026-01-01T08:00:00Z", true)]
    [InlineData("date:last_year", "2026-01-01T07:59:59Z", true)]
    [InlineData("date>=@today-1d", "2026-03-16T08:00:00Z", true)]
    [InlineData("date>=@today-1d", "2026-03-16T07:59:59Z", false)]
    [InlineData("date<@today+1w", "2026-03-24T07:59:59Z", true)]
    [InlineData("date<@today+1w", "2026-03-24T08:00:00Z", false)]
    public void DateKeyword_UsesTimeZone(string query, string date, bool expectedResult)
    {
        // March 17, 2026 at 19:00 in UTC-8
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 3, 0, 0, TimeSpan.Zero));
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("UTC-8", TimeSpan.FromHours(-8), "UTC-8", "UTC-8");

        var queryBuilder = new QueryBuilder<Sample>(timeProvider, timeZone);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var value = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = value }));
    }

    [Fact]
    public void DateKeyword_UsesTimeZone_ForEveryDateType()
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 3, 0, 0, TimeSpan.Zero));
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("UTC-8", TimeSpan.FromHours(-8), "UTC-8", "UTC-8");

        var queryBuilder = new QueryBuilder<Sample>(timeProvider, timeZone);
        queryBuilder.AddRangeHandler<DateOnly>("dateonly", (obj, range) => range.IsInRange(obj.DateOnlyValue));
        queryBuilder.AddRangeHandler<DateTimeOffset>("offset", (obj, range) => range.IsInRange(obj.DateTimeOffsetValue));
        queryBuilder.AddRangeHandler<DateTime?>("nullable", (obj, range) => range.IsInRange(obj.NullableDateTimeValue));
        DateTimeOffset? lowerBound = null;
        queryBuilder.AddRangeHandler<DateTimeOffset>("bound", (obj, range) =>
        {
            lowerBound = Assert.IsType<BinaryRangeSyntax<DateTimeOffset>>(range).LowerBound;
            return true;
        });

        // A date is the user's date, not the UTC one
        Assert.True(queryBuilder.Build("dateonly:today").Evaluate(new Sample { DateOnlyValue = new DateOnly(2026, 3, 17) }));
        Assert.False(queryBuilder.Build("dateonly:today").Evaluate(new Sample { DateOnlyValue = new DateOnly(2026, 3, 18) }));
        Assert.True(queryBuilder.Build("dateonly:@today-1d").Evaluate(new Sample { DateOnlyValue = new DateOnly(2026, 3, 16) }));

        Assert.True(queryBuilder.Build("offset:today").Evaluate(new Sample { DateTimeOffsetValue = new DateTimeOffset(2026, 3, 17, 0, 0, 0, TimeSpan.FromHours(-8)) }));
        Assert.False(queryBuilder.Build("offset:today").Evaluate(new Sample { DateTimeOffsetValue = new DateTimeOffset(2026, 3, 17, 7, 59, 0, TimeSpan.Zero) }));
        Assert.True(queryBuilder.Build("nullable:today").Evaluate(new Sample { NullableDateTimeValue = new DateTime(2026, 3, 17, 8, 0, 0, DateTimeKind.Utc) }));

        // A DateTimeOffset bound carries the offset of the time zone
        queryBuilder.Build("bound:today").Evaluate(new Sample());
        Assert.Equal(TimeSpan.FromHours(-8), lowerBound?.Offset);
        Assert.Equal(new DateTime(2026, 3, 17, 0, 0, 0, DateTimeKind.Unspecified), lowerBound?.DateTime);
    }

    // Clocks go from 00:00 to 01:00 on March 15 (the day starts at 01:00 local, 03:00 UTC),
    // and from 01:00 back to 00:00 on October 4 (the day starts at the first midnight, 02:00 UTC)
    [Theory]
    [InlineData("2026-03-15T14:00:00Z", "date:today", "2026-03-15T03:00:00Z", true)]
    [InlineData("2026-03-15T14:00:00Z", "date:today", "2026-03-15T02:59:59Z", false)]
    [InlineData("2026-03-15T14:00:00Z", "date:yesterday", "2026-03-15T02:59:59Z", true)]
    [InlineData("2026-03-15T14:00:00Z", "date:today", "2026-03-16T01:59:59Z", true)]
    [InlineData("2026-03-15T14:00:00Z", "date:today", "2026-03-16T02:00:00Z", false)]
    [InlineData("2026-03-15T14:00:00Z", "date>=@today", "2026-03-15T03:00:00Z", true)]
    [InlineData("2026-03-15T14:00:00Z", "date>=@today", "2026-03-15T02:59:59Z", false)]
    [InlineData("2026-10-04T15:00:00Z", "date:today", "2026-10-04T02:00:00Z", true)]
    [InlineData("2026-10-04T15:00:00Z", "date:today", "2026-10-04T01:59:59Z", false)]
    [InlineData("2026-10-04T15:00:00Z", "date:yesterday", "2026-10-04T01:59:59Z", true)]
    [InlineData("2026-10-04T15:00:00Z", "date:today", "2026-10-05T02:59:59Z", true)]
    [InlineData("2026-10-04T15:00:00Z", "date:today", "2026-10-05T03:00:00Z", false)]
    public void DateKeyword_UsesTimeZone_AcrossDaylightSavingTime(string now, string query, string date, bool expectedResult)
    {
        var dstStart = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), month: 3, day: 15);
        var dstEnd = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), month: 10, day: 4);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), TimeSpan.FromHours(1), dstStart, dstEnd);
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("Midnight DST", TimeSpan.FromHours(-3), "Midnight DST", "Standard", "Daylight", [rule]);

        var timeProvider = new FakeTimeProvider(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture));
        var queryBuilder = new QueryBuilder<Sample>(timeProvider, timeZone);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var value = DateTime.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = value }));
    }

    [Theory]
    [InlineData(-14)]
    [InlineData(14)]
    public void DateKeyword_UsesTimeZone_AtTheLimitsOfDates(int offsetInHours)
    {
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("Limit", TimeSpan.FromHours(offsetInHours), "Limit", "Limit");
        foreach (var now in new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue })
        {
            var queryBuilder = new QueryBuilder<Sample>(new FakeTimeProvider(now), timeZone);
            queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
            queryBuilder.AddRangeHandler<DateTimeOffset>("offset", (obj, range) => range.IsInRange(obj.DateTimeOffsetValue));
            queryBuilder.AddRangeHandler<DateOnly>("dateonly", (obj, range) => range.IsInRange(obj.DateOnlyValue));
            foreach (var key in new[] { "date", "offset", "dateonly" })
            {
                foreach (var keyword in new[] { "today", "yesterday", "this_week", "this_month", "last_month", "this_year", "last_year", "@today", "@today-1d", "@today+1d" })
                {
                    queryBuilder.Build($"{key}:{keyword}").Evaluate(new Sample());
                }
            }
        }
    }

    [Theory]
    [InlineData("stars:10..*", true)]
    [InlineData("stars:11..*", false)]
    [InlineData("stars:*..10", true)]
    [InlineData("stars:*..9", false)]
    [InlineData("stars:\"* .. 10\"", true)]
    [InlineData("stars<>10..*", false)]
    [InlineData("stars<>11..*", true)]
    [InlineData("-stars:11..*", true)]
    [InlineData("stars:*..*", false)]
    [InlineData("stars:abc..*", false)]
    [InlineData("stars:*..abc", false)]
    public void Range_Unbounded(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("stars", (obj, range) => range.IsInRange(obj.Int32Value));

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { Int32Value = 10 }));
    }

    [Theory]
    [InlineData("stars:10..*", KeyValueOperator.GreaterThanOrEqual)]
    [InlineData("stars:*..10", KeyValueOperator.LessThanOrEqual)]
    public void Range_Unbounded_IsEquivalentToComparison(string query, KeyValueOperator expectedOperator)
    {
        UnaryRangeSyntax<int>? capturedRange = null;
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("stars", (obj, range) =>
        {
            capturedRange = Assert.IsType<UnaryRangeSyntax<int>>(range);
            return true;
        });

        queryBuilder.Build(query).Evaluate(new Sample());

        Assert.NotNull(capturedRange);
        Assert.Equal(expectedOperator, capturedRange.Operator);
        Assert.Equal(10, capturedRange.Operand);
    }

    [Theory]
    [InlineData("date:2026-03-01..*", true)]
    [InlineData("date:2026-03-16..*", false)]
    [InlineData("date:*..2026-03-16", true)]
    public void Range_Unbounded_Date(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) }));
    }

    [Fact]
    public void DateKeyword_OnDateTimeHandler_ProducesUtcBounds()
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        BinaryRangeSyntax<DateTime>? capturedRange = null;
        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) =>
        {
            capturedRange = Assert.IsType<BinaryRangeSyntax<DateTime>>(range);
            return true;
        });

        queryBuilder.Build("date:today").Evaluate(new Sample());

        Assert.NotNull(capturedRange);
        Assert.Equal(new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc), capturedRange.LowerBound);
        Assert.Equal(DateTimeKind.Utc, capturedRange.LowerBound.Kind);
        Assert.Equal(new DateTime(2026, 3, 16, 0, 0, 0, DateTimeKind.Utc), capturedRange.UpperBound);
        Assert.Equal(DateTimeKind.Utc, capturedRange.UpperBound.Kind);
    }

    [Fact]
    public void EmptyQuery()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => false);
        queryBuilder.SetTextFilterHandler((obj, value) => false);
        var query = queryBuilder.Build("");
        Assert.True(query.Evaluate(new Sample { }));
    }

    [Fact]
    public void OrQuery()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<long>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => value == "test");
        var query = queryBuilder.Build("int32:1 OR int64:2");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 99 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2 }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 99 }));
    }

    [Fact]
    public void MultipleOrQuery()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<long>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => value == "test");
        var query = queryBuilder.Build("int32:1 OR int64:2 OR int32:2");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 99 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 2, Int64Value = 99 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2 }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 99 }));
    }

    [Fact]
    public void OrTextQuery()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("abc OR def");
        Assert.True(query.Evaluate(new Sample { StringValue = "abc" }));
        Assert.True(query.Evaluate(new Sample { StringValue = "def" }));
        Assert.False(query.Evaluate(new Sample { StringValue = "dummy" }));
    }

    [Fact]
    public void AndQuery()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<long>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => value == "test");
        var query = queryBuilder.Build("int32:1 AND int64:2");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2 }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 99 }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2 }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 99 }));
    }

    [Fact]
    public void AndKeywordAsText()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("int32:1 AND");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "AND" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "dummy" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, StringValue = "AND" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, StringValue = "dummy" }));
    }

    [Fact]
    public void Not1()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<int>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("-int32:1");
        Assert.False(query.Evaluate(new Sample { Int32Value = 1 }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 99 }));
    }

    [Fact]
    public void Not2()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("-\"int32:1\"");
        Assert.False(query.Evaluate(new Sample { StringValue = "int32:1" }));
        Assert.True(query.Evaluate(new Sample { StringValue = "dummy" }));
        Assert.True(query.Evaluate(new Sample { StringValue = "dummy" }));
        Assert.True(query.Evaluate(new Sample { StringValue = "dummy" }));
    }

    [Fact]
    public void Parentheses()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<int>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("(int32:1 AND int64:2) OR dummy");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "dummy" }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "dummy" }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "AND" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "AND" }));
    }

    [Fact]
    public void Complex1()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<int>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("(int32:1 AND int64:2) AND dummy");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "dummy" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "dummy" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "AND" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "AND" }));
    }

    [Fact]
    public void Complex2()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<int>("int64", (obj, value) => obj.Int64Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("(int32:1 AND int64:2) AND NOT dummy");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "AND" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 2, StringValue = "dummy" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "dummy" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 99, Int64Value = 2, StringValue = "AND" }));
    }

    [Fact]
    public void FieldAndText()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("int32:1 sample");
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "sample" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "no" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 2, StringValue = "sample" }));
    }

    [Fact]
    public void FieldAndNotText()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var query = queryBuilder.Build("int32:1 AND NOT sample");
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "sample" }));
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "no" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 2, StringValue = "sample" }));
    }

    [Fact]
    public void DeeplyNestedParentheses_ThrowsQueryTooComplex()
    {
        var query = new string('(', 100_000) + "a" + new string(')', 100_000);

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => true);

        Assert.Throws<QueryTooComplexException>(() => queryBuilder.Build(query));
    }

    [Fact]
    public void VeryLongConjunction_IsSupported()
    {
        // A chain of terms is bound and evaluated with loops, so its length does not depend on the stack size
        var query = string.Join(' ', Enumerable.Range(0, 100_000).Select(i => "term" + i.ToString(CultureInfo.InvariantCulture)));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => value.StartsWith("term", StringComparison.Ordinal));

        var result = false;
        var thread = new Thread(() => result = queryBuilder.Build(query).Evaluate(new Sample()), maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.True(result);
    }

    [Fact]
    public void VeryLongDisjunction_IsSupported()
    {
        var query = string.Join(" OR ", Enumerable.Range(0, 100_000).Select(i => "term" + i.ToString(CultureInfo.InvariantCulture)));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => value == "term99999");

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
    }

    [Fact]
    public void ConjunctionOverTermLimit_ThrowsQueryTooComplex()
    {
        var query = string.Join(' ', Enumerable.Range(0, 300_000).Select(i => "term" + i.ToString(CultureInfo.InvariantCulture)));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => true);

        Assert.Throws<QueryTooComplexException>(() => queryBuilder.Build(query));
    }

    [Fact]
    public void ManyOrGroupsCombinedWithAnd_EvaluatesEachTermAtMostOnce()
    {
        // The disjunctive normal form of this query has 2^30 disjunctions
        var query = string.Join(" AND ", Enumerable.Range(0, 30).Select(i => $"(a{i}:1 OR b{i}:2)"));

        var calls = 0;
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) =>
        {
            calls++;
            return value.StartsWith("b", StringComparison.Ordinal);
        });

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
        Assert.Equal(60, calls);
        Assert.Throws<QueryTooComplexException>(() => BoundQuery.Create(QuerySyntax.Parse(query)));
    }

    [Fact]
    public void ListsOfValuesCombinedWithAnd_AreSupported()
    {
        var query = $"({string.Join(" OR ", Enumerable.Range(1, 100).Select(i => $"id:{i}"))}) ({string.Join(" OR ", Enumerable.Range(1, 100).Select(i => $"tag:{i}"))})";

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("id", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler<long>("tag", (obj, value) => obj.Int64Value == value);
        var compiledQuery = queryBuilder.Build(query);

        Assert.True(compiledQuery.Evaluate(new Sample { Int32Value = 100, Int64Value = 42 }));
        Assert.False(compiledQuery.Evaluate(new Sample { Int32Value = 101, Int64Value = 42 }));
        Assert.False(compiledQuery.Evaluate(new Sample { Int32Value = 100, Int64Value = 0 }));
    }

    // Each repetition nests two groups, an AND and an OR
    [Theory]
    [InlineData(50, "c", false)]
    [InlineData(50, "c d", true)]
    [InlineData(1000, "c", true)]
    public void NestedGroups_AreLimited(int count, string innermost, bool expectedTooComplex)
    {
        var query = string.Concat(Enumerable.Repeat("(a (b OR ", count)) + innermost + new string(')', count * 2);
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => value != "b");
        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.SetFreeTextHandler(value => item => value != "b");
        if (expectedTooComplex)
        {
            Assert.Throws<QueryTooComplexException>(() => queryBuilder.Build(query));
            Assert.Throws<QueryTooComplexException>(() => expressionQueryBuilder.Build(query));
        }
        else
        {
            Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
            Assert.Single(expressionQueryBuilder.Build(query).Apply(new[] { new Sample() }.AsQueryable()).ToList());
        }
    }

    [Fact]
    public void NestedGroupsOfTheSameKind_AreOneGroup()
    {
        // Nesting the same operator does not count toward the limit of nested groups
        var query = string.Concat(Enumerable.Repeat("(a ", 500)) + "b" + new string(')', 500);
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => value is "a" or "b");

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
    }

    [Fact]
    public void LongFreeTextQuery_IsStillSupported()
    {
        // A user pasting a long sentence into a search box must not be rejected
        var query = string.Join(' ', Enumerable.Repeat("word", 500));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample { StringValue = "word" }));
    }

    [Theory]
    [InlineData("name:john", true)]
    [InlineData("name=john", true)]
    [InlineData("name<>john", false)]
    [InlineData("name<>jane", true)]
    [InlineData("-name<>john", true)]
    [InlineData("name>john", false)]
    [InlineData("name<=john", false)]
    public void GenericHandler_String_SupportsEqualityOperatorsOnly(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<string>("name", (obj, value) => obj.StringValue == value);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { StringValue = "john" }));
    }

    [Theory]
    [InlineData("id:100", true)]
    [InlineData("id<>100", false)]
    [InlineData("id<>1", true)]
    [InlineData("id>100", false)]
    [InlineData("id>=100", false)]
    [InlineData("id<>invalid", false)]
    public void GenericHandler_Int32_SupportsEqualityOperatorsOnly(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("id", (obj, value) => obj.Int32Value == value);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { Int32Value = 100 }));
    }

    [Theory]
    [InlineData("state:or", "or")]
    [InlineData("state:OR", "OR")]
    [InlineData("state=or", "or")]
    [InlineData("state:and", "and")]
    [InlineData("state:not", "not")]
    public void KeywordDirectlyAfterOperator_IsTheValue(string query, string expectedValue)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler("state", (obj, value) => obj.StringValue == value);
        queryBuilder.SetTextFilterHandler((obj, value) => throw new InvalidOperationException($"Unexpected text query '{value}'"));

        var compiledQuery = queryBuilder.Build(query);

        Assert.True(compiledQuery.Evaluate(new Sample { StringValue = expectedValue }));
        Assert.False(compiledQuery.Evaluate(new Sample { StringValue = "ca" }));
    }

    [Theory]
    [InlineData("int32:1 OR")]
    [InlineData("(int32:1 OR)")]
    public void OrKeywordAsText(string query)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        var compiledQuery = queryBuilder.Build(query);

        Assert.True(compiledQuery.Evaluate(new Sample { Int32Value = 1, StringValue = "OR" }));
        Assert.False(compiledQuery.Evaluate(new Sample { Int32Value = 1, StringValue = "dummy" }));
        Assert.False(compiledQuery.Evaluate(new Sample { Int32Value = 99, StringValue = "OR" }));
    }

    [Theory]
    [InlineData("and:1", "[and EqualTo 1]")]
    [InlineData("or:1", "[or EqualTo 1]")]
    [InlineData("AND:1", "[AND EqualTo 1]")]
    [InlineData("text and:1", "[text] && [and EqualTo 1]")]
    [InlineData("text or:1", "[text] && [or EqualTo 1]")]
    [InlineData("text AND and:1", "[text] && [and EqualTo 1]")]
    [InlineData("text OR or:1", "[text] || [or EqualTo 1]")]
    [InlineData("text and<>1", "[text] && [and NotEqualTo 1]")]
    [InlineData("text or>=1", "[text] && [or GreaterThanOrEqual 1]")]
    [InlineData("(text or:1)", "[text] && [or EqualTo 1]")]
    [InlineData("-and:1", "[NOT and EqualTo 1]")]
    [InlineData("NOT or:1", "[NOT or EqualTo 1]")]
    [InlineData("and:or", "[and EqualTo or]")]
    [InlineData("state:or", "[state EqualTo or]")]
    [InlineData("state:or:1", "[state EqualTo or:1]")]
    [InlineData("text AND key:1", "[text] && [key EqualTo 1]")]
    [InlineData("text OR key:1", "[text] || [key EqualTo 1]")]
    [InlineData("text and :1", "[text] && [:] && [1]")]
    [InlineData("text or :1", "[text] || [:] && [1]")]
    public void AndOrDirectlyBeforeOperator_IsTheKey(string query, string expected)
    {
        var disjunctions = BoundQuery.Create(QuerySyntax.Parse(query));

        Assert.Equal(expected, string.Join(" || ", disjunctions.Select(conjunction => string.Join(" && ", conjunction.Select(FormatTerm)))));

        static string FormatTerm(BoundQuery term)
        {
            return term switch
            {
                BoundKeyValueQuery keyValue => $"[{(keyValue.IsNegated ? "NOT " : "")}{keyValue.Key} {keyValue.Operator} {keyValue.Value}]",
                BoundTextQuery text => $"[{(text.IsNegated ? "NOT " : "")}{text.Text}]",
                _ => throw new InvalidOperationException($"Unexpected term {term}"),
            };
        }
    }

    [Theory]
    [InlineData("a:1 and:2", true)]
    [InlineData("a:1 or:2", true)]
    [InlineData("a:1 and:3", false)]
    [InlineData("a:1 or:3", false)]
    [InlineData("a:3 OR or:2", true)]
    [InlineData("a:1 AND and:2", true)]
    [InlineData("a:1 -and:2", false)]
    public void KeyNamedAndOr_IsEvaluated(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("a", (obj, value) => value == 1);
        queryBuilder.AddHandler<int>("and", (obj, value) => value == 2);
        queryBuilder.AddHandler<int>("or", (obj, value) => value == 2);

        var compiledQuery = queryBuilder.Build(query);

        Assert.Empty(compiledQuery.Diagnostics);
        Assert.Equal(expectedResult, compiledQuery.Evaluate(new Sample()));
    }

    [Fact]
    public void OpenParenthesisAtEndAsText()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        var query = queryBuilder.Build("int32:1 (");

        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "(" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "dummy" }));
    }

    [Fact]
    public void UnmatchedClosingParenthesisAsText()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue?.Contains(value, StringComparison.Ordinal) == true);

        var query = queryBuilder.Build("a ) b");

        Assert.True(query.Evaluate(new Sample { StringValue = "a ) b" }));
        Assert.False(query.Evaluate(new Sample { StringValue = "a b" }));
    }

    [Theory]
    [InlineData("a b", "")]
    [InlineData("a OR b", "")]
    [InlineData("a OR", "MissingOperand[2,4)")]
    [InlineData("(a OR)", "MissingOperand[3,5)")]
    [InlineData("a AND", "MissingOperand[2,5)")]
    [InlineData("AND a", "MissingOperand[0,3)")]
    [InlineData("OR a", "MissingOperand[0,2)")]
    [InlineData("a AND OR b", "MissingOperand[2,5)")]
    [InlineData("NOT", "MissingOperand[0,3)")]
    [InlineData("a -", "MissingOperand[2,3)")]
    [InlineData("(NOT)", "MissingOperand[1,4)")]
    [InlineData("not:value", "")]
    [InlineData("and:value", "")]
    [InlineData("or:value", "")]
    [InlineData("a and:value", "")]
    [InlineData("a OR or:value", "")]
    [InlineData("a and:", "MissingValue[5,6)")]
    [InlineData("state:or", "")]
    [InlineData("(a", "MissingCloseParenthesis[0,1)")]
    [InlineData("a (", "MissingCloseParenthesis[2,3)")]
    [InlineData("((a)", "MissingCloseParenthesis[0,1)")]
    [InlineData("a OR (", "MissingCloseParenthesis[5,6)")]
    [InlineData("(a OR", "MissingCloseParenthesis[0,1), MissingOperand[3,5)")]
    [InlineData(")", "UnmatchedCloseParenthesis[0,1)")]
    [InlineData("a ) b", "UnmatchedCloseParenthesis[2,3)")]
    [InlineData("(a))", "UnmatchedCloseParenthesis[3,4)")]
    [InlineData("()", "EmptyParentheses[0,2)")]
    [InlineData("a (())", "EmptyParentheses[3,5)")]
    [InlineData("key:", "MissingValue[3,4)")]
    [InlineData("key: value", "MissingValue[3,4)")]
    [InlineData("key>=", "MissingValue[3,5)")]
    [InlineData("key:\"\"", "")]
    [InlineData("\"abc", "UnterminatedQuotedText[0,4)")]
    [InlineData("a \"b\"\"", "UnterminatedQuotedText[2,6)")]
    [InlineData("\"a \"\" b\"", "")]
    [InlineData("key:\"value", "UnterminatedQuotedText[4,10)")]
    public void Parse_Diagnostics(string query, string expectedDiagnostics)
    {
        var syntax = QuerySyntax.Parse(query, out var diagnostics);

        Assert.Equal(expectedDiagnostics, string.Join(", ", diagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic.Span}")));
        Assert.Equal(QuerySyntax.Parse(query).ToString(), syntax.ToString());
        Assert.All(diagnostics, diagnostic => Assert.False(string.IsNullOrEmpty(diagnostic.Message)));
    }

    [Fact]
    public void Diagnostics_Documentation()
    {
        #region QueryBuilder_Diagnostics
        var queryBuilder = new QueryBuilder<Issue>();
        queryBuilder.AddHandler("author", (issue, value) => issue.Author.Equals(value, StringComparison.OrdinalIgnoreCase));
        queryBuilder.SetTextFilterHandler((issue, text) => issue.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

        // The query is read leniently, and the diagnostics tell the user what was not understood
        var query = queryBuilder.Build("(author:alice OR label:bug");
        Assert.Equal(["[0,1): '(' is not closed", "[17,22): The key 'label' is unknown"], query.Diagnostics.Select(diagnostic => diagnostic.ToString()));

        // In strict mode, Build throws instead
        queryBuilder.Strict = true;
        var exception = Assert.Throws<InvalidQueryException>(() => queryBuilder.Build("crash AND"));
        var diagnostic = Assert.Single(exception.Diagnostics);
        Assert.Equal(QueryDiagnosticCode.MissingOperand, diagnostic.Code);
        Assert.Equal(6, diagnostic.Span.Start);
        Assert.Equal(3, diagnostic.Span.Length);
        #endregion
    }

    [Fact]
    public void Diagnostics_UnknownKeys()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.AddHandler("is", "open", obj => true);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        var query = queryBuilder.Build("Int32:1 other:1 (-missing>2 OR is:unknown) text");

        Assert.Equal(["UnknownKey[8,13)", "UnknownKey[18,25)"], query.Diagnostics.Select(diagnostic => $"{diagnostic.Code}{diagnostic.Span}"));
        Assert.Equal("The key 'other' is unknown", query.Diagnostics[0].Message);
    }

    [Fact]
    public void Diagnostics_UnhandledPropertyHandler_NoUnknownKey()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, name, op, value) => true);

        Assert.Empty(queryBuilder.Build("other:1").Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("int32:1 OR text")]
    public void Diagnostics_ValidQuery_Empty(string text)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.Strict = true;

        var query = queryBuilder.Build(text);

        Assert.Empty(query.Diagnostics);
    }

    [Fact]
    public void Diagnostics_Lenient_QueryIsStillEvaluated()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        var query = queryBuilder.Build("int32:1 OR");

        Assert.Equal(QueryDiagnosticCode.MissingOperand, Assert.Single(query.Diagnostics).Code);
        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "OR" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "dummy" }));
    }

    [Fact]
    public void Diagnostics_Strict_Throws()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.Strict = true;

        var exception = Assert.Throws<InvalidQueryException>(() => queryBuilder.Build("other:1 (int32:1"));

        Assert.Equal("other:1 (int32:1", exception.Query);
        Assert.Equal([QueryDiagnosticCode.UnknownKey, QueryDiagnosticCode.MissingCloseParenthesis], exception.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal("The query is not valid: [0,5): The key 'other' is unknown (and 1 more)", exception.Message);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a b c", "a & b & c")]
    [InlineData("a OR b OR c", "a | b | c")]
    [InlineData("a b OR c d", "a & b | c & d")]
    [InlineData("a OR (b OR c) OR d", "a | b | c | d")]
    [InlineData("a (b c) d", "a & b & c & d")]
    [InlineData("((a)) (b)", "a & b")]
    [InlineData("-(a OR b) c", "-a & -b & c")]
    [InlineData("-(a b)", "-a | -b")]
    [InlineData("-(-(a b))", "a & b")]
    [InlineData("- - a", "a")]
    [InlineData("x OR -(a b) OR y", "x | -a | -b | y")]
    [InlineData("key:value -key>=2 key<>3", "key=value & -key>=2 & key<>3")]
    [InlineData("(a OR b) c", "a & c | b & c")]
    [InlineData("a -(b c) d", "a & -b & d | a & -c & d")]
    [InlineData("(a OR b) (c OR d)", "a & c | a & d | b & c | b & d")]
    [InlineData("NOT (a OR b c)", "-a & -b | -a & -c")]
    [InlineData("x OR (a OR b) c", "x | a & c | b & c")]
    public void BoundQuery_DisjunctiveNormalForm(string query, string expected)
    {
        var disjunctions = BoundQuery.Create(QuerySyntax.Parse(query));

        Assert.Equal(expected, string.Join(" | ", disjunctions.Select(conjunction => string.Join(" & ", conjunction.Select(term => term.ToString().Trim())))));
    }

    [Theory]
    [InlineData("a b c", "a,c", false, "a,b")]
    [InlineData("a b c", "a,b,c", true, "a,b,c")]
    [InlineData("a OR b OR c", "b", true, "a,b")]
    [InlineData("a OR b OR c", "", false, "a,b,c")]
    [InlineData("a b OR c", "c", true, "a,c")]
    [InlineData("(a OR b) c", "b,c", true, "a,b,c")]
    [InlineData("(a OR b) c", "a", false, "a,c")]
    [InlineData("(a OR b) (c OR d)", "", false, "a,b")]
    [InlineData("(a OR b) (c OR d) e", "b,d,e", true, "a,b,c,d,e")]
    [InlineData("-(a OR b c) d", "b,d", true, "a,b,c,d")]
    public void Evaluate_StopsAtTheFirstDecisiveTerm(string query, string matchingTexts, bool expectedResult, string expectedCalls)
    {
        var calls = new List<string>();
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) =>
        {
            calls.Add(value);
            return matchingTexts.Split(',').Contains(value, StringComparer.Ordinal);
        });

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample()));
        Assert.Equal(expectedCalls, string.Join(',', calls));
    }

    [Theory]
    [InlineData("n:1 n:2 OR n:3", "1,2,3")]
    [InlineData("n:1 OR n:2 OR n:3", "1,2,3")]
    [InlineData("n:1 n:2 n:3", "1,2,3")]
    [InlineData("(n:1 OR n:2) n:3", "1,2,3")]
    [InlineData("n:1 (n:2 OR n:3) (n:4 OR n:5)", "1,2,3,4,5")]
    public void Build_ParsesEachValueOnceInOrder(string query, string expectedParsedValues)
    {
        var parsedValues = new List<string>();
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("n", (obj, value) => obj.Int32Value == value, (string value, out int result) =>
        {
            parsedValues.Add(value);
            return int.TryParse(value, CultureInfo.InvariantCulture, out result);
        });

        queryBuilder.Build(query);

        Assert.Equal(expectedParsedValues, string.Join(',', parsedValues));
    }

    [Theory]
    [InlineData("\"abc\"", "abc", false)]
    [InlineData("\"a b\"", "a b", false)]
    [InlineData("\"a\"\"b\"", "a\"b", false)]
    [InlineData("\"\"\"\"", "\"", false)]
    [InlineData("\"\"", "", false)]
    [InlineData("\"", "", true)]
    [InlineData("\"abc", "abc", true)]
    [InlineData("\"ab\"\"", "ab\"", true)]
    public void Parse_QuotedText(string query, string expectedValue, bool expectedUnterminated)
    {
        var syntax = Assert.IsType<TextQuerySyntax>(QuerySyntax.Parse(query, out var diagnostics));

        Assert.Equal(QuerySyntaxKind.QuotedTextToken, syntax.TextToken.Kind);
        Assert.Equal(expectedValue, syntax.TextToken.Value);
        Assert.Equal(new TextSpan(0, query.Length).ToString(), syntax.TextToken.Span.ToString());
        Assert.Equal(expectedUnterminated, diagnostics.Any(diagnostic => diagnostic.Code is QueryDiagnosticCode.UnterminatedQuotedText));
    }

    [Theory]
    [InlineData("key:value", "value")]
    [InlineData("key:a:b", "a:b")]
    [InlineData("key:or", "or")]
    [InlineData("key:-a", "-a")]
    [InlineData("key:a b", "a")]
    [InlineData("key:\"a b\"", "a b")]
    public void Parse_KeyValue_Value(string query, string expectedValue)
    {
        var syntax = QuerySyntax.Parse(query);
        var keyValue = Assert.IsType<KeyValueQuerySyntax>(syntax is AndQuerySyntax andQuery ? andQuery.Left : syntax);

        Assert.Equal(expectedValue, keyValue.ValueToken.Value);
        Assert.Equal(expectedValue, keyValue.ValueToken.Kind is QuerySyntaxKind.QuotedTextToken ? expectedValue : keyValue.ValueToken.Text);
        Assert.Equal(query.Contains('"', StringComparison.Ordinal) ? QuerySyntaxKind.QuotedTextToken : QuerySyntaxKind.TextToken, keyValue.ValueToken.Kind);
    }

    [Fact]
    public void Range_IsInRange_Comparer()
    {
        RangeSyntax<int>? range = null;
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int>("n", (obj, value) =>
        {
            range = value;
            return true;
        });

        queryBuilder.Build("n:2..5").Evaluate(new Sample());
        Assert.NotNull(range);
        Assert.True(range.IsInRange(2));
        Assert.True(range.IsInRange(5));
        Assert.False(range.IsInRange(6));
        Assert.Equal(range.IsInRange(6), range.IsInRange(6, comparer: null));

        // The comparer replaces the default one: reversed, only the values between 5 and 2 are in the range
        var reversed = Comparer<int>.Create((x, y) => y.CompareTo(x));
        Assert.False(range.IsInRange(3, reversed));
        queryBuilder.Build("n>=2").Evaluate(new Sample());
        Assert.True(range.IsInRange(3));
        Assert.False(range.IsInRange(3, reversed));
        Assert.True(range.IsInRange(1, reversed));
    }

    [Fact]
    public void Parse_ManyUnmatchedClosingParentheses()
    {
        // Each unmatched ')' used to restart parsing from the first token, which took seconds for this query
        var query = "sample" + string.Concat(Enumerable.Repeat(" )", 50_000));

        var syntax = QuerySyntax.Parse(query);

        Assert.Equal(query.Length, syntax.Span.End);
    }

    [Fact]
    public void SyntaxTree_LongConjunction_DoesNotOverflowTheStack()
    {
        var query = string.Join(' ', Enumerable.Range(0, 5000).Select(i => "term" + i.ToString(CultureInfo.InvariantCulture)));
        var syntax = QuerySyntax.Parse(query);

        TextSpan? span = null;
        string? text = null;
        var thread = new Thread(() =>
        {
            span = syntax.Span;
            text = syntax.ToString();
        }, maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(query.Length, span?.End);
        Assert.StartsWith("AND", text);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(" \t\r\n")]
    public void WhitespaceQuery_MatchesEverything(string query)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => false);
        queryBuilder.SetTextFilterHandler((obj, value) => false);

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
    }

    [Fact]
    public void NonBreakingSpace_SeparatesTerms()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);

        var query = queryBuilder.Build("int32:1\u00A0sample");

        Assert.True(query.Evaluate(new Sample { Int32Value = 1, StringValue = "sample" }));
        Assert.False(query.Evaluate(new Sample { Int32Value = 1, StringValue = "no" }));
    }

    // 2026-03-15 is a Sunday, so "this week" is 2026-03-09..2026-03-16
    [Theory]
    [InlineData("today", true)]
    [InlineData("yesterday", false)]
    [InlineData("this week", true)]
    [InlineData("last year", false)]
    public void DateKeyword_OnNullableDateTimeHandler_IsSupported(string keyword, bool expectedResult)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime?>("date", (obj, range) => range.IsInRange(obj.NullableDateTimeValue));
        var query = queryBuilder.Build($"date:\"{keyword}\"");

        Assert.Equal(expectedResult, query.Evaluate(new Sample { NullableDateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) }));
    }

    [Fact]
    public void DateKeyword_IsResolvedWhenTheQueryIsBuilt()
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue));
        var query = queryBuilder.Build("date:today");

        timeProvider.Advance(TimeSpan.FromDays(1));

        Assert.True(query.Evaluate(new Sample { DateTimeValue = new DateTime(2026, 3, 15, 8, 0, 0, DateTimeKind.Utc) }));
    }

    [Fact]
    public void Build_ParsesValuesOnce()
    {
        var parseCount = 0;
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value, CountingParser);
        queryBuilder.AddRangeHandler<int>("int64", (obj, range) => range.IsInRange((int)obj.Int64Value), CountingParser);

        var query = queryBuilder.Build("int32:1 AND int64:1..10");
        var parseCountAfterBuild = parseCount;
        for (var i = 0; i < 10; i++)
        {
            Assert.True(query.Evaluate(new Sample { Int32Value = 1, Int64Value = 5 }));
        }

        Assert.NotEqual(0, parseCountAfterBuild);
        Assert.Equal(parseCountAfterBuild, parseCount);

        bool CountingParser(string value, out int result)
        {
            parseCount++;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }
    }

    [Fact]
    public void Build_IsNotAffectedByLaterHandlerChanges()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => true);
        queryBuilder.SetTextFilterHandler((obj, value) => true);
        var query = queryBuilder.Build("dummy:10 sample");

        queryBuilder.SetUnhandledPropertyHandler(predicate: null);
        queryBuilder.SetTextFilterHandler((obj, value) => false);

        Assert.True(query.Evaluate(new Sample()));
    }

    [Theory]
    [InlineData("dummy:10", "dummy:10")]
    [InlineData("dummy=10", "dummy:10")]
    [InlineData("dummy<>10", "dummy<>10")]
    [InlineData("dummy<10", "dummy<10")]
    [InlineData("dummy<=10", "dummy<=10")]
    [InlineData("dummy>10", "dummy>10")]
    [InlineData("dummy>=10", "dummy>=10")]
    public void UnhandledField_FallbackToTextSearch_KeepsOperator(string query, string expectedText)
    {
        string? text = null;
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) =>
        {
            text = value;
            return true;
        });

        queryBuilder.Build(query).Evaluate(new Sample());

        Assert.Equal(expectedText, text);
    }

    [Theory]
    [InlineData("sample", false)]
    [InlineData("NOT sample", true)]
    [InlineData("-sample", true)]
    [InlineData("NOT (int32:1 AND sample)", true)]
    public void TextWithoutTextHandler_OnlyItsNegationMatches(string query, bool expectedResult)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<int>("int32", (obj, value) => obj.Int32Value == value);

        Assert.Equal(expectedResult, queryBuilder.Build(query).Evaluate(new Sample { Int32Value = 1 }));
    }

    [Fact]
    public void ManyDisjunctions_EvaluateOnSmallStack()
    {
        // 2^13 disjunctions, only the last of which matches. Chaining them as nested delegates overflowed a small stack.
        var query = string.Join(" AND ", Enumerable.Range(0, 13).Select(i => $"(a{i.ToString(CultureInfo.InvariantCulture)} OR sample)"));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => obj.StringValue == value);
        var compiledQuery = queryBuilder.Build(query);

        var result = false;
        var thread = new Thread(() => result = compiledQuery.Evaluate(new Sample { StringValue = "sample" }), maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.True(result);
    }

    [Fact]
    public void ManyOrGroupsCombinedWithManyTerms_IsSupported()
    {
        // The disjunctive normal form repeats the 500 terms in 2^13 disjunctions
        var query = string.Join(" ", Enumerable.Range(0, 13).Select(i => $"(a{i.ToString(CultureInfo.InvariantCulture)} OR b{i.ToString(CultureInfo.InvariantCulture)})"))
            + " " + string.Join(' ', Enumerable.Range(0, 500).Select(i => "term" + i.ToString(CultureInfo.InvariantCulture)));

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.SetTextFilterHandler((obj, value) => true);

        Assert.True(queryBuilder.Build(query).Evaluate(new Sample()));
        Assert.Throws<QueryTooComplexException>(() => BoundQuery.Create(QuerySyntax.Parse(query)));
    }

    // The default comparer orders null and NaN before the other values, but the operators of C# and of SQL do not order them
    [Theory]
    [InlineData("rank<5", "3")]
    [InlineData("rank<=3", "3")]
    [InlineData("rank>1", "3,7")]
    [InlineData("rank:*..5", "3")]
    [InlineData("rank:1..5", "3")]
    [InlineData("rank:3", "3")]
    [InlineData("rank<>3", "null,7")]
    [InlineData("rank<>1..5", "null,7")]
    [InlineData("NOT rank<5", "null,7")]
    [InlineData("score<5", "2")]
    [InlineData("score<=2", "2")]
    [InlineData("score>1", "2,9")]
    [InlineData("score:*..5", "2")]
    [InlineData("score:1..5", "2")]
    [InlineData("score<>2", "NaN,9")]
    [InlineData("score<NaN", "")]
    [InlineData("score<=NaN", "")]
    [InlineData("score>=NaN", "")]
    [InlineData("score:NaN..5", "")]
    [InlineData("name>alice", "")]
    [InlineData("NOT name>alice", "null,3,7")]
    public void NullNaNAndUnsupportedOperators_AreTheSameInBothBuilders(string query, string expectedValues)
    {
        Sample[] items =
        [
            new() { NullableInt32Value = null, DoubleValue = double.NaN, StringValue = "alice" },
            new() { NullableInt32Value = 3, DoubleValue = 2, StringValue = "bob" },
            new() { NullableInt32Value = 7, DoubleValue = 9, StringValue = "carol" },
        ];

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<int?>("rank", (obj, range) => range.IsInRange(obj.NullableInt32Value));
        queryBuilder.AddRangeHandler<double>("score", (obj, range) => range.IsInRange(obj.DoubleValue));
        queryBuilder.AddHandler("name", (obj, value) => obj.StringValue == value);
        queryBuilder.SetTextFilterHandler((obj, value) => true);
        queryBuilder.SetUnhandledPropertyHandler((obj, key, op, value) => true);

        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.AddHandler<int?>("rank", item => item.NullableInt32Value);
        expressionQueryBuilder.AddHandler<double>("score", item => item.DoubleValue);
        expressionQueryBuilder.AddHandler("name", item => item.StringValue);
        expressionQueryBuilder.SetFreeTextHandler(text => item => true);
        expressionQueryBuilder.SetUnhandledPropertyHandler((key, op, value) => item => true);

        Assert.Equal(expectedValues, Format(items.Where(queryBuilder.Build(query).Evaluate)));
        Assert.Equal(expectedValues, Format(expressionQueryBuilder.Build(query).Apply(items.AsQueryable())));

        string Format(IEnumerable<Sample> samples) => string.Join(',', samples.Select(item => query.Contains("score", StringComparison.Ordinal)
            ? item.DoubleValue.ToString(CultureInfo.InvariantCulture)
            : item.NullableInt32Value?.ToString(CultureInfo.InvariantCulture) ?? "null"));
    }

    // The operators of Version order null before the other values
    [Theory]
    [InlineData("version<2.0", "1.0")]
    [InlineData("version<=3.0", "1.0,3.0")]
    [InlineData("version>1.0", "3.0")]
    [InlineData("version>=1.0", "1.0,3.0")]
    [InlineData("version:*..2.0", "1.0")]
    [InlineData("version:1.0..2.0", "1.0")]
    [InlineData("version:1.0", "1.0")]
    [InlineData("version<>1.0", "null,3.0")]
    [InlineData("version<>*..2.0", "null,3.0")]
    [InlineData("NOT version<2.0", "null,3.0")]
    [InlineData("version:none", "null")]
    [InlineData("version<>none", "1.0,3.0")]
    [InlineData("version<=none", "")]
    [InlineData("version>none", "")]
    [InlineData("version>=none", "")]
    [InlineData("NOT version>=none", "null,1.0,3.0")]
    [InlineData("version:none..2.0", "")]
    [InlineData("version<>none..2.0", "null,1.0,3.0")]
    public void NullReferences_AreTheSameInBothBuilders(string query, string expectedValues)
    {
        Sample[] items = [new(), new() { VersionValue = new Version(1, 0) }, new() { VersionValue = new Version(3, 0) }];

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<Version?>("version", (obj, range) => range.IsInRange(obj.VersionValue), TryParseVersion);
        Assert.Equal(expectedValues, Format(items.Where(queryBuilder.Build(query).Evaluate)));

        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.AddHandler<Version?>("version", item => item.VersionValue, TryParseVersion);
        Assert.Equal(expectedValues, Format(expressionQueryBuilder.Build(query).Apply(items.AsQueryable())));

        static bool TryParseVersion(string value, out Version? result)
        {
            result = null;
            return value is "none" || Version.TryParse(value, out result);
        }

        static string Format(IEnumerable<Sample> samples) => string.Join(',', samples.Select(item => item.VersionValue?.ToString() ?? "null"));
    }

    [Fact]
    public void Range_IsInRange_NaN_ForEveryType()
    {
        AssertNaN(double.NaN, 1d);
        AssertNaN(float.NaN, 1f);
        AssertNaN(Half.NaN, Half.One);
        AssertNaN(NFloat.NaN, (NFloat)1);
#if NET11_0_OR_GREATER
        AssertNaN(BFloat16.NaN, BFloat16.One);
        AssertNaN(Decimal32.NaN, Decimal32.One);
        AssertNaN(Decimal64.NaN, Decimal64.One);
        AssertNaN(Decimal128.NaN, Decimal128.One);
#endif

        static void AssertNaN<T>(T nan, T one)
            where T : struct
        {
            var lessThan = GetRange<T>("value<5");
            Assert.False(lessThan.IsInRange(nan));
            Assert.True(lessThan.IsInRange(one));
            Assert.False(GetRange<T>("value:*..5").IsInRange(nan));
            Assert.False(GetRange<T>("value:0..5").IsInRange(nan));

            var nullable = GetRange<T?>("value<5");
            Assert.False(nullable.IsInRange(nan));
            Assert.False(nullable.IsInRange(null));
            Assert.True(nullable.IsInRange(one));

            // A comparer receives the values as they are
            Assert.True(lessThan.IsInRange(nan, Comparer<T>.Default));
            Assert.True(nullable.IsInRange(null, Comparer<T?>.Default));
            Assert.True(GetRange<T?>("value:*..5").IsInRange(null, Comparer<T?>.Default));

            // In memory, NaN equals NaN
            Assert.True(GetRange<T>("value:NaN").IsInRange(nan));
        }

        static RangeSyntax<T> GetRange<T>(string query)
        {
            RangeSyntax<T>? result = null;
            var queryBuilder = new QueryBuilder<Sample>();
            queryBuilder.AddRangeHandler<T>("value", (obj, range) =>
            {
                result = range;
                return true;
            });

            queryBuilder.Build(query).Evaluate(new Sample());
            Assert.NotNull(result);
            return result;
        }
    }

    [Theory]
    [InlineData("date:2026-01", "2026-01-01,2026-01-31")]
    [InlineData("date:2026-1", "2026-01-01,2026-01-31")]
    [InlineData("date<>2026-01", "2025-12-31,2026-02-01,2026-03-31,9999-12-31")]
    [InlineData("date<=2026-01", "2025-12-31,2026-01-01,2026-01-31")]
    [InlineData("date<2026-01", "2025-12-31")]
    [InlineData("date>2026-01", "2026-02-01,2026-03-31,9999-12-31")]
    [InlineData("date>=2026-01", "2026-01-01,2026-01-31,2026-02-01,2026-03-31,9999-12-31")]
    [InlineData("date:2026-01..2026-03", "2026-01-01,2026-01-31,2026-02-01,2026-03-31")]
    [InlineData("date:2025-12..2026-01-01", "2025-12-31,2026-01-01")]
    [InlineData("date:*..2025-12", "2025-12-31")]
    [InlineData("date:2026-03..*", "2026-03-31,9999-12-31")]
    [InlineData("date:9999-12", "9999-12-31")]
    [InlineData("date>9999-12", "")]
    [InlineData("date<=9999-12", "2025-12-31,2026-01-01,2026-01-31,2026-02-01,2026-03-31,9999-12-31")]
    [InlineData("date:2026-13", "")]
    [InlineData("date:0000-01", "")]
    public void Date_Month_IsTheWholeMonth(string query, string expectedDates)
    {
        // The last instant of each day
        Sample[] items = [.. new[] { "2025-12-31", "2026-01-01", "2026-01-31", "2026-02-01", "2026-03-31", "9999-12-31" }
            .Select(date => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Select(date => new Sample { DateOnlyValue = date, DateTimeValue = date.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc) })];

        AssertDates<DateTime>((item, range) => range.IsInRange(item.DateTimeValue));
        AssertDates<DateTime?>((item, range) => range.IsInRange(item.DateTimeValue));
        AssertDates<DateTimeOffset>((item, range) => range.IsInRange(new DateTimeOffset(item.DateTimeValue)));
        AssertDates<DateOnly>((item, range) => range.IsInRange(item.DateOnlyValue));

        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.AddHandler<DateTime>("date", item => item.DateTimeValue);
        Assert.Equal(expectedDates, Format(expressionQueryBuilder.Build(query).Apply(items.AsQueryable())));

        void AssertDates<T>(Func<Sample, RangeSyntax<T>, bool> predicate)
        {
            var queryBuilder = new QueryBuilder<Sample>();
            queryBuilder.AddRangeHandler("date", predicate);
            Assert.Equal(expectedDates, Format(items.Where(queryBuilder.Build(query).Evaluate)));
        }

        static string Format(IEnumerable<Sample> samples) => string.Join(',', samples.Select(item => item.DateOnlyValue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("1/2")]
    [InlineData("1.5")]
    [InlineData("10:00")]
    [InlineData("Jan 2026")]
    [InlineData("2026-01")]
    [InlineData("2026-01-01..1/2")]
    [InlineData("*..10:00")]
    public void Date_Incomplete_MatchesNothing(string value)
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddHandler<DateTime>("date", (obj, date) => true);
        queryBuilder.AddHandler<DateOnly>("day", (obj, date) => true);
        Assert.False(queryBuilder.Build($"date:\"{value}\" OR day:\"{value}\"").Evaluate(new Sample()));

        // A range handler accepts a month
        if (value is "2026-01")
            return;

        queryBuilder.AddRangeHandler<DateTime>("range", (obj, range) => true);
        queryBuilder.AddRangeHandler<DateTimeOffset>("offset", (obj, range) => true);
        Assert.False(queryBuilder.Build($"range:\"{value}\" OR offset:\"{value}\" OR range<\"{value}\"").Evaluate(new Sample()));
    }

    // The parser of the application decides first
    [Fact]
    public void Date_Month_CustomParser()
    {
        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateOnly>("date", (obj, range) => range.IsInRange(obj.DateOnlyValue), (string value, out DateOnly result) =>
        {
            result = new DateOnly(2000, 1, 1);
            return value is "2026-01";
        });

        Assert.True(queryBuilder.Build("date:2026-01").Evaluate(new Sample { DateOnlyValue = new DateOnly(2000, 1, 1) }));
        Assert.False(queryBuilder.Build("date:2026-01").Evaluate(new Sample { DateOnlyValue = new DateOnly(2026, 1, 1) }));
        Assert.True(queryBuilder.Build("date:2026-02").Evaluate(new Sample { DateOnlyValue = new DateOnly(2026, 2, 28) }));
    }

    // The date is a whole day, even when the parser of the application completes it
    [Theory]
    [InlineData("date:3/18", true)]
    [InlineData("date<>3/18", false)]
    [InlineData("date<=3/18", true)]
    [InlineData("date>3/18", false)]
    [InlineData("date:3/1..3/18", true)]
    [InlineData("date:*..3/18", true)]
    [InlineData("date:3/17", false)]
    public void Date_Incomplete_CustomParser_IsTheWholeDay(string query, bool expected)
    {
        var item = new Sample { DateTimeValue = new DateTime(2020, 3, 18, 10, 0, 0, DateTimeKind.Utc) };

        var queryBuilder = new QueryBuilder<Sample>();
        queryBuilder.AddRangeHandler<DateTime>("date", (obj, range) => range.IsInRange(obj.DateTimeValue), TryParseDate);
        Assert.Equal(expected, queryBuilder.Build(query).Evaluate(item));

        var expressionQueryBuilder = new ExpressionQueryBuilder<Sample>();
        expressionQueryBuilder.AddHandler<DateTime>("date", obj => obj.DateTimeValue, TryParseDate);
        Assert.Equal(expected, expressionQueryBuilder.Build(query).Apply(new[] { item }.AsQueryable()).Any());

        // The year is always 2020
        static bool TryParseDate(string value, out DateTime result)
        {
            return DateTime.TryParseExact(value + "/2020", "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out result);
        }
    }

    [Theory]
    [InlineData("a b c", "AND\n    a\n    b\n    c\n")]
    [InlineData("a OR b OR c d", "OR\n    a\n    b\n    AND\n        c\n        d\n")]
    [InlineData("a (b c)", "AND\n    a\n    (\n        AND\n            b\n            c\n    )\n")]
    [InlineData("-key:value", "NOT\n    key : value\n")]
    public void SyntaxTree_ToString(string query, string expected)
    {
        Assert.Equal(expected, QuerySyntax.Parse(query).ToString().ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData("a ", "")]
    [InlineData("a OR ", "")]
    [InlineData("- ", "")]
    [InlineData("(", ")")]
    [InlineData("(a OR ", ")")]
    public void SyntaxTree_ToString_IsProportionalToTheQuery(string prefix, string suffix)
    {
        const int Count = 1000;
        var query = string.Concat(Enumerable.Repeat(prefix, Count)) + "z" + string.Concat(Enumerable.Repeat(suffix, Count));

        // At most a few lines per operator, each one with a limited indentation
        Assert.HasCountLessThan(Count * 700, QuerySyntax.Parse(query).ToString());
    }

    private static QueryBuilder<Sample> CreateDateTimeOffsetRangeQueryBuilder(DateTimeOffset utcNow)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(utcNow);

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateTimeOffset>("date", (obj, range) => range.IsInRange(obj.DateTimeOffsetValue));
        return queryBuilder;
    }

    private static QueryBuilder<Sample> CreateDateOnlyRangeQueryBuilder(DateTimeOffset utcNow)
    {
        var timeProvider = new FakeTimeProvider();
        timeProvider.SetUtcNow(utcNow);

        var queryBuilder = new QueryBuilder<Sample>(timeProvider);
        queryBuilder.AddRangeHandler<DateOnly>("date", (obj, range) => range.IsInRange(obj.DateOnlyValue));
        return queryBuilder;
    }

    private sealed class Sample
    {
        public byte ByteValue { get; set; }
        public sbyte SByteValue { get; set; }
        public short Int16Value { get; set; }
        public ushort UInt16Value { get; set; }
        public int Int32Value { get; set; }
        public uint UInt32Value { get; set; }
        public long Int64Value { get; set; }
        public ulong UInt64Value { get; set; }
        public Int128 Int128Value { get; set; }
        public UInt128 UInt128Value { get; set; }
        public BigInteger BigIntegerValue { get; set; }
        public Half HalfValue { get; set; }
        public float SingleValue { get; set; }
        public double DoubleValue { get; set; }
        public decimal DecimalValue { get; set; }
        public DateOnly DateOnlyValue { get; set; }
        public DateTime DateTimeValue { get; set; }
        public DateTime? NullableDateTimeValue { get; set; }
        public DateTimeOffset DateTimeOffsetValue { get; set; }
        public DayOfWeek DayOfWeekValue { get; set; }
        public string? StringValue { get; set; }
        public int? NullableInt32Value { get; set; }
        public Version? VersionValue { get; set; }
    }
}

#pragma warning disable MA0048 // File name must match type name
#region QueryBuilder_Person
internal sealed record Person(string FullName, DateTime DateOfBirth);
#endregion

#region QueryBuilder_Issue
internal sealed record Issue(string Title, string Author, bool IsOpen, int Comments, DateTime CreatedAt);
#endregion
#pragma warning restore MA0048
