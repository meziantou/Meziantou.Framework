using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The header of a part of an OpenEXR file: the attributes the library reads, validated, and the geometry of its chunks
/// (OpenEXR File Layout, "Component Three: Header" and "Component Four: Offset Tables"). A single-part file has one.
/// </summary>
/// <remarks>
/// The attributes are given one by one (<see cref="ReadAttribute"/>) as the structure parser reaches them; <see cref="Complete"/>
/// then checks the required attributes and every rule that relates them. Every rejection of a file the library does not
/// read is made here, so that an identification reports it too.
/// </remarks>
internal sealed class ExrHeader
{
    /// <summary>The largest number of layers or parts an error message names.</summary>
    internal const int MaxNamesInMessage = 16;

    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private ExrChannel[]? _channels;
    private ExrCompressionMethod? _compression;
    private ExrBox? _dataWindow;
    private ExrBox? _levelWindow;
    private ExrBox? _displayWindow;
    private ExrLineOrder? _lineOrder;
    private bool _hasTiles;
    private int? _chunkCount;
    private string? _type;
    private int? _deepVersion;

    public ExrHeader(int versionField, int partIndex = 0)
    {
        VersionField = versionField;
        PartIndex = partIndex;
        IsTiled = (versionField & ExrFormat.SingleTileFlag) != 0;
    }

    /// <summary>Gets the version field (the version number in the low byte, the flags above).</summary>
    public int VersionField { get; }

    /// <summary>Gets the index of the part in the file (0 for a single-part file).</summary>
    public int PartIndex { get; }

    /// <summary>Gets a value indicating whether the file has several parts (bit 12 of the version field).</summary>
    public bool IsMultipart => (VersionField & ExrFormat.MultipartFlag) != 0;

    /// <summary>Gets the <c>name</c> attribute of the part, or <see langword="null"/>.</summary>
    public string? Name { get; private set; }

    /// <summary>Gets a value indicating whether the header has at least one attribute (a multi-part file ends its headers with an empty one).</summary>
    public bool HasAttributes => _names.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the part is stored as tiles: bit 9 of the version field for a single-part image,
    /// otherwise its <c>type</c> attribute (once <see cref="Complete"/> or <see cref="CompleteOtherPart"/> ran).
    /// </summary>
    public bool IsTiled { get; private set; }

    /// <summary>Gets a value indicating whether the part holds deep data (once <see cref="Complete"/> or <see cref="CompleteOtherPart"/> ran).</summary>
    public bool IsDeep { get; private set; }

    /// <summary>Gets the longest attribute, type or channel name the file may have.</summary>
    public int MaxNameLength => (VersionField & ExrFormat.LongNamesFlag) != 0 ? ExrFormat.LongNameMaxLength : ExrFormat.ShortNameMaxLength;

    /// <summary>Gets the channels, sorted by name (the order of their samples in a chunk).</summary>
    public IReadOnlyList<ExrChannel> Channels => _channels ?? [];

    /// <summary>Gets the role of each channel of <see cref="Channels"/>.</summary>
    public ExrChannelRole[] Roles { get; private set; } = [];

    public ExrCompressionMethod Compression => _compression ?? ExrCompressionMethod.None;

    /// <summary>
    /// Gets the window of the stored pixels that are decoded: the data window of the file, or the data window of the level
    /// <see cref="OpenExrDecodingOptions.LevelX"/> and <see cref="OpenExrDecodingOptions.LevelY"/> select.
    /// </summary>
    public ExrBox DataWindow => _levelWindow ?? _dataWindow ?? default;

    /// <summary>Gets the data window of the file (the full-resolution level).</summary>
    public ExrBox FileDataWindow => _dataWindow ?? default;

    /// <summary>Gets the index along x of the level that is decoded (0 for the full resolution).</summary>
    public int LevelX { get; private set; }

    /// <summary>Gets the index along y of the level that is decoded (0 for the full resolution).</summary>
    public int LevelY { get; private set; }

    /// <summary>Gets the index in the offset table of the first chunk of the level that is decoded.</summary>
    public long LevelFirstChunk { get; private set; }

    /// <summary>Gets the <c>preview</c> attribute: its size and its 8-bit RGBA pixels, or <see langword="null"/> when the file has none or the pixels are not kept.</summary>
    public (Size Size, byte[] Pixels)? Preview { get; private set; }

    public ExrBox DisplayWindow => _displayWindow ?? default;

    /// <summary>
    /// Gets the window the decoded image covers: the display window, or the data window with
    /// <see cref="OpenExrWindowMode.DataWindow"/>. Its corner (<see cref="ExrBox.MinX"/>, <see cref="ExrBox.MinY"/>) is the
    /// pixel (0, 0) of the image.
    /// </summary>
    public ExrBox ImageWindow { get; private set; }

