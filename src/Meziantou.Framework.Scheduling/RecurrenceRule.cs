namespace Meziantou.Framework.Scheduling;

/// <summary>Represents a recurrence rule as defined in RFC 5545 for recurring events.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Scheduling.Tests/RecurrenceRuleTests.cs" ref:region="RecurrenceRule_Example" ref:dedent="true">
/// var rrule = RecurrenceRule.Parse("FREQ=DAILY;UNTIL=20000131T140000Z;BYMONTH=1");
/// var dtStart = new DateTime(2000, 01, 01, 09, 00, 00);
/// var occurrences = rrule.GetNextOccurrences(dtStart).Take(50).ToArray();
///
/// // Every day of January 2000, until the UNTIL date
/// Assert.HasCount(31, occurrences);
/// Assert.Equal(new DateTime(2000, 01, 01, 09, 00, 00), occurrences[0]);
/// Assert.Equal(new DateTime(2000, 01, 31, 09, 00, 00), occurrences[30]);
/// </code>
/// </example>
/// <remarks>
/// <para>Supports the following RFC 5545 recurrence rule properties:</para>
/// <list type="bullet">
/// <item><description>FREQ (Secondly, Minutely, Hourly, Daily, Weekly, Monthly, Yearly)</description></item>
/// <item><description>INTERVAL - The interval between occurrences</description></item>
/// <item><description>COUNT - Maximum number of occurrences</description></item>
/// <item><description>UNTIL - End date for the recurrence</description></item>
/// <item><description>WKST - The day on which the workweek starts</description></item>
/// <item><description>BYSECOND - Limits occurrences to specific seconds (0-60; 60 denotes a leap second and is normalized to 59)</description></item>
/// <item><description>BYMINUTE - Limits occurrences to specific minutes (0-59)</description></item>
/// <item><description>BYHOUR - Limits occurrences to specific hours (0-23)</description></item>
/// <item><description>BYDAY - Limits occurrences to specific days of the week</description></item>
/// <item><description>BYMONTHDAY - Limits occurrences to specific days of the month (1-31, -1 to -31), not when FREQ is WEEKLY</description></item>
/// <item><description>BYYEARDAY - Limits occurrences to specific days of the year (1-366, -1 to -366), not when FREQ is DAILY, WEEKLY or MONTHLY</description></item>
/// <item><description>BYWEEKNO - Limits occurrences to specific weeks of the year (1-53, -1 to -53), only when FREQ is YEARLY</description></item>
/// <item><description>BYMONTH - Limits occurrences to specific months (1-12)</description></item>
/// <item><description>BYSETPOS - Limits occurrences to specific positions in the recurrence set (1-366, -1 to -366), only with another BYxxx rule part</description></item>
/// <item><description>RSCALE and SKIP (RFC 7529) - Only their GREGORIAN and OMIT values, which are the default behavior</description></item>
/// </list>
/// <para>An RFC 2445 extension rule part, whose name starts with <c>X-</c>, is kept in <see cref="Text"/> and ignored by the evaluation.
/// Any other unknown rule part makes the rule invalid.</para>
/// <para>The start date of the enumeration is the DTSTART of the recurrence: COUNT and INTERVAL are counted from it.</para>
/// <para>A rule is immutable. <see cref="Parse(string)"/> creates it, and <see cref="WithInterval"/>,
/// <see cref="WithOccurrences"/> and <see cref="WithEndDate"/> copy it with another value, so a rule is always valid. Two rules are equal when they have the same <see cref="Text"/>.</para>
/// </remarks>
public abstract class RecurrenceRule : IRecurrenceRule, IEquatable<RecurrenceRule>
{
    /// <summary>The default first day of the week (Monday).</summary>
    public static readonly DayOfWeek DefaultFirstDayOfWeek = DayOfWeek.Monday;

    /// <summary>The string representation of the default first day of the week.</summary>
    public const string DefaultFirstDayOfWeekString = "MO";

