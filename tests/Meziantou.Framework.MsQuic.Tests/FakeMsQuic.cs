using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.MsQuic.Interop;

namespace Meziantou.Framework.MsQuic.Tests;

// The MsQuic API table, implemented in managed code. The tests choose when the events are indicated and what happens
// during a native call, and the calls that make MsQuic abort the process are reported in Errors instead: a call on a
// closed handle, a handle closed during a call, a connection closed before its streams, and a callback whose context is
// freed.
internal sealed class FakeMsQuic : IDisposable
{
    private static readonly ConcurrentDictionary<nint, FakeMsQuic> Instances = new();
    private static readonly ConcurrentDictionary<nint, FakeHandle> Handles = new();
    private static long s_lastHandle;

    private readonly nint _registration = CreateHandleValue();
    private readonly nint _table;

    public FakeMsQuic()
    {
        unsafe
        {
            var table = (QuicApiTable*)NativeMemory.AllocZeroed((nuint)sizeof(QuicApiTable));
            table->SetCallbackHandler = &SetCallbackHandler;
            table->SetParam = &SetParam;
            table->GetParam = &GetParam;
            table->ConfigurationOpen = &ConfigurationOpen;
            table->ConfigurationClose = &Close;
            table->ConfigurationLoadCredential = &ConfigurationLoadCredential;
            table->ListenerOpen = &ListenerOpen;
            table->ListenerClose = &Close;
            table->ListenerStart = &ListenerStart;
            table->ListenerStop = &ListenerStop;
            table->ConnectionClose = &Close;
            table->ConnectionShutdown = &ConnectionShutdown;
            table->ConnectionSetConfiguration = &ConnectionSetConfiguration;
            table->StreamOpen = &StreamOpen;
            table->StreamClose = &Close;
            table->StreamStart = &StreamStart;
            table->StreamShutdown = &StreamShutdown;
            table->StreamSend = &StreamSend;
            table->StreamReceiveSetEnabled = &StreamReceiveSetEnabled;
            table->DatagramSend = &DatagramSend;
            _table = (nint)table;
            Api = new MsQuicApi(table, _registration, new Version(2, 0), usesSchannel: false);
        }

        Instances[_registration] = this;
    }

    public MsQuicApi Api { get; }

    // What makes MsQuic abort the process
    public ConcurrentQueue<string> Errors { get; } = new();

    // The names of the native functions called
    public ConcurrentQueue<string> Calls { get; } = new();

    // Called during each native call
    public Action<string>? OnCall { get; set; }

    // MsQuic indicates the last event of a handle during its close when it is not shut down
    public bool CloseIndicatesShutdownComplete { get; set; } = true;

    // The server completes the handshake once it has a configuration
    public bool CompleteHandshakes { get; set; } = true;

    // The send completes during the call of StreamSend
    public bool CompleteSends { get; set; } = true;

    public int StreamOpenStatus { get; set; }

    public int StreamShutdownStatus { get; set; }

    public int OpenConfigurationCount => Handles.Values.Count(handle => handle.Owner == this && handle.Kind is "Configuration" && !handle.IsClosed);

    public async Task<(MsQuicConnection Connection, FakeHandle Handle)> CreateConnectionAsync(MsQuicServerConnectionOptions? options = null)
    {
        var handle = new FakeHandle(this, "Connection");
        var connection = CreateInbound(handle);
        MsQuicSafeHandle configuration;
        unsafe
        {
            configuration = new MsQuicSafeHandle(new FakeHandle(this, "Configuration").Value, Api.Table->ConfigurationClose);
        }

        using (configuration)
        {
            await connection.StartServerAsync(options ?? new MsQuicServerConnectionOptions(), configuration, CancellationToken.None);
        }

        return (connection, handle);
    }

    private MsQuicConnection CreateInbound(FakeHandle handle)
    {
        unsafe
        {
            var address = stackalloc byte[MsQuicAddress.Size];
            var info = new QuicNewConnectionInfo { LocalAddress = address, RemoteAddress = address };
            return MsQuicConnection.CreateInbound(Api, handle.Value, &info);
        }
    }

