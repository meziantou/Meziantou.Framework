using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The methods of String.prototype that delegate to the regular expressions: match, matchAll, replace, replaceAll,
/// search and split (https://tc39.es/ecma262/#sec-properties-of-the-string-prototype-object).
/// </summary>
internal static class StringRegExpBuiltins
{
    private static readonly PropertyKey FlagsKey = new("flags");

    private static readonly BuiltinMethodTable PrototypeMethods =
    [
        new("match", 1, Match),
        new("matchAll", 1, MatchAll),
        new("replace", 2, Replace),
        new("replaceAll", 2, ReplaceAll),
        new("search", 1, Search),
        new("split", 2, Split),
    ];

    public static void Initialize(Intrinsics intrinsics)
    {
        var realm = intrinsics.Realm;
        var prototype = intrinsics.StringPrototype;
        realm.DefineMethods(prototype, PrototypeMethods);
    }

    private static JsValue RequireObjectCoercible(JsValue thisValue, string methodName)
    {
        // The name of the method is only formatted for the error
        if (thisValue.IsNullOrUndefined)
        {
            JsOperations.RequireObjectCoercible(thisValue, "String.prototype." + methodName);
        }

        return thisValue;
    }

    /// <summary>String.prototype.match(regexp)</summary>
    private static JsValue Match(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "match");
        var regexp = arguments.Length > 0 ? arguments[0] : default;
        if (regexp.IsObject)
        {
            var matcher = JsOperations.GetMethod(regexp, new PropertyKey(WellKnownSymbols.Match));
            if (matcher is not null)
                return matcher.Call(regexp, [thisValue]);
        }

