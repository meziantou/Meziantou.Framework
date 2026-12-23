---
title: Dates, numbers and ranges
description: Find the start or end of a week, month or year, check that a value is in a range, copy a sign, and generate random values.
---

## Start and end of a period

<!-- ref:../../tests/Meziantou.Framework.Tests/DateTimeUtilitiesTests.cs;region=DateTimeExtensions_StartAndEnd;format=md-fenced-code-block;dedent=true -->
```csharp
var date = new DateTime(2026, 10, 29, 14, 30, 15, 250); // A Thursday

// StartOfWeek keeps the time of day
Assert.Equal(new DateTime(2026, 10, 26, 14, 30, 15, 250), date.StartOfWeek(DayOfWeek.Monday));

// StartOfMonth and StartOfYear return midnight, unless keepTime is true
Assert.Equal(new DateTime(2026, 10, 1), date.StartOfMonth());
Assert.Equal(new DateTime(2026, 10, 1, 14, 30, 15, 250), date.StartOfMonth(keepTime: true));
Assert.Equal(new DateTime(2026, 1, 1), date.StartOfYear());

// EndOfMonth returns midnight of the last day of the month
Assert.Equal(new DateTime(2026, 10, 31), date.EndOfMonth());

// TruncateMilliseconds removes everything below the second
Assert.Equal(new DateTime(2026, 10, 29, 14, 30, 15), date.TruncateMilliseconds());
```
<!-- endref -->

| Method | Returns |
| --- | --- |
| `StartOfWeek(DayOfWeek)` | The last given day of the week on or before the date, at the same time of day |
| [StartOfWeek()](cref:Meziantou.Framework.DateTimeExtensions.StartOfWeek) | The same, with the first day of the week of the current culture |
| [StartOfMonth()](cref:Meziantou.Framework.DateTimeExtensions.StartOfMonth), [StartOfYear()](cref:Meziantou.Framework.DateTimeExtensions.StartOfYear) | The first day of the month or the year, at midnight |
| `StartOfMonth(keepTime: true)`, `StartOfYear(keepTime: true)` | The first day of the month or the year, at the same time of day |
| [EndOfMonth()](cref:Meziantou.Framework.DateTimeExtensions.EndOfMonth) | The last day of the month, at midnight |
| [TruncateMilliseconds()](cref:Meziantou.Framework.DateTimeExtensions.TruncateMilliseconds) | The date without its fraction of a second |

- [StartOfWeek](cref:Meziantou.Framework.DateTimeExtensions.StartOfWeek) keeps the time of day: use `.Date` on the result to get midnight.
- [EndOfMonth](cref:Meziantou.Framework.DateTimeExtensions.EndOfMonth) returns midnight of the last day, not the last moment of the month. To select the dates of a month, compare with the start of the next month instead: `date >= start && date < start.AddMonths(1)`.
- The results keep the `Kind` of the date (`Utc`, `Local` or `Unspecified`).
- [StartOfWeek()](cref:Meziantou.Framework.DateTimeExtensions.StartOfWeek) depends on the current culture: Monday in most of Europe, Sunday in the United States. Pass the day explicitly when the result must not depend on the user's settings.

## Ranges

[Range\<T\>](cref:Meziantou.Framework.Range{T}) holds two bounds, [From](cref:Meziantou.Framework.Range{T}.From) and [To](cref:Meziantou.Framework.Range{T}.To), of any type that implements `IComparable<T>`, and checks whether a value or another range is between them. [Range.Create](cref:Meziantou.Framework.Range.Create) infers the type of the bounds:

<!-- ref:../../tests/Meziantou.Framework.Tests/RangeTests.cs;region=Range_Boundaries;format=md-fenced-code-block;dedent=true -->
```csharp
var range = Range.Create(1, 10);

Assert.True(range.IsInRangeInclusive(10));       // 1 <= value <= 10
Assert.False(range.IsInRangeExclusive(10));      // 1 < value < 10
Assert.True(range.IsInRangeLowerInclusive(1));   // 1 <= value < 10
Assert.False(range.IsInRangeLowerInclusive(10));
Assert.True(range.IsInRangeUpperInclusive(10));  // 1 < value <= 10

// A range is in another range when both of its bounds are
Assert.True(range.IsInRangeInclusive(Range.Create(2, 5)));
Assert.False(range.IsInRangeInclusive(Range.Create(5, 15)));
```
<!-- endref -->