    public async Task<(MsQuicStream Stream, FakeHandle Handle)> CreateStreamAsync(MsQuicConnection connection)
    {
        var stream = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        return (stream, Handles.Values.Single(handle => handle.Owner == this && handle.Kind is "Stream" && !handle.IsClosed));
    }

    // Indicates a new connection to the listener, and returns its handle
    public FakeHandle IndicateNewConnection()
    {
        var listener = Handles.Values.Single(handle => handle.Owner == this && handle.Kind is "Listener");
        var connection = new FakeHandle(this, "Connection");
        unsafe
        {
            var address = stackalloc byte[MsQuicAddress.Size];
            var info = new QuicNewConnectionInfo { LocalAddress = address, RemoteAddress = address };
            var listenerEvent = new QuicListenerEvent { Type = QuicListenerEvent.NewConnection, NewConnectionInfo = &info, NewConnectionConnection = connection.Value };
            _ = ((delegate* unmanaged[Cdecl]<nint, void*, QuicListenerEvent*, int>)listener.Callback)(listener.Value, (void*)listener.Context, &listenerEvent);
        }

        return connection;
    }

    public void Dispose()
    {
        Instances.TryRemove(_registration, out _);
        foreach (var handle in Handles.Values.Where(handle => handle.Owner == this))
        {
            Handles.TryRemove(handle.Value, out _);
        }

        unsafe
        {
            NativeMemory.Free((void*)_table);
        }
    }

    private static nint CreateHandleValue() => (nint)Interlocked.Increment(ref s_lastHandle);

