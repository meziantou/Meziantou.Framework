using System.Collections.ObjectModel;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging;

/// <summary>
/// A disposable collection of images that are not animation frames: the pages of a document (TIFF, BigTIFF, Netpbm), the
/// alternative representations of a drawing (ICO, CUR), or the surfaces of a texture (DDS, KTX 2.0: mipmap levels, cube
/// map faces, array elements and depth slices). Entries may differ in size, pixel format and metadata, and are never
/// resized or converted implicitly.
/// </summary>
/// <remarks>
/// <para>
/// This type is deliberately separate from <see cref="Image"/>, whose frames are full-canvas displayed frames of one
/// animation with a shared size and pixel format. Nothing converts one into the
/// other implicitly: <see cref="ImageCollectionEntry.Decode(ImageDecodeOptions)"/> extracts an entry into a normal, independently owned
/// <see cref="Image"/>, and <see cref="Add(Image, Point?)"/> copies an image into the collection.
/// </para>
/// <para>
/// <strong>Loading is lazy and random access.</strong> <c>Load</c> reads only the directory structure of the container,
/// so describing every entry costs a few kilobytes of reads whatever the size of the file; the pixels of an entry are
/// read when that entry is decoded, each decode with its own limits and allocation scope. A collection therefore keeps
/// its input open until it is disposed:
/// </para>
/// <list type="bullet">
/// <item><description><see cref="Load(string, ImageConfiguration?)"/> keeps the file open for reading until the collection is disposed.</description></item>
/// <item><description><see cref="Load(Stream, ImageConfiguration?)"/> needs a seekable stream, which it keeps open (it does not own it) and seeks freely: the stream position after any call is unspecified. A non-seekable stream is rejected; read it into memory yourself if you must.</description></item>
/// <item><description><see cref="Load(ReadOnlySpan{byte}, ImageConfiguration?)"/> copies the data once, because the collection cannot retain a span. The copy counts toward <see cref="ImageResourceLimits.MaxLiveAllocationBytes"/> and is taken from <see cref="ImageConfiguration.BufferAllocator"/>.</description></item>
/// </list>
/// <para>
/// <strong>Loaded entries can be decoded concurrently.</strong> <see cref="ImageCollectionEntry.Decode(ImageDecodeOptions)"/>
/// may be called from several threads at once on the entries read from the input, the same entry or different ones: a
/// file or in-memory collection reads at an offset, and a stream collection serializes its reads of the shared stream
/// (the decoding itself still runs in parallel). The caller must not use a stream given to
/// <see cref="Load(Stream, ImageConfiguration?)"/> while the collection is alive. Disposing the collection while an entry is decoding waits for the read in progress; the decode
/// then completes or throws <see cref="ObjectDisposedException"/>. Editing the collection (<see cref="Add(Image, Point?)"/>,
/// <c>Insert</c>, <c>Move</c>, <c>RemoveAt</c>), <c>Save</c> and <c>SaveAsync</c> (until its task completes) are not
/// thread-safe and must not overlap any other call.
/// </para>
/// <para>
/// <strong>Loading is synchronous.</strong> A random-access decoder issues many small reads whose offsets depend on the
/// bytes just read, so an asynchronous variant would either await every tag or buffer the whole file. The asynchronous
/// <c>Image.LoadAsync</c> and <c>Image.IdentifyAsync</c> entry points do buffer the whole input for these formats, which
/// is why a large document should be read through this type.
/// </para>
/// </remarks>
public sealed class ImageCollection : IDisposable
{
    private readonly List<ImageCollectionEntry> _entries = [];
    private readonly ReadOnlyCollection<ImageCollectionEntry> _readOnlyEntries;
    private readonly ImageCollectionReader? _reader;
    private readonly SharedInputBuffer? _inputBuffer;
    private bool _disposed;

    private ImageCollection(ImageCollectionReader? reader, SharedInputBuffer? inputBuffer, ImageFormat format, ImageCollectionKind kind, ImageConfiguration configuration)
    {
        _inputBuffer = inputBuffer;
        _reader = reader;
        _readOnlyEntries = _entries.AsReadOnly();
        Format = format;
        Kind = kind;
        Configuration = configuration;
        if (reader is not null)
        {
            for (var i = 0; i < reader.Count; i++)
            {
                _entries.Add(new ImageCollectionEntry(this, i, reader.GetDescriptor(i)));
            }
        }
    }