| Method | Lower bound | Upper bound |
| --- | --- | --- |
| [IsInRangeInclusive](cref:Meziantou.Framework.Range{T}.IsInRangeInclusive) | Included | Included |
| [IsInRangeExclusive](cref:Meziantou.Framework.Range{T}.IsInRangeExclusive) | Excluded | Excluded |
| [IsInRangeLowerInclusive](cref:Meziantou.Framework.Range{T}.IsInRangeLowerInclusive) | Included | Excluded |
| [IsInRangeUpperInclusive](cref:Meziantou.Framework.Range{T}.IsInRangeUpperInclusive) | Excluded | Included |

- Each method has an overload that takes a [Range\<T\>](cref:Meziantou.Framework.Range{T}): it returns `true` when both bounds of that range pass the check.
- For a reference type, such as `string`, a `null` bound is not checked: the range is open on that side. A range that is open on one side is only contained in a range that is open on the same side.
- The constructor throws an `ArgumentException` when [From](cref:Meziantou.Framework.Range{T}.From) is greater than [To](cref:Meziantou.Framework.Range{T}.To).

[Overlaps](cref:Meziantou.Framework.Range{T}.Overlaps) checks whether two ranges have a value in common, and [Intersect](cref:Meziantou.Framework.Range{T}.Intersect) returns the values they have in common, or `null` when they have none. Both include the bounds:

<!-- ref:../../tests/Meziantou.Framework.Tests/RangeTests.cs;region=Range_OverlapsAndIntersect;format=md-fenced-code-block;dedent=true -->
```csharp
var range = Range.Create(1, 10);

Assert.True(range.Overlaps(Range.Create(5, 15)));
Assert.True(range.Overlaps(Range.Create(10, 20))); // The bounds are inclusive
Assert.False(range.Overlaps(Range.Create(11, 20)));

Assert.Equal(Range.Create(5, 10), range.Intersect(Range.Create(5, 15)));
Assert.Null(range.Intersect(Range.Create(11, 20)));
```
<!-- endref -->

- [Range\<T\>](cref:Meziantou.Framework.Range{T}) is a read-only struct. Two ranges are equal when their bounds are equal.

[Meziantou.Framework.Range](cref:Meziantou.Framework.Range) and [Meziantou.Framework.Range\<T\>](cref:Meziantou.Framework.Range{T}) have the same name as `System.Range`, the type of the `..` operator. When both namespaces are imported, qualify the name or add a `using` alias.

## Copy the sign of a number

`MakeSameSignAs(sign)` returns the absolute value of the number with the sign of another one: `5.MakeSameSignAs(-1)` is `-5`, and `(-5).MakeSameSignAs(3)` is `5`. It exists for `int`, `long`, `float`, `double` and `decimal`.

A zero `sign` is positive, so `(-5).MakeSameSignAs(0)` is `5`. For `float`, `double` and `decimal`, which have a negative zero, a negative zero `sign` gives a negative result, like `Math.CopySign`.

For `int` and `long`, `int.MinValue.MakeSameSignAs(-1)` is `int.MinValue`, but a positive or zero `sign` throws an `OverflowException`: the absolute value of `int.MinValue` is not an `int`.

## Random values

[RandomExtensions](cref:Meziantou.Framework.RandomExtensions) adds methods to `Random` for the types it does not cover, and for picking values from a list:

