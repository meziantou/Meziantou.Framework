using System.Globalization;
using Meziantou.Framework.Diagrams.Rendering;

namespace Meziantou.Framework.Diagrams.Tests;

public sealed class GanttDiagramTests
{
    [Fact]
    public void GanttDiagram()
    {
        #region Diagrams_GanttDiagram
        var diagram = new GanttDiagram
        {
            Title = "Release plan",
            AxisFormat = "%b %d",
            TickInterval = new GanttTickInterval(1, GanttTimeUnit.Week),
        };
        diagram.Excludes.Add("weekends");

        var design = diagram.AddSection("Design");
        var specification = design.AddTask("Specification");
        specification.Id = "spec";
        specification.Start = new DateTime(2024, 3, 4);
        specification.Duration = new GanttDuration(5, GanttTimeUnit.Day);
        specification.IsDone = true;
        var review = design.AddTask("Review");
        review.Id = "review";
        review.After.Add("spec");
        review.Duration = new GanttDuration(2, GanttTimeUnit.Day);
        review.IsActive = true;

        var development = diagram.AddSection("Development");
        var api = development.AddTask("API");
        api.Id = "api";
        api.After.Add("review");
        api.Duration = new GanttDuration(2, GanttTimeUnit.Week);
        api.IsCritical = true;
        var client = development.AddTask("Client");
        client.Start = new DateTime(2024, 3, 18);
        client.End = new DateTime(2024, 3, 29);

        var release = development.AddTask("Release");
        release.Id = "release";
        release.After.Add("api");
        release.Duration = new GanttDuration(0, GanttTimeUnit.Day);
        release.IsMilestone = true;
        #endregion

        Assert.Same(review, diagram.Find("review"));
        Assert.Equal(["Specification", "Review", "API", "Client", "Release"], diagram.EnumerateTasks().Select(task => task.Name.Text));
        DiagramAssert.Svg(diagram, "GanttDiagram");
    }

    [Fact]
    public void Schedule()
    {
        var diagram = new GanttDiagram();
        var first = diagram.AddTask("First");
        first.Id = "a";
        first.Start = new DateTime(2024, 1, 1);
        first.Duration = new GanttDuration(3, GanttTimeUnit.Day);
        var second = diagram.AddTask("Second");
        second.Duration = new GanttDuration(12, GanttTimeUnit.Hour);
        var third = diagram.AddTask("Third");
        third.Id = "c";
        third.After.Add("a");
        third.After.Add("task1");
        third.End = new DateTime(2024, 1, 10);
        var fourth = diagram.AddTask("Fourth");
        fourth.Start = new DateTime(2023, 12, 30);
        fourth.Until.Add("c");
        var month = diagram.AddTask("Month");
        month.Start = new DateTime(2024, 1, 31);
        month.Duration = new GanttDuration(1.5, GanttTimeUnit.Month);

        var schedule = GanttSchedule.Compute(diagram);
        Assert.Equal(
            [
                (new DateTime(2024, 1, 1), new DateTime(2024, 1, 4)),
                (new DateTime(2024, 1, 4), new DateTime(2024, 1, 4, 12, 0, 0)),
                (new DateTime(2024, 1, 4, 12, 0, 0), new DateTime(2024, 1, 10)),
                (new DateTime(2023, 12, 30), new DateTime(2024, 1, 4, 12, 0, 0)),
                (new DateTime(2024, 1, 31), new DateTime(2024, 2, 29)),
            ],
            schedule.Select(task => (task.Start, task.End)));
    }

