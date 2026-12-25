using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Om;

/// <summary>
/// Releases the images fetched for the computed values of a document that no rendered element uses anymore (e.g. a script that
/// sets another <c>data:</c> URL at each frame): when the images kept exceed a limit, all the elements are examined to know the
/// images they use, and the other ones are forgotten. A released image is fetched again when an element uses it again.
/// </summary>
internal sealed class CssImageUsage
{
    /// <summary>The minimum number of images from which the unused ones are released.</summary>
    internal const int MinCount = 1000;

    /// <summary>The minimum number of encoded bytes from which the unused images are released.</summary>
    internal const long MinSize = 64 * 1024 * 1024;

    // The limits are twice what the last release kept, so that the elements are not all examined at each frame when the images are used
    private long _maxCount = MinCount;
    private long _maxSize = MinSize;

    /// <summary>The images used by the elements examined so far, while they are collected, or null.</summary>
    public HashSet<(string Url, CssRequestModifiers Modifiers)>? Used { get; set; }

    /// <summary>Whether the images fetched for a document exceed the limits.</summary>
    public bool ExceedsLimits(Document document) => document.CssImageNaturalSizes?.Count > _maxCount || document.CssPaintImagesSize > _maxSize;

    /// <summary>Releases the images that are not in <see cref="Used"/>, once all the elements are examined.</summary>
    public void ReleaseUnusedImages(Document document, HashSet<(string Url, bool Cors, CssRequestModifiers Modifiers)> fetchedImages)
    {
        if (Used is not { } used)
            return;

        Used = null;
        if (document.CssImageNaturalSizes is { } sizes)
        {
            // (the images that are being fetched have no size yet: they are kept)
            fetchedImages.RemoveWhere(image => sizes.ContainsKey((image.Url, image.Modifiers)) && !used.Contains((image.Url, image.Modifiers)));
            foreach (var key in sizes.Keys)
            {
                if (used.Contains(key))
                    continue;

                sizes.Remove(key);
                if (document.CssPaintImages is { } images && images.Remove(key, out var image))
                {
                    document.CssPaintImagesSize -= image.Data.Length;
                }
            }

            _maxCount = Math.Max(MinCount, 2L * sizes.Count);
        }

        _maxSize = Math.Max(MinSize, 2 * document.CssPaintImagesSize);
    }
}