    /// <summary>Gets a value indicating whether the data window covers the whole image (no pixel is left transparent black).</summary>
    public bool DataWindowCoversImage => DataWindow.Contains(ImageWindow);

    public ExrLineOrder LineOrder => _lineOrder ?? ExrLineOrder.IncreasingY;

    /// <summary>Gets the width of a tile.</summary>
    public int TileWidth { get; private set; }

    /// <summary>Gets the height of a tile.</summary>
    public int TileHeight { get; private set; }

    public ExrLevelMode LevelMode { get; private set; }

    /// <summary>Gets a value indicating whether the sizes of the levels are rounded up (<c>ROUND_UP</c>).</summary>
    public bool RoundsLevelsUp { get; private set; }

    /// <summary>Gets the <c>chromaticities</c> attribute (red, green, blue and white x and y), or <see langword="null"/>.</summary>
    public float[]? Chromaticities { get; private set; }

    /// <summary>Gets a value indicating whether the image is a luminance image (a <c>Y</c> channel) rather than RGB.</summary>
    public bool IsLuminance { get; private set; }

    /// <summary>Gets a value indicating whether the image has an alpha channel.</summary>
    public bool HasAlpha { get; private set; }

    /// <summary>Gets a value indicating whether every channel of the image holds <see cref="ExrPixelType.Half"/> samples.</summary>
    public bool IsHalfOnly { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the image is decoded to <see cref="PixelFormat.RgbaHalf"/>: every channel holds HALF
    /// samples and there is no alpha channel (the colors divided by alpha need the precision of a float to be multiplied
    /// back to the same halves). A deep image is composited in single precision.
    /// </summary>
    public bool UsesHalfPixels => IsHalfOnly && !HasAlpha && !IsDeep;

    /// <summary>Gets the number of scan lines per chunk of a scan-line image.</summary>
    public int LinesPerChunk { get; private set; }

    /// <summary>Gets the number of chunks of the image: the number of entries of the offset table.</summary>
    public long ChunkCount { get; private set; }

    /// <summary>Gets the number of chunks of the full-resolution level (all of them for a scan-line image).</summary>
    public long FirstLevelChunkCount { get; private set; }

    /// <summary>Gets the number of levels along x of a tiled image.</summary>
    public int XLevelCount { get; private set; }

    /// <summary>Gets the number of levels along y of a tiled image.</summary>
    public int YLevelCount { get; private set; }

    /// <summary>Gets the size of the uncompressed data of the largest chunk.</summary>
    public long MaxChunkDataLength { get; private set; }

    /// <summary>Reads one attribute of the header.</summary>
    /// <param name="name">The attribute name.</param>
    /// <param name="type">The attribute type name.</param>
    /// <param name="value">The value, or an empty span when <see cref="IsRead"/> is <see langword="false"/> for the name.</param>
    /// <param name="metadata">What the channels are charged to, each one before it is created.</param>
    public void ReadAttribute(string name, string type, ReadOnlySpan<byte> value, DecodedMetadataBuilder metadata)
    {
        AddName(name);
        switch (name)
        {
            case "channels":
                ExpectType(name, type, "chlist");
                _channels = ReadChannels(value, metadata);
                break;

            case "compression":
                ExpectType(name, type, "compression");
                ExpectSize(name, value, 1);
                if (value[0] > (byte)ExrCompressionMethod.Zstd)
                    throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the compression {value[0]} is not defined."));

                _compression = (ExrCompressionMethod)value[0];
                break;

            case "dataWindow":
                ExpectType(name, type, "box2i");
                _dataWindow = ReadBox(name, value);
                break;

            case "displayWindow":
                ExpectType(name, type, "box2i");
                _displayWindow = ReadBox(name, value);
                break;

            case "lineOrder":
                ExpectType(name, type, "lineOrder");
                ExpectSize(name, value, 1);
                if (value[0] > (byte)ExrLineOrder.RandomY)
                    throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the line order {value[0]} is not defined."));

                _lineOrder = (ExrLineOrder)value[0];
                break;

            case "tiles":
                ExpectType(name, type, "tiledesc");
                ReadTiles(value);
                break;

            case "chromaticities":
                ExpectType(name, type, "chromaticities");
                ExpectSize(name, value, 32);
                var chromaticities = new float[8];
                for (var i = 0; i < chromaticities.Length; i++)
                {
                    chromaticities[i] = BinaryPrimitives.ReadSingleLittleEndian(value[(i * 4)..]);
                }

                Chromaticities = chromaticities;
                break;

            case "type":
                ExpectType(name, type, "string");
                _type = Encoding.Latin1.GetString(value);
                break;

            case "name":
                ExpectType(name, type, "string");
                Name = Encoding.UTF8.GetString(value);
                break;

            case "version":
                ExpectType(name, type, "int");
                ExpectSize(name, value, 4);
                _deepVersion = BinaryPrimitives.ReadInt32LittleEndian(value);
                break;

            case "preview":
                ExpectType(name, type, "preview");
                Preview = (GetPreviewSize(value, value.Length), value[8..].ToArray());
                break;

            case "chunkCount":
                ExpectType(name, type, "int");
                ExpectSize(name, value, 4);
                _chunkCount = BinaryPrimitives.ReadInt32LittleEndian(value);
                break;
        }
    }

    /// <summary>Determines whether the value of an attribute is read (the structure parser skips the other values).</summary>
    public static bool IsRead(string name) => name is "channels" or "compression" or "dataWindow" or "displayWindow" or "lineOrder" or "tiles" or "chromaticities" or "type" or "chunkCount" or "name" or "version";

    /// <summary>Checks the header once every attribute is read and computes the geometry of the chunks.</summary>
    /// <param name="limits">The resource limits of the operation.</param>
    /// <param name="options">The channels and the window the image is decoded from.</param>
    public void Complete(ImageResourceLimits limits, OpenExrDecodingOptions options)
    {
        ResolveType();
        if (IsDeep && options.DeepData == OpenExrDeepDataMode.Reject)
            throw ExrFormat.Unsupported("The OpenEXR image holds deep data: a list of samples per pixel, whose depths would be lost. Set the DeepData of ImageConfiguration.OpenExrDecoding to flatten them.", "Deep data");

        if (_channels is null)
            throw MissingAttribute("channels");

        if (_compression is null)
            throw MissingAttribute("compression");

        if (_dataWindow is null)
            throw MissingAttribute("dataWindow");

        if (_displayWindow is null)
            throw MissingAttribute("displayWindow");

        if (_lineOrder is null)
            throw MissingAttribute("lineOrder");

        if (IsTiled && !_hasTiles)
            throw MissingAttribute("tiles");

        var data = _dataWindow.Value;
        var display = _displayWindow.Value;
        if (data.Width <= 0 || data.Height <= 0)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the data window ({data.MinX}, {data.MinY}) - ({data.MaxX}, {data.MaxY}) is empty."));

        if (display.Width <= 0 || display.Height <= 0)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the display window ({display.MinX}, {display.MinY}) - ({display.MaxX}, {display.MaxY}) is empty."));

        if (_channels.Length == 0)
            throw ExrFormat.Invalid("the channel list is empty.");

        foreach (var channel in _channels)
        {
            if (IsTiled && (channel.XSampling != 1 || channel.YSampling != 1))
                throw ExrFormat.Invalid($"the channel '{channel.Name}' of a tiled image is sub-sampled.");

            if (MathMod(data.MinX, channel.XSampling) != 0 || MathMod(data.MinY, channel.YSampling) != 0 || data.Width % channel.XSampling != 0 || data.Height % channel.YSampling != 0)
                throw ExrFormat.Invalid($"the data window is not a whole number of samples of the channel '{channel.Name}'.");
        }

        if (IsDeep)
        {
            if (Compression is not (ExrCompressionMethod.None or ExrCompressionMethod.Rle or ExrCompressionMethod.Zips or ExrCompressionMethod.Zstd))
                throw ExrFormat.Invalid($"the compression {ExrFormat.GetName(Compression)} is not valid for deep data.");

            if (_deepVersion is not (null or 1))
                throw ExrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The OpenEXR deep data have the version {_deepVersion}; only version 1 is supported."), "Deep data version");
        }

        if (!ExrFormat.IsDecodable(Compression))
            throw ExrFormat.Unsupported($"The OpenEXR image is compressed with {ExrFormat.GetName(Compression)}, which is not supported.", "Compression: " + ExrFormat.GetName(Compression));

        if (Compression is ExrCompressionMethod.Htj2k256 or ExrCompressionMethod.Htj2k32)
        {
            // Every channel is a component of the codestream; the 32-bit ones need more bit-planes than the block decoder has
            foreach (var channel in Channels)
            {
                if (channel.PixelType != ExrPixelType.Half)
                    throw ExrFormat.Unsupported($"The OpenEXR image is compressed with {ExrFormat.GetName(Compression)} and has the {(channel.PixelType == ExrPixelType.Float ? "FLOAT" : "UINT")} channel '{channel.Name}'; only HALF channels are supported with this compression.", "Compression: " + ExrFormat.GetName(Compression) + " with 32-bit channels");
            }
        }

        ResolveRoles(options.Layer);
        if (IsDeep && (!HasAlpha || !Roles.Contains(ExrChannelRole.Depth)))
            throw ExrFormat.Unsupported("The OpenEXR deep image has no Z channel or no alpha channel: its samples cannot be flattened.", "Deep data without depth or alpha");

        if (options.LevelX != 0 || options.LevelY != 0)
        {
            // A level is the image of its own data window: the windows of the file do not apply to it
            SelectLevel(limits, options.LevelX, options.LevelY);
            return;
        }

        if (options.WindowMode == OpenExrWindowMode.DisplayWindow && !display.Contains(data))
            throw ExrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The OpenEXR image has pixels outside its display window: the data window ({data.MinX}, {data.MinY}) - ({data.MaxX}, {data.MaxY}) is not inside the display window ({display.MinX}, {display.MinY}) - ({display.MaxX}, {display.MaxY}), and they would be lost. Set the WindowMode of ImageConfiguration.OpenExrDecoding to crop them or to decode the data window."), "Pixels outside the display window");

        ImageWindow = options.WindowMode == OpenExrWindowMode.DataWindow ? data : display;
        EnsureWithinLimits(limits, ImageWindow);
        if (options.WindowMode != OpenExrWindowMode.DisplayWindow)
        {
            // Every chunk of the data window is decoded, also those the image does not show
            EnsureWithinLimits(limits, data);
        }

        ComputeChunks();

        // The channels a layer ignores are decompressed with the chunk: many of them make a chunk larger than a buffer
        if (MaxChunkDataLength > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(limits);

        if (_chunkCount is { } declared && declared != ChunkCount)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the chunkCount attribute is {declared}, but the image has {ChunkCount} chunks."));
    }

    /// <summary>
    /// Checks the header of a part of a multi-part file that is not decoded: its type and the number of its chunks, which
    /// give the size of its offset table.
    /// </summary>
    public void CompleteOtherPart()
    {
        ResolveType();
        if (_chunkCount is not { } count)
            throw MissingAttribute("chunkCount");

        if (count < 0)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the chunkCount attribute is {count}."));

        ChunkCount = count;
    }

    /// <summary>Checks the type of the part against the version field, and the attributes a multi-part file requires.</summary>
    private void ResolveType()
    {
        if (IsMultipart)
        {
            if (_type is null)
                throw MissingAttribute("type");

            if (Name is null)
                throw MissingAttribute("name");

            if (_chunkCount is null)
                throw MissingAttribute("chunkCount");
        }

        if (_type is null)
        {
            if ((VersionField & ExrFormat.NonImageFlag) != 0)
                throw MissingAttribute("type");

            return;
        }

        (IsTiled, IsDeep) = _type switch
        {
            "scanlineimage" => (false, false),
            "tiledimage" => (true, false),
            "deepscanline" => (false, true),
            "deeptile" => (true, true),
            _ => throw ExrFormat.Invalid($"the type attribute '{_type}' is not defined."),
        };

        if (IsDeep && (VersionField & ExrFormat.NonImageFlag) == 0)
            throw ExrFormat.Invalid($"the type attribute '{_type}' is deep data, but the non-image flag of the version field is not set.");

        if (!IsMultipart && !IsDeep && IsTiled != ((VersionField & ExrFormat.SingleTileFlag) != 0))
            throw ExrFormat.Invalid($"the type attribute '{_type}' contradicts the tile flag of the version field.");

        if (!IsMultipart && IsDeep && (VersionField & ExrFormat.SingleTileFlag) != 0)
            throw ExrFormat.Invalid("the tile flag of the version field is set for deep data.");
    }

    /// <summary>Gets the size of a level of a tiled image along one axis.</summary>
    public int GetLevelSize(int level, bool horizontal)
    {
        var size = horizontal ? FileDataWindow.Width : FileDataWindow.Height;
        var result = RoundsLevelsUp ? (size + (1L << level) - 1) >> level : size >> level;
        return (int)Math.Max(result, 1);
    }

    /// <summary>Gets the number of tiles of a level along one axis.</summary>
    public int GetTileCount(int level, bool horizontal)
    {
        var tile = horizontal ? TileWidth : TileHeight;
        return (int)(((long)GetLevelSize(level, horizontal) + tile - 1) / tile);
    }

    /// <summary>Gets the index in the offset table of the first tile of a level.</summary>
    public long GetFirstTileIndex(int levelX, int levelY)
    {
        long index = 0;
        switch (LevelMode)
        {
            case ExrLevelMode.OneLevel:
                return 0;

            case ExrLevelMode.MipmapLevels:
                for (var level = 0; level < levelX; level++)
                {
                    index += (long)GetTileCount(level, horizontal: true) * GetTileCount(level, horizontal: false);
                }

                return index;

            default:
                for (var ly = 0; ly <= levelY; ly++)
                {
                    for (var lx = 0; lx < XLevelCount; lx++)
                    {
                        if (ly == levelY && lx == levelX)
                            return index;

                        index += (long)GetTileCount(lx, horizontal: true) * GetTileCount(ly, horizontal: false);
                    }
                }

                return index;
        }
    }

    /// <summary>Gets the number of samples of a channel along y in the lines <paramref name="y0"/> to <paramref name="y0"/> + <paramref name="lines"/> - 1.</summary>
    public static int GetSampleLineCount(ExrChannel channel, int y0, int lines)
    {
        // Lines y with y mod ySampling = 0 (mathematical modulo)
        var first = y0 + MathMod(-(long)y0, channel.YSampling);
        var last = (long)y0 + lines - 1;
        return first > last ? 0 : (int)((last - first) / channel.YSampling) + 1;
    }

    /// <summary>Gets the size of the uncompressed data of a chunk.</summary>
    public long GetChunkDataLength(int width, int y0, int lines)
    {
        long length = 0;
        foreach (var channel in Channels)
        {
            length += (long)channel.BytesPerSample * (width / channel.XSampling) * GetSampleLineCount(channel, y0, lines);
        }

        return length;
    }

    private static long MathMod(long value, long modulus)
    {
        var result = value % modulus;
        return result < 0 ? result + modulus : result;
    }

    private static void EnsureWithinLimits(ImageResourceLimits limits, ExrBox window)
    {
        EnsureRepresentable(limits, window);
        limits.EnsureCanvasWithinLimits(window.Width, window.Height);
    }

    private static void EnsureRepresentable(ImageResourceLimits limits, ExrBox window)
    {
        if (window.Width > int.MaxValue)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Width, limits.MaxWidth, window.Width);

        if (window.Height > int.MaxValue)
            throw new ImageResourceLimitException(ImageResourceLimitKind.Height, limits.MaxHeight, window.Height);
    }

    /// <summary>Splits a channel name into its layer (up to its last dot, empty for the default layer) and its base name.</summary>
    private static (string Layer, string BaseName) SplitName(string name)
    {
        var dot = name.LastIndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? (string.Empty, name) : (name[..dot], name[(dot + 1)..]);
    }

    private static ExrChannelRole? GetColorRole(string baseName) => baseName switch
    {
        "R" => ExrChannelRole.Red,
        "G" => ExrChannelRole.Green,
        "B" => ExrChannelRole.Blue,
        "A" => ExrChannelRole.Alpha,
        "Y" => ExrChannelRole.Luminance,
        _ => null,
    };

    private static string DescribeLayer(string layer) => layer.Length == 0 ? "the default layer" : $"the layer '{layer}'";

    /// <summary>Describes the layers of the file that have a color channel, for the message of a layer that has none.</summary>
    private string DescribeColorLayers()
    {
        var layers = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in _channels!)
        {
            var (layer, baseName) = SplitName(channel.Name);
            if (baseName is "R" or "G" or "B" or "Y" && seen.Add(layer) && layers.Count < MaxNamesInMessage)
            {
                layers.Add(layer);
            }
        }

        return layers.Count == 0
            ? "no layer of the file has one"
            : "the layers with color channels are " + JoinNames(layers.Select(DescribeLayer), seen.Count);
    }

