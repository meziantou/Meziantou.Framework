---
title: Rewrites
description: Answer a query with an address, a CNAME, another record or a response code with $dnsrewrite, and turn the result into a DNS response.
---

A `$dnsrewrite` rule does not block: it tells the caller what to answer. The result has [Action](cref:Meziantou.Framework.DnsFilter.DnsFilterResult.Action) set to [Rewrite](cref:Meziantou.Framework.DnsFilter.DnsFilterAction.Rewrite), and [Rewrite](cref:Meziantou.Framework.DnsFilter.DnsFilterAction.Rewrite) describes the answer:

<!-- ref:../../../tests/Meziantou.Framework.DnsFilter.Tests/DnsFilterEngineTests.cs;region=DnsFilter_DnsRewrite;format=md-fenced-code-block;dedent=true -->
```csharp
var ruleSet = new DnsFilterRuleSet();
ruleSet.AddFromList("||example.com^$dnsrewrite=1.2.3.4", DnsFilterListFormat.AdBlock);

var engine = new DnsFilterEngine(ruleSet);
var result = engine.Evaluate("example.com");

// Not Block: the caller must synthesize an answer
Assert.Equal(DnsFilterAction.Rewrite, result.Action);
Assert.NotNull(result.Rewrite);
Assert.Equal(DnsFilterRewriteResponseCode.NoError, result.Rewrite.ResponseCode);
Assert.Equal(DnsFilterQueryType.A, result.Rewrite.RecordType);
Assert.Equal("1.2.3.4", result.Rewrite.Value);
```
<!-- endref -->

## Forms of the value

<!-- ref:../../../tests/Meziantou.Framework.DnsFilter.Tests/DnsFilterEngineTests.cs;region=DnsFilter_RewriteForms;format=md-fenced-code-block;dedent=true -->
```csharp
var ruleSet = new DnsFilterRuleSet();
ruleSet.AddFromList("""
    ||nas.example.com^$dnsrewrite=192.168.1.5
    ||nas6.example.com^$dnsrewrite=fd00::5
    ||www.example.org^$dnsrewrite=example.net
    ||blocked.example.com^$dnsrewrite=REFUSED
    ||mail.example.com^$dnsrewrite=NOERROR;MX;10 mx.example.com
    """, DnsFilterListFormat.AdBlock);
var engine = new DnsFilterEngine(ruleSet);

DnsFilterRewriteRule? Rewrite(string domain) => engine.Evaluate(domain).Rewrite;

// An address: an A or AAAA answer
Assert.Equal(DnsFilterQueryType.A, Rewrite("nas.example.com")?.RecordType);
Assert.Equal(DnsFilterQueryType.AAAA, Rewrite("nas6.example.com")?.RecordType);

// A domain: a CNAME answer
Assert.Equal(DnsFilterQueryType.CNAME, Rewrite("www.example.org")?.RecordType);
Assert.Equal("example.net", Rewrite("www.example.org")?.Value);

// A response code alone: no answer
Assert.Equal(DnsFilterRewriteResponseCode.Refused, Rewrite("blocked.example.com")?.ResponseCode);
Assert.Null(Rewrite("blocked.example.com")?.RecordType);

// The full form: response code;record type;value
Assert.Equal(DnsFilterQueryType.MX, Rewrite("mail.example.com")?.RecordType);
Assert.Equal("10 mx.example.com", Rewrite("mail.example.com")?.Value);
```
<!-- endref -->

| Value | [ResponseCode](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteRule.ResponseCode) | [RecordType](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteRule.RecordType) | `Value` |
| --- | --- | --- | --- |
| An IPv4 address, `$dnsrewrite=192.168.1.5` | [NoError](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteResponseCode.NoError) | [A](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.A) | The address |
| An IPv6 address, `$dnsrewrite=fd00::5` | [NoError](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteResponseCode.NoError) | [AAAA](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.AAAA) | The address |
| A domain, `$dnsrewrite=example.net` | [NoError](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteResponseCode.NoError) | [CNAME](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.CNAME) | The domain |
| A response code, `$dnsrewrite=REFUSED` | [Refused](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteResponseCode.Refused) | `null` | `null` |
| `code;type;value`, `$dnsrewrite=NOERROR;MX;10 mx.example.com` | The code | The type | The value, as text |

