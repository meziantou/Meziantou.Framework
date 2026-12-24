using System.Numerics;
using Meziantou.Framework.Imaging;

namespace Meziantou.Framework.Pdf.Rendering.Colors;

/// <summary>
/// Converts single colors through an ICC transform, with the results of the colors already converted: a conversion has a
/// cost of its own, which the many colors of the shadings and of the paths of a page would pay each time.
/// </summary>
/// <remarks>
/// The components are quantized to 8 bits, the precision of the image. The cache is a table in which a color replaces the
/// one that had its place: it grows with the colors that are missing, up to <see cref="MaxEntries"/>, then keeps the last
/// ones. An entry is one number, read and written at once, so that the threads that share a color space need no lock: at
/// worst, a color is converted again.
/// </remarks>
internal sealed class IccColorCache(IccColorTransform transform)
{
    private const int MinEntries = 1 << 8;
    private const int MaxEntries = 1 << 16;

    // An entry is the components (32 bits), the RGB color (24 bits) and this bit, as 0 is an empty entry
    private const ulong IsUsed = 1UL << 24;

    private ulong[] _entries = new ulong[MinEntries];
    private int _missCount;

    public int ChannelCount => transform.SourceChannelCount;

    public RgbColor ToRgb(ReadOnlySpan<double> components)
    {
        var channels = ChannelCount;
        Span<byte> source = stackalloc byte[channels];
        uint key = 0;
        for (var i = 0; i < channels; i++)
        {
            source[i] = (byte)Math.Round(Math.Clamp(i < components.Length && double.IsFinite(components[i]) ? components[i] : 0, 0, 1) * 255, MidpointRounding.AwayFromZero);
            key = (key << 8) | source[i];
        }

        var isCached = channels <= 4;
        var entries = Volatile.Read(ref _entries);
        if (isCached)
        {
            var entry = Volatile.Read(ref entries[GetIndex(key, entries.Length)]);
            if ((entry & IsUsed) != 0 && (uint)(entry >> 32) == key)
                return new RgbColor((byte)(entry >> 16) / 255.0, (byte)(entry >> 8) / 255.0, (byte)entry / 255.0);
        }

        Span<byte> rgb = stackalloc byte[3];
        transform.Convert(source, rgb);
        if (isCached)
        {
            Add(entries, ((ulong)key << 32) | IsUsed | ((ulong)rgb[0] << 16) | ((ulong)rgb[1] << 8) | rgb[2]);
        }

        return new RgbColor(rgb[0] / 255.0, rgb[1] / 255.0, rgb[2] / 255.0);
    }

    private void Add(ulong[] entries, ulong entry)
    {
        // As many colors missing as the table has places: it is too small for the colors of the page
        if (++_missCount > entries.Length && entries.Length < MaxEntries)
        {
            var larger = new ulong[entries.Length * 4];
            foreach (var item in entries)
            {
                if (item != 0)
                {
                    larger[GetIndex((uint)(item >> 32), larger.Length)] = item;
                }
            }

            entries = larger;
            _missCount = 0;
            Volatile.Write(ref _entries, larger);
        }

        Volatile.Write(ref entries[GetIndex((uint)(entry >> 32), entries.Length)], entry);
    }

    /// <summary>Gets the place of a color: the high bits of its product by the golden ratio, which spreads the colors that are close.</summary>
    private static int GetIndex(uint key, int length) => (int)((key * 2654435769u) >> (32 - BitOperations.Log2((uint)length)));
}