    /// <summary>Joins the first names of a list for a message, which does not grow with the file.</summary>
    /// <param name="names">The names; the first <see cref="MaxNamesInMessage"/> are written.</param>
    /// <param name="count">The number of names of the file.</param>
    internal static string JoinNames(IEnumerable<string> names, int count)
    {
        var list = string.Join(", ", names.Take(MaxNamesInMessage));
        return count <= MaxNamesInMessage ? list : string.Create(CultureInfo.InvariantCulture, $"{list} and {count - MaxNamesInMessage} more");
    }

    /// <summary>
    /// Gives each channel its role: with no layer, every channel must be a color or alpha; with a layer, its colors and
    /// alpha are decoded and the other channels are ignored.
    /// </summary>
    private void ResolveRoles(string? layer)
    {
        var roles = new ExrChannelRole[_channels!.Length];
        var seen = 0;
        var isHalfOnly = true;
        var hasChroma = false;
        var hasX = false;
        for (var i = 0; i < roles.Length; i++)
        {
            var channel = _channels[i];
            ExrChannelRole role;
            if (IsDeep && channel.Name is "Z" or "ZBack")
            {
                // The depths of the samples, which flattening consumes
                roles[i] = channel.Name == "Z" ? ExrChannelRole.Depth : ExrChannelRole.DepthBack;
                continue;
            }

            if (layer is null)
            {
                role = GetColorRole(channel.Name) ?? throw ExrFormat.Unsupported($"The OpenEXR image has the channel '{channel.Name}', which is not one of R, G, B, A and Y: it would be lost. Set the Layer of ImageConfiguration.OpenExrDecoding to decode one layer and ignore the other channels.", "Extra channels");
            }
            else
            {
                var (channelLayer, baseName) = SplitName(channel.Name);
                if (!string.Equals(channelLayer, layer, StringComparison.Ordinal))
                {
                    role = ExrChannelRole.Ignored;
                }
                else
                {
                    hasChroma |= baseName is "RY" or "BY";
                    hasX |= baseName == "X";
                    role = GetColorRole(baseName) ?? ExrChannelRole.Ignored;
                }
            }

            roles[i] = role;
            if (role == ExrChannelRole.Ignored)
                continue;

            if (channel.XSampling != 1 || channel.YSampling != 1)
                throw ExrFormat.Unsupported($"The OpenEXR channel '{channel.Name}' is sub-sampled, which is not supported.", "Sub-sampled channels");

            seen |= 1 << (int)role;
            isHalfOnly &= channel.PixelType == ExrPixelType.Half;
        }

        const int Rgb = (1 << (int)ExrChannelRole.Red) | (1 << (int)ExrChannelRole.Green) | (1 << (int)ExrChannelRole.Blue);
        const int Luminance = 1 << (int)ExrChannelRole.Luminance;
        if (layer is not null && hasChroma)
            throw ExrFormat.Unsupported($"The OpenEXR file has chroma channels (RY, BY) in {DescribeLayer(layer)}, which are not supported: its colors would be lost.", "Luminance-chroma channels");

        if (layer is not null && hasX && (seen & Luminance) != 0)
            throw ExrFormat.Unsupported($"The OpenEXR file has X and Y channels in {DescribeLayer(layer)}: they are the components of a vector (a normal, a position) or CIE XYZ colors, not a luminance.", "Ambiguous layer");

        if ((seen & Luminance) != 0 && (seen & Rgb) != 0)
        {
            throw layer is null
                ? ExrFormat.Unsupported("The OpenEXR image has both RGB channels and a luminance channel (Y): one of them would be lost.", "Extra channels")
                : ExrFormat.Unsupported($"The OpenEXR file has both RGB channels and a luminance channel (Y) in {DescribeLayer(layer)}: one of them would be lost.", "Extra channels");
        }

        if (layer is not null && seen == 0)
            throw ExrFormat.Unsupported($"The OpenEXR file has no color channel (R, G, B or Y) in {DescribeLayer(layer)}: {DescribeColorLayers()}.", "Missing layer");

        if ((seen & (Rgb | Luminance)) == 0)
            throw ExrFormat.Unsupported("The OpenEXR image has no color channel (R, G, B or Y).", "Alpha-only image");

        Roles = roles;
        IsLuminance = (seen & Luminance) != 0;
        HasAlpha = (seen & (1 << (int)ExrChannelRole.Alpha)) != 0;
        IsHalfOnly = isHalfOnly;
    }

