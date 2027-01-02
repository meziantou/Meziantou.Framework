namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// The programs of the transforms (PCOMP) that zpaq 7.15 stores in the archives it creates, as bytecode. Their sources are the
/// ones that <c>makeConfig</c> generates in libzpaq.cpp, which is in the public domain. <see cref="ZpaqLz77Transform"/>,
/// <see cref="ZpaqByteLz77Transform"/>, <see cref="ZpaqBwtTransform"/> and <see cref="ZpaqX86Transform"/> do the same in C#.
/// </summary>
internal static class ZpaqTransformPrograms
{
    /// <summary>The maximum number of low bits of an offset that are stored apart.</summary>
    public const int MaxLz77LowBits = 7;

    // The positions of the bytes that depend on the number of low bits
    private static ReadOnlySpan<short> Lz77LowBitsPositions => [156, 161, 166, 170, 203, 208];

    private static ReadOnlySpan<short> Lz77LowBitsX86Positions => [216, 221, 226, 230, 263, 268];

    private const int ByteLz77MinLengthPosition = 41;
    private const int ByteLz77X86MinLengthPosition = 100;

    /// <summary>LZ77 with codes of variable length.</summary>
    private static ReadOnlySpan<byte> Lz77 =>
    [
        239, 255, 47, 13, 4, 12, 20, 28, 55, 1, 55, 2, 55, 3, 55, 4, 56, 203, 130, 80, 71, 8, 131, 88,
        7, 1, 223, 0, 47, 51, 71, 1, 55, 2, 66, 175, 3, 239, 0, 47, 30, 2, 207, 3, 55, 3, 66, 215,
        2, 80, 15, 3, 175, 7, 129, 55, 3, 66, 215, 3, 80, 67, 143, 5, 88, 71, 1, 55, 1, 63, 10, 66,
        215, 2, 80, 26, 26, 71, 3, 55, 1, 7, 1, 223, 1, 47, 61, 67, 239, 2, 47, 56, 66, 175, 1, 223,
        1, 47, 21, 66, 215, 1, 80, 15, 2, 66, 175, 1, 129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 26,
        66, 215, 1, 80, 7, 2, 207, 2, 72, 66, 175, 3, 129, 55, 2, 66, 215, 2, 80, 26, 26, 26, 71, 2,
        55, 1, 63, 189, 7, 1, 223, 2, 47, 57, 7, 3, 235, 39, 52, 66, 55, 6, 67, 55, 7, 15, 3, 71,
        1, 201, 88, 2, 170, 131, 88, 15, 4, 65, 139, 80, 31, 2, 67, 239, 0, 47, 8, 26, 69, 96, 17, 9,
        57, 63, 243, 65, 55, 4, 7, 6, 15, 3, 209, 80, 7, 7, 137, 88, 4, 55, 1, 7, 1, 223, 3, 47,
        43, 67, 239, 1, 47, 38, 66, 175, 1, 223, 1, 47, 20, 66, 215, 1, 80, 15, 2, 175, 1, 129, 129, 55,
        2, 66, 215, 1, 80, 26, 26, 63, 9, 66, 215, 1, 80, 26, 71, 4, 55, 1, 63, 207, 7, 1, 223, 4,
        47, 34, 67, 239, 7, 47, 29, 15, 4, 66, 96, 57, 9, 65, 55, 4, 66, 215, 8, 80, 67, 143, 8, 88,
        7, 2, 2, 55, 2, 223, 0, 47, 3, 4, 55, 1, 56, 0,
    ];

