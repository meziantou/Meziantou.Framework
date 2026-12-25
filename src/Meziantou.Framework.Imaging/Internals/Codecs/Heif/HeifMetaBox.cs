using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The content of the <c>meta</c> box of an AVIF file (ISO/IEC 14496-12, section 8.11, and ISO/IEC 23008-12): the items, their
/// references and the item properties. The box is parsed from memory; the properties and the <c>idat</c> box are kept as
/// ranges of the box payload.
/// </summary>
internal sealed class HeifMetaBox
{
    // The largest number of items and of item references of a file: a grid has at most 65,535 tiles. Each item and each
    // reference is an object of a few hundred bytes, which a few bytes of the box describe
    public const int MaxItems = 131_072;

    private readonly Dictionary<uint, HeifItem> _items = [];
    private readonly List<HeifItemReference> _references = [];
    private readonly List<(uint Type, int Offset, int Length)> _properties = [];

    // The images of a file are built from its images: the tiles and the input images that are resolved, each counted once
    // for each use. A file whose images each have their own items, as real files have, uses each item once
    private const int MaxImageUses = 1 << 20;

    // The references of each item, by the ordinal of the item: the references of the item i are the elements
    // [starts[i], starts[i + 1]) of the array
    private (int[] Starts, HeifItemReference[] References)? _referencesFrom;
    private (int[] Starts, HeifItemReference[] References)? _referencesTo;

    // The input images of each item, by its ordinal: its first 'dimg' reference, and whether it has several ones
    private (HeifItemReference? Reference, bool HasSeveral)[]? _inputs;

    // What was read of a property that items share, by the index of the property. Its size is not bounded: a property that
    // many items or references lead to is read once
    private readonly Dictionary<int, (HeifSampleFormat Format, ExceptionDispatchInfo? Error)> _sampleFormats = [];
    private readonly Dictionary<int, bool?> _alphaAuxiliaryTypes = [];
    private int _imageUses;

    private HeifMetaBox()
    {
    }

    /// <summary>Gets the identifier of the primary item, or <see langword="null"/> without <c>pitm</c> box.</summary>
    public uint? PrimaryItemId { get; private set; }

    public IReadOnlyDictionary<uint, HeifItem> Items => _items;

    public IReadOnlyList<HeifItemReference> References => _references;

