using System.Globalization;
using Meziantou.Framework.JavaScriptEngine.Intl;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Intl;

public sealed class IntlTests
{
    private static string Evaluate(string code, JsEngineOptions? options = null)
    {
        using var engine = new JsEngine(options);
        var realm = engine.CreateRealm();
        var result = realm.Execute(code);
        using var scope = engine.Enter();
        return JsOperations.ToString(result);
    }

    // The Intl object is created when it is first needed: by the global, or by a locale-sensitive method
    [Theory]
    [InlineData("(1234.5).toLocaleString('en') + '|' + typeof Intl.NumberFormat", "1,234.5|function")]
    [InlineData("'a'.localeCompare('b') + '|' + new Date(0).toLocaleDateString('en', { timeZone: 'UTC' })", "-1|1/1/1970")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(globalThis, 'Intl'); [typeof d.value, d.writable, d.enumerable, d.configurable, Object.prototype.toString.call(Intl)].join()", "object,true,false,true,[object Intl]")]
    [InlineData("var names = Object.getOwnPropertyNames(globalThis); names.indexOf('Intl') > names.indexOf('Temporal') && Intl.Collator.name === 'Collator'", "true")]
    public void LazyIntl(string code, string expected)
    {
        Assert.Equal(expected, Evaluate(code));
    }

    [Theory]
    [InlineData("EN-us", "en-US")]
    [InlineData("cmn-hans-cn-u-ca-t-ca-x-t-u", "zh-Hans-CN-t-ca-u-ca-x-t-u")]
    [InlineData("sh", "sr-Latn")]
    [InlineData("hy-SU", "hy-AM")]
    [InlineData("und-Armn-SU", "und-Armn-AM")]
    [InlineData("ja-latn-hepburn-heploc", "ja-Latn-alalc97")]
    [InlineData("art-lojban", "jbo")]
    [InlineData("sl-rozaj-biske-1994", "sl-1994-biske-rozaj")]
    [InlineData("und-u-ca-islamicc-kn-yes-tz-eire", "und-u-ca-islamic-civil-kn-tz-iedub")]
    [InlineData("und-u-rg-cn71", "und-u-rg-twzzzz")]
    [InlineData("DE-T-M0-DIN-K0-QWERTZ", "de-t-k0-qwertz-m0-din")]
    [InlineData("en-t-iw", "en-t-he")]
    [InlineData("en-t-m0-xxx-a2-yyy-m0-aaa", "en-t-a2-yyy-m0-aaa-m0-xxx")]
    [InlineData("en-x-u-foo-a-bar", "en-x-u-foo-a-bar")]
    [InlineData("en-b-ccc-a-bbb", "en-a-bbb-b-ccc")]
    public void GetCanonicalLocales(string tag, string expected)
    {
        Assert.Equal(expected, Evaluate($"Intl.getCanonicalLocales('{tag}')[0]"));
    }

    [Fact]
    public void GetCanonicalLocales_DuplicateTransformedFields()
    {
        // More fields than the insertion sort of List.Sort handles: the fields with the same key are sorted by value
        const string Tag = "en-t-a2-MY1mo-phh23lkf-j2-MYt-a2-MY1mo-phh23lkf-j2-MY1mkf-j2-MY1monco-hph23lkf-troaa-eto-phh23lkf-j2-MY1mkf-j2-MY1monco-hph23lkf-troaa-etr-a2-MY1monco-phonco-hph23lkf-troaa-etr-a2-MY1monco-1mkf-j2-MY1monco-hph23lkf-troaa-etr-a2-MY1monco-phonco-hph23lkf-troaa-etr-a2-MY1monco-phh24lkr-a2-MY1monco-phonco-hph23lkf-troaa-etr-a2-MY1monco-1mkf-j2-MY1monco-hph23lkf-troaa-etr-a2-MY1monco-phonco-hph23lkf-troaa-etr-a2-MY1monco-phh24lkf-j2-MY1mooa";
        const string Expected = "en-t-a2-my1mo-phh23lkf-a2-my1mo-phh23lkf-a2-my1monco-1mkf-a2-my1monco-1mkf-a2-my1monco-phh24lkf-a2-my1monco-phh24lkr-a2-my1monco-phonco-hph23lkf-troaa-etr-a2-my1monco-phonco-hph23lkf-troaa-etr-a2-my1monco-phonco-hph23lkf-troaa-etr-a2-my1monco-phonco-hph23lkf-troaa-etr-j2-my1mkf-j2-my1mkf-j2-my1monco-hph23lkf-troaa-eto-phh23lkf-j2-my1monco-hph23lkf-troaa-etr-j2-my1monco-hph23lkf-troaa-etr-j2-my1monco-hph23lkf-troaa-etr-j2-my1mooa-j2-myt";
        Assert.Equal(Expected, Evaluate($"Intl.getCanonicalLocales('{Tag}')[0]"));
        Assert.Equal(Expected, Evaluate($"new Intl.Locale('{Expected}').toString()"));
    }

    [Theory]
    [InlineData("en-t")]
    [InlineData("en-u-c0")]
    [InlineData("i-default")]
    [InlineData("en-fonipa-fonipa")]
    [InlineData("en-a-x-a")]
    [InlineData("root")]
    [InlineData("en_US")]
    public void GetCanonicalLocales_Invalid(string tag)
    {
        Assert.Equal("RangeError", Evaluate($"try {{ Intl.getCanonicalLocales('{tag}'); 'none' }} catch (e) {{ e.name }}"));
    }

    [Fact]
    public void Locale()
    {
        Assert.Equal("ja-Jpan-JP-hepburn-u-ca-japanese-co-search-hc-h24-kf-false-kn-nu-jpanfin", Evaluate("""
            new Intl.Locale("de-latn-de-fonipa-1996-u-ca-gregory-co-phonebk-hc-h23-kf-true-kn-false-nu-latn", {
                language: "ja", script: "jpan", region: "jp", variants: "Hepburn", calendar: "japanese", collation: "search",
                hourCycle: "h24", caseFirst: "false", numeric: "true", numberingSystem: "jpanfin",
            }).toString()
            """));
        Assert.Equal("en-Latn-US|zh-TW|h12|rtl|7|6,7", Evaluate("""
            [
                new Intl.Locale("en").maximize().toString(),
                new Intl.Locale("zh-Hant-TW").minimize().toString(),
                new Intl.Locale("en-US").getHourCycles().join(),
                new Intl.Locale("ar").getTextInfo().direction,
                new Intl.Locale("en-US").getWeekInfo().firstDay,
                new Intl.Locale("en-US").getWeekInfo().weekend.join(),
            ].join("|")
            """));
    }

    [Theory]
    [InlineData(0.1, "0.1000000000000000055511151231257827021181583404541015625")]
    [InlineData(1234.5, "1234.5")]
    [InlineData(-0.0, "-0")]
    [InlineData(1e21, "1000000000000000000000")]
    public void IntlDecimal_FromDouble(double value, string exact)
    {
        var x = IntlDecimal.FromDouble(value);
        Assert.Equal(value, x.ToDouble());
        Assert.Equal(exact, (x.IsNegative ? "-" : "") + FormatExact(x));
    }

    // ToIntlMathematicalValue converts a Number with Number::toString: the shortest decimal that round-trips
    [Theory]
    [InlineData(0.1, "1e-1")]
    [InlineData(1.005, "1005e-3")]
    [InlineData(-1.5, "-15e-1")]
    [InlineData(-0.0, "-0e0")]
    [InlineData(123.0, "123e0")]
    [InlineData(1e21, "1e21")]
    [InlineData(18446744073709551616.0, "18446744073709552e3")]
    [InlineData(1.7976931348623157e308, "17976931348623157e292")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(2.9802322387695312e-8, "29802322387695312e-24")]
    public void IntlDecimal_FromNumber(double value, string expected)
    {
        var x = IntlDecimal.FromNumber(value);
        Assert.Equal(expected, x.ToString());
        Assert.Equal(value, x.ToDouble());
        Assert.Equal(0, x.CompareValue(IntlDecimal.Parse(NumberFormatting.ToString(value))));
    }

    private static string FormatExact(IntlDecimal x)
    {
        var digits = x.Coefficient.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (x.Exponent >= 0)
            return digits + new string('0', x.Exponent);

        digits = digits.PadLeft(-x.Exponent + 1, '0');
        return digits[..^(-x.Exponent)] + "." + digits[^(-x.Exponent)..];
    }

    [Theory]
    [InlineData("1.5", 0, 3, "halfExpand", "1.5")]
    [InlineData("1.0005", 0, 3, "halfExpand", "1.001")]
    [InlineData("1.0005", 0, 3, "halfEven", "1")]
    [InlineData("1.0015", 0, 3, "halfEven", "1.002")]
    [InlineData("-1.0005", 0, 3, "halfCeil", "1")]
    [InlineData("-1.0005", 0, 3, "floor", "1.001")]
    [InlineData("123456789012345678901234567890.5", 2, 2, "trunc", "123456789012345678901234567890.50")]
    public void FormatNumericToString(string value, int minimumFractionDigits, int maximumFractionDigits, string roundingMode, string expected)
    {
        var digits = new DigitOptions
        {
            MinimumFractionDigits = minimumFractionDigits,
            MaximumFractionDigits = maximumFractionDigits,
            RoundingMode = roundingMode,
        };

        var result = digits.FormatNumericToString(IntlDecimal.Parse(value));
        Assert.Equal(expected, result.FormattedString);
    }

    [Fact]
    public void PluralRules()
    {
        Assert.Equal("one|other|few|many|many|zero,one,two,few,many,other|other", Evaluate("""
            [
                new Intl.PluralRules("en").select(1),
                new Intl.PluralRules("en", { minimumFractionDigits: 1 }).select(1),
                new Intl.PluralRules("en", { type: "ordinal" }).select(23),
                new Intl.PluralRules("fr").select(1e6),
                new Intl.PluralRules("fr", { notation: "compact" }).select(1.5e6),
                new Intl.PluralRules("ar").resolvedOptions().pluralCategories.join(),
                new Intl.PluralRules("en").selectRange(1, 5),
            ].join("|")
            """));
    }

    // select and selectRange use ToIntlMathematicalValue: a Number is rounded from its shortest decimal, and a BigInt is accepted
    [Fact]
    public void PluralRules_IntlMathematicalValue()
    {
        Assert.Equal("other|one|one|other", Evaluate("""
            [
                new Intl.PluralRules("en", { maximumFractionDigits: 2 }).select(1.005),
                new Intl.PluralRules("en", { maximumFractionDigits: 2 }).select(1.004),
                new Intl.PluralRules("en").select(1n),
                new Intl.PluralRules("en").selectRange(1n, 2n),
            ].join("|")
            """));
    }

    [Theory]
    [InlineData("en-US", "{}", "1234567.891", "1,234,567.891")]
    [InlineData("de-DE", "{}", "1234567.891", "1.234.567,891")]
    [InlineData("fr-FR", "{}", "1234567.891", "1\u202F234\u202F567,891")]
    [InlineData("en-IN", "{}", "123456789", "12,34,56,789")]
    [InlineData("ar-EG", "{}", "1234.5", "\u0661\u066C\u0662\u0663\u0664\u066B\u0665")]
    [InlineData("en-US", "{ style: 'currency', currency: 'EUR' }", "-1234.5", "-\u20AC1,234.50")]
    [InlineData("en-US", "{ style: 'currency', currency: 'USD', currencySign: 'accounting' }", "-1234.5", "($1,234.50)")]
    [InlineData("en-US", "{ style: 'currency', currency: 'JPY', currencyDisplay: 'code' }", "1234.5", "JPY\u00A01,235")]
    [InlineData("en-US", "{ style: 'currency', currency: 'USD', currencyDisplay: 'name' }", "1", "1.00 US dollars")]
    [InlineData("de-DE", "{ style: 'currency', currency: 'EUR' }", "1234.5", "1.234,50\u00A0\u20AC")]
    [InlineData("en-US", "{ style: 'percent' }", "0.256", "26%")]
    [InlineData("en-US", "{ style: 'unit', unit: 'kilometer-per-hour', unitDisplay: 'long' }", "50", "50 kilometers per hour")]
    [InlineData("en-US", "{ notation: 'compact' }", "1234567", "1.2M")]
    [InlineData("en-US", "{ notation: 'compact', compactDisplay: 'long' }", "1234567", "1.2 million")]
    [InlineData("en-US", "{ notation: 'scientific' }", "123456", "1.235E5")]
    [InlineData("en-US", "{ notation: 'engineering' }", "0.000123", "123E-6")]
    [InlineData("en-US", "{ signDisplay: 'exceptZero' }", "-0", "0")]
    [InlineData("en-US", "{ maximumFractionDigits: 20 }", "0.1", "0.1")]
    [InlineData("en-US", "{ maximumSignificantDigits: 2, roundingMode: 'floor' }", "-123", "-130")]
    [InlineData("en-US", "{ minimumFractionDigits: 2, maximumFractionDigits: 2, roundingIncrement: 5 }", "1.234", "1.25")]
    [InlineData("en-US", "{}", "'1e1000'", "\u221E")]
    [InlineData("en-US", "{}", "'123456789012345678901234567890'", "123,456,789,012,345,678,901,234,567,890")]
    [InlineData("en-US", "{}", "12345678901234567890n", "12,345,678,901,234,567,890")]
    [InlineData("es-MX", "{ style: 'currency', currency: 'EUR', notation: 'compact' }", "1234.5", "EUR\u00A01.2\u00A0k")]
    [InlineData("en-US", "{ numberingSystem: 'arab' }", "-1234.5", "\u061C-\u0661\u066C\u0662\u0663\u0664\u066B\u0665")]
    [InlineData("de-DE", "{ style: 'unit', unit: 'percent' }", "5", "5\u00A0%")]
    [InlineData("fr-FR", "{ notation: 'compact', compactDisplay: 'long' }", "1000", "mille")]
    [InlineData("fr-FR", "{ notation: 'compact', compactDisplay: 'long' }", "1234567", "1,2 million")]
    [InlineData("ja-JP", "{ notation: 'compact' }", "1e21", "100,000\u4EAC")]
    [InlineData("en-IN", "{ style: 'currency', currency: 'USD', currencySign: 'accounting' }", "98765432", "$98,765,432.00")]
    [InlineData("en-US", "{ style: 'currency', currency: 'USD', currencyDisplay: 'code' }", "NaN", "USDNaN")]
    public void NumberFormat(string locale, string options, string value, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.NumberFormat('{locale}', {options}).format({value})"));
    }

    // The numbers of more than 2^14 bits are converted to decimal in several parts
    [Fact]
    public void NumberFormat_LargeBigInt()
    {
        foreach (var bits in new[] { 16_384, 16_385, 100_000 })
        {
            var expected = (System.Numerics.BigInteger.One << bits).ToString(CultureInfo.InvariantCulture);
            Assert.Equal(expected, Evaluate($"new Intl.NumberFormat('en', {{ useGrouping: false }}).format(1n << {bits}n)"));
            Assert.Equal("-" + expected + ".00", Evaluate($"new Intl.NumberFormat('en', {{ useGrouping: false, minimumFractionDigits: 2 }}).format(-(1n << {bits}n))"));
            Assert.Equal(expected, Evaluate($"(1n << {bits}n).toLocaleString('en').replaceAll(',', '')"));
        }
    }

    // ToIntlMathematicalValue converts a Number with Number::toString, so 1.005 (1.00499999999999989... in binary) rounds
    // up as in browsers; toFixed keeps the exact binary value of ECMA-262
    [Fact]
    public void NumberFormat_NumberUsesShortestDecimal()
    {
        Assert.Equal("1.01|0.02|0.1|18,446,744,073,709,552,000|1.01|integer:1,decimal:.,fraction:01|1.01\u20132.68|0|1.00", Evaluate("""
            const nf = new Intl.NumberFormat("en", { maximumFractionDigits: 2 });
            let mismatches = 0;
            for (let k = 0; k < 100000; k++) {
                const x = k / 1000;
                if (nf.format(x) !== nf.format(String(x)))
                    mismatches++;
            }

            [
                (1.005).toLocaleString("en", { maximumFractionDigits: 2 }),
                nf.format(0.015),
                new Intl.NumberFormat("en", { maximumSignificantDigits: 21 }).format(0.1),
                (2 ** 64).toLocaleString("en"),
                nf.format(new Number(1.005)),
                nf.formatToParts(1.005).map(p => p.type + ":" + p.value).join(),
                nf.formatRange(1.005, 2.675),
                mismatches,
                (1.005).toFixed(2),
            ].join("|")
            """));
    }

    [Fact]
    public void NumberFormat_FormatToParts()
    {
        Assert.Equal("integer:\u0665\u0660|percentSign:\u066A|literal:\u061C", Evaluate("new Intl.NumberFormat('ar-EG', { style: 'percent' }).formatToParts(0.5).map(p => p.type + ':' + p.value).join('|')"));
        Assert.Equal("literal:\u200F|approximatelySign:~|literal:\u200E|plusSign:+|integer:1|decimal:.|fraction:00|literal:\u00A0\u200F|currency:CHF", Evaluate("new Intl.NumberFormat('he-IL', { style: 'currency', currency: 'CHF', currencySign: 'accounting', signDisplay: 'always' }).formatRangeToParts(1, 1.0001).map(p => p.type + ':' + p.value).join('|')"));
    }

    [Fact]
    public void NumberFormat_Range()
    {
        Assert.Equal("$3 \u2013 $5|~$3|+$2.90\u20133.10|3\u20135", Evaluate("""
            [
                new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", maximumFractionDigits: 0 }).formatRange(3, 5),
                new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", maximumFractionDigits: 0 }).formatRange(2.9, 3.1),
                new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", signDisplay: "always" }).formatRange(2.9, 3.1),
                new Intl.NumberFormat("en-US").formatRange(3, 5),
            ].join("|")
            """));
    }

    [Fact]
    public void ToLocaleString()
    {
        Assert.Equal("1,234.5|1.234,5|1,234|1,234.5,x", Evaluate("""
            [
                (1234.5).toLocaleString(),
                (1234.5).toLocaleString("de"),
                (1234n).toLocaleString(),
                [1234.5, "x", null].toLocaleString().slice(0, -1),
            ].join("|")
            """));
    }

    [Theory]
    [InlineData("en", "{}", -1, "day", "1 day ago")]
    [InlineData("en", "{ numeric: 'auto' }", -1, "day", "yesterday")]
    [InlineData("en", "{ numeric: 'auto' }", -0, "days", "today")]
    [InlineData("en", "{ numeric: 'auto', style: 'short' }", 1, "quarter", "next qtr.")]
    [InlineData("es", "{ numeric: 'auto' }", -2, "day", "anteayer")]
    [InlineData("en", "{}", 1234.5, "seconds", "in 1,234.5 seconds")]
    [InlineData("pl", "{}", 5, "year", "za 5 lat")]
    [InlineData("en-u-nu-arab", "{ style: 'narrow' }", 2, "hour", "in \u0662h")]
    [InlineData("en", "{}", 1.0005, "day", "in 1 day")] // PartitionRelativeTimePattern formats the exact value (1.000499999...)
    public void RelativeTimeFormat(string locale, string options, double value, string unit, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.RelativeTimeFormat('{locale}', {options}).format({value.ToString(System.Globalization.CultureInfo.InvariantCulture)}, '{unit}')"));
    }

    [Fact]
    public void RelativeTimeFormat_FormatToParts()
    {
        Assert.Equal("integer:1:day|group:,:day|integer:234:day|literal: days ago:", Evaluate("new Intl.RelativeTimeFormat('en').formatToParts(-1234, 'day').map(p => p.type + ':' + p.value + ':' + (p.unit ?? '')).join('|')"));
    }

    [Theory]
    [InlineData("en", "{}", "['a', 'b', 'c']", "a, b, and c")]
    [InlineData("en", "{ type: 'disjunction' }", "['a', 'b']", "a or b")]
    [InlineData("en", "{ type: 'unit', style: 'narrow' }", "['1h', '2m', '3s']", "1h 2m 3s")]
    [InlineData("es", "{}", "['agua', 'hielo', 'hilo']", "agua, hielo e hilo")]
    [InlineData("es", "{ type: 'disjunction' }", "['siete', '8']", "siete u 8")]
    [InlineData("es", "{ type: 'disjunction' }", "['siete', '110']", "siete o 110")]
    [InlineData("he", "{}", "['\u05D0', 'b']", "\u05D0 \u05D5-b")]
    [InlineData("he", "{}", "['\u05D0', '\u05D1']", "\u05D0 \u05D5\u05D1")]
    [InlineData("en", "{}", "[]", "")]
    public void ListFormat(string locale, string options, string list, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.ListFormat('{locale}', {options}).format({list})"));
    }

    [Fact]
    public void ListFormat_FormatToParts()
    {
        Assert.Equal("element:a|literal:, |element:b|literal:, and |element:c|TypeError", Evaluate("""
            [
                ...new Intl.ListFormat('en').formatToParts(['a', 'b', 'c']).map(p => p.type + ':' + p.value),
                (() => { try { new Intl.ListFormat().format(['a', 1]); } catch (e) { return e.name; } })(),
            ].join('|')
            """));
    }

    [Theory]
    [InlineData("en", "{ type: 'language' }", "en-GB", "British English")]
    [InlineData("en", "{ type: 'language', style: 'short' }", "en-GB", "UK English")]
    [InlineData("en", "{ type: 'language', languageDisplay: 'standard' }", "en-GB", "English (United Kingdom)")]
    [InlineData("en", "{ type: 'language' }", "zh-Hant-TW", "Chinese (Traditional, Taiwan)")]
    [InlineData("en", "{ type: 'language' }", "en-MM", "English (Myanmar [Burma])")]
    [InlineData("en", "{ type: 'language' }", "sh", "Serbian (Latin)")]
    [InlineData("en", "{ type: 'language' }", "xyz-US", "xyz (United States)")]
    [InlineData("en", "{ type: 'language', fallback: 'none' }", "xyz-US", "undefined")]
    [InlineData("zh", "{ type: 'language' }", "en-Latn-US", "\u82F1\u8BED\uFF08\u62C9\u4E01\u6587\uFF0C\u7F8E\u56FD\uFF09")]
    [InlineData("en", "{ type: 'region' }", "419", "Latin America")]
    [InlineData("en", "{ type: 'region', style: 'short' }", "hk", "Hong Kong")]
    [InlineData("en", "{ type: 'region' }", "SU", "Russia")]
    [InlineData("en", "{ type: 'region' }", "XY", "XY")]
    [InlineData("en", "{ type: 'script' }", "latn", "Latin")]
    [InlineData("fr", "{ type: 'currency' }", "usd", "dollar des \u00C9tats-Unis")]
    [InlineData("en", "{ type: 'calendar' }", "gregory", "Gregorian Calendar")]
    [InlineData("en", "{ type: 'calendar' }", "islamicc", "Hijri Calendar (tabular, civil epoch)")]
    [InlineData("en", "{ type: 'calendar', fallback: 'none' }", "abcde", "undefined")]
    [InlineData("en", "{ type: 'dateTimeField', style: 'short' }", "weekOfYear", "wk.")]
    public void DisplayNames(string locale, string options, string code, string expected)
    {
        Assert.Equal(expected, Evaluate($"String(new Intl.DisplayNames('{locale}', {options}).of('{code}'))"));
    }

    [Theory]
    [InlineData("language", "en-u-ca-gregory")]
    [InlineData("language", "root")]
    [InlineData("language", "en_GB")]
    [InlineData("region", "ABC")]
    [InlineData("script", "Lat")]
    [InlineData("calendar", "abc_def")]
    [InlineData("currency", "US")]
    [InlineData("dateTimeField", "weekOfMonth")]
    public void DisplayNames_InvalidCode(string type, string code)
    {
        Assert.Equal("RangeError", Evaluate($"try {{ new Intl.DisplayNames('en', {{ type: '{type}' }}).of('{code}'); 'none' }} catch (e) {{ e.name }}"));
    }

    [Theory]
    [InlineData("grapheme", "e\u0301\U0001F1EB\U0001F1F7a", "e\u0301|\U0001F1EB\U0001F1F7|a")]
    [InlineData("word", "Hello, world! 3.14", "Hello*|,| |world*|!| |3.14*")]
    [InlineData("word", "日本", "日本*")]
    [InlineData("word", "台北抹黑", "台北*|抹黑*")]
    [InlineData("word", "中华人民共和国", "中华*|人民*|共和国*")]
    [InlineData("word", "私は日本語を勉強しています。", "私*|は*|日本語*|を*|勉強*|し*|てい*|ます*|。")]
    [InlineData("word", "東京タワーに行きました", "東京タワー*|に*|行き*|ま*|した*")]
    [InlineData("word", "ｶﾞｷﾞｸﾞ東京", "ｶﾞｷﾞｸﾞ*|東京*")]
    [InlineData("word", "⼀⼁", "⼀*|⼁*")]
    [InlineData("word", "\U00020000\U00020001漢字", "\U00020000*|\U00020001*|漢字*")]
    [InlineData("word", "วัดไทร", "วัด*|ไทร*")]
    [InlineData("word", "ภาษาไทยabc", "ภาษา*|ไทยabc*")]
    [InlineData("word", "ภาษาไทย ๆ ฯลฯ", "ภาษา*|ไทย*| |ๆ*| |ฯลฯ*")]
    [InlineData("word", "ພາສາລາວ", "ພາສາ*|ລາວ*")]
    [InlineData("word", "ខ្ញុំស្រលាញ់ភាសាខ្មែរ", "ខ្ញុំ*|ស្រលាញ់*|ភាសាខ្មែរ*")]
    [InlineData("word", "မြန်မာနိုင်ငံသည်", "မြန်မာနိုင်ငံ*|သည်*")]
    [InlineData("word", "한글abc", "한글*|abc*")]
    [InlineData("word", "한̀글", "한̀|글*")]
    [InlineData("word", "漢̀字", "漢̀*|字*")]
    [InlineData("word", "日々", "日々*")]
    [InlineData("word", "々", "々")]
    [InlineData("word", "ー東京", "ー*|東京*")]
    [InlineData("word", "゛ー東京", "゛ー東京*")]
    [InlineData("word", "Hello 世界", "Hello*| |世界*")]
    [InlineData("sentence", "It costs $3.50. Really? Yes!", "It costs $3.50. |Really? |Yes!")]
    public void Segmenter(string granularity, string text, string expected)
    {
        Assert.Equal(expected, Evaluate($"Array.from(new Intl.Segmenter('en', {{ granularity: '{granularity}' }}).segment('{text}'), s => s.segment + (s.isWordLike ? '*' : '')).join('|')"));
    }

    // The lists of more than 4,096 subtags are sorted by parts
    [Fact]
    public void LongLocales()
    {
        Assert.Equal("true,true,true,RangeError,RangeError,RangeError", Evaluate("""
            const subtags = Array.from({ length: 10000 }, (_, i) => 'a' + (10000 + i * 7919 % 10000)), sorted = subtags.toSorted().join('-'), text = subtags.join('-').toUpperCase();
            const name = f => { try { f(); return 'none'; } catch (e) { return e.name; } };
            [
              Intl.getCanonicalLocales('en-' + text)[0] === 'en-' + sorted,
              Intl.getCanonicalLocales('en-u-' + text + '-A12345')[0] === 'en-u-' + sorted,
              new Intl.Locale('en', { variants: text }).toString() === 'en-' + sorted,
              name(() => Intl.getCanonicalLocales('en-' + text + '-A12345')),
              name(() => new Intl.Locale('en', { variants: text + '-A12345' })),
              name(() => new Intl.Locale('en', { variants: 'abcde--abcdf' })),
            ].join();
            """));
    }

    [Fact]
    public void Segmenter_Containing()
    {
        Assert.Equal("world|6|true||[object Segmenter String Iterator]", Evaluate("""
            const segments = new Intl.Segmenter('en', { granularity: 'word' }).segment('Hello world');
            const segment = segments.containing(8);
            [segment.segment, segment.index, segment.isWordLike, segments.containing(11), Object.prototype.toString.call(segments[Symbol.iterator]())].join('|')
            """));
    }

    [Fact]
    public void Segmenter_Containing_DictionaryWord()
    {
        // The Thai of "ภาษาไทยง่ายนิดเดียว" is divided by the word list: "ภาษา|ไทย|ง่าย|นิด|เดียว"
        Assert.Equal("\u0E44\u0E17\u0E22|4|true|\u0E07\u0E48\u0E32\u0E22|7", Evaluate("""
            const segments = new Intl.Segmenter('th', { granularity: 'word' }).segment('\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22\u0E07\u0E48\u0E32\u0E22\u0E19\u0E34\u0E14\u0E40\u0E14\u0E35\u0E22\u0E27');
            const segment = segments.containing(5);
            const next = segments.containing(10);
            [segment.segment, segment.index, segment.isWordLike, next.segment, next.index].join('|')
            """));
    }

    [Theory]
    [InlineData("grapheme", @"e\u0301\uD83C\uDDEB\uD83C\uDDF7a", "[2,4,1]")]
    [InlineData("grapheme", @"\uD800a\uDC00", "[1,1,1]")]
    [InlineData("word", @"Hi \uD83D\uDE00!", "[2,1,2,1]")]
    [InlineData("word", @"\u0E27\u0E31\u0E14\u0E44\u0E17\u0E23", "[3,3]")]
    [InlineData("sentence", @"Hi! \uD83D\uDE00 Bye.", "[4,7]")]
    public void Segmenter_RecordsAndContainingUseUtf16Indices(string granularity, string escapedInput, string expectedLengths)
    {
        Assert.Equal("true", Evaluate($$"""
            const input = "{{escapedInput}}";
            const segments = new Intl.Segmenter("en", { granularity: "{{granularity}}" }).segment(input);
            const records = [...segments];
            const lengths = {{expectedLengths}};
            let index = 0;
            let valid = records.length === lengths.length;
            for (let i = 0; i < records.length; i++) {
                const record = records[i];
                valid &&= record.input === input && record.index === index
                    && record.segment === input.slice(index, index + lengths[i])
                    && Object.hasOwn(record, "isWordLike") === ("{{granularity}}" === "word");
                for (let offset = 0; offset < lengths[i]; offset++) {
                    const contained = segments.containing(index + offset);
                    valid &&= contained.index === record.index && contained.segment === record.segment
                        && contained.input === input && contained.isWordLike === record.isWordLike;
                }
                index += lengths[i];
            }
            valid && index === input.length && segments.containing(input.length) === undefined
            """));
    }

    [Theory]
    [InlineData("undefined", "abc")]
    [InlineData("NaN", "abc")]
    [InlineData("-0.5", "abc")]
    [InlineData("2.9", "abc")]
    [InlineData("'4'", "def")]
    [InlineData("({ valueOf() { return 4; } })", "def")]
    [InlineData("-1", "undefined")]
    [InlineData("7", "undefined")]
    [InlineData("Infinity", "undefined")]
    [InlineData("-Infinity", "undefined")]
    public void Segmenter_ContainingCoercesIndex(string index, string expected)
    {
        Assert.Equal(expected, Evaluate($$"""
            const segments = new Intl.Segmenter("en", { granularity: "word" }).segment("abc def");
            segments.containing({{index}})?.segment
            """));
    }

    [Theory]
    [InlineData("grapheme")]
    [InlineData("word")]
    [InlineData("sentence")]
    public void Segmenter_EmptyInput(string granularity)
    {
        Assert.Equal("0|true|true|true", Evaluate($$"""
            const segments = new Intl.Segmenter("en", { granularity: "{{granularity}}" }).segment("");
            const iterator = segments[Symbol.iterator]();
            [Array.from(segments).length, segments.containing(0) === undefined,
                iterator.next().done, iterator.next().done].join("|")
            """));
    }

    [Fact]
    public void Segmenter_IteratorsAndRecordsAreIndependent()
    {
        Assert.Equal("true", Evaluate("""
            const segmenter = new Intl.Segmenter("en", { granularity: "word" });
            const segments = segmenter.segment("abc def");
            const first = segments[Symbol.iterator]();
            const second = segments[Symbol.iterator]();
            const record = first.next().value;
            record.segment = "changed";
            record.index = 100;
            const contained = segments.containing(0);
            contained.segment = "also changed";
            const other = segmenter.segment("xyz")[Symbol.iterator]().next().value;
            const secondRecord = second.next().value;
            const remaining = Array.from(first, record => record.segment).join("");
            second.next();
            second.next();
            const end = second.next();
            record !== secondRecord && secondRecord.segment === "abc" && secondRecord.index === 0
                && segments.containing(0).segment === "abc" && other.input === "xyz"
                && remaining === " def" && end.done && end.value === undefined && second.next().done
            """));
    }

    [Fact]
    public void Segmenter_WordLikeRecordsAndPropertyDescriptors()
    {
        Assert.Equal("true", Evaluate("""
            const records = [...new Intl.Segmenter("en", { granularity: "word" }).segment("abc 123!")];
            records.map(record => record.isWordLike).join() === "true,false,true,false"
                && records.every(record => Object.getPrototypeOf(record) === Object.prototype
                    && Object.keys(record).join() === "segment,index,input,isWordLike"
                    && Object.values(Object.getOwnPropertyDescriptors(record)).every(descriptor =>
                        descriptor.writable && descriptor.enumerable && descriptor.configurable))
            """));
    }

    /// <summary>
    /// Replays random texts whose words were recorded with V8 (node 24, ICU 78): see <c>Corpus/SegmenterV8.md</c>. Each
    /// line has the text and, for each segment, its length and whether it is word-like.
    /// </summary>
    [Fact]
    public void Segmenter_WordsMatchV8()
    {
        using var stream = typeof(IntlTests).Assembly.GetManifestResourceStream("Meziantou.Framework.JavaScriptEngine.Tests.Corpus.SegmenterV8.jsonl")!;
        using var reader = new StreamReader(stream);
        var failures = new List<string>();
        var count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;

            count++;
            using var document = System.Text.Json.JsonDocument.Parse(line);
            var root = document.RootElement;
            var text = Decode(root.GetProperty("s").GetString()!);
            var expected = root.GetProperty("r").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            var boundaries = new SegmentBoundaries(text, SegmenterGranularity.Word);
            var actual = new List<int>();
            for (var index = 0; index < text.Length;)
            {
                var segment = boundaries.FindSegment(index);
                index = boundaries.GetEnd(segment);
                actual.Add(index - boundaries.GetStart(segment));
                actual.Add(boundaries.IsWordLike(segment) ? 1 : 0);
            }

            if (!expected.SequenceEqual(actual))
            {
                failures.Add($"\"{Escape(text)}\": expected {Format(text, expected)}, got {Format(text, actual)}");
            }
        }

        Assert.True(count > 1000);
        if (failures.Count > 0)
        {
            Assert.Fail($"{failures.Count} differences:\n" + string.Join('\n', failures.Take(50)));
        }

        // The segments, separated by '|', with '*' after a word-like one
        static string Format(string text, IReadOnlyList<int> result)
        {
            var builder = new System.Text.StringBuilder();
            var index = 0;
            for (var i = 0; i + 1 < result.Count && index + result[i] <= text.Length; i += 2)
            {
                if (i > 0)
                {
                    builder.Append('|');
                }

                builder.Append(Escape(text.Substring(index, result[i]))).Append(result[i + 1] == 1 ? "*" : "");
                index += result[i];
            }

            return builder.ToString();
        }

        static string Escape(string value) => string.Concat(value.Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}"));

        // %XXXX is a UTF-16 code unit (the JSON reader rejects lone surrogates)
        static string Decode(string value)
        {
            var builder = new System.Text.StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '%')
                {
                    builder.Append((char)int.Parse(value.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
                    i += 4;
                }
                else
                {
                    builder.Append(value[i]);
                }
            }

            return builder.ToString();
        }
    }

