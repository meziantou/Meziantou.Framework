using System.Collections.Concurrent;
using Meziantou.Framework.JavaScriptEngine.Ast;

namespace Meziantou.Framework.JavaScriptEngine.Parsing;

internal sealed partial class Parser
{
    // The result of the validation of the patterns (null: valid), shared by the parsers: the same scripts are parsed on every page load
    private static readonly ConcurrentDictionary<(string Pattern, string Flags), string?> RegExpValidationCache = new();

    // The cache is bounded by the memory of its entries: their characters, and an estimate for the other objects. A pattern
    // longer than a part of the bound would evict the patterns of the other scripts, and is not cached.
    private const int MaxValidationCacheWeight = 1024 * 1024;
    private const int MaxValidationCacheEntryWeight = MaxValidationCacheWeight / 16;
    private const int ValidationCacheEntryOverhead = 100;
    private static int s_validationCacheWeight;

    private RegExpLiteral ParseRegularExpressionLiteral()
    {
        var start = _token.Start;
        _token = _lexer.RescanRegularExpression(_token);
        var pattern = _token.Value!;
        var flags = _token.Raw!;
        var error = ValidateRegularExpression(pattern, flags);
        if (error is not null)
            Raise(start, "Invalid regular expression: /" + RegExpBuiltins.TruncateForMessage(pattern) + "/" + RegExpBuiltins.TruncateForMessage(flags) + ": " + error);

        Next();
        return Finish(new RegExpLiteral { Pattern = pattern, Flags = flags }, start);
    }

    /// <summary>Validates the flags and the pattern of a regular expression (the early errors of RegularExpressionLiteral); returns the error message, or null.</summary>
    internal static string? ValidateRegularExpression(string pattern, string flags)
    {
        if (!RegExpFlagsExtensions.TryParse(flags, out var parsedFlags))
            return "Invalid flags";

        var key = (pattern, flags);
        if (RegExpValidationCache.TryGetValue(key, out var cached))
            return cached;

        // A pattern nested too deeply to be parsed on the stack is not validated here: the RegExp constructor reports
        // the error at runtime
        string? result = null;
        if (!RegExpParser.TryParse(pattern, parsedFlags, out _, out var error) && error is not RegExpParser.TooLargeMessage)
        {
            result = error;
        }

        var weight = (long)pattern.Length + ValidationCacheEntryOverhead;
        if (weight > MaxValidationCacheEntryWeight)
            return result;

        if (Interlocked.Add(ref s_validationCacheWeight, (int)weight) > MaxValidationCacheWeight)
        {
            Interlocked.Exchange(ref s_validationCacheWeight, (int)weight);
            RegExpValidationCache.Clear();
        }

        RegExpValidationCache.TryAdd(key, result);
        return result;
    }
}
