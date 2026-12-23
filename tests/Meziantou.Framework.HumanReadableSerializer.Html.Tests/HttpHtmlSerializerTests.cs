using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadable.Tests;

public sealed class HttpHtmlSerializerTests
{
    private static void AssertSerialization(object value, HtmlFormatterOptions formatterOptions, string expected)
    {
        var options = new HumanReadableSerializerOptions()
               .AddHtmlFormatter(formatterOptions);

        var text = HumanReadableSerializer.Serialize(value, options);
        Assert.Equal(expected, text, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        using var httpResponseMessage = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""<p z='1' a=2 nonce=abc>test</p>""", encoding: null, "text/html"),
        };

        #region HtmlFormatter_Usage
        var options = new HumanReadableSerializerOptions()
            .AddHtmlFormatter(new HtmlFormatterOptions
            {
                OrderAttributes = true,
                RedactContentSecurityPolicyNonce = true,
            });

        var text = HumanReadableSerializer.Serialize(httpResponseMessage, options);
        #endregion

        Assert.Contains("""Value: <p a="2" nonce="[redacted]" z="1">test</p>""", text);
    }

    [Fact]
    public void Documentation_Normalize()
    {
        #region HtmlFormatter_Normalize
        using var content = new StringContent(
            """<p id='greeting' class=intro nonce=r4nd0m>Hello<br/>world &amp; all</p>""",
            encoding: null,
            "text/html");

        var options = new HumanReadableSerializerOptions()
            .AddHtmlFormatter(new HtmlFormatterOptions
            {
                OrderAttributes = true,
                RedactContentSecurityPolicyNonce = true,
            });

        Assert.Equal("""
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p class="intro" id="greeting" nonce="[redacted]">Hello<br>world &amp; all</p>
            """, HumanReadableSerializer.Serialize(content, options));
        #endregion
    }

    [Fact]
    public void Documentation_SimpleQuote()
    {
        #region HtmlFormatter_SimpleQuote
        using var content = new StringContent("""<!DOCTYPE html><html lang=en><body><a href="/docs">Docs</a></body></html>""", encoding: null, "text/html");

        var options = new HumanReadableSerializerOptions()
            .AddHtmlFormatter(new HtmlFormatterOptions { AttributeQuote = HtmlAttributeQuote.SimpleQuote });

        // A document keeps its doctype, html, head and body elements
        Assert.Equal("""
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <!DOCTYPE html><html lang='en'><head></head><body><a href='/docs'>Docs</a></body></html>
            """, HumanReadableSerializer.Serialize(content, options));
        #endregion
    }

    [Fact]
    public void StringValue()
    {
        using var httpContent = new StringContent("""dummy""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: dummy
            """);
    }

    [Fact]
    public void Order_Attributes_Element()
    {
        using var httpContent = new StringContent("""<p z='1' a=2 d="3">test</p>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p a="2" d="3" z="1">test</p>
            """);
    }

    [Fact]
    public void Order_NormalizeDoubleQuote_Attributes_Element()
    {
        using var httpContent = new StringContent("""<p z='"' a=2 d="3">test</p>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true, AttributeQuote = HtmlAttributeQuote.DoubleQuote }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p a="2" d="3" z="&quot;">test</p>
            """);
    }

    [Fact]
    public void Order_NormalizeSimpleQuote_Attributes_Element()
    {
        using var httpContent = new StringContent("""<p nonce="value" z='"' a=2 d="3">test</p>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true, AttributeQuote = HtmlAttributeQuote.SimpleQuote }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p a='2' d='3' nonce='value' z='"'>test</p>
            """);
    }

    [Fact]
    public void NormalizeSimpleQuote_EscapesSimpleQuote()
    {
        using var httpContent = new StringContent("""<p title="it's &amp; <b>">test</p>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { AttributeQuote = HtmlAttributeQuote.SimpleQuote }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p title='it&#39;s &amp; &lt;b&gt;'>test</p>
            """);
    }

    [Fact]
    public void Redact_Nonce()
    {
        using var httpContent = new StringContent("""<p z='"' nonce="value" a=2 d="3">test</p>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { RedactContentSecurityPolicyNonce = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <p z="&quot;" nonce="[redacted]" a="2" d="3">test</p>
            """);
    }

    [Fact]
    public void Document()
    {
        using var httpContent = new StringContent("""<!DOCTYPE html><html lang=en><head><title>Test</title></head><body><p z=1 a=2>line<br/>break</p></body></html>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <!DOCTYPE html><html lang="en"><head><title>Test</title></head><body><p a="2" z="1">line<br>break</p></body></html>
            """);
    }

    [Fact]
    public void Template()
    {
        using var httpContent = new StringContent("""<template><script nonce="value" z=1 a=2></script></template>""", encoding: null, "text/html");

        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true, RedactContentSecurityPolicyNonce = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <template><script a="2" nonce="[redacted]" z="1"></script></template>
            """);
    }

    [Fact]
    public void Documentation_TableFragment()
    {
        #region HtmlFormatter_TableFragment
        using var content = new StringContent("<tr id=r1 class=late><td>1</td><td>2</td></tr>", encoding: null, "text/html");

        var options = new HumanReadableSerializerOptions().AddHtmlFormatter();
        Assert.Equal("""
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <tr id="r1" class="late"><td>1</td><td>2</td></tr>
            """, HumanReadableSerializer.Serialize(content, options));
        #endregion
    }

    [Theory]
    [InlineData("<tr><td>1</td><td>2</td></tr>", "<tr><td>1</td><td>2</td></tr>")]
    [InlineData("<td>1</td>", "<td>1</td>")]
    [InlineData("<TH>1", "<th>1</th>")]
    [InlineData("<thead><tr><th>h</th></tr></thead>", "<thead><tr><th>h</th></tr></thead>")]
    [InlineData("<tbody><tr><td>a</tbody><tfoot><tr><td>b", "<tbody><tr><td>a</td></tr></tbody><tfoot><tr><td>b</td></tr></tfoot>")]
    [InlineData("<caption>x</caption>", "<caption>x</caption>")]
    [InlineData("<col span=2>", "<col span=\"2\">")]
    [InlineData("<colgroup><col></colgroup>", "<colgroup><col></colgroup>")]
    [InlineData("<tr hx-swap-oob=true id=r1><td>x</td></tr>", "<tr hx-swap-oob=\"true\" id=\"r1\"><td>x</td></tr>")]
    [InlineData("\t<!--c--><tr><td>a</td></tr>", "\t<!--c--><tr><td>a</td></tr>")]
    [InlineData("<table><tr><td>a</table>", "<table><tbody><tr><td>a</td></tr></tbody></table>")]
    // The first tag is not a part of a table
    [InlineData("<p>a</p><tr><td>b</td></tr>", "<p>a</p>b")]
    [InlineData("</p>a", "<p></p>a")]
    [InlineData("<trx>a</trx>", "<trx>a</trx>")]
    // The fragment contains a whole table
    [InlineData("</br><table><tr><td>a</table>", "<br><table><tbody><tr><td>a</td></tr></tbody></table>")]
    [InlineData("</p><table><tr><td>a</table>", "<p></p><table><tbody><tr><td>a</td></tr></tbody></table>")]
    [InlineData("<form><table><tr><td><form>a</table></form>", "<form><table><tbody><tr><td>a</td></tr></tbody></table></form>")]
    [InlineData("</br><!--<tr>-->a", "<br><!--<tr>-->a")]
    public void TableFragments(string value, string expected)
    {
        using var httpContent = new StringContent(value, encoding: null, "text/html");
        AssertSerialization(httpContent, new HtmlFormatterOptions(), $"""
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: {expected}
            """);
    }

    [Fact]
    public void TableFragments_AttributeOptions()
    {
        using var httpContent = new StringContent("<tr z=1 nonce=abc a=2><td>x", encoding: null, "text/html");
        AssertSerialization(httpContent, new HtmlFormatterOptions { OrderAttributes = true, RedactContentSecurityPolicyNonce = true }, """
            Headers:
              Content-Type: text/html; charset=utf-8
            Value: <tr a="2" nonce="[redacted]" z="1"><td>x</td></tr>
            """);
    }
}