    [Theory]
    [InlineData("en", "{}", "{ hours: 1, minutes: 2, seconds: 3 }", "1 hr, 2 min, 3 sec")]
    [InlineData("en", "{ style: 'long' }", "{ days: -1, hours: -2 }", "-1 day, 2 hours")]
    [InlineData("en", "{ style: 'digital' }", "{ days: 1, hours: 2, minutes: 3, seconds: 4, milliseconds: 5 }", "1 day, 2:03:04.005")]
    [InlineData("en", "{ style: 'digital', fractionalDigits: 2 }", "{ seconds: 1, milliseconds: 999 }", "0:00:01.99")]
    [InlineData("en", "{ style: 'digital' }", "{ seconds: 10000000, nanoseconds: 1 }", "0:00:10000000.000000001")]
    [InlineData("en", "{ style: 'digital' }", "{ minutes: -5 }", "-0:05:00")]
    [InlineData("fi", "{ style: 'digital' }", "{ hours: 1, minutes: 2, seconds: 3 }", "1.02.03")]
    [InlineData("fr", "{ style: 'narrow' }", "'P1Y2M'", "1a 2m.")]
    [InlineData("en", "{}", "new Temporal.Duration(0, 0, 0, 0, 1)", "1 hr")]
    public void DurationFormat(string locale, string options, string duration, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.DurationFormat('{locale}', {options}).format({duration})"));
    }