    [Fact]
    public void ScheduleWithExclusionsAndInclusiveEndDates()
    {
        var diagram = new GanttDiagram { InclusiveEndDates = true };
        diagram.Excludes.Add("weekends");
        diagram.Excludes.Add("2024-01-10");
        var extended = diagram.AddTask("Extended");
        extended.Start = new DateTime(2024, 1, 4);
        extended.Duration = new GanttDuration(3, GanttTimeUnit.Day);
        var inclusive = diagram.AddTask("Inclusive");
        inclusive.Start = new DateTime(2024, 1, 8);
        inclusive.End = new DateTime(2024, 1, 9);

        var schedule = GanttSchedule.Compute(diagram);

        // Thursday, Friday, then the weekend is skipped: the task ends on Tuesday
        Assert.Equal((new DateTime(2024, 1, 4), new DateTime(2024, 1, 9)), (schedule[0].Start, schedule[0].End));

        // A manual end date is not extended, but the inclusive end adds a day
        Assert.Equal((new DateTime(2024, 1, 8), new DateTime(2024, 1, 10)), (schedule[1].Start, schedule[1].End));
    }

    [Theory]
    [InlineData("YYYY-MM-DD", 9)]
    [InlineData("YYYY/MM/DD", 11)]
    [InlineData("DD/MM/YYYY", 11)]
    public void OnlyTheEndDatesWithDashesIgnoreTheExcludedDays(string format, int expectedDay)
    {
        var diagram = new GanttDiagram { DateFormat = format };
        diagram.Excludes.Add("weekends");
        var task = diagram.AddTask("A");
        task.Start = new DateTime(2024, 1, 4);
        task.End = new DateTime(2024, 1, 9);
        Assert.Equal(new DateTime(2024, 1, expectedDay), Assert.Single(GanttSchedule.Compute(diagram)).End);
    }

    [Fact]
    public void UntilNeedsOnlyTheStartOfItsTarget()
    {
        // Each task ends at the start of the next one, whose start does not depend on that end
        var diagram = new GanttDiagram();
        var a = diagram.AddTask("A");
        a.Id = "a";
        a.Start = new DateTime(2024, 1, 1);
        a.Until.Add("b");
        var b = diagram.AddTask("B");
        b.Id = "b";
        b.Start = new DateTime(2024, 1, 5);
        b.Until.Add("c");
        var c = diagram.AddTask("C");
        c.Id = "c";
        c.After.Add("a");
        c.Duration = new GanttDuration(1, GanttTimeUnit.Day);

        var schedule = GanttSchedule.Compute(diagram);
        Assert.Equal(
            [
                (new DateTime(2024, 1, 1), new DateTime(2024, 1, 5)),
                (new DateTime(2024, 1, 5), new DateTime(2024, 1, 5)),
                (new DateTime(2024, 1, 5), new DateTime(2024, 1, 6)),
            ],
            schedule.Select(task => (task.Start, task.End)));
    }

    [Fact]
    public void Cycles()
    {
        var diagram = new GanttDiagram();
        var a = diagram.AddTask("A");
        a.Id = "a";
        a.After.Add("b");
        a.Duration = new GanttDuration(1, GanttTimeUnit.Day);
        var b = diagram.AddTask("B");
        b.Id = "b";
        b.After.Add("a");
        b.Duration = new GanttDuration(1, GanttTimeUnit.Day);

        var schedule = GanttSchedule.Compute(diagram);
        Assert.All(schedule, task => Assert.Equal(new DateTime(1970, 1, 1), task.Start));
        Assert.DoesNotContain("NaN", diagram.ToSvg(), StringComparison.Ordinal);
    }

    [Fact]
    public void TasksAfterACycleFollowIt()
    {
        var diagram = new GanttDiagram();
        AddTask(diagram, "origin", days: 1).Start = new DateTime(2025, 1, 1);
        AddTask(diagram, "a", days: 2, "b");
        AddTask(diagram, "b", days: 3, "a");
        AddTask(diagram, "previous", days: 1);
        AddTask(diagram, "c", days: 1, "a");
        AddTask(diagram, "d", days: 1, "c", "b");

        // Only the tasks of the cycle, a and b, start at the start of the chart
        Assert.Equal(
            [
                ("origin", new DateTime(2025, 1, 1), new DateTime(2025, 1, 2)),
                ("a", new DateTime(2025, 1, 1), new DateTime(2025, 1, 3)),
                ("b", new DateTime(2025, 1, 1), new DateTime(2025, 1, 4)),
                ("previous", new DateTime(2025, 1, 4), new DateTime(2025, 1, 5)),
                ("c", new DateTime(2025, 1, 3), new DateTime(2025, 1, 4)),
                ("d", new DateTime(2025, 1, 4), new DateTime(2025, 1, 5)),
            ],
            GanttSchedule.Compute(diagram).Select(task => (task.Task.Id, task.Start, task.End)));
    }