    /// <summary>LZ77 with codes of variable length, then the x86 filter.</summary>
    private static ReadOnlySpan<byte> Lz77X86 =>
    [
        239, 255, 47, 73, 12, 31, 4, 65, 219, 39, 53, 135, 4, 227, 47, 43, 68, 175, 254, 223, 232, 47, 36, 81,
        9, 9, 9, 9, 68, 1, 175, 254, 223, 0, 47, 22, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 137, 1,
        96, 215, 8, 9, 96, 215, 8, 9, 96, 9, 74, 68, 57, 9, 63, 199, 4, 12, 20, 28, 55, 1, 55, 2,
        55, 3, 55, 4, 56, 203, 130, 80, 71, 8, 131, 88, 7, 1, 223, 0, 47, 51, 71, 1, 55, 2, 66, 175,
        3, 239, 0, 47, 30, 2, 207, 3, 55, 3, 66, 215, 2, 80, 15, 3, 175, 7, 129, 55, 3, 66, 215, 3,
        80, 67, 143, 5, 88, 71, 1, 55, 1, 63, 10, 66, 215, 2, 80, 26, 26, 71, 3, 55, 1, 7, 1, 223,
        1, 47, 61, 67, 239, 2, 47, 56, 66, 175, 1, 223, 1, 47, 21, 66, 215, 1, 80, 15, 2, 66, 175, 1,
        129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 26, 66, 215, 1, 80, 7, 2, 207, 2, 72, 66, 175, 3,
        129, 55, 2, 66, 215, 2, 80, 26, 26, 26, 71, 2, 55, 1, 63, 189, 7, 1, 223, 2, 47, 56, 7, 3,
        235, 39, 51, 66, 55, 6, 67, 55, 7, 15, 3, 71, 1, 201, 88, 2, 170, 131, 88, 15, 4, 65, 139, 80,
        31, 2, 67, 239, 0, 47, 7, 26, 69, 96, 17, 9, 63, 244, 65, 55, 4, 7, 6, 15, 3, 209, 80, 7,
        7, 137, 88, 4, 55, 1, 7, 1, 223, 3, 47, 43, 67, 239, 1, 47, 38, 66, 175, 1, 223, 1, 47, 20,
        66, 215, 1, 80, 15, 2, 175, 1, 129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 9, 66, 215, 1, 80,
        26, 71, 4, 55, 1, 63, 207, 7, 1, 223, 4, 47, 33, 67, 239, 7, 47, 28, 15, 4, 66, 96, 9, 65,
        55, 4, 66, 215, 8, 80, 67, 143, 8, 88, 7, 2, 2, 55, 2, 223, 0, 47, 3, 4, 55, 1, 56, 0,
    ];

    /// <summary>LZ77 with codes of variable length, where the low bit of an offset is stored apart.</summary>
    private static ReadOnlySpan<byte> Lz77LowBits =>
    [
        239, 255, 47, 13, 4, 12, 20, 28, 55, 1, 55, 2, 55, 3, 55, 4, 56, 203, 130, 80, 71, 8, 131, 88,
        7, 1, 223, 0, 47, 51, 71, 1, 55, 2, 66, 175, 3, 239, 0, 47, 30, 2, 207, 3, 55, 3, 66, 215,
        2, 80, 15, 3, 175, 7, 129, 55, 3, 66, 215, 3, 80, 67, 143, 5, 88, 71, 1, 55, 1, 63, 10, 66,
        215, 2, 80, 26, 26, 71, 3, 55, 1, 7, 1, 223, 1, 47, 61, 67, 239, 2, 47, 56, 66, 175, 1, 223,
        1, 47, 21, 66, 215, 1, 80, 15, 2, 66, 175, 1, 129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 26,
        66, 215, 1, 80, 7, 2, 207, 2, 72, 66, 175, 3, 129, 55, 2, 66, 215, 2, 80, 26, 26, 26, 71, 5,
        55, 1, 63, 189, 7, 1, 223, 5, 47, 22, 67, 239, 0, 47, 17, 66, 175, 1, 55, 5, 66, 215, 1, 80,
        67, 143, 1, 88, 71, 2, 55, 1, 7, 1, 223, 2, 47, 64, 7, 3, 235, 39, 59, 66, 55, 6, 67, 55,
        7, 15, 3, 71, 1, 201, 88, 2, 170, 131, 207, 1, 31, 5, 131, 143, 1, 88, 15, 4, 65, 139, 80, 31,
        2, 67, 239, 0, 47, 8, 26, 69, 96, 17, 9, 57, 63, 243, 65, 55, 4, 7, 6, 15, 3, 209, 80, 7,
        7, 137, 88, 4, 55, 1, 7, 1, 223, 3, 47, 43, 67, 239, 1, 47, 38, 66, 175, 1, 223, 1, 47, 20,
        66, 215, 1, 80, 15, 2, 175, 1, 129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 9, 66, 215, 1, 80,
        26, 71, 4, 55, 1, 63, 207, 7, 1, 223, 4, 47, 34, 67, 239, 7, 47, 29, 15, 4, 66, 96, 57, 9,
        65, 55, 4, 66, 215, 8, 80, 67, 143, 8, 88, 7, 2, 2, 55, 2, 223, 0, 47, 3, 4, 55, 1, 56,
        0,
    ];