    [Theory]
    [InlineData("{}", "'bad string'", "RangeError")]
    [InlineData("{}", "{}", "TypeError")]
    [InlineData("{}", "{ hours: 1.5 }", "RangeError")]
    [InlineData("{}", "{ hours: 1, minutes: -1 }", "RangeError")]
    [InlineData("{ minutes: 'numeric', seconds: 'long' }", "{ hours: 1 }", "RangeError")]
    public void DurationFormat_Errors(string options, string duration, string expected)
    {
        Assert.Equal(expected, Evaluate($"try {{ new Intl.DurationFormat('en', {options}).format({duration}); 'none' }} catch (e) {{ e.name }}"));
    }

    [Fact]
    public void DefaultLocale()
    {
        Assert.Equal("fr|1\u202F234,5", Evaluate("[new Intl.NumberFormat().resolvedOptions().locale, (1234.5).toLocaleString()].join('|')", new JsEngineOptions { DefaultLocale = "fr" }));
        Assert.Equal("en-US", Evaluate("new Intl.NumberFormat().resolvedOptions().locale", new JsEngineOptions { DefaultLocale = "zz-invalid-" }));
    }

    // The expected orders are the ones of ICU (Node.js)
    [Theory]
    [InlineData("de", "{collation: 'phonebk'}", "\u00E4b,af,ae,\u00C4,ad", "ad,ae,\u00C4,\u00E4b,af")]
    [InlineData("de", "{}", "\u00E4b,af,ae,\u00C4,ad", "\u00C4,\u00E4b,ad,ae,af")]
    [InlineData("sv", "{}", "\u00E4,z,\u00E5,\u00F6,a,o", "a,o,z,\u00E5,\u00E4,\u00F6")]
    [InlineData("es", "{collation: 'trad'}", "n,\u00F1,o,ch,cz,d", "cz,ch,d,n,\u00F1,o")]
    [InlineData("zh", "{}", "\u4E2D,\u554A,\u963F,\u4E00,\u5927", "\u963F,\u554A,\u5927,\u4E00,\u4E2D")]
    [InlineData("zh-TW", "{}", "\u4E2D,\u554A,\u963F,\u4E00,\u5927", "\u4E00,\u5927,\u4E2D,\u963F,\u554A")]
    [InlineData("ja", "{}", "\u30A2,\u3042,\u30A1,b,A,\u4E00", "A,b,\u30A1,\u30A2,\u3042,\u4E00")]
    [InlineData("ko", "{}", "\uB098,\uAC00,\u4F3D,\uB2E4", "\uAC00,\u4F3D,\uB098,\uB2E4")]
    [InlineData("ru", "{}", "\u0431,\u0430,b,a", "\u0430,\u0431,a,b")]
    [InlineData("en", "{}", "\u0431,\u0430,b,a", "a,b,\u0430,\u0431")]
    [InlineData("en", "{numeric: true}", "a10,a9,a1,a01b,a100", "a1,a01b,a9,a10,a100")]
    [InlineData("en", "{caseFirst: 'upper'}", "a,A,b,B", "A,a,B,b")]
    [InlineData("en", "{ignorePunctuation: true}", "a-c,ab,a c,ac", "ab,a-c,a c,ac")]
    [InlineData("fr-CA", "{}", "cote,cot\u00E9,c\u00F4te,c\u00F4t\u00E9", "cote,c\u00F4te,cot\u00E9,c\u00F4t\u00E9")]
    [InlineData("fr", "{}", "cote,cot\u00E9,c\u00F4te,c\u00F4t\u00E9", "cote,cot\u00E9,c\u00F4te,c\u00F4t\u00E9")]
    [InlineData("da", "{}", "aa,\u00E5,z,\u00E6,\u00F8,A,a", "A,a,z,\u00E6,\u00F8,\u00E5,aa")]
    [InlineData("tr", "{}", "\u0131,i,I,\u0130,h,j", "h,\u0131,I,i,\u0130,j")]
    public void Collator_Sort(string locale, string options, string values, string expected)
    {
        Assert.Equal(expected, Evaluate($"'{values}'.split(',').sort(new Intl.Collator('{locale}', {options}).compare).join()"));
    }

