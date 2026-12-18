namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The host hooks of the Web NFC API (https://w3c-cg.github.io/web-nfc/, <see cref="BrowsingContextOptions.Nfc"/>).</summary>
public sealed class WebNfcOptions
{
    /// <summary>
    /// Gets or sets the NFC adapter of the device: an <see cref="NfcProvider"/> that reads the tags that come in proximity
    /// (<see cref="NfcProvider.ReadTag"/>) and writes the messages of the pages (<see cref="NfcProvider.WriteAsync"/>). A
    /// provider can be shared by several browsing contexts. The default is null: the device has no NFC adapter, so
    /// <c>NDEFReader.scan()</c>, <c>write()</c> and <c>makeReadOnly()</c> fail with a <c>NotSupportedError</c>.
    /// </summary>
    public NfcProvider? Provider { get; init; }
}

/// <summary>
/// The NFC adapter of the device (https://w3c-cg.github.io/web-nfc/#dfn-nfc-adapter), used by the <c>NDEFReader</c> objects of
/// the browsing contexts that share a <see cref="BrowsingContextOptions"/> (<see cref="WebNfcOptions.Provider"/>). The
/// application delivers the tags it reads with <see cref="ReadTag"/> and <see cref="ReadTagFailed"/>, and overrides
/// <see cref="WriteAsync"/> and <see cref="MakeReadOnlyAsync"/> to write to a tag. The <c>nfc</c> permission is checked with
/// <see cref="BrowsingContextOptions.Permissions"/> before the provider is used.
/// </summary>
/// <remarks>
/// <para>
/// The tasks of the provider fail with a <see cref="DomException"/> whose name is the error of the page: <c>NotReadableError</c>
/// (NFC is disabled), <c>NotSupportedError</c> (the device has no NFC adapter, or the tag does not support NDEF),
/// <c>NotAllowedError</c> (the tag has a message and the page does not overwrite it), <c>NetworkError</c> (the transfer
/// failed)... Another exception is a <c>NotReadableError</c> for a scan, and a <c>NetworkError</c> for a write.
/// </para>
/// <para>
/// NFC is suspended while a document is hidden (https://w3c-cg.github.io/web-nfc/#dfn-nfc-is-suspended): its readings are
/// dropped, and its write and make read-only operations start once it is visible. An operation that started can wait for a
/// tag: do not write to a tag while the document of its context (<see cref="CallbackContext.Document"/>) is hidden. When the
/// <c>nfc</c> permission is revoked, the scans stop and the pending operations are canceled.
/// </para>
/// <para>A provider can be shared by several browsing contexts, and used from any thread.</para>
/// </remarks>
public class NfcProvider
{
    private readonly Lock _lock = new();
    private readonly List<(WeakReference<NdefReader> Reader, NfcOperation Scan)> _readers = [];

    /// <summary>
    /// Starts reading the tags for a reader (<c>NDEFReader.scan()</c>): the scan starts once the task completes. The token is
    /// canceled when the scan stops. The default implementation completes: the tags are delivered by <see cref="ReadTag"/>.
    /// </summary>
    /// <param name="context">The context of the window of the reader.</param>
    /// <param name="cancellationToken">Canceled when the scan stops (its signal is aborted).</param>
    public virtual Task StartScanAsync(CallbackContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Writes a message to the next tag that comes in proximity (<c>NDEFReader.write()</c>): the write succeeds once the task
    /// completes. The token is canceled when the write is aborted (its signal is aborted, or another write of the window
    /// replaces it). The default implementation completes: the message is written nowhere.
    /// </summary>
    /// <param name="request">The message, and whether it replaces the message of a tag that has one.</param>
    /// <param name="cancellationToken">Canceled when the write is aborted.</param>
    public virtual Task WriteAsync(NfcWriteRequest request, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Makes the next tag that comes in proximity permanently read-only (<c>NDEFReader.makeReadOnly()</c>): the operation
    /// succeeds once the task completes. The token is canceled when the operation is aborted. The default implementation
    /// completes.
    /// </summary>
    /// <param name="context">The context of the window of the reader.</param>
    /// <param name="cancellationToken">Canceled when the operation is aborted.</param>
    public virtual Task MakeReadOnlyAsync(CallbackContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// A tag came in proximity: the readers that are scanning fire a <c>reading</c> event (https://w3c-cg.github.io/web-nfc/#dfn-dispatch-nfc-content)
    /// whose message is <paramref name="message"/>, unless their document is hidden. It can be called from any thread.
    /// </summary>
    /// <param name="serialNumber">The serial number of the tag (e.g. <c>c0:45:00:02</c>), or the empty string.</param>
    /// <param name="message">The message of the tag: an empty message for an unformatted tag.</param>
    public void ReadTag(string serialNumber, NdefMessage message)
    {
        ArgumentNullException.ThrowIfNull(serialNumber);
        ArgumentNullException.ThrowIfNull(message);
        foreach (var (reader, scan) in GetReaders())
        {
            reader.OnTagRead(scan, serialNumber, message);
        }
    }

    /// <summary>
    /// A tag that cannot be read came in proximity (e.g. it does not support NDEF): the readers that are scanning fire a
    /// <c>readingerror</c> event, unless their document is hidden. It can be called from any thread.
    /// </summary>
    public void ReadTagFailed()
    {
        foreach (var (reader, scan) in GetReaders())
        {
            reader.OnTagReadFailed(scan);
        }
    }

    internal void Register(NdefReader reader, NfcOperation scan)
    {
        lock (_lock)
        {
            _readers.RemoveAll(static item => !item.Reader.TryGetTarget(out _));
            _readers.Add((new WeakReference<NdefReader>(reader), scan));
        }
    }

    internal void Unregister(NdefReader reader)
    {
        lock (_lock)
        {
            _readers.RemoveAll(item => !item.Reader.TryGetTarget(out var target) || target == reader);
        }
    }

    private List<(NdefReader Reader, NfcOperation Scan)> GetReaders()
    {
        List<(NdefReader, NfcOperation)> readers = [];
        lock (_lock)
        {
            foreach (var (reference, scan) in _readers)
            {
                if (reference.TryGetTarget(out var reader))
                {
                    readers.Add((reader, scan));
                }
            }
        }

        return readers;
    }
}

/// <summary>A message to write to a tag (<c>NDEFReader.write()</c>), given to <see cref="NfcProvider.WriteAsync"/>.</summary>
public sealed class NfcWriteRequest
{
    internal NfcWriteRequest(CallbackContext context, NdefMessage message, bool overwrite)
    {
        Context = context;
        Message = message;
        Overwrite = overwrite;
    }

    /// <summary>Gets the context of the window of the reader.</summary>
    public CallbackContext Context { get; }

    /// <summary>Gets the message to write.</summary>
    public NdefMessage Message { get; }

    /// <summary>
    /// Gets whether the message replaces the message of a tag that has one. When it is false and the tag has a message, the
    /// write fails with a <c>NotAllowedError</c> <see cref="DomException"/>.
    /// </summary>
    public bool Overwrite { get; }
}
