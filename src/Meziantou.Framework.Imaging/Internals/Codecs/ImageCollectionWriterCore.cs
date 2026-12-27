using System.Diagnostics;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The implementation of <see cref="ImageCollection.Save(string, ImageEncoder?)"/> and its stream and asynchronous variants: it
/// validates the encoder and the destination, decodes or copies one entry at a time, and drives the multi-entry writer of
/// the output format.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Everything that does not depend on pixels is validated before the destination is created: the encoder must produce a
/// multi-entry format, the collection must not be empty, its kind must match the output (pages for TIFF, representations
/// for ICO and CUR), and TIFF needs a seekable destination.
/// </description></item>
/// <item><description>
/// Entries are materialized one at a time: an entry backed by encoded data is decoded when its turn comes and released
/// right after, so saving a 400-page document never holds more than one page in memory. An entry that owns an image is
/// borrowed, not copied.
/// </description></item>
/// <item><description>
/// A path destination is published atomically, like every other save: a failure or a cancellation leaves no partial
/// file behind.
/// </description></item>
/// <item><description>
/// The synchronous and asynchronous saves share one core: with <c>asynchronous: false</c> every write is synchronous and
/// the core completes before it returns. The asynchronous saves write the output asynchronously; the entries backed by
/// encoded data are decoded synchronously between writes, because the collection reads its input synchronously.
/// </description></item>
/// </list>
/// </remarks>
internal static class ImageCollectionWriterCore
{
    public static void Save(ImageCollection collection, string path, ImageEncoder encoder)
    {
        ValidatePath(collection, path, encoder);
        Complete(SaveCoreAsync(collection, path, encoder, asynchronous: false, CancellationToken.None));
    }

    public static void Save(ImageCollection collection, Stream stream, ImageEncoder encoder)
    {
        ValidateStream(collection, stream, encoder);
        Complete(SaveCoreAsync(collection, stream, encoder, asynchronous: false, CancellationToken.None));
    }

    /// <summary>Validates the arguments synchronously, then saves asynchronously.</summary>
    public static Task SaveAsync(ImageCollection collection, string path, ImageEncoder encoder, CancellationToken cancellationToken)
    {
        ValidatePath(collection, path, encoder);
        return SaveCoreAsync(collection, path, encoder, asynchronous: true, cancellationToken).AsTask();
    }

    /// <summary>Validates the arguments synchronously, then saves asynchronously.</summary>
    public static Task SaveAsync(ImageCollection collection, Stream stream, ImageEncoder encoder, CancellationToken cancellationToken)
    {
        ValidateStream(collection, stream, encoder);
        return SaveCoreAsync(collection, stream, encoder, asynchronous: true, cancellationToken).AsTask();
    }

    private static void ValidatePath(ImageCollection collection, string path, ImageEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(encoder);
        Validate(collection, encoder, seekable: true);
    }

    private static void ValidateStream(ImageCollection collection, Stream stream, ImageEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        Validate(collection, encoder, stream.CanSeek);
    }

    /// <summary>
    /// Ends a synchronous save. With <c>asynchronous: false</c> the core never awaits anything that is not already
    /// complete (every write is synchronous), so the task is complete when the core returns.
    /// </summary>
    private static void Complete(ValueTask task)
    {
        Debug.Assert(task.IsCompleted, "A synchronous save must complete synchronously.");
        task.GetAwaiter().GetResult();
    }

    private static async ValueTask SaveCoreAsync(ImageCollection collection, string path, ImageEncoder encoder, bool asynchronous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = AtomicFileOutput.Create(path, asynchronous);
        try
        {
            await WriteAsync(collection, encoder, file.Stream, asynchronous, cancellationToken).ConfigureAwait(false);
            if (asynchronous)
            {
                await file.PublishAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                file.Publish();
            }
        }
        finally
        {
            // A failure or a cancellation leaves no partial file behind: the temporary file is removed and nothing is
            // published (no effect once published)
            if (asynchronous)
            {
                await file.AbortAsync().ConfigureAwait(false);
            }
            else
            {
                file.Abort();
            }
        }
    }