    // The marks of a run are sorted by class, whatever the length of the run, and the contractions of a run are found in one
    // pass: with a cost that is quadratic in the number of marks, these strings take minutes
    [Theory(Timeout = 60_000)]
    [InlineData("\u0301\u0323", "\u0323", "\u0301")]
    [InlineData("\u0F71\u0F72", "\u0F71", "\u0F72")]
    [InlineData("\u0345\u0301\u0323\u0338", "\u0338\u0323\u0301\u0345", "")]
    public async Task Collator_LongRunOfMarks(string marks, string first, string second)
    {
        // Canonically equivalent strings are equal: all the marks of a class, then all the marks of the next one
        var sorted = second.Length > 0 ? $"'{first}'.repeat(n) + '{second}'.repeat(n)" : $"[...'{first}'].map(mark => mark.repeat(n)).join('')";
        var result = await Task.Run(() => Evaluate($$"""
            (() => {
                const n = 300000;
                const text = 'a' + '{{marks}}'.repeat(n);
                const collator = new Intl.Collator('en');
                return [collator.compare(text, 'a' + {{sorted}}), collator.compare(text, 'b'), 'b'.localeCompare(text)].join();
            })()
            """), TestContext.Current.CancellationToken);
        Assert.Equal("0,-1,1", result);
    }

