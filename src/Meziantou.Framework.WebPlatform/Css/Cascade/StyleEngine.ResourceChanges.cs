using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

// The changes recorded for the fetch of the images of the computed values (see StyleResourceChanges and CssImageFetching)
internal sealed partial class StyleEngine
{
    /// <summary>The elements whose computed values may reference other images since the images were last looked for (see <see cref="CssImageFetching.FetchUsedImages"/>).</summary>
    internal StyleResourceChanges ResourceChanges { get; } = new();
}