    [Fact]
    public void TaskBeforeTwoCyclesFollowsThem()
    {
        var diagram = new GanttDiagram();
        AddTask(diagram, "last", days: 1, "b", "d");
        AddTask(diagram, "a", days: 1, "b");
        AddTask(diagram, "b", days: 2, "a");
        AddTask(diagram, "c", days: 3, "d");
        AddTask(diagram, "d", days: 4, "c");
        AddTask(diagram, "self", days: 5, "self");

        var schedule = GanttSchedule.Compute(diagram);
        Assert.Equal(new DateTime(1970, 1, 5), schedule[0].Start);
        Assert.All(schedule.Skip(1), task => Assert.Equal(new DateTime(1970, 1, 1), task.Start));
    }

    [Fact]
    public void TaskAfterACycleThroughUntilFollowsIt()
    {
        // The end of a is the start of b, which is after the end of a
        var diagram = new GanttDiagram();
        var a = AddTask(diagram, "a", days: 1);
        a.Start = new DateTime(2025, 1, 1);
        a.Until.Add("b");
        AddTask(diagram, "b", days: 2, "a");
        AddTask(diagram, "c", days: 1, "b");

        Assert.Equal(
            [
                (new DateTime(2025, 1, 1), new DateTime(2025, 1, 1)),
                (new DateTime(2025, 1, 1), new DateTime(2025, 1, 3)),
                (new DateTime(2025, 1, 3), new DateTime(2025, 1, 4)),
            ],
            GanttSchedule.Compute(diagram).Select(task => (task.Start, task.End)));
    }

    private static GanttTask AddTask(GanttDiagram diagram, string id, int days, params string[] after)
    {
        var task = diagram.AddTask(id);
        task.Id = id;
        task.Duration = new GanttDuration(days, GanttTimeUnit.Day);
        foreach (var reference in after)
        {
            task.After.Add(reference);
        }

        return task;
    }

    [Theory]
    [InlineData("YYYY-MM-DD", "2024-03-05")]
    [InlineData("YYYY-MM-DD HH:mm:ss", "2024-03-05 14:07:09")]
    [InlineData("DD/MM/YY", "05/03/24")]
    [InlineData("D MMM YYYY", "5 Mar 2024")]
    [InlineData("dddd, MMMM Do", "Tuesday, March 5th")]
    [InlineData("h:mm A", "2:07 PM")]
    [InlineData("[Week] Q YYYY", "Week 1 2024")]
    [InlineData("X", "1709647629")]
    [InlineData("x", "1709647629000")]
    [InlineData("YYYY-M-D H:m:s.SSS SS S", "2024-3-5 14:7:9.000 00 0")]
    [InlineData("ddd dd d hh kk k a Z ZZ", "Tue Tu 2 02 14 14 pm +00:00 +0000")]
    public void FormatDates(string format, string expected)
    {
        Assert.Equal(expected, new GanttDateFormat(format).Format(new DateTime(2024, 3, 5, 14, 7, 9)));
    }

