namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>What opens the content of the entries: the archive, or the forward-only reader.</summary>
internal interface IRarEntrySource
{
    /// <summary>Opens the content of an entry. The task is completed when <paramref name="async"/> is <see langword="false"/>.</summary>
    ValueTask<Stream> OpenEntryAsync(RarArchiveEntry entry, bool async, CancellationToken cancellationToken);
}
