using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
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
        var key = new Variant(occurrence.InheritedColorSpace, Math.Round(Math.Min(resolution, int.MaxValue), MidpointRounding.AwayFromZero));
        if (entry.Layers.TryGetValue(key, out var layers))
            return layers;

        layers = Create(occurrence, entry, key, width, height);
        entry.Layers.Add(key, layers);
        return layers;
    }

    private PdfImage[]? Create(PdfImageOccurrence occurrence, Entry entry, Variant variant, double width, double height)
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
        // those of another resolution otherwise, which have the same colors.
        if (entry.Size + layers.Size >= occurrence.EncodedData.Length)
            return entry.Layers.FirstOrDefault(item => item.Value is not null && item.Key.HasSameColors(variant)).Value;

        entry.Size += layers.Size;
        return [layers.Background, layers.Foreground];
    }

    /// <summary>What the layers of a scan depend on: its colors, and its resolution on the page.</summary>
    private readonly struct Variant(PdfObject? colorSpace, double resolution) : IEquatable<Variant>
    {
        private readonly PdfObject? _colorSpace = colorSpace;
        private readonly double _resolution = resolution;

        public bool HasSameColors(Variant other) => ReferenceEquals(_colorSpace, other._colorSpace);

        public bool Equals(Variant other) => HasSameColors(other) && _resolution.Equals(other._resolution);

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is Variant other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_colorSpace is null ? 0 : RuntimeHelpers.GetHashCode(_colorSpace), _resolution);
    }

    private sealed class Entry
    {
        /// <summary>Gets the images of each variant, or <see langword="null"/> when the scan stays.</summary>
        public Dictionary<Variant, PdfImage[]?> Layers { get; } = [];

        /// <summary>Gets or sets the size of the data of the images of all the variants.</summary>
        public long Size { get; set; }

        public bool IsUnreadable { get; set; }
    }
}
