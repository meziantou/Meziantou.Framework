using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.AspNetCore.Components.Fuzz;

/// <summary>
/// <see cref="InputUrl{TValue}"/> rejects the URLs whose scheme executes a script, read as a browser reads it, and accepts
/// every other value unchanged.
/// </summary>
public static partial class ComponentsFuzzTargets
{
    private static readonly string[] DangerousSchemes = ["javascript:", "vbscript:", "data:"];

    private static readonly string[] Tokens =
    [
        "javascript", "JavaScript", "vbscript", "data", "http", "https", "mailto", ":", "//", "/", "?", "#", "+", "-", ".", "%3A",
        "\t", "\n", "\r", " ", "\0", "\u0001", "\u001F", "\u007F", "\u00A0", "\u017F", "\u0131", "\u212A", "\uFF1A",
    ];

    /// <summary>
    /// The value is rejected exactly when a reference made from the steps of the URL Standard finds a dangerous scheme, an
    /// accepted string is the value itself, and an accepted <see cref="Uri"/> that is absolute has none of these schemes.
    /// </summary>
    [FuzzTarget("aspnetcore-components-inputurl")]
    [FuzzSeedSource(nameof(GetInputUrlSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void InputUrlValue(string value)
    {
        var dangerous = HasDangerousSchemeReference(value);

        var stringAccepted = UrlInput<string>.TryParse(value, out var stringResult);
        FuzzAssert.Equal(!dangerous, stringAccepted, "InputUrl<string> and the URL Standard disagree on the scheme");
        if (stringAccepted)
        {
            FuzzAssert.Equal(value, stringResult, "InputUrl<string> changed the value");
        }

        var uriAccepted = UrlInput<Uri>.TryParse(value, out var uriResult);
        FuzzAssert.Equal(!dangerous && IsValidUri(value), uriAccepted, "InputUrl<Uri> accepts a different set of values");
        if (uriAccepted)
        {
            FuzzAssert.True(uriResult is not null, "InputUrl<Uri> accepted the value without a result");
            if (uriResult.IsAbsoluteUri)
            {
                FuzzAssert.False(DangerousSchemes.Any(scheme => string.Equals(uriResult.Scheme + ":", scheme, StringComparison.OrdinalIgnoreCase)), "InputUrl<Uri> accepted a dangerous absolute URI");
            }
        }
    }

    private static bool IsValidUri(string value)
    {
#if NET11_0_OR_GREATER
        return Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _);
#else
        // On .NET 10, Uri.TryCreate throws when the host is made only of bidi control characters, and InputUrl<Uri>
        // rejects these values: https://github.com/dotnet/runtime/issues/1487, fixed in .NET 11.
        try
        {
            return Uri.TryCreate(value, UriKind.RelativeOrAbsolute, out _);
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
#endif
    }

    // The URL Standard removes the leading C0 controls and spaces, and the tabs and the line endings of the whole URL. The
    // scheme is then made of ASCII characters only, so "java\u017Fcript:" (a long s) is a relative URL.
    private static bool HasDangerousSchemeReference(string value)
    {
        var url = value.Replace("\t", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal).AsSpan();
        url = url.TrimStart(" \0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\v\f\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F");
        foreach (var scheme in DangerousSchemes)
        {
            if (url.Length >= scheme.Length && Ascii.EqualsIgnoreCase(url[..scheme.Length], scheme))
                return true;
        }

        return false;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInputUrlSeeds()
    {
        var index = 0;
        foreach (var value in GetTestStrings())
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index}"), value);
            index++;
        }

        yield return FuzzSeed.FromText("https", "https://example.com/");
        yield return FuzzSeed.FromText("javascript", "javascript:alert(1)");
        yield return FuzzSeed.FromText("javascript-tab", "java\tscript:alert(1)");
        yield return FuzzSeed.FromText("javascript-control", "\u0001javascript:alert(1)");
        yield return FuzzSeed.FromText("javascript-long-s", "java\u017Fcript:alert(1)");
        yield return FuzzSeed.FromText("data-newlines", "d\na\rt\ta:text/html,x");
        yield return FuzzSeed.FromText("relative", "/a/javascript:b");
        yield return FuzzSeed.FromText("empty", "");
    }

    private static IEnumerable<string> GetTestStrings()
    {
        var source = FuzzResources.ReadText(typeof(ComponentsFuzzTargets).Assembly, "InputTests.cs");
        return StringRegex().Matches(source).Select(match => Regex.Unescape(match.Groups["value"].Value)).Distinct(StringComparer.Ordinal);
    }

    [GeneratedRegex("""(?<![$@"])"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringRegex();

    // TryParseValueFromString is protected: the framework calls it when the bound value changes
    private sealed class UrlInput<TValue> : InputUrl<TValue>
    {
        public static bool TryParse(string value, out TValue? result)
        {
            using var input = new UrlInput<TValue>();
            return input.TryParseValueFromString(value, out result, out _);
        }
    }
}
