using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Text;

/// <summary>
/// The decoders of the fonts of a document, shared by the extraction of its pages: the pages that use the same font
/// parse its ToUnicode CMap and its widths once.
/// </summary>
/// <remarks>
/// The objects of a document can change: the objects the decoders are read from (the font dictionary and what it refers
/// to) are tracked, and the decoders are created again when one of them changed (<see cref="PdfObjectChangeTracker"/>).
/// The cache has a scope of its own: the changes of the rest of the document, such as the ones an editor makes while it
/// reads the text, do not empty it.
/// </remarks>
internal sealed class TextDecoderCache(PdfIndirectObjectCollection objects)
{
    private const int MaxFonts = 256;
    private const int MaxTrackedObjects = 1 << 22;

    // The size of what the decoders share, about 128 MiB
    private const long MaxWeight = 128L * 1024 * 1024 / DerivedObjectCache.BytesPerUnit;

    // The glyphs a page reserves at most: a page with more grows its list as before
    private const int MaxGlyphCapacityHint = 1 << 20;

    // The entries that refer to the other objects the decoders read
    private static readonly HashSet<PdfName> TrackedKeys =
    [
        PdfNames.DescendantFonts, PdfNames.FontDescriptor, PdfName.Create("CIDSystemInfo"), PdfNames.Encoding, PdfNames.Differences, PdfNames.ToUnicode, PdfName.Create("UseCMap"),
        PdfNames.Widths, PdfNames.W, PdfNames.W2, PdfNames.DW2, PdfNames.FontMatrix, PdfNames.FontBBox, PdfNames.Filter, PdfNames.DecodeParms, PdfNames.DP,
    ];

    private readonly Dictionary<PdfDictionary, PdfFontDecoder> _decoders = new(ReferenceEqualityComparer.Instance);
    private readonly DerivedObjectCache _derivedObjects = new();
    private readonly HashSet<PdfObject> _tracked = new(ReferenceEqualityComparer.Instance);
    private readonly byte _scope = PdfObjectChangeTracker.CreateScope();
    private long _version;

    // The version of the document, when a reference gives a value that is not tracked (a name, a number, nothing)
    private long? _documentVersion;

    /// <summary>Gets a number that changes when the cache is emptied: the decoders it returned before are not kept.</summary>
    public int Generation { get; private set; }

    /// <summary>
    /// Gets the count of glyphs the extraction of a page reserves: the largest count a page of the document has had,
    /// bounded, so that the list of glyphs of the next page does not grow by doubling from a small array.
    /// </summary>
    public int GlyphCapacityHint { get; private set; }

    /// <summary>Records the count of glyphs of a page whose text was extracted.</summary>
    public void RecordGlyphCount(int count)
    {
        if (count > GlyphCapacityHint)
        {
            GlyphCapacityHint = Math.Min(count, MaxGlyphCapacityHint);
        }
    }

    /// <summary>Gets the decoder of a font.</summary>
    public PdfFontDecoder Get(PdfDictionary font) => Get(font, out _);

    /// <summary>Gets the decoder of a font.</summary>
    /// <param name="font">The font dictionary.</param>
    /// <param name="weight">The size of what was read for the decoder, in units of <see cref="DerivedObjectCache.BytesPerUnit"/>.</param>
    public PdfFontDecoder Get(PdfDictionary font, out long weight)
    {
        weight = 0;
        var version = PdfObjectChangeTracker.GetVersion(_scope);
        if (version != _version || (_documentVersion is { } documentVersion && documentVersion != objects.TrackedVersion))
        {
            Clear();
            _version = version;
        }
        else if (_decoders.TryGetValue(font, out var decoder))
        {
            return decoder;
        }

        if (_derivedObjects.Weight > MaxWeight || _tracked.Count > MaxTrackedObjects)
        {
            Clear();
        }
        else if (_decoders.Count >= MaxFonts)
        {
            // What the decoders share is kept: the next fonts can use it
            _decoders.Clear();
            Generation++;
        }

        Track(font);
        var previousWeight = _derivedObjects.Weight;
        var result = PdfFontDecoder.Create(font, _derivedObjects);
        weight = _derivedObjects.Weight - previousWeight;
        _decoders[font] = result;
        return result;
    }

    private void Clear()
    {
        _decoders.Clear();
        _derivedObjects.Clear();
        _tracked.Clear();
        _documentVersion = null;
        Generation++;
    }

    /// <summary>Tracks the changes of the objects a decoder is read from. The objects that several fonts share are visited once.</summary>
    private void Track(PdfDictionary font)
    {
        var pending = new Stack<PdfObject>();
        pending.Push(font);
        while (pending.TryPop(out var item))
        {
            var value = Resolve(item);
            if (value is not (PdfDictionary or PdfArray or PdfStream))
            {
                if (item is PdfReference)
                {
                    _documentVersion ??= objects.TrackedVersion;
                }

                continue;
            }

            if (!_tracked.Add(value))
                continue;

            if (value is PdfArray array)
            {
                array.Track(_scope);
                foreach (var child in array)
                {
                    if (child is PdfReference or PdfDictionary or PdfArray)
                    {
                        pending.Push(child);
                    }
                }

                continue;
            }

            // The changes of the data of a stream are reported by its dictionary
            var dictionary = value as PdfDictionary ?? ((PdfStream)value).Dictionary;
            dictionary.Track(_scope);
            foreach (var (key, child) in dictionary)
            {
                if (TrackedKeys.Contains(key))
                {
                    pending.Push(child);
                }
            }
        }

        static PdfObject? Resolve(PdfObject item)
        {
            try
            {
                return PdfReference.ResolveIfReference(item);
            }
            catch (PdfException)
            {
                // The decoder has the same error if it needs the object
                return null;
            }
        }
    }
}
