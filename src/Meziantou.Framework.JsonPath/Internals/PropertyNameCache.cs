using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Unicode;

namespace Meziantou.Framework.Json.Internals;

/// <summary>
/// Shares the strings of the property names one evaluation enumerates: a document usually repeats a few names in many
/// objects. The names are found from their raw UTF-8 text, so a repeated name is neither decoded nor allocated.
/// </summary>
internal sealed class PropertyNameCache
{
    private const int InitialCapacity = 16;

    /// <summary>The maximum number of names. It bounds the memory used for a document whose names are all distinct.</summary>
    private const int MaxCount = 1024;

    /// <summary>The maximum length of a cached name, in bytes. A longer name is unlikely to be repeated.</summary>
    private const int MaxNameLength = 64;

    /// <summary>
    /// The maximum number of entries read to find a name. The document chooses the names and the hash is not randomized,
    /// so names can be crafted to collide. A name that has no entry within this distance is not cached.
    /// </summary>
    private const int MaxProbes = 8;

    /// <summary>The number of names read before the cache starts, so that a small document does not pay for the table.</summary>
    private const int StartThreshold = 16;

    /// <summary>The number of lookups that can fail, in addition to the ones that succeed, before the cache stops.</summary>
    private const int MaxExcessMisses = MaxCount;

    // Open addressing with linear probing. The length is a power of 2, and at most half of the entries are used. It is
    // null before the cache starts, and after it stops.
    private Entry[]? _entries;
    private int _count;
    private int _remainingNamesBeforeStart = StartThreshold;
    private int _remainingMisses = MaxExcessMisses;

    /// <summary>Gets the name of a property, which is equal to <see cref="JsonProperty.Name"/>.</summary>
    public string GetName(JsonProperty property)
    {
        var entries = _entries;
        if (entries is null)
        {
            // The counter stays at 0 once the cache has started, so a cache that stopped does not start again
            if (_remainingNamesBeforeStart > 0 && --_remainingNamesBeforeStart is 0)
            {
                _entries = new Entry[InitialCapacity];
            }

            return property.Name;
        }

        var utf8 = JsonMarshal.GetRawUtf8PropertyName(property);
        if (utf8.Length > MaxNameLength)
            return property.Name;

        var hash = ComputeHash(utf8);
        for (var i = 0; i < MaxProbes; i++)
        {
            ref var entry = ref entries[(hash + (uint)i) & (uint)(entries.Length - 1)];
            if (entry.Name is null)
                break;

            if (entry.Hash == hash && NameEquals(utf8, entry.Name))
            {
                _remainingMisses++;
                return entry.Name;
            }
        }

        return AddName(entries, property, utf8, hash);
    }

    private string AddName(Entry[] entries, JsonProperty property, ReadOnlySpan<byte> utf8, uint hash)
    {
        // Throws when the name is not valid UTF-8
        var name = property.Name;

        // Looking up names that do not repeat is slower than only decoding them
        if (--_remainingMisses < 0)
        {
            _entries = null;
            return name;
        }

        // The raw text of a name that has an escape sequence is not the text of the name. As such names are not added, the
        // cached names have no backslash, so GetName never finds one for a raw text that has an escape sequence.
        if (_count < MaxCount && !utf8.Contains((byte)'\\'))
        {
            if (_count * 2 >= entries.Length)
            {
                entries = Grow(entries);
            }

            if (TryInsert(entries, name, hash))
            {
                _count++;
            }
        }

        return name;
    }

    private Entry[] Grow(Entry[] previousEntries)
    {
        var entries = new Entry[previousEntries.Length * 2];
        var count = 0;
        foreach (var entry in previousEntries)
        {
            if (entry.Name is not null && TryInsert(entries, entry.Name, entry.Hash))
            {
                count++;
            }
        }

        _entries = entries;
        _count = count;
        return entries;
    }

    private static bool TryInsert(Entry[] entries, string name, uint hash)
    {
        for (var i = 0; i < MaxProbes; i++)
        {
            ref var entry = ref entries[(hash + (uint)i) & (uint)(entries.Length - 1)];
            if (entry.Name is null)
            {
                entry = new Entry(name, hash);
                return true;
            }
        }

        return false;
    }

    private static bool NameEquals(ReadOnlySpan<byte> utf8, string name)
    {
        // The hashes are equal, so the names are different only when they collide. Ascii.Equals is false when a name is not ASCII.
        return Ascii.Equals(utf8, name) || NonAsciiNameEquals(utf8, name);
    }

    private static bool NonAsciiNameEquals(ReadOnlySpan<byte> utf8, string name)
    {
        // A UTF-8 text has at least as many bytes as its UTF-16 form has characters
        Span<char> buffer = stackalloc char[MaxNameLength];
        return Utf8.ToUtf16(utf8, buffer, out _, out var length, replaceInvalidSequences: false) is OperationStatus.Done
            && name.AsSpan().SequenceEqual(buffer[..length]);
    }

    private static uint ComputeHash(ReadOnlySpan<byte> utf8)
    {
        const ulong Multiplier = 0x9E3779B97F4A7C15;

        var hash = (ulong)utf8.Length;
        if (utf8.Length >= sizeof(ulong))
        {
            // The last 8 bytes overlap the previous ones when the length is not a multiple of 8
            var last = BinaryPrimitives.ReadUInt64LittleEndian(utf8[^sizeof(ulong)..]);
            while (utf8.Length > sizeof(ulong))
            {
                hash = Mix(hash, BinaryPrimitives.ReadUInt64LittleEndian(utf8));
                utf8 = utf8[sizeof(ulong)..];
            }

            hash = Mix(hash, last);
        }
        else if (utf8.Length >= sizeof(uint))
        {
            hash = Mix(hash, BinaryPrimitives.ReadUInt32LittleEndian(utf8) | ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(utf8[^sizeof(uint)..]) << 32));
        }
        else if (utf8.Length > 0)
        {
            hash = Mix(hash, utf8[0] | ((ulong)utf8[utf8.Length / 2] << 8) | ((ulong)utf8[^1] << 16));
        }

        return (uint)(hash >> 32);

        static ulong Mix(ulong hash, ulong value)
        {
            hash = (hash ^ value) * Multiplier;
            return hash ^ (hash >> 32);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Entry(string name, uint hash)
    {
        public readonly string? Name = name;
        public readonly uint Hash = hash;
    }
}
