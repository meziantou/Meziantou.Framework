---
title: Limits
description: Limit what the parser reads and keeps, to parse the robots.txt files of sites you do not trust.
---

The site that is crawled controls the content of its `robots.txt` file, and can send a file that never ends. The parser therefore reads a limited number of characters, and keeps a limited number of errors. Set the limits with [RobotsParseOptions](cref:Meziantou.Framework.RobotsTxt.RobotsParseOptions):

<!-- ref:../../tests/Meziantou.Framework.RobotsTxt.Tests/RobotsFileTests.cs;region=RobotsParseOptions_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
    User-agent: *
    Disallow: /admin/
    Disallow: /private/
    """));

var options = new RobotsParseOptions
{
    MaxContentLength = 40,
    MaxParseErrors = 10,
};
var robots = await RobotsFile.ParseAsync(stream, encoding: null, options);

// The third line crosses the limit, so it is ignored
Assert.True(robots.IsTruncated);
Assert.False(robots.IsAllowed("MyCrawler", "/admin/users"));
Assert.True(robots.IsAllowed("MyCrawler", "/private/data"));
```
<!-- endref -->

| Option | Default | Effect |
| --- | --- | --- |
| [MaxContentLength](cref:Meziantou.Framework.RobotsTxt.RobotsParseOptions.MaxContentLength) | 512,000 | The number of characters to parse. The rest of the content is ignored. |
| [MaxParseErrors](cref:Meziantou.Framework.RobotsTxt.RobotsParseOptions.MaxParseErrors) | 1,000 | The number of errors that [ParseErrors](cref:Meziantou.Framework.RobotsTxt.RobotsFile.ParseErrors) holds. The next errors are not reported, but the rest of the file is parsed. |

- The limits apply to [Parse](cref:Meziantou.Framework.RobotsTxt.RobotsFile.Parse) and to [ParseAsync](cref:Meziantou.Framework.RobotsTxt.RobotsFile.ParseAsync), which stops reading the stream or the reader when it reaches the limit.
- A line that crosses the limit is ignored as a whole, because its start can have another meaning: `Disallow: /` instead of `Disallow: /private`.
- [IsTruncated](cref:Meziantou.Framework.RobotsTxt.RobotsFile.IsTruncated) tells whether the content is longer than the limit. The rules after the limit are unknown, so [IsAllowed](cref:Meziantou.Framework.RobotsTxt.RobotsFile.IsAllowed) can allow a path that the whole file disallows.
- [RFC 9309](https://www.rfc-editor.org/rfc/rfc9309.html#section-2.5) requires a crawler to parse at least 500 KiB. The default value satisfies it: a character is at least one byte in UTF-8.
- To parse a whole file that you trust, set the options to `int.MaxValue`.

## Long paths

The time to check a path grows with the size of the rules multiplied by the length of the path. The links to the paths also come from the site, so reject the URLs that are longer than what your crawler needs before calling [IsAllowed](cref:Meziantou.Framework.RobotsTxt.RobotsFile.IsAllowed).
