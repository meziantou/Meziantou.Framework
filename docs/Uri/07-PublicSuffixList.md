---
title: Public Suffix List
description: Find the public suffix, the registrable domain and the subdomain of a host name, and tell whether two hosts are the same site.
---

The [Public Suffix List](https://publicsuffix.org/list/) lists the domain names under which anyone can register a name: `com`, `co.uk`, and services such as `github.io`. It tells which part of a host name a registrant controls: use it to scope cookies, or to decide whether two hosts are the same site.

[PublicSuffixList](cref:Meziantou.Framework.PublicSuffixList) looks host names up in a snapshot of the list compiled into the assembly: it never accesses the network.

## Decompose a host name

<!-- ref:../../tests/Meziantou.Framework.Uri.Tests/PublicSuffixListTests.cs;region=PublicSuffixList_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// Get the registrable domain (eTLD+1)
Assert.Equal("example.co.uk", PublicSuffixList.GetRegistrableDomain("www.example.co.uk"));
Assert.Null(PublicSuffixList.GetRegistrableDomain("co.uk"));

// Get the public suffix (eTLD)
Assert.Equal("co.uk", PublicSuffixList.GetPublicSuffix("www.example.co.uk"));

// Test if a domain is a public suffix
Assert.True(PublicSuffixList.IsPublicSuffix("co.uk"));
Assert.False(PublicSuffixList.IsPublicSuffix("example.com"));

// Decompose a domain name
Assert.True(PublicSuffixList.TryGetDomainInfo("www.a.example.co.uk", out DomainInfo info));
Assert.Equal("co.uk", info.PublicSuffix);
Assert.Equal("example.co.uk", info.RegistrableDomain);
Assert.Equal("www.a", info.Subdomain);
Assert.Equal(PublicSuffixRuleSources.Icann, info.Source);
Assert.True(info.IsKnownPublicSuffix);

// A Uri can be used directly
Assert.True(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://www.example.co.uk/path"), out _));
```
<!-- endref -->

| Member | `www.a.example.co.uk` |
| --- | --- |
| [GetPublicSuffix](cref:Meziantou.Framework.PublicSuffixList.GetPublicSuffix), [DomainInfo.PublicSuffix](cref:Meziantou.Framework.DomainInfo.PublicSuffix) | `co.uk`: the public suffix, or effective top-level domain (eTLD). |
| [GetRegistrableDomain](cref:Meziantou.Framework.PublicSuffixList.GetRegistrableDomain), [DomainInfo.RegistrableDomain](cref:Meziantou.Framework.DomainInfo.RegistrableDomain) | `example.co.uk`: the public suffix and one more label (eTLD+1). |
| [DomainInfo.Subdomain](cref:Meziantou.Framework.DomainInfo.Subdomain) | `www.a`: the labels before the registrable domain. |
| [DomainInfo.Domain](cref:Meziantou.Framework.DomainInfo.Domain) | `www.a.example.co.uk`: the normalized host name. |

- [GetRegistrableDomain](cref:Meziantou.Framework.PublicSuffixList.GetRegistrableDomain) returns `null` when the host name is itself a public suffix, such as `co.uk`, and [DomainInfo.Subdomain](cref:Meziantou.Framework.DomainInfo.Subdomain) is `null` when there is no label before the registrable domain.
- [TryGetDomainInfo](cref:Meziantou.Framework.PublicSuffixList.TryGetDomainInfo) returns everything in one lookup. It accepts a string, a `ReadOnlySpan<char>` or a `Uri`, and returns `false` for a host that is not a domain name, such as an IP address. A relative `Uri` has no host, so the result is `false` too, even for `//example.com/`.
- [IsPublicSuffix](cref:Meziantou.Framework.PublicSuffixList.IsPublicSuffix) tells whether the host name is a suffix of the list.

## Tell whether two hosts are the same site

Two hosts belong to the same site when they have the same registrable domain:

<!-- ref:../../tests/Meziantou.Framework.Uri.Tests/PublicSuffixListTests.cs;region=PublicSuffixList_SameSite;format=md-fenced-code-block;dedent=true -->
```csharp
static bool IsSameSite(string host1, string host2)
{
    var site1 = PublicSuffixList.GetRegistrableDomain(host1);
    var site2 = PublicSuffixList.GetRegistrableDomain(host2);
    return site1 is not null && site1 == site2;
}

Assert.True(IsSameSite("www.example.co.uk", "shop.example.co.uk"));
Assert.False(IsSameSite("example.co.uk", "contoso.co.uk"));

// github.io is a public suffix: two sites hosted there are different sites
Assert.False(IsSameSite("alice.github.io", "bob.github.io"));

// An IP address has no registrable domain
Assert.False(IsSameSite("127.0.0.1", "10.0.0.1"));
```
<!-- endref -->

Check that the registrable domain is not `null`: a host name that is a public suffix and an IP address have none. Such hosts are the same site only when they are equal.

## Normalization and invalid input

The host name is lower-cased, a trailing dot is ignored, and the ideographic full stops (`。`, `．` and `｡`) are replaced with a dot, as in a browser. A host name whose top-level domain is not in the list still has a public suffix, by the implicit `*` rule of the list:

<!-- ref:../../tests/Meziantou.Framework.Uri.Tests/PublicSuffixListTests.cs;region=PublicSuffixList_Normalization;format=md-fenced-code-block;dedent=true -->
```csharp
// The domain is lower-cased and a trailing dot is ignored
Assert.True(PublicSuffixList.TryGetDomainInfo("WWW.Example.COM.", out var info));
Assert.Equal("www.example.com", info.Domain);
Assert.Equal("example.com", info.RegistrableDomain);

// A top-level domain that is not in the list is still a public suffix, by the implicit "*" rule
Assert.True(PublicSuffixList.TryGetDomainInfo("www.example.unknowntld", out var unknown));
Assert.Equal("unknowntld", unknown.PublicSuffix);
Assert.Equal("example.unknowntld", unknown.RegistrableDomain);
Assert.False(unknown.IsKnownPublicSuffix);
Assert.Equal(PublicSuffixRuleSources.None, unknown.Source);
Assert.False(PublicSuffixList.IsPublicSuffix("unknowntld"));

// A value that is not a domain name
Assert.False(PublicSuffixList.TryGetDomainInfo("example..com", out _));
Assert.Null(PublicSuffixList.GetRegistrableDomain(""));

// An IP address is not a domain name
Assert.False(PublicSuffixList.TryGetDomainInfo("192.168.1.1", out _));
Assert.False(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://192.168.1.1/"), out _));
```
<!-- endref -->

- [DomainInfo.IsKnownPublicSuffix](cref:Meziantou.Framework.DomainInfo.IsKnownPublicSuffix) is `false` when no rule of the list matched and the implicit rule applied, and [IsPublicSuffix](cref:Meziantou.Framework.PublicSuffixList.IsPublicSuffix) returns `false` for such a top-level domain.
- A value that is not a domain name (an empty label, a forbidden character, a label of more than 63 characters in its ASCII form, more than 253 characters, an internationalized name that the URL standard rejects, a last label that is a number, as in an IP address) makes [TryGetDomainInfo](cref:Meziantou.Framework.PublicSuffixList.TryGetDomainInfo) return `false`, and the other methods return `null` or `false`. They do not throw.
- An internationalized host name keeps the form it was given in: the lookup uses its ASCII form, and the results are parts of the normalized input.

## Choose the sections of the list

The list has two sections: the suffixes delegated by ICANN, and the private suffixes that domain holders submitted, such as `blogspot.com` or `github.io`. Both are used by default. Pass a [PublicSuffixRuleSources](cref:Meziantou.Framework.PublicSuffixRuleSources) value to use one of them only:

<!-- ref:../../tests/Meziantou.Framework.Uri.Tests/PublicSuffixListTests.cs;region=PublicSuffixList_RuleSources;format=md-fenced-code-block;dedent=true -->
```csharp
// blogspot.com is a private rule
Assert.Equal("foo.blogspot.com", PublicSuffixList.GetRegistrableDomain("foo.blogspot.com"));
Assert.Equal("blogspot.com", PublicSuffixList.GetRegistrableDomain("foo.blogspot.com", PublicSuffixRuleSources.Icann));
```
<!-- endref -->

[DomainInfo.Source](cref:Meziantou.Framework.DomainInfo.Source) tells which section the matching rule comes from, and is [PublicSuffixRuleSources.None](cref:Meziantou.Framework.PublicSuffixRuleSources.None) when no rule matched. Keep both sections to decide what a registrant controls; use [Icann](cref:Meziantou.Framework.PublicSuffixRuleSources.Icann) alone to group host names by the domain that was bought from a registrar.

## Version of the list

The list changes over time, and the snapshot is updated when a new version of the package is released. [PublicSuffixList.LastUpdated](cref:Meziantou.Framework.PublicSuffixList.LastUpdated) returns the date of the snapshot and [PublicSuffixList.RuleCount](cref:Meziantou.Framework.PublicSuffixList.RuleCount) its number of rules. Update the package to get the recent suffixes.

## Next steps

- [Limitations](08-Limitations.md): what the library does not do.
