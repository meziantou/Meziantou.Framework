using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// The decoded pixels of the images of a page (a top-level browsing context and its descendants), whose total size is limited
/// by <see cref="RenderingBackend.MaxImageBytesPerPage"/>. Each <see cref="PaintImage"/> keeps its own pixels; the cache counts
/// them, and releases the ones used least recently when an image does not fit: they are decoded again when they are needed.
/// </summary>
/// <remarks>
/// The images used by the rendering in progress (<see cref="BeginRendering"/>: a screenshot, a printed page, a PDF document) are
/// not released, as decoding them again for each drawing would not end: an image that does not fit with them is not decoded.
/// Which images are drawn does not depend on the garbage collector.
/// </remarks>
internal sealed class DecodedImageCache
{
    private readonly Lock _lock = new();
    private readonly List<Entry> _entries = [];

    /// <summary>The number of entries from which the ones whose image was collected are removed.</summary>
    private int _pruneThreshold = 64;
    private long _bytes;

    // The time of the uses of the images: incremented by each use
    private long _clock;
    private int _renderingCount;
    private long _renderingStart;

    /// <summary>The size of the decoded images, including the ones that were collected and that are not removed yet.</summary>
    internal long ByteCount
    {
        get
        {
            lock (_lock)
                return _bytes;
        }
    }

    /// <summary>Starts a rendering: the images it uses are kept until the result is disposed.</summary>
    public Rendering BeginRendering()
    {
        lock (_lock)
        {
            if (_renderingCount++ == 0)
            {
                _renderingStart = ++_clock;
            }
        }

        return new Rendering(this);
    }

    private void EndRendering()
    {
        lock (_lock)
            _renderingCount--;
    }

    /// <summary>
    /// Counts an image that is about to be decoded, and releases other images when it does not fit. Returns null when it
    /// cannot be decoded within the limit. The image is not released before <see cref="Complete"/> is called.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="bytes">The size of its pixels.</param>
    /// <param name="maxBytes">The largest size of the images of the page.</param>
    public Entry? TryReserve(PaintImage image, long bytes, long maxBytes)
    {
        lock (_lock)
        {
            if (bytes > maxBytes)
                return null;

            if (_bytes > maxBytes - bytes && !TryRelease(maxBytes - bytes))
                return null;

            if (_entries.Count >= _pruneThreshold)
            {
                RemoveCollectedImages();
                _pruneThreshold = Math.Max(64, _entries.Count * 2);
            }

            var entry = new Entry(image, bytes) { LastUse = ++_clock, IsDecoding = true };
            _entries.Add(entry);
            _bytes += bytes;
            return entry;
        }
    }

    /// <summary>The image of an entry is decoded: its pixels can be released from now on.</summary>
    public void Complete(Entry entry)
    {
        lock (_lock)
            entry.IsDecoding = false;
    }

    /// <summary>Records that the pixels of an image are used.</summary>
    public void Use(Entry entry)
    {
        lock (_lock)
            entry.LastUse = ++_clock;
    }

    /// <summary>Removes an image that has no decoded pixels anymore.</summary>
    public void Remove(Entry entry)
    {
        lock (_lock)
        {
            if (_entries.Remove(entry))
            {
                _bytes -= entry.ByteCount;
            }
        }
    }

    /// <summary>Releases images, the ones used least recently first, until the others fit in a size. Nothing is released when they cannot fit.</summary>
    private bool TryRelease(long maxBytes)
    {
        RemoveCollectedImages();
        if (_bytes <= maxBytes)
            return true;

        var candidates = new List<Entry>();
        var releasable = 0L;
        foreach (var entry in _entries)
        {
            if (!entry.IsDecoding && (_renderingCount == 0 || entry.LastUse < _renderingStart))
            {
                candidates.Add(entry);
                releasable += entry.ByteCount;
            }
        }

        if (_bytes - releasable > maxBytes)
            return false;

        candidates.Sort(static (x, y) => x.LastUse.CompareTo(y.LastUse));
        foreach (var entry in candidates)
        {
            if (_bytes <= maxBytes)
                break;

            if (entry.Image.TryGetTarget(out var image))
            {
                image.ReleaseDecodedPixels(entry);
            }

            entry.IsReleased = true;
            _bytes -= entry.ByteCount;
        }

        _entries.RemoveAll(static entry => entry.IsReleased);
        return true;
    }

    private void RemoveCollectedImages()
    {
        foreach (var entry in _entries)
        {
            if (!entry.Image.TryGetTarget(out _))
            {
                entry.IsReleased = true;
                _bytes -= entry.ByteCount;
            }
        }

        _entries.RemoveAll(static entry => entry.IsReleased);
    }

    /// <summary>The decoded pixels of an image. The image can be collected.</summary>
    internal sealed class Entry(PaintImage image, long byteCount)
    {
        public WeakReference<PaintImage> Image { get; } = new(image);

        public long ByteCount { get; } = byteCount;

        public long LastUse { get; set; }

        public bool IsDecoding { get; set; }

        public bool IsReleased { get; set; }
    }

    /// <summary>A rendering in progress (see <see cref="BeginRendering"/>).</summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly struct Rendering(DecodedImageCache? cache) : IDisposable
    {
        public void Dispose() => cache?.EndRendering();
    }
}
