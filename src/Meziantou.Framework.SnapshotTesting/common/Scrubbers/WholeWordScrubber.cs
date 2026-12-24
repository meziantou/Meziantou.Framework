#if MEZIANTOU_INLINE_SNAPSHOT_TESTING
namespace Meziantou.Framework.InlineSnapshotTesting;
#else
namespace Meziantou.Framework.SnapshotTesting;
#endif

/// <summary>
/// Replaces the occurrences of a value that form a whole word. The value contains no line break, so no occurrence spans
/// two lines, and a line break is a word boundary: replacing in the whole text gives the result of replacing in each line,
/// without a string per line.
/// </summary>
internal sealed class WholeWordScrubber : Scrubber
{
    private readonly string _value;
    private readonly string _replacement;

    public WholeWordScrubber(string value, string replacement)
    {
        _value = value;
        _replacement = replacement;
    }

    public override string Scrub(string text) => ScrubberUtilities.ReplaceWholeWord(text, _value, _replacement);
}