<!-- ref:../../tests/Meziantou.Framework.Tests/RandomExtensionsTests.cs;region=RandomExtensions_Values;format=md-fenced-code-block;dedent=true -->
```csharp
// A seed gives the same values on every run; use Random.Shared otherwise
var random = new Random(42);

// The minimum is inclusive and the maximum is exclusive: a die roll is between 1 and 6
var die = random.NextInt32(1, 7);
Assert.InRange(die, 1, 6);

string[] colors = ["red", "green", "blue"];
Assert.Contains(random.NextFromList(colors), colors);

var code = random.NextString(length: 6, chars: "ABCDEFGHJKLMNPQRSTUVWXYZ23456789");
Assert.HasCount(6, code);

var date = random.NextDateTime(new DateTime(2026, 1, 1), new DateTime(2027, 1, 1));
Assert.Equal(2026, date.Year);
```
<!-- endref -->

| Method | Returns |
| --- | --- |
| [NextBoolean()](cref:Meziantou.Framework.RandomExtensions.NextBoolean) | `true` or `false` |
| [NextByte()](cref:Meziantou.Framework.RandomExtensions.NextByte), [NextSByte()](cref:Meziantou.Framework.RandomExtensions.NextSByte), [NextInt16()](cref:Meziantou.Framework.RandomExtensions.NextInt16), [NextUInt16()](cref:Meziantou.Framework.RandomExtensions.NextUInt16), [NextUInt32()](cref:Meziantou.Framework.RandomExtensions.NextUInt32), [NextUInt64()](cref:Meziantou.Framework.RandomExtensions.NextUInt64) | Any value of the type, `MinValue` and `MaxValue` included |
| `NextByte(min, max)`, `NextSByte(min, max)`, `NextInt16(min, max)`, [NextInt32](cref:Meziantou.Framework.RandomExtensions.NextInt32), `NextUInt16(min, max)`, `NextUInt32(min, max)`, `NextUInt64(min, max)` | An integer, from `min` (included) to `max` (excluded) |
| [NextSingle](cref:Meziantou.Framework.RandomExtensions.NextSingle), [NextDouble](cref:Meziantou.Framework.RandomExtensions.NextDouble), [NextDecimal](cref:Meziantou.Framework.RandomExtensions.NextDecimal) | A number from `min` (included) to `max` (excluded) |
| `NextDateTime(min, max)` | A date from `min` (included) to `max` (excluded) |
| `NextFromList(list)` | A random element of an array, a list, a collection, a span or a memory |
| `NextString(length, chars)` | A string of `length` characters taken from `chars`, which cannot be empty. The method picks UTF-16 code units, so do not use characters that take two of them, such as emojis |
| `NextString(minLength, maxLength, chars)` | The same, with a length from `minLength` to `maxLength`, both included |

- To get any value of the type, call the overload without parameters: the maximum of a range is excluded, so `NextByte(0, 255)` never returns 255.
- [NextInt32](cref:Meziantou.Framework.RandomExtensions.NextInt32) works like `Random.Next`: `min` and `max` default to 0 and `int.MaxValue`, so it returns a non-negative value by default.
- For `long`, use `Random.NextInt64`. `RandomExtensions.NextInt64` is obsolete: `random.NextInt64(...)` always calls the method of `Random`.
- [NextSingle](cref:Meziantou.Framework.RandomExtensions.NextSingle), [NextDouble](cref:Meziantou.Framework.RandomExtensions.NextDouble) and [NextDecimal](cref:Meziantou.Framework.RandomExtensions.NextDecimal) default to 0 and 1, or to the whole range of `decimal`. They work for any range, including `double.MinValue` to `double.MaxValue`. They throw an `ArgumentOutOfRangeException` when `min` is greater than `max`, as does `NextDateTime`. `random.NextSingle()` calls `Random.NextSingle`, which also returns a value from 0 to 1.
- [NextDecimal](cref:Meziantou.Framework.RandomExtensions.NextDecimal) scales the result of `Random.NextDouble`, so it cannot return every value of a large range. [NextUInt64](cref:Meziantou.Framework.RandomExtensions.NextUInt64) uses the 64 bits of a random value.
- `NextFromList` accepts a `List<T>`, a `HashSet<T>` or any other collection. For a collection that is not a list, it enumerates the collection to find the element.
- These methods are not suited for security. Use `System.Security.Cryptography.RandomNumberGenerator` for passwords, tokens or keys.
