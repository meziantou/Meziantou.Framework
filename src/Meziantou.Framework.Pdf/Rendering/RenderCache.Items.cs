using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Colors;
using Meziantou.Framework.Pdf.Rendering.Graphics;
using Meziantou.Framework.Pdf.Rendering.Images;

namespace Meziantou.Framework.Pdf.Rendering;

/// <summary>
/// The large objects of the cache, which can be created again: the images, the cells of the tiling patterns and the
/// parsed contents. When the cache holds more than its limit, the ones used the longest ago are
/// dropped, except the ones a drawing is using.
/// </summary>
internal sealed partial class RenderCache
{
    // A content is kept parsed up to this length, in bytes
    private const int MaxParsedContentLength = 4 * 1024 * 1024;

    // The items of the cache, from the one used the longest ago to the last one used
    private readonly LinkedList<Item> _items = new();
    private readonly Dictionary<(PdfObject Value, PdfDictionary? ColorSpaces), Item> _images = new(ReferenceKeyComparer.Instance);
    private readonly Dictionary<PdfStream, Item> _contents = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<TileKey, Item> _tiles = [];

    // The contents that ran once: the ones that run again are kept parsed
    private readonly HashSet<PdfStream> _knownContents = new(ReferenceEqualityComparer.Instance);

    // The objects to dispose of with the item being created
    private List<IDisposable>? _itemDisposables;

    /// <summary>
    /// Gets an image of the document decoded with the color spaces of resources, decoding it when the cache does not have
    /// it; a failure is cached as <see langword="null"/>. The image stays in the cache until the lease is disposed of.
    /// </summary>
    public Lease<DecodedImage> RentImage(PdfStream stream, PdfDictionary? resources, Func<DecodedImage?> decode)
    {
        var key = ((PdfObject)stream, GetColorSpaces(resources));
        if (_images.TryGetValue(key, out var item))
            return Rent<DecodedImage>(item);

        item = CreateItem(decode, static image => image.Image);
        _images[key] = item;
        return Add<DecodedImage>(item, () => _images.Remove(key));
    }

    /// <summary>Gets an image that only one drawing uses, an inline image: it is disposed of with the lease.</summary>
    public Lease<DecodedImage> RentInlineImage(Func<DecodedImage?> decode) => new(this, CreateItem(decode, static image => image.Image));

    /// <summary>Gets the image of the cell of a tiling pattern, rendering it when the cache does not have it. The cells are kept for the page being rendered.</summary>
    public Lease<Image<Rgba32>> RentTile(TileKey key, Func<Image<Rgba32>> render)
    {
        if (_tiles.TryGetValue(key, out var item))
            return Rent<Image<Rgba32>>(item);

        // The cell is a content, which gets images, fonts and other cells from the cache
        var image = render();
        item = new Item { Value = image, Bytes = GetBytes(image), Disposables = { image } };
        _tiles[key] = item;
        return Add<Image<Rgba32>>(item, () => _tiles.Remove(key));
    }

    /// <summary>
    /// Gets the operations of a content stream that runs many times (a glyph procedure of a Type 3 font, a form), parsed
    /// once; <see langword="null"/> for a stream that is not kept, which is decoded and parsed each time it runs.
    /// </summary>
    /// <param name="stream">The content stream.</param>
    /// <param name="isRepeated">Whether the content is known to run many times: another one is kept from the second time it runs.</param>
    public ParsedContent? GetParsedContent(PdfStream stream, bool isRepeated)
    {
        if (_contents.TryGetValue(stream, out var item))
        {
            Touch(item);
            return (ParsedContent?)item.Value;
        }

        if (_knownContents.Add(stream) && !isRepeated)
            return null;

        var data = stream.GetDecodedData();
        var content = data.Length > MaxParsedContentLength ? null : ParsedContent.Parse(data);
        item = new Item { Value = content, Bytes = ObjectCost + (content?.MemorySize ?? 0) };
        _contents[stream] = item;
        Add<ParsedContent>(item, () => _contents.Remove(stream)).Dispose();
        return content;
    }

    private static long GetBytes(Image image) => (long)image.Width * image.Height * 4;