    /// <summary><see cref="Lz77LowBits"/>, then the x86 filter.</summary>
    private static ReadOnlySpan<byte> Lz77LowBitsX86 =>
    [
        239, 255, 47, 73, 12, 31, 4, 65, 219, 39, 53, 135, 4, 227, 47, 43, 68, 175, 254, 223, 232, 47, 36, 81,
        9, 9, 9, 9, 68, 1, 175, 254, 223, 0, 47, 22, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 137, 1,
        96, 215, 8, 9, 96, 215, 8, 9, 96, 9, 74, 68, 57, 9, 63, 199, 4, 12, 20, 28, 55, 1, 55, 2,
        55, 3, 55, 4, 56, 203, 130, 80, 71, 8, 131, 88, 7, 1, 223, 0, 47, 51, 71, 1, 55, 2, 66, 175,
        3, 239, 0, 47, 30, 2, 207, 3, 55, 3, 66, 215, 2, 80, 15, 3, 175, 7, 129, 55, 3, 66, 215, 3,
        80, 67, 143, 5, 88, 71, 1, 55, 1, 63, 10, 66, 215, 2, 80, 26, 26, 71, 3, 55, 1, 7, 1, 223,
        1, 47, 61, 67, 239, 2, 47, 56, 66, 175, 1, 223, 1, 47, 21, 66, 215, 1, 80, 15, 2, 66, 175, 1,
        129, 129, 55, 2, 66, 215, 1, 80, 26, 26, 63, 26, 66, 215, 1, 80, 7, 2, 207, 2, 72, 66, 175, 3,
        129, 55, 2, 66, 215, 2, 80, 26, 26, 26, 71, 5, 55, 1, 63, 189, 7, 1, 223, 5, 47, 22, 67, 239,
        0, 47, 17, 66, 175, 1, 55, 5, 66, 215, 1, 80, 67, 143, 1, 88, 71, 2, 55, 1, 7, 1, 223, 2,
        47, 63, 7, 3, 235, 39, 58, 66, 55, 6, 67, 55, 7, 15, 3, 71, 1, 201, 88, 2, 170, 131, 207, 1,
        31, 5, 131, 143, 1, 88, 15, 4, 65, 139, 80, 31, 2, 67, 239, 0, 47, 7, 26, 69, 96, 17, 9, 63,
        244, 65, 55, 4, 7, 6, 15, 3, 209, 80, 7, 7, 137, 88, 4, 55, 1, 7, 1, 223, 3, 47, 43, 67,
        239, 1, 47, 38, 66, 175, 1, 223, 1, 47, 20, 66, 215, 1, 80, 15, 2, 175, 1, 129, 129, 55, 2, 66,
        215, 1, 80, 26, 26, 63, 9, 66, 215, 1, 80, 26, 71, 4, 55, 1, 63, 207, 7, 1, 223, 4, 47, 33,
        67, 239, 7, 47, 28, 15, 4, 66, 96, 9, 65, 55, 4, 66, 215, 8, 80, 67, 143, 8, 88, 7, 2, 2,
        55, 2, 223, 0, 47, 3, 4, 55, 1, 56, 0,
    ];

