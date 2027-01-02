using Meziantou.Framework.Pdf.Filters;
using Meziantou.Framework.Pdf.Parsing;

namespace Meziantou.Framework.Pdf.Objects;

/// <summary>A stream: a dictionary and a sequence of bytes (ISO 32000-2, 7.3.8). It is mutable and not thread-safe.</summary>
/// <remarks>
/// <para>
/// The data is kept encoded, as the <c>/Filter</c> and <c>/DecodeParms</c> entries of the dictionary describe it.
/// <see cref="GetDecodedData"/> applies the filters. <see cref="SetData(ReadOnlySpan{byte})"/> stores data without filter: the writer
/// compresses it when <see cref="PdfSaveOptions.CompressStreams"/> is set. The writer always writes the
/// <c>/Length</c> entry from the data.
/// </para>
/// <para>A stream is always an indirect object: add it to <see cref="PdfIndirectObjectCollection"/> and refer to it with the reference.</para>
/// </remarks>
public sealed class PdfStream : PdfObject
{
    private ReadOnlyMemory<byte> _encoded;
    private Func<ReadOnlyMemory<byte>>? _pendingData;
    private PdfInputRange? _pendingRange;

    // The data of a stream that is appended to, in a buffer that can be longer
    private byte[]? _appended;
    private int _appendedLength;
    private int _reservedLength;

    /// <summary>Initializes a new instance of the <see cref="PdfStream"/> class with an empty dictionary and no data.</summary>
    public PdfStream()
        : this(new PdfDictionary())
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PdfStream"/> class.</summary>
    /// <param name="dictionary">The dictionary of the stream.</param>
    public PdfStream(PdfDictionary dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        Dictionary = dictionary;
    }

    /// <summary>Initializes a new instance of the <see cref="PdfStream"/> class with data without filter.</summary>
    /// <param name="dictionary">The dictionary of the stream.</param>
    /// <param name="data">The data.</param>
    public PdfStream(PdfDictionary dictionary, ReadOnlySpan<byte> data)
        : this(dictionary)
    {
        SetData(data);
    }

    /// <inheritdoc/>
    public override PdfObjectKind Kind => PdfObjectKind.Stream;

    /// <summary>Gets the dictionary of the stream.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>Gets the data of the stream, encoded with its filters.</summary>
    public ReadOnlyMemory<byte> EncodedData
    {
        get
        {
            LoadPendingData();
            Flush();
            return _encoded;
        }
    }

    /// <summary>Gets the names of the filters of the stream, in the order they are applied to decode it.</summary>
    public IReadOnlyList<PdfName> Filters => PdfFilterPipeline.GetFilterNames(Dictionary);

    /// <summary>Gets a value incremented each time the data changes.</summary>
    internal int DataVersion { get; private set; }

    /// <summary>Gets a value indicating whether the writer may compress the data: it was set without filter by the library or its caller.</summary>
    internal bool IsCompressible { get; private set; }

    /// <summary>
    /// Gets the range of the input of the file the data is read from when it is first used, while it is not read and not
    /// transformed (decrypted): the writer copies it from the input without keeping it in memory.
    /// </summary>
    internal PdfInputRange? PendingRange => _pendingRange;

    /// <summary>Gets or sets the PNG predictor the writer applies to the data before it compresses it (the samples of an image), or <see langword="null"/>.</summary>
    internal PdfPngPredictor? PngPredictor { get; set; }

    /// <summary>Gets or sets the image data of the PNG file the data was decoded from, which the writer can store instead of compressing the data, or <see langword="null"/>.</summary>
    internal PngImageData? PngSource { get; set; }

    /// <summary>Gets or sets the limits the decoding applies (the read options of the document the stream was loaded from).</summary>
    internal PdfDecodeLimits DecodeLimits { get; set; } = PdfDecodeLimits.Default;

    /// <summary>Decodes the data with the filters of the stream.</summary>
    /// <returns>The decoded data. For an image filter (<c>DCTDecode</c>, <c>JPXDecode</c>), the samples of the image converted to 8 bits per component: one byte per pixel of a gray image, three (red, green and blue) otherwise. <see cref="DecodeImageSamples"/> keeps their precision.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not valid for a filter, or a filter is unknown.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">A filter is not supported.</exception>
    /// <exception cref="PdfResourceLimitException">The decoded data exceeds <see cref="PdfReadOptions.MaxDecodedStreamLength"/>.</exception>
    public byte[] GetDecodedData() => PdfFilterPipeline.Decode(this, stopBeforeImageFilters: false, out _);

    /// <summary>Decodes the samples of a JPEG or JPEG 2000 image (a stream whose last filter is <c>DCTDecode</c> or <c>JPXDecode</c>) with their precision.</summary>
    /// <returns>The samples and their layout: 16 bits per component when the image has more than 8, 8 bits per component otherwise.</returns>
    /// <exception cref="InvalidOperationException">The last filter of the stream is neither <c>DCTDecode</c> nor <c>JPXDecode</c>.</exception>
    /// <exception cref="InvalidPdfContentException">The data is not valid for a filter, or a filter is unknown.</exception>
    /// <exception cref="UnsupportedPdfFeatureException">A filter is not supported.</exception>
    /// <exception cref="PdfResourceLimitException">The samples exceed <see cref="PdfReadOptions.MaxDecodedStreamLength"/>.</exception>
    public PdfImageSamples DecodeImageSamples()
    {
        var filters = PdfFilterPipeline.GetFilters(Dictionary);
        var filter = filters.Count > 0 ? filters[^1].Name : null;
        if (filter != PdfNames.DCTDecode && filter != PdfNames.JPXDecode)
            throw new InvalidOperationException("The last filter of the stream is neither DCTDecode nor JPXDecode");

        if (filters.SkipLast(1).Any(item => PdfFilterPipeline.IsImageFilter(item.Name)))
            throw new InvalidPdfContentException("The stream has several image filters");

        var data = PdfFilterPipeline.Decode(this, stopBeforeImageFilters: true, out _);
        return ImageFilters.DecodeSamples(data, filter, DecodeLimits.MaxDecodedStreamLength);
    }