    [Theory]
    [InlineData("YYYY-MM-DD", "2024-02-29", "2024-02-29T00:00:00")]
    [InlineData("YYYY-MM-DD", "2024-01-06T10:30", "2024-01-06T10:30:00")]
    [InlineData("DD/MM/YYYY HH:mm", "05/03/2024 14:07", "2024-03-05T14:07:00")]
    [InlineData("HH:mm", "17:49", "1970-01-01T17:49:00")]
    [InlineData("YYYY", "1913", "1913-01-01T00:00:00")]
    [InlineData("X", "71", "1970-01-01T00:01:11")]
    [InlineData("hh:mm a", "02:07 pm", "1970-01-01T14:07:00")]
    public void ParseDates(string format, string text, string expected)
    {
        var diagram = new GanttDiagram { DateFormat = format };
        Assert.True(diagram.TryParseDate(text, out var date));
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Theory]
    [InlineData("YYYY-MM-DD", "2023-02-29")]
    [InlineData("YYYY-MM-DD", "2024-1-5-6")]
    [InlineData("YYYY-MM-DD", "after a")]
    [InlineData("DD/MM/YYYY", "32/01/2024")]
    [InlineData("HH:mm", "25:00")]
    public void InvalidDates(string format, string text)
    {
        var diagram = new GanttDiagram { DateFormat = format };
        Assert.False(diagram.TryParseDate(text, out _));
    }

    [Fact]
    public void DatesThatTheFormatCannotRepresentAreWrittenAsIso()
    {
        // The format has no time: the time would be lost
        var diagram = new GanttDiagram();
        Assert.Equal("2024-03-05", diagram.FormatDate(new DateTime(2024, 3, 5)));
        Assert.Equal("2024-03-05T14:07:09.000", diagram.FormatDate(new DateTime(2024, 3, 5, 14, 7, 9)));

        // The day of the week alone does not parse back
        diagram.DateFormat = "dddd";
        Assert.Equal("2024-03-05T00:00:00.000", diagram.FormatDate(new DateTime(2024, 3, 5)));
    }

    [Theory]
    [InlineData("%Y-%m-%d", "2024-03-05")]
    [InlineData("%b %e", "Mar  5")]
    [InlineData("%a %A %B", "Tue Tuesday March")]
    [InlineData("%H:%M:%S.%L", "14:07:09.000")]
    [InlineData("%I %p %j", "02 PM 065")]
    [InlineData("%-d/%-m %y %%", "5/3 24 %")]
    [InlineData("%U %W %V %u %w", "09 10 10 2 2")]
    public void FormatAxisLabels(string format, string expected)
    {
        Assert.Equal(expected, GanttTimeFormat.Format(format, new DateTime(2024, 3, 5, 14, 7, 9)));
    }

    [Fact]
    public void AxisTicks()
    {
        // As d3, about ten ticks: every other day for a month, every week (on Sunday) for two months
        var days = GanttTimeAxis.GetTicks(new DateTime(2024, 1, 1), new DateTime(2024, 1, 20), interval: null, DayOfWeek.Sunday);
        Assert.Equal([1, 3, 5, 7, 9, 11, 13, 15, 17, 19], days.Select(day => day.Day));
        var weeks = GanttTimeAxis.GetTicks(new DateTime(2024, 1, 1), new DateTime(2024, 3, 1), interval: null, DayOfWeek.Monday);
        Assert.Equal([7, 14, 21, 28, 4, 11, 18, 25], weeks.Select(day => day.Day));

        var mondays = GanttTimeAxis.GetTicks(new DateTime(2024, 1, 1), new DateTime(2024, 1, 20), new GanttTickInterval(1, GanttTimeUnit.Week), DayOfWeek.Monday);
        Assert.Equal([new DateTime(2024, 1, 1), new DateTime(2024, 1, 8), new DateTime(2024, 1, 15)], mondays);

        var months = GanttTimeAxis.GetTicks(new DateTime(2024, 1, 15), new DateTime(2024, 12, 1), new GanttTickInterval(3, GanttTimeUnit.Month), DayOfWeek.Sunday);
        Assert.Equal([new DateTime(2024, 4, 1), new DateTime(2024, 7, 1), new DateTime(2024, 10, 1)], months);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(24)]
    public void AxisTicksOfTwelveMonthsOrMoreAreEveryYear(int months)
    {
        // As d3, the month of a tick is a multiple of the interval: January only
        var interval = new GanttTickInterval(months, GanttTimeUnit.Month);
        var ticks = GanttTimeAxis.GetTicks(new DateTime(2023, 6, 15), new DateTime(2026, 2, 1), interval, DayOfWeek.Sunday);
        Assert.Equal([new DateTime(2024, 1, 1), new DateTime(2025, 1, 1), new DateTime(2026, 1, 1)], ticks);
    }

