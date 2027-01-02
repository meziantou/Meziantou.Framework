using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the collections of the CSS Custom Highlight API (https://drafts.csswg.org/css-highlight-api-1/), which behave as a
/// JavaScript Set and Map. Each byte is an operation (the two high bits) on one of the 64 items: add it, delete it, delete 32 items
/// from it, or, by the low bits, clear the collections, or restart or advance one of the two enumerations in progress. The collections
/// are compared with a list whose deleted entries stay in place.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HighlightItemCount = 64;

    private static readonly Lazy<(AbstractRange[] Ranges, string[] Names)> HighlightItems = new(() =>
    {
        var document = HtmlDocumentParser.ParseDocument("");
        return ([.. Enumerable.Range(0, HighlightItemCount).Select(_ => document.CreateRange())], [.. Enumerable.Range(0, HighlightItemCount).Select(i => "name" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))]);
    });

    [FuzzTarget("webplatform-highlight-collections", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetHighlightCollectionsSeeds))]
    internal static void HighlightCollections(ReadOnlySpan<byte> data)
    {
        var (ranges, names) = HighlightItems.Value;
        var highlight = new Highlight();
        var registry = HtmlDocumentParser.ParseDocument("").Highlights;
        var model = new List<(int Item, Highlight? Value)>();
        HighlightCursor[] cursors = [new(highlight, registry), new(highlight, registry)];
        foreach (var operation in data)
        {
            var item = operation & 0x3F;
            switch (operation >> 6)
            {
                case 0:
                    var value = new Highlight();
                    highlight.Add(ranges[item]);
                    registry.Set(names[item], value);
                    var index = model.FindIndex(entry => entry.Item == item && entry.Value is not null);
                    if (index < 0)
                    {
                        model.Add((item, value));
                    }
                    else
                    {
                        model[index] = (item, value);
                    }

                    break;

                case 1:
                    Delete(item);
                    break;

                case 2:
                    for (var i = 0; i < HighlightItemCount / 2; i++)
                    {
                        Delete((item + i) % HighlightItemCount);
                    }

                    break;

                default:
                    var cursor = cursors[item & 1];
                    if (item >> 1 == 0)
                    {
                        highlight.Clear();
                        registry.Clear();
                        for (var i = 0; i < model.Count; i++)
                        {
                            model[i] = (model[i].Item, null);
                        }
                    }
                    else if (item >> 1 == 1)
                    {
                        cursors[item & 1] = new(highlight, registry);
                    }
                    else
                    {
                        for (var i = 0; i < item >> 2; i++)
                        {
                            MoveNext(cursor);
                        }
                    }

                    break;
            }

            var count = model.Count(entry => entry.Value is not null);
            FuzzAssert.Equal(count, highlight.Count, "The number of ranges is not the expected one");
            FuzzAssert.Equal(count, registry.Count, "The number of highlights is not the expected one");
        }

        // The enumerations in progress see the remaining entries, then the new enumerations see all of them
        foreach (var cursor in (ReadOnlySpan<HighlightCursor>)[.. cursors, new(highlight, registry)])
        {
            while (MoveNext(cursor))
            {
            }
        }

        void Delete(int item)
        {
            var index = model.FindIndex(entry => entry.Item == item && entry.Value is not null);
            FuzzAssert.Equal(index >= 0, highlight.Has(ranges[item]), "Has() does not return the expected value for a range");
            FuzzAssert.Equal(index >= 0 ? model[index].Value : null, registry.Get(names[item]), "Get() does not return the expected highlight");
            FuzzAssert.Equal(index >= 0, highlight.Delete(ranges[item]), "Delete() does not return the expected value for a range");
            FuzzAssert.Equal(index >= 0, registry.Delete(names[item]), "Delete() does not return the expected value for a name");
            if (index >= 0)
            {
                model[index] = (item, null);
            }
        }

        bool MoveNext(HighlightCursor cursor)
        {
            // An enumeration that ended stays at the end, as the one of an iterator method
            if (cursor.IsCompleted)
                return false;

            while (cursor.Index < model.Count && model[cursor.Index].Value is null)
            {
                cursor.Index++;
            }

            cursor.IsCompleted = cursor.Index >= model.Count;
            FuzzAssert.Equal(!cursor.IsCompleted, cursor.Ranges.MoveNext(), "The enumeration of the ranges does not end at the expected entry");
            FuzzAssert.Equal(!cursor.IsCompleted, cursor.Highlights.MoveNext(), "The enumeration of the highlights does not end at the expected entry");
            if (cursor.IsCompleted)
                return false;

            var (item, value) = model[cursor.Index];
            cursor.Index++;
            FuzzAssert.True(ReferenceEquals(ranges[item], cursor.Ranges.Current), "The range is not the expected one");
            FuzzAssert.Equal(names[item], cursor.Highlights.Current.Key, "The name is not the expected one");
            FuzzAssert.True(ReferenceEquals(value, cursor.Highlights.Current.Value), "The highlight is not the expected one");
            return true;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHighlightCollectionsSeeds()
    {
        const byte Clear = 0xC0;
        const byte RestartFirst = 0xC2;
        const byte AdvanceFirst = 0xC4;
        const byte AdvanceSecond = 0xC5;
        const byte AdvanceSecondMore = 0xFD;
        byte[] items = [.. Enumerable.Range(0, 40).Select(i => (byte)i)];
        yield return ("empty", []);
        yield return ("clear", [.. items, AdvanceFirst, Clear, 1, AdvanceFirst]);
        yield return ("delete-before", [.. items, AdvanceSecondMore, 0x80, 0, AdvanceSecond]);
        yield return ("delete-after", [.. items, AdvanceFirst, 0x80 | 8, 9, AdvanceFirst]);
        yield return ("delete-each", [.. items, AdvanceFirst, .. items.Select(i => (byte)(0x40 | i)), .. items]);
        yield return ("replace", [.. items, AdvanceFirst, 5, 39, RestartFirst, 3, 0x45, 5]);
    }

    private sealed class HighlightCursor(Highlight highlight, HighlightRegistry registry)
    {
        public IEnumerator<AbstractRange> Ranges { get; } = highlight.GetEnumerator();

        public IEnumerator<KeyValuePair<string, Highlight>> Highlights { get; } = registry.GetEnumerator();

        public int Index { get; set; }

        public bool IsCompleted { get; set; }
    }
}