The response codes are `NOERROR`, `NXDOMAIN`, `REFUSED` and `SERVFAIL`. In the full form, the type and the value can be empty, for instance `NXDOMAIN;;`. The value of an [A](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.A), [AAAA](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.AAAA), [CNAME](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.CNAME), [PTR](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.PTR), [NS](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.NS) or [DNAME](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.DNAME) rewrite is checked when the list is parsed, and a rule with an invalid value is skipped; the value of the other types is kept as text. An IPv4 address must have its four numbers, without leading zeros: `1.2` is an error, not `1.0.0.2`.

A comma separates two modifiers, so write `\,` for a comma in the value: `$dnsrewrite=NOERROR;TXT;hello\, world` answers `hello, world`.

## Cancel a rewrite

An exception (`@@`) with `$dnsrewrite` cancels rewrites, for instance the ones of a list you do not control:

<!-- ref:../../../tests/Meziantou.Framework.DnsFilter.Tests/DnsFilterEngineTests.cs;region=DnsFilter_RewriteException;format=md-fenced-code-block;dedent=true -->
```csharp
var ruleSet = new DnsFilterRuleSet();
ruleSet.AddFromList("""
    ||nas.example.com^$dnsrewrite=192.168.1.5
    ||www.example.com^$dnsrewrite=192.168.1.6

    ! Cancels the rewrites with this value
    @@||nas.example.com^$dnsrewrite=192.168.1.5
    @@||www.example.com^$dnsrewrite=192.168.1.99

    ! Cancels all the rewrites
    ||example.org^
    ||example.org^$dnsrewrite=192.168.1.7
    @@||example.org^$dnsrewrite
    """, DnsFilterListFormat.AdBlock);
var engine = new DnsFilterEngine(ruleSet);

Assert.False(engine.Evaluate("nas.example.com").IsMatched);
Assert.Equal(DnsFilterAction.Rewrite, engine.Evaluate("www.example.com").Action);

// The exception does not allow the domain: the other rules apply
Assert.Equal(DnsFilterAction.Block, engine.Evaluate("example.org").Action);
```
<!-- endref -->

| Exception | Cancels |
| --- | --- |
| `@@||example.com^$dnsrewrite=192.168.1.5` | The rewrites with this answer, however it is written: `192.168.1.5` and `NOERROR;A;192.168.1.5` are the same |
| `@@||example.com^$dnsrewrite` | All the rewrites |

- The exception applies to the names its pattern matches, whatever the pattern of the rewrite, and its other modifiers limit it as usual: `@@||example.com^$dnsrewrite,dnstype=AAAA`.
- It never allows a domain: a rule that blocks `example.com` still applies. To allow the domain, use an exception without `$dnsrewrite`, which has priority over the rewrites and the blocks.
- To cancel an `$important` rewrite, the exception must be `$important` too.

## Answer the query

The engine only describes the answer: the caller builds the DNS response. For a [Rewrite](cref:Meziantou.Framework.DnsFilter.DnsFilterAction.Rewrite) result:

1. Set the response code from `Rewrite.ResponseCode`.
2. When [RecordType](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteRule.RecordType) is set and matches the question (or the question is [ANY](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.ANY)), add a record of that type with `Value` as its data: parse the address for [A](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.A) and [AAAA](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.AAAA), use the name for [CNAME](cref:Meziantou.Framework.DnsFilter.DnsFilterQueryType.CNAME), and parse the text for the other types.
3. When [RecordType](cref:Meziantou.Framework.DnsFilter.DnsFilterRewriteRule.RecordType) is set but differs from the question, answer with the response code and no record: the name exists, with no record of the queried type.

For a `Block` result, answer the way your clients expect. `Meziantou.DnsProxy` answers NXDOMAIN; answering `0.0.0.0` (or `::`) for A and AAAA queries is the other common choice. See [DnsProxy](../06-DnsProxy/01-Overview.md).

When several rewrite rules match a name, only the one with the highest priority applies: rewrites do not combine into one answer with several records.