    [Fact]
    public void Collator()
    {
        Assert.Equal("de-u-co-phonebk|search|variant|false|default|true|upper|da|upper|true|-1,0,1|0|0", Evaluate("""
            [
                new Intl.Collator("de-u-co-phonebk").resolvedOptions().locale,
                new Intl.Collator("de", { usage: "search", numeric: true, caseFirst: "upper" }).resolvedOptions().usage,
                new Intl.Collator("de", { usage: "search" }).resolvedOptions().sensitivity,
                new Intl.Collator("de", { usage: "search" }).resolvedOptions().ignorePunctuation,
                new Intl.Collator("de", { usage: "search", collation: "phonebk" }).resolvedOptions().collation,
                new Intl.Collator("en-u-kn").resolvedOptions().numeric,
                new Intl.Collator("en-u-kf-upper").resolvedOptions().caseFirst,
                new Intl.Collator("da").resolvedOptions().locale,
                new Intl.Collator("da").resolvedOptions().caseFirst,
                new Intl.Collator("th").resolvedOptions().ignorePunctuation,
                ["a", "b", "c"].map(x => new Intl.Collator("en").compare(x, "b")).join(),
                new Intl.Collator("en", { sensitivity: "base" }).compare("a", "\u00C1"),
                new Intl.Collator("en").compare("\u00C5", "A\u030A"),
            ].join("|")
            """));
        Assert.Equal("1|0|-1|1|1|pinyin,stroke|true|false|-1", Evaluate("""
            [
                new Intl.Collator("en", { sensitivity: "case" }).compare("A", "a"),
                new Intl.Collator("en", { sensitivity: "case" }).compare("a", "\u00E1"),
                new Intl.Collator("en", { sensitivity: "accent" }).compare("a", "\u00E1"),
                new Intl.Collator("de", { usage: "search" }).compare("\u00C4", "AE"),
                new Intl.Collator("de", { collation: "phonebk" }).compare("\u00C4", "AE"),
                new Intl.Locale("zh-Hant").getCollations().filter(c => c === "pinyin" || c === "stroke").join(),
                Intl.Collator.supportedLocalesOf(["bs-Cyrl"]).length === 1,
                new Intl.Collator("da", { usage: "search" }).resolvedOptions().caseFirst,
                new Intl.Collator("ar", { caseFirst: "upper" }).compare("8", "\u064E8"),
            ].join("|")
            """));
    }

