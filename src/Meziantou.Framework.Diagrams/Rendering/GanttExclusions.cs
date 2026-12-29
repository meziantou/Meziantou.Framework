using System.Globalization;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Tells whether a day is excluded from the tasks of a Gantt chart, as the <c>isInvalidDate</c> of Mermaid. The days of the
/// week give a pattern that repeats, and the listed dates are the only days that can differ from it, so a long task does
/// not check each of its days.
/// </summary>
internal sealed class GanttExclusions
{
    // The days a chart compares with the listed dates when its date format does not tell which days they are
    private const int MaxComparedDays = 1_000_000;

    // A day counts once more for each time the date format has this length, so a long format does not make the work longer
    private const int ComparedFormatLength = 100;

    private static readonly DateTime LastDay = DateTime.MaxValue.AddDays(-1);

    private readonly GanttDiagram _diagram;
    private readonly HashSet<string> _excludes;
    private readonly HashSet<string> _includes;
    private readonly bool[] _excludedDaysOfWeek = new bool[7];

    /// <summary>The number of excluded days of a week.</summary>
    private readonly int _excludedDaysPerWeek;

    /// <summary>The days that can differ from the pattern of the week, in order, or <see langword="null"/> when they are not known.</summary>
    private readonly List<DateTime>? _listedDays;

    private int _comparedDays;

    public GanttExclusions(GanttDiagram diagram)
    {
        _diagram = diagram;
        _excludes = new HashSet<string>(diagram.Excludes.Select(ToLowerAscii), StringComparer.Ordinal);
        _includes = new HashSet<string>(diagram.Includes.Select(ToLowerAscii), StringComparer.Ordinal);
        for (var i = 0; i < 7; i++)
        {
            var isWeekend = i == (int)diagram.WeekendStart || i == ((int)diagram.WeekendStart + 1) % 7;
            _excludedDaysOfWeek[i] = (isWeekend && _excludes.Contains("weekends")) || _excludes.Contains(ToLowerAscii(GanttDateFormat.DayNames[i]));
        }

        _excludedDaysPerWeek = _excludedDaysOfWeek.Count(excluded => excluded);
        _listedDays = GetListedDays();
    }

    public bool HasExclusions => _excludes.Count > 0;

    public bool HasRules => _excludes.Count > 0 || _includes.Count > 0;