    private static async ValueTask SaveCoreAsync(ImageCollection collection, Stream stream, ImageEncoder encoder, bool asynchronous, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await WriteAsync(collection, encoder, stream, asynchronous, cancellationToken).ConfigureAwait(false);
        if (asynchronous)
        {
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            stream.Flush();
        }
    }

    private static void Validate(ImageCollection collection, ImageEncoder encoder, bool seekable)
    {
        var expectedKind = encoder switch
        {
            TiffEncoder => ImageCollectionKind.Pages,
            IcoEncoder => ImageCollectionKind.Representations,
            DdsEncoder or Ktx2Encoder => ImageCollectionKind.TextureSurfaces,
            _ => throw new ArgumentException($"The {encoder.GetType().Name} encoder writes a single image; use Image.Save. Only TiffEncoder (pages), IcoEncoder (representations), DdsEncoder and Ktx2Encoder (texture surfaces) write a collection.", nameof(encoder)),
        };

        if (collection.Count == 0)
            throw new InvalidOperationException("The collection is empty; there is nothing to save.");

        if (collection.Kind != expectedKind)
            throw new ArgumentException($"{ImageFormatNames.Get(encoder.Format)} output stores {expectedKind}, but the collection holds {collection.Kind}.", nameof(encoder));

        if (encoder is DdsEncoder or Ktx2Encoder)
        {
            // The structure of the texture does not depend on the pixels
            _ = TextureCollectionLayout.Create(collection, encoder.Format, GenerateMipmaps(encoder));
        }

        // The directory of an uncompressed page precedes its strips, so only the pointer from a page to the next one is patched
        if (encoder is TiffEncoder tiff && !seekable && (tiff.Compression != TiffCompression.None || collection.Count > 1))
            throw new ArgumentException("TIFF output requires a seekable destination, except for one uncompressed page: a directory stores the offsets of the strips it describes, so the pointer to it is written only once the pages are encoded.", nameof(encoder));

        for (var i = 0; i < collection.Count; i++)
        {
            // A page that cannot be decoded cannot be written either: nothing is written
            collection[i].ThrowIfUnsupported();
            if (PixelFormats.IsCmyk(collection[i].PixelFormat) && !encoder.StoresCmykPixels)
                throw ImageWriterCore.CreateCmykOutputException(ImageFormatNames.Get(encoder.Format), encoder.Format, collection[i].PixelFormat);
        }

        // Floating-point entries are reduced to 16 bits only with the policy of the encoder, unless it stores them
        if (encoder.FloatingPointConversion is null && !encoder.StoresFloatingPointSamples)
        {
            for (var i = 0; i < collection.Count; i++)
            {
                if (PixelFormats.IsFloatingPoint(collection[i].PixelFormat))
                {
                    throw new UnsupportedImageFeatureException(
                        string.Create(CultureInfo.InvariantCulture, $"{ImageFormatNames.Get(encoder.Format)} output does not store floating-point samples, so encoding the {collection[i].PixelFormat} pixels of entry {i} would discard their range and precision. Set {encoder.GetType().Name}.FloatingPointConversion to reduce them to 16-bit integers, or convert the image explicitly with CloneAs."),
                        encoder.Format,
                        "Floating-point samples");
                }
            }
        }
    }