    [Fact]
    public void AxisTicksNearTheFirstYear()
    {
        // 0001-01-01 is a Monday: the first Sunday is January 7
        var sundays = GanttTimeAxis.GetTicks(DateTime.MinValue, new DateTime(1, 1, 15), new GanttTickInterval(1, GanttTimeUnit.Week), DayOfWeek.Sunday);
        Assert.Equal([new DateTime(1, 1, 7), new DateTime(1, 1, 14)], sundays);
        var mondays = GanttTimeAxis.GetTicks(DateTime.MinValue, new DateTime(1, 1, 15), new GanttTickInterval(1, GanttTimeUnit.Week), DayOfWeek.Monday);
        Assert.Equal([new DateTime(1, 1, 1), new DateTime(1, 1, 8), new DateTime(1, 1, 15)], mondays);

        var years = GanttTimeAxis.GetTicks(DateTime.MinValue, new DateTime(25, 1, 1), interval: null, DayOfWeek.Sunday);
        Assert.Equal([2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24], years.Select(year => year.Year));
        Assert.All(years, year => Assert.Equal((1, 1), (year.Month, year.Day)));

        // The ticks are at the multiples of 7 seconds from 1970-01-01
        var milliseconds = GanttTimeAxis.GetTicks(DateTime.MinValue, DateTime.MinValue.AddSeconds(20), new GanttTickInterval(7000, GanttTimeUnit.Millisecond), DayOfWeek.Sunday);
        Assert.Equal([4, 11, 18], milliseconds.Select(date => date.Second));
        Assert.All(milliseconds, date => Assert.Equal(0, (date - DateTime.UnixEpoch).Ticks % TimeSpan.FromSeconds(7).Ticks));
    }

    [Fact]
    public void CompactModeTopAxisAndToday()
    {
        var diagram = new GanttDiagram
        {
            Compact = true,
            TopAxis = true,
            Today = new DateTime(2024, 1, 12),
            TodayMarkerStyle = new DiagramStyle { Stroke = (SceneColor)"#00ff00", StrokeWidth = 5 },
            Width = 800,
        };
        var section = diagram.AddSection("Work");
        foreach (var (name, start, days) in new[] { ("A", 1, 5), ("B", 8, 5), ("C", 3, 10) })
        {
            var task = section.AddTask(name);
            task.Start = new DateTime(2024, 1, start);
            task.Duration = new GanttDuration(days, GanttTimeUnit.Day);
        }

        var vertical = section.AddTask("Freeze");
        vertical.Start = new DateTime(2024, 1, 10);
        vertical.Duration = new GanttDuration(0, GanttTimeUnit.Day);
        vertical.IsVertical = true;

        var schedule = GanttSchedule.Compute(diagram);
        Assert.Equal(3, schedule.Count(task => !task.Task.IsVertical));
        var svg = diagram.ToSvg();
        Assert.Contains("stroke=\"#00ff00\"", svg, StringComparison.Ordinal);
        DiagramAssert.Svg(svg);

        diagram.HideTodayMarker = true;
        Assert.DoesNotContain("stroke=\"#00ff00\"", diagram.ToSvg(), StringComparison.Ordinal);
    }

