using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The kind of the extension area that would start at each byte after the image data of a TGA file. The footer, which says
/// where the area is, is the last thing of the file: the bytes before it are not kept, only 2 bits for each of them, and
/// nothing for the parts whose bytes all have the same kind (padding, for example).
/// </summary>
internal sealed class TgaExtensionAreas(AllocationScope scope) : IDisposable
{
    /// <summary>The number of positions of a part, whose kinds take <see cref="PartLength"/> bytes.</summary>
    private const int PartPositions = 32768;

    private const int PartLength = PartPositions / 4;

    private readonly AllocationScope _scope = scope;
    private readonly List<Part> _parts = [];
    private PooledBuffer? _current;
    private int _count;
    private TgaExtensionAreaKind _first;
    private bool _isUniform;

    /// <summary>Gets the kind of an extension area.</summary>
    /// <param name="area">The <see cref="TgaFormat.ExtensionAreaLength"/> bytes of the area.</param>
    public static TgaExtensionAreaKind GetKind(ReadOnlySpan<byte> area)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(area) < TgaFormat.ExtensionAreaLength)
            return TgaExtensionAreaKind.TooShort;

        return area[TgaFormat.ExtensionAttributesTypeOffset] == TgaFormat.AttributesTypePremultipliedAlpha ? TgaExtensionAreaKind.PremultipliedAlpha : TgaExtensionAreaKind.Valid;
    }

    /// <summary>Notes the kind of the area that starts at each of the next positions, as long as it fits in <paramref name="data"/>.</summary>
    public void Add(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i + TgaFormat.ExtensionAreaLength <= data.Length; i++)
        {
            var kind = GetKind(data.Slice(i, TgaFormat.ExtensionAreaLength));
            if (_count == 0)
            {
                _current = _scope.Rent(PartLength, AllocationKind.DecoderState);
                _first = kind;
                _isUniform = true;
            }

            _isUniform &= kind == _first;
            _current!.Span[_count >> 2] |= (byte)((int)kind << ((_count & 3) * 2));
            _count++;
            if (_count == PartPositions)
            {
                if (_isUniform)
                {
                    _current.Dispose();
                    _current = null;
                }

                _parts.Add(new Part(_current, _first));
                _current = null;
                _count = 0;
            }
        }
    }

    /// <summary>Gets the kind of the area that starts at a position, from the end of the image data.</summary>
    public TgaExtensionAreaKind Get(long position)
    {
        var part = (int)(position / PartPositions);
        var index = (int)(position % PartPositions);
        if (part == _parts.Count)
            return GetKind(_current!, index);

        return _parts[part].Kinds is { } kinds ? GetKind(kinds, index) : _parts[part].Kind;
    }

    public void Dispose()
    {
        foreach (var part in _parts)
        {
            part.Kinds?.Dispose();
        }

        _parts.Clear();
        _current?.Dispose();
        _current = null;
        _count = 0;
    }

    private static TgaExtensionAreaKind GetKind(PooledBuffer kinds, int index) => (TgaExtensionAreaKind)((kinds.Span[index >> 2] >> ((index & 3) * 2)) & 3);

    /// <summary>The kinds of the positions of a part, or the kind they all have.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Part(PooledBuffer? Kinds, TgaExtensionAreaKind Kind);
}