    /// <summary>Selects a level other than the full resolution, which becomes the data window and the image.</summary>
    private void SelectLevel(ImageResourceLimits limits, int levelX, int levelY)
    {
        var exists = LevelMode switch
        {
            ExrLevelMode.MipmapLevels => IsTiled && levelX == levelY,
            ExrLevelMode.RipmapLevels => IsTiled,
            _ => false,
        };

        if (IsTiled)
        {
            // The limits apply to the level, not to the full resolution; the sizes of the levels and of the tiles are integers
            EnsureRepresentable(limits, FileDataWindow);
        }

        ComputeChunks();
        if (!exists || levelX >= XLevelCount || levelY >= YLevelCount)
        {
            var levels = !IsTiled || LevelMode == ExrLevelMode.OneLevel
                ? "it has one level"
                : LevelMode == ExrLevelMode.MipmapLevels
                    ? string.Create(CultureInfo.InvariantCulture, $"it has the mipmap levels (0, 0) to ({XLevelCount - 1}, {YLevelCount - 1})")
                    : string.Create(CultureInfo.InvariantCulture, $"it has the ripmap levels (0 to {XLevelCount - 1}, 0 to {YLevelCount - 1})");
            throw ExrFormat.Unsupported(string.Create(CultureInfo.InvariantCulture, $"The OpenEXR image has no level ({levelX}, {levelY}): {levels}."), "Missing level");
        }

        var data = FileDataWindow;
        var level = new ExrBox(data.MinX, data.MinY, data.MinX + GetLevelSize(levelX, horizontal: true) - 1, data.MinY + GetLevelSize(levelY, horizontal: false) - 1);
        _levelWindow = level;
        ImageWindow = level;
        EnsureWithinLimits(limits, level);
        LevelX = levelX;
        LevelY = levelY;
        LevelFirstChunk = GetFirstTileIndex(levelX, levelY);
        FirstLevelChunkCount = (long)GetTileCount(levelX, horizontal: true) * GetTileCount(levelY, horizontal: false);
        if (MaxChunkDataLength > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(limits);

        if (_chunkCount is { } declared && declared != ChunkCount)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the chunkCount attribute is {declared}, but the image has {ChunkCount} chunks."));
    }

    /// <summary>Validates the value of a <c>preview</c> attribute (its width and height, then its RGBA bytes) without its pixels.</summary>
    /// <param name="name">The name of the attribute.</param>
    /// <param name="type">The type of the attribute.</param>
    /// <param name="value">The first bytes of the value: 8, or the whole value when it is shorter.</param>
    /// <param name="length">The length of the value.</param>
    public void ReadSkippedPreview(string name, string type, ReadOnlySpan<byte> value, int length)
    {
        AddName(name);
        ExpectType(name, type, "preview");
        _ = GetPreviewSize(value, length);
    }

    private void AddName(string name)
    {
        if (!_names.Add(name))
            throw ExrFormat.Invalid($"the header has two attributes named '{name}'.");
    }

    private static Size GetPreviewSize(ReadOnlySpan<byte> value, int length)
    {
        if (length < 8)
            throw ExrFormat.Invalid("the preview attribute is too short.");

        var width = BinaryPrimitives.ReadUInt32LittleEndian(value);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(value[4..]);
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || (ulong)width * height * 4 != (ulong)(length - 8))
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the preview attribute of {length} bytes does not hold an image of {width}x{height} pixels."));

        return new Size((int)width, (int)height);
    }