    [Fact]
    public void Themes()
    {
        var diagram = new GanttDiagram { Theme = DiagramTheme.Dark };
        var done = diagram.AddTask("Done");
        done.Start = new DateTime(2024, 1, 1);
        done.Duration = new GanttDuration(2, GanttTimeUnit.Day);
        done.IsDone = true;
        var active = diagram.AddTask("Active");
        active.Duration = new GanttDuration(2, GanttTimeUnit.Day);
        active.IsActive = true;
        var critical = diagram.AddTask("Critical");
        critical.Duration = new GanttDuration(2, GanttTimeUnit.Day);
        critical.IsCritical = true;
        DiagramAssert.Svg(diagram);
    }

    [Fact]
    public void Validation()
    {
        var diagram = new GanttDiagram();
        Assert.Throws<ArgumentException>("value", () => diagram.DateFormat = "YYYY,MM");
        Assert.Throws<ArgumentException>("value", () => diagram.DateFormat = " YYYY");
        Assert.Throws<ArgumentOutOfRangeException>("value", () => diagram.WeekendStart = DayOfWeek.Monday);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => diagram.Width = 10);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new GanttDuration(-1, GanttTimeUnit.Day));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new GanttDuration(double.NaN, GanttTimeUnit.Day));
        Assert.Throws<ArgumentOutOfRangeException>("count", () => new GanttTickInterval(0, GanttTimeUnit.Day));
        Assert.Throws<ArgumentOutOfRangeException>("unit", () => new GanttTickInterval(1, GanttTimeUnit.Year));
    }

    [Fact]
    public void EmptyDiagram()
    {
        var svg = new GanttDiagram { Title = "Empty" }.ToSvg();
        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void TodayOutsideOfTheAxisDoesNotChangeTheSize()
    {
        var expected = Create(today: null);
        Assert.Equal(expected, Create(new DateTime(2014, 1, 5)));
        Assert.Equal(expected, Create(new DateTime(2013, 1, 6)));
        Assert.Equal(expected, Create(new DateTime(2024, 1, 9)));
        Assert.Equal(expected, Create(DateTime.MaxValue));
        Assert.Equal(expected, Create(DateTime.MinValue));

        var inside = Create(new DateTime(2014, 1, 7));
        Assert.Contains("class=\"today", inside, StringComparison.Ordinal);
        Assert.Equal(expected.Split('>')[0], inside.Split('>')[0]);

        static string Create(DateTime? today)
        {
            var diagram = new GanttDiagram { Today = today };
            var task = diagram.AddTask("T");
            task.Start = new DateTime(2014, 1, 6);
            task.End = new DateTime(2014, 1, 9);
            return diagram.ToSvg();
        }
    }

    [Theory]
    [InlineData("weekends", "", "2000-01-03", 21_914, "00:00")]
    [InlineData("sunday", "", "2024-02-28", 40, "12:30")]
    [InlineData("weekends,2024-03-01,2024-03-04,2024-05-20", "2024-03-02", "2024-02-23", 100, "00:00")]
    [InlineData("monday,tuesday,wednesday,thursday,friday,saturday", "", "2024-01-01", 30, "08:00")]
    [InlineData("monday,tuesday,wednesday,thursday,friday,saturday,sunday", "2024-01-05,2024-02-01,2024-02-09", "2024-01-05", 2, "00:00")]
    [InlineData("2024-01-02,2024-01-03", "", "2024-01-02", 1, "00:00")]
    [InlineData("weekends", "2024-01-07", "2024-01-05", 8, "23:59")]
    public void EndOfATaskMatchesAReferenceLoop(string excludes, string includes, string start, int days, string time)
    {
        var diagram = new GanttDiagram();
        foreach (var value in excludes.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            diagram.Excludes.Add(value);
        }

        foreach (var value in includes.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            diagram.Includes.Add(value);
        }

        var task = diagram.AddTask("T");
        task.Start = DateTime.ParseExact(start + " " + time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        task.Duration = new GanttDuration(days, GanttTimeUnit.Day);

        // A day is added to the task for each excluded day it covers
        var expected = task.Start.Value.AddDays(days);
        for (var day = task.Start.Value.AddDays(1); day <= expected; day = day.AddDays(1))
        {
            if (IsExcluded(day))
            {
                expected = expected.AddDays(1);
            }
        }

        Assert.Equal(expected, GanttSchedule.Compute(diagram)[0].End);

        bool IsExcluded(DateTime day)
        {
            var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var name = day.DayOfWeek.ToString().ToLowerInvariant();
            if (diagram.Includes.Contains(date))
                return false;

            return diagram.Excludes.Contains(date) || diagram.Excludes.Contains(name) || (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday && diagram.Excludes.Contains("weekends"));
        }
    }

    [Fact]
    public void TaskKeepsItsEndWhenAllTheDaysAreExcluded()
    {
        var diagram = new GanttDiagram();
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            diagram.Excludes.Add(day.ToString());
        }

        var task = diagram.AddTask("T");
        task.Start = new DateTime(2014, 1, 6);
        task.Duration = new GanttDuration(3, GanttTimeUnit.Day);
        Assert.Equal(new DateTime(2014, 1, 9), GanttSchedule.Compute(diagram)[0].End);
        Assert.NotEmpty(diagram.ToSvg());
    }

    [Fact]
    public void LongTasksWithExcludedDaysAreScheduledQuickly()
    {
        var diagram = new GanttDiagram();
        diagram.Excludes.Add("weekends");
        for (var i = 0; i < 2_000; i++)
        {
            var task = diagram.AddTask("A");
            task.Start = new DateTime(2014, 1, 6);
            task.Duration = new GanttDuration(90, GanttTimeUnit.Year);
        }

        // Each day of a task took about 335 bytes: the tasks have 90 million days
        GanttSchedule.Compute(diagram);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        GanttSchedule.Compute(diagram);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 20_000_000);
    }

    [Fact]
    public void LongTasksComparedWithTheListedDatesAllocateLittle()
    {
        // The format does not tell which days are excluded: each of the 730,000 days is formatted, which took 366 MB. The JIT
        // allocates a little in the code that it has not optimized yet.
        var diagram = new GanttDiagram { DateFormat = "YYYY Q Do [day of a task whose dates have a long text]" };
        diagram.Excludes.Add("2014 1 7th day of a task whose dates have a long text");
        diagram.Excludes.Add("0014-01-08");
        var task = diagram.AddTask("A");
        task.Start = new DateTime(14, 1, 6);
        task.End = new DateTime(2014, 1, 8);
        GanttSchedule.Compute(diagram);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var end = GanttSchedule.Compute(diagram)[0].End;
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 200_000_000);
        Assert.Equal(new DateTime(2014, 1, 10), end);
    }

    [Fact]
    public void LongDateFormatLimitsTheDaysComparedWithTheListedDates()
    {
        var diagram = new GanttDiagram { DateFormat = "D" + new string('-', 40_000) };
        diagram.Excludes.Add("1");
        var task = diagram.AddTask("A");
        task.Start = new DateTime(14, 1, 6);
        task.End = new DateTime(2014, 1, 8);
        Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());

        task.Start = new DateTime(2014, 1, 6);
        Assert.NotEmpty(diagram.ToSvg());
    }

    [Theory]
    [InlineData(60, GanttTimeUnit.Second, 6, 1)]
    [InlineData(1_000, GanttTimeUnit.Minute, 6_940, 1_000)]
    [InlineData(48, GanttTimeUnit.Hour, 3_000, 2_880)]
    [InlineData(14, GanttTimeUnit.Day, 3_000, 20_160)]
    public void TicksOfASmallUnitGoToTheEndOfTheAxis(int count, GanttTimeUnit unit, int days, int intervalInMinutes)
    {
        var start = new DateTime(2014, 1, 1);
        var end = start.AddDays(days);
        var ticks = GanttTimeAxis.GetTicks(start, end, new GanttTickInterval(count, unit), DayOfWeek.Sunday);
        Assert.NotEmpty(ticks);

        // The automatic interval, for too many ticks, is a year at most here
        var last = end - ticks[^1];
        Assert.True(last < TimeSpan.FromMinutes(Math.Max(intervalInMinutes, ticks.Count > 100 ? 0 : 366 * 24 * 60) + 1), $"The last tick is {last} before the end, and there are {ticks.Count} ticks");
        Assert.InRange(ticks.Count, 2, 10_001);
    }

    [Theory]
    [InlineData("X")]
    [InlineData("x")]
    public void TimestampsBeforeTheFirstYearAreInvalid(string format)
    {
        var diagram = new GanttDiagram { DateFormat = format };
        Assert.False(diagram.TryParseDate("-62135596800001", out _));
        Assert.False(diagram.TryParseDate("-99999999999999999", out _));
        Assert.True(diagram.TryParseDate("0", out var date));
        Assert.Equal(new DateTime(1970, 1, 1), date);
    }

    [Theory]
    [InlineData("YYYY-MM-DDTHH:mm:ssZ", "2024-01-01T10:00:00+02:00", "2024-01-01T08:00:00.000")]
    [InlineData("YYYY-MM-DDTHH:mm:ssZ", "2024-01-01T10:00:00Z", "2024-01-01T10:00:00.000")]
    [InlineData("YYYY-MM-DDTHH:mm:ssZ", "2024-01-01T23:00:00-05:30", "2024-01-02T04:30:00.000")]
    [InlineData("YYYY-MM-DD HH:mm ZZ", "2024-01-01 10:00 +0200", "2024-01-01T08:00:00.000")]
    [InlineData("YYYY-MM-DD HH:mm:ss.S", "2024-01-01 10:00:00.2", "2024-01-01T10:00:00.200")]
    [InlineData("YYYY-MM-DD HH:mm:ss.SS", "2024-01-01 10:00:00.25", "2024-01-01T10:00:00.250")]
    [InlineData("YYYY-MM-DD HH:mm:ss.SSS", "2024-01-01 10:00:00.257", "2024-01-01T10:00:00.257")]
    [InlineData("DD/MM/YYYY", "2024-01-01 10:00", "2024-01-01T10:00:00.000")]
    [InlineData("DD/MM/YYYY", "2024-1-5", "2024-01-05T00:00:00.000")]
    [InlineData("DD/MM/YYYY", "2024/01/05 9:30:15.2", "2024-01-05T09:30:15.200")]
    [InlineData("DD/MM/YYYY", "2024-01-05T09:30+01:00", "2024-01-05T08:30:00.000")]
    [InlineData("DD/MM/YYYY", "2024-01-05T09:30:00.1234567Z", "2024-01-05T09:30:00.123")]
    public void DatesWithOffsetsFractionsAndIsoForms(string format, string text, string expected)
    {
        var diagram = new GanttDiagram { DateFormat = format };
        Assert.True(diagram.TryParseDate(text, out var date));
        Assert.Equal(expected, date.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
        Assert.True(diagram.TryParseDate(diagram.FormatDate(date), out var parsed));
        Assert.Equal(date, parsed);
    }

    [Theory]
    [InlineData("YYYY-MM-DDZ", "2024-01-01+2:00")]
    [InlineData("YYYY-MM-DDZ", "2024-01-01+24:00")]
    [InlineData("YYYY-MM-DDZ", "0001-01-01+01:00")]
    [InlineData("YYYY-MM-DDZ", "9999-12-31T23:59:59-01:00")]
    [InlineData("HH:mm", "2024-01/05")]
    [InlineData("HH:mm", "2024-01-05T")]
    [InlineData("HH:mm", "2024-01-05Z")]
    [InlineData("HH:mm", "2024-01-05T10")]
    [InlineData("HH:mm", "2024-02-30")]
    [InlineData("HH:mm", "2024-01-05T10:00x")]
    public void InvalidOffsetsAndIsoForms(string format, string text)
    {
        Assert.False(new GanttDiagram { DateFormat = format }.TryParseDate(text, out _));
    }
}
