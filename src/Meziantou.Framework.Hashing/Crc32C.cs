namespace Meziantou.Framework.Hashing;

/// <summary>
/// Computes the CRC-32C (Castagnoli, CRC-32/ISCSI): the CRC of iSCSI, SCTP, ext4, Btrfs and the framing format of Snappy
/// (reflected polynomial 0x82F63B78, initial and final XOR 0xFFFFFFFF).
/// </summary>
/// <remarks>
/// It uses the instructions of Arm64 and x64 processors when they are available. <see cref="Crc32"/> computes the CRC-32 of
/// zlib, gzip and ZIP, which is another function. Some formats, such as Snappy, store a transformed value of the CRC-32C.
/// </remarks>
public static class Crc32C
{
    /// <summary>Computes the CRC-32C of data.</summary>
    /// <param name="data">The data.</param>
    /// <returns>The CRC-32C of <paramref name="data"/>; 0 when it is empty.</returns>
    public static uint Compute(ReadOnlySpan<byte> data) => Crc32Core<Crc32CPolynomial>.Finish(Crc32Core<Crc32CPolynomial>.Update(Crc32Core<Crc32CPolynomial>.Initial, data));

    /// <summary>Computes the CRC-32C of data that follows other data, from the CRC-32C of the other data.</summary>
    /// <param name="crc">The CRC-32C of the preceding data: 0 when there is none.</param>
    /// <param name="data">The data that follows.</param>
    /// <returns>The CRC-32C of the preceding data followed by <paramref name="data"/>.</returns>
    /// <remarks><c>Append(Compute(a), b)</c> is <c>Compute(a + b)</c>: use it to compute the CRC-32C of data received in several parts.</remarks>
    public static uint Append(uint crc, ReadOnlySpan<byte> data) => Crc32Core<Crc32CPolynomial>.Finish(Crc32Core<Crc32CPolynomial>.Update(Crc32Core<Crc32CPolynomial>.Finish(crc), data));
}