    private void ComputeChunks()
    {
        var data = FileDataWindow;
        var width = (int)Math.Min(data.Width, int.MaxValue);
        if (!IsTiled)
        {
            LinesPerChunk = ExrFormat.GetLinesPerChunk(Compression);
            ChunkCount = (data.Height + LinesPerChunk - 1) / LinesPerChunk;
            FirstLevelChunkCount = ChunkCount;
            var lines = (int)Math.Min(LinesPerChunk, data.Height);

            // The largest chunk: every channel has at most ceil(lines / ySampling) lines in it
            long max = 0;
            foreach (var channel in Channels)
            {
                max += (long)channel.BytesPerSample * (width / channel.XSampling) * ((lines + channel.YSampling - 1) / channel.YSampling);
            }

            MaxChunkDataLength = max;
            return;
        }

        XLevelCount = 1;
        YLevelCount = 1;
        if (LevelMode == ExrLevelMode.MipmapLevels)
        {
            XLevelCount = YLevelCount = GetLevelCount(Math.Max(data.Width, data.Height));
        }
        else if (LevelMode == ExrLevelMode.RipmapLevels)
        {
            XLevelCount = GetLevelCount(data.Width);
            YLevelCount = GetLevelCount(data.Height);
        }

        long count = 0;
        if (LevelMode == ExrLevelMode.RipmapLevels)
        {
            long columns = 0;
            for (var lx = 0; lx < XLevelCount; lx++)
            {
                columns += GetTileCount(lx, horizontal: true);
            }

            long rows = 0;
            for (var ly = 0; ly < YLevelCount; ly++)
            {
                rows += GetTileCount(ly, horizontal: false);
            }

            count = MultiplySaturating(columns, rows);
        }
        else
        {
            for (var level = 0; level < XLevelCount; level++)
            {
                count += (long)GetTileCount(level, horizontal: true) * GetTileCount(level, horizontal: false);
            }
        }

        ChunkCount = count;
        FirstLevelChunkCount = (long)GetTileCount(0, horizontal: true) * GetTileCount(0, horizontal: false);
        long bytesPerPixel = 0;
        foreach (var channel in Channels)
        {
            bytesPerPixel += channel.BytesPerSample;
        }

        MaxChunkDataLength = MultiplySaturating(Math.Min(TileWidth, data.Width) * Math.Min(TileHeight, data.Height), bytesPerPixel);
    }

