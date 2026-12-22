using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The <see cref="ImageCollectionReader"/> of a KTX 2.0 file: its subresources, ordered by layer, face, level and depth
/// slice, are described from the structure of the file, and the texels of a subresource are read when it is decoded. What
/// the entries share (<see cref="Ktx2CollectionCache"/>) is kept until the collection is disposed.
/// </summary>
internal sealed class Ktx2CollectionReader : ImageCollectionReader
{
    private readonly Ktx2Texture _texture;
    private readonly Ktx2Subresource[] _subresources;
    private readonly Ktx2Output _output;
    private readonly ImageMetadata _metadata;
    private readonly long _structureEncodedBytes;
    private readonly long _structureMetadataBytes;

    private Ktx2CollectionReader(RandomAccessInput input, ImageConfiguration configuration, Ktx2Texture texture, Ktx2Subresource[] subresources, InputResourceTracker structure)
        : base(input, configuration)
    {
        _structureEncodedBytes = structure.EncodedBytes;
        _structureMetadataBytes = structure.MetadataBytes;
        Cache = new Ktx2CollectionCache(texture, configuration);
        _texture = texture;
        _subresources = subresources;
        _output = Ktx2Output.Create(texture);
        _metadata = Ktx2Output.CreateMetadata(texture);
    }

    public override ImageFormat Format => ImageFormat.Ktx2;

    /// <summary>Gets the kind: the subresources of a texture.</summary>
    public override ImageCollectionKind Kind => ImageCollectionKind.TextureSurfaces;

    public override int Count => _subresources.Length;

    /// <summary>Gets what the entries share.</summary>
    internal Ktx2CollectionCache Cache { get; }

    /// <summary>Reads the structure of the file and lists its subresources.</summary>
    /// <exception cref="ImageResourceLimitException">The texture has more subresources than <see cref="ImageResourceLimits.MaxFrames"/>.</exception>
    public static Ktx2CollectionReader Create(RandomAccessInput input, ImageConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(configuration);
        var context = new ImageCodecContext(configuration, "Texture", CancellationToken.None);
        var source = new RandomAccessSource(input, context, ImageFormat.Ktx2);
        var texture = Ktx2Texture.Read(source, context);
        Ktx2Decoder.EnsureDecodable(texture);
        var count = texture.SubresourceCount;
        if (count > configuration.Limits.MaxFrames)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Frames, configuration.Limits.MaxFrames, count);

        return new Ktx2CollectionReader(input, configuration, texture, [.. texture.EnumerateSubresources()], context.Tracker);
    }

    public override ImageCollectionEntryDescriptor GetDescriptor(int index)
    {
        var subresource = _subresources[index];
        var size = new Size(_texture.GetLevelWidth(subresource.MipLevel), _texture.GetLevelHeight(subresource.MipLevel));
        return new ImageCollectionEntryDescriptor(size, _output.DefaultPixelFormat, _output.ColorModel, _output.BitsPerComponent, _output.MayHaveTransparency, ImageFormat.Ktx2, Hotspot: null, _metadata.Clone(), subresource.ToTextureSurface(_texture.FaceCount == 6));
    }

    protected override Image DecodeCore(int index, RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context)
    {
        // The structure is read once for the collection, and charged to the limits of each decode
        context.Tracker.ChargeEncodedBytes(_structureEncodedBytes);
        context.Tracker.ChargeMetadataBytes(_structureMetadataBytes);
        context.Limits.EnsureCanvasWithinLimits(_texture.GetLevelWidth(0), _texture.GetLevelHeight(0));
        return Ktx2Decoder.DecodeCollectionEntry(source, _texture, _subresources[index], request, context, Cache);
    }

    protected override void DisposeCore() => Cache.Dispose();
}