    [Fact]
    public void LocaleCompare()
    {
        Assert.Equal("-1|1|0|-1|0", Evaluate("""
            [
                "a".localeCompare("b"),
                "\u00E4".localeCompare("z", "sv"),
                "a".localeCompare("A", "en", { sensitivity: "base" }),
                "\u00E4".localeCompare("z", "de"),
                "\u0041\u030A".localeCompare("\u00C5"),
            ].join("|")
            """));
    }

    [Fact]
    public void SupportedValuesOf()
    {
        Assert.Equal("true|true|true", Evaluate("""
            [
                Intl.supportedValuesOf("calendar").includes("gregory"),
                Intl.supportedValuesOf("numberingSystem").includes("arab"),
                Intl.supportedValuesOf("timeZone").includes("Europe/Paris"),
            ].join("|")
            """));
    }

    private static readonly JsEngineOptions UtcOptions = new() { TimeZone = "UTC" };

    [Theory]
    [InlineData("en", "{}", "10/21/2026")]
    [InlineData("en", "{ dateStyle: 'full', timeStyle: 'short' }", "Wednesday, October 21, 2026 at 3:04 PM")]
    [InlineData("en", "{ hour: 'numeric', minute: 'numeric', hourCycle: 'h23' }", "15:04")]
    [InlineData("en", "{ hour: '2-digit', minute: '2-digit' }", "03:04 PM")]
    [InlineData("en", "{ year: 'numeric', day: 'numeric' }", "2026 (day: 21)")]
    [InlineData("en", "{ minute: 'numeric', fractionalSecondDigits: 2 }", "04:05.12")]
    [InlineData("en", "{ dayPeriod: 'long', hour: 'numeric' }", "3 in the afternoon")]
    [InlineData("en", "{ era: 'short' }", "10/21/2026 AD")]
    [InlineData("fr", "{ weekday: 'long', year: 'numeric', month: 'long', day: 'numeric', hour: 'numeric', minute: '2-digit' }", "mercredi 21 octobre 2026 \u00E0 15:04")]
    [InlineData("de", "{ hour: 'numeric' }", "15 Uhr")]
    [InlineData("ja", "{ dateStyle: 'long', calendar: 'japanese' }", "\u4EE4\u548C8\u5E7410\u670821\u65E5")]
    [InlineData("en", "{ dateStyle: 'full', calendar: 'hebrew' }", "Wednesday, 10 Heshvan 5787")]
    [InlineData("en", "{ dateStyle: 'full', calendar: 'chinese' }", "Wednesday, Ninth Month 12, 2026(bing-wu)")]
    [InlineData("ar-EG", "{ hour: 'numeric', minute: 'numeric' }", "\u0663:\u0660\u0664 \u0645")]
    [InlineData("en", "{ timeZone: 'America/New_York', timeZoneName: 'short', hour: 'numeric' }", "11 AM EDT")]
    [InlineData("en", "{ timeZone: 'Europe/Paris', timeZoneName: 'shortGeneric', hour: 'numeric' }", "5 PM France Time")]
    [InlineData("en", "{ timeZone: '+05:30', timeZoneName: 'longOffset', hour: 'numeric' }", "8 PM GMT+05:30")]
    public void DateTimeFormat_Format(string locale, string options, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.DateTimeFormat('{locale}', {options}).format(Date.UTC(2026, 9, 21, 15, 4, 5, 123))", UtcOptions));
    }

