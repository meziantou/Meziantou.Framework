---
title: Limitations
description: What the URL patterns, the query string helpers and the Public Suffix List do not do.
---

## URL patterns

- **Regular expressions are .NET regular expressions.** The URL Pattern standard defines the regular expression groups with the JavaScript syntax. This library runs them with the .NET engine, so the syntax that differs between the two does not behave the way it does in a browser; for instance, the set operations of the JavaScript `v` flag (`[\d&&[0-1]]`) are not supported.
- **Regular expressions have no timeout.** A regular expression that backtracks a lot, such as `(a|aa)+`, or a wildcard next to a regular expression, can take a very long time to reject some URLs. This also happens with a pattern that you wrote, when the URL comes from a user. The patterns without regular expression group ([HasRegExpGroups](cref:Meziantou.Framework.UrlPattern.HasRegExpGroups) is `false`) do not have this problem, whatever their wildcards and modifiers: the time to match a URL is at most proportional to its length multiplied by the size of the pattern. Do not create patterns from text that users supply, or accept only the ones without regular expression group and limit their length.
- **No URL type.** The library parses URLs to match them, but returns no parsed URL: use `System.Uri` for that. The values in a match result are in the normalized form of the URL standard, which can differ from what `System.Uri` returns for the same URL, for instance on percent-encoding.
- **No pattern generation.** A pattern cannot build a URL from the values of its groups.

## Query strings

- **Strings in, strings out.** The helpers work on URL strings and do not validate them: they split the string at the first `?` and the first `#`.
- **Names are case-sensitive.**
- **Text only.** A parsed query string holds text, decoded as UTF-8. An escape sequence that is not valid UTF-8 (`%FF`, or `%E9` for the `é` of a site that uses Latin-1) is kept as it is written, and cannot be told from the text `%FF`: writing the parsed parameters with [SetQueryString](cref:Meziantou.Framework.QueryStringUtilities.SetQueryString) gives `%25FF`. To change such a URL, use [AddQueryString](cref:Meziantou.Framework.QueryStringUtilities.AddQueryString), [AddOrReplaceQueryString](cref:Meziantou.Framework.QueryStringUtilities.AddOrReplaceQueryString) or [RemoveQueryString](cref:Meziantou.Framework.QueryStringUtilities.RemoveQueryString), which do not modify the other parameters.

## Public Suffix List

- **A snapshot.** The list is the one of the package version you use: a suffix added to the list after that version is unknown until you update the package. See [Version of the list](07-PublicSuffixList.md#version-of-the-list).
- **Domain names only.** IP addresses are not domain names: [TryGetDomainInfo](cref:Meziantou.Framework.PublicSuffixList.TryGetDomainInfo) returns `false` for them, and for any host whose last label is a number.

## Internationalized host names

The host names that contain non-ASCII characters are converted to their ASCII form as the URL standard requires (Unicode UTS #46), in URL patterns and in the Public Suffix List. The conversion uses the data of [Meziantou.Framework.Unicode](../Unicode/01-Introduction.md) and not ICU, so the results are the same on every platform and with `InvariantGlobalization` enabled.

- **Another version of Unicode.** A browser that uses another version of Unicode can convert, accept or reject the characters that changed between the two versions differently.
- **ASCII host names are not validated.** As the URL standard requires, an ASCII host name is only lower-cased: `xn--a.com` is accepted although `xn--a` is not valid Punycode. Some browsers, and older versions of the standard, reject such a URL.
