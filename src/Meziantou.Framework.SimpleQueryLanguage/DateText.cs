namespace Meziantou.Framework.SimpleQueryLanguage;

/// <summary>Reads what <see cref="DateTime.TryParse(string, IFormatProvider, DateTimeStyles, out DateTime)"/> does not tell about a date.</summary>
internal static class DateText
{
    /// <summary>
    /// Gets whether a text that parses as a date has a year, a month and a day. The parsers of .NET complete the missing parts:
    /// the day is the first one, and the year, or the whole date, come from the system clock.
    /// </summary>
    /// <remarks>
    /// Only the numbers and the names of the months are counted, as the text is known to be a date. The numbers of the time and
    /// of the offset do not count: <c>10:30:15.5</c>, <c>10 AM</c>, <c>10時</c>, <c>+02:00</c>, <c>+02</c>. The three parts follow each
    /// other: the parsers of .NET complete <c>3 9AM 3-1</c>, which has a time between its numbers.
    /// </remarks>
    public static bool HasYearMonthAndDay(ReadOnlySpan<char> text)
    {
        var parts = 0;
        var previousNumber = NumberKind.DatePart;
        var hasDesignator = false;
        var hasTimeSuffix = false;
        var index = 0;
        while (index < text.Length)
        {
            var start = index;
            if (char.IsAsciiDigit(text[index]))
            {
                index = SkipWhile(text, index, char.IsAsciiDigit);
                previousNumber = GetNumberKind(text[..start], text[index..].TrimStart(), previousNumber, parts);
                parts = previousNumber is NumberKind.DatePart ? parts + 1 : 0;
            }
            else if (char.IsAsciiLetter(text[index]))
            {
                index = SkipWhile(text, index, char.IsAsciiLetter);
                if (IsMonthName(text[start..index]))
                {
                    parts++;
                }
                else if (!IsDayName(text[start..index]) || text[index..].TrimStart() is ['-', ..])
                {
                    parts = 0;
                }

                // .NET accepts many designators, and ignores the numbers between them: 1PM 2PM 3/18
                if (IsDesignator(text[start..index]))
                {
                    if (hasDesignator)
                        return false;

                    hasDesignator = true;
                }
            }
            else
            {
                // .NET ignores some words after a colon, and then reads the time further: 10:Z30
                if (text[index] is ':' && (text[(index + 1)..].TrimStart() is not [var next, ..] || !char.IsAsciiDigit(next)))
                    return false;

                hasTimeSuffix |= IsTimeSuffix(text[index]);
                index++;
            }

            // After 10時, .NET can read the numbers without a suffix as the rest of the time: it completes 10時 30 3/18
            if (parts is 3)
                return HasSuffixes(text, text[..start].TrimEnd(), text[index..]) && (!hasTimeSuffix || text.ContainsAny('日', '일'));
        }

        return false;

        static int SkipWhile(ReadOnlySpan<char> text, int index, Func<char, bool> predicate)
        {
            while (index < text.Length && predicate(text[index]))
            {
                index++;
            }

            return index;
        }

        // When a number has the suffix of a part of the date, .NET does not read the other parts in the numbers without a suffix:
        // it completes 3月18 10 with the current year. Only the day can go without it, after the month and at the end: it reads
        // 2026年3月18, but completes 2026年3月18 10:30
        static bool HasSuffixes(ReadOnlySpan<char> text, ReadOnlySpan<char> beforeLastPart, ReadOnlySpan<char> afterLastPart)
        {
            var hasYear = text.ContainsAny('年', '년');
            var hasMonth = text.ContainsAny('月', '월');
            var hasDay = text.ContainsAny('日', '일');
            return hasYear == hasMonth
                && (hasDay == hasMonth || (beforeLastPart is [.., '月' or '월'] && !afterLastPart.ContainsAnyInRange('0', '9')));
        }

        static NumberKind GetNumberKind(ReadOnlySpan<char> textBefore, ReadOnlySpan<char> after, NumberKind previousNumber, int parts)
        {
            var before = textBefore.TrimEnd();
            if (before is [.., ':'])
                return previousNumber is NumberKind.Minutes ? NumberKind.Seconds : NumberKind.Minutes;

            if (after is [':', ..] || (after is [var next, ..] && IsTimeSuffix(next)) || before is [.., '+'])
                return NumberKind.Time;

            // A '-' separates two parts of the date, or is the sign of the offset: 10:30 -0800, -08 3/18, 3.18.-0800
            if (before is [.. var beforeSign, '-'] && (parts is 0 || beforeSign.TrimEnd() is [.., '.' or ',' or '/' or '-']))
                return NumberKind.Time;

            // The fraction touches the seconds: 10:30:15.5. Otherwise the separator is between the time and the date: 10:30, 3/18/2026
            if (previousNumber is NumberKind.Seconds && textBefore is [.., >= '0' and <= '9', '.' or ','])
                return NumberKind.Time;

            return IsHourOfDesignator(after) ? NumberKind.Time : NumberKind.DatePart;
        }

        static bool IsTimeSuffix(char c) => c is '時' or '时' or '시' or '分' or '분' or '秒' or '초';

        // The designator is after the hour, or before the time: 3/18/2026 10 AM, 2026-03-18 AM 10:30
        static bool IsHourOfDesignator(ReadOnlySpan<char> after)
        {
            if (!IsDesignator(after))
                return false;

            var afterDesignator = after[SkipWhile(after, 0, char.IsAsciiLetter)..].TrimStart();
            var nextNumberLength = SkipWhile(afterDesignator, 0, char.IsAsciiDigit);
            return nextNumberLength is 0 || afterDesignator[nextNumberLength..].TrimStart() is not [':', ..];
        }

        static bool IsDesignator(ReadOnlySpan<char> text)
        {
            return text.StartsWith("AM", StringComparison.OrdinalIgnoreCase) || text.StartsWith("PM", StringComparison.OrdinalIgnoreCase);
        }

        // The day of the week can be between the parts of the date: 18 Wed Mar 2026. A '-' after it is the sign of the offset: Jan 3 Sun-3
        static bool IsDayName(ReadOnlySpan<char> word)
        {
            if (word.Length < 3)
                return false;

            foreach (var name in CultureInfo.InvariantCulture.DateTimeFormat.DayNames)
            {
                if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        static bool IsMonthName(ReadOnlySpan<char> word)
        {
            if (word.Length < 3)
                return false;

            foreach (var name in CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedMonthNames)
            {
                if (name.Length > 0 && word.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    private enum NumberKind
    {
        DatePart,

        /// <summary>The hour, the fraction of the seconds, or a number of the offset.</summary>
        Time,

        /// <summary>The number after the first colon of a time.</summary>
        Minutes,

        /// <summary>The number after the second colon of a time.</summary>
        Seconds,
    }
}
