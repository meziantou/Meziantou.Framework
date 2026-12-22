namespace Meziantou.Framework.Hashing;

/// <summary>The generator polynomial of a 32-bit CRC, and the instructions of the processor that compute it.</summary>
internal interface ICrc32Polynomial
{
    /// <summary>The polynomial without its term x^32: the coefficient of x^d is the bit d.</summary>
    static abstract uint Polynomial { get; }

    /// <summary>Whether the processor has instructions that compute the CRC for this polynomial.</summary>
    static abstract bool IsSupported { get; }

    /// <summary>Updates a running CRC with 8 bytes, read as a little-endian value, when <see cref="IsSupported"/> is set.</summary>
    static abstract uint Compute(uint crc, ulong value);

    /// <summary>Updates a running CRC with one byte, when <see cref="IsSupported"/> is set.</summary>
    static abstract uint Compute(uint crc, byte value);
}