    /// <summary>LZ77 with codes aligned on bytes, where a match has at least 4 bytes.</summary>
    private static ReadOnlySpan<byte> ByteLz77 =>
    [
        239, 255, 47, 9, 12, 20, 28, 4, 55, 1, 55, 2, 56, 80, 67, 223, 0, 47, 30, 66, 215, 6, 1, 88,
        223, 1, 47, 8, 130, 55, 1, 4, 55, 2, 63, 11, 25, 66, 175, 63, 135, 4, 55, 1, 4, 55, 2, 63,
        57, 223, 1, 47, 16, 66, 96, 9, 57, 7, 1, 2, 223, 0, 47, 1, 28, 55, 1, 63, 37, 239, 2, 47,
        10, 7, 2, 207, 8, 186, 55, 2, 26, 63, 23, 7, 2, 207, 8, 186, 80, 65, 138, 2, 80, 31, 1, 69,
        96, 17, 9, 57, 26, 67, 239, 0, 39, 245, 56, 0,
    ];

    /// <summary><see cref="ByteLz77"/>, then the x86 filter.</summary>
    private static ReadOnlySpan<byte> ByteLz77X86 =>
    [
        239, 255, 47, 68, 89, 12, 65, 219, 39, 53, 135, 4, 227, 47, 43, 68, 175, 254, 223, 232, 47, 36, 81, 9,
        9, 9, 9, 68, 1, 175, 254, 223, 0, 47, 22, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 137, 1, 96,
        215, 8, 9, 96, 215, 8, 9, 96, 9, 74, 68, 57, 9, 63, 199, 12, 20, 28, 4, 55, 1, 55, 2, 56,
        80, 67, 223, 0, 47, 30, 66, 215, 6, 1, 88, 223, 1, 47, 8, 130, 55, 1, 4, 55, 2, 63, 11, 25,
        66, 175, 63, 135, 4, 55, 1, 4, 55, 2, 63, 55, 223, 1, 47, 15, 66, 96, 9, 7, 1, 2, 223, 0,
        47, 1, 28, 55, 1, 63, 36, 239, 2, 47, 10, 7, 2, 207, 8, 186, 55, 2, 26, 63, 22, 7, 2, 207,
        8, 186, 80, 65, 138, 2, 80, 31, 1, 69, 96, 17, 9, 26, 67, 239, 0, 39, 246, 56, 0,
    ];

    /// <summary>The inverse of BWT, for a block of at most 16 MiB.</summary>
    private static ReadOnlySpan<byte> Bwt =>
    [
        239, 255, 39, 5, 96, 9, 255, 121, 0, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 10, 207, 8, 132, 80,
        55, 1, 65, 55, 2, 65, 239, 0, 47, 10, 10, 68, 1, 175, 255, 88, 27, 49, 63, 241, 28, 27, 119, 1,
        4, 134, 112, 26, 24, 3, 239, 255, 3, 24, 47, 245, 12, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9,
        63, 243, 74, 9, 23, 2, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9, 63, 243, 12, 66, 233, 47, 9,
        89, 70, 207, 8, 132, 112, 9, 63, 243, 31, 1, 12, 67, 223, 0, 39, 8, 70, 215, 8, 88, 70, 57, 63,
        243, 56, 0,
    ];

    /// <summary><see cref="Bwt"/>, then the x86 filter.</summary>
    private static ReadOnlySpan<byte> BwtX86 =>
    [
        239, 255, 39, 5, 96, 9, 255, 180, 0, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 10, 207, 8, 132, 80,
        55, 1, 65, 55, 2, 65, 239, 0, 47, 10, 10, 68, 1, 175, 255, 88, 27, 49, 63, 241, 28, 27, 119, 1,
        4, 134, 112, 26, 24, 3, 239, 255, 3, 24, 47, 245, 12, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9,
        63, 243, 74, 9, 23, 2, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9, 63, 243, 12, 66, 233, 47, 9,
        89, 70, 207, 8, 132, 112, 9, 63, 243, 31, 1, 12, 67, 223, 0, 39, 8, 70, 215, 8, 88, 102, 9, 63,
        243, 89, 12, 65, 219, 39, 53, 135, 4, 227, 47, 43, 68, 175, 254, 223, 232, 47, 36, 81, 9, 9, 9, 9,
        68, 1, 175, 254, 223, 0, 47, 22, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 137, 1, 96, 215, 8, 9,
        96, 215, 8, 9, 96, 9, 74, 68, 57, 9, 63, 199, 56, 0,
    ];