    // The dates before the first Japanese era of CLDR (Meiji) use the Gregorian eras
    [Theory]
    [InlineData(-100, 6, 15, "101 Before Christ")]
    [InlineData(1850, 6, 15, "1850 Anno Domini")]
    [InlineData(1868, 10, 22, "1868 Anno Domini")]
    [InlineData(1868, 10, 23, "1 Meiji")]
    [InlineData(1872, 12, 31, "5 Meiji")]
    [InlineData(1873, 1, 1, "6 Meiji")]
    [InlineData(2026, 10, 21, "8 Reiwa")]
    public void DateTimeFormat_JapaneseEras(int year, int month, int day, string expected)
    {
        Assert.Equal(expected, Evaluate($"new Intl.DateTimeFormat('en', {{ calendar: 'japanese', era: 'long', year: 'numeric', timeZone: 'UTC' }}).format(Date.UTC({year}, {month - 1}, {day}))", UtcOptions));
    }

    [Fact]
    public void DateTimeFormat_FormatToParts()
    {
        Assert.Equal("month:Oct|literal: |day:21|literal:, |year:2026|literal:, |hour:3|literal::|minute:04|literal: |dayPeriod:PM", Evaluate("""
            new Intl.DateTimeFormat("en", { year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "2-digit" })
                .formatToParts(Date.UTC(2026, 9, 21, 15, 4)).map(p => p.type + ":" + p.value).join("|")
            """, UtcOptions));
    }

    [Fact]
    public void DateTimeFormat_FormatRange()
    {
        Assert.Equal("Jan 3 \u2013 5, 2019|Jan 3, 2019, 10:00 \u2013 11:00 AM|1/3/2019, 10:00:00 AM \u2013 10:00:05 AM|Jan 3, 2019", Evaluate("""
            [
                new Intl.DateTimeFormat("en", { year: "numeric", month: "short", day: "numeric" }).formatRange(Date.UTC(2019, 0, 3), Date.UTC(2019, 0, 5)),
                new Intl.DateTimeFormat("en", { year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "numeric" }).formatRange(Date.UTC(2019, 0, 3, 10), Date.UTC(2019, 0, 3, 11)),
                new Intl.DateTimeFormat("en", { year: "numeric", month: "numeric", day: "numeric", hour: "numeric", minute: "numeric", second: "numeric" }).formatRange(Date.UTC(2019, 0, 3, 10), Date.UTC(2019, 0, 3, 10, 0, 5)),
                new Intl.DateTimeFormat("en", { year: "numeric", month: "short", day: "numeric" }).formatRange(Date.UTC(2019, 0, 3, 10), Date.UTC(2019, 0, 3, 11)),
            ].join("|")
            """, UtcOptions).Replace('\u2009', ' '));
        Assert.Equal("month:Jan:shared|literal: :shared|day:3:startRange|literal: \u2013 :shared|day:5:endRange|literal:, :shared|year:2019:shared", Evaluate("""
            new Intl.DateTimeFormat("en", { year: "numeric", month: "short", day: "numeric" })
                .formatRangeToParts(Date.UTC(2019, 0, 3), Date.UTC(2019, 0, 5)).map(p => p.type + ":" + p.value + ":" + p.source).join("|")
            """, UtcOptions).Replace('\u2009', ' '));
    }

    [Fact]
    public void DateTimeFormat_ResolvedOptions()
    {
        Assert.Equal("""{"locale":"ja-u-hc-h11","calendar":"gregory","numberingSystem":"latn","timeZone":"Asia/Calcutta","hourCycle":"h11","hour12":true,"hour":"numeric","minute":"2-digit"}""", Evaluate("""
            JSON.stringify(new Intl.DateTimeFormat("ja-u-hc-h11", { hour: "numeric", minute: "numeric", timeZone: "asia/calcutta" }).resolvedOptions())
            """, UtcOptions));
        Assert.Equal("""{"locale":"en","calendar":"gregory","numberingSystem":"latn","timeZone":"UTC","dateStyle":"medium"}""", Evaluate("""
            JSON.stringify(new Intl.DateTimeFormat("en", { dateStyle: "medium", hour12: true }).resolvedOptions())
            """, UtcOptions));
    }

    [Fact]
    public void DateTimeFormat_ToLocaleString()
    {
        Assert.Equal("10/21/2026, 3:04:05 PM|10/21/2026|3:04:05 PM|Invalid Date", Evaluate("""
            const date = new Date(Date.UTC(2026, 9, 21, 15, 4, 5));
            [date.toLocaleString("en"), date.toLocaleDateString("en"), date.toLocaleTimeString("en"), new Date(NaN).toLocaleString()].join("|")
            """, UtcOptions));
        Assert.Equal("10/21/2026|3:04:05 PM|10/21/2026, 3:04:05 PM|10/2026|10/21|10/21/2026, 3:04:05 PM|10/21/2026, 5:04:05 PM GMT+2", Evaluate("""
            [
                new Temporal.PlainDate(2026, 10, 21).toLocaleString("en"),
                new Temporal.PlainTime(15, 4, 5).toLocaleString("en"),
                new Temporal.PlainDateTime(2026, 10, 21, 15, 4, 5).toLocaleString("en"),
                new Temporal.PlainYearMonth(2026, 10, "gregory").toLocaleString("en", { calendar: "gregory" }),
                new Temporal.PlainMonthDay(10, 21, "gregory").toLocaleString("en", { calendar: "gregory" }),
                Temporal.Instant.from("2026-10-21T15:04:05Z").toLocaleString("en"),
                Temporal.ZonedDateTime.from("2026-10-21T15:04:05Z[Europe/Paris]").toLocaleString("en"),
            ].join("|")
            """, UtcOptions));
        Assert.Equal("RangeError|TypeError", Evaluate("""
            [
                (() => { try { new Temporal.PlainYearMonth(2026, 10).toLocaleString("en"); return "none"; } catch (e) { return e.name; } })(),
                (() => { try { Temporal.ZonedDateTime.from("2026-10-21T15:04:05Z[UTC]").toLocaleString("en", { timeZone: "UTC" }); return "none"; } catch (e) { return e.name; } })(),
            ].join("|")
            """, UtcOptions));
    }

    [Theory]
    [InlineData("'I'.toLocaleLowerCase('tr')", "\u0131")]
    [InlineData("'i'.toLocaleUpperCase('az-Latn')", "\u0130")]
    [InlineData("'i'.toLocaleUpperCase('en')", "I")]
    [InlineData("'I'.toLocaleLowerCase('lt')", "i")]
    [InlineData("'\u00CC'.toLocaleLowerCase('lt')", "i\u0307\u0300")]
    public void LocaleSensitiveCaseMapping(string code, string expected)
    {
        Assert.Equal(expected, Evaluate(code));
    }