    // A saturated count or length is larger than any buffer: it is rejected where the buffer is sized
    private static long MultiplySaturating(long left, long right) => (long)Int128.Min((Int128)left * right, long.MaxValue);

    private int GetLevelCount(long size)
    {
        // floor(log2(size)) + 1, or ceil(log2(size)) + 1 with ROUND_UP
        var floor = 63 - BitOperations.LeadingZeroCount((ulong)size);
        var log = RoundsLevelsUp && (size & (size - 1)) != 0 ? floor + 1 : floor;
        return log + 1;
    }

    private void ReadTiles(ReadOnlySpan<byte> value)
    {
        ExpectSize("tiles", value, 9);
        var width = BinaryPrimitives.ReadUInt32LittleEndian(value);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(value[4..]);
        var mode = value[8];
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the tile size {width}x{height} is not valid."));

        var levelMode = mode & 0x0F;
        var roundingMode = mode >> 4;
        if (levelMode > (int)ExrLevelMode.RipmapLevels || roundingMode > 1)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the tile mode 0x{mode:X2} is not defined."));

        TileWidth = (int)width;
        TileHeight = (int)height;
        LevelMode = (ExrLevelMode)levelMode;
        RoundsLevelsUp = roundingMode == 1;
        _hasTiles = true;
    }

