---
title: Values and dates
description: How values are parsed, the date keywords and relative dates, the time zone of days, the current time in tests, and parsing your own values.
---

The handlers that take a `TValue`, in both builders, parse the value of the term before calling your handler. A value that cannot be parsed matches nothing, with `<>` too.

## Parsed types

| Type | Accepted values |
| --- | --- |
| `int`, `long`, `short`, `byte` and their signed or unsigned versions, `Int128`, `UInt128`, `BigInteger`, `nint` | Integers, with the invariant culture. |
| `double`, `float`, `Half`, `decimal`, and on .NET 11 `BFloat16`, `Decimal32`, `Decimal64`, `Decimal128` | Numbers with a `.` decimal separator and optional `,` thousands separators. |
| `DateTime`, `DateTimeOffset` | [Dates](#dates), with or without a time, such as `2026-03-18` or `2026-03-18T10:30`. A value without an offset is read as UTC, and the result is in UTC. |
| `DateOnly` | [Dates](#dates). |
| `TimeOnly` | Times with the invariant culture, such as `10:30`. |
| Enums | A name, case-insensitive, or a number. |
| `Nullable<T>` of these types | The same as `T`. |
| Other types | Their static `TryParse(string, IFormatProvider, out T)` with the invariant culture, or else their `TryParse(string, out T)`, or else `Convert.ChangeType`. |

Values never depend on the culture of the machine: `1.5` is one and a half everywhere.

## Dates

A date has a year, a month and a day. These forms are accepted, with the invariant culture:

| Form | Examples |
| --- | --- |
| ISO 8601 | `2026-03-18`, `2026/03/18` |
| Month, day, year | `03/18/2026`, `3-18-2026`, `3.18.2026` |
| With the name of the month | `"18 Mar 2026"`, `"March 18, 2026"`, `"Wed, 18 Mar 2026"`, `"18 Wed Mar 2026"` |
| With a time, for `DateTime` and `DateTimeOffset` | `2026-03-18T10:30`, `2026-03-18T10:30:15.123`, `"03/18/2026 10:30 AM"`, `"2026-03-18 AM 10:30"`, `"10:30, 2026-03-18"` |
| With an offset, for `DateTime` and `DateTimeOffset` | `2026-03-18T10:30Z`, `2026-03-18T10:30-08:00`, `"Wed, 18 Mar 2026 10:30:00 GMT"` |
| With the Chinese, Japanese or Korean units | `2026年3月18日`, `"2026年3月18日 10時30分"` |
| A [month](#months), `yyyy-MM` | `2026-03` |

A year of two digits is accepted when it comes last: `03/18/26`. A time written with units, such as `10時30分`, comes after the date, unless the date has units too.

The missing parts of a date are never guessed: a date without a year (`3/18`, `1.5`, `3月18日`), a time without a date (`10:00`) and the other forms of a month (`03/2026`, `"Mar 2026"`) match nothing. Use the [date keywords](#date-keywords) and the [relative dates](#relative-dates) for the dates that depend on the current time.

## Days

When `TValue` is `DateTime` or `DateTimeOffset`, or their nullable versions, a date written without a time, such as `2026-01-31` or `01/31/2026`, is the whole day, from its first instant to the first instant of the next day, excluded:

| Query | Matches |
| --- | --- |
| `created:2026-01-31` | The instants of January 31. |
| `created<>2026-01-31` | The instants before or after January 31. |
| `created:2026-01-01..2026-01-31` | From January 1 to the end of January 31. |
| `created<=2026-01-31` | Before February 1. |
| `created>2026-01-31` | From February 1. |
| `created<2026-01-31` and `created>=2026-01-31` | Before January 31, and from January 31. |

A value with a time, such as `2026-01-31T10:00` or `2026-01-31T00:00:00Z`, is an instant. So is a [relative date](#relative-dates): `@today` is the start of the day. The day is in UTC, like the dates written in a query. This applies to [AddRangeHandler](cref:Meziantou.Framework.SimpleQueryLanguage.QueryBuilder{T}.AddRangeHandler) and to [ExpressionQueryBuilder\<T\>.AddHandler\<TValue\>](cref:Meziantou.Framework.SimpleQueryLanguage.ExpressionQueryBuilder{T}.AddHandler). The other handlers of [QueryBuilder\<T\>](cref:Meziantou.Framework.SimpleQueryLanguage.QueryBuilder{T}) receive the start of the day.

## Months

A month, written `2026-01`, is the whole month in UTC, for `DateTime`, `DateTimeOffset`, `DateOnly` and their nullable versions. It works with every operator, and as a bound of a range:

| Query | Matches |
| --- | --- |
| `created:2026-01` | January. |
| `created<>2026-01` | Before or after January. |
| `created:2026-01..2026-03` | From January 1 to the end of March. |
| `created<=2026-01` | Before February 1. |
| `created>2026-01` | From February 1. |
| `created<2026-01` and `created>=2026-01` | Before January 1, and from January 1. |

The same handlers as for the days accept a month. The other handlers of [QueryBuilder\<T\>](cref:Meziantou.Framework.SimpleQueryLanguage.QueryBuilder{T}) receive a single date, not a range, so they do not accept it.

## Date keywords

When `TValue` is `DateTime`, `DateTimeOffset` or `DateOnly`, or their nullable versions, these keywords are ranges:

| Keyword | Range |
| --- | --- |
| `today` | The current day. |
| `yesterday` | The previous day. |
| `this_week` or `"this week"` | From Monday to Sunday of the current week. |
| `this_month` or `"this month"` | The current month. |
| `last_month` or `"last month"` | The previous month. |
| `this_year` or `"this year"` | The current year. |
| `last_year` or `"last year"` | The previous year. |

Days, weeks, months and years are in UTC unless you [choose a time zone](#time-zone), and the keywords are case-insensitive. They work with [AddRangeHandler](cref:Meziantou.Framework.SimpleQueryLanguage.QueryBuilder{T}.AddRangeHandler) and with [ExpressionQueryBuilder\<T\>.AddHandler\<TValue\>](cref:Meziantou.Framework.SimpleQueryLanguage.ExpressionQueryBuilder{T}.AddHandler). The other handlers of [QueryBuilder\<T\>](cref:Meziantou.Framework.SimpleQueryLanguage.QueryBuilder{T}) receive a single date, not a range, so they do not accept them.

## Relative dates

`@today` is the start of the current day, in UTC or in the [time zone](#time-zone) of the builder. Follow it with an offset in days (`d`) or weeks (`w`): `@today-3d`, `@today+1w`. A relative date is a value like any other date, so it works with every operator and as a bound of a range: `created>=@today-1w`, `created:@today-4w..@today-2w`.

## The current time

The keywords and relative dates use the current time when `Build` runs. Pass a `TimeProvider` to the constructor of the builder to choose it, for instance to test a query:

<!-- ref:../../tests/Meziantou.Framework.SimpleQueryLanguage.Tests/QueryBuilderTests.cs;region=QueryBuilder_RelativeDates;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

`FakeTimeProvider` comes from the `Microsoft.Extensions.TimeProvider.Testing` package. Without a `TimeProvider`, the builders use `TimeProvider.System`.

A query built yesterday still means yesterday's `today`: build the query again when it is kept for a long time.

## Time zone

By default, a day runs from midnight to midnight UTC. For a user in another time zone, the evening already belongs to the next UTC day, so `created:today` would miss the issues of their morning. Pass their time zone to the constructor of the builder, with the `TimeProvider` (or `null` for `TimeProvider.System`):

<!-- ref:../../tests/Meziantou.Framework.SimpleQueryLanguage.Tests/QueryBuilderTests.cs;region=QueryBuilder_TimeZone;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

In a web application, read the time zone from the user's settings, for instance with `TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles")`. The time zone changes how the keywords and relative dates are turned into values:

| Type | Value |
| --- | --- |
| `DateTime` | The instant the day starts in the time zone, in UTC (`DateTimeKind.Utc`), like the dates written in a query. |
| `DateTimeOffset` | The instant the day starts, with the offset of the time zone at that instant. |
| `DateOnly` | The date in the time zone. |

Days follow the daylight saving time of the zone: a day can last 23 or 25 hours, and when clocks skip midnight the day starts at the first time that exists. The dates written in a query, such as `2026-03-18`, are not affected: a value without an offset is still read as UTC.

## Parse your own values

Pass a [ScalarParser\<TValue\>](cref:Meziantou.Framework.SimpleQueryLanguage.ScalarParser{T}) to a handler to accept values of your own. It works like a `TryParse` method, and is also used for the bounds of a range:

<!-- ref:../../tests/Meziantou.Framework.SimpleQueryLanguage.Tests/QueryBuilderTests.cs;region=QueryBuilder_CustomParser;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

For a date type, the keywords and relative dates are tried before your parser, and a [month](#months) after it, when your parser rejects the value.
