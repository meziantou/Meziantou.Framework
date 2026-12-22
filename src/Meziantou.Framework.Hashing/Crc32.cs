namespace Meziantou.Framework.Hashing;

/// <summary>
/// Computes the CRC-32 of ISO 3309 / ITU-T V.42 (CRC-32/ISO-HDLC): the CRC of zlib, gzip, ZIP, PNG and Ethernet (reflected
/// polynomial 0xEDB88320, initial and final XOR 0xFFFFFFFF).
/// </summary>
/// <remarks>It uses the instructions of Arm64 and x64 processors when they are available. <see cref="Crc32C"/> computes the CRC-32C, which is another function.</remarks>
public static class Crc32
{
    /// <summary>Computes the CRC-32 of data.</summary>
    /// <param name="data">The data.</param>
    /// <returns>The CRC-32 of <paramref name="data"/>; 0 when it is empty.</returns>
    public static uint Compute(ReadOnlySpan<byte> data) => Crc32Core<Crc32Polynomial>.Finish(Crc32Core<Crc32Polynomial>.Update(Crc32Core<Crc32Polynomial>.Initial, data));

    /// <summary>Computes the CRC-32 of data that follows other data, from the CRC-32 of the other data.</summary>
    /// <param name="crc">The CRC-32 of the preceding data: 0 when there is none.</param>
    /// <param name="data">The data that follows.</param>
    /// <returns>The CRC-32 of the preceding data followed by <paramref name="data"/>.</returns>
    /// <remarks><c>Append(Compute(a), b)</c> is <c>Compute(a + b)</c>: use it to compute the CRC-32 of data received in several parts.</remarks>
    public static uint Append(uint crc, ReadOnlySpan<byte> data) => Crc32Core<Crc32Polynomial>.Finish(Crc32Core<Crc32Polynomial>.Update(Crc32Core<Crc32Polynomial>.Finish(crc), data));
}