    private ExrChannel[] ReadChannels(ReadOnlySpan<byte> value, DecodedMetadataBuilder metadata)
    {
        var channels = new List<ExrChannel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        while (true)
        {
            if (offset >= value.Length)
                throw ExrFormat.Invalid("the channel list does not end with a null byte.");

            if (value[offset] == 0)
            {
                if (offset + 1 != value.Length)
                    throw ExrFormat.Invalid("the channel list has data after its end.");

                break;
            }

            var end = value[offset..].IndexOf((byte)0);
            if (end < 0)
                throw ExrFormat.Invalid("a channel name does not end with a null byte.");

            if (end > MaxNameLength)
                throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"a channel name has {end} bytes; at most {MaxNameLength} are allowed."));

            // Each channel is kept as an object with its name
            metadata.Charge(DecodedMetadataBuilder.EntryOverheadBytes);
            var name = Encoding.UTF8.GetString(value.Slice(offset, end));
            offset += end + 1;
            if (value.Length - offset < 16)
                throw ExrFormat.Invalid($"the description of the channel '{name}' is truncated.");

            var type = BinaryPrimitives.ReadInt32LittleEndian(value[offset..]);
            var pLinear = value[offset + 4];
            var xSampling = BinaryPrimitives.ReadInt32LittleEndian(value[(offset + 8)..]);
            var ySampling = BinaryPrimitives.ReadInt32LittleEndian(value[(offset + 12)..]);
            offset += 16;
            if (type is < 0 or > 2)
                throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the pixel type {type} of the channel '{name}' is not defined."));