    public bool IsExcluded(DateTime date)
    {
        // A long task compares each of its days when the date format does not tell which ones are listed: no text is allocated
        Span<char> isoDay = stackalloc char[10];
        date.TryFormat(isoDay, out _, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var formatted = new DefaultInterpolatedStringHandler(literalLength: 0, formattedCount: 0, CultureInfo.InvariantCulture, stackalloc char[64]);
        _diagram.AppendDateRaw(ref formatted, date);
        var isExcluded = !Contains(_includes, formatted.Text, isoDay) && (_excludedDaysOfWeek[(int)date.DayOfWeek] || Contains(_excludes, formatted.Text, isoDay));
        formatted.Clear();
        return isExcluded;

        static bool Contains(HashSet<string> texts, ReadOnlySpan<char> formatted, ReadOnlySpan<char> isoDay)
        {
            var lookup = texts.GetAlternateLookup<ReadOnlySpan<char>>();
            return lookup.Contains(formatted) || lookup.Contains(isoDay);
        }
    }

    /// <summary>Tells whether a day is excluded, for a loop over days in ascending order: only the listed days are compared with the texts.</summary>
    /// <param name="day">The day.</param>
    /// <param name="listedIndex">The position of the loop in the listed days: 0 for the first day.</param>
    public bool IsExcluded(DateTime day, ref int listedIndex)
    {
        if (_listedDays is null)
        {
            _comparedDays += 1 + (_diagram.DateFormat.Length / ComparedFormatLength);
            if (_comparedDays > MaxComparedDays)
                throw new InvalidOperationException($"The Gantt chart cannot be drawn: its tasks have too many days to compare with the dates to exclude or include in the format '{_diagram.DateFormat}'.");

            return IsExcluded(day);
        }

        while (listedIndex < _listedDays.Count && _listedDays[listedIndex] < day.Date)
        {
            listedIndex++;
        }

        return listedIndex < _listedDays.Count && _listedDays[listedIndex] == day.Date ? IsExcluded(day) : _excludedDaysOfWeek[(int)day.DayOfWeek];
    }

    /// <summary>
    /// Moves the end of a task by a day for each excluded day after its start, as the <c>fixTaskDates</c> of Mermaid. The
    /// end does not change when it would never be reached, because all the days are excluded.
    /// </summary>
    /// <param name="start">The start of the task.</param>
    /// <param name="end">The end of the task without exclusions.</param>
    /// <returns>The end, and the end of the bar, without the excluded days before the end, when it differs.</returns>
    public (DateTime End, DateTime? RenderEnd) ExtendOverExcludedDays(DateTime start, DateTime end)
    {
        if (start >= LastDay)
            return (end, null);

        var originalEnd = end;
        var day = start.AddDays(1);
        DateTime? renderEnd = null;
        var isExcluded = false;
        var listedIndex = 0;
        while (day <= end)
        {
            if (!isExcluded)
            {
                renderEnd = end;
            }

            isExcluded = IsExcluded(day, ref listedIndex);
            if (isExcluded)
            {
                if (end >= LastDay)
                    break;

                end = end.AddDays(1);
            }

            if (day >= LastDay)
                break;

            day = day.AddDays(1);
            if (_listedDays is null)
                continue;

            // The days up to the next listed day follow the pattern of the week
            while (listedIndex < _listedDays.Count && _listedDays[listedIndex] < day.Date)
            {
                listedIndex++;
            }

            var hasListedDay = listedIndex < _listedDays.Count;
            if (_excludedDaysPerWeek is 7)
            {
                if (day > end)
                    break;

                if (!hasListedDay)
                    return (originalEnd, null);

                var days = (_listedDays[listedIndex] - day.Date).Days;
                if (days > 0)
                {
                    if (!isExcluded)
                    {
                        renderEnd = end;
                    }

                    if ((LastDay - end).Days <= days)
                        return (originalEnd, null);

                    isExcluded = true;
                    day = day.AddDays(days);
                    end = end.AddDays(days);
                }

                continue;
            }

            // Two weeks are left to the loop, so it goes over a day that is not excluded and sets the end of the bar
            var weeks = (long)Math.Floor((end - day).TotalDays / (7 - _excludedDaysPerWeek)) - 2;
            weeks = Math.Min(weeks, ((hasListedDay ? _listedDays[listedIndex] : LastDay.Date) - day.Date).Days / 7);
            if (_excludedDaysPerWeek > 0)
            {
                weeks = Math.Min(weeks, (LastDay - end).Days / _excludedDaysPerWeek);
            }

            if (weeks > 0)
            {
                day = day.AddDays(7 * weeks);
                end = end.AddDays(_excludedDaysPerWeek * weeks);
                isExcluded = _excludedDaysOfWeek[((int)day.DayOfWeek + 6) % 7];
            }
        }

        return (end, renderEnd);
    }

    /// <summary>Returns the days that the listed texts can be the date of, or <see langword="null"/> when a text can be the date of several days.</summary>
    private List<DateTime>? GetListedDays()
    {
        var result = new SortedSet<DateTime>();
        var hasFixedWidthDate = _diagram.HasFixedWidthDateFormat;
        foreach (var text in _excludes.Concat(_includes))
        {
            if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoDay))
            {
                result.Add(isoDay);
            }

            if (hasFixedWidthDate)
            {
                if (_diagram.TryParseDateRaw(text, out var date))
                {
                    result.Add(date.Date);
                }
            }
            else if (_includes.Contains(text) || (text is not "weekends" && !GanttDateFormat.DayNames.Any(name => ToLowerAscii(name) == text)))
            {
                return null;
            }
        }

        return [.. result];
    }

    internal static string ToLowerAscii(string value) => string.Create(value.Length, value, (span, text) =>
    {
        for (var i = 0; i < text.Length; i++)
        {
            span[i] = char.IsAsciiLetterUpper(text[i]) ? (char)(text[i] + 32) : text[i];
        }
    });
}
