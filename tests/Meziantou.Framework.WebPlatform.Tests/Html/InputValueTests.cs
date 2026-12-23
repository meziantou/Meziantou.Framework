using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The dates and the numbers of the input elements (https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasdate, https://html.spec.whatwg.org/multipage/input.html#range-state-(type=range)).</summary>
public sealed class InputValueTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private string? Evaluate(string script)
    {
        var document = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine }).Navigate("https://example.com/", _ => "");
        return TestScriptEngines.Evaluate(_engine, document.DefaultView!, script);
    }

    [Theory]
    [InlineData("date", "2026-12-23", "2026-12-23T00:00:00.000Z")]
    [InlineData("date", "12345-01-01", "+012345-01-01T00:00:00.000Z")]
    [InlineData("date", "275760-09-13", "+275760-09-13T00:00:00.000Z")]
    [InlineData("date", "0001-01-01", "0001-01-01T00:00:00.000Z")]
    [InlineData("month", "12345-06", "+012345-06-01T00:00:00.000Z")]
    [InlineData("week", "12345-W02", "+012345-01-08T00:00:00.000Z")]
    [InlineData("time", "12:34:56.789", "1970-01-01T12:34:56.789Z")]
    public void ValueAsDate_HasTheRangeOfTheJavaScriptDates(string type, string value, string date)
    {
        Assert.Equal(date + " " + value, Evaluate($$"""
            (() => {
              const input = document.createElement('input');
              input.type = '{{type}}';
              input.value = '{{value}}';
              const date = input.valueAsDate;
              input.value = '';
              input.valueAsDate = date;
              return date.toISOString() + ' ' + input.value;
            })()
            """));
    }

    [Fact]
    public void ValueAsDate_InvalidDates()
    {
        // A date after the last one of the JavaScript dates is an invalid date; setting an invalid date, null, or a date before
        // the year 1 sets the empty string
        Assert.Equal("NaN,null,,,,TypeError", Evaluate("""
            (() => {
              const input = document.createElement('input');
              input.type = 'date';
              const set = date => { input.value = '2026-12-23'; input.valueAsDate = date; return input.value; };
              input.value = '275760-09-14';
              const results = [input.valueAsDate.getTime()];
              input.value = '';
              results.push(String(input.valueAsDate), set(new Date(NaN)), set(null), set(new Date(Date.UTC(-1, 0, 1))));
              try { set({}); } catch (e) { results.push(e.name); }
              return results.join();
            })()
            """));
    }

    [Fact]
    public void ValueAsDate_DateTime()
    {
        var input = (HtmlInputElement)_contexts.Create().Navigate(_ => "<input>").QuerySelector("input")!;
        input.Type = "date";
        input.ValueAsDate = new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal("9999-12-31", input.Value);
        Assert.Equal(new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc), input.ValueAsDate);
        input.ValueAsDate = null;
        Assert.Null(input.ValueAsDate);

        // DateTime does not have this year
        input.Value = "12345-01-01";
        Assert.Equal(327_403_382_400_000, input.ValueAsNumber);
        Assert.Throws<ArgumentOutOfRangeException>(() => input.ValueAsDate);
    }

    [Theory]
    [InlineData("step='1e-320'", "3", "3")]
    [InlineData("step='1e-320' min='1' max='4'", "3.25", "3.25")]
    [InlineData("step='5e-324'", "", "50")]
    [InlineData("step='1e-30'", "0.1", "0.1")]
    [InlineData("step='1e300' min='-1e308' max='1e308'", "1e308", "1e+308")]
    [InlineData("step='1e308' max='1.7e308'", "1.6e308", "1e+308")]
    [InlineData("step='1e308' max='-1'", "1.6e308", "1e+308")]
    [InlineData("min='-1.7e308' max='1.7e308'", "", "0")]
    [InlineData("min='-1.7e308' max='1.7e308' step='1e300'", "1.7e308", "1.7e+308")]
    [InlineData("step='0.1'", "0.34", "0.3")]
    [InlineData("step='3' max='10'", "10", "9")]
    [InlineData("step='10' value='5'", "0", "5")]
    public void Range_ValueIsAValidFloatingPointNumber(string attributes, string value, string expected)
    {
        var document = _contexts.Create().Navigate(_ => $"<input type=range {attributes}>");
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.Value = value;
        Assert.Equal(expected, input.Value);
    }
}