            if (pLinear > 1)
                throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the pLinear field of the channel '{name}' is {pLinear}; 0 or 1 is expected."));

            if (xSampling < 1 || ySampling < 1)
                throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the sampling {xSampling}x{ySampling} of the channel '{name}' is not valid."));

            if (!names.Add(name))
                throw ExrFormat.Invalid($"the channel list has two channels named '{name}'.");

            channels.Add(new ExrChannel(name, (ExrPixelType)type, pLinear == 1, xSampling, ySampling));
        }

        // The samples of a chunk follow the order of the names (byte-wise), whatever the order of the list
        channels.Sort(static (left, right) => CompareNames(left.Name, right.Name));
        return [.. channels];
    }

    // The order of the UTF-8 bytes is the order of the scalar values; an invalid UTF-16 sequence is encoded as U+FFFD, which
    // EnumerateRunes also yields
    private static int CompareNames(string left, string right)
    {
        var rightRunes = right.EnumerateRunes();
        foreach (var leftRune in left.EnumerateRunes())
        {
            if (!rightRunes.MoveNext())
                return 1;

            var comparison = leftRune.Value.CompareTo(rightRunes.Current.Value);
            if (comparison != 0)
                return comparison;
        }

        return rightRunes.MoveNext() ? -1 : 0;
    }

    private static ExrBox ReadBox(string name, ReadOnlySpan<byte> value)
    {
        ExpectSize(name, value, 16);
        return new ExrBox(
            BinaryPrimitives.ReadInt32LittleEndian(value),
            BinaryPrimitives.ReadInt32LittleEndian(value[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(value[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(value[12..]));
    }

    private static void ExpectType(string name, string type, string expected)
    {
        if (!string.Equals(type, expected, StringComparison.Ordinal))
            throw ExrFormat.Invalid($"the attribute '{name}' has the type '{type}'; '{expected}' is expected.");
    }

    private static void ExpectSize(string name, ReadOnlySpan<byte> value, int expected)
    {
        if (value.Length != expected)
            throw ExrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"the attribute '{name}' has {value.Length} bytes; {expected} are expected."));
    }

    private static InvalidImageContentException MissingAttribute(string name) => ExrFormat.Invalid($"the required attribute '{name}' is missing.");
}