    /// <summary>Gets the format the collection was loaded from, or <see cref="ImageFormat.Unknown"/> for a collection created in memory.</summary>
    public ImageFormat Format { get; }

    /// <summary>Gets what the entries are: document pages or alternative representations.</summary>
    public ImageCollectionKind Kind { get; }

    /// <summary>Gets the configuration used to load the collection and to decode its entries by default.</summary>
    public ImageConfiguration Configuration { get; }

    /// <summary>Gets the number of entries.</summary>
    public int Count
    {
        get
        {
            ThrowIfDisposed();
            return _entries.Count;
        }
    }

    /// <summary>Gets the entries, in container order.</summary>
    /// <remarks>Entries are borrowed from the collection: they are valid until it is disposed or they are removed.</remarks>
    public IReadOnlyList<ImageCollectionEntry> Entries
    {
        get
        {
            ThrowIfDisposed();
            return _readOnlyEntries;
        }
    }

    /// <summary>Gets the entry at an index.</summary>
    /// <param name="index">The zero-based index.</param>
    /// <returns>The entry.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the collection.</exception>
    public ImageCollectionEntry this[int index]
    {
        get
        {
            ThrowIfDisposed();
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _entries.Count);
            return _entries[index];
        }
    }

    /// <summary>Creates an empty collection to be filled with images and saved.</summary>
    /// <param name="kind">
    /// What the entries will be: <see cref="ImageCollectionKind.Pages"/> for a document,
    /// <see cref="ImageCollectionKind.Representations"/> for an icon or a cursor, <see cref="ImageCollectionKind.TextureSurfaces"/>
    /// for a texture (DDS, KTX 2.0), whose entries are added with <see cref="Add(Image, TextureSurface)"/>.
    /// </param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>An empty collection owned by the caller.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is <see cref="ImageCollectionKind.Unknown"/> or not a defined value.</exception>
    public static ImageCollection Create(ImageCollectionKind kind, ImageConfiguration? configuration = null)
    {
        if (kind is not (ImageCollectionKind.Pages or ImageCollectionKind.Representations or ImageCollectionKind.TextureSurfaces))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A collection is created for pages, representations or texture surfaces.");

        return new ImageCollection(reader: null, inputBuffer: null, ImageFormat.Unknown, kind, configuration ?? ImageConfiguration.Default);
    }

    /// <summary>Opens a multi-entry image file and describes its entries without decoding any of them.</summary>
    /// <param name="path">The path of the file. It stays open for reading until the collection is disposed.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The collection, owned by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    /// <exception cref="UnknownImageFormatException">The format is not recognized.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The format is recognized but stores a single image, or the file uses an unsupported feature.</exception>
    /// <exception cref="InvalidImageContentException">The structure of the file is malformed or truncated.</exception>
    /// <exception cref="ImageResourceLimitException">A configured limit is exceeded.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the input is transferred to Create, which disposes it when the reader cannot be built and otherwise hands it to the collection.")]
    public static ImageCollection Load(string path, ImageConfiguration? configuration = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            return Create(RandomAccessInput.Create(handle), configuration);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Opens a multi-entry image from a seekable stream, starting at its current position.</summary>
    /// <param name="stream">The readable, seekable stream. It is left open and is seeked freely: its position after any call is unspecified.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The collection, owned by the caller.</returns>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable, or is not seekable.</exception>
    /// <exception cref="UnknownImageFormatException">The format is not recognized.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The format is recognized but stores a single image.</exception>
    /// <exception cref="InvalidImageContentException">The structure of the data is malformed or truncated.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the input is transferred to Create, which disposes it when the reader cannot be built and otherwise hands it to the collection.")]
    public static ImageCollection Load(Stream stream, ImageConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("The stream is not readable.", nameof(stream));

        if (!stream.CanSeek)
            throw new ArgumentException("The stream is not seekable. A page or representation is located by a file offset, so a collection cannot be read forward only; read the data into memory and use the span overload.", nameof(stream));

        return Create(RandomAccessInput.Create(stream, stream.Position, ownsStream: false), configuration);
    }

    /// <summary>Opens a multi-entry image from in-memory encoded data.</summary>
    /// <param name="data">The encoded data. It is copied once: the collection outlives the call and cannot retain a span.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The collection, owned by the caller.</returns>
    /// <exception cref="UnknownImageFormatException">The format is not recognized.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The format is recognized but stores a single image.</exception>
    /// <exception cref="InvalidImageContentException">The structure of the data is malformed or truncated.</exception>
    /// <exception cref="ImageResourceLimitException">The data is longer than <see cref="ImageResourceLimits.MaxEncodedBytes"/>.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the input is transferred to Create, which disposes it when the reader cannot be built and otherwise hands it to the collection.")]
    public static ImageCollection Load(ReadOnlySpan<byte> data, ImageConfiguration? configuration = null)
    {
        configuration ??= ImageConfiguration.Default;
        if (data.Length > configuration.Limits.MaxEncodedBytes)
            throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, configuration.Limits.MaxEncodedBytes, data.Length);

        if (data.IsEmpty)
            return Create(RandomAccessInput.Create(ReadOnlyMemory<byte>.Empty), configuration);

        // The copy is charged before it is allocated
        var buffer = new SharedInputBuffer(data, configuration);
        return Create(RandomAccessInput.Create(buffer.Memory, buffer), configuration, buffer);
    }

    /// <summary>
    /// Selects the representation that best matches a requested size: the smallest entry at least as large as
    /// <paramref name="size"/> in both directions, or, when none is large enough, the largest entry. Ties are broken by
    /// the highest stored bit depth, then by container order. An entry that cannot be decoded
    /// (<see cref="ImageCollectionEntry.UnsupportedFeature"/>) is only selected when no entry can be.
    /// </summary>
    /// <param name="size">The requested size, in pixels.</param>
    /// <returns>The selected entry. Nothing is decoded or resized.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is not positive.</exception>
    /// <exception cref="InvalidOperationException">The collection is empty.</exception>
    public ImageCollectionEntry SelectBySize(Size size)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Height);
        if (_entries.Count == 0)
            throw new InvalidOperationException("The collection is empty.");

        ImageCollectionEntry? best = null;
        var bestIsLargeEnough = false;
        foreach (var entry in _entries)
        {
            var isLargeEnough = entry.Size.Width >= size.Width && entry.Size.Height >= size.Height;
            if (best is null || IsBetter(entry, isLargeEnough, best, bestIsLargeEnough))
            {
                best = entry;
                bestIsLargeEnough = isLargeEnough;
            }
        }

        return best!;

        static bool IsBetter(ImageCollectionEntry candidate, bool candidateIsLargeEnough, ImageCollectionEntry best, bool bestIsLargeEnough)
        {
            var isCandidateSupported = candidate.UnsupportedFeature is null;
            if (isCandidateSupported != best.UnsupportedFeature is null)
                return isCandidateSupported;

            if (candidateIsLargeEnough != bestIsLargeEnough)
                return candidateIsLargeEnough;

            var candidateArea = (long)candidate.Size.Width * candidate.Size.Height;
            var bestArea = (long)best.Size.Width * best.Size.Height;
            if (candidateArea != bestArea)
                return candidateIsLargeEnough ? candidateArea < bestArea : candidateArea > bestArea;

            return candidate.BitsPerComponent > best.BitsPerComponent;
        }
    }

    /// <summary>Appends a copy of an image as the last entry.</summary>
    /// <param name="image">The image. It is copied; the caller keeps its own image and disposes it.</param>
    /// <param name="hotspot">
    /// The hotspot of a cursor representation, or <see langword="null"/> to use the hotspot of the frame of
    /// <paramref name="image"/> (<see cref="Metadata.FrameMetadata.Hotspot"/>), if it has one.
    /// </param>
    /// <returns>The new entry.</returns>
    /// <exception cref="ArgumentException"><paramref name="image"/> is animated or has a poster frame: a page or a representation is a still image.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hotspot"/> is outside the image.</exception>
    /// <exception cref="ObjectDisposedException">The collection or the image is disposed.</exception>
    public ImageCollectionEntry Add(Image image, Point? hotspot = null)
    {
        var entry = CreateOwnedEntry(image, hotspot);
        _entries.Add(entry);
        return entry;
    }

    /// <summary>Appends a copy of an image as a surface of a texture.</summary>
    /// <param name="image">The image. It is copied; the caller keeps its own image and disposes it.</param>
    /// <param name="surface">Where the surface is in the texture: its array element, cube map face and mipmap level.</param>
    /// <returns>The new entry, whose <see cref="ImageCollectionEntry.TextureSurface"/> is <paramref name="surface"/>.</returns>
    /// <remarks>
    /// The entries can be added in any order: the encoders write them in the order of their container. The structure of the
    /// texture (complete cube maps, mipmap levels of the right size) is checked when the collection is saved.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> or <paramref name="surface"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is animated or has a poster frame.</exception>
    /// <exception cref="InvalidOperationException">The collection does not hold <see cref="ImageCollectionKind.TextureSurfaces"/>.</exception>
    /// <exception cref="ObjectDisposedException">The collection or the image is disposed.</exception>
    public ImageCollectionEntry Add(Image image, TextureSurface surface)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(surface);
        if (Kind != ImageCollectionKind.TextureSurfaces)
            throw new InvalidOperationException($"The collection holds {Kind}: only a collection of texture surfaces has entries with a TextureSurface.");

        var entry = CreateOwnedEntry(image, hotspot: null, surface);
        _entries.Add(entry);
        return entry;
    }

    /// <summary>Inserts a copy of an image at an index.</summary>
    /// <param name="index">The zero-based index, from 0 to <see cref="Count"/>.</param>
    /// <param name="image">The image. It is copied.</param>
    /// <param name="hotspot">
    /// The hotspot of a cursor representation, or <see langword="null"/> to use the hotspot of the frame of
    /// <paramref name="image"/> (<see cref="Metadata.FrameMetadata.Hotspot"/>), if it has one.
    /// </param>
    /// <returns>The new entry.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the collection, or the hotspot is outside the image.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is animated or has a poster frame.</exception>
    public ImageCollectionEntry Insert(int index, Image image, Point? hotspot = null)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _entries.Count);
        var entry = CreateOwnedEntry(image, hotspot);
        _entries.Insert(index, entry);
        return entry;
    }

    /// <summary>Removes an entry. An entry that owns a copied image releases it.</summary>
    /// <param name="index">The zero-based index.</param>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside the collection.</exception>
    public void RemoveAt(int index)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _entries.Count);
        var entry = _entries[index];
        _entries.RemoveAt(index);
        entry.DisposeOwned();
    }

    /// <summary>Moves an entry to another index, shifting the entries in between.</summary>
    /// <param name="sourceIndex">The index of the entry to move.</param>
    /// <param name="destinationIndex">The index it must have afterward.</param>
    /// <exception cref="ArgumentOutOfRangeException">An index is outside the collection.</exception>
    public void Move(int sourceIndex, int destinationIndex)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(sourceIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sourceIndex, _entries.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(destinationIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(destinationIndex, _entries.Count);
        if (sourceIndex == destinationIndex)
            return;

        var entry = _entries[sourceIndex];
        _entries.RemoveAt(sourceIndex);
        _entries.Insert(destinationIndex, entry);
    }

    /// <summary>Encodes the collection to a file, published atomically.</summary>
    /// <param name="path">The destination path.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select it from the extension (<c>.tif</c>, <c>.tiff</c>, <c>.ico</c>, <c>.cur</c>, <c>.dds</c>, <c>.ktx2</c>).</param>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or the extension does not select a multi-entry encoder.</exception>
    /// <exception cref="InvalidOperationException">The collection is empty.</exception>
    /// <exception cref="UnsupportedImageFeatureException">An entry cannot be encoded without a loss the encoder settings do not allow.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    public void Save(string path, ImageEncoder? encoder = null)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrEmpty(path);
        encoder ??= ImageEncoder.FromPath(path);
        ImageCollectionWriterCore.Save(this, path, encoder);
    }

    /// <summary>Encodes the collection to a stream, starting at its current position. The stream is left open.</summary>
    /// <param name="stream">The writable destination. TIFF output also requires a seekable stream (the directory offsets are patched once the pages are written).</param>
    /// <param name="encoder">The encoder.</param>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable, is not seekable when the output requires it, or the encoder does not produce a multi-entry format.</exception>
    /// <exception cref="InvalidOperationException">The collection is empty.</exception>
    /// <exception cref="UnsupportedImageFeatureException">An entry cannot be encoded without a loss the encoder settings do not allow.</exception>
    public void Save(Stream stream, ImageEncoder encoder)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        if (!stream.CanWrite)
            throw new ArgumentException("The stream is not writable.", nameof(stream));

        ImageCollectionWriterCore.Save(this, stream, encoder);
    }

    /// <summary>
    /// Asynchronously encodes the collection to a file, with the same atomic-publication guarantees as
    /// <see cref="Save(string, ImageEncoder?)"/>.
    /// </summary>
    /// <param name="path">The destination path.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select it from the extension (<c>.tif</c>, <c>.tiff</c>, <c>.ico</c>, <c>.cur</c>, <c>.dds</c>, <c>.ktx2</c>).</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. On cancellation, no file is published.</param>
    /// <returns>A task that completes when the file has been published.</returns>
    /// <remarks>
    /// <para>
    /// The arguments, the encoder and the collection are validated before the method returns, as by
    /// <see cref="Save(string, ImageEncoder?)"/>. The file is written with asynchronous I/O; the entries are encoded, and
    /// the entries backed by the encoded input are read and decoded, synchronously between the writes, one entry at a
    /// time. The token is checked before the file is created, before each entry, between the strips of a TIFF page and by
    /// every write. A failure or a cancellation deletes the temporary file and leaves an existing destination unchanged.
    /// </para>
    /// <para>
    /// Like <see cref="Save(string, ImageEncoder?)"/>, the save must not overlap any other call on the collection until
    /// the task completes.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or the extension does not select a multi-entry encoder.</exception>
    /// <exception cref="InvalidOperationException">The collection is empty.</exception>
    /// <exception cref="UnsupportedImageFeatureException">An entry cannot be encoded without a loss the encoder settings do not allow.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public Task SaveAsync(string path, ImageEncoder? encoder = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrEmpty(path);
        encoder ??= ImageEncoder.FromPath(path);
        return ImageCollectionWriterCore.SaveAsync(this, path, encoder, cancellationToken);
    }

    /// <summary>Asynchronously encodes the collection to a stream, starting at its current position. The stream is left open.</summary>
    /// <param name="stream">The writable destination. TIFF output also requires a seekable stream (the directory offsets are patched once the pages are written).</param>
    /// <param name="encoder">The encoder.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the collection has been written and the stream flushed.</returns>
    /// <remarks>
    /// The arguments, the encoder and the collection are validated before the method returns. The stream is written with
    /// <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>; the entries are encoded synchronously between
    /// the writes, one entry at a time. On failure or cancellation, the bytes already written stay in the stream: its
    /// content is then not a valid file. The save must not overlap any other call on the collection until the task completes.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable, is not seekable when the output requires it, or the encoder does not produce a multi-entry format.</exception>
    /// <exception cref="InvalidOperationException">The collection is empty.</exception>
    /// <exception cref="UnsupportedImageFeatureException">An entry cannot be encoded without a loss the encoder settings do not allow.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public Task SaveAsync(Stream stream, ImageEncoder encoder, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        if (!stream.CanWrite)
            throw new ArgumentException("The stream is not writable.", nameof(stream));

        return ImageCollectionWriterCore.SaveAsync(this, stream, encoder, cancellationToken);
    }

    /// <summary>
    /// Releases the input of a loaded collection and the images of the entries that own one. Images returned by
    /// <see cref="ImageCollectionEntry.Decode(ImageDecodeOptions)"/> are owned by their caller and are not affected.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var entry in _entries)
        {
            entry.DisposeOwned();
        }

        _entries.Clear();
        _reader?.Dispose();
    }

    /// <summary>Decodes an entry backed by the encoded input.</summary>
    internal Image DecodeSourceEntry(int sourceIndex, ImageDecodeOptions options, PixelFormat? pixelFormat, CancellationToken cancellationToken)
    {
        var reader = _reader ?? throw new InvalidOperationException("The collection has no encoded input.");
        if (_inputBuffer is null)
            return reader.Decode(sourceIndex, options, pixelFormat, cancellationToken);

        _inputBuffer.Acquire();
        try
        {
            return reader.Decode(sourceIndex, options, pixelFormat, cancellationToken);
        }
        finally
        {
            _inputBuffer.Release();
        }
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static ImageCollection Create(RandomAccessInput input, ImageConfiguration? configuration, SharedInputBuffer? inputBuffer = null)
    {
        configuration ??= ImageConfiguration.Default;
        ImageCollectionReader reader;
        try
        {
            reader = CreateReader(input, configuration);
        }
        catch
        {
            input.Dispose();
            throw;
        }

        try
        {
            return new ImageCollection(reader, inputBuffer, reader.Format, reader.Kind, configuration);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static ImageCollectionReader CreateReader(RandomAccessInput input, ImageConfiguration configuration)
    {
        Span<byte> prefix = stackalloc byte[Image.FormatDetectionPrefixLength];
        var available = (int)Math.Min(prefix.Length, input.Length);
        input.Read(0, prefix[..available]);
        prefix[available..].Clear();
        if (TiffHeader.MatchesSignature(prefix[..available]))
            return ImageDecoderSwitches.Tiff ? TiffCollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Tiff);

        if (IcoFormat.MatchesSignature(prefix[..available], IcoFormat.IconType))
            return ImageDecoderSwitches.Ico ? IcoCollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Ico);

        if (IcoFormat.MatchesSignature(prefix[..available], IcoFormat.CursorType))
            return ImageDecoderSwitches.Cur ? IcoCollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Cur);

        if (Ktx2Format.MatchesSignature(prefix[..available]))
            return ImageDecoderSwitches.Ktx2 ? Ktx2CollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Ktx2);

        // A codec can match a prefix whose format is not known yet (an AVIF or HEIC file type box with a 64-bit size): the
        // loader decodes it with that codec, so it is a single image of the codec's format too. A prefix that shows that the
        // codec rejects the data (a file type box whose brands name no format) is not
        var codec = ImageCodecRegistry.Default.Detect(prefix[..available]);
        var format = codec?.GetDetectedFormat(prefix[..available]) ?? ImageFormat.Unknown;
        if (format == ImageFormat.Unknown && codec is not null && codec.IsFormatPending(prefix[..available]))
        {
            format = codec.Format;
        }

        if (format == ImageFormat.Pnm)
            return ImageDecoderSwitches.Pnm ? PnmCollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Pnm);

        if (format == ImageFormat.Dds)
            return ImageDecoderSwitches.Dds ? DdsCollectionReader.Create(input, configuration) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Dds);

        if (format == ImageFormat.Ani)
            throw new UnsupportedImageFeatureException("ANI stores an animation, not a collection of pages or representations: its frames are played in order. Use Image.Load instead.", format, "Image collection");

        if (format != ImageFormat.Unknown)
            throw new UnsupportedImageFeatureException($"{ImageFormatNames.Get(format)} stores a single image, not a collection of pages or representations. Use Image.Load instead.", format, "Image collection");

        throw new UnknownImageFormatException("The image format is not recognized: the data does not start with the signature of a supported multi-entry format (TIFF, BigTIFF, ICO, CUR, Netpbm, DDS or KTX 2.0).");
    }

    private ImageCollectionEntry CreateOwnedEntry(Image image, Point? hotspot, TextureSurface? surface = null)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(image);
        if (surface is null && Kind == ImageCollectionKind.TextureSurfaces)
            throw new InvalidOperationException("The entries of a collection of texture surfaces say where they are in the texture: add them with Add(Image, TextureSurface).");

        if (image.IsAnimated || image.PosterFrame is not null || image.Frames.Count != 1)
            throw new ArgumentException("A page or a representation is a still image; extract a frame with CloneFrame or remove the animation settings first.", nameof(image));

        if (hotspot is { } point && (point.X < 0 || point.Y < 0 || point.X >= image.Width || point.Y >= image.Height))
            throw new ArgumentOutOfRangeException(nameof(hotspot), hotspot, "The hotspot is outside the image.");

        // The copy carries the hotspot of the entry on its frame, as a decoded cursor representation does
        var copy = image.Clone();
        var effective = hotspot ?? copy.Frames[0].Metadata.Hotspot;
        Image.GetFrameForDecoder(copy, 0).MetadataCore.SetHotspotUnchecked(effective);
        return new ImageCollectionEntry(this, copy, effective, surface);
    }
}
