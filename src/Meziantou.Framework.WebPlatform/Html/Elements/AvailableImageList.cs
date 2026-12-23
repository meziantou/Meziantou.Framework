using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The list of available images of a document (https://html.spec.whatwg.org/multipage/images.html#list-of-available-images):
/// an image that was loaded is used again without being fetched, synchronously. "User agents may also remove images from such
/// lists at any time": the memory of the list does not depend on the number of images the document loaded.
/// </summary>
/// <remarks>
/// <para>
/// The images in use (by an element, a display list...) are in the list, which has a weak reference to them. The encoded bytes
/// of the images used most recently are also kept, up to <see cref="MaxRetainedBytes"/>, so that an image comes back
/// synchronously when nothing displays it anymore. The decoded pixels are never kept by the list: such an image is decoded
/// again when it is painted.
/// </para>
/// <para>
/// The image of a <c>blob:</c> URL is available until the URL is revoked, as in Chromium.
/// </para>
/// </remarks>
internal sealed class AvailableImageList(Document document)
{
    /// <summary>The size of the encoded images kept by the list when nothing else uses them, in bytes.</summary>
    public const long MaxRetainedBytes = 16 * 1024 * 1024;

    /// <summary>The estimated size of an entry, added to the length of its URL and of its data.</summary>
    private const long EntryOverhead = 1024;

    private readonly Dictionary<AvailableImageKey, Entry> _entries = [];

    /// <summary>The entries that keep the encoded bytes of their image, the one used most recently first.</summary>
    private readonly LinkedList<Entry> _retained = new();
    private long _retainedBytes;

    /// <summary>The number of entries from which the ones whose image was collected are removed.</summary>
    private int _pruneThreshold = 64;

    /// <summary>The number of entries of the list, including the ones whose image was collected and that are not removed yet.</summary>
    internal int Count => _entries.Count;

    /// <summary>Returns an image of the list, which becomes the image used most recently.</summary>
    public bool TryGetValue(AvailableImageKey key, [NotNullWhen(true)] out AvailableImage? availableImage)
    {
        availableImage = null;
        if (!_entries.TryGetValue(key, out var entry))
            return false;

        if (IsRevokedBlobUrl(key.Url))
        {
            Remove(entry);
            return false;
        }

        if (!entry.Image.TryGetTarget(out var image))
        {
            if (entry.Encoded is null)
            {
                Remove(entry);
                return false;
            }

            image = entry.Encoded.CreateWithoutDecodedPixels();
            entry.Image.SetTarget(image);
        }

        entry.Encoded ??= image.CreateWithoutDecodedPixels();
        Retain(entry);
        availableImage = new AvailableImage(entry.NaturalSize, image, entry.ContentLength, entry.IsCorsSameOrigin);
        return true;
    }

    /// <summary>Adds an image that was loaded, or replaces the one of the same key.</summary>
    public void Add(AvailableImageKey key, AvailableImage availableImage)
    {
        if (_entries.TryGetValue(key, out var previous))
        {
            Remove(previous);
        }

        // A URL that was revoked while its image was being loaded
        if (IsRevokedBlobUrl(key.Url))
            return;

        var image = availableImage.Image;
        var entry = new Entry(key, availableImage, new WeakReference<PaintImage>(image))
        {
            Encoded = image.CreateWithoutDecodedPixels(),
            Size = EntryOverhead + (2L * key.Url.Length) + image.Data.Length,
        };
        _entries.Add(key, entry);
        Retain(entry);
        Prune();
    }

    /// <summary>Removes the images of a URL (e.g. a <c>blob:</c> URL that is revoked).</summary>
    public void Remove(string url)
    {
        var origin = document.SerializeOrigin();
        for (var corsState = 0; corsState <= 2; corsState++)
        {
            if (_entries.TryGetValue(new AvailableImageKey(url, corsState, corsState == 0 ? null : origin), out var entry))
            {
                Remove(entry);
            }
        }
    }

    private bool IsRevokedBlobUrl(string url)
        => url.StartsWith("blob:", StringComparison.Ordinal) && (UrlParser.Parse(url, baseUrl: null) is not { } record || BlobUrlStore.Get(document).Resolve(record) is null);

    /// <summary>Keeps the encoded image of an entry, and releases the ones used least recently when the list is too large (the last one is always kept).</summary>
    private void Retain(Entry entry)
    {
        if (entry.Node is { } node)
        {
            if (!ReferenceEquals(_retained.First, node))
            {
                _retained.Remove(node);
                _retained.AddFirst(node);
            }

            return;
        }

        entry.Node = _retained.AddFirst(entry);
        _retainedBytes += entry.Size;
        while (_retainedBytes > MaxRetainedBytes && _retained.Count > 1)
        {
            Release(_retained.Last!.Value);
        }
    }

    private void Release(Entry entry)
    {
        if (entry.Node is not { } node)
            return;

        _retained.Remove(node);
        _retainedBytes -= entry.Size;
        entry.Node = null;
        entry.Encoded = null;
    }

    private void Remove(Entry entry)
    {
        Release(entry);
        _entries.Remove(entry.Key);
    }

    /// <summary>Removes the entries whose image was collected, each time the number of entries doubles.</summary>
    private void Prune()
    {
        if (_entries.Count < _pruneThreshold)
            return;

        foreach (var entry in _entries.Values)
        {
            if (entry.Encoded is null && !entry.Image.TryGetTarget(out _))
            {
                _entries.Remove(entry.Key);
            }
        }

        _pruneThreshold = Math.Max(64, _entries.Count * 2);
    }

    private sealed class Entry(AvailableImageKey key, AvailableImage availableImage, WeakReference<PaintImage> image)
    {
        public AvailableImageKey Key { get; } = key;

        public ImageNaturalSize NaturalSize { get; } = availableImage.NaturalSize;

        public long ContentLength { get; } = availableImage.ContentLength;

        public bool IsCorsSameOrigin { get; } = availableImage.IsCorsSameOrigin;

        /// <summary>The image given to the elements that use it.</summary>
        public WeakReference<PaintImage> Image { get; } = image;

        /// <summary>An image with the same encoded bytes that is never painted, or null when the bytes are not retained.</summary>
        public PaintImage? Encoded { get; set; }

        public long Size { get; init; }

        /// <summary>The node of the entry in the list of the retained entries, or null.</summary>
        public LinkedListNode<Entry>? Node { get; set; }
    }
}

/// <summary>
/// The key of an image in the list of available images (https://html.spec.whatwg.org/multipage/images.html#list-of-available-images):
/// its URL, the state of the crossorigin attribute (0 no CORS, 1 anonymous, 2 use credentials) and, when it is a CORS
/// request, the origin of the document.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct AvailableImageKey(string Url, int CorsState, string? Origin);

/// <summary>
/// An image of the list of available images: its natural size, the image the painting draws, the length of its data (for
/// the paint timing), and whether its response is CORS-same-origin.
/// </summary>
internal sealed record AvailableImage(ImageNaturalSize NaturalSize, PaintImage Image, long ContentLength, bool IsCorsSameOrigin);
