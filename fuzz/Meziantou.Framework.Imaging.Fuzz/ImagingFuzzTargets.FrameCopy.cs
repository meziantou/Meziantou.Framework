using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The copies of the pixels of a frame over wrapped memory (<see cref="Image.WrapMemory{TPixel}(Memory{byte}, int, int, int, Action?, ImageConfiguration?)"/>)
/// to a destination that overlaps it. The input is the width, the height, the paddings of the rows of the image and of the
/// destination, then the distance between them. The destination must get the pixels the frame had before the copy, and the
/// bytes between its rows must not change.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static void FrameCopyTarget(ReadOnlySpan<byte> data)
    {
        var width = 1 + (FuzzInput.ReadByte(ref data) % 16);
        var height = 1 + (FuzzInput.ReadByte(ref data) % 16);
        var sourceStride = width + (FuzzInput.ReadByte(ref data) % 16);
        var destinationStride = width + (FuzzInput.ReadByte(ref data) % 16);
        var sourceLength = (sourceStride * (height - 1)) + width;
        var destinationLength = (destinationStride * (height - 1)) + width;
        var distance = (FuzzInput.ReadByte(ref data) << 8) | FuzzInput.ReadByte(ref data);

        // From a destination that ends where the image starts, to one that starts where it ends
        var shift = (distance % (sourceLength + destinationLength + 1)) - destinationLength;
        var start = Math.Max(0, -shift);
        var original = new byte[start + Math.Max(sourceLength, shift + destinationLength)];
        for (var i = 0; i < original.Length; i++)
        {
            original[i] = (byte)(i * 31);
        }

        var expected = (byte[])original.Clone();
        for (var y = 0; y < height; y++)
        {
            original.AsSpan(start + (y * sourceStride), width).CopyTo(expected.AsSpan(start + shift + (y * destinationStride)));
        }

        var bytes = (byte[])original.Clone();
        using (var image = Image.WrapMemory<Gray8>(bytes.AsMemory(start, sourceLength), width, height, sourceStride))
        {
            image.Frames[0].CopyPixelBytesTo(bytes.AsSpan(start + shift, destinationLength), destinationStride);
        }

        FuzzAssert.True(expected.AsSpan().SequenceEqual(bytes), "A copy to overlapping memory gives other pixels");

        var typed = (byte[])original.Clone();
        using (var image = Image.WrapMemory<Gray8>(typed.AsMemory(start, sourceLength), width, height, sourceStride))
        {
            image.Frames[0].CopyPixelDataTo(unsafe(MemoryMarshal.Cast<byte, Gray8>(typed.AsSpan(start + shift, destinationLength))), destinationStride);
        }

        FuzzAssert.True(expected.AsSpan().SequenceEqual(typed), "A typed copy to overlapping memory gives other pixels");
    }

    private static IEnumerable<FuzzSeed> GetFrameCopySeeds()
    {
        yield return new FuzzSeed("forward", (byte[])[1, 1, 0, 0, 0, 5]);
        yield return new FuzzSeed("backward", (byte[])[1, 1, 0, 0, 0, 3]);
        yield return new FuzzSeed("same", (byte[])[3, 7, 2, 2, 0, 46]);
        yield return new FuzzSeed("wider-destination", (byte[])[3, 7, 1, 9, 0, 80]);
        yield return new FuzzSeed("wider-source", (byte[])[3, 7, 9, 1, 0, 60]);
        yield return new FuzzSeed("apart", (byte[])[3, 7, 0, 0, 0, 0]);
    }
}
