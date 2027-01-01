namespace Meziantou.Framework.Email.Internals;

/// <summary>Reads the recurrence rules of the iCalendar components (<c>RRULE</c>), and gives their occurrences as the components define them.</summary>
internal static class RecurrenceRules
{
    /// <summary>Returns the rule of a component, or <see langword="null"/> when it has none or when the rule cannot be read.</summary>
    public static RecurrenceRule? Read(CalendarComponent component) => component.GetProperty("RRULE") is { } property ? Parse(property.Value) : null;

    /// <summary>Reads a rule, or returns <see langword="null"/>. The white space around the parts and their values is ignored: some applications write it.</summary>
    public static RecurrenceRule? Parse(string value) => RecurrenceRule.TryParse(string.Join(';', GetParts(value)), out var rule) ? rule : null;

    /// <summary>Indicates whether a rule that <see cref="Parse"/> cannot read repeats: its frequency and its end are valid, but another part cannot be evaluated, such as <c>RSCALE=CHINESE</c> or <c>BYMONTHDAY</c> in a weekly rule.</summary>
    public static bool IsUnsupported(string value)
    {
        var parts = GetParts(value).Where(part => part.IndexOf('=', StringComparison.Ordinal) is var index && (index <= 0 || part[..index].ToUpperInvariant() is "FREQ" or "INTERVAL" or "COUNT" or "UNTIL" or "WKST" or "BYDAY" or "BYMONTH"));
        return RecurrenceRule.TryParse(string.Join(';', parts), out _);
    }

    /// <summary>Returns the occurrences of a rule. The start (<c>DTSTART</c>) is the first one, and counts in <c>COUNT</c>, even when the rule does not give it ([RFC 5545] 3.8.5.3).</summary>
    public static IEnumerable<DateTime> GetOccurrences(RecurrenceRule rule, DateTime start)
    {
        yield return start;
        var count = 1;
        if (count >= rule.Occurrences)
        {
            yield break;
        }

        foreach (var occurrence in rule.GetNextOccurrences(start))
        {
            if (occurrence == start)
            {
                continue;
            }

            yield return occurrence;
            count++;
            if (count >= rule.Occurrences)
            {
                yield break;
            }
        }
    }

    private static IEnumerable<string> GetParts(string value)
    {
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("X-", StringComparison.OrdinalIgnoreCase))
            {
                yield return part;
                continue;
            }

            var text = part.Any(char.IsWhiteSpace) ? string.Concat(part.Where(c => !char.IsWhiteSpace(c))) : part;

            // The same dates as the other properties, such as the ones with a leap second
            yield return text.StartsWith("UNTIL=", StringComparison.OrdinalIgnoreCase) && CalendarDateTime.Parse(text[6..]) is { } until ? "UNTIL=" + until : text;
        }
    }
}
