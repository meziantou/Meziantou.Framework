namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>The action run when the content of an entry ends. It may return the length and the CRC-32 to check instead of the expected ones.</summary>
internal delegate ValueTask<(long Length, uint? Crc)?> ZipEntryEndAction(bool async, CancellationToken cancellationToken);