    /// <summary>The inverse of BWT, for a block of any length.</summary>
    private static ReadOnlySpan<byte> LargeBwt =>
    [
        239, 255, 39, 5, 96, 9, 255, 104, 0, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 10, 207, 8, 132, 80,
        55, 1, 65, 55, 2, 65, 239, 0, 47, 10, 10, 68, 1, 175, 255, 88, 27, 49, 63, 241, 28, 27, 119, 1,
        4, 134, 112, 26, 24, 3, 239, 255, 3, 24, 47, 245, 12, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9,
        63, 243, 74, 9, 23, 2, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9, 63, 243, 31, 1, 67, 223, 0,
        39, 6, 94, 75, 68, 57, 63, 245, 56, 0,
    ];

    /// <summary><see cref="LargeBwt"/>, then the x86 filter.</summary>
    private static ReadOnlySpan<byte> LargeBwtX86 =>
    [
        239, 255, 39, 5, 96, 9, 255, 209, 0, 10, 68, 10, 207, 8, 132, 10, 207, 8, 132, 10, 207, 8, 132, 80,
        55, 1, 65, 55, 2, 65, 239, 0, 47, 10, 10, 68, 1, 175, 255, 88, 27, 49, 63, 241, 28, 27, 119, 1,
        4, 134, 112, 26, 24, 3, 239, 255, 3, 24, 47, 245, 12, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9,
        63, 243, 74, 9, 23, 2, 66, 233, 47, 9, 92, 27, 49, 94, 26, 113, 9, 63, 243, 7, 2, 2, 55, 2,
        20, 31, 1, 67, 223, 0, 39, 66, 94, 75, 68, 207, 24, 72, 7, 4, 55, 5, 215, 8, 185, 55, 4, 66,
        239, 3, 47, 35, 7, 5, 175, 254, 223, 232, 47, 27, 7, 4, 215, 24, 72, 1, 175, 254, 231, 2, 47, 15,
        7, 4, 138, 135, 4, 207, 8, 215, 8, 8, 207, 24, 129, 55, 4, 66, 239, 3, 47, 3, 7, 5, 57, 17,
        63, 185, 15, 4, 66, 239, 3, 65, 47, 1, 57, 215, 8, 72, 66, 239, 2, 65, 47, 1, 57, 215, 8, 72,
        66, 239, 1, 65, 47, 1, 57, 215, 8, 72, 66, 239, 0, 65, 47, 1, 57, 56, 0,
    ];

    /// <summary>The x86 filter.</summary>
    private static ReadOnlySpan<byte> X86 =>
    [
        239, 255, 47, 33, 66, 239, 4, 47, 4, 87, 4, 63, 9, 3, 135, 5, 207, 3, 88, 65, 211, 72, 66, 239,
        0, 47, 8, 65, 57, 215, 8, 72, 18, 63, 243, 63, 49, 97, 207, 24, 88, 65, 215, 8, 131, 72, 17, 66,
        239, 4, 47, 34, 68, 57, 175, 254, 223, 232, 47, 26, 65, 215, 24, 1, 175, 254, 223, 0, 47, 16, 65, 215,
        24, 207, 24, 88, 65, 138, 135, 5, 207, 8, 215, 8, 187, 72, 56, 0,
    ];

