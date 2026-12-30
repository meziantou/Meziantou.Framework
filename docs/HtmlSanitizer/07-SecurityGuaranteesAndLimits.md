---
title: Security guarantees and limits
description: What the sanitizer guarantees about its output, what it depends on, and what it does not protect you from.
---

The sanitizer removes what lets an HTML fragment run script in your page. It does not decide whether the content is appropriate, and its guarantees only hold for the default policy, or for a policy you changed with care, and for an output inserted where it is meant to be. Read this page before you show user content.

## What the sanitizer guarantees

With the default policy, the output:

- **contains no element that runs script or loads a page**: `script`, `iframe`, `object`, `embed`, `base`, `meta`, `link`, forms and SVG are removed or unwrapped;
- **contains no event handler** or other attribute that is not in the allowed sets;
- **gives no `window.opener` to the pages its links open**, even when your page has a `base` element with a `target`: the `opener` keyword is removed from the `rel` of the links, every link gets `noopener`, and a link that keeps a `target` also gets `noreferrer` (see [Links that open a page](03-DefaultPolicy.md#links-that-open-a-page));
- **contains no unsafe URL** in the attributes of [UriAttributes](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.UriAttributes) and [SrcsetAttributes](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.SrcsetAttributes): `javascript:`, `vbscript:`, `data:text/html` and the other schemes that are not allowed are emptied, even when an entity masks them;
- **stays in the element of your page that contains it**, such as a `div`, also in a list: an `li`, a `dd` or a `dt` without a list around it would end the list item of the page, so it is unwrapped (see [Elements that cannot be allowed](04-AllowedElements.md#elements-that-cannot-be-allowed)). [What the guarantees depend on](#what-the-guarantees-depend-on) lists the elements that must not contain the output;
- **is read back by a browser as the same elements.** The fragment is parsed with a parser that follows the HTML standard, and an element is unwrapped when keeping it would put it where a browser never puts it. Markup that a browser would read with another structure is how mutation XSS starts, so sanitizing the output again changes nothing:

<!-- ref:../../tests/Meziantou.Framework.HtmlSanitizer.Tests/HtmlSanitizerTests.cs;region=HtmlSanitizer_Idempotent;format=md-fenced-code-block;dedent=true -->
```csharp
var sanitizer = new HtmlSanitizer();

// object is not allowed: unwrapping it would put a link in a link, so the inner link is unwrapped too
var once = sanitizer.SanitizeHtmlFragment("<a href='https://a.example'>x<object><a href='https://b.example'>y</a></object></a>");
Assert.Equal("""<a href="https://a.example" rel="noopener">xy</a>""", once);

// The output is read back as the same elements, so sanitizing it again changes nothing
Assert.Equal(once, sanitizer.SanitizeHtmlFragment(once));
```
<!-- endref -->

Text and attribute values are encoded when the output is written, so text can never become markup and a value can never close its quotes. Deeply nested fragments do not overflow the stack, even without a limit on the depth.

## Size of the input

Four limits bound the time and the memory that a fragment costs. [SanitizeHtmlFragment](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.SanitizeHtmlFragment) throws an `ArgumentException` when:

- the fragment is longer than [MaxInputLength](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.MaxInputLength), 1,000,000 characters by default. The fragment is rejected before it is parsed.
- the parser creates more elements than [MaxElementCount](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.MaxElementCount), 100,000 by default. The length of a fragment does not bound its number of elements: a browser recreates the open formatting elements (`b`, `i`, `a`, ...) in each new paragraph, so a few kilobytes can create millions of elements. The parser stops as soon as it reaches the limit.
- the fragment nests more elements than [MaxDepth](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.MaxDepth), 512 by default. Elements that are not closed are nested in one another: without this limit, a short fragment can create a tree of thousands of levels, which is slow to process for the applications that read the output.
- the names and values of the attributes of the elements are longer than [MaxTotalAttributeLength](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.MaxTotalAttributeLength), 2,000,000 characters by default. The recreated formatting elements have the attributes of the original one, so a long `title` is copied in each paragraph that follows: without this limit, 400 KB can create an output of hundreds of megabytes.

The elements and the attributes that are removed from the output count too. When you allow the `select`, `option` and `selectedcontent` elements, the sanitizer does not copy the selected option into the `selectedcontent` elements as a browser does: the browser makes the copy when it parses the output. No limit applies to the output itself, but the limits bound its length: it holds the text, the attributes and the tags of the elements, and a character such as `&` or a non-breaking space is written as an entity of up to 6 characters. It can be much longer than the fragment: the tags of 100,000 recreated elements alone take a few megabytes.

<!-- ref:../../tests/Meziantou.Framework.HtmlSanitizer.Tests/HtmlSanitizerTests.cs;region=HtmlSanitizer_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
var sanitizer = new HtmlSanitizer
{
    MaxInputLength = 10_000,
    MaxElementCount = 1_000,
    MaxDepth = 100,
    MaxTotalAttributeLength = 10_000,
};

// A fragment longer than MaxInputLength is rejected before it is parsed
Assert.Throws<ArgumentException>(() => sanitizer.SanitizeHtmlFragment(new string('a', 10_001)));

// A short fragment can still create many elements: each paragraph recreates the open formatting elements
var amplified = "<p>" + string.Concat(Enumerable.Range(0, 50).Select(i => $"<b class={i}>")) + string.Concat(Enumerable.Repeat("<p>x", 50));
Assert.HasCountLessThan(sanitizer.MaxInputLength, amplified);
Assert.Throws<ArgumentException>(() => sanitizer.SanitizeHtmlFragment(amplified));

// The elements that are not closed are nested in one another
Assert.Throws<ArgumentException>(() => sanitizer.SanitizeHtmlFragment(string.Concat(Enumerable.Repeat("<div>", 101))));

// The recreated elements have the attributes of the original one: 100 copies of a title of 1,000 characters
var longAttribute = "<p><b title='" + new string('x', 1_000) + "'>" + string.Concat(Enumerable.Repeat("<p>x", 100));
Assert.HasCountLessThan(sanitizer.MaxInputLength, longAttribute);
Assert.Throws<ArgumentException>(() => sanitizer.SanitizeHtmlFragment(longAttribute));
```
<!-- endref -->

The limits do not give a maximum duration: with the default values, the slowest fragments take around a second. The time grows with the length of the fragment and with the depth, so lower the limits, [MaxInputLength](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.MaxInputLength) first, to the size of the content you expect, such as a comment. Return an error to the author when the exception is thrown. Set a limit to `int.MaxValue` to remove it, for instance for content that you trust.

## What the guarantees depend on

- **Your configuration.** Each element or attribute that you allow is kept as it is. An attribute in [ValidAttributes](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.ValidAttributes) but not in [UriAttributes](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.UriAttributes) is not validated, `style` keeps any CSS, and `data-` lets through the attributes that some frameworks run. See [Allowed elements](04-AllowedElements.md), [Allowed attributes and styles](05-AllowedAttributesAndStyles.md) and [URLs](06-Urls.md#validate-your-own-url-attributes).
- **Where you insert the output.** It is HTML for the content of an element of a page that starts with `<!DOCTYPE html>`. In a page in quirks mode, in an attribute value, in a `script` or `style` element, or in an `svg` or `math` element, the browser reads it with other rules. Do not insert it in a `p`, a heading, a `ruby` or directly in a `table` either, nor in an `a` element, whose content cannot have the links that the output can contain: a browser ends or moves these elements. The same goes for `button`, `form`, `nobr` and `select` when you allow them, or an `option`. See [Getting started](02-GettingStarted.md#insert-the-result-in-a-page).
- **What you do with it afterward.** Decoding the output, or concatenating it with other untrusted text, produces HTML that was never sanitized. Sanitize the final fragment.

## What the sanitizer does not protect you from

- **Client-side templates.** Text is kept as text. A framework that compiles the markup of the page as a template, such as AngularJS or Vue with in-DOM templates, evaluates the expressions that the text contains. Do not insert user content in a part of the page that such a framework compiles (see the example below).
- **Requests made by images.** An allowed `img` loads its URL as soon as the page is shown: a remote image tells its site who reads the page and when, and a relative URL such as `/account/logout` sends a request to your own site with the cookies of the reader. Do not change state on a `GET` request, and remove `img` from [ValidElements](cref:Meziantou.Framework.Sanitizers.HtmlSanitizer.ValidElements) when the content must not load anything.
- **Misleading links.** Links are kept as written, to any site, with the text the author chose. The only keywords the sanitizer adds are `noopener`, on every link, and `noreferrer`, on the links that keep a `target`: it never adds others, such as `rel="nofollow ugc"` on the links of user content. `file:`, `ftp:` and `tel:` URLs are allowed.
- **Classes of your stylesheets.** The value of `class` is not checked. See [Styles](05-AllowedAttributesAndStyles.md#styles).

For instance, a template expression in the text is kept as it is:

<!-- ref:../../tests/Meziantou.Framework.HtmlSanitizer.Tests/HtmlSanitizerTests.cs;region=HtmlSanitizer_TemplateExpressions;format=md-fenced-code-block;dedent=true -->
```csharp
var sanitizer = new HtmlSanitizer();

// Text is kept as text: a client-side framework that compiles this markup as a template would evaluate it
var result = sanitizer.SanitizeHtmlFragment("<p>{{constructor.constructor('alert(1)')()}}</p>");
Assert.Equal("<p>{{constructor.constructor('alert(1)')()}}</p>", result);
```
<!-- endref -->

## Defense in depth

Use a Content Security Policy that does not allow inline scripts in the pages that show user content. If a mistake in the configuration or in the way the output is used lets a script through, the browser still refuses to run it.
