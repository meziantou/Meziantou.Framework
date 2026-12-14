using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Css.TypedOm;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the <c>inset</c> sequence of <c>ViewTimelineOptions</c>: each line of the input is a string item of the
/// sequence. The items are <c>CSSKeywordish</c> (https://github.com/w3c/csswg-drafts/issues/11477), so a string item behaves
/// as a <c>CSSKeywordValue</c> of the same text: the sequence is accepted when it has one or two items that are the keyword
/// <c>auto</c> (ASCII case-insensitive), and the timeline then has the offsets of the auto insets; a string is never parsed as
/// a length.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ViewTimelineInsetMaxLength = 256;

    // The subject is at 300px in a 100px high scrollport: the cover range is [200px, 400px] with the auto insets
    private const string ViewTimelineInsetDocumentMarkup = """
        <!DOCTYPE html><style>body { margin: 0 }</style>
        <div id=scroller style='width: 100px; height: 100px; overflow: hidden'>
          <div style='height: 300px'></div>
          <div id=subject style='height: 100px'></div>
          <div style='height: 300px'></div>
        </div>
        """;

    /// <summary>The tokens of the target: the keyword, its case variants, the separator of the items and lengths.</summary>
    private static string[] ViewTimelineInsetTokens => ["auto", "AUTO", "Auto", "\n", "10px", "%", "calc(", ")", " "];

    /// <summary>Creates view timelines whose inset sequence has the lines of the input as string or keyword items, and checks that they agree.</summary>
    public static void ViewTimelineInset(string input)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => ViewTimelineInsetDocumentMarkup);
        context.EventLoop.RunUntilIdle();
        var subject = document.GetElementById("subject")!;
        var auto = new ViewTimeline(new ViewTimelineOptions { Subject = subject });

        var items = input.Split('\n');
        var expectedAccepted = items.Length is 1 or 2 && Array.TrueForAll(items, IsAsciiAuto);
        var timeline = TryCreateViewTimeline(subject, items);
        FuzzAssert.Equal(expectedAccepted, timeline is not null, $"The acceptance of the inset {FuzzAssert.Format(input)} is not the one of the auto keyword");
        if (timeline is not null)
        {
            AssertSameViewTimelineOffsets(auto, timeline, input);
        }

        // A string item is a CSSKeywordValue of the same text (an empty keyword is invalid)
        if (Array.TrueForAll(items, item => item.Length > 0))
        {
            var keywords = TryCreateViewTimeline(subject, Array.ConvertAll(items, item => (object)new CssKeywordValue(item)));
            FuzzAssert.Equal(timeline is not null, keywords is not null, $"The strings and the keywords of the inset {FuzzAssert.Format(input)} are not accepted alike");
            if (timeline is not null && keywords is not null)
            {
                AssertSameViewTimelineOffsets(timeline, keywords, input);
            }
        }

        // A string item after a length is the end inset
        if (items.Length == 1)
        {
            var mixed = TryCreateViewTimeline(subject, [new CssUnitValue(10, "px"), input]);
            FuzzAssert.Equal(expectedAccepted, mixed is not null, $"The acceptance of the end inset {FuzzAssert.Format(input)} is not the one of the auto keyword");
            if (mixed is not null)
            {
                var expected = new ViewTimeline(new ViewTimelineOptions { Subject = subject, Inset = new object[] { new CssUnitValue(10, "px"), new CssKeywordValue("auto") } });
                AssertSameViewTimelineOffsets(expected, mixed, input);
            }
        }
    }

    private static ViewTimeline? TryCreateViewTimeline(Element subject, object[] inset)
    {
        try
        {
            return new ViewTimeline(new ViewTimelineOptions { Subject = subject, Inset = inset });
        }
        catch (TypeErrorException)
        {
            return null;
        }
    }

    private static void AssertSameViewTimelineOffsets(ViewTimeline expected, ViewTimeline actual, string input)
    {
        FuzzAssert.Equal(((CssUnitValue)expected.StartOffset).Value, ((CssUnitValue)actual.StartOffset).Value, $"The start offset of the inset {FuzzAssert.Format(input)} differs");
        FuzzAssert.Equal(((CssUnitValue)expected.EndOffset).Value, ((CssUnitValue)actual.EndOffset).Value, $"The end offset of the inset {FuzzAssert.Format(input)} differs");
    }

    /// <summary>Whether a value is the keyword auto, compared ASCII case-insensitively (a non-ASCII character never matches).</summary>
    private static bool IsAsciiAuto(string value) => Ascii.EqualsIgnoreCase(value, "auto");

    private static IEnumerable<(string Name, byte[] Data)> GetViewTimelineInsetSeeds()
    {
        // The items of the unit tests (ScrollTimelineTests.ViewTimeline_InsetSequenceAcceptsKeywordStrings) and of
        // scroll-animations/view-timelines/view-timeline-inset.html
        string[] values = ["auto", "auto\nAUTO", "Auto", "auto\nauto\nauto", "10px", "", "auto ", "\nauto", "none", "autö"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("view-timeline-inset-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