    /// <summary>Replaces the data with data without filter, and removes the <c>/Filter</c> and <c>/DecodeParms</c> entries.</summary>
    /// <param name="data">The data.</param>
    public void SetData(ReadOnlySpan<byte> data)
    {
        Dictionary.Remove(PdfNames.Filter);
        Dictionary.Remove(PdfNames.DecodeParms);
        Dictionary.Remove(PdfNames.DL);
        _appended = null;
        _pendingData = null;
        _pendingRange = null;
        _encoded = data.ToArray();
        IsCompressible = true;
        PngPredictor = null;
        PngSource = null;
        DataVersion++;
        Dictionary[PdfNames.Length] = PdfInteger.Get(_encoded.Length);
    }

    /// <summary>Replaces the data with data already encoded with the filters the dictionary declares.</summary>
    /// <param name="data">The encoded data.</param>
    public void SetEncodedData(ReadOnlySpan<byte> data) => SetData(data.ToArray(), compressible: false);

    /// <summary>Replaces the data with data encoded with one filter, and sets the <c>/Filter</c> and <c>/DecodeParms</c> entries.</summary>
    /// <param name="data">The encoded data.</param>
    /// <param name="filter">The filter that decodes the data, such as <c>FlateDecode</c> or <c>DCTDecode</c>.</param>
    /// <param name="decodeParameters">The parameters of the filter, or <see langword="null"/>.</param>
    public void SetEncodedData(ReadOnlySpan<byte> data, PdfName filter, PdfDictionary? decodeParameters = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        Dictionary[PdfNames.Filter] = filter;
        Dictionary[PdfNames.DecodeParms] = decodeParameters;
        SetData(data.ToArray(), compressible: false);
    }

    internal void SetEncodedData(ReadOnlyMemory<byte> data) => SetData(data, compressible: false);

    /// <summary>Replaces the data without copying it.</summary>
    /// <param name="data">The data, encoded with the filters of the dictionary.</param>
    /// <param name="compressible">Whether the writer may compress the data (it has no filter).</param>
    internal void SetData(ReadOnlyMemory<byte> data, bool compressible)
    {
        _appended = null;
        _pendingData = null;
        _pendingRange = null;
        _encoded = data;
        IsCompressible = compressible;
        PngPredictor = null;
        PngSource = null;
        DataVersion++;
        Dictionary[PdfNames.Length] = PdfInteger.Get(data.Length);
    }

    /// <summary>Sets the data the parser read: the dictionary is not changed.</summary>
    internal void SetLoadedData(ReadOnlyMemory<byte> data)
    {
        _encoded = data;
        _pendingData = null;
        _pendingRange = null;
        IsCompressible = false;
    }

    /// <summary>Sets the data the parser found in a file it reads on demand: the data is read when it is first used.</summary>
    internal void SetLoadedData(PdfInputRange data)
    {
        _encoded = default;
        _pendingData = data.Read;
        _pendingRange = data;
        IsCompressible = false;
    }

    /// <summary>Transforms the data the parser read (the decryption), when it is first used if it is not read yet.</summary>
    internal void TransformLoadedData(Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>> transform)
    {
        if (_pendingData is { } pending)
        {
            _pendingData = () => transform(pending());
            _pendingRange = null;
        }
        else
        {
            SetLoadedData(transform(EncodedData));
        }
    }

    /// <summary>Appends data to a stream without filter (content builders).</summary>
    internal void AppendData(ReadOnlySpan<byte> data)
    {
        if (_appended is null)
        {
            LoadPendingData();
            if (Dictionary.ContainsKey(PdfNames.Filter))
                throw new InvalidOperationException("Data cannot be appended to an encoded stream");

            _appended = new byte[Math.Max(Math.Max(256, _reservedLength), _encoded.Length + data.Length)];
            _encoded.Span.CopyTo(_appended);
            _appendedLength = _encoded.Length;
            IsCompressible = true;
        }

        var length = (long)_appendedLength + data.Length;
        if (length > _appended.Length)
        {
            if (length > Array.MaxLength)
                throw new PdfResourceLimitException("The data of the stream exceeds the maximum size of an array");

            Array.Resize(ref _appended, (int)Math.Min(Math.Max(length, _appended.Length * 2L), Array.MaxLength));
        }

        data.CopyTo(_appended.AsSpan(_appendedLength));
        _appendedLength = (int)length;
        DataVersion++;
        Dictionary.ReportChange();
    }

    /// <summary>Gets the length of the data when it was appended, else 0.</summary>
    internal int AppendedLength => _appended is null ? 0 : _appendedLength;

    /// <summary>Sets the length expected for the data that will be appended to a stream without data, so that its buffer does not grow step by step.</summary>
    internal void ReserveAppendedData(int length) => _reservedLength = length;

    private void LoadPendingData()
    {
        if (_pendingData is { } pending)
        {
            _encoded = pending();
            _pendingData = null;
            _pendingRange = null;
        }
    }

    private void Flush()
    {
        if (_appended is not null && _encoded.Length != _appendedLength)
        {
            _encoded = _appended.AsMemory(0, _appendedLength);
            Dictionary[PdfNames.Length] = PdfInteger.Get(_encoded.Length);
        }
    }
}