    private static int Call(nint value, [CallerMemberName] string name = "")
    {
        if (!Handles.TryGetValue(value, out var handle))
            return MsQuicStatus.InvalidParameter;

        var owner = handle.Owner;
        owner.Calls.Enqueue(name);
        if (handle.IsClosed)
        {
            owner.Errors.Enqueue($"{name} is called on a closed {handle.Kind}");
            return MsQuicStatus.InvalidState;
        }

        try
        {
            owner.OnCall?.Invoke(name);
        }
        catch (Exception ex)
        {
            owner.Errors.Enqueue(ex.ToString());
        }

        if (handle.IsClosed)
        {
            owner.Errors.Enqueue($"The {handle.Kind} is closed during {name}");
        }

        return MsQuicStatus.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetCallbackHandler(nint handle, void* callback, void* context)
    {
        unsafe
        {
            Handles[handle].SetCallback((nint)callback, (nint)context);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int SetParam(nint handle, uint parameter, uint length, void* value) => Call(handle);

    // The parameters keep the value of the caller (0), except the ones the library needs
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetParam(nint handle, uint parameter, uint* length, void* value)
    {
        unsafe
        {
            if (parameter == QuicParameters.ConnectionDatagramSendEnabled)
            {
                *(byte*)value = 1;
            }
            else if (parameter == QuicParameters.StreamPriority)
            {
                *(ushort*)value = 0x7FFF;
            }
        }

        return Call(handle);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ConfigurationOpen(nint registration, QuicBuffer* alpn, uint alpnCount, QuicSettings* settings, uint settingsSize, void* context, nint* configuration)
    {
        unsafe
        {
            *configuration = new FakeHandle(Instances[registration], "Configuration").Value;
        }

        return MsQuicStatus.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ConfigurationLoadCredential(nint configuration, QuicCredentialConfig* credential) => Call(configuration);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ListenerOpen(nint registration, delegate* unmanaged[Cdecl]<nint, void*, QuicListenerEvent*, int> callback, void* context, nint* listener)
    {
        unsafe
        {
            var handle = new FakeHandle(Instances[registration], "Listener");
            handle.SetCallback((nint)callback, (nint)context);
            *listener = handle.Value;
        }

        return MsQuicStatus.Success;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ListenerStart(nint listener, QuicBuffer* alpn, uint alpnCount, byte* address) => Call(listener);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ListenerStop(nint listener)
    {
        _ = Call(listener);
        var handle = Handles[listener];
        unsafe
        {
            var listenerEvent = new QuicListenerEvent { Type = QuicListenerEvent.StopComplete };
            _ = ((delegate* unmanaged[Cdecl]<nint, void*, QuicListenerEvent*, int>)handle.Callback)(listener, (void*)handle.Context, &listenerEvent);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ConnectionSetConfiguration(nint connection, nint configuration)
    {
        var status = Call(connection);
        var handle = Handles[connection];
        if (handle.Owner.CompleteHandshakes)
        {
            handle.IndicateConnectionEvent(QuicConnectionEvent.Connected);
        }

        return status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ConnectionShutdown(nint connection, int flags, ulong errorCode)
    {
        if (!MsQuicStatus.IsFailure(Call(connection)))
        {
            Handles[connection].IndicateShutdownComplete();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StreamOpen(nint connection, int flags, delegate* unmanaged[Cdecl]<nint, void*, QuicStreamEvent*, int> callback, void* context, nint* stream)
    {
        var status = Call(connection);
        if (Handles[connection].Owner.StreamOpenStatus is not 0 and var openStatus)
            return openStatus;

        unsafe
        {
            var handle = new FakeHandle(Handles[connection].Owner, "Stream", Handles[connection]);
            handle.SetCallback((nint)callback, (nint)context);
            *stream = handle.Value;
        }

        return status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StreamStart(nint stream, int flags)
    {
        var status = Call(stream);
        Handles[stream].IndicateStreamEvent(QuicStreamEvent.StartComplete);
        return status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StreamShutdown(nint stream, int flags, ulong errorCode)
    {
        var status = Call(stream);
        return MsQuicStatus.IsFailure(status) ? status : Handles[stream].Owner.StreamShutdownStatus;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StreamSend(nint stream, QuicBuffer* buffers, uint bufferCount, int flags, void* context)
    {
        var status = Call(stream);
        if (Handles[stream].Owner.CompleteSends)
        {
            Handles[stream].IndicateStreamEvent(QuicStreamEvent.SendComplete);
        }

        return status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StreamReceiveSetEnabled(nint stream, byte enabled) => Call(stream);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DatagramSend(nint connection, QuicBuffer* buffers, uint bufferCount, int flags, void* context)
    {
        var status = Call(connection);
        var handle = Handles[connection];
        if (MsQuicStatus.IsFailure(status) || handle.IsShutdownComplete)
            return MsQuicStatus.InvalidState;

        unsafe
        {
            handle.IndicateConnectionEvent(QuicConnectionEvent.DatagramSendStateChanged, (nint)context);
        }

        return status;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Close(nint handle) => Handles[handle].Close();

    internal sealed class FakeHandle
    {
        private readonly FakeHandle? _parent;
        private int _openChildren;
        private int _isClosed;
        private int _isShutdownComplete;

        public FakeHandle(FakeMsQuic owner, string kind, FakeHandle? parent = null)
        {
            Owner = owner;
            Kind = kind;
            Value = CreateHandleValue();
            _parent = parent;
            if (parent is not null)
            {
                Interlocked.Increment(ref parent._openChildren);
            }

            Handles[Value] = this;
        }

        public FakeMsQuic Owner { get; }

        public string Kind { get; }

        public nint Value { get; }

        public nint Callback { get; private set; }

        public nint Context { get; private set; }

        public bool IsClosed => Volatile.Read(ref _isClosed) != 0;

        public bool IsShutdownComplete => Volatile.Read(ref _isShutdownComplete) != 0;

        public void SetCallback(nint callback, nint context)
        {
            Callback = callback;
            Context = context;
        }

        // The last event of a connection or a stream
        public void IndicateShutdownComplete()
        {
            if (Kind is "Connection")
            {
                IndicateConnectionEvent(QuicConnectionEvent.ShutdownComplete);
            }
            else
            {
                IndicateStreamEvent(QuicStreamEvent.ShutdownComplete);
            }
        }

        // Returns the number of bytes the stream consumed
        public int IndicateReceive(byte[] data)
        {
            unsafe
            {
                fixed (byte* pointer = data)
                {
                    var buffer = new QuicBuffer { Length = (uint)data.Length, Buffer = pointer };
                    var streamEvent = new QuicStreamEvent { Type = QuicStreamEvent.Receive, ReceiveTotalBufferLength = (ulong)data.Length, ReceiveBuffers = &buffer, ReceiveBufferCount = 1 };
                    _ = ((delegate* unmanaged[Cdecl]<nint, void*, QuicStreamEvent*, int>)Callback)(Value, (void*)Context, &streamEvent);
                    return (int)streamEvent.ReceiveTotalBufferLength;
                }
            }
        }

        public void IndicateStreamEvent(int type)
        {
            if (!CanIndicate(isShutdownComplete: type is QuicStreamEvent.ShutdownComplete))
                return;

            unsafe
            {
                var streamEvent = new QuicStreamEvent { Type = type };
                if (type is QuicStreamEvent.StartComplete)
                {
                    streamEvent.StartCompleteFlags = 1; // PeerAccepted
                }

                CheckCallbackStatus(((delegate* unmanaged[Cdecl]<nint, void*, QuicStreamEvent*, int>)Callback)(Value, (void*)Context, &streamEvent), type);
            }
        }

        public void IndicateConnectionEvent(int type, nint datagramContext = 0)
        {
            if (!CanIndicate(isShutdownComplete: type is QuicConnectionEvent.ShutdownComplete))
                return;

            unsafe
            {
                var connectionEvent = new QuicConnectionEvent { Type = type };
                if (type is QuicConnectionEvent.DatagramSendStateChanged)
                {
                    connectionEvent.DatagramSendStateChangedClientContext = (void*)datagramContext;
                    connectionEvent.DatagramSendStateChangedState = QuicFlags.DatagramSendLostDiscarded;
                }

                var applicationProtocol = (byte)'h';
                if (type is QuicConnectionEvent.Connected)
                {
                    connectionEvent.ConnectedNegotiatedAlpn = &applicationProtocol;
                    connectionEvent.ConnectedNegotiatedAlpnLength = 1;
                }

                CheckCallbackStatus(((delegate* unmanaged[Cdecl]<nint, void*, QuicConnectionEvent*, int>)Callback)(Value, (void*)Context, &connectionEvent), type);
            }
        }

        public void Close()
        {
            if (Owner.CloseIndicatesShutdownComplete && Kind is "Connection" or "Stream")
            {
                IndicateShutdownComplete();
            }

            if (Interlocked.Exchange(ref _isClosed, 1) != 0)
            {
                Owner.Errors.Enqueue($"The {Kind} is closed twice");
                return;
            }

            if (Volatile.Read(ref _openChildren) != 0)
            {
                Owner.Errors.Enqueue($"The {Kind} is closed before its streams");
            }

            if (_parent is not null)
            {
                Interlocked.Decrement(ref _parent._openChildren);
            }
        }

        private void CheckCallbackStatus(int status, int type)
        {
            if (MsQuicStatus.IsFailure(status))
            {
                Owner.Errors.Enqueue($"The callback of the {Kind} fails for the event {type}");
            }
        }

        // MsQuic indicates no event after SHUTDOWN_COMPLETE
        private bool CanIndicate(bool isShutdownComplete)
        {
            if (isShutdownComplete ? Interlocked.Exchange(ref _isShutdownComplete, 1) != 0 : IsShutdownComplete)
                return false;

            unsafe
            {
                if (GCHandle.FromIntPtr(Context).Target is not null)
                    return true;
            }

            Owner.Errors.Enqueue($"The context of the {Kind} is freed before its last event");
            return false;
        }
    }
}