    /// <summary>Gets the coded grids that were resolved (<see cref="HeifCodedImage.Create"/>): several images may use the same one.</summary>
    public Dictionary<HeifItem, HeifCodedImage> CodedGrids { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the images of the trees that were built (<see cref="HeifImageNode"/>): several trees may use the same one.</summary>
    public Dictionary<HeifItem, HeifImageNode> ImageNodes { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets whether every tile of the grids that were looked at is a coded item (<see cref="HeifImageNode.IsDirect"/>).</summary>
    public Dictionary<HeifItem, bool> AreGridsCoded { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets the list of the input images of a derived image, or of the tiles of a grid: its <c>dimg</c> reference.</summary>
    /// <param name="item">The item.</param>
    /// <param name="hasSeveral">Whether the item has several lists, which is not valid.</param>
    /// <returns>The first list, or <see langword="null"/> for an item without input image.</returns>
    public HeifItemReference? GetInputs(HeifItem item, out bool hasSeveral)
    {
        BuildReferenceIndex();
        (var reference, hasSeveral) = _inputs![item.Ordinal];
        return reference;
    }

    /// <summary>Gets the references from an item, in the order of the <c>iref</c> box.</summary>
    public ReadOnlySpan<HeifItemReference> GetReferencesFrom(HeifItem item)
    {
        BuildReferenceIndex();
        return GetReferences(_referencesFrom!.Value, item);
    }

    /// <summary>
    /// Gets the references to an item, in the order of the <c>iref</c> box, each one once, however many times it lists the
    /// item. The references from a derived image to its input images are left out: they are only followed from the image.
    /// </summary>
    public ReadOnlySpan<HeifItemReference> GetReferencesTo(HeifItem item)
    {
        BuildReferenceIndex();
        return GetReferences(_referencesTo!.Value, item);
    }

    private static ReadOnlySpan<HeifItemReference> GetReferences((int[] Starts, HeifItemReference[] References) index, HeifItem item)
        => index.References.AsSpan(index.Starts[item.Ordinal]..index.Starts[item.Ordinal + 1]);

    // The references of each item, found once: every image that is resolved looks for its own
    private void BuildReferenceIndex()
    {
        if (_referencesFrom is not null)
            return;

        var fromStarts = new int[_items.Count + 1];
        var toStarts = new int[_items.Count + 1];

        // A reference that lists an item several times is listed once for it
        var lastReference = new int[_items.Count];
        for (var i = 0; i < _references.Count; i++)
        {
            var reference = _references[i];
            if (_items.TryGetValue(reference.FromItemId, out var from))
                fromStarts[from.Ordinal + 1]++;

            if (reference.Type is HeifFormat.Dimg)
                continue;

            foreach (var id in reference.ToItemIds)
            {
                if (_items.TryGetValue(id, out var to) && lastReference[to.Ordinal] != i + 1)
                {
                    lastReference[to.Ordinal] = i + 1;
                    toStarts[to.Ordinal + 1]++;
                }
            }
        }

        for (var i = 0; i < _items.Count; i++)
        {
            fromStarts[i + 1] += fromStarts[i];
            toStarts[i + 1] += toStarts[i];
        }

        var fromReferences = new HeifItemReference[fromStarts[^1]];
        var toReferences = new HeifItemReference[toStarts[^1]];
        var fromNext = fromStarts.AsSpan(0, _items.Count).ToArray();
        var toNext = toStarts.AsSpan(0, _items.Count).ToArray();
        var inputs = new (HeifItemReference? Reference, bool HasSeveral)[_items.Count];
        Array.Clear(lastReference);
        for (var i = 0; i < _references.Count; i++)
        {
            var reference = _references[i];
            if (_items.TryGetValue(reference.FromItemId, out var from))
            {
                fromReferences[fromNext[from.Ordinal]++] = reference;
                if (reference.Type is HeifFormat.Dimg)
                {
                    ref var input = ref inputs[from.Ordinal];
                    input = input.Reference is null ? (reference, false) : (input.Reference, true);
                }
            }

            if (reference.Type is HeifFormat.Dimg)
                continue;

            foreach (var id in reference.ToItemIds)
            {
                if (_items.TryGetValue(id, out var to) && lastReference[to.Ordinal] != i + 1)
                {
                    lastReference[to.Ordinal] = i + 1;
                    toReferences[toNext[to.Ordinal]++] = reference;
                }
            }
        }

        _referencesFrom = (fromStarts, fromReferences);
        _referencesTo = (toStarts, toReferences);
        _inputs = inputs;
    }

    /// <summary>
    /// Counts images that an image is built from, each one for each of its uses, before they are resolved: a few bytes can
    /// make many images use the same ones.
    /// </summary>
    /// <param name="binding">The format of the file.</param>
    /// <param name="count">The number of tiles or of input images.</param>
    /// <exception cref="UnsupportedImageFeatureException">The images of the file use more images than any real file does.</exception>
    public void CountImageUses(HeifCodecBinding binding, int count)
    {
        _imageUses = Math.Min(_imageUses, MaxImageUses) + count;
        if (_imageUses > MaxImageUses)
            throw binding.Unsupported($"The images of the {binding.Name} file are built from more than {MaxImageUses} images.", "derived image count");
    }

    /// <summary>Gets the sample format of a configuration record, read once whatever the number of items that share it.</summary>
    /// <param name="binding">The format of the file.</param>
    /// <param name="payload">The payload of the box.</param>
    /// <param name="index">The index of the property, from 1.</param>
    /// <exception cref="ImageException">The record is not valid, or not supported.</exception>
    public HeifSampleFormat GetSampleFormat(HeifCodecBinding binding, ReadOnlySpan<byte> payload, int index)
    {
        if (!_sampleFormats.TryGetValue(index, out var configuration))
        {
            var (_, offset, length) = _properties[index - 1];
            var reader = new HeifBoxReader(payload.Slice(offset, length), binding);
            try
            {
                configuration = (binding.ReadConfigurationRecord(ref reader), null);
            }
            catch (ImageException exception)
            {
                configuration = (default, ExceptionDispatchInfo.Capture(exception));
            }

            _sampleFormats.Add(index, configuration);
        }

        configuration.Error?.Throw();
        return configuration.Format;
    }

    /// <summary>Returns whether the auxiliary type of an item (<c>auxC</c>) is the one of an alpha plane; <see langword="false"/> without auxiliary type.</summary>
    /// <exception cref="InvalidImageContentException">The property is not valid.</exception>
    public bool IsAlphaAuxiliary(HeifCodecBinding binding, ReadOnlySpan<byte> payload, HeifItem item)
    {
        foreach (var (index, _) in item.Properties)
        {
            var (type, offset, length) = _properties[index - 1];
            if (type is not HeifFormat.AuxC)
                continue;

            if (!_alphaAuxiliaryTypes.TryGetValue(index, out var isAlpha))
            {
                var reader = new HeifBoxReader(payload.Slice(offset, length), binding);
                reader.ReadFullBoxHeader();
                isAlpha = reader.TryReadCString(out var auxiliaryType) ? binding.IsAlphaAuxiliaryType(auxiliaryType) : null;
                _alphaAuxiliaryTypes.Add(index, isAlpha);
            }

            return isAlpha ?? throw binding.Invalid("a string is not terminated.");
        }

        return false;
    }

    /// <summary>Gets the properties of <c>ipco</c>, in order: the type and the range of the payload of each one in the <c>meta</c> payload.</summary>
    public IReadOnlyList<(uint Type, int Offset, int Length)> Properties => _properties;

    /// <summary>Gets the range of the payload of the <c>idat</c> box in the <c>meta</c> payload, or an empty range.</summary>
    public (int Offset, int Length) ItemData { get; private set; }

    /// <summary>Parses the payload of a <c>meta</c> box.</summary>
    /// <exception cref="InvalidImageContentException">The box is malformed.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The box uses a version or a feature that is not supported.</exception>
    public static HeifMetaBox Parse(ReadOnlySpan<byte> payload, HeifCodecBinding binding, CancellationToken cancellationToken)
    {
        var meta = new HeifMetaBox();
        var reader = new HeifBoxReader(payload, binding);
        var (version, _) = reader.ReadFullBoxHeader();
        if (version is not 0)
            throw binding.Unsupported($"The version of the {binding.Name} 'meta' box is not supported.", "meta box version");

        var seen = new HashSet<uint>();
        while (reader.TryReadBox(out var type, out _, out var box))
        {
            var start = reader.Position - box.Remaining;
            switch (type)
            {
                case HeifFormat.Hdlr:
                    EnsureSingle(binding, seen, type);
                    box.ReadFullBoxHeader();
                    box.ReadUInt32();
                    if (box.ReadUInt32() is not HeifFormat.Pict)
                        throw binding.Invalid("the handler of the 'meta' box is not 'pict'.");

                    break;
                case HeifFormat.Pitm:
                    EnsureSingle(binding, seen, type);
                    meta.PrimaryItemId = box.ReadFullBoxHeader().Version is 0 ? box.ReadUInt16() : box.ReadUInt32();
                    break;
                case HeifFormat.Iloc:
                    EnsureSingle(binding, seen, type);
                    meta.ReadItemLocations(ref box, cancellationToken);
                    break;
                case HeifFormat.Iinf:
                    EnsureSingle(binding, seen, type);
                    meta.ReadItemInfos(ref box);
                    break;
                case HeifFormat.Iref:
                    EnsureSingle(binding, seen, type);
                    meta.ReadItemReferences(ref box);
                    break;
                case HeifFormat.Iprp:
                    EnsureSingle(binding, seen, type);
                    meta.ReadItemProperties(ref box, start);
                    break;
                case HeifFormat.Idat:
                    EnsureSingle(binding, seen, type);
                    meta.ItemData = (start, box.Remaining);
                    break;
                default:
                    // Groups, data references, protection and unknown boxes do not take part in the decoding of the primary item
                    break;
            }
        }

        return meta;
    }

    private static void EnsureSingle(HeifCodecBinding binding, HashSet<uint> seen, uint type)
    {
        if (!seen.Add(type))
            throw binding.Invalid($"the 'meta' box has two '{HeifFormat.ToText(type)}' boxes.");
    }

    private HeifItem GetOrAddItem(HeifCodecBinding binding, uint id)
    {
        if (!_items.TryGetValue(id, out var item))
        {
            if (_items.Count is MaxItems)
                throw binding.Unsupported($"The {binding.Name} file has more than {MaxItems} items.", "item count");

            item = new HeifItem(id, _items.Count);
            _items.Add(id, item);
        }

        return item;
    }

    // ISO/IEC 14496-12, section 8.11.3 "The Item Location Box"
    private void ReadItemLocations(ref HeifBoxReader box, CancellationToken cancellationToken)
    {
        var binding = box.Binding;
        var (version, _) = box.ReadFullBoxHeader();
        if (version > 2)
            throw binding.Unsupported($"The version of the {binding.Name} 'iloc' box is not supported.", "iloc box version");

        var sizes = box.ReadByte();
        var offsetSize = sizes >> 4;
        var lengthSize = sizes & 0xF;
        sizes = box.ReadByte();
        var baseOffsetSize = sizes >> 4;
        var indexSize = version > 0 ? sizes & 0xF : 0;
        if (offsetSize is not (0 or 4 or 8) || lengthSize is not (0 or 4 or 8) || baseOffsetSize is not (0 or 4 or 8) || indexSize is not (0 or 4 or 8))
            throw binding.Invalid("the 'iloc' box has a field size that is not allowed.");

        var itemCount = version < 2 ? box.ReadUInt16() : box.ReadUInt32();
        for (uint i = 0; i < itemCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = version < 2 ? box.ReadUInt16() : box.ReadUInt32();
            var item = GetOrAddItem(binding, id);
            if (item.HasLocation)
                throw binding.Invalid("an item has two locations.");

            item.HasLocation = true;
            if (version > 0)
                item.ConstructionMethod = box.ReadUInt16() & 0xF;

            var dataReferenceIndex = box.ReadUInt16();
            if (dataReferenceIndex is not 0)
                throw binding.Unsupported($"The data of an {binding.Name} item is stored in another file.", "external item data");

            var baseOffset = box.ReadUInt(baseOffsetSize);
            var extentCount = box.ReadUInt16();

            // The extents are validated against the bytes of the box before they are stored, so that their storage stays
            // proportional to the 'meta' payload. Without index, offset and length fields, an extent takes no byte: every
            // extent is then the whole data of the item, which can only be a single extent.
            var extentSize = indexSize + offsetSize + lengthSize;
            if (extentSize is 0 ? extentCount > 1 : extentCount * extentSize > box.Remaining)
                throw binding.Invalid("the 'iloc' box declares more extents than it has.");

            item.Extents.EnsureCapacity(extentCount);
            ulong itemLength = 0;
            for (var j = 0; j < extentCount; j++)
            {
                if (indexSize > 0)
                    box.ReadUInt(indexSize);

                var extentOffset = box.ReadUInt(offsetSize);
                var extentLength = box.ReadUInt(lengthSize);
                if (baseOffset > long.MaxValue || extentOffset > (ulong)long.MaxValue - baseOffset || extentLength > long.MaxValue)
                    throw binding.Invalid("the location of an item is out of range.");

                // The extents may each fit while the data of the item they make up does not
                if (extentLength > (ulong)long.MaxValue - itemLength)
                    throw binding.Invalid("the length of the data of an item is out of range.");

                itemLength += extentLength;
                item.Extents.Add(((long)(baseOffset + extentOffset), (long)extentLength));
            }

            item.DataLength = (long)itemLength;
        }
    }

    // ISO/IEC 14496-12, section 8.11.6 "Item Information Box"
    private void ReadItemInfos(ref HeifBoxReader box)
    {
        var binding = box.Binding;
        var (version, _) = box.ReadFullBoxHeader();
        var entryCount = version is 0 ? box.ReadUInt16() : box.ReadUInt32();
        var typed = new HashSet<uint>();
        for (uint i = 0; i < entryCount; i++)
        {
            if (!box.TryReadBox(out var type, out _, out var entry))
                throw binding.Invalid("the 'iinf' box has fewer entries than it declares.");

            if (type is not HeifFormat.Infe)
                continue;

            var (entryVersion, flags) = entry.ReadFullBoxHeader();
            if (entryVersion is not (2 or 3))
                continue;

            var id = entryVersion is 2 ? entry.ReadUInt16() : entry.ReadUInt32();
            var protectionIndex = entry.ReadUInt16();
            var item = GetOrAddItem(binding, id);
            if (!typed.Add(id))
                throw binding.Invalid("an item has two 'infe' entries.");

            item.Type = entry.ReadUInt32();
            item.IsHidden = (flags & 1) is not 0;
            if (protectionIndex is not 0)
                throw binding.Unsupported($"An {binding.Name} item is protected.", "protected items");

            entry.ReadCString();
            if (item.Type is HeifFormat.Mime)
                item.IsXmp = entry.ReadCString().SequenceEqual(HeifFormat.XmpContentType);
        }
    }

    // ISO/IEC 14496-12, section 8.11.12 "Item Reference Box"
    private void ReadItemReferences(ref HeifBoxReader box)
    {
        var binding = box.Binding;
        var (version, _) = box.ReadFullBoxHeader();
        if (version > 1)
            throw binding.Unsupported($"The version of the {binding.Name} 'iref' box is not supported.", "iref box version");

        while (box.TryReadBox(out var type, out _, out var reference))
        {
            if (_references.Count is MaxItems)
                throw binding.Unsupported($"The {binding.Name} file has more than {MaxItems} item references.", "item reference count");

            var from = version is 0 ? reference.ReadUInt16() : reference.ReadUInt32();
            var count = reference.ReadUInt16();
            var to = new List<uint>();
            for (var i = 0; i < count; i++)
            {
                to.Add(version is 0 ? reference.ReadUInt16() : reference.ReadUInt32());
            }

            _references.Add(new HeifItemReference(type, from, [.. to]));
        }
    }

    // ISO/IEC 23008-12, section 9.3 "Item Properties Box"
    private void ReadItemProperties(ref HeifBoxReader box, int boxStart)
    {
        var binding = box.Binding;
        var sawContainer = false;
        while (box.TryReadBox(out var type, out var offset, out var child))
        {
            if (type is HeifFormat.Ipco)
            {
                if (sawContainer)
                    throw binding.Invalid("the 'iprp' box has two 'ipco' boxes.");

                sawContainer = true;
                var containerStart = boxStart + offset;
                while (child.TryReadBox(out var propertyType, out var propertyOffset, out var property))
                {
                    _properties.Add((propertyType, containerStart + propertyOffset, property.Remaining));
                }
            }
            else if (type is HeifFormat.Ipma)
            {
                var (version, flags) = child.ReadFullBoxHeader();
                var entryCount = child.ReadUInt32();
                for (uint i = 0; i < entryCount; i++)
                {
                    var id = version < 1 ? child.ReadUInt16() : child.ReadUInt32();
                    var item = GetOrAddItem(binding, id);
                    if (item.Properties.Count > 0)
                        throw binding.Invalid("an item has two property associations.");

                    var associationCount = child.ReadByte();
                    for (var j = 0; j < associationCount; j++)
                    {
                        int value;
                        bool essential;
                        if ((flags & 1) is not 0)
                        {
                            value = child.ReadUInt16();
                            essential = (value & 0x8000) is not 0;
                            value &= 0x7FFF;
                        }
                        else
                        {
                            value = child.ReadByte();
                            essential = (value & 0x80) is not 0;
                            value &= 0x7F;
                        }

                        // The index 0 means that no property is associated
                        if (value is not 0)
                            item.Properties.Add((value, essential));
                    }
                }
            }
        }

        foreach (var item in _items.Values)
        {
            foreach (var (index, _) in item.Properties)
            {
                if (index > _properties.Count)
                    throw binding.Invalid("an item is associated with a property that does not exist.");
            }
        }
    }
}
