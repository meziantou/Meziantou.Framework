using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.StronglyTypedId.Fuzz;

/// <summary>The checks of the IDs that parse a span of characters: all of them, except the ones that wrap an ObjectId.</summary>
internal sealed class SpanIdChecks<T> : IdChecks<T>
    where T : notnull, IStronglyTypedId, IEquatable<T>, ISpanParsable<T>, IUtf8SpanParsable<T>, ISpanFormattable, IUtf8SpanFormattable
{
    protected override void CheckSpanParse(string text, bool expectedSucceeded, T? expected)
    {
        var succeeded = T.TryParse(text.AsSpan(), provider: null, out var actual);
        FuzzAssert.Equal(expectedSucceeded, succeeded, $"The span TryParse of {Name} disagrees on {FuzzAssert.Format(text)}");
        FuzzAssert.Equal(expected, actual, $"The span TryParse of {Name} returns another value for {FuzzAssert.Format(text)}");
        CheckParse(text, expectedSucceeded, expected, () => T.Parse(text.AsSpan(), provider: null), "The span Parse");
    }
}