    /// <summary>Gets the program of the LZ77 transform whose codes have a variable length.</summary>
    /// <param name="lowBits">The number of low bits of an offset that are stored apart.</param>
    /// <param name="x86">Whether the x86 filter follows.</param>
    public static byte[] GetLz77(int lowBits, bool x86)
    {
        if (lowBits is 0)
            return (x86 ? Lz77X86 : Lz77).ToArray();

        var program = (x86 ? Lz77LowBitsX86 : Lz77LowBits).ToArray();
        var positions = x86 ? Lz77LowBitsX86Positions : Lz77LowBitsPositions;
        var mask = (byte)((1 << lowBits) - 1);
        ReadOnlySpan<byte> values = [(byte)(lowBits - 1), mask, (byte)lowBits, (byte)lowBits, (byte)lowBits, mask];
        for (var i = 0; i < positions.Length; i++)
        {
            program[positions[i]] = values[i];
        }

        return program;
    }

    /// <summary>Gets the program of the LZ77 transform whose codes are aligned on bytes.</summary>
    /// <param name="minLength">The minimum length of a match.</param>
    /// <param name="x86">Whether the x86 filter follows.</param>
    public static byte[] GetByteLz77(byte minLength, bool x86)
    {
        var program = (x86 ? ByteLz77X86 : ByteLz77).ToArray();
        program[x86 ? ByteLz77X86MinLengthPosition : ByteLz77MinLengthPosition] = minLength;
        return program;
    }

    /// <summary>Gets the program of the inverse of BWT.</summary>
    /// <param name="large">Whether the block can have more than 16 MiB.</param>
    /// <param name="x86">Whether the x86 filter follows.</param>
    public static byte[] GetBwt(bool large, bool x86)
    {
        return (large, x86) switch
        {
            (false, false) => Bwt.ToArray(),
            (false, true) => BwtX86.ToArray(),
            (true, false) => LargeBwt.ToArray(),
            _ => LargeBwtX86.ToArray(),
        };
    }

    /// <summary>Gets the program of the x86 filter.</summary>
    public static byte[] GetX86() => X86.ToArray();

    /// <summary>Creates the C# version of a program, or returns <see langword="null"/> when the program is not a known one.</summary>
    /// <param name="program">The program.</param>
    /// <param name="memoryBits">The base-2 logarithm of the length of the memory M.</param>
    /// <param name="hashBits">The base-2 logarithm of the length of the memory H.</param>
    public static ZpaqTransform? TryCreate(ReadOnlySpan<byte> program, int memoryBits, int hashBits)
    {
        // The interpreter rejects the memories that are longer than an array
        if (memoryBits > 30 || hashBits > 30)
            return null;

        if (program.SequenceEqual(Lz77))
            return new ZpaqLz77Transform(memoryBits, lowBits: 0, x86: false);

        if (program.SequenceEqual(Lz77X86))
            return new ZpaqLz77Transform(memoryBits, lowBits: 0, x86: true);

        if (program.Length == Lz77LowBits.Length || program.Length == Lz77LowBitsX86.Length)
        {
            var x86 = program.Length == Lz77LowBitsX86.Length;
            var lowBits = program[(x86 ? Lz77LowBitsX86Positions : Lz77LowBitsPositions)[2]];
            if (lowBits is >= 1 and <= MaxLz77LowBits && program.SequenceEqual(GetLz77(lowBits, x86)))
                return new ZpaqLz77Transform(memoryBits, lowBits, x86);
        }

        if (program.Length == ByteLz77.Length || program.Length == ByteLz77X86.Length)
        {
            var x86 = program.Length == ByteLz77X86.Length;
            var minLength = program[x86 ? ByteLz77X86MinLengthPosition : ByteLz77MinLengthPosition];
            if (minLength > 0 && program.SequenceEqual(GetByteLz77(minLength, x86)))
                return new ZpaqByteLz77Transform(memoryBits, minLength, x86);
        }

        if (program.SequenceEqual(Bwt) || program.SequenceEqual(LargeBwt))
            return new ZpaqBwtTransform(memoryBits, hashBits, x86: false);

        if (program.SequenceEqual(BwtX86) || program.SequenceEqual(LargeBwtX86))
            return new ZpaqBwtTransform(memoryBits, hashBits, x86: true);

        // The program uses a byte of M as a variable
        if (memoryBits is 0 && program.SequenceEqual(X86))
            return new ZpaqX86Transform();

        return null;
    }
}