    /// <summary>Creates an item with what the creation tracks (<see cref="Track{T}(T)"/>); an invalid content gives an item without value.</summary>
    private Item CreateItem<T>(Func<T?> create, Func<T, Image> getImage)
        where T : class
    {
        var item = new Item { Bytes = ObjectCost };
        var previous = _itemDisposables;
        _itemDisposables = item.Disposables;
        try
        {
            if (create() is { } value)
            {
                item.Value = value;
                item.Bytes += GetBytes(getImage(value));
            }
        }
        catch (Exception ex) when (IsContentError(ex))
        {
        }
        catch
        {
            DisposeAll(item.Disposables);
            throw;
        }
        finally
        {
            _itemDisposables = previous;
        }

        return item;
    }

    /// <summary>Adds an item to the cache, and drops others when it holds too much.</summary>
    private Lease<T> Add<T>(Item item, Action remove)
        where T : class
    {
        item.Remove = remove;
        item.Node = _items.AddLast(item);
        CachedBytes += item.Bytes;
        var lease = new Lease<T>(this, item);
        for (var node = _items.First; node is not null && CachedBytes > maxCachedBytes;)
        {
            var next = node.Next;
            if (node.Value.Uses == 0)
            {
                Drop(node.Value);
            }

            node = next;
        }

        return lease;
    }

    private Lease<T> Rent<T>(Item item)
        where T : class
    {
        Touch(item);
        return new Lease<T>(this, item);
    }

    /// <summary>Makes an item the last one used.</summary>
    private void Touch(Item item)
    {
        if (item.Node is { Next: not null } node)
        {
            _items.Remove(node);
            _items.AddLast(node);
        }
    }

    private void Drop(Item item)
    {
        if (item.Node is { } node)
        {
            _items.Remove(node);
            item.Node = null;
            CachedBytes -= item.Bytes;
        }

        item.Remove?.Invoke();
        DisposeAll(item.Disposables);
    }

    private void Return(Item item)
    {
        item.Uses--;
        if (item.Uses == 0 && item.Node is null)
        {
            // An inline image, which is not in the cache
            DisposeAll(item.Disposables);
        }
    }

    private void DropTiles()
    {
        foreach (var item in _tiles.Values.ToArray())
        {
            Drop(item);
        }
    }

    private void DropItems()
    {
        while (_items.First is { } node)
        {
            Drop(node.Value);
        }

        _knownContents.Clear();
    }

    /// <summary>An object of the cache that a drawing uses: it is not disposed of before the lease is.</summary>
    internal sealed class Lease<T> : IDisposable
        where T : class
    {
        private readonly RenderCache _cache;
        private Item? _item;

        public Lease(RenderCache cache, Item item)
        {
            _cache = cache;
            _item = item;
            item.Uses++;
        }

        /// <summary>Gets the object, or <see langword="null"/> when it cannot be created.</summary>
        public T? Value => (T?)_item?.Value;

        public void Dispose()
        {
            if (_item is { } item)
            {
                _item = null;
                _cache.Return(item);
            }
        }
    }

    internal sealed class Item
    {
        public object? Value { get; set; }

        public long Bytes { get; set; }

        /// <summary>Gets or sets the number of leases of the item.</summary>
        public int Uses { get; set; }

        public List<IDisposable> Disposables { get; } = [];

        /// <summary>Gets or sets the action that removes the item from the dictionary it is in.</summary>
        public Action? Remove { get; set; }

        /// <summary>Gets or sets the position of the item in the cache; <see langword="null"/> when it is not in it.</summary>
        public LinkedListNode<Item>? Node { get; set; }
    }

    /// <summary>What the image of the cell of a tiling pattern depends on: the cell, the matrix from pattern space to its pixels, its size, the color of an uncolored pattern, the plate and the nesting it is rendered at.</summary>
    internal readonly struct TileKey(PdfStream cell, PdfMatrix matrix, int width, int height, RgbColor? color, string? plate, int depth) : IEquatable<TileKey>
    {
        public PdfStream Cell { get; } = cell;

        public PdfMatrix Matrix { get; } = matrix;

        public int Width { get; } = width;

        public int Height { get; } = height;

        public RgbColor? Color { get; } = color;

        public string? Plate { get; } = plate;

        public int Depth { get; } = depth;

        public bool Equals(TileKey other) => ReferenceEquals(Cell, other.Cell) && Matrix.Equals(other.Matrix) && Width == other.Width && Height == other.Height && Color.Equals(other.Color) && Plate == other.Plate && Depth == other.Depth;

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is TileKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Cell), Matrix, Width, Height, Color, Depth);
    }
}
