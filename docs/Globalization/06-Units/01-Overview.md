---
title: Units
description: Format measures, compact numbers and durations in the words and the abbreviations of a language.
---

`Meziantou.Framework.Globalization.Units` formats numbers with a unit, in the words and the abbreviations of a
language, with the plural form of the number:

- [Measures](02-Measures.md): "42.5 km/h", "3 kilogrammes", "5 дней". The
  [UnitFormatter](cref:Meziantou.Framework.Globalization.UnitFormatter) formats them as `Intl.NumberFormat` does with
  the `unit` style.
- [Compact numbers](03-CompactNumbers.md): "1.2K", "15 million", "1,2 Mio.". The
  [CompactNumberFormatter](cref:Meziantou.Framework.Globalization.CompactNumberFormatter) formats them as
  `Intl.NumberFormat` does with the `compact` notation.
- [Durations](04-Durations.md): "1 hr, 30 min", "1:30:00". The
  [DurationFormatter](cref:Meziantou.Framework.Globalization.DurationFormatter) formats a `TimeSpan` as
  `Intl.DurationFormat` does.

<InstallNuGetPackage Id="Meziantou.Framework.Globalization.Units" />

The package depends on `Meziantou.Framework.Globalization.PluralRules`, which selects the plural forms.