    private static async ValueTask WriteAsync(ImageCollection collection, ImageEncoder encoder, Stream stream, bool asynchronous, CancellationToken cancellationToken)
    {
        var configuration = collection.Configuration;
        var scope = AllocationScope.Create(configuration, "ImageCollectionWriter");
        using var output = new ImageOutputBuffer(scope);
        var startPosition = stream.CanSeek ? stream.Position : 0;
        if (encoder is TiffEncoder tiff)
        {
            await WriteTiffAsync(collection, tiff, output, scope, stream, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        else if (encoder is DdsEncoder or Ktx2Encoder)
        {
            await WriteTextureAsync(collection, encoder, output, scope, stream, asynchronous, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            WriteIcon(collection, (IcoEncoder)encoder, output, scope, configuration, cancellationToken);
        }

        await FlushAsync(output, stream, asynchronous, cancellationToken).ConfigureAwait(false);
        await ApplyPatchesAsync(output, stream, startPosition, asynchronous, cancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask WriteTiffAsync(ImageCollection collection, TiffEncoder encoder, ImageOutputBuffer output, AllocationScope scope, Stream stream, bool asynchronous, CancellationToken cancellationToken)
    {
        using var writer = new TiffDocumentWriter(encoder, scope, collection.Configuration);
        writer.WriteHeader(output);
        for (var i = 0; i < collection.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var page = Materialize(collection[i], collection.Configuration, encoder, cancellationToken);
            var image = page.Image;
            var frame = image.Frames[0];
            var metadata = MetadataWritePlan.Create(image.Metadata, ImageFormat.Tiff, encoder.MetadataHandling, image.Size, TiffSampleLayout.GetLabeledPixelFormat(encoder.PixelLayout, image.PixelFormat));
            MetadataWritePlan.ValidateFrameMetadata(frame.MetadataCore, ImageFormat.Tiff, encoder.MetadataHandling);
            writer.BeginPage(frame, image.Size, image.PixelFormat, metadata);
            while (!writer.EncodeStrip(output, cancellationToken))
            {
                await FlushIfNeededAsync(output, stream, asynchronous, cancellationToken).ConfigureAwait(false);
            }

            writer.CompletePage(output);
            await FlushIfNeededAsync(output, stream, asynchronous, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Determines whether two surfaces have the labels a KTX 2.0 file writes once, as it writes them: the transfer function
    /// (sRGB or linear), the primaries (BT.709 by default) and <c>KTXorientation</c>. Two descriptions of the same label (a
    /// linear transfer function, with or without a CICP description of BT.709 and linear light) are the same label.
    /// </summary>
    private static bool HasSameKtx2Labels(MetadataWritePlan first, MetadataWritePlan other, bool floatingPoint)
        => Ktx2TextureWriter.IsSrgbTransfer(first, floatingPoint) == Ktx2TextureWriter.IsSrgbTransfer(other, floatingPoint)
            && GetKtx2Primaries(first) == GetKtx2Primaries(other)
            && Ktx2TextureWriter.GetOrientation(first.Orientation) == Ktx2TextureWriter.GetOrientation(other.Orientation);

    private static int GetKtx2Primaries(MetadataWritePlan plan) => plan.Cicp is { } cicp ? Ktx2TextureWriter.GetPrimaries(cicp) ?? Ktx2Format.PrimariesBt709 : Ktx2Format.PrimariesBt709;

    private static bool GenerateMipmaps(ImageEncoder encoder) => encoder is DdsEncoder { GenerateMipmaps: true } or Ktx2Encoder { GenerateMipmaps: true };

    /// <summary>
    /// Writes a texture: each surface is materialized, checked and encoded in turn (with the mipmap levels generated from it),
    /// and the encoded surfaces are kept until the container is written in its own order.
    /// </summary>
    private static async ValueTask WriteTextureAsync(ImageCollection collection, ImageEncoder encoder, ImageOutputBuffer output, AllocationScope scope, Stream stream, bool asynchronous, CancellationToken cancellationToken)
    {
        var configuration = collection.Configuration;
        var generateMipmaps = GenerateMipmaps(encoder);
        var layout = TextureCollectionLayout.Create(collection, encoder.Format, generateMipmaps);
        var levelCount = generateMipmaps ? TextureMipmaps.GetLevelCount(layout.Width, layout.Height) : layout.LevelCount;
        EncodedTexture? texture = null;
        Ktx2FileParts? partsOwner = null;
        try
        {
            TextureTarget? target = null;
            MetadataWritePlan? plan = null;
            DdsTextureFormat ddsFormat = default;
            Ktx2TextureFormat ktx2Format = default;
            var srgb = false;
            for (var layer = 0; layer < layout.LayerCount; layer++)
            {
                for (var face = 0; face < layout.FaceCount; face++)
                {
                    for (var level = 0; level < layout.LevelCount; level++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = layout.Entries[layout.GetIndex(layer, face, level)];
                        using var item = Materialize(entry, configuration, encoder, cancellationToken);
                        var image = item.Image;
                        var entryPlan = MetadataWritePlan.Create(image.Metadata, encoder.Format, encoder.MetadataHandling, image.Size, image.PixelFormat, encoder);
                        MetadataWritePlan.ValidateFrameMetadata(image.Frames[0].MetadataCore, encoder.Format, encoder.MetadataHandling);
                        if (target is null)
                        {
                            // The first surface decides the format and the color label of the texture
                            plan = entryPlan;
                            if (encoder is DdsEncoder dds)
                            {
                                ddsFormat = DdsTextureWriter.ResolveFormat(dds, image.PixelFormat);
                                target = DdsTextureWriter.GetTarget(ddsFormat);
                                srgb = !target.IsFloatingPoint;
                            }
                            else
                            {
                                var ktx2 = (Ktx2Encoder)encoder;
                                ktx2Format = Ktx2TextureWriter.ResolveFormat(ktx2, image.PixelFormat);
                                srgb = Ktx2TextureWriter.IsSrgbTransfer(entryPlan, Ktx2TextureWriter.IsFloatingPoint(ktx2Format));
                                target = Ktx2TextureWriter.GetTarget(ktx2Format, srgb);
                            }

                            texture = new EncodedTexture(target, layout.Width, layout.Height, levelCount, layout.LayerCount, layout.FaceCount, isArray: layout.LayerCount > 1);
                        }
                        else if (encoder switch
                        {
                            DdsEncoder dds => DdsTextureWriter.ResolveFormat(dds, image.PixelFormat) != ddsFormat,
                            _ => Ktx2TextureWriter.ResolveFormat((Ktx2Encoder)encoder, image.PixelFormat) != ktx2Format,
                        })
                        {
                            // The first surface chose the texture format of the default TextureFormat; a surface of other pixels
                            // would change precision without changing its color meaning (sRGB integers stored as linear floats)
                            throw new ArgumentException($"The surface ({entry.TextureSurface}) has {image.PixelFormat} pixels, which the encoder writes as another texture format than the pixels of the first surface. Give every surface the same pixel format, or set the encoder's TextureFormat.", nameof(collection));
                        }
                        else if (encoder is Ktx2Encoder && !HasSameKtx2Labels(plan!, entryPlan, Ktx2TextureWriter.IsFloatingPoint(ktx2Format)) && encoder.MetadataHandling == MetadataHandling.Strict)
                        {
                            // A KTX 2.0 texture has one color label and one orientation: those of the first surface. A surface whose
                            // own differ would be labeled (and its mipmap levels filtered) as the first one. DDS stores no label: its
                            // format alone says whether the texels are sRGB
                            throw new UnsupportedImageFeatureException($"The surface ({entry.TextureSurface}) has another color label (transfer function, CICP description) or orientation than the first surface, and a {ImageFormatNames.Get(encoder.Format)} texture stores one for all its surfaces. Give every surface the same labels, or set the encoder's MetadataHandling to DiscardUnsupported or Strip to label them all as the first one.", encoder.Format, "Metadata: labels of a surface");
                        }

                        var (allowBitDepthReduction, allowChannelReduction, thorough) = encoder switch
                        {
                            DdsEncoder dds => (dds.AllowBitDepthReduction, dds.AllowChannelReduction, dds.Quality == TextureCompressionQuality.Thorough),
                            Ktx2Encoder ktx2 => (ktx2.AllowBitDepthReduction, ktx2.AllowChannelReduction, ktx2.Quality == TextureCompressionQuality.Thorough),
                            _ => throw new InvalidOperationException("Not a texture encoder."),
                        };
                        var formatName = encoder is DdsEncoder ? DdsEncoderCodec.GetFormatName(ddsFormat) : Ktx2EncoderCodec.GetFormatName(Ktx2TextureWriter.GetVkFormat(ktx2Format, srgb));
                        var encoderName = encoder.GetType().Name;
                        TextureValidation.EnsurePrecision(image.PixelFormat, target, allowBitDepthReduction, encoder.Format, formatName, encoderName);
                        var pixels = TexturePixels.Load(image.Frames[0], image.PixelFormat, target.Precision, scope, cancellationToken);
                        using var surface = new TextureSurfaceEncoder(pixels, target, generateMipmaps ? levelCount : 1, thorough, srgb && !target.IsFloatingPoint, configuration.EffectiveMaxDegreeOfParallelism, scope);
                        TextureValidation.Validate(pixels, target, allowChannelReduction, encoder.Format, formatName, encoderName, cancellationToken);
                        surface.Complete(cancellationToken);
                        var levels = surface.TakeLevels();
                        for (var i = 0; i < levels.Length; i++)
                        {
                            texture!.Set(layer, face, level + i, levels[i]);
                        }
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ReadOnlyMemory<byte>> parts;
            if (encoder is DdsEncoder ddsEncoder)
            {
                var dx10 = DdsTextureWriter.UsesDx10Header(ddsFormat, texture!.IsArray, ddsEncoder.HeaderVersion);
                List<ReadOnlyMemory<byte>> list = [DdsTextureWriter.CreateHeader(texture, ddsFormat, dx10)];
                list.AddRange(DdsTextureWriter.GetSurfaces(texture));
                parts = list;
            }
            else
            {
                var ktx2Encoder = (Ktx2Encoder)encoder;
                var file = Ktx2TextureWriter.Create(texture!, Ktx2TextureWriter.GetVkFormat(ktx2Format, srgb), plan!, srgb, ktx2Encoder.Supercompression, scope);
                partsOwner = file;
                parts = file.Parts;
            }

            foreach (var part in parts)
            {
                for (var offset = 0; offset < part.Length; offset += output.FlushThreshold)
                {
                    output.Write(part.Span.Slice(offset, Math.Min(output.FlushThreshold, part.Length - offset)));
                    await FlushIfNeededAsync(output, stream, asynchronous, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            partsOwner?.Dispose();
            texture?.Dispose();
        }
    }

    private static void WriteIcon(ImageCollection collection, IcoEncoder encoder, ImageOutputBuffer output, AllocationScope scope, ImageConfiguration configuration, CancellationToken cancellationToken)
    {
        // Each payload is encoded as its image is materialized, so only one representation is alive at a time; the
        // encoded payloads are then small and bounded (a representation is at most 256x256 pixels), and the whole
        // directory is written at the end
        var encoded = new List<IcoDocumentWriter.EncodedEntry>(collection.Count);
        try
        {
            for (var i = 0; i < collection.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = collection[i];
                using var item = Materialize(entry, configuration, encoder, cancellationToken);
                var image = item.Image;
                IcoDocumentWriter.ValidateSize(encoder.Format, image.Size);

                // An icon directory stores no metadata: the policy decides whether unstorable metadata is an error
                _ = MetadataWritePlan.Create(image.Metadata, encoder.Format, encoder.MetadataHandling, image.Size, image.PixelFormat);
                var frame = image.Frames[0];

                // The materialized frame carries the hotspot of its entry; only a cursor directory stores it
                MetadataWritePlan.ValidateFrameMetadata(frame.MetadataCore, encoder.Format, encoder.MetadataHandling);
                var hotspot = ImageOutputCapabilities.StoresFrameHotspot(encoder.Format) ? frame.MetadataCore.Hotspot : null;
                encoded.Add(IcoDocumentWriter.EncodeEntry(encoder, new IcoDocumentWriter.Entry(frame, image.PixelFormat, hotspot), scope, configuration));
            }

            cancellationToken.ThrowIfCancellationRequested();
            IcoDocumentWriter.WriteEncoded(encoder, encoded, output);
        }
        finally
        {
            foreach (var item in encoded)
            {
                item.Payload.Dispose();
            }
        }
    }

    private static ValueTask FlushIfNeededAsync(ImageOutputBuffer output, Stream stream, bool asynchronous, CancellationToken cancellationToken)
        => output.ShouldFlush ? FlushAsync(output, stream, asynchronous, cancellationToken) : ValueTask.CompletedTask;

    private static ValueTask FlushAsync(ImageOutputBuffer output, Stream stream, bool asynchronous, CancellationToken cancellationToken)
    {
        if (asynchronous)
            return output.FlushToAsync(stream, cancellationToken);

        output.FlushTo(stream);
        return ValueTask.CompletedTask;
    }

    private static async ValueTask ApplyPatchesAsync(ImageOutputBuffer output, Stream stream, long startPosition, bool asynchronous, CancellationToken cancellationToken)
    {
        if (output.Patches is not { Count: > 0 } patches)
            return;

        var end = stream.Position;
        foreach (var (offset, data) in patches)
        {
            stream.Position = startPosition + offset;
            if (asynchronous)
            {
                await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                stream.Write(data);
            }
        }

        stream.Position = end;
    }

    /// <summary>
    /// Gets the image of an entry, in a pixel format that the encoder stores: the image it owns (borrowed) or a decode of its
    /// encoded payload (owned), or a conversion of this image (owned): the 16-bit reduction of a floating-point image that
    /// the encoder does not store (<see cref="ImageEncoder.FloatingPointConversion"/>), or the lossless widening of the other
    /// pixel formats the encoder does not store (<see cref="PixelFormatWidening"/>).
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The converted image is owned by the returned entry, which the caller disposes.")]
    private static MaterializedEntry Materialize(ImageCollectionEntry entry, ImageConfiguration configuration, ImageEncoder encoder, CancellationToken cancellationToken)
    {
        if (entry.OwnedOrNull is { } owned)
            return Convert(owned, encoder) is { } converted ? new MaterializedEntry(converted, ownsImage: true) : new MaterializedEntry(owned, ownsImage: false);

        var image = Decode(entry, configuration, encoder, cancellationToken);
        Image? result;
        try
        {
            result = Convert(image, encoder);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        if (result is null)
            return new MaterializedEntry(image, ownsImage: true);

        image.Dispose();
        return new MaterializedEntry(result, ownsImage: true);

        // Gets the image in the pixel format the encoder is given, or null when it is already in it
        static Image? Convert(Image image, ImageEncoder encoder)
        {
            if (PixelFormats.IsFloatingPoint(image.PixelFormat) && !encoder.StoresFloatingPointSamples)
                return image.CloneAs(PixelFormatWidening.GetReducedFloatingPointFormat(encoder, image.PixelFormat), encoder.FloatingPointConversion);

            var widened = PixelFormatWidening.GetEncodedFormat(encoder, image.PixelFormat);
            return widened != image.PixelFormat ? image.CloneAs(widened, options: null) : null;
        }
    }

    /// <summary>
    /// Decodes an entry in its default pixel format, except the inks of a CMYK page, which are only decoded on request: an
    /// encoder that stores them gets them as they are. CMYK pixels have no alpha, so a page with alpha is rejected by the
    /// decoder.
    /// </summary>
    private static Image Decode(ImageCollectionEntry entry, ImageConfiguration configuration, ImageEncoder encoder, CancellationToken cancellationToken)
    {
        var options = new ImageDecodeOptions { Configuration = configuration };
        if (entry.ColorModel != ImageColorModel.Cmyk || !encoder.StoresCmykPixels)
            return entry.Decode(options, cancellationToken);

        if (entry.BitsPerComponent > 8)
            return entry.Decode<Cmyk64>(options, cancellationToken);

        return entry.Decode<Cmyk32>(options, cancellationToken);
    }

    private readonly struct MaterializedEntry(Image image, bool ownsImage) : IDisposable
    {
        public Image Image => image;

        public void Dispose()
        {
            if (ownsImage)
            {
                image.Dispose();
            }
        }
    }
}