        var input = JsOperations.ToString(thisValue);
        var rx = RegExpBuiltins.RegExpCreate(regexp, JsValue.Undefined);
        return JsOperations.Invoke(rx, new PropertyKey(WellKnownSymbols.Match), [input]);
    }

    /// <summary>String.prototype.matchAll(regexp)</summary>
    private static JsValue MatchAll(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "matchAll");
        var regexp = arguments.Length > 0 ? arguments[0] : default;
        if (regexp.Cell is JsObject regexpObject)
        {
            if (RegExpBuiltins.IsRegExp(regexp))
            {
                var flags = regexpObject.Get(FlagsKey);
                JsOperations.RequireObjectCoercible(flags);
                if (!JsOperations.ToString(flags).Contains('g', StringComparison.Ordinal))
                    return ThrowHelper.ReturnTypeError("String.prototype.matchAll called with a non-global RegExp argument");
            }

            var matcher = JsOperations.GetMethod(regexp, new PropertyKey(WellKnownSymbols.MatchAll));
            if (matcher is not null)
                return matcher.Call(regexp, [thisValue]);
        }

        var input = JsOperations.ToString(thisValue);
        var rx = RegExpBuiltins.RegExpCreate(regexp, "g");
        return JsOperations.Invoke(rx, new PropertyKey(WellKnownSymbols.MatchAll), [input]);
    }

    /// <summary>String.prototype.replace(searchValue, replaceValue)</summary>
    private static JsValue Replace(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "replace");
        var searchValue = arguments.Length > 0 ? arguments[0] : default;
        var replaceValue = arguments.Length > 1 ? arguments[1] : default;
        if (searchValue.IsObject)
        {
            var replacer = JsOperations.GetMethod(searchValue, new PropertyKey(WellKnownSymbols.Replace));
            if (replacer is not null)
                return replacer.Call(searchValue, [thisValue, replaceValue]);
        }

        var input = JsOperations.ToString(thisValue);
        var searchString = JsOperations.ToString(searchValue);
        var functionalReplace = replaceValue.IsCallable;
        string? template = null;
        if (!functionalReplace)
        {
            template = JsOperations.ToString(replaceValue);
        }

        var position = StringSearch.IndexOf(input, searchString, 0);
        if (position < 0)
            return input;

        string replacement;
        if (functionalReplace)
        {
            replacement = JsOperations.ToString(JsOperations.Call(replaceValue, JsValue.Undefined, [searchString, position, input]));
        }
        else
        {
            replacement = RegExpBuiltins.GetSubstitution(searchString, input, position, [], namedCaptures: null, template!);
        }

        var resultLength = (long)input.Length - searchString.Length + replacement.Length;
        StringOperations.CheckLength(resultLength);
        JsEngine.EnsureCurrentCanAllocate(resultLength * sizeof(char));
        return string.Concat(input.AsSpan(0, position), replacement, input.AsSpan(position + searchString.Length));
    }

    /// <summary>String.prototype.replaceAll(searchValue, replaceValue)</summary>
    private static JsValue ReplaceAll(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "replaceAll");
        var searchValue = arguments.Length > 0 ? arguments[0] : default;
        var replaceValue = arguments.Length > 1 ? arguments[1] : default;
        if (searchValue.Cell is JsObject searchObject)
        {
            if (RegExpBuiltins.IsRegExp(searchValue))
            {
                var flags = searchObject.Get(FlagsKey);
                JsOperations.RequireObjectCoercible(flags);
                if (!JsOperations.ToString(flags).Contains('g', StringComparison.Ordinal))
                    return ThrowHelper.ReturnTypeError("String.prototype.replaceAll called with a non-global RegExp argument");
            }

            var replacer = JsOperations.GetMethod(searchValue, new PropertyKey(WellKnownSymbols.Replace));
            if (replacer is not null)
                return replacer.Call(searchValue, [thisValue, replaceValue]);
        }

        var input = JsOperations.ToString(thisValue);
        var searchString = JsOperations.ToString(searchValue);
        var functionalReplace = replaceValue.IsCallable;
        string? template = null;
        if (!functionalReplace)
        {
            template = JsOperations.ToString(replaceValue);
        }

        var searchLength = searchString.Length;
        if (template is not null && searchLength > 0 && !template.Contains('$', StringComparison.Ordinal) && TryReplaceAllOrdinal(input, searchString, template, out var replaced))
            return replaced;

        var advanceBy = Math.Max(1, searchLength);
        var positions = new List<int>();
        var position = StringSearch.IndexOf(input, searchString, 0);
        while (position >= 0)
        {
            if (positions.Count == positions.Capacity)
            {
                // There can be as many matches as characters
                JsEngine.EnsureCurrentCanAllocate(2L * positions.Capacity * sizeof(int));
            }

            positions.Add(position);
            JsEngine.CountCurrentWork(1);
            position = StringSearch.IndexOf(input, searchString, position + advanceBy);
        }

        var endOfLastMatch = 0;
        var result = new StringBuilder();
        foreach (var matchPosition in positions)
        {
            StringOperations.Append(result, input.AsSpan(endOfLastMatch, matchPosition - endOfLastMatch));
            string replacement;
            if (functionalReplace)
            {
                replacement = JsOperations.ToString(JsOperations.Call(replaceValue, JsValue.Undefined, [searchString, matchPosition, input]));
            }
            else
            {
                replacement = RegExpBuiltins.GetSubstitution(searchString, input, matchPosition, [], namedCaptures: null, template!);
            }

            StringOperations.Append(result, replacement);
            endOfLastMatch = matchPosition + searchLength;
        }

        if (endOfLastMatch < input.Length)
        {
            StringOperations.Append(result, input.AsSpan(endOfLastMatch));
        }

        return StringOperations.ToString(result);
    }

    /// <summary>
    /// Replaces the occurrences of a non-empty string with a constant string (no function, no <c>$</c>), and counts the same
    /// work as the general path of <see cref="ReplaceAll"/>. False when the input or the result is large: the general path
    /// checks the limits of the script while the result grows. False when the search string is long:
    /// <see cref="string.Replace(string, string?, StringComparison)"/> does not search it in linear time.
    /// </summary>
    private static bool TryReplaceAllOrdinal(string input, string searchString, string replacement, [NotNullWhen(true)] out string? result)
    {
        result = null;

        // The general path searches the matches again: a large string is rejected before the search, and the search stops
        // as soon as the result is too large (the length only exceeds the limit when the replacements make it grow)
        const long MaxLength = (JsEngine.LargeAllocationBytes - 1) / sizeof(char);
        if (input.Length > MaxLength || searchString.Length > StringSearch.MaxShortValueLength)
            return false;

        var matchCount = 0;
        var endOfLastMatch = 0;
        long resultLength = input.Length;
        var position = StringSearch.IndexOf(input, searchString, 0);
        while (position >= 0)
        {
            matchCount++;
            resultLength += replacement.Length - searchString.Length;
            if (resultLength > MaxLength)
                return false;

            endOfLastMatch = position + searchString.Length;
            position = StringSearch.IndexOf(input, searchString, endOfLastMatch);
        }

        result = matchCount == 0 ? input : input.Replace(searchString, replacement, StringComparison.Ordinal);

        // One per match, and the length of each part appended by the general path, plus one: two parts per match, and the end of the input
        JsEngine.CountCurrentWork(resultLength + (3L * matchCount) + (endOfLastMatch < input.Length ? 1 : 0));
        return true;
    }

    /// <summary>String.prototype.search(regexp)</summary>
    private static JsValue Search(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "search");
        var regexp = arguments.Length > 0 ? arguments[0] : default;
        if (regexp.IsObject)
        {
            var searcher = JsOperations.GetMethod(regexp, new PropertyKey(WellKnownSymbols.Search));
            if (searcher is not null)
                return searcher.Call(regexp, [thisValue]);
        }

        var input = JsOperations.ToString(thisValue);
        var rx = RegExpBuiltins.RegExpCreate(regexp, JsValue.Undefined);
        return JsOperations.Invoke(rx, new PropertyKey(WellKnownSymbols.Search), [input]);
    }

    /// <summary>String.prototype.split(separator, limit)</summary>
    private static JsValue Split(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        RequireObjectCoercible(thisValue, "split");
        var separator = arguments.Length > 0 ? arguments[0] : default;
        var limit = arguments.Length > 1 ? arguments[1] : default;
        if (separator.IsObject)
        {
            var splitter = JsOperations.GetMethod(separator, new PropertyKey(WellKnownSymbols.Split));
            if (splitter is not null)
                return splitter.Call(separator, [thisValue, limit]);
        }

        var input = JsOperations.ToString(thisValue);
        var lim = limit.IsUndefined ? uint.MaxValue : JsOperations.ToUint32(limit);
        var separatorString = JsOperations.ToString(separator);
        var realm = function.Realm;
        var array = new JsArray(realm.Intrinsics.ArrayPrototype);
        if (lim == 0)
            return array;

        if (separator.IsUndefined)
        {
            array.Push(input);
            return array;
        }

        var separatorLength = separatorString.Length;
        if (separatorLength == 0)
        {
            var outLength = (int)Math.Min(lim, (uint)input.Length);
            for (var i = 0; i < outLength; i++)
            {
                array.Push(JsValue.FromJsString(JsString.Create(input[i])));
                JsEngine.CountCurrentWork(1);
            }

            return array;
        }

        if (input.Length == 0)
        {
            array.Push(input);
            return array;
        }

        var searchStart = 0;
        var matchIndex = StringSearch.IndexOf(input, separatorString, 0);
        while (matchIndex >= 0)
        {
            array.Push(input[searchStart..matchIndex]);
            JsEngine.CountCurrentWork(1 + matchIndex - searchStart);
            if (array.Length == lim)
                return array;

            searchStart = matchIndex + separatorLength;
            matchIndex = StringSearch.IndexOf(input, separatorString, searchStart);
        }

        array.Push(input[searchStart..]);
        return array;
    }
}
