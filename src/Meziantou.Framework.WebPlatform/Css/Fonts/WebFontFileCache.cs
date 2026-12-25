using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Css.Fonts;

/// <summary>
/// The font files loaded by the font faces of the documents and of the workers of a top-level browsing context
/// (<see cref="Dom.BrowsingContext.WebFontFiles"/>): the font faces whose data are identical share one <see cref="FontFile"/>, and
/// the size of the decoded data of all the files is limited (a WOFF file can be a thousand times smaller than its decoded data).
/// </summary>
/// <remarks>The files are weakly referenced: the font faces and the fonts that use a file keep it, and a file that is no longer used is not counted.</remarks>
internal sealed class WebFontFileCache
{
    /// <summary>The default value of <see cref="MaxDecodedLength"/>: twice the maximum size of one font (<see cref="FontFile.MaxDecodedLength"/>).</summary>
    private const long DefaultMaxDecodedLength = 2L * FontFile.MaxDecodedLength;

    // (the workers may load their fonts on other threads)
    private readonly Lock _lock = new();
    private readonly Dictionary<ContentHash, WeakReference<FontFile>> _files = [];

    /// <summary>The maximum size in bytes of the decoded data of the files that are in use: a font that exceeds it is not loaded.</summary>
    internal long MaxDecodedLength { get; set; } = DefaultMaxDecodedLength;

    /// <summary>
    /// Returns the font file whose data is <paramref name="data"/>, loaded once while it is in use; null when the data is not a
    /// valid font file, or when its decoded data exceeds <see cref="MaxDecodedLength"/> with the ones of the other files.
    /// </summary>
    public FontFile? Load(ReadOnlySpan<byte> data)
    {
        // (the data that is not a font is not hashed)
        if (!FontFile.HasFontSignature(data))
            return FontFile.Load(data);

        var hash = ContentHash.Compute(data);
        lock (_lock)
        {
            if (_files.TryGetValue(hash, out var reference) && reference.TryGetTarget(out var existing))
                return existing;
        }

        if (FontFile.Load(data) is not { } file)
            return null;

        lock (_lock)
        {
            if (_files.TryGetValue(hash, out var reference) && reference.TryGetTarget(out var existing))
                return existing;

            if (GetDecodedLength() + file.Data.Length > MaxDecodedLength)
            {
                // The files that are no longer used are counted until they are collected
                GC.Collect();
                if (GetDecodedLength() + file.Data.Length > MaxDecodedLength)
                    return null;
            }

            _files[hash] = new WeakReference<FontFile>(file);
            return file;
        }
    }

    /// <summary>The size of the decoded data of the files that are in use; the other ones are removed.</summary>
    private long GetDecodedLength()
    {
        var length = 0L;
        foreach (var (hash, reference) in _files)
        {
            if (reference.TryGetTarget(out var file))
            {
                length += file.Data.Length;
            }
            else
            {
                _files.Remove(hash);
            }
        }

        return length;
    }

    /// <summary>The SHA-256 hash of the data of a font.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContentHash(UInt128 High, UInt128 Low)
    {
        public static ContentHash Compute(ReadOnlySpan<byte> data)
        {
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(data, hash);
            return new ContentHash(BinaryPrimitives.ReadUInt128LittleEndian(hash), BinaryPrimitives.ReadUInt128LittleEndian(hash[16..]));
        }
    }
}
