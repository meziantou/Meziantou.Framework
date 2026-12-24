using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// The layers of the scans of a document: a scan that several pages paint (a background, a letterhead) is split once, and
/// its placements paint the same images.
/// </summary>
internal sealed class ScanLayerCache(PdfScanCompressionOptions options)
{
    private readonly Dictionary<PdfStream, Entry> _entries = new(ReferenceEqualityComparer.Instance);

    public PdfScanCompressionOptions Options { get; } = options;

    /// <summary>Gets the images that replace a placement of a scan: the background, then the foreground.</summary>
    /// <param name="occurrence">The placement of an image XObject.</param>
    /// <returns>The images, or <see langword="null"/> when the scan stays: it has no text, or the images are not smaller.</returns>
    public PdfImage[]? GetLayers(PdfImageOccurrence occurrence)
    {
        // The resolution of the scan, from the size of its pixels on the page
        var matrix = occurrence.Matrix;
        var width = Math.Sqrt((matrix.A * matrix.A) + (matrix.B * matrix.B));
        var height = Math.Sqrt((matrix.C * matrix.C) + (matrix.D * matrix.D));
        if (!(width > 0) || !(height > 0))
            return null;

        var stream = occurrence.Stream!;
        if (!_entries.TryGetValue(stream, out var entry))
        {
            entry = new Entry();
            _entries.Add(stream, entry);
        }

        // The size of the image, which its data can contradict: the decoded one is not known without decoding again
        var resolution = Math.Max(occurrence.Width / width, occurrence.Height / height) * 72;
        var key = Math.Round(Math.Min(resolution, int.MaxValue), MidpointRounding.AwayFromZero);
        if (entry.Layers.TryGetValue(key, out var layers))
            return layers;

        layers = Create(occurrence, entry, width, height);
        entry.Layers.Add(key, layers);
        return layers;
    }

    private PdfImage[]? Create(PdfImageOccurrence occurrence, Entry entry, double width, double height)
    {
        using var decoded = entry.IsUnreadable ? null : occurrence.Decode();
        if (decoded is null)
        {
            entry.IsUnreadable = true;
            return null;
        }

        var resolution = Math.Max(decoded.Width / width, decoded.Height / height) * 72;
        if (ScanCompressor.Split(decoded, resolution, Options) is not { } layers)
            return null;

        // The images of all the resolutions together replace one image: they must be smaller than it. The placement paints
        // those of another resolution otherwise.
        if (entry.Size + layers.Size >= occurrence.EncodedData.Length)
            return entry.Layers.Values.FirstOrDefault(item => item is not null);

        entry.Size += layers.Size;
        return [layers.Background, layers.Foreground];
    }

    private sealed class Entry
    {
        /// <summary>Gets the images of each resolution, or <see langword="null"/> when the scan stays.</summary>
        public Dictionary<double, PdfImage[]?> Layers { get; } = [];

        /// <summary>Gets or sets the size of the data of the images of all the resolutions.</summary>
        public long Size { get; set; }

        public bool IsUnreadable { get; set; }
    }
}