    // The rule parts of RFC 5545 section 3.3.10, and the RSCALE and SKIP rule parts of RFC 7529 section 4.1
    private static readonly HashSet<string> RulePartNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "FREQ", "UNTIL", "COUNT", "INTERVAL", "BYSECOND", "BYMINUTE", "BYHOUR", "BYDAY", "BYMONTHDAY", "BYYEARDAY", "BYWEEKNO", "BYMONTH", "BYSETPOS", "WKST", "RSCALE", "SKIP",
    };

    /// <summary>Gets the RFC 2445 extension rule parts (<c>X-NAME=value</c>), in the order they were parsed, so <see cref="Text"/> writes them back.</summary>
    private List<KeyValuePair<string, string>>? _extensionParts;

    private protected RecurrenceRule()
    {
    }

    /// <summary>End date (inclusive)</summary>
    /// <remarks>
    /// <para>A <see cref="DateTimeKind.Utc"/> or <see cref="DateTimeKind.Local"/> value denotes an instant, and a
    /// <see cref="DateTimeKind.Unspecified"/> value a wall-clock reading. Parsing a UTC UNTIL, or one carrying an offset,
    /// produces a <see cref="DateTimeKind.Utc"/> value; a floating date-time or a date produces an
    /// <see cref="DateTimeKind.Unspecified"/> value, a date being stored as its first instant.</para>
    /// <para>An instant bounds the occurrences generated from a <see cref="DateTimeKind.Utc"/> or <see cref="DateTimeKind.Local"/>
    /// start date, or from a <see cref="DateTimeOffset"/>, by instant, and a wall-clock reading bounds every occurrence by wall clock.</para>
    /// <para>A parsed date designates the whole day, so it keeps every occurrence on that day, whatever its time. UNTIL has a precision of one second, so a date-time bounds the occurrences at that
    /// precision: an occurrence within the second of the value, such as one taking the fractional second of the start date, is kept.</para>
    /// <para>UNTIL and COUNT cannot be used in the same recurrence rule, so <see cref="Occurrences"/> is <see langword="null"/> when this property has a value.</para>
    /// </remarks>
    public DateTime? EndDate
    {
        get => field;
        private set
        {
            field = value;
            IsEndDateDateOnly = false;
        }
    }

    /// <summary>Gets a value indicating whether <see cref="EndDate"/> is a date without a time (<c>UNTIL=20240131</c>), which includes the whole day.</summary>
    /// <remarks>The time and the <see cref="DateTime.Kind"/> of <see cref="EndDate"/> are then ignored.</remarks>
    public bool IsEndDateDateOnly { get; private set; }

    /// <summary>Gets the last value an occurrence can take: the last tick of the second of <see cref="EndDate"/>, or of its day when it was parsed from a DATE value.</summary>
    /// <remarks>UNTIL is written with a precision of one second, so an occurrence with a fractional second, which it takes from the start date, is compared at that precision.</remarks>
    internal DateTime? EndBound => EndDate switch
    {
        null => null,
        { } endDate when IsEndDateDateOnly => new DateTime(endDate.Date.Ticks + TimeSpan.TicksPerDay - 1, DateTimeKind.Unspecified),
        { } endDate => new DateTime(Math.Min(endDate.Ticks - (endDate.Ticks % TimeSpan.TicksPerSecond) + TimeSpan.TicksPerSecond - 1, DateTime.MaxValue.Ticks), endDate.Kind),
    };

    /// <summary>Gets the UNTIL value as written in <see cref="Text"/>.</summary>
    internal string? EndDateText => EndDate is { } endDate ? Utilities.EndDateToString(endDate, IsEndDateDateOnly) : null;

    /// <summary>The number of occurrences before the recurrence ends.</summary>
    /// <remarks>UNTIL and COUNT cannot be used in the same recurrence rule, so <see cref="EndDate"/> is <see langword="null"/> when this property has a value.</remarks>
    public int? Occurrences
    {
        get => field;
        private set
        {
            if (value.HasValue)
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value.Value);
            }

            field = value;
        }
    }

    /// <summary>The interval between occurrences. Must be greater than or equal to 1.</summary>
    public int Interval
    {
        get => field;
        private set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;

    /// <summary>The first day of the week for the recurrence rule.</summary>
    public DayOfWeek WeekStart
    {
        get => field;
        private set
        {
            if (value is < DayOfWeek.Sunday or > DayOfWeek.Saturday)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The value is not a day of the week.");

            field = value;
        }
    } = DefaultFirstDayOfWeek;

    /// <summary>Limits occurrences to specific seconds (0-59). A BYSECOND value of 60 denotes a
    /// leap second, which <see cref="DateTime"/> cannot represent, and is normalized to 59.</summary>
    public IReadOnlyList<int>? BySeconds
    {
        get;
        private set => field = CopyValues(value, "BYSECOND", min: 0, max: 60, allowNegative: false);
    }

    /// <summary>Limits occurrences to specific minutes (0-59).</summary>
    public IReadOnlyList<int>? ByMinutes
    {
        get;
        private set => field = CopyValues(value, "BYMINUTE", min: 0, max: 59, allowNegative: false);
    }

    /// <summary>Limits occurrences to specific hours (0-23).</summary>
    public IReadOnlyList<int>? ByHours
    {
        get;
        private set => field = CopyValues(value, "BYHOUR", min: 0, max: 23, allowNegative: false);
    }

    /// <summary>Limits occurrences to specific months (1-12).</summary>
    public IReadOnlyList<int> ByMonths
    {
        get;
        private set => field = CopyValues(value, "BYMONTH", min: 1, max: 12, allowNegative: false);
    } = [];

    /// <summary>Limits occurrences to specific days of the month (1-31, -1 to -31). It cannot be used when the frequency is weekly.</summary>
    public IReadOnlyList<int> ByMonthDays
    {
        get;
        private set => field = CopyValues(value, "BYMONTHDAY", min: 1, max: 31, allowNegative: true);
    } = [];

    /// <summary>Limits occurrences to specific positions in the recurrence set (1-366, -1 to -366). It can only be used with another BYxxx rule part.</summary>
    public IReadOnlyList<int>? BySetPositions
    {
        get;
        private set => field = CopyValues(value, "BYSETPOS", min: 1, max: 366, allowNegative: true);
    }

    /// <summary>Returns a copy of the rule with another <see cref="Interval"/>.</summary>
    /// <param name="interval">The interval between occurrences.</param>
    /// <returns>The new rule. This rule is not modified.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="interval"/> is less than 1.</exception>
    public RecurrenceRule WithInterval(int interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, 1);

        var rule = Clone();
        rule.Interval = interval;
        return rule;
    }

    /// <summary>Returns a copy of the rule that ends after a number of occurrences. It replaces <see cref="EndDate"/>, as COUNT and UNTIL cannot be used together.</summary>
    /// <param name="occurrences">The number of occurrences, or <see langword="null"/> to remove COUNT, which keeps <see cref="EndDate"/>.</param>
    /// <returns>The new rule. This rule is not modified.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="occurrences"/> is negative.</exception>
    public RecurrenceRule WithOccurrences(int? occurrences)
    {
        if (occurrences is { } count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(occurrences));
        }

        var rule = Clone();
        rule.Occurrences = occurrences;
        if (occurrences.HasValue)
        {
            rule.EndDate = null;
        }

        return rule;
    }

    /// <summary>Returns a copy of the rule that ends at a date. It replaces <see cref="Occurrences"/>, as COUNT and UNTIL cannot be used together.</summary>
    /// <param name="endDate">The end date (inclusive), or <see langword="null"/> to remove UNTIL, which keeps <see cref="Occurrences"/>.</param>
    /// <param name="isDateOnly"><see langword="true"/> to include the whole day of <paramref name="endDate"/>, whose time and kind are ignored; <see langword="false"/> to end at its exact time.</param>
    /// <returns>The new rule. This rule is not modified.</returns>
    public RecurrenceRule WithEndDate(DateTime? endDate, bool isDateOnly = false)
    {
        var rule = Clone();
        if (endDate is { } date)
        {
            // The same value as the one the parser reads from a date
            rule.EndDate = isDateOnly ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : date;
            rule.IsEndDateDateOnly = isDateOnly;
            rule.Occurrences = null;
        }
        else
        {
            rule.EndDate = null;
        }

        return rule;
    }

    /// <summary>Copies the rule, to change the copy before it is returned. The copies share the lists, which cannot be modified.</summary>
    private RecurrenceRule Clone() => (RecurrenceRule)MemberwiseClone();

    /// <summary>Gets a value indicating whether the recurrence rule never ends.</summary>
    public bool IsForever => !Occurrences.HasValue && !EndDate.HasValue;

    /// <summary>Parses a recurrence rule string according to RFC 5545 format.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <returns>A <see cref="RecurrenceRule"/> instance representing the parsed rule.</returns>
    /// <exception cref="FormatException">Thrown when the recurrence rule format is invalid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="rrule"/> is <see langword="null"/>.</exception>
    public static RecurrenceRule Parse(string rrule)
    {
        ArgumentNullException.ThrowIfNull(rrule);

        if (!TryParse(rrule, out var recurrenceRule, out var error))
            throw new FormatException($"RRule value '{rrule}' is invalid: " + error);

        return recurrenceRule;
    }

    /// <summary>Parses a recurrence rule string according to RFC 5545 format.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <returns>A <see cref="RecurrenceRule"/> instance representing the parsed rule.</returns>
    /// <exception cref="FormatException">Thrown when the recurrence rule format is invalid.</exception>
    public static RecurrenceRule Parse(ReadOnlySpan<char> rrule)
    {
        if (!TryParse(rrule, out var recurrenceRule, out var error))
            throw new FormatException($"RRule value '{rrule}' is invalid: " + error);

        return recurrenceRule;
    }

    /// <summary>Attempts to parse a recurrence rule string.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <param name="recurrenceRule">When successful, contains the parsed recurrence rule.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> rrule, [NotNullWhen(returnValue: true)] out RecurrenceRule? recurrenceRule)
    {
        return TryParse(rrule, out recurrenceRule, out _);
    }

    /// <summary>Attempts to parse a recurrence rule string.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <param name="recurrenceRule">When successful, contains the parsed recurrence rule.</param>
    /// <param name="error">When parsing fails, contains the error message.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> rrule, [NotNullWhen(returnValue: true)] out RecurrenceRule? recurrenceRule, out string? error)
    {
        recurrenceRule = null;
        error = null;
        if (rrule.IsWhiteSpace())
        {
            error = "The recurrence rule is empty.";
            return false;
        }

        // The value of an RRULE property is parsed, not the content line holding it
        if (rrule.StartsWith("RRULE:".AsSpan(), StringComparison.OrdinalIgnoreCase) || rrule.StartsWith("RRULE;".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            error = "The value must not include the property name: remove the 'RRULE:' prefix.";
            return false;
        }

        try
        {
            // Extract parts
            List<KeyValuePair<string, string>>? extensionParts = null;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var remaining = rrule;
            while (!remaining.IsEmpty)
            {
                var semicolonIndex = remaining.IndexOf(';');
                var part = semicolonIndex >= 0 ? remaining[..semicolonIndex] : remaining;
                remaining = semicolonIndex >= 0 ? remaining[(semicolonIndex + 1)..] : [];

                if (part.IsEmpty)
                    continue;

                var (name, value) = SplitPart(part);

                // RFC 2445 section 4.3.10 allows extension rule parts (x-name "=" text). They have no meaning to the evaluation,
                // but are kept so the rule is written back unchanged.
                if (name.StartsWith("X-", StringComparison.OrdinalIgnoreCase))
                {
                    if (GetExtensionPartError(name, value) is { } extensionError)
                    {
                        error = extensionError;
                        return false;
                    }

                    extensionParts ??= [];
                    extensionParts.Add(new(name, value));
                    continue;
                }

                // RFC 5545 section 3.3.10 has no other extension rule part, so an unknown or misspelled name cannot be ignored
                if (!RulePartNames.Contains(name))
                {
                    error = $"Unknown rule part: '{name}'.";
                    return false;
                }

                if (values.ContainsKey(name))
                {
                    error = $"Duplicate name: '{name}'.";
                    return false;
                }

                if (name.Equals("UNTIL", StringComparison.OrdinalIgnoreCase) && values.ContainsKey("COUNT"))
                {
                    error = "Cannot set UNTIL and COUNT in the same recurrence rule.";
                    return false;
                }

                if (name.Equals("COUNT", StringComparison.OrdinalIgnoreCase) && values.ContainsKey("UNTIL"))
                {
                    error = "Cannot set UNTIL and COUNT in the same recurrence rule.";
                    return false;
                }

                values.Add(name, value);
            }

            if (!TryParseFrequency(values, out var frequency))
            {
                error = "Unknown Frequency (FREQ).";
                return false;
            }

            // RFC 7529 section 4.1: the rule is evaluated with the Gregorian calendar, and an invalid date is omitted
            if (TryGetValue(values, "RSCALE", out var calendarScale) && !calendarScale.Equals("GREGORIAN", StringComparison.OrdinalIgnoreCase))
            {
                error = $"RSCALE value '{calendarScale}' is not supported. Only GREGORIAN is supported.";
                return false;
            }

            if (TryGetValue(values, "SKIP", out var skip))
            {
                if (!values.ContainsKey("RSCALE"))
                {
                    error = "SKIP can only be used when RSCALE is specified.";
                    return false;
                }

                if (!skip.Equals("OMIT", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"SKIP value '{skip}' is not supported. Only OMIT is supported.";
                    return false;
                }
            }

            // RFC 5545 section 3.3.10 lists the rule parts that MUST NOT be used with some frequencies. The ones that
            // the rule can hold are checked by GetValidationError.
            if (values.ContainsKey("BYWEEKNO") && frequency is not Frequency.Yearly)
            {
                error = "BYWEEKNO can only be used when FREQ is YEARLY.";
                return false;
            }

            if (values.ContainsKey("BYYEARDAY") && frequency is Frequency.Daily or Frequency.Weekly or Frequency.Monthly)
            {
                error = "BYYEARDAY cannot be used when FREQ is DAILY, WEEKLY, or MONTHLY.";
                return false;
            }

            // Set specific properties
            RecurrenceRule result;
            switch (frequency)
            {
                case Frequency.Secondly:
                    result = new SecondlyRecurrenceRule
                    {
                        ByWeekDays = ParseByDay(values),
                        ByYearDays = ParseByYearDay(values),
                    };
                    break;
                case Frequency.Minutely:
                    result = new MinutelyRecurrenceRule
                    {
                        ByWeekDays = ParseByDay(values),
                        ByYearDays = ParseByYearDay(values),
                    };
                    break;
                case Frequency.Hourly:
                    result = new HourlyRecurrenceRule
                    {
                        ByWeekDays = ParseByDay(values),
                        ByYearDays = ParseByYearDay(values),
                    };
                    break;
                case Frequency.Daily:
                    result = new DailyRecurrenceRule
                    {
                        ByWeekDays = ParseByDay(values),
                    };
                    break;
                case Frequency.Weekly:
                    result = new WeeklyRecurrenceRule
                    {
                        ByWeekDays = ParseByDay(values),
                    };
                    break;
                case Frequency.Monthly:
                    result = new MonthlyRecurrenceRule
                    {
                        ByWeekDays = ParseByDayWithOffset(values),
                    };
                    break;
                default:
                    result = new YearlyRecurrenceRule
                    {
                        ByWeekDays = ParseByDayWithOffset(values),
                        ByYearDays = ParseByYearDay(values),
                        ByWeekNumbers = ParseByWeekNo(values),
                    };
                    break;
            }

            // Set general properties
            if (TryGetValue(values, "INTERVAL", out var intervalText))
            {
                if (!TryParseInt32(intervalText.AsSpan(), allowSign: false, maxDigits: int.MaxValue, out var interval))
                {
                    error = $"INTERVAL value '{intervalText}' is invalid.";
                    return false;
                }

                if (interval < 1)
                {
                    error = $"INTERVAL value '{interval.ToString(CultureInfo.InvariantCulture)}' is invalid. Must be greater than or equal to 1.";
                    return false;
                }

                result.Interval = interval;
            }

            if (TryGetValue(values, "COUNT", out var countText))
            {
                if (!TryParseInt32(countText.AsSpan(), allowSign: false, maxDigits: int.MaxValue, out var occurrences))
                {
                    error = $"COUNT value '{countText}' is invalid.";
                    return false;
                }

                if (occurrences < 0)
                {
                    error = $"COUNT value '{occurrences.ToString(CultureInfo.InvariantCulture)}' is invalid. Must be greater than or equal to 0.";
                    return false;
                }

                result.Occurrences = occurrences;
            }

            if (TryGetValue(values, "UNTIL", out var until))
            {
                if (!Utilities.TryParseDateTime(until, out var endDate))
                {
                    error = $"UNTIL value '{until}' is invalid.";
                    return false;
                }

                result.EndDate = endDate;
                result.IsEndDateDateOnly = until.Length is 8;
            }

            result.BySetPositions = ParseBySetPos(values);
            result.WeekStart = ParseWeekStart(values);
            result.BySeconds = ParseBySeconds(values);
            result.ByMinutes = ParseByMinutes(values);
            result.ByHours = ParseByHours(values);
            result.ByMonths = ParseByMonth(values);
            result.ByMonthDays = ParseByMonthDays(values);
            result._extensionParts = extensionParts;

            error = result.GetValidationError();
            if (error is not null)
                return false;

            recurrenceRule = result;
            return true;
        }
        catch (FormatException e)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>Attempts to parse a recurrence rule string.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <param name="recurrenceRule">When successful, contains the parsed recurrence rule.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(returnValue: true)] string? rrule, [NotNullWhen(returnValue: true)] out RecurrenceRule? recurrenceRule)
    {
        return TryParse(rrule, out recurrenceRule, out _);
    }

    /// <summary>Attempts to parse a recurrence rule string.</summary>
    /// <param name="rrule">The recurrence rule string to parse.</param>
    /// <param name="recurrenceRule">When successful, contains the parsed recurrence rule.</param>
    /// <param name="error">When parsing fails, contains the error message.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(returnValue: true)] string? rrule, [NotNullWhen(returnValue: true)] out RecurrenceRule? recurrenceRule, out string? error)
    {
        recurrenceRule = null;
        error = null;
        if (rrule is null)
        {
            error = "The recurrence rule is null.";
            return false;
        }

        return TryParse(rrule.AsSpan(), out recurrenceRule, out error);
    }

    private static (string Name, string Value) SplitPart(ReadOnlySpan<char> str)
    {
        var index = str.IndexOf('=');
        if (index < 0)
            throw new FormatException($"'{str}' is invalid.");

        var name = str[..index];
        if (name.IsEmpty)
            throw new FormatException($"'{str}' is invalid.");

        var value = str[(index + 1)..];
        return new(name.ToString(), value.ToString());
    }

    /// <summary>Gets the value of a rule part. The grammar of every rule part requires a value, so an empty one is rejected rather than ignored.</summary>
    private static bool TryGetValue(Dictionary<string, string> values, string name, [NotNullWhen(true)] out string? value)
    {
        if (!values.TryGetValue(name, out value))
            return false;

        if (value.Length is 0)
            throw new FormatException($"{name} value cannot be empty.");

        return true;
    }

    private static bool TryParseFrequency(Dictionary<string, string> values, out Frequency frequency)
    {
        frequency = Frequency.None;
        if (!values.TryGetValue("FREQ", out var value))
            return false;

        frequency = value.ToUpperInvariant() switch
        {
            "SECONDLY" => Frequency.Secondly,
            "MINUTELY" => Frequency.Minutely,
            "HOURLY" => Frequency.Hourly,
            "DAILY" => Frequency.Daily,
            "WEEKLY" => Frequency.Weekly,
            "MONTHLY" => Frequency.Monthly,
            "YEARLY" => Frequency.Yearly,
            _ => Frequency.None,
        };

        return frequency is not Frequency.None;
    }

    /// <summary>Parses an integer as the RFC 5545 grammar writes it: at most <paramref name="maxDigits"/> digits, preceded by a sign only when <paramref name="allowSign"/> is set.</summary>
    private static bool TryParseInt32(ReadOnlySpan<char> text, bool allowSign, int maxDigits, out int value)
    {
        value = 0;
        var negative = false;
        if (allowSign && !text.IsEmpty && text[0] is '+' or '-')
        {
            negative = text[0] is '-';
            text = text[1..];
        }

        if (text.IsEmpty || text.Length > maxDigits)
            return false;

        long result = 0;
        foreach (var c in text)
        {
            if (c is < '0' or > '9')
                return false;

            result = (result * 10) + (c - '0');
            if (result > int.MaxValue)
                return false;
        }

        value = negative ? (int)-result : (int)result;
        return true;
    }

    /// <summary>Gets the reason why an RFC 2445 extension rule part (x-name "=" text) is invalid, or <see langword="null"/> when it is valid.</summary>
    private static string? GetExtensionPartError(string name, string value)
    {
        // x-name = "X-" [vendorid "-"] 1*(ALPHA / DIGIT / "-")
        if (name.Length is 2)
            return $"Rule part name '{name}' is invalid.";

        for (var i = 2; i < name.Length; i++)
        {
            if (name[i] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
                return $"Rule part name '{name}' is invalid.";
        }

        // A TEXT value cannot contain a control character, which would also let the value start a new content line when written
        foreach (var c in value)
        {
            if (char.IsControl(c) && c is not '\t')
                return $"{name} value contains a control character.";
        }

        return null;
    }

    private static List<int>? ParseBySetPos(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYSETPOS", out var str))
            return null;

        return SplitToInt32List(str.AsSpan(), "BYSETPOS", min: 1, max: 366, allowNegative: true, maxDigits: 3);
    }

    private static List<int> ParseByMonthDays(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYMONTHDAY", out var str))
            return [];

        return SplitToInt32List(str.AsSpan(), "BYMONTHDAY", min: 1, max: 31, allowNegative: true, maxDigits: 2);
    }

    private static List<int> ParseByMonth(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYMONTH", out var str))
            return [];

        return SplitToInt32List(str.AsSpan(), "BYMONTH", min: 1, max: 12, allowNegative: false, maxDigits: 2);
    }

    private static List<int> ParseByYearDay(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYYEARDAY", out var str))
            return [];

        return SplitToInt32List(str.AsSpan(), "BYYEARDAY", min: 1, max: 366, allowNegative: true, maxDigits: 3);
    }

    private static List<int>? ParseByWeekNo(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYWEEKNO", out var str))
            return null;

        return SplitToInt32List(str.AsSpan(), "BYWEEKNO", min: 1, max: 53, allowNegative: true, maxDigits: 2);
    }

    private static DayOfWeek ParseWeekStart(Dictionary<string, string> values)
    {
        if (TryGetValue(values, "WKST", out var str))
            return ParseDayOfWeek(str.AsSpan());

        return DefaultFirstDayOfWeek;
    }

    private static List<int>? ParseBySeconds(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYSECOND", out var str))
            return null;

        var seconds = SplitToInt32List(str.AsSpan(), "BYSECOND", min: 0, max: 60, allowNegative: false, maxDigits: 2);
        for (var i = 0; i < seconds.Count; i++)
        {
            // RFC 5545 allows 60 to denote a leap second. DateTime cannot represent one, so it
            // is normalized to the last representable second of the minute.
            if (seconds[i] is 60)
                seconds[i] = 59;
        }

        // Normalizing may have produced a duplicate (BYSECOND=59,60), which would yield the
        // same occurrence twice.
        return seconds.Distinct().ToList();
    }

    private static List<int>? ParseByMinutes(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYMINUTE", out var str))
            return null;

        return SplitToInt32List(str.AsSpan(), "BYMINUTE", min: 0, max: 59, allowNegative: false, maxDigits: 2);
    }

    private static List<int>? ParseByHours(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYHOUR", out var str))
            return null;

        return SplitToInt32List(str.AsSpan(), "BYHOUR", min: 0, max: 23, allowNegative: false, maxDigits: 2);
    }

    private static ByDay[] ParseByDayWithOffset(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYDAY", out var str))
            return [];

        var result = new List<ByDay>();
        var remaining = str.AsSpan();
        while (true)
        {
            var commaIndex = remaining.IndexOf(',');
            var part = commaIndex >= 0 ? remaining[..commaIndex] : remaining;
            result.Add(ParseDayOfWeekWithOffset(part));
            if (commaIndex < 0)
                break;

            remaining = remaining[(commaIndex + 1)..];
        }

        return [.. result];
    }

    private static DayOfWeek[] ParseByDay(Dictionary<string, string> values)
    {
        if (!TryGetValue(values, "BYDAY", out var str))
            return [];

        var result = new List<DayOfWeek>();
        var remaining = str.AsSpan();
        while (true)
        {
            var commaIndex = remaining.IndexOf(',');
            var part = commaIndex >= 0 ? remaining[..commaIndex] : remaining;
            result.Add(ParseDayOfWeek(part));
            if (commaIndex < 0)
                break;

            remaining = remaining[(commaIndex + 1)..];
        }

        return [.. result];
    }

    private static ByDay ParseDayOfWeekWithOffset(ReadOnlySpan<char> str)
    {
        // weekdaynum = [[plus / minus] ordwk] weekday, where ordwk is 1 to 53
        var index = 0;
        if (!str.IsEmpty && str[0] is '+' or '-')
        {
            index = 1;
        }

        while (index < str.Length && str[index] is >= '0' and <= '9')
        {
            index++;
        }

        if (index is 0)
            return new ByDay(ParseDayOfWeek(str));

        // ordwk = 1*2DIGIT
        if (!TryParseInt32(str[..index], allowSign: true, maxDigits: 2, out var ordinal))
            throw new FormatException($"Day of week '{str}' is invalid. The ordinal must be between 1 and 53 or between -53 and -1.");

        var result = new ByDay(ParseDayOfWeek(str[index..]), ordinal);
        if (GetDayError(result) is { } error)
            throw new FormatException(error);

        return result;
    }

    private static DayOfWeek ParseDayOfWeek(ReadOnlySpan<char> str)
    {
        if (str.Length != 2)
            throw new FormatException($"Day of week '{str}' is invalid.");

        if (str.Equals("SU", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Sunday;
        if (str.Equals("MO", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Monday;
        if (str.Equals("TU", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Tuesday;
        if (str.Equals("WE", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Wednesday;
        if (str.Equals("TH", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Thursday;
        if (str.Equals("FR", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Friday;
        if (str.Equals("SA", StringComparison.OrdinalIgnoreCase))
            return DayOfWeek.Saturday;

        throw new FormatException($"Day of week '{str}' is invalid.");
    }

    private protected static bool IsEmpty<T>([NotNullWhen(false)] IReadOnlyList<T>? list)
    {
        return list is null || list.Count is 0;
    }

    /// <summary>Appends a comma-separated list of integers as the RFC 5545 grammar writes them, whatever the current culture.</summary>
    private protected static void AppendValues(StringBuilder sb, IEnumerable<int> values)
    {
        var first = true;
        foreach (var value in values)
        {
            if (!first)
            {
                sb.Append(',');
            }

            sb.Append(value.ToString(CultureInfo.InvariantCulture));
            first = false;
        }
    }

    /// <summary>Appends the RFC 2445 extension rule parts the rule was parsed with.</summary>
    private protected void AppendExtensionParts(StringBuilder sb)
    {
        if (_extensionParts is null)
            return;

        foreach (var part in _extensionParts)
        {
            sb.Append(';');
            sb.Append(part.Key);
            sb.Append('=');
            sb.Append(part.Value);
        }
    }

    /// <summary>Throws when the rule has parts that cannot be used together. Only code of this library can create such a rule.</summary>
    /// <exception cref="InvalidOperationException">The rule is not valid.</exception>
    internal void EnsureValid()
    {
        if (GetValidationError() is { } error)
            throw new InvalidOperationException("The recurrence rule is invalid: " + error);
    }

    /// <summary>Gets a description of the first rule parts that RFC 5545 section 3.3.10 does not allow together, or <see langword="null"/> when the rule is valid. The properties check their own values.</summary>
    /// <remarks>It is shared by the parser and the evaluation, so a rule the library changes obeys the same rules as a parsed one.</remarks>
    private string? GetValidationError()
    {
        var frequency = Frequency.None;
        IReadOnlyList<DayOfWeek>? weekDays = null;
        IReadOnlyList<ByDay>? byDays = null;
        IReadOnlyList<int>? yearDays = null;
        IReadOnlyList<int>? weekNumbers = null;
        switch (this)
        {
            case SecondlyRecurrenceRule rule:
                (frequency, weekDays, yearDays) = (Frequency.Secondly, rule.ByWeekDays, rule.ByYearDays);
                break;
            case MinutelyRecurrenceRule rule:
                (frequency, weekDays, yearDays) = (Frequency.Minutely, rule.ByWeekDays, rule.ByYearDays);
                break;
            case HourlyRecurrenceRule rule:
                (frequency, weekDays, yearDays) = (Frequency.Hourly, rule.ByWeekDays, rule.ByYearDays);
                break;
            case DailyRecurrenceRule rule:
                (frequency, weekDays) = (Frequency.Daily, rule.ByWeekDays);
                break;
            case WeeklyRecurrenceRule rule:
                (frequency, weekDays) = (Frequency.Weekly, rule.ByWeekDays);
                break;
            case MonthlyRecurrenceRule rule:
                (frequency, byDays) = (Frequency.Monthly, rule.ByWeekDays);
                break;
            case YearlyRecurrenceRule rule:
                (frequency, byDays, yearDays, weekNumbers) = (Frequency.Yearly, rule.ByWeekDays, rule.ByYearDays, rule.ByWeekNumbers);
                break;
        }

        if (EndDate.HasValue && Occurrences.HasValue)
            return "Cannot set UNTIL and COUNT in the same recurrence rule.";

        if (frequency is Frequency.Weekly && !IsEmpty(ByMonthDays))
            return "BYMONTHDAY cannot be used when FREQ is WEEKLY.";

        if (!IsEmpty(weekNumbers) && byDays is not null && byDays.Any(day => day.Ordinal.HasValue))
            return "BYDAY cannot have a numeric value when BYWEEKNO is specified.";

        if (!IsEmpty(BySetPositions) &&
            IsEmpty(BySeconds) && IsEmpty(ByMinutes) && IsEmpty(ByHours) && IsEmpty(ByMonths) && IsEmpty(ByMonthDays) &&
            IsEmpty(weekDays) && IsEmpty(byDays) && IsEmpty(yearDays) && IsEmpty(weekNumbers))
        {
            return "BYSETPOS can only be used in conjunction with another BYxxx rule part.";
        }

        return null;
    }

    /// <summary>Copies the values of a rule part, so the rule does not change with the list, and checks their range.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    private protected static IReadOnlyList<int>? CopyValues(IReadOnlyList<int>? value, string partName, int min, int max, bool allowNegative)
    {
        if (value is null)
            return null;

        int[] copy = [.. value];
        if (GetRangeError(copy, partName, min, max, allowNegative) is { } error)
            throw new ArgumentOutOfRangeException(nameof(value), error);

        return Array.AsReadOnly(copy);
    }

    /// <summary>Copies the days of BYDAY, and checks them.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    private protected static IReadOnlyList<DayOfWeek>? CopyDays(IReadOnlyList<DayOfWeek>? value)
    {
        if (value is null)
            return null;

        DayOfWeek[] copy = [.. value];
        foreach (var day in copy)
        {
            if (day is < DayOfWeek.Sunday or > DayOfWeek.Saturday)
                throw new ArgumentOutOfRangeException(nameof(value), $"BYDAY value '{day}' is not a day of the week.");
        }

        return Array.AsReadOnly(copy);
    }

    /// <summary>Copies the days of BYDAY, and checks them.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    private protected static IReadOnlyList<ByDay>? CopyDays(IReadOnlyList<ByDay>? value)
    {
        if (value is null)
            return null;

        ByDay[] copy = [.. value];
        foreach (var day in copy)
        {
            if (GetDayError(day) is { } error)
                throw new ArgumentOutOfRangeException(nameof(value), error);
        }

        return Array.AsReadOnly(copy);
    }

    private static string? GetDayError(ByDay day)
    {
        if (day.DayOfWeek is < DayOfWeek.Sunday or > DayOfWeek.Saturday)
            return $"BYDAY value '{day.DayOfWeek}' is not a day of the week.";

        if (day.Ordinal is 0 or > 53 or < -53)
            return $"BYDAY value '{day}' is invalid. The ordinal must be between 1 and 53 or between -53 and -1.";

        return null;
    }

    private static string? GetRangeError(IEnumerable<int> values, string partName, int min, int max, bool allowNegative)
    {
        foreach (var value in values)
        {
            if ((value >= min && value <= max) || (allowNegative && value <= -min && value >= -max))
                continue;

            var range = allowNegative
                ? $"between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)} or between -{max.ToString(CultureInfo.InvariantCulture)} and -{min.ToString(CultureInfo.InvariantCulture)}"
                : $"between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}";
            return $"{partName} value '{value.ToString(CultureInfo.InvariantCulture)}' is invalid. Must be {range}.";
        }

        return null;
    }

    /// <summary>Parses a comma-separated list of integers, each one written as <see cref="TryParseInt32"/> requires.</summary>
    private static List<int> SplitToInt32List(ReadOnlySpan<char> text, string partName, int min, int max, bool allowNegative, int maxDigits)
    {
        var list = new List<int>();
        var remaining = text;
        while (true)
        {
            var commaIndex = remaining.IndexOf(',');
            var part = commaIndex >= 0 ? remaining[..commaIndex] : remaining;
            if (!TryParseInt32(part, allowNegative, maxDigits, out var value))
                throw new FormatException($"{partName} value '{part}' is invalid.");

            list.Add(value);
            if (commaIndex < 0)
                break;

            remaining = remaining[(commaIndex + 1)..];
        }

        if (GetRangeError(list, partName, min, max, allowNegative) is { } error)
            throw new FormatException(error);

        return list;
    }

    /// <summary>Gets all occurrences of the recurrence starting from the specified date.</summary>
    /// <param name="startDate">The start of the recurrence, as the DTSTART of an iCalendar event.</param>
    /// <returns>An enumerable sequence of occurrence dates.</returns>
    /// <remarks>
    /// <para><paramref name="startDate"/> is the start of the recurrence, not the instant to search from: COUNT counts the
    /// occurrences from it, and INTERVAL is aligned on it. To get the occurrences of a series on or after another date, enumerate
    /// from the start of the series and skip the earlier occurrences.</para>
    /// <para>The start is returned only when the rule generates it. <see cref="GetEventOccurrences"/> always returns it, as the first occurrence of an iCalendar event.</para>
    /// <para>A rule cannot express a fraction of a second, so every occurrence takes the fractional second of <paramref name="startDate"/>,
    /// as it takes the other time components the rule does not specify.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The rule has parts that RFC 5545 does not allow together, such as <see cref="EndDate"/> and <see cref="Occurrences"/>. It is thrown when the enumeration starts.</exception>
    public virtual IEnumerable<DateTime> GetNextOccurrences(DateTime startDate)
    {
        return GetNextOccurrences(startDate, offset: null);
    }

    /// <summary>Gets all occurrences of the recurrence, reading <paramref name="startDate"/> as a wall-clock time at <paramref name="offset"/> when one is specified.</summary>
    /// <remarks>A fixed offset turns an instant UNTIL into a wall-clock time at that offset, so the occurrences are bounded by instant.</remarks>
    internal IEnumerable<DateTime> GetNextOccurrences(DateTime startDate, TimeSpan? offset)
    {
        EnsureValid();

        var maxCount = Occurrences;
        if (maxCount is 0)
            yield break;

        DateTime? endDate;
        if (offset is { } value && EndBound is { Kind: not DateTimeKind.Unspecified } instant)
        {
            var ticks = instant.ToUniversalTime().Ticks + value.Ticks;
            if (ticks < DateTime.MinValue.Ticks)
                yield break;

            endDate = new DateTime(Math.Min(ticks, DateTime.MaxValue.Ticks), DateTimeKind.Unspecified);
        }
        else
        {
            endDate = GetEndBound(EndBound, startDate.Kind);
        }

        var count = 0;
        foreach (var next in GetNextOccurrencesInternal(startDate, endDate))
        {
            if (endDate.HasValue && next > endDate.Value)
                yield break;

            yield return next;

            count++;
            if (count >= maxCount)
                yield break;
        }

        // The occurrences have the kind of the start date. When both values denote instants, the bound is expressed in that
        // kind so the comparison is between instants; a wall-clock value on either side leaves nothing to convert.
        static DateTime? GetEndBound(DateTime? endDate, DateTimeKind startKind)
        {
            return endDate switch
            {
                null => null,
                { Kind: DateTimeKind.Unspecified } => endDate,
                { } value when startKind is DateTimeKind.Utc => value.ToUniversalTime(),
                { } value when startKind is DateTimeKind.Local => value.ToLocalTime(),
                _ => endDate,
            };
        }
    }

    /// <summary>Gets all occurrences of the recurrence, reading <paramref name="startDate"/> as a wall-clock time in <paramref name="timeZone"/>.</summary>
    /// <param name="startDate">The wall-clock time to start generating occurrences from. Its <see cref="DateTime.Kind"/> is ignored.</param>
    /// <param name="timeZone">The time zone the recurrence is expressed in, as an iCalendar DTSTART;TZID= would.</param>
    /// <returns>An enumerable sequence of occurrences, each carrying the UTC offset in effect at that occurrence.</returns>
    /// <remarks>
    /// <para>The occurrences keep their wall-clock time across a daylight saving transition, so their UTC offset changes.
    /// A local time made invalid or ambiguous by a transition is resolved as RFC 5545 section 3.3.5 requires: an ambiguous
    /// time keeps its first occurrence, and an invalid time is read with the UTC offset in effect before the gap.</para>
    /// <para>A time inside the gap of a forward transition therefore moves forward by the length of the gap, which can place
    /// its instance after the instances of the times that follow it: the occurrences are still returned in increasing
    /// order. An instance that denotes the same instant as another one, as the hour skipped by a forward transition does
    /// for an hourly recurrence, is ignored as RFC 5545 section 3.8.5.3 requires. COUNT counts the instances in the order
    /// the recurrence generates their wall-clock times, and a duplicate does not count again. Across a backward transition,
    /// the instants of the repeated hour are skipped.</para>
    /// <para>An occurrence outside the range of <see cref="DateTimeOffset"/> is not returned: the enumeration ends at the
    /// first one after the range.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The rule has parts that RFC 5545 does not allow together, such as <see cref="EndDate"/> and <see cref="Occurrences"/>. It is thrown when the enumeration starts.</exception>
    public virtual IEnumerable<DateTimeOffset> GetNextOccurrences(DateTime startDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        return Iterate(this, DateTime.SpecifyKind(startDate, DateTimeKind.Unspecified), timeZone);

        static IEnumerable<DateTimeOffset> Iterate(RecurrenceRule rule, DateTime wallClockStart, TimeZoneInfo timeZone)
        {
            rule.EnsureValid();
            var maxCount = rule.Occurrences;
            if (maxCount is 0)
                yield break;

            var endDate = rule.EndBound;
            Func<DateTime, DateTimeOffset, bool>? isAfterEnd = endDate.HasValue ? (wallClock, occurrence) => IsAfterEndDate(wallClock, occurrence, endDate.Value) : null;
            var wallClockOccurrences = rule.GetNextOccurrencesInternal(wallClockStart, GetWallClockEndBound(endDate));
            foreach (var occurrence in Utilities.ToDateTimeOffsets(wallClockOccurrences, timeZone, maxCount, isAfterEnd))
            {
                yield return occurrence;
            }
        }

        // The wall clock of an instant is less than one day away from its UTC value, so this bound never stops the
        // enumeration before an occurrence that the exact comparison of IsAfterEndDate keeps.
        static DateTime? GetWallClockEndBound(DateTime? endDate)
        {
            if (endDate is not { } value || value.Kind is DateTimeKind.Unspecified)
                return endDate;

            var utc = value.ToUniversalTime();
            return utc.Ticks < DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay ? utc.AddDays(1) : DateTime.MaxValue;
        }

        static bool IsAfterEndDate(DateTime wallClock, DateTimeOffset occurrence, DateTime endDate) => endDate.Kind switch
        {
            // A UTC UNTIL bounds the recurrence by instant, not by wall clock.
            DateTimeKind.Utc => occurrence.UtcDateTime > endDate,
            DateTimeKind.Local => occurrence.UtcDateTime > endDate.ToUniversalTime(),

            // A floating UNTIL is a wall-clock reading in the recurrence's own time zone.
            _ => wallClock > endDate,
        };
    }

    /// <summary>Gets all occurrences of the recurrence, starting from the instant <paramref name="startDate"/> denotes.</summary>
    /// <param name="startDate">The instant to start generating occurrences from. It is reduced to a wall-clock time in <paramref name="timeZone"/>.</param>
    /// <param name="timeZone">The time zone the recurrence is expressed in, as an iCalendar DTSTART;TZID= would.</param>
    /// <returns>An enumerable sequence of occurrences, each carrying the UTC offset in effect at that occurrence.</returns>
    /// <remarks>
    /// <para>The recurrence starts at the wall-clock reading of <paramref name="startDate"/>, as it would with a DTSTART;TZID=
    /// holding that reading, but no occurrence before <paramref name="startDate"/> is returned.</para>
    /// <para>Reducing an instant to a wall-clock time is lossy in the hour repeated by a backward transition, where both
    /// readings denote the same wall clock and RFC 5545 section 3.3.5 means the first one. When <paramref name="startDate"/>
    /// is the second one, the instances of the repeated hour denote instants before it and are not returned, although they
    /// still count towards COUNT. Use the <see cref="DateTime"/> overload to start from the first reading.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    public IEnumerable<DateTimeOffset> GetNextOccurrences(DateTimeOffset startDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        return Utilities.SkipBefore(GetNextOccurrences(Utilities.ToWallClockClamped(startDate, timeZone), timeZone), startDate);
    }

    /// <summary>Gets the start times of the occurrences of an iCalendar event that has this rule: <paramref name="start"/>, then the occurrences of the rule after it.</summary>
    /// <param name="start">The start of the event, its DTSTART.</param>
    /// <param name="isAllDay"><see langword="true"/> when DTSTART is a date (<c>VALUE=DATE</c>). The time of <paramref name="start"/> is then ignored, as <see cref="ByHours"/>, <see cref="ByMinutes"/> and <see cref="BySeconds"/> are (RFC 5545 section 3.3.10).</param>
    /// <returns>An enumerable sequence of occurrence dates, which never ends when the rule is <see cref="IsForever"/> and keeps matching dates.</returns>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Scheduling.Tests/RecurrenceRuleTests.cs" ref:region="RecurrenceRule_GetEventOccurrences" ref:dedent="true">
    /// var rule = RecurrenceRule.Parse("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3");
    /// var dtStart = new DateTime(2026, 01, 15, 17, 00, 00); // A Thursday
    ///
    /// // The start of an event is its first occurrence, and counts in COUNT
    /// Assert.Equal(
    ///     [new DateTime(2026, 01, 15, 17, 00, 00), new DateTime(2026, 01, 30, 17, 00, 00), new DateTime(2026, 02, 27, 17, 00, 00)],
    ///     rule.GetEventOccurrences(dtStart));
    ///
    /// // The dates of the rule only
    /// Assert.Equal(
    ///     [new DateTime(2026, 01, 30, 17, 00, 00), new DateTime(2026, 02, 27, 17, 00, 00), new DateTime(2026, 03, 27, 17, 00, 00)],
    ///     rule.GetNextOccurrences(dtStart));
    /// </code>
    /// </example>
    /// <remarks>
    /// RFC 5545 section 3.8.5.3 makes DTSTART the first instance of an event, and counts it in COUNT, even when the rule does not
    /// generate it or ends before it. <see cref="GetNextOccurrences(DateTime)"/> returns only the dates the rule generates.
    /// </remarks>
    /// <exception cref="NotSupportedException"><paramref name="isAllDay"/> is <see langword="true"/>, and the rule has a frequency of less than a day, or has <see cref="BySetPositions"/> with times.</exception>
    /// <exception cref="InvalidOperationException">The rule has parts that RFC 5545 does not allow together, such as <see cref="EndDate"/> and <see cref="Occurrences"/>. It is thrown when the enumeration starts.</exception>
    public IEnumerable<DateTime> GetEventOccurrences(DateTime start, bool isAllDay = false)
    {
        if (!isAllDay)
            return Iterate(this, start);

        if (this is HourlyRecurrenceRule or MinutelyRecurrenceRule or SecondlyRecurrenceRule)
            throw new NotSupportedException($"The recurrence rule '{this}' has a frequency of less than a day, which an all-day event does not support.");

        var rule = this;
        if (!IsEmpty(ByHours) || !IsEmpty(ByMinutes) || !IsEmpty(BySeconds))
        {
            // The positions would select among the ignored times
            if (!IsEmpty(BySetPositions))
                throw new NotSupportedException($"The recurrence rule '{this}' selects times with BYSETPOS, which an all-day event does not support.");

            rule = Clone();
            rule.ByHours = null;
            rule.ByMinutes = null;
            rule.BySeconds = null;
        }

        return Iterate(rule, start.Date);

        static IEnumerable<DateTime> Iterate(RecurrenceRule rule, DateTime start)
        {
            rule.EnsureValid();
            var maxCount = rule.Occurrences;
            yield return start;

            var count = 1;
            if (count >= maxCount)
                yield break;

            foreach (var occurrence in rule.GetNextOccurrences(start))
            {
                if (occurrence == start)
                    continue;

                yield return occurrence;

                count++;
                if (count >= maxCount)
                    yield break;
            }
        }
    }

    /// <summary>Generates the sequence of occurrence dates, in increasing order and without duplicates.</summary>
    /// <param name="startDate">The date to start generating occurrences from.</param>
    /// <param name="endBound">A wall-clock value after which no occurrence is needed, so that a rule whose periods stop matching still ends.</param>
    /// <returns>An enumerable sequence of occurrence dates.</returns>
    private protected abstract IEnumerable<DateTime> GetNextOccurrencesInternal(DateTime startDate, DateTime? endBound);

    /// <summary>Gets the RFC 5545 string representation of this recurrence rule.</summary>
    public abstract string Text { get; }

    /// <summary>Indicates whether the rules have the same <see cref="Text"/>.</summary>
    /// <param name="other">The other rule.</param>
    /// <returns><see langword="true"/> when the rules are equal; otherwise, <see langword="false"/>.</returns>
    public bool Equals([NotNullWhen(true)] RecurrenceRule? other) => ReferenceEquals(this, other) || (other is not null && Text == other.Text);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as RecurrenceRule);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);

    /// <summary>Indicates whether two rules have the same <see cref="Text"/>.</summary>
    public static bool operator ==(RecurrenceRule? left, RecurrenceRule? right) => Equals(left, right);

    /// <summary>Indicates whether two rules have a different <see cref="Text"/>.</summary>
    public static bool operator !=(RecurrenceRule? left, RecurrenceRule? right) => !Equals(left, right);

    /// <inheritdoc />
    public override string ToString()
    {
        return Text;
    }
}
