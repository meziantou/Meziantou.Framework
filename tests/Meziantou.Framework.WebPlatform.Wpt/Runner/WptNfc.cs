using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The NFC adapter of the Web NFC tests (<see cref="BrowsingContextOptions.Nfc"/>), driven by the <c>MockNFC</c> class of
/// Runner/nfc-mock.js, which the runner serves in place of /resources/chromium/nfc-mock.js (the mock of Chromium needs
/// MojoJS). It behaves as the <c>MockNFC</c> class of Chromium: the state of the NFC hardware, the pending write and make
/// read-only operations, the tags that are formatted or whose transfer fails, the pushed message, and the readings.
/// </summary>
internal sealed class WptNfcProvider : NfcProvider
{
    // NFCHWStatus of web-nfc/resources/nfc-helpers.js
    private const int HardwareEnabled = 1;
    private const int HardwareNotSupported = 2;
    private const int HardwareDisabled = 3;

    private int _hardwareStatus = HardwareEnabled;
    private NdefMessage? _pushedMessage;
    private bool? _writeOverwrite;
    private TaskCompletionSource? _pendingPush;
    private bool _pushCompleted = true;
    private TaskCompletionSource? _pendingMakeReadOnly;
    private bool _makeReadOnlyCompleted = true;
    private bool _isFormattedTag;
    private bool _dataTransferFails;
    private bool _closedPipe;

    public override Task StartScanAsync(CallbackContext context, CancellationToken cancellationToken)
        => GetHardwareError() is { } error ? Task.FromException(error) : Task.CompletedTask;

    public override Task WriteAsync(NfcWriteRequest request, CancellationToken cancellationToken)
    {
        if (GetHardwareError() is { } error)
            return Task.FromException(error);

        // A new push cancels the pending one
        if (_pendingPush is not null)
        {
            CancelPendingPush();
        }

        _pushedMessage = request.Message;
        _writeOverwrite = request.Overwrite;
        if (!_pushCompleted)
        {
            var pending = new TaskCompletionSource();
            _pendingPush = pending;
            cancellationToken.Register(() =>
            {
                if (_pendingPush == pending)
                {
                    CancelPendingPush();
                }
            });
            return pending.Task;
        }

        if (_isFormattedTag && !request.Overwrite)
            return Task.FromException(new DomException("The tag has a message", "NotAllowedError"));

        if (_dataTransferFails)
            return Task.FromException(new DomException("The transfer failed", "NetworkError"));

        return Task.CompletedTask;
    }

    public override Task MakeReadOnlyAsync(CallbackContext context, CancellationToken cancellationToken)
    {
        if (GetHardwareError() is { } error)
            return Task.FromException(error);

        if (_pendingMakeReadOnly is not null)
        {
            CancelPendingMakeReadOnly();
        }

        if (!_makeReadOnlyCompleted)
        {
            var pending = new TaskCompletionSource();
            _pendingMakeReadOnly = pending;
            cancellationToken.Register(() =>
            {
                if (_pendingMakeReadOnly == pending)
                {
                    CancelPendingMakeReadOnly();
                }
            });
            return pending.Task;
        }

        if (_dataTransferFails)
            return Task.FromException(new DomException("The transfer failed", "NetworkError"));

        return Task.CompletedTask;
    }

    /// <summary>Defines the functions of Runner/nfc-mock.js. They run on the thread of the event loop, as the provider.</summary>
    public void DefineTestApi<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm)
        where TAdapter : struct, IJsAdapter<TValue>
        where TValue : class
    {
        var adapter = realm.Adapter;

        void Define(string name, int length, JsHostFunction<TValue> function)
            => adapter.DefineOwnProperty(realm.Global, adapter.FromString(name), JsPropertyDescriptor<TValue>.Data(adapter.CreateFunction(name, length, function), writable: true, enumerable: false, configurable: true));

        Define("__wpt_nfc_set", 2, (_, args) =>
        {
            var value = args[1];
            switch (adapter.ToString(args[0]))
            {
                case "hardwareStatus":
                    _hardwareStatus = (int)adapter.ToNumber(value);
                    break;
                case "pushCompleted":
                    _pushCompleted = adapter.ToBoolean(value);
                    break;
                case "makeReadOnlyCompleted":
                    _makeReadOnlyCompleted = adapter.ToBoolean(value);
                    break;
                case "isFormattedTag":
                    _isFormattedTag = adapter.ToBoolean(value);
                    break;
                case "dataTransferFails":
                    _dataTransferFails = adapter.ToBoolean(value);
                    break;
                case "closedPipe":
                    _closedPipe = adapter.ToBoolean(value);
                    break;
            }

            return adapter.Undefined;
        });
        Define("__wpt_nfc_reset", 0, (_, _) =>
        {
            Reset();
            return adapter.Undefined;
        });
        Define("__wpt_nfc_read", 2, (_, args) =>
        {
            // As MockNFC.setReadingMessage(): the readings are ignored while a write that overwrites the tag is configured
            if (_writeOverwrite is true)
                return adapter.Undefined;

            var message = realm.IsNullOrUndefined(args[1]) ? new NdefMessage([]) : realm.ToInterface<NdefMessage>(args[1], "NDEFMessage");
            ReadTag(adapter.ToString(args[0]), message);
            return adapter.Undefined;
        });
        Define("__wpt_nfc_non_ndef_tag", 0, (_, _) =>
        {
            SimulateNonNdefTagDiscovered();
            return adapter.Undefined;
        });
        Define("__wpt_nfc_pushed_message", 0, (_, _) => _pushedMessage is null ? adapter.Null : realm.ToJs(_pushedMessage));
        Define("__wpt_nfc_write_overwrite", 0, (_, _) => _writeOverwrite is { } overwrite ? adapter.FromBoolean(overwrite) : adapter.Null);
    }

    private DomException? GetHardwareError()
    {
        if (_closedPipe)
            return new DomException("There is no NFC implementation", "NotSupportedError");

        return _hardwareStatus switch
        {
            HardwareDisabled => new DomException("NFC is disabled", "NotReadableError"),
            HardwareNotSupported => new DomException("NFC is not supported", "NotSupportedError"),
            _ => null,
        };
    }

    private void CancelPendingPush()
    {
        var pending = _pendingPush;
        _pendingPush = null;
        pending?.TrySetException(new DomException("The push was canceled", "AbortError"));
        _pushedMessage = null;
        _writeOverwrite = null;
        _pushCompleted = true;
    }

    private void CancelPendingMakeReadOnly()
    {
        var pending = _pendingMakeReadOnly;
        _pendingMakeReadOnly = null;
        pending?.TrySetException(new DomException("The operation was canceled", "AbortError"));
        _makeReadOnlyCompleted = true;
    }

    private void Reset()
    {
        _hardwareStatus = HardwareEnabled;
        CancelPendingPush();
        CancelPendingMakeReadOnly();
        _isFormattedTag = false;
        _dataTransferFails = false;
        _closedPipe = false;
    }

    // MockNFC.simulateNonNDEFTagDiscovered(): the readers fire readingerror, and the pending operations fail
    private void SimulateNonNdefTagDiscovered()
    {
        ReadTagFailed();
        var push = _pendingPush;
        _pendingPush = null;
        push?.TrySetException(new DomException("The tag does not support NDEF", "NotSupportedError"));
        var makeReadOnly = _pendingMakeReadOnly;
        _pendingMakeReadOnly = null;
        makeReadOnly?.TrySetException(new DomException("The tag does not support NDEF", "NotSupportedError"));
    }
}