    [Theory]
    [InlineData("new Intl.ListFormat('nb-NO').format(['a', 'b', 'c'])", "a, b og c")]
    [InlineData("new Intl.DisplayNames('nb', { type: 'region' }).of('DE')", "Tyskland")]
    [InlineData("new Intl.RelativeTimeFormat('nb-NO').format(3, 'day')", "om 3 døgn")]
    [InlineData("new Intl.NumberFormat('nb-NO').format(1234.5)", "1\u00A0234,5")]
    [InlineData("new Intl.DateTimeFormat('nb-NO', { dateStyle: 'long', timeZone: 'UTC' }).format(0)", "1. januar 1970")]
    [InlineData("new Intl.NumberFormat('en', { style: 'unit', unit: 'percent', unitDisplay: 'long' }).format(5)", "5 percent")]
    [InlineData("new Intl.NumberFormat('en', { style: 'unit', unit: 'percent', unitDisplay: 'long' }).formatRange(1, 2)", "1–2 percent")]
    [InlineData("new Intl.NumberFormat('en', { style: 'unit', unit: 'percent', unitDisplay: 'short' }).format(5)", "5%")]
    [InlineData("new Intl.DateTimeFormat('ur-IN', { hour: 'numeric', minute: 'numeric', timeZone: 'UTC' }).format(0)", "۱۲:۰۰ AM")]
    [InlineData("new Intl.DateTimeFormat('cs', { hour: 'numeric', timeZone: 'Asia/Kathmandu', timeZoneName: 'longOffset' }).format(1767449109000)", "19 GMT+05:45")]
    [InlineData("new Intl.DateTimeFormat('cs', { hour: 'numeric', timeZone: 'Asia/Kathmandu', timeZoneName: 'shortOffset' }).format(1767449109000)", "19 GMT+5:45")]
    public void CldrTexts(string code, string expected)
    {
        Assert.Equal(expected, Evaluate(code));
    }

    [Fact]
    public void LongListsAndLanguageTags()
    {
        // These calls take gigabytes or minutes when their cost is quadratic
        Assert.Equal("119999", Evaluate("new Intl.ListFormat('en', { style: 'narrow', type: 'unit' }).format(Array(6e4).fill('a')).length"));
        Assert.Equal("true", Evaluate("var tag = 'en-' + Array.from({ length: 1e5 }, (_, i) => 'v' + String(i).padStart(7, '0')).join('-'); Intl.getCanonicalLocales(tag)[0] === tag"));
        Assert.Equal("en|1,234.5|other|A|true|RangeError", Evaluate("""
            var variants = Array.from({ length: 1e5 }, (_, i) => 'v' + String(i).padStart(7, '0')).join('-'), tag = 'en-' + variants;
            [
                new Intl.DateTimeFormat(tag).resolvedOptions().locale,
                new Intl.NumberFormat('en-x-' + variants).format(1234.5),
                new Intl.PluralRules(tag).select(2),
                'a'.toLocaleUpperCase(tag),
                new Intl.Locale('en', { variants }).toString() === tag,
                (() => { try { new Intl.Locale('en', { variants: variants + '-v0000000' }); } catch (e) { return e.name; } })(),
            ].join('|')
            """));
    }

    [Fact]
    public void DurationToLocaleStringUsesDurationFormat()
    {
        Assert.Equal("1 hr, 2 min", Evaluate("new Temporal.Duration(0, 0, 0, 0, 1, 2).toLocaleString('en')"));
    }

    // The formats are cached for the process, and a script can use any combination of the options
    [Fact]
    public void DateTimeFormat_CacheOfTheFormatsIsBounded()
    {
        const string Script = """
            const result = [];
            for (const locale of ["en", "fr", "de", "ja"])
              for (const weekday of [undefined, "long", "short", "narrow"])
                for (const month of ["numeric", "2-digit", "long", "short", "narrow"])
                  for (const day of ["numeric", "2-digit"])
                    for (const year of [undefined, "numeric", "2-digit"])
                      for (const hour of [undefined, "numeric", "2-digit"])
                        for (const timeZoneName of [undefined, "short"])
                          result.push(new Intl.DateTimeFormat(locale, { weekday, month, day, year, hour, timeZoneName, timeZone: "UTC" }).format(0));
            result.join("|")
            """;
        var result = Evaluate(Script);
        Assert.InRange(Meziantou.Framework.Globalization.Cldr.DateTimeFormatSelection.CachedFormatCount, 1, 2100);

        // The formats created after the cache was cleared are the same
        Assert.Equal(result, Evaluate(Script));
        Assert.StartsWith("1/1|1/1, UTC|", result);
    }

    // The recursive definition of CreatePartsFromList, on the patterns of every locale
    [Fact]
    public void ListFormat_PartsOfEveryLocale()
    {
        string[] items = ["a", "b", "i", "o"];
        foreach (var name in IntlOperations.Data.Locales.AvailableLocales)
        {
            foreach (var type in new[] { "conjunction", "disjunction", "unit" })
            {
                foreach (var style in new[] { "long", "short", "narrow" })
                {
                    var patterns = new ListPatterns(IntlOperations.Data.FindLocale(name), type, style);
                    foreach (var pattern in new[] { patterns.Start, patterns.Middle, patterns.GetEnd("a") })
                    {
                        Assert.Equal(1, pattern.Split("{1}").Length - 1);
                    }

                    for (var count = 3; count <= items.Length; count++)
                    {
                        var list = items[..count];
                        var expected = list[^1];
                        for (var i = count - 2; i >= 0; i--)
                        {
                            var pattern = i == 0 ? patterns.Start : i < count - 2 ? patterns.Middle : patterns.GetEnd(list[^1]);
                            expected = pattern.Replace("{1}", expected, StringComparison.Ordinal).Replace("{0}", list[i], StringComparison.Ordinal);
                        }

                        var parts = ListFormatting.CreatePartsFromList(patterns, list);
                        Assert.Equal(expected, string.Concat(parts.Select(part => part.Value)));
                        Assert.Equal(list, parts.Where(part => part.Type is "element").Select(part => part.Value));
                    }
                }
            }
        }
    }

    // Each of these calls allocated gigabytes, or took minutes (#7050)
    [Theory]
    [InlineData("new Intl.ListFormat('en').format(Array(100000).fill('a')).length", "300002")]
    [InlineData("new Intl.ListFormat('en').formatToParts(Array(100000).fill('a')).length", "199999")]
    [InlineData("Intl.getCanonicalLocales('en-' + Array.from({ length: 300000 }, (_, i) => 'a' + (999999 - i)).join('-'))[0].slice(0, 17)", "en-a700000-a70000")]
    [InlineData("Intl.getCanonicalLocales('en-t-en-' + Array.from({ length: 300000 }, (_, i) => 'a' + (999999 - i)).join('-'))[0].slice(0, 15)", "en-t-en-a700000")]
    [InlineData("Intl.getCanonicalLocales('en-u-' + Array.from({ length: 300000 }, (_, i) => 'a' + (999999 - i % 150000)).join('-'))[0].length", "1200004")]
    [InlineData("Intl.getCanonicalLocales(Array.from({ length: 50000 }, (_, i) => 'en-a' + (100000 + i))).length", "50000")]
    [InlineData("new Intl.NumberFormat('en-' + Array.from({ length: 50000 }, (_, i) => 'a' + (100000 + i)).join('-')).format(1234)", "1,234")]
    public void LargeInputs(string code, string expected)
    {
        Assert.Equal(expected, Evaluate(code, new JsEngineOptions { MemoryLimit = 512 * 1024 * 1024 }));
    }

    [Theory]
    [InlineData("en-abcde-fghij-abcde")]
    [InlineData("en-t-en-abcde-fghij-abcde")]
    public void DuplicateVariants(string tag)
    {
        Assert.Equal("RangeError", Evaluate($"try {{ Intl.getCanonicalLocales('{tag}'); 'valid' }} catch (e) {{ e.name }}"));
    }
}
