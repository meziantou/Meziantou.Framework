using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Copies the samples of one plane of a planar page, or of one channel of a PSD document, to their place in rows of whole
/// pixels. The planes are decoded one after the other, so each of them is written on its own between the samples of the others.
/// </summary>
internal static class TiffPlaneInterleaver
{
    // The color samples of a CMYK page and its alpha sample
    private const int MaxSamplesPerPixel = 5;

    private static bool UseVectors => Vector128.IsHardwareAccelerated;

    /// <summary>Writes the samples of a row of a plane; the other bytes of the destination are kept.</summary>
    /// <param name="source">The samples of the plane, one per pixel.</param>
    /// <param name="destination">The row of whole pixels.</param>
    /// <param name="plane">The index of the plane, which is the index of its sample in a pixel.</param>
    /// <param name="samplesPerPixel">The number of samples of a pixel.</param>
    /// <param name="bytesPerSample">The number of bytes of a sample.</param>
    public static void Interleave(ReadOnlySpan<byte> source, Span<byte> destination, int plane, int samplesPerPixel, int bytesPerSample)
    {
        if (samplesPerPixel == 1)
        {
            source.CopyTo(destination);
            return;
        }

        var done = 0;
        if (UseVectors && bytesPerSample is 1 or 2 or 4 && samplesPerPixel is > 1 and <= MaxSamplesPerPixel && source.Length >= Vector128<byte>.Count)
        {
            done = InterleaveVector(source, destination, plane, samplesPerPixel, bytesPerSample);
        }

        InterleaveScalar(source[done..], destination[(done * samplesPerPixel)..], plane, samplesPerPixel, bytesPerSample);
    }

    /// <summary>The scalar reference of <see cref="Interleave"/>.</summary>
    internal static void InterleaveScalar(ReadOnlySpan<byte> source, Span<byte> destination, int plane, int samplesPerPixel, int bytesPerSample)
    {
        if (source.IsEmpty)
            return;

        var pixelLength = samplesPerPixel * bytesPerSample;
        var count = source.Length / bytesPerSample;
        var target = destination[(plane * bytesPerSample)..];
        switch (bytesPerSample)
        {
            case 1:
                for (var x = 0; x < count; x++)
                {
                    target[x * pixelLength] = source[x];
                }

                break;

            case 2:
                for (var x = 0; x < count; x++)
                {
                    target[x * pixelLength] = source[x * 2];
                    target[(x * pixelLength) + 1] = source[(x * 2) + 1];
                }

                break;

            default:
                for (var x = 0; x < count; x++)
                {
                    source.Slice(x * bytesPerSample, bytesPerSample).CopyTo(target[(x * pixelLength)..]);
                }

                break;
        }
    }

    /// <summary>
    /// Writes the samples of groups of 16 bytes: a group becomes as many vectors as a pixel has samples, each made of a
    /// shuffle of the group and of the bytes of the other samples.
    /// </summary>
    /// <returns>The number of bytes of the plane that are written.</returns>
    private static int InterleaveVector(ReadOnlySpan<byte> source, Span<byte> destination, int plane, int samplesPerPixel, int bytesPerSample)
    {
        // The byte of the group that each byte of the vectors comes from; 0xFF, which selects zero, for the other samples
        Span<byte> indexes = stackalloc byte[MaxSamplesPerPixel * 16];
        indexes.Fill(0xFF);
        var pixelLength = samplesPerPixel * bytesPerSample;
        for (var i = 0; i < 16; i++)
        {
            indexes[(i / bytesPerSample * pixelLength) + (plane * bytesPerSample) + (i % bytesPerSample)] = (byte)i;
        }

        var shuffle0 = Vector128.Create<byte>(indexes);
        var shuffle1 = Vector128.Create<byte>(indexes[16..]);
        var shuffle2 = Vector128.Create<byte>(indexes[32..]);
        var shuffle3 = Vector128.Create<byte>(indexes[48..]);
        var shuffle4 = Vector128.Create<byte>(indexes[64..]);
        var length = Math.Min(source.Length, destination.Length / samplesPerPixel) & ~15;
        ref var input = ref unsafe(MemoryMarshal.GetReference(source));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        for (var x = 0; x < length; x += 16)
        {
            var group = unsafe(Vector128.LoadUnsafe(ref input, (nuint)x));
            ref var target = ref unsafe(Unsafe.Add(ref output, x * samplesPerPixel));
            Merge(group, shuffle0, ref target);
            Merge(group, shuffle1, ref unsafe(Unsafe.Add(ref target, 16)));
            if (samplesPerPixel > 2)
            {
                Merge(group, shuffle2, ref unsafe(Unsafe.Add(ref target, 32)));
            }

            if (samplesPerPixel > 3)
            {
                Merge(group, shuffle3, ref unsafe(Unsafe.Add(ref target, 48)));
            }

            if (samplesPerPixel > 4)
            {
                Merge(group, shuffle4, ref unsafe(Unsafe.Add(ref target, 64)));
            }
        }

        return length;
    }

    /// <summary>Writes the bytes that a shuffle takes from a group, and keeps the others.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Merge(Vector128<byte> group, Vector128<byte> shuffle, ref byte target)
    {
        var kept = Vector128.Equals(shuffle, Vector128<byte>.AllBitsSet) & unsafe(Vector128.LoadUnsafe(ref target));
        unsafe { (Vector128.ShuffleNative(group, shuffle) | kept).StoreUnsafe(ref target); }
    }
}
