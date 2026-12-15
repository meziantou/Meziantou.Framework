---
title: Introduction
description: The Meziantou.Framework.Globalization packages format text the way each language writes it, with the data of the Unicode CLDR.
---

The `Meziantou.Framework.Globalization.*` packages write dates, lists, measures, durations, relative times and the
names of languages and regions the way each language writes them, in hundreds of locales, and give the conventions of a
locale. .NET formats numbers and dates, but it has no API for most of these texts, and its results depend on the ICU
version of the machine.

## What you can do with them

- **Select the plural form** of a number, to choose the text that goes with it: "1 plik", "3 pliki", "5 plików". See
  [Plural rules](03-PluralRules/01-Overview.md).
- **Format lists**: "apples, pears, and plums", "pommes, poires ou prunes". See [Lists](04-Lists/01-Overview.md).
- **Get the names** of languages, regions, scripts and calendars in any language: "Allemagne", "anglais britannique".
  See [Display names](05-DisplayNames/01-Overview.md).
- **Format measures, compact numbers and durations**: "42.5 km/h", "1.2K", "1 hr, 30 min". See
  [Units](06-Units/01-Overview.md).
- **Format relative times**: "in 3 days", "yesterday", "il y a 2 heures". See
  [Relative time](07-RelativeTime/01-Overview.md).
- **Get the conventions of a locale**: the first day of the week, the weekend, the hour cycle, and the canonical form of
  its language tag. See [Locales](08-Locales/01-Overview.md).
- **Format dates and times** from the fields to display, date ranges and time zone names: "Saturday, January 3",
  "Jan 3 – 5, 2026", "Central European Summer Time". See [Dates and times](09-Dates/01-Overview.md).

## Packages

| Package | Main types | Pages |
| --- | --- | --- |
| `Meziantou.Framework.Globalization.PluralRules` | [PluralRules](cref:Meziantou.Framework.Globalization.PluralRules) | [Plural rules](03-PluralRules/01-Overview.md) |
| `Meziantou.Framework.Globalization.Lists` | [ListFormatter](cref:Meziantou.Framework.Globalization.ListFormatter) | [Lists](04-Lists/01-Overview.md) |
| `Meziantou.Framework.Globalization.DisplayNames` | [DisplayNames](cref:Meziantou.Framework.Globalization.DisplayNames) | [Display names](05-DisplayNames/01-Overview.md) |
| `Meziantou.Framework.Globalization.Units` | [UnitFormatter](cref:Meziantou.Framework.Globalization.UnitFormatter), [CompactNumberFormatter](cref:Meziantou.Framework.Globalization.CompactNumberFormatter), [DurationFormatter](cref:Meziantou.Framework.Globalization.DurationFormatter) | [Units](06-Units/01-Overview.md) |
| `Meziantou.Framework.Globalization.RelativeTime` | [RelativeTimeFormatter](cref:Meziantou.Framework.Globalization.RelativeTimeFormatter) | [Relative time](07-RelativeTime/01-Overview.md) |
| `Meziantou.Framework.Globalization.Locales` | [Locale](cref:Meziantou.Framework.Globalization.Locale) | [Locales](08-Locales/01-Overview.md) |
| `Meziantou.Framework.Globalization.Dates` | [DateTimeFormatter](cref:Meziantou.Framework.Globalization.DateTimeFormatter) | [Dates and times](09-Dates/01-Overview.md) |

Each package contains only the data it needs: install only the ones you use. Their sizes differ a lot: the lists add a
few dozen kilobytes to your application, the display names about 3 MB and the dates about 3.7 MB. The types of all the packages are in the
`Meziantou.Framework.Globalization` namespace.

## Where the data comes from

The texts and the rules come from the [Unicode CLDR](https://cldr.unicode.org/), which is included in the packages, and
the time zones from the [IANA time zone database](https://www.iana.org/time-zones). The
results do not depend on the operating system, on the version of ICU, or on the invariant globalization mode, and the
packages work in the browser (WebAssembly). The formatters give the same results as the `Intl` objects of JavaScript
for the same CLDR version.

Each formatter has a `CldrVersion` property, the version of its data. A new version of a package can come with a newer
CLDR, which changes some texts: a translation, an abbreviation, a space. Display the results, but do not parse them or
store them to compare them later. See [Getting started](02-GettingStarted.md#the-texts-change-with-the-cldr).
